#!/usr/bin/env python3
"""Host-side control client for the MuMu.Automation mod (protocol mumu-automation/2).

The host NEVER inspects screenshots and NEVER taps screen coordinates. It only:
  1. reads the real game state snapshot written by the in-game mod to
     <Mods>/MuMu.Automation/ipc/state.json (plus capabilities.json);
  2. writes a small command JSON (schema, id, action, args) atomically to
     <Mods>/MuMu.Automation/ipc/command.json;
  3. waits for the matching result record in result.json (matched by id + action).
  4. optionally launches the game activity through adb (no force-stop, no input events).

adb is only the transport: file reads (exec-out cat), atomic writes (shell cat/mv) and
`am start` to launch the game. All actual reads/actions run inside the game process on the
game loop thread through the game's own APIs (see Mod/MuMu.Automation).

Reusable Python API:
    from Tools.mumu_control import MuMuControl, ControlTimeout
    control = MuMuControl(serial="127.0.0.1:16384")
    state = control.read_state()
    caps = control.read_capabilities()
    result = control.action("ping")
    result = control.action("walk_to", {"x": 12, "y": 10}, timeout=30)
    result = control.action("set_time", {"time": 600}, command_id="my-stable-id")

Command ids are generated automatically; passing the same command_id again is safe: the mod keeps
a persisted ring of executed ids and never executes a side-effecting command twice. Use
`ControlTimeout.command_id` to retry the same logical command after a transport timeout.

CLI examples:
    python Tools/mumu_control.py --serial 127.0.0.1:16384 state
    python Tools/mumu_control.py --serial 127.0.0.1:16384 capabilities
    python Tools/mumu_control.py --serial 127.0.0.1:16384 ping
    python Tools/mumu_control.py --serial 127.0.0.1:16384 launch
    python Tools/mumu_control.py --serial 127.0.0.1:16384 action pause_time
    python Tools/mumu_control.py --serial 127.0.0.1:16384 action set_time --arg time=600
    python Tools/mumu_control.py --serial 127.0.0.1:16384 action walk_to --arg x=12 --arg y=10 --timeout 30
    python Tools/mumu_control.py --serial 127.0.0.1:16384 action add_money --arg delta=1000

Exit codes: 0 = success, 2 = connection/state/usage error, 3 = action returned ok=false,
4 = timed out or game Tick stalled, 5 = game process is not running.
"""

import argparse
import datetime
import json
import os
import secrets
import shlex
import shutil
import subprocess
import sys
import time

PACKAGE = "com.chucklefish.stardewvalley"
DEFAULT_ACTIVITY = ".MainActivity"
DEFAULT_REMOTE_IPC = (
    "/sdcard/Android/data/%s/files/Mods/MuMu.Automation/ipc" % PACKAGE
)
PROTOCOL = "mumu-automation/2"
COMMAND_SCHEMA = 2
RESULT_SCHEMA = 2
MAX_STATE_BYTES = 256 * 1024
MAX_RESULT_BYTES = 1024 * 1024
MAX_COMMAND_BYTES = 32 * 1024
MAX_CAPABILITIES_BYTES = 256 * 1024
RECOMMENDED_TIMEOUTS = {
    "ping": 5.0,
    "get_capabilities": 5.0,
    "get_state": 5.0,
    "load_save": 90.0,
    "walk_to": 30.0,
    "consume": 15.0,
}


class ControlError(RuntimeError):
    """Connection/protocol failure on the host side."""


class ControlTimeout(ControlError):
    """The command was sent but no matching result appeared in time."""

    def __init__(self, message, command_id=None):
        super().__init__(message)
        self.command_id = command_id


class ProcessLostError(ControlError):
    """The emulator is reachable but the Stardew Valley process is no longer running."""

    def __init__(self, message, command_id=None, monitor=None):
        super().__init__(message)
        self.command_id = command_id
        self.monitor = monitor or {}


class TickStallError(ControlTimeout):
    """The game process is still alive but its Tick counter stopped advancing."""

    def __init__(self, message, command_id=None, monitor=None, process_alive=None):
        super().__init__(message, command_id=command_id)
        self.monitor = monitor or {}
        self.process_alive = process_alive
        self.session_id = self.monitor.get("session_id")
        self.last_tick = self.monitor.get("last_tick")
        self.stalled_seconds = self.monitor.get("stalled_seconds")


class TickMonitor(object):
    """Monotonic heartbeat detector for the mod's real game Tick counter.

    The snapshot file is throttled (written every 15 ticks), so progress is measured by
    observing a strictly newer tick for the same session. Session changes are process
    restarts and reset the anchor. No game API is called from this monitor.
    """

    def __init__(self, stall_timeout=8.0, clock=None):
        self.stall_timeout = float(stall_timeout)
        self.clock = clock or time.monotonic
        self.session_id = None
        self.last_tick = None
        self.last_snapshot = None
        self.last_change_at = None
        self.observations = 0

    def observe(self, state, now=None):
        if not isinstance(state, dict):
            return False
        if now is None:
            now = self.clock()
        self.observations += 1
        session = state.get("sessionId")
        tick = state.get("tick")
        changed = False
        if self.last_change_at is None:
            self.last_change_at = now
        if session != self.session_id:
            self.session_id = session
            self.last_tick = tick if isinstance(tick, int) else None
            self.last_snapshot = state.get("snapshotVersion")
            self.last_change_at = now
            return True
        if isinstance(tick, int):
            if self.last_tick is None:
                self.last_tick = tick
                self.last_change_at = now
            elif tick > self.last_tick:
                self.last_tick = tick
                self.last_change_at = now
                changed = True
        self.last_snapshot = state.get("snapshotVersion")
        return changed

    def stalled_seconds(self, now=None):
        if self.last_change_at is None:
            return 0.0
        if now is None:
            now = self.clock()
        return max(0.0, float(now - self.last_change_at))

    def is_stalled(self, now=None):
        return self.last_change_at is not None and self.stalled_seconds(now) >= self.stall_timeout

    def snapshot(self, now=None):
        return {
            "session_id": self.session_id,
            "last_tick": self.last_tick,
            "last_snapshot": self.last_snapshot,
            "stalled_seconds": round(self.stalled_seconds(now), 3),
            "observations": self.observations,
            "stall_timeout": self.stall_timeout,
        }


def find_adb(explicit=None):
    """Resolve adb from --adb, STARDEW_ADB, ANDROID_HOME/SDK_ROOT, LOCALAPPDATA or PATH."""
    if explicit:
        return explicit
    env_adb = os.environ.get("STARDEW_ADB")
    if env_adb:
        return env_adb
    on_path = shutil.which("adb")
    if on_path:
        return on_path
    exe = "adb.exe" if os.name == "nt" else "adb"
    roots = []
    for key in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        value = os.environ.get(key)
        if value:
            roots.append(value)
    if os.name == "nt":
        local = os.environ.get("LOCALAPPDATA")
        if local:
            roots.append(os.path.join(local, "Android", "Sdk"))
    home = os.path.expanduser("~")
    roots.append(os.path.join(home, "Android", "Sdk"))
    for root in roots:
        candidate = os.path.join(root, "platform-tools", exe)
        if os.path.isfile(candidate):
            return candidate
    return "adb"


def new_command_id():
    return (
        datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
        + "-"
        + secrets.token_hex(4)
    )


class AdbClient(object):
    """Tiny adb wrapper. Only used for: devices, file read/write, am start (launch)."""

    def __init__(self, serial=None, adb=None, timeout=15.0):
        self.adb = find_adb(adb)
        self.timeout = timeout
        self.serial = serial or self._resolve_single_serial()

    def _run(self, args, input_bytes=None, timeout=None):
        cmd = [self.adb]
        if self.serial:
            cmd += ["-s", self.serial]
        cmd += list(args)
        try:
            proc = subprocess.run(
                cmd,
                input=input_bytes,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                timeout=timeout if timeout is not None else self.timeout,
            )
        except FileNotFoundError:
            raise ControlError("adb executable not found: %s" % self.adb)
        except subprocess.TimeoutExpired:
            raise ControlError("adb command timed out: %s" % " ".join(args[:2]))
        return proc.returncode, proc.stdout, proc.stderr

    def _resolve_single_serial(self):
        try:
            proc = subprocess.run(
                [self.adb, "devices"],
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                timeout=self.timeout,
            )
        except FileNotFoundError:
            raise ControlError("adb executable not found: %s" % self.adb)
        except subprocess.TimeoutExpired:
            raise ControlError("adb devices timed out")
        if proc.returncode != 0:
            raise ControlError(
                "adb devices failed: "
                + proc.stderr.decode("utf-8", "replace").strip()
            )
        devices = []
        for line in proc.stdout.decode("utf-8", "replace").splitlines():
            parts = line.strip().split()
            if len(parts) >= 2 and parts[1] == "device":
                devices.append(parts[0])
        if len(devices) == 1:
            return devices[0]
        if not devices:
            raise ControlError(
                "no adb device in 'device' state; start MuMu and pass --serial <serial>"
            )
        raise ControlError(
            "multiple adb devices connected; pass --serial <serial> explicitly: "
            + ", ".join(devices)
        )

    def read_text(self, remote_path, max_bytes):
        rc, out, err = self._run(["exec-out", "cat", remote_path])
        if rc != 0:
            return None
        if len(out) > max_bytes:
            raise ControlError("remote file is too large: %s" % remote_path)
        return out.decode("utf-8", "replace")

    def write_text_atomic(self, remote_path, text):
        data = text.encode("utf-8")
        if len(data) > MAX_COMMAND_BYTES:
            raise ControlError("command payload is larger than %d bytes" % MAX_COMMAND_BYTES)
        tmp = remote_path + ".tmp"
        script = "cat > %s && mv -f %s %s" % (
            shlex.quote(tmp),
            shlex.quote(tmp),
            shlex.quote(remote_path),
        )
        rc, out, err = self._run(["shell", script], input_bytes=data)
        if rc != 0:
            detail = (err or out).decode("utf-8", "replace").strip()
            raise ControlError(
                "adb write failed for %s: %s" % (remote_path, detail or ("exit %d" % rc))
            )

    def start_activity(self, package=PACKAGE, activity=DEFAULT_ACTIVITY, timeout=30.0):
        """Launch the game activity through Android's activity manager (no input events)."""
        component = package + "/" + activity
        rc, out, err = self._run(["shell", "am", "start", "-W", "-n", component], timeout=timeout)
        text = (out or err).decode("utf-8", "replace").strip()
        if rc != 0:
            raise ControlError("am start failed for %s: %s" % (component, text or ("exit %d" % rc)))
        if "Error:" in text or "Exception" in text:
            raise ControlError("am start reported an error for %s: %s" % (component, text))
        return {"launched": True, "package": package, "activity": activity, "output": text}

    def process_status(self, package=PACKAGE, timeout=5.0):
        """Read-only process probe: {alive: True/False/None, pid, error}."""
        try:
            rc, out, err = self._run(["shell", "pidof", package], timeout=timeout)
        except ControlError as exc:
            return {"alive": None, "pid": None, "error": str(exc)}
        text = (out or b"").decode("utf-8", "replace").strip()
        pids = [int(token) for token in text.split() if token.isdigit()]
        if pids:
            return {"alive": True, "pid": pids[0], "pids": pids}
        detail = (err or b"").decode("utf-8", "replace").strip().lower()
        if rc in (0, 1) and not any(
            marker in detail for marker in ("offline", "not found", "unauthorized", "no devices")
        ):
            return {"alive": False, "pid": None}
        return {"alive": None, "pid": None, "error": detail or ("exit %d" % rc)}

    def force_stop(self, package=PACKAGE, timeout=10.0):
        """Explicit process recovery only: stop the app process; never touches app data."""
        rc, out, err = self._run(["shell", "am", "force-stop", package], timeout=timeout)
        if rc != 0:
            detail = (err or out).decode("utf-8", "replace").strip()
            raise ControlError("am force-stop failed for %s: %s" % (package, detail or ("exit %d" % rc)))
        return {"stopped": True, "package": package}


class MuMuControl(object):
    """Reusable control-layer client bound to one adb serial / MuMu instance."""

    def __init__(self, serial=None, adb=None, remote_ipc=DEFAULT_REMOTE_IPC,
                 timeout=15.0, poll_interval=0.12, stall_timeout=8.0,
                 heartbeat_interval=0.5):
        self.adb = AdbClient(serial=serial, adb=adb, timeout=timeout)
        self.remote_ipc = remote_ipc.rstrip("/")
        self.poll_interval = poll_interval
        self.stall_timeout = stall_timeout
        self.heartbeat_interval = heartbeat_interval

    def _stall_timeout(self):
        value = getattr(self, "stall_timeout", 8.0)
        return None if value is None or float(value) <= 0 else float(value)

    def _heartbeat_interval(self):
        return max(0.05, float(getattr(self, "heartbeat_interval", 0.5)))

    def _new_monitor(self):
        return TickMonitor(stall_timeout=self._stall_timeout() or 8.0)

    def _heartbeat_failure(self, monitor, now=None, command_id=None, action=None):
        diag = monitor.snapshot(now)
        try:
            status = self.adb.process_status()
        except Exception as exc:  # noqa: BLE001 - status uncertainty must not hide the stall
            status = {"alive": None, "pid": None, "error": str(exc)}
        alive = status.get("alive")
        diag["process"] = status
        diag["action"] = action
        label = "action=%s command_id=%s " % (action, command_id) if action or command_id else ""
        detail = ("session=%s last_tick=%s stalled=%.1fs process_alive=%s" %
                  (diag.get("session_id"), diag.get("last_tick"),
                   diag.get("stalled_seconds") or 0.0, alive))
        if alive is False:
            return ProcessLostError(
                "%sgame process is not running (%s)" % (label, detail),
                command_id=command_id, monitor=diag)
        return TickStallError(
            "%sgame Tick stalled while waiting for the in-game bridge (%s)" % (label, detail),
            command_id=command_id, monitor=diag, process_alive=alive)

    def process_status(self):
        """Return {alive, pid} for the game process through read-only `pidof`."""
        return self.adb.process_status()

    def is_process_alive(self):
        return self.process_status().get("alive") is True

    def force_stop_game(self):
        """Explicitly stop the game process without deleting or rewriting any app data."""
        return self.adb.force_stop()

    def restart_game(self, activity=DEFAULT_ACTIVITY, timeout=30.0, stop_settle=5.0):
        """Recover from a dead/stalled process: force-stop, wait for exit, launch again.

        This deliberately does not touch Saves. Callers must treat any in-flight command as
        uncertain and must never replay non-idempotent effects merely because the process was
        restarted.
        """
        self.force_stop_game()
        deadline = time.monotonic() + float(stop_settle)
        status = self.process_status()
        while status.get("alive") is True and time.monotonic() < deadline:
            time.sleep(0.15)
            status = self.process_status()
        launched = self.launch_game(activity=activity, timeout=timeout)
        launched["previousProcess"] = status
        launched["recoveredBy"] = "force-stop-and-launch"
        return launched

    def _remote(self, name):
        return self.remote_ipc + "/" + name

    def _read_json(self, name, max_bytes):
        text = self.adb.read_text(self._remote(name), max_bytes)
        if text is None:
            return None
        if not text.strip():
            return None
        try:
            return json.loads(text)
        except ValueError:
            return None

    def read_state(self):
        """Return the latest real state snapshot as a dict (or raise ControlError)."""
        state = self._read_json("state.json", MAX_STATE_BYTES)
        if state is None:
            raise ControlError(
                "state.json is missing or unreadable at %s; is the game running with "
                "MuMu.Automation deployed and initialized?" % self._remote("state.json")
            )
        if not isinstance(state, dict):
            raise ControlError("state.json is not a JSON object")
        return state

    def read_capabilities(self):
        """Return the mod's supported/unsupported capability catalogue."""
        caps = self._read_json("capabilities.json", MAX_CAPABILITIES_BYTES)
        if not isinstance(caps, dict):
            raise ControlError(
                "capabilities.json is missing or unreadable at %s; "
                "is MuMu.Automation 2.x initialized?" % self._remote("capabilities.json")
            )
        if caps.get("protocol") != PROTOCOL:
            raise ControlError(
                "incompatible capabilities protocol %r (host expects %r); deploy the matching "
                "MuMu.Automation mod" % (caps.get("protocol"), PROTOCOL)
            )
        return caps

    def read_result(self):
        """Return the latest result object or None when absent/unreadable."""
        result = self._read_json("result.json", MAX_RESULT_BYTES)
        return result if isinstance(result, dict) else None

    def launch_game(self, activity=DEFAULT_ACTIVITY, timeout=30.0):
        """Start the game activity with `adb shell am start -W -n <pkg>/<activity>`."""
        return self.adb.start_activity(PACKAGE, activity, timeout=timeout)

    def send_command(self, action, args=None, timeout=10.0, wait=True, command_id=None):
        """Send one high-level action; return the matching result dict when wait=True.

        When wait=False returns the command id string (backward compatible). Pass an explicit
        command_id to make a transport retry idempotent.
        """
        if not isinstance(action, str) or not action or len(action) > 64:
            raise ControlError("action must be a non-empty string (max 64 chars)")
        if args is None:
            args = {}
        if not isinstance(args, dict):
            raise ControlError("args must be a dict")
        if command_id is None:
            command_id = new_command_id()
        elif not isinstance(command_id, str) or not command_id or len(command_id) > 128:
            raise ControlError("command_id must be a string of 1..128 characters")
        session_id = None
        try:
            snapshot = self._read_json("state.json", MAX_STATE_BYTES)
            if isinstance(snapshot, dict) and isinstance(snapshot.get("sessionId"), str):
                session_id = snapshot["sessionId"]
        except ControlError:
            session_id = None
        payload = {
            "schema": COMMAND_SCHEMA,
            "protocol": PROTOCOL,
            "id": command_id,
            "action": action,
            "args": args,
        }
        if session_id:
            payload["session"] = session_id
        text = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        self.adb.write_text_atomic(self._remote("command.json"), text)
        if not wait:
            return command_id
        return self.wait_result(command_id, timeout=timeout, action=action)

    def wait_result(self, command_id, timeout=10.0, action=None):
        """Wait for a result.json record matching command_id (and action when provided)."""
        started = time.monotonic()
        deadline = started + float(timeout)
        last_id = None
        last_error = None
        stall_timeout = self._stall_timeout()
        monitor = self._new_monitor() if stall_timeout else None
        next_heartbeat = started if monitor is not None else deadline + 1.0
        while time.monotonic() < deadline:
            try:
                result = self.read_result()
            except ControlError as exc:
                last_error = exc
                result = None
            if result is not None:
                last_id = result.get("id")
                if last_id == command_id and (action is None or result.get("action") == action):
                    schema = result.get("schema")
                    if schema != RESULT_SCHEMA:
                        raise ControlError(
                            "incompatible result schema %r (host expects %d); deploy the matching "
                            "MuMu.Automation mod" % (schema, RESULT_SCHEMA)
                        )
                    if not isinstance(result.get("ok"), bool) or not isinstance(result.get("code"), str):
                        raise ControlError("malformed result.json (ok/code missing)")
                    return result
            now = time.monotonic()
            if monitor is not None and now >= next_heartbeat:
                try:
                    monitor.observe(self.read_state(), now)
                    last_error = None
                except ControlError as exc:
                    last_error = exc
                if monitor.is_stalled(now):
                    raise self._heartbeat_failure(monitor, now, command_id=command_id, action=action)
                next_heartbeat = now + self._heartbeat_interval()
            remaining = deadline - time.monotonic()
            if remaining > 0:
                time.sleep(min(self.poll_interval, remaining))
        if monitor is not None and monitor.is_stalled(time.monotonic()):
            raise self._heartbeat_failure(monitor, time.monotonic(), command_id=command_id, action=action)
        detail = ""
        if last_error is not None:
            detail = " (last read error: %s)" % last_error
        raise ControlTimeout(
            "timed out after %.1fs waiting for result id=%s action=%s (last result id=%s)%s"
            % (float(timeout), command_id, action, last_id, detail),
            command_id=command_id,
        )

    def recommended_timeout(self, action):
        return RECOMMENDED_TIMEOUTS.get(action, 10.0)

    def action(self, action, args=None, timeout=None, command_id=None):
        if timeout is None:
            timeout = self.recommended_timeout(action)
        return self.send_command(action, args=args, timeout=timeout, wait=True, command_id=command_id)

    def ping(self, timeout=5.0):
        return self.action("ping", args={}, timeout=timeout)

    def load_save(self, save, timeout=90.0, settle_ticks=300, dismiss_menu=True):
        """Load a save through the in-game SaveGame.Load path and make the world playable.

        Steps (all evidence comes from the in-game state snapshot):
          1. Wait for a live title screen: mode=0, TitleMenu is the active menu, no current
             loader is active, and the tick counter is actually advancing for this session.
          2. Let the title screen tick for settle_ticks (default 300) before requesting a load.
             Calling SaveGame.Load too early in the title intro was observed to abort or stall.
          3. Send load_save; if the command was scoped to an older session (STALE_SESSION) or
             the game still reports a transient loader, re-wait for the title and retry.
          4. Wait for mode=3 + hasLoadedGame + a real location/player, then dismiss the stale
             TitleMenu that a direct SaveGame.Load leaves behind via one close_menu call.
        Returns a dict with ok/stage/load/dismiss/state (plus title for diagnostics).
        """
        started = time.monotonic()
        deadline = started + float(timeout)
        last_state = [None]
        title_monitor = self._new_monitor() if self._stall_timeout() else None

        def time_left(minimum=0.1):
            return max(minimum, deadline - time.monotonic())

        def title_ready(state):
            game = state.get("game") or {}
            menu = game.get("activeMenu")
            return (game.get("mode") == 0 and game.get("loaderPresent") is False and
                    isinstance(menu, str) and menu.endswith("TitleMenu"))

        def wait_title(require_settle):
            prev = None
            anchor = None
            while time.monotonic() < deadline:
                try:
                    state = self.read_state()
                except ControlError:
                    time.sleep(self.poll_interval)
                    continue
                last_state[0] = state
                now = time.monotonic()
                if title_monitor is not None:
                    title_monitor.observe(state, now)
                    if title_ready(state) and title_monitor.is_stalled(now):
                        raise self._heartbeat_failure(title_monitor, now, action="load_save")
                if not title_ready(state):
                    prev = None
                    time.sleep(self.poll_interval)
                    continue
                tick = state.get("tick")
                if isinstance(tick, int):
                    if (prev is not None and prev.get("sessionId") == state.get("sessionId") and
                            isinstance(prev.get("tick"), int) and tick > prev.get("tick")):
                        if anchor is None:
                            anchor = tick
                        if not require_settle or settle_ticks <= 0 or tick - anchor >= settle_ticks:
                            return state
                    prev = state
                time.sleep(min(self.poll_interval, 0.25))
            raise ControlTimeout(
                "timed out waiting for a live title screen ready for load_save (last tick=%s, session=%s)"
                % (None if not last_state[0] else last_state[0].get("tick"),
                   None if not last_state[0] else last_state[0].get("sessionId")))

        def world_ready(state):
            game = state.get("game") or {}
            world = state.get("world") or {}
            player = state.get("player") or {}
            return (game.get("mode") == 3 and game.get("hasLoadedGame") is True and
                    world.get("locationPresent") is True and player.get("present") is True)

        title_state = None
        load_result = None
        state = None
        for attempt in range(3):
            title_state = wait_title(require_settle=(attempt == 0 and settle_ticks > 0))
            load_result = self.action("load_save", {"save": save}, timeout=min(10.0, time_left()))
            if load_result.get("ok"):
                break
            code = load_result.get("code")
            message = str(load_result.get("message") or "").lower()
            if attempt < 2 and (code == "STALE_SESSION" or
                                (code == "PRECONDITION_FAILED" and "loaderpresent=true" in message)):
                time.sleep(0.3)
                continue
            return {"ok": False, "stage": "load_request", "title": title_state,
                    "load": load_result, "dismiss": None, "state": last_state[0]}
        if not load_result or not load_result.get("ok"):
            return {"ok": False, "stage": "load_request", "title": title_state,
                    "load": load_result, "dismiss": None, "state": last_state[0]}

        state = self.wait_for_state(world_ready, timeout=time_left())
        dismiss = None
        menu = (state.get("game") or {}).get("activeMenu")
        if dismiss_menu and isinstance(menu, str) and menu.endswith("TitleMenu"):
            dismiss = self.action("close_menu", {}, timeout=min(10.0, time_left()))
            if not dismiss.get("ok"):
                return {"ok": False, "stage": "dismiss_title_menu", "title": title_state,
                        "load": load_result, "dismiss": dismiss, "state": state}

            def menu_left_title(s):
                active = (s.get("game") or {}).get("activeMenu")
                return not (isinstance(active, str) and active.endswith("TitleMenu"))

            try:
                state = self.wait_for_state(menu_left_title, timeout=min(5.0, time_left()))
            except TickStallError:
                raise
            except ControlTimeout:
                pass
        return {"ok": True, "stage": "loaded", "title": title_state, "load": load_result,
                "dismiss": dismiss, "state": state}

    def wait_for_state(self, predicate=None, timeout=10.0, min_snapshot=None, poll_interval=None):
        """Poll state.json until predicate(state) is true (or raise ControlTimeout).

        min_snapshot can require snapshotVersion >= N (e.g. to skip a stale snapshot written
        before an async action). The predicate is called only for fresh-enough snapshots.
        """
        if predicate is not None and not callable(predicate):
            raise ControlError("predicate must be callable or None")
        interval = self.poll_interval if poll_interval is None else float(poll_interval)
        deadline = time.monotonic() + float(timeout)
        last_exc = None
        last_snapshot = None
        monitor = self._new_monitor() if self._stall_timeout() else None
        while time.monotonic() < deadline:
            try:
                state = self.read_state()
            except ControlError as exc:
                last_exc = exc
                time.sleep(interval)
                continue
            last_exc = None
            now = time.monotonic()
            if monitor is not None:
                monitor.observe(state, now)
                if monitor.is_stalled(now):
                    raise self._heartbeat_failure(monitor, now)
            last_snapshot = state.get("snapshotVersion")
            fresh = True
            if min_snapshot is not None:
                fresh = isinstance(last_snapshot, int) and last_snapshot >= min_snapshot
            if fresh and (predicate is None or bool(predicate(state))):
                return state
            time.sleep(interval)
        if monitor is not None and monitor.is_stalled(time.monotonic()):
            raise self._heartbeat_failure(monitor, time.monotonic())
        detail = " (last read error: %s)" % last_exc if last_exc is not None else ""
        raise ControlTimeout(
            "timed out after %.1fs waiting for state predicate (last snapshotVersion=%s)%s"
            % (float(timeout), last_snapshot, detail)
        )


def parse_typed_arg(text):
    """Parse --arg key=value value: JSON scalars/containers when possible, else string."""
    try:
        return json.loads(text)
    except ValueError:
        return text


def parse_action_args(arg_pairs, args_json):
    args = {}
    if args_json:
        try:
            parsed = json.loads(args_json)
        except ValueError as exc:
            raise ControlError("--args-json is not valid JSON: %s" % exc)
        if not isinstance(parsed, dict):
            raise ControlError("--args-json must decode to a JSON object")
        args.update(parsed)
    for item in arg_pairs or []:
        if "=" not in item:
            raise ControlError("--arg must be key=value, got: %s" % item)
        key, value = item.split("=", 1)
        key = key.strip()
        if not key:
            raise ControlError("--arg key must not be empty")
        args[key] = parse_typed_arg(value)
    return args


def build_parser():
    parser = argparse.ArgumentParser(
        prog="mumu_control.py",
        description="Control MuMu.Automation through real game state/API (file IPC over adb).",
    )
    parser.add_argument("--serial", help="adb serial of the MuMu device (e.g. 127.0.0.1:16384)")
    parser.add_argument("--adb", help="path to adb executable (auto-detected otherwise)")
    parser.add_argument("--remote-ipc", default=DEFAULT_REMOTE_IPC,
                        help="remote MuMu.Automation ipc directory")
    parser.add_argument("--adb-timeout", type=float, default=15.0,
                        help="timeout for one adb command in seconds")
    parser.add_argument("--poll-interval", type=float, default=0.12,
                        help="result polling interval in seconds")
    parser.add_argument("--raw", action="store_true", help="print compact JSON")
    sub = parser.add_subparsers(dest="command", required=True)

    p_state = sub.add_parser("state", help="print the latest real game state snapshot")
    p_state.add_argument("--raw", dest="raw_after", action="store_true",
                         help="print compact JSON (same as global --raw)")

    p_caps = sub.add_parser("capabilities", help="print the mod's capability catalogue")
    p_caps.add_argument("--raw", dest="raw_after", action="store_true",
                        help="print compact JSON (same as global --raw)")

    p_ping = sub.add_parser("ping", help="check that the in-game bridge answers")
    p_ping.add_argument("--raw", dest="raw_after", action="store_true",
                        help="print compact JSON (same as global --raw)")

    p_launch = sub.add_parser("launch", help="start the game activity through adb shell am start")
    p_launch.add_argument("--activity", default=DEFAULT_ACTIVITY,
                          help="launch activity relative to the package (default .MainActivity)")
    p_launch.add_argument("--raw", dest="raw_after", action="store_true",
                          help="print compact JSON (same as global --raw)")

    p_load_save = sub.add_parser("load-save",
                                 help="load a save, wait for the world, and dismiss a stale TitleMenu")
    p_load_save.add_argument("save", help="save folder name (exact on-device folder name)")
    p_load_save.add_argument("--timeout", type=float, default=90.0,
                             help="seconds allowed for loading + title-menu dismissal")
    p_load_save.add_argument("--raw", dest="raw_after", action="store_true",
                             help="print compact JSON (same as global --raw)")

    action = sub.add_parser("action", help="execute one high-level action")
    action.add_argument("--raw", dest="raw_after", action="store_true",
                        help="print compact JSON (same as global --raw)")
    action.add_argument("action", help="action name (see capabilities or Mod/MuMu.Automation/README.md)")
    action.add_argument("--arg", action="append", default=[],
                        help="key=value argument (repeatable; value parsed as JSON when possible)")
    action.add_argument("--args-json", default="",
                        help="JSON object with action arguments (merged before --arg)")
    action.add_argument("--timeout", type=float, default=None,
                        help="seconds to wait for the matching result (default: action-specific, e.g. 90 for load_save)")
    action.add_argument("--command-id", default=None,
                        help="explicit idempotency id (reusing an executed id never re-executes)")
    return parser


def print_json(value, compact=False):
    if compact:
        sys.stdout.write(json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n")
    else:
        sys.stdout.write(json.dumps(value, ensure_ascii=False, indent=2) + "\n")


def main(argv=None):
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        compact = bool(args.raw or getattr(args, "raw_after", False))
        control = MuMuControl(
            serial=args.serial,
            adb=args.adb,
            remote_ipc=args.remote_ipc,
            timeout=args.adb_timeout,
            poll_interval=args.poll_interval,
        )
        if args.command == "state":
            print_json(control.read_state(), compact=compact)
            return 0
        if args.command == "capabilities":
            print_json(control.read_capabilities(), compact=compact)
            return 0
        if args.command == "ping":
            result = control.ping()
            print_json(result, compact=compact)
            return 0 if result.get("ok") else 3
        if args.command == "launch":
            print_json(control.launch_game(activity=args.activity), compact=compact)
            return 0
        if args.command == "load-save":
            result = control.load_save(args.save, timeout=args.timeout)
            print_json(result, compact=compact)
            return 0 if result.get("ok") else 3
        if args.command == "action":
            action_args = parse_action_args(args.arg, args.args_json)
            timeout = args.timeout if args.timeout is not None else control.recommended_timeout(args.action)
            result = control.action(args.action, action_args, timeout=timeout,
                                    command_id=args.command_id)
            print_json(result, compact=compact)
            return 0 if result.get("ok") else 3
        parser.error("unknown command")
    except TickStallError as exc:
        sys.stderr.write("TICK_STALL: %s\n" % exc)
        return 4
    except ProcessLostError as exc:
        sys.stderr.write("PROCESS_LOST: %s\n" % exc)
        return 5
    except ControlTimeout as exc:
        sys.stderr.write("TIMEOUT: %s\n" % exc)
        return 4
    except ControlError as exc:
        sys.stderr.write("ERROR: %s\n" % exc)
        return 2


if __name__ == "__main__":
    sys.exit(main())
