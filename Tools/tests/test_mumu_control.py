#!/usr/bin/env python3
"""Offline tests for Tools/mumu_control.py and its fake-adb transport (protocol 2).

No real adb, device or game is needed: a tiny fake adb executable maps the remote IPC path
to a local sandbox directory and simulates the in-game mod writing result.json.

Usage (repo root):
    python Tools/tests/test_mumu_control.py

Exit code 0 = every check passed.
"""

import json
import os
import shutil
import subprocess
import sys
import tempfile
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
TOOLS = os.path.join(ROOT, "Tools")
CLIENT = os.path.join(TOOLS, "mumu_control.py")
sys.path.insert(0, TOOLS)
import mumu_control  # noqa: E402

RESULTS = []


def check(name, ok, detail=""):
    RESULTS.append((name, bool(ok), detail))
    print("%s %-44s %s" % ("PASS" if ok else "FAIL", name, detail))
    return bool(ok)


FAKE_ADB = r'''import json
import os
import shlex
import sys

ROOT = os.environ["FAKE_ADB_ROOT"]
PREFIX = "/sdcard/Android/data/com.chucklefish.stardewvalley/files/Mods/MuMu.Automation/ipc/"


def local_path(remote):
    if not remote.startswith(PREFIX):
        raise SystemExit(3)
    rel = remote[len(PREFIX):]
    if not rel or "/" in rel or "\\" in rel or ".." in rel:
        raise SystemExit(3)
    return os.path.join(ROOT, rel)


def auto_result(path):
    command_path = os.path.join(ROOT, "command.json")
    if not os.path.exists(command_path):
        return
    try:
        with open(command_path, "r", encoding="utf-8") as fh:
            payload = json.load(fh)
    except ValueError:
        payload = None
    if not isinstance(payload, dict):
        return
    existing = None
    if os.path.exists(path):
        try:
            with open(path, "r", encoding="utf-8") as fh:
                existing = json.load(fh)
        except ValueError:
            existing = None
    if isinstance(existing, dict) and existing.get("id") == payload.get("id"):
        return
    action = payload.get("action", "")
    if action == "timeout":
        raise SystemExit(1)
    ok = action not in ("fail", "unknown_fail")
    schema = int(os.environ.get("FAKE_ADB_RESULT_SCHEMA", "2"))
    result = {
        "schema": schema,
        "protocol": "mumu-automation/2",
        "id": payload.get("id"),
        "action": action,
        "ok": ok,
        "code": "OK" if ok else ("UNKNOWN_ACTION" if action == "unknown_fail" else "E_TEST"),
        "message": "fake",
        "data": {"action": action, "args": payload.get("args", {})},
        "duplicate": False,
        "startedTick": 1,
        "tick": 2,
        "completedAt": "2026-01-01T00:00:00Z",
        "state": {"schema": 2, "protocol": "mumu-automation/2", "tick": 2},
    }
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(result, fh, ensure_ascii=False, separators=(",", ":"))


def main():
    args = sys.argv[1:]
    if len(args) >= 2 and args[0] == "-s":
        args = args[2:]
    if not args:
        raise SystemExit(2)
    cmd = args[0]
    if cmd == "devices":
        sys.stdout.write("List of devices attached\nemu-test-1\tdevice\n")
        return 0
    if cmd == "exec-out":
        if len(args) < 3 or args[1] != "cat":
            raise SystemExit(2)
        remote = args[2]
        path = local_path(remote)
        if os.path.basename(remote) == "result.json" and os.environ.get("FAKE_ADB_AUTO") == "1":
            auto_result(path)
        if not os.path.exists(path):
            raise SystemExit(1)
        with open(path, "rb") as fh:
            sys.stdout.buffer.write(fh.read())
        return 0
    if cmd == "shell":
        script = " ".join(args[1:])
        tokens = shlex.split(script)
        if tokens[:3] == ["am", "start", "-W"]:
            if os.environ.get("FAKE_ADB_AM_FAIL") == "1":
                sys.stdout.write("Error: Activity not started\n")
                return 1
            with open(os.path.join(ROOT, "launch.txt"), "w", encoding="utf-8") as fh:
                fh.write(script)
            sys.stdout.write("Starting: Intent { cmp=%s }\nStatus: ok\n" % tokens[-1])
            return 0
        if len(tokens) < 8 or tokens[0] != "cat" or tokens[1] != ">" or tokens[4] != "mv":
            raise SystemExit(4)
        tmp = local_path(tokens[2])
        dest = local_path(tokens[-1])
        data = sys.stdin.buffer.read()
        with open(tmp, "wb") as fh:
            fh.write(data)
        os.replace(tmp, dest)
        return 0
    raise SystemExit(5)


if __name__ == "__main__":
    sys.exit(main())
'''


def make_fake_adb(work):
    device_root = os.path.join(work, "device")
    os.makedirs(device_root, exist_ok=True)
    script = os.path.join(work, "fake_adb.py")
    with open(script, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(FAKE_ADB)
    if os.name == "nt":
        wrapper = os.path.join(work, "fake_adb.cmd")
        with open(wrapper, "w", encoding="ascii", newline="\r\n") as fh:
            fh.write('@echo off\r\n"%s" "%s" %%*\r\nexit /b %%ERRORLEVEL%%\r\n'
                     % (sys.executable, script))
    else:
        wrapper = os.path.join(work, "fake_adb")
        with open(wrapper, "w", encoding="utf-8", newline="\n") as fh:
            fh.write('#!/bin/sh\nexec "%s" "%s" "$@"\n' % (sys.executable, script))
        os.chmod(wrapper, 0o755)
    return wrapper, device_root


def run_cli(args, env):
    proc = subprocess.run(
        [sys.executable, CLIENT] + args,
        cwd=ROOT,
        env=env,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=30,
    )
    return proc.returncode, proc.stdout, proc.stderr


def main():
    base = os.environ.get("MUMU_CONTROL_TEST_WORK")
    if base:
        os.makedirs(base, exist_ok=True)
        work = tempfile.mkdtemp(prefix="run-", dir=base)
    else:
        work = tempfile.mkdtemp(prefix="mumu-control-")
    fake, device_root = make_fake_adb(work)
    env = dict(os.environ)
    env["FAKE_ADB_ROOT"] = device_root
    env["FAKE_ADB_AUTO"] = "1"
    os.environ["FAKE_ADB_ROOT"] = device_root
    os.environ["FAKE_ADB_AUTO"] = "1"

    state = {
        "schema": 2,
        "protocol": "mumu-automation/2",
        "sessionId": "sess-test-1",
        "snapshotVersion": 7,
        "mod": "MuMu.Automation",
        "tick": 42,
        "bound": True,
        "coreReady": True,
        "game": {"mode": 3, "modeName": "playing", "hasLoadedGame": True},
        "world": {"location": "Farm", "year": 1, "season": 0, "dayOfMonth": 1, "timeOfDay": 600},
        "player": {"present": True, "tileX": 10, "tileY": 12, "money": 500},
    }
    with open(os.path.join(device_root, "state.json"), "w", encoding="utf-8") as fh:
        json.dump(state, fh)
    capabilities = {
        "schema": 2,
        "protocol": "mumu-automation/2",
        "mod": "MuMu.Automation",
        "modVersion": "2.1.0",
        "supportedCount": 29,
        "unsupportedCount": 9,
        "supported": ["ping", "walk_to"],
        "unsupported": {"fish": "not implemented"},
    }
    with open(os.path.join(device_root, "capabilities.json"), "w", encoding="utf-8") as fh:
        json.dump(capabilities, fh)

    # 1. Python API read_state + auto serial detection via fake adb devices.
    try:
        control = mumu_control.MuMuControl(serial=None, adb=fake, timeout=5)
        got = control.read_state()
        check("api_state_roundtrip", got.get("snapshotVersion") == 7 and
              got.get("world", {}).get("location") == "Farm" and
              control.adb.serial == "emu-test-1",
              "serial=%s tick=%s" % (control.adb.serial, got.get("tick")))
    except Exception as exc:  # noqa: BLE001
        check("api_state_roundtrip", False, repr(exc))
        control = None

    if control is not None:
        # 2. Capabilities API reads capabilities.json and checks protocol.
        try:
            caps = control.read_capabilities()
            check("api_capabilities", caps.get("supportedCount") == 29 and caps.get("protocol") == "mumu-automation/2")
        except Exception as exc:  # noqa: BLE001
            check("api_capabilities", False, repr(exc))

        # 3. Action waits for matching result id + uses schema 2 payload / validates args.
        try:
            result = control.action("set_time", {"time": 600}, timeout=3)
            with open(os.path.join(device_root, "command.json"), "r", encoding="utf-8") as fh:
                sent = json.load(fh)
            check("api_action_waits_result", result.get("ok") is True and
                  result.get("schema") == 2 and result.get("action") == "set_time" and
                  result.get("data", {}).get("args", {}).get("time") == 600 and
                  sent.get("schema") == 2 and sent.get("protocol") == "mumu-automation/2" and
                  sent.get("session") == "sess-test-1" and
                  sent.get("args", {}).get("time") == 600,
                  "id=%s code=%s" % (result.get("id"), result.get("code")))
        except Exception as exc:  # noqa: BLE001
            check("api_action_waits_result", False, repr(exc))

        # 4. Explicit idempotency command_id is written unchanged.
        try:
            result = control.action("add_money", {"delta": 5}, timeout=3, command_id="fixed-idem-1")
            with open(os.path.join(device_root, "command.json"), "r", encoding="utf-8") as fh:
                sent = json.load(fh)
            check("api_explicit_command_id", result.get("id") == "fixed-idem-1" and sent.get("id") == "fixed-idem-1" and
                  result.get("action") == "add_money")
        except Exception as exc:  # noqa: BLE001
            check("api_explicit_command_id", False, repr(exc))

        # 5. wait_for_state predicate + min_snapshot.
        try:
            fresh = control.wait_for_state(lambda s: s.get("game", {}).get("mode") == 3, timeout=1, min_snapshot=7)
            check("api_wait_for_state", fresh.get("snapshotVersion") == 7)
        except Exception as exc:  # noqa: BLE001
            check("api_wait_for_state", False, repr(exc))
        try:
            control.wait_for_state(lambda s: False, timeout=0.25)
            check("api_wait_for_state_timeout", False, "expected ControlTimeout")
        except mumu_control.ControlTimeout:
            check("api_wait_for_state_timeout", True, "ControlTimeout raised")
        except Exception as exc:  # noqa: BLE001
            check("api_wait_for_state_timeout", False, repr(exc))

    # 6. CLI state reads real state file.
    rc, out, err = run_cli(["--serial", "emu-test-1", "--adb", fake, "state"], env)
    ok = rc == 0
    if ok:
        try:
            parsed = json.loads(out)
            ok = parsed.get("world", {}).get("location") == "Farm" and parsed.get("snapshotVersion") == 7
        except ValueError:
            ok = False
    check("cli_state", ok, "rc=%d err=%s" % (rc, err.strip()[:80]))

    # 7. CLI capabilities.
    rc, out, err = run_cli(["--serial", "emu-test-1", "--adb", fake, "capabilities"], env)
    ok = rc == 0
    if ok:
        try:
            parsed = json.loads(out)
            ok = parsed.get("supportedCount") == 29 and parsed.get("protocol") == "mumu-automation/2"
        except ValueError:
            ok = False
    check("cli_capabilities", ok, "rc=%d err=%s" % (rc, err.strip()[:80]))

    # 8. CLI action with --arg coerce + --args-json merge + --timeout + --command-id.
    rc, out, err = run_cli(
        ["--serial", "emu-test-1", "--adb", fake, "action", "set_time",
         "--args-json", '{"x":1}', "--arg", "time=600", "--arg", "flag=true",
         "--raw", "--timeout", "3", "--command-id", "cli-idem-1"], env)
    ok = rc == 0
    if ok:
        try:
            parsed = json.loads(out)
            with open(os.path.join(device_root, "command.json"), "r", encoding="utf-8") as fh:
                sent = json.load(fh)
            args = sent.get("args", {})
            ok = (parsed.get("ok") is True and parsed.get("id") == "cli-idem-1" and
                  sent.get("id") == "cli-idem-1" and args.get("time") == 600 and
                  args.get("x") == 1 and args.get("flag") is True)
        except (ValueError, OSError):
            ok = False
    check("cli_action_args_and_wait", ok, "rc=%d err=%s" % (rc, err.strip()[:80]))

    # 9. CLI action failure exits 3.
    rc, out, err = run_cli(
        ["--serial", "emu-test-1", "--adb", fake, "action", "fail",
         "--raw", "--timeout", "3"], env)
    ok = rc == 3
    if ok:
        try:
            parsed = json.loads(out)
            ok = parsed.get("ok") is False and parsed.get("code") == "E_TEST"
        except ValueError:
            ok = False
    check("cli_action_failure_exit3", ok, "rc=%d" % rc)

    # 10. Python API timeout carries the command id; explicit command id is preserved.
    try:
        control2 = mumu_control.MuMuControl(serial="emu-test-1", adb=fake, timeout=5, poll_interval=0.05)
        try:
            control2.action("timeout", timeout=0.35, command_id="timeout-id-1")
            check("api_action_timeout", False, "expected ControlTimeout")
        except mumu_control.ControlTimeout as exc:
            with open(os.path.join(device_root, "command.json"), "r", encoding="utf-8") as fh:
                sent = json.load(fh)
            check("api_action_timeout", exc.command_id == "timeout-id-1" and sent.get("id") == "timeout-id-1",
                  "command_id=%s" % exc.command_id)
    except Exception as exc:  # noqa: BLE001
        check("api_action_timeout", False, repr(exc))

    # 11. CLI timeout exits 4.
    rc, out, err = run_cli(
        ["--serial", "emu-test-1", "--adb", fake, "action", "timeout",
         "--timeout", "0.35"], env)
    check("cli_timeout_exit4", rc == 4 and "TIMEOUT" in err, "rc=%d" % rc)

    # 12. Missing state file produces ControlError / CLI exit 2 (then restore).
    state_path = os.path.join(device_root, "state.json")
    os.replace(state_path, os.path.join(work, "state.moved.json"))
    rc, out, err = run_cli(["--serial", "emu-test-1", "--adb", fake, "state"], env)
    check("cli_missing_state_exit2", rc == 2 and "ERROR" in err, "rc=%d" % rc)
    os.replace(os.path.join(work, "state.moved.json"), state_path)

    # 13. Argument parser rejects non-object --args-json and bad --arg.
    try:
        mumu_control.parse_action_args([], "[1,2]")
        check("args_json_must_be_object", False, "accepted array")
    except mumu_control.ControlError:
        check("args_json_must_be_object", True, "rejected array")
    try:
        mumu_control.parse_action_args(["no_equals"], "")
        check("arg_requires_equals", False, "accepted bare token")
    except mumu_control.ControlError:
        check("arg_requires_equals", True, "rejected bare token")

    # 14. Repository manifest is valid and declares version 2.1.0 + framework >= 1.1.0.
    manifest_path = os.path.join(ROOT, "Mod", "MuMu.Automation", "manifest.json")
    try:
        with open(manifest_path, "r", encoding="utf-8") as fh:
            manifest = json.load(fh)
        ok = (manifest.get("schemaVersion") == 1 and
              manifest.get("id") == "MuMu.Automation" and
              manifest.get("version") == "2.1.0" and
              manifest.get("entryAssembly") == "MuMu.Automation.dll" and
              manifest.get("entryType") == "MuMu.Automation.AutomationEntry" and
              manifest.get("frameworkVersion") == ">=1.1.0")
    except (OSError, ValueError) as exc:
        ok = False
        manifest = {"error": str(exc)}
    check("mod_manifest_contract", ok, str(manifest.get("id", "?")))

    # 15. Capabilities protocol mismatch is rejected by the host.
    caps_path = os.path.join(device_root, "capabilities.json")
    with open(caps_path, "w", encoding="utf-8") as fh:
        json.dump({"schema": 1, "protocol": "mumu-automation/1", "supportedCount": 9}, fh)
    try:
        use = mumu_control.MuMuControl(serial="emu-test-1", adb=fake, timeout=5)
        try:
            use.read_capabilities()
            check("capabilities_protocol_mismatch_rejected", False, "accepted protocol 1")
        except mumu_control.ControlError as exc:
            check("capabilities_protocol_mismatch_rejected", "incompatible" in str(exc), str(exc)[:60])
    finally:
        with open(caps_path, "w", encoding="utf-8") as fh:
            json.dump(capabilities, fh)

    # 16. Result schema mismatch is rejected by the host.
    os.environ["FAKE_ADB_RESULT_SCHEMA"] = "1"
    env_old_schema = dict(env)
    env_old_schema["FAKE_ADB_RESULT_SCHEMA"] = "1"
    try:
        use = mumu_control.MuMuControl(serial="emu-test-1", adb=fake, timeout=5, poll_interval=0.05)
        try:
            use.action("ping", timeout=1)
            check("result_schema_mismatch_rejected", False, "accepted schema 1")
        except mumu_control.ControlError as exc:
            check("result_schema_mismatch_rejected", "incompatible result schema" in str(exc), str(exc)[:60])
    finally:
        os.environ.pop("FAKE_ADB_RESULT_SCHEMA", None)

    # 17. launch Game activity uses `am start -W -n pkg/activity` only.
    try:
        use = mumu_control.MuMuControl(serial="emu-test-1", adb=fake, timeout=5)
        launched = use.launch_game()
        with open(os.path.join(device_root, "launch.txt"), "r", encoding="utf-8") as fh:
            script = fh.read()
        check("api_launch_activity", launched.get("launched") is True and
              script.strip() == "am start -W -n com.chucklefish.stardewvalley/.MainActivity", script.strip())
    except Exception as exc:  # noqa: BLE001
        check("api_launch_activity", False, repr(exc))
    rc, out, err = run_cli(["--serial", "emu-test-1", "--adb", fake, "launch", "--raw"], env)
    ok = rc == 0
    if ok:
        try:
            parsed = json.loads(out)
            ok = parsed.get("launched") is True and parsed.get("package") == "com.chucklefish.stardewvalley"
        except ValueError:
            ok = False
    check("cli_launch_activity", ok, "rc=%d err=%s" % (rc, err.strip()[:60]))

    # 18. launch reports am start errors as ControlError (CLI exit 2).
    use = mumu_control.MuMuControl(serial="emu-test-1", adb=fake, timeout=5)
    env_am_fail = dict(env)
    env_am_fail["FAKE_ADB_AM_FAIL"] = "1"
    rc, out, err = run_cli(["--serial", "emu-test-1", "--adb", fake, "launch"], env_am_fail)
    check("cli_launch_failure_exit2", rc == 2 and "ERROR" in err, "rc=%d" % rc)

    # 19. load_save helper: sends load_save, waits for loaded world, dismisses stale TitleMenu.
    def make_sim(states, read_states):
        sim = object.__new__(mumu_control.MuMuControl)
        sim.poll_interval = 0.01
        calls = []
        pending = list(states)
        reads = list(read_states)
        def fake_read_state():
            if len(reads) > 1:
                return reads.pop(0)
            return reads[0]
        def fake_action(action, args=None, timeout=None, command_id=None):
            calls.append((action, args, timeout))
            if action == "load_save":
                return {"ok": True, "id": "sim-load", "action": "load_save", "code": "OK",
                        "data": {"save": (args or {}).get("save"), "requested": True, "async": True}}
            if action == "close_menu":
                return {"ok": True, "id": "sim-close", "action": "close_menu", "code": "OK",
                        "data": {"changed": True, "previousMenu": "StardewValley.Menus.TitleMenu"}}
            raise AssertionError("unexpected action " + action)
        def fake_wait(predicate, timeout=10.0, min_snapshot=None, poll_interval=None):
            while pending:
                s = pending.pop(0)
                if predicate is None or predicate(s):
                    return s
            raise mumu_control.ControlTimeout("simulated state timeout")
        sim.action = fake_action
        sim.wait_for_state = fake_wait
        sim.read_state = fake_read_state
        return sim, calls

    title_menu_state = {"game": {"mode": 3, "hasLoadedGame": True, "activeMenu": "StardewValley.Menus.TitleMenu"},
                         "world": {"locationPresent": True, "location": "FarmHouse"},
                         "player": {"present": True, "tileX": 9, "tileY": 9}}
    cleared_state = {"game": {"mode": 3, "hasLoadedGame": True, "activeMenu": None},
                     "world": {"locationPresent": True, "location": "FarmHouse"},
                     "player": {"present": True, "tileX": 9, "tileY": 9}}
    title_ready_1 = {"sessionId": "s1", "tick": 10, "game": {"mode": 0, "loaderPresent": False,
                      "activeMenu": "StardewValley.Menus.TitleMenu"}}
    title_ready_2 = {"sessionId": "s1", "tick": 11, "game": {"mode": 0, "loaderPresent": False,
                      "activeMenu": "StardewValley.Menus.TitleMenu"}}
    sim, calls = make_sim([title_menu_state, cleared_state], [title_ready_1, title_ready_2])
    res = sim.load_save("B3Farm_457885503", timeout=5, settle_ticks=0)
    check("api_load_save_helper", res.get("ok") is True and res.get("stage") == "loaded" and
          res.get("dismiss") is not None and res.get("state", {}).get("game", {}).get("activeMenu") is None and
          [c[0] for c in calls] == ["load_save", "close_menu"],
          "calls=%s" % [c[0] for c in calls])

    sim, calls = make_sim([cleared_state], [title_ready_1, title_ready_2])
    res = sim.load_save("B3Farm_457885503", timeout=5, settle_ticks=0)
    check("api_load_save_helper_no_dismiss_needed", res.get("ok") is True and res.get("dismiss") is None and
          [c[0] for c in calls] == ["load_save"], "calls=%s" % [c[0] for c in calls])

    # 20. load_save request transport stall is surfaced immediately and never retried.
    sim, calls = make_sim([cleared_state], [title_ready_1, title_ready_2])
    def stalled_action(action, args=None, timeout=None, command_id=None):
        calls.append((action, args, timeout))
        raise mumu_control.TickStallError(
            "simulated tick stall",
            command_id=command_id or "stalled-load",
            monitor={"session_id": "s1", "last_tick": 11, "stalled_seconds": 8.0},
            process_alive=True,
        )
    sim.action = stalled_action
    try:
        sim.load_save("AutoTestFarm_20261226", timeout=5, settle_ticks=0)
        check("load_save_request_tick_stall_propagates", False, "swallowed TickStallError")
    except mumu_control.TickStallError as exc:
        check("load_save_request_tick_stall_propagates", len(calls) == 1 and exc.last_tick == 11,
              "calls=%d last_tick=%s" % (len(calls), exc.last_tick))

    # 21. load_save world-wait tick stall propagates as TickStallError (not plain timeout/retry).
    sim, calls = make_sim([cleared_state], [title_ready_1, title_ready_2])
    def stalled_wait(predicate, timeout=10.0, min_snapshot=None, poll_interval=None):
        raise mumu_control.TickStallError(
            "simulated world-load stall", command_id="sim-load",
            monitor={"session_id": "s1", "last_tick": 12, "stalled_seconds": 8.0}, process_alive=True)
    sim.wait_for_state = stalled_wait
    try:
        sim.load_save("AutoTestFarm_20261226", timeout=5, settle_ticks=0)
        check("load_save_world_tick_stall_propagates", False, "swallowed TickStallError")
    except mumu_control.TickStallError:
        check("load_save_world_tick_stall_propagates", [c[0] for c in calls] == ["load_save"])

    # 22. TickMonitor only treats strictly newer ticks in the same session as progress.
    monitor = mumu_control.TickMonitor(stall_timeout=3.0, clock=lambda: 0.0)
    monitor.observe({"sessionId": "s1", "tick": 100, "snapshotVersion": 1}, now=0.0)
    same = monitor.observe({"sessionId": "s1", "tick": 100, "snapshotVersion": 2}, now=2.0)
    monitor.observe({"sessionId": "s1", "tick": 115, "snapshotVersion": 3}, now=3.0)
    stalled_old = monitor.is_stalled(5.9)
    reset = monitor.observe({"sessionId": "s2", "tick": 1, "snapshotVersion": 1}, now=6.0)
    check("tick_monitor_strict_progress_and_session_reset",
          same is False and not stalled_old and reset is True and not monitor.is_stalled(8.9),
          "last_tick=%s last_session=%s" % (monitor.last_tick, monitor.session_id))

    # 23. Explicit process restart force-stops and waits for exit before launch.
    class RestartAdb:
        def __init__(self):
            self.serial = "emu-test-1"
            self.events = []
            self.alive_reads = 0
        def force_stop(self):
            self.events.append("force_stop")
            return {"stopped": True}
        def process_status(self):
            self.alive_reads += 1
            alive = self.alive_reads < 2
            self.events.append("status:%s" % alive)
            return {"alive": alive, "pid": 5 if alive else None}
    restart = object.__new__(mumu_control.MuMuControl)
    restart.adb = RestartAdb()
    def fake_launch(**kwargs):
        restart.adb.events.append("launch")
        return {"launched": True, "package": "com.chucklefish.stardewvalley"}
    restart.launch_game = fake_launch
    result = restart.restart_game()
    check("restart_game_force_stop_wait_launch",
          result.get("launched") is True and result.get("recoveredBy") == "force-stop-and-launch" and
          restart.adb.events[0] == "force_stop" and restart.adb.events[-1] == "launch" and
          "status:False" in restart.adb.events,
          "events=%s" % restart.adb.events)

    # 24. wait_result keeps waiting normally while Tick advances, then returns the real result.
    class AliveControl:
        def __init__(self):
            self.t0 = time.monotonic()
        def read_result(self):
            if time.monotonic() - self.t0 > 0.22:
                return {"schema": 2, "protocol": "mumu-automation/2", "id": "slow-ok", "action": "walk_to",
                        "ok": True, "code": "OK", "data": {}, "state": {"tick": 5}}
            return None
        def read_state(self):
            return {"sessionId": "s1", "tick": int((time.monotonic() - self.t0) * 100)}
        def process_status(self):
            return {"alive": True, "pid": 5}
    slow = object.__new__(mumu_control.MuMuControl)
    slow.adb = AliveControl()
    slow.poll_interval = 0.02
    slow.stall_timeout = 0.12
    slow.heartbeat_interval = 0.02
    slow.read_result = slow.adb.read_result
    slow.read_state = slow.adb.read_state
    slow.process_status = slow.adb.process_status
    try:
        got = slow.wait_result("slow-ok", timeout=2, action="walk_to")
        check("wait_result_not_stalled_while_tick_advances", got.get("ok") is True and got.get("id") == "slow-ok")
    except Exception as exc:  # noqa: BLE001
        check("wait_result_not_stalled_while_tick_advances", False, repr(exc))

    failed = [r for r in RESULTS if not r[1]]
    print("\n%d/%d passed, %d failed" % (len(RESULTS) - len(failed), len(RESULTS), len(failed)))
    if failed:
        for name, _, detail in failed:
            print("  FAILED %s %s" % (name, detail))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
