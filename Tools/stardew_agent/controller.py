"""AgentController: observe -> understand -> plan -> execute -> verify -> recover loop."""

import datetime
import json
import os
import time
from dataclasses import dataclass
from typing import Any, Callable, Dict, List, Optional

from .executor import ActionExecutor, ActionPolicy
from .long_term import LongTermMemory
from .models import GameSnapshot, Point, diff_summaries, snapshot_core_summary
from .observer import GameObserver, ObservationError
from .planner import GoalProgress, PlanDecision, TaskPlanner, TaskSpec
from .recovery import RecoveryDecision, RecoveryManager
from .verifier import StateVerifier, VerificationResult
from .verification import VerificationRegistry
from .world_model import WorldModel

try:
    from Tools.stardew_agent import AGENT_VERSION
except ImportError:  # pragma: no cover
    AGENT_VERSION = "4.0.0"


class TaskStatus:
    RUNNING = "RUNNING"
    COMPLETED = "COMPLETED"
    PARTIAL = "PARTIAL"
    FAILED = "FAILED"
    INTERRUPTED = "INTERRUPTED"
    TIMEOUT = "TIMEOUT"


def utc_now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


class AgentReport:
    """Serializable execution record plus raw initial/final state and raw action results."""

    def __init__(self, data):
        self.data = data
        self._raw_initial = None
        self._raw_final = None
        self._raw_results: List[Dict[str, Any]] = []
        self._raw_probes: List[Dict[str, Any]] = []
        self._memory_export: Optional[Dict[str, Any]] = None

    def set_initial_raw(self, raw):
        self._raw_initial = raw

    def set_final_raw(self, raw):
        self._raw_final = raw

    def set_memory_export(self, ledger):
        self._memory_export = ledger

    def append_raw_result(self, phase, outcome):
        self._raw_results.append({
            "time": utc_now(), "phase": phase, "command_id": outcome.command_id,
            "action": outcome.action, "status": outcome.status, "code": outcome.code,
            "result": outcome.raw_result,
        })

    def append_raw_probe(self, name, outcome):
        self._raw_probes.append({
            "time": utc_now(), "probe": name, "command_id": outcome.command_id,
            "action": outcome.action, "status": outcome.status, "code": outcome.code,
            "result": outcome.raw_result,
        })

    def to_dict(self):
        return self.data

    def write(self, directory):
        if not directory:
            return
        os.makedirs(directory, exist_ok=True)

        def dump(name, value):
            with open(os.path.join(directory, name), "w", encoding="utf-8") as fh:
                json.dump(value, fh, ensure_ascii=False, indent=2)

        def dump_lines(name, rows):
            with open(os.path.join(directory, name), "w", encoding="utf-8") as fh:
                for row in rows:
                    fh.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n")

        dump("report.json", self.data)
        if self.data.get("taskBoard") is not None:
            dump("task-board.json", self.data["taskBoard"])
        if self.data.get("longTermGoals") is not None:
            dump("long-term-goals.json", self.data["longTermGoals"])
        if self.data.get("worldSummary") is not None:
            dump("world-model.json", self.data["worldSummary"])
        if self._raw_initial is not None:
            dump("initial-state.json", self._raw_initial)
        if self._raw_final is not None:
            dump("final-state.json", self._raw_final)
        dump_lines("raw-results.jsonl", self._raw_results)
        dump_lines("raw-probes.jsonl", self._raw_probes)
        log = []
        for event in self.data.get("eventLog", []):
            log.append(event)
        for step in self.data.get("steps", []):
            log.append({"type": "step", "step": step})
        for probe in self.data.get("probes", []):
            log.append({"type": "probe", "probe": probe})
        for recovery in self.data.get("recoveries", []):
            log.append({"type": "recovery", "recovery": recovery})
        dump_lines("execution-log.jsonl", log)
        if self._memory_export is not None:
            dump("long-term-memory.json", self._memory_export)


class AgentController:
    def __init__(self, control, spec=None, observer=None, executor=None, planner=None,
                 verifier=None, recovery=None, report_dir=None, allow_process_recovery=False,
                 clock=time.monotonic, sleeper=time.sleep, stop_requested: Optional[Callable[[], bool]] = None,
                 verification_registry=None, long_term_memory=None, memory_path=None):
        self.control = control
        self.spec = spec if isinstance(spec, TaskSpec) else TaskSpec.from_dict(spec or {})
        self.spec.validate()
        self.report_dir = report_dir
        self.clock = clock
        self.sleeper = sleeper
        self.stop_requested = stop_requested
        self.observer = observer or GameObserver(control)
        self.executor = executor
        self.verification_registry = verification_registry or VerificationRegistry.default()
        self.memory = long_term_memory if long_term_memory is not None else LongTermMemory.load(memory_path)
        self.memory_path = memory_path or self.memory.path
        self.planner = planner or TaskPlanner(
            verification_registry=self.verification_registry, long_term_memory=self.memory,
        )
        self.verifier = verifier or StateVerifier()
        self.allow_process_recovery = bool(allow_process_recovery)
        self.recovery = recovery or RecoveryManager(max_replans=self.spec.max_replans,
                                                    allow_process_recovery=self.allow_process_recovery)
        self.recovery.max_replans = self.spec.max_replans
        self.recovery.allow_process_recovery = self.allow_process_recovery
        self.world = WorldModel()
        self.progress = GoalProgress()
        self.report = None
        self._world_dirty = True
        self._wait_rounds = 0
        self._started_mono = None
        self._deadline = None
        self._current_snapshot = None
        self._stop = False
        self._reported_recovery_count = 0
        self._dynamic_task = self.spec.task != "farm_daily"
        self._v4_locations_session = None
        self._v4_farm_session = None
        self._v4_npcs_key = None
        self.run_id = "agent-" + datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%S") + "-" + \
            os.urandom(3).hex()

    # ------------------------------------------------------------------ public entry

    def run(self, resume_from=None):
        """Execute the task to a bounded terminal state and return AgentReport."""
        self._started_mono = self.clock()
        self._deadline = self._started_mono + float(self.spec.timeout_seconds)
        resume_record = self._load_resume(resume_from)
        status = TaskStatus.RUNNING
        error = None
        capabilities = None
        try:
            capabilities = self.observer.load_capabilities()
            self._validate_required_capabilities(capabilities)
            if self.executor is None:
                self.executor = ActionExecutor(
                    self.control, capabilities, policy=ActionPolicy(capabilities=capabilities),
                    command_retries=self.spec.command_retries,
                )
            initial = self.observer.observe()
            self._current_snapshot = initial
            self.world.update_snapshot(initial)
            self.memory.reconcile(initial, self.world)
            if resume_record is not None:
                self._restore_resume(resume_record, initial)
            self.report = AgentReport(self._base_report(initial, capabilities, resume_record))
            self.report.set_initial_raw(initial.raw)
            self.report.write(self.report_dir)
            status, error = self._loop(initial)
        except KeyboardInterrupt:
            status = TaskStatus.INTERRUPTED
            error = {"code": "USER_INTERRUPTED", "message": "execution interrupted by user"}
        except Exception as exc:  # noqa: BLE001 - every agent failure gets a report
            status = TaskStatus.FAILED
            error = {"code": "AGENT_EXCEPTION", "message": "%s: %s" % (type(exc).__name__, exc)}
            if self.report is None and capabilities is not None:
                self.report = AgentReport(self._base_report(self._current_snapshot, capabilities, resume_record))
        return self._finalize(status, error, capabilities)

    # ------------------------------------------------------------------ setup / resume

    def _validate_required_capabilities(self, capabilities):
        required = ["get_objects", "get_tile", "walk_to", "interact"]
        if self.spec.till_soil > 0 or self.spec.water_soil > 0:
            required.append("use_tool")
        if self.spec.harvest_ready:
            required.append("harvest")
        missing = [action for action in required if not capabilities.is_supported(action)]
        if missing:
            raise RuntimeError("capabilities do not support required actions: %s" % ", ".join(missing))

    def _load_resume(self, resume_from):
        if not resume_from:
            return None
        if isinstance(resume_from, dict):
            return resume_from
        with open(resume_from, "r", encoding="utf-8") as fh:
            data = json.load(fh)
        return data if isinstance(data, dict) else None

    def _restore_resume(self, record, initial):
        saved = record.get("progress") if isinstance(record.get("progress"), dict) else record.get("goalProgress")
        saved_session = record.get("lastSessionId") or (record.get("final") or {}).get("sessionId")
        restored = GoalProgress.from_dict(saved or {})
        if saved_session and saved_session == initial.session_id:
            self.progress = restored
            event = {"type": "resume", "accepted": True,
                     "reason": "same game session; verified goal progress restored",
                     "sessionId": initial.session_id, "previousStatus": record.get("status")}
        else:
            self.progress = GoalProgress()
            event = {"type": "resume", "accepted": False,
                     "reason": "game session changed; in-memory progress cannot be trusted and was reset",
                     "savedSessionId": saved_session, "currentSessionId": initial.session_id,
                     "previousStatus": record.get("status")}
        self._resume_event = event

    def _base_report(self, initial, capabilities, resume_record):
        now_iso = utc_now()
        initial_summary = initial.summary() if initial is not None else None
        data = {
            "agentVersion": AGENT_VERSION,
            "runId": self.run_id,
            "task": self.spec.task,
            "spec": self.spec.to_dict(),
            "status": TaskStatus.RUNNING,
            "startedAt": now_iso,
            "endedAt": None,
            "durationSeconds": None,
            "serial": getattr(getattr(self.control, "adb", None), "serial", None),
            "control": {
                "protocol": getattr(capabilities, "protocol", None),
                "modVersion": getattr(capabilities, "mod_version", None),
                "usesScreenshots": False, "usesOcr": False, "usesTouchOrCoordinateClicks": False,
            },
            "capabilities": capabilities.summary() if capabilities is not None else None,
            "policy": {
                "allowed": sorted(self.executor.policy.allowed) if self.executor else sorted(ActionPolicy().allowed),
                "forbiddenByCapability": list(getattr(capabilities, "unsupported", {}).keys()),
                "cheatMutationsDenied": ["set_time", "set_money", "add_money", "set_stamina"],
            },
            "initial": snapshot_core_summary(initial),
            "initialState": initial_summary,
            "final": None,
            "finalState": None,
            "stateDiff": {},
            "goalProgress": self.progress.summary(self.spec),
            "progress": self.progress.to_dict(),
            "steps": [],
            "probes": [],
            "recoveries": list(self.recovery.events),
            "eventLog": [],
            "resumedFrom": {
                "status": resume_record.get("status") if resume_record else None,
                "runId": resume_record.get("runId") if resume_record else None,
                "steps": len(resume_record.get("steps", [])) if resume_record else 0,
            } if resume_record else None,
            "lastSessionId": initial.session_id if initial is not None else None,
            "lastTick": initial.tick if initial is not None else None,
            "lastSnapshotVersion": initial.snapshot_version if initial is not None else None,
            "ipc": {"stateReads": 0, "capabilityReads": 0, "actionCalls": 0},
            "result": None,
            "error": None,
        }
        if self._dynamic_task:
            data.update({
                "autonomous": {
                    "plannerVersion": "v4-dynamic",
                    "verificationRegistry": self.verification_registry.summary(),
                    "longTermPlanning": True,
                    "fixedWorkCoordinates": False,
                    "fixedRoutes": False,
                },
                "taskBoard": None,
                "longTermGoals": None,
                "taskHistory": [],
                "notRun": [],
                "worldSummary": None,
                "memorySummary": self.memory.summary(),
            })
        if getattr(self, "_resume_event", None):
            data["eventLog"].append(self._resume_event)
            self._resume_event = None
        self._reported_recovery_count = len(self.recovery.events)
        return data

    # ------------------------------------------------------------------ main loop

    def _loop(self, current: GameSnapshot):
        while True:
            if self.clock() >= self._deadline:
                return TaskStatus.TIMEOUT, {"code": "TASK_TIMEOUT",
                                            "message": "task deadline of %.1fs reached" % self.spec.timeout_seconds}
            if self.stop_requested is not None and self.stop_requested():
                return TaskStatus.INTERRUPTED, {"code": "STOP_REQUESTED", "message": "stop requested by caller"}
            if len(self.report.data["steps"]) >= self.spec.max_steps:
                return TaskStatus.TIMEOUT, {"code": "MAX_STEPS_EXCEEDED",
                                            "message": "maximum agent steps reached (%d)" % self.spec.max_steps}
            self._sync_report_counters(current)
            self._current_snapshot = current
            self.world.update_snapshot(current)
            if not current.is_world_ready:
                return TaskStatus.FAILED, {"code": "WORLD_NOT_READY",
                                           "message": "game did not report a loaded playable world: %s" %
                                                      current.blocking_reason()}
            blocker = self.recovery.recover_blocker(current)
            if blocker is not None:
                if blocker.kind == "clear_menu":
                    self._sync_recoveries()
                    result = self._execute_recovery_menu(current, blocker)
                    if result is None:
                        return TaskStatus.FAILED, {"code": blocker.code, "message": blocker.reason}
                    current = result
                    continue
                if blocker.kind == "wait":
                    self._wait_rounds += 1
                    if self._wait_rounds > 30:
                        return TaskStatus.FAILED, {"code": "BUSY_TOO_LONG", "message": blocker.reason}
                    self._sync_recoveries()
                    self.sleeper(min(0.5, max(0.01, self._deadline - self.clock())))
                    current = self.observer.observe()
                    continue
                return TaskStatus.FAILED, {"code": blocker.code, "message": blocker.reason}
            self._wait_rounds = 0

            if self._dynamic_task:
                current, failure = self._ensure_v4_context(current)
                if failure is not None:
                    return failure
                if self._needs_world_refresh_v4(current):
                    current, failure = self._refresh_world(current)
                    if failure is not None:
                        return failure
            elif current.location == "Farm" and self._needs_world_refresh(current):
                current, failure = self._refresh_world(current)
                if failure is not None:
                    return failure
            decision = self.planner.plan_next(current, self.world, self.progress, self.spec)
            if self._dynamic_task:
                self._sync_v4_report(current, decision)
                self.report.data["eventLog"].append({
                    "type": "decision", "time": utc_now(), "kind": decision.kind,
                    "taskId": decision.task_id, "taskKind": decision.task_kind,
                    "goal": decision.goal, "score": decision.score,
                    "blockerCode": decision.blocker_code, "reason": decision.reason,
                    "rationale": decision.rationale, "alternatives": decision.alternatives,
                })
            if decision.kind == "blocked":
                return TaskStatus.FAILED, {"code": decision.blocker_code or "PLAN_BLOCKED",
                                           "message": decision.reason}
            if decision.kind == "defer":
                recovery = self.recovery.recover_plan_defer(decision, self.progress)
                self._sync_recoveries()
                self.report.data["eventLog"].append({
                    "type": "decision", "time": utc_now(), "kind": "defer", "goal": recovery.goal,
                    "reason": recovery.reason, "planPreview": decision.plan_preview,
                })
                self.report.write(self.report_dir)
                continue
            if decision.kind == "finish":
                if self._dynamic_task:
                    self._sync_v4_report(current, decision)
                    self.report.data["eventLog"].append({
                        "type": "finish", "time": utc_now(), "blockerCode": decision.blocker_code,
                        "partial": decision.partial, "reason": decision.reason,
                        "rationale": decision.rationale,
                    })
                    self.report.write(self.report_dir)
                    if decision.partial:
                        return TaskStatus.PARTIAL, {
                            "code": decision.blocker_code or "GOALS_DEFERRED",
                            "message": decision.reason,
                        }
                    return TaskStatus.COMPLETED, {
                        "code": "GOALS_COMPLETE",
                        "message": "all requested autonomous_day/resource quotas verified by real state: " + decision.reason,
                    }
                if decision.partial or not self.progress.full_complete(self.spec):
                    return TaskStatus.PARTIAL, {
                        "code": "GOALS_DEFERRED",
                        "message": "required goals complete=%s; deferred=%s" %
                                   (self.progress.full_complete(self.spec), self.progress.deferred_goals),
                    }
                return TaskStatus.COMPLETED, {"code": "GOALS_COMPLETE",
                                              "message": "all required farm goals verified by real state"}
            if decision.kind != "act" or decision.step is None:
                return TaskStatus.FAILED, {"code": "BAD_PLAN", "message": "planner returned %s" % decision.kind}
            current = self._execute_planned_step(current, decision)
            if self._stop:
                status, error = self._stop
                self._stop = None
                return status, error

    def _sync_report_counters(self, current):
        if current is None:
            return
        self.report.data["lastSessionId"] = current.session_id
        self.report.data["lastTick"] = current.tick
        self.report.data["lastSnapshotVersion"] = current.snapshot_version
        self.report.data["goalProgress"] = self.progress.summary(self.spec)
        self.report.data["progress"] = self.progress.to_dict()

    def _needs_world_refresh(self, current):
        if current.location != "Farm":
            return False
        if self._world_dirty or self.world.query_center is None or self.world.query_radius is None:
            return True
        player = current.player_tile
        if player is None:
            return False
        return abs(player.x - self.world.query_center.x) + abs(player.y - self.world.query_center.y) > max(
            2, self.spec.scan_radius // 2
        )

    def _needs_world_refresh_v4(self, current):
        if not current.is_world_ready or current.player_tile is None:
            return False
        if self._world_dirty or self.world.query_center is None or self.world.query_radius is None:
            return True
        if self.world.query_state(ttl_versions=6) != "known":
            return True
        player = current.player_tile
        return abs(player.x - self.world.query_center.x) + abs(player.y - self.world.query_center.y) > max(
            2, self.spec.scan_radius // 2
        )

    def _v4_read(self, current, action, args, probe_name, ingest):
        outcome = self.executor.execute(action, args, metadata={"phase": "v4_bootstrap_" + probe_name})
        self._record_raw("bootstrap_" + probe_name, outcome)
        self._record_probe(probe_name, outcome)
        after = self._parse_outcome_state(outcome)
        if after is not None:
            current = after
            self._current_snapshot = after
            self.world.update_snapshot(after)
        if outcome.transport_failed or (after is None and not outcome.ok):
            return current, self._handle_unplanned_failure(current, outcome, probe_name)
        if not outcome.ok:
            self.report.data["eventLog"].append({
                "type": "knowledge_read_failed", "time": utc_now(), "action": action,
                "code": outcome.code, "message": outcome.message,
                "note": "read failure leaves existing knowledge untouched; it is not treated as absence",
            })
            return current, None
        if after is None:
            return current, (TaskStatus.FAILED, {"code": "STATE_PARSE_FAILED",
                                                 "message": "%s returned no usable inline state" % action})
        try:
            ingested = ingest(outcome.data, current)
        except Exception as exc:  # noqa: BLE001
            self.report.data["eventLog"].append({
                "type": "knowledge_ingest_failed", "time": utc_now(), "action": action,
                "error": "%s: %s" % (type(exc).__name__, exc),
            })
            ingested = False
        if not ingested:
            self.report.data["eventLog"].append({
                "type": "knowledge_not_ingested", "time": utc_now(), "action": action,
                "note": "malformed/incomplete response retained as unknown; no previous targets erased",
            })
        return current, None

    def _ensure_v4_context(self, current):
        session = current.session_id
        if self._v4_locations_session != session:
            self._v4_locations_session = session
            current, failure = self._v4_read(
                current, "get_locations", {}, "locations",
                lambda data, snap: self.world.ingest_locations(data),
            )
            if failure is not None:
                return current, failure
        if self._v4_farm_session != session:
            self._v4_farm_session = session
            current, failure = self._v4_read(
                current, "get_farm", {}, "farm",
                lambda data, snap: self.world.ingest_farm(data),
            )
            if failure is not None:
                return current, failure
        npc_key = (session, current.location)
        if self._v4_npcs_key != npc_key and current.location:
            self._v4_npcs_key = npc_key
            current, failure = self._v4_read(
                current, "get_npcs", {}, "npcs",
                lambda data, snap: self.world.ingest_npcs(data, snap.location),
            )
            if failure is not None:
                return current, failure
        return current, None

    def _refresh_world(self, current):
        player = current.player_tile
        args = {"x": player.x, "y": player.y, "radius": self.spec.scan_radius,
                "limit": 100, "terrain": True}
        outcome = self.executor.execute("get_objects", args, metadata={"phase": "world_refresh"})
        self._record_probe("world_refresh", outcome)
        after = self._parse_outcome_state(outcome)
        if after is not None:
            current = after
            self.world.update_snapshot(after)
        if not outcome.ok:
            if outcome.transport_failed or after is None:
                failure = self._handle_unplanned_failure(current, outcome, "world_refresh")
                return current, failure
            return current, (TaskStatus.FAILED, {"code": outcome.code, "message": outcome.message})
        if after is None:
            return current, (TaskStatus.FAILED, {"code": "STATE_PARSE_FAILED",
                                                 "message": "get_objects returned no usable state"})
        self.world.update_snapshot(after, clear_queries=False)
        self.world.ingest_objects(outcome.data, Point(player.x, player.y), self.spec.scan_radius)
        self._world_dirty = False
        self.report.data["probes"].append({
            "time": utc_now(), "kind": "world_refresh", "command_id": outcome.command_id,
            "ok": True, "objects": len(outcome.data.get("objects", [])),
            "terrainFeatures": len(outcome.data.get("terrainFeatures", [])),
            "center": [player.x, player.y], "radius": self.spec.scan_radius,
        })
        self.report.write(self.report_dir)
        return current, None

    # ------------------------------------------------------------------ primary action

    def _execute_planned_step(self, before: GameSnapshot, decision: PlanDecision):
        step = decision.step
        goal = decision.goal
        outcome = self.executor.execute(
            step.action, step.args, metadata={"goal": goal, "phase": "planned_step", "target": step.target_key},
        )
        self._record_raw("step", outcome)
        after = self._parse_outcome_state(outcome) if outcome.status not in ("tick_stall", "process_lost") else None
        if after is None and outcome.status not in ("tick_stall", "process_lost") and not outcome.transport_failed:
            try:
                after = self.observer.observe()
            except ObservationError:
                after = None
        if after is not None:
            self._current_snapshot = after
            self.world.update_snapshot(after)
        transition_to = step.expect.get("transitionTo")
        def transition_pending(snapshot):
            if snapshot is None:
                return True
            if transition_to == "*":
                return snapshot.location == before.location
            return snapshot.location != transition_to

        if transition_to and transition_pending(after):
            # The game can complete a doorway/zone warp a few ticks after PathFindController
            # reports ACTION_FAILED. Re-observe the real state for a short bounded window
            # instead of replaying the command or trusting the stale first snapshot.
            wait_until = min(self._deadline, self.clock() + 6.0)
            while self.clock() < wait_until:
                self.sleeper(0.25)
                try:
                    observed = self.observer.observe()
                except ObservationError:
                    break
                after = observed
                self._current_snapshot = after
                self.world.update_snapshot(after)
                if not transition_pending(after):
                    break

        tile_after = None
        objects_after = None
        evidence_failure = None
        if step.action in ("use_tool", "harvest", "plant") and after is not None:
            tx, ty = step.args.get("x"), step.args.get("y")
            if isinstance(tx, int) and isinstance(ty, int):
                probe = self.executor.execute("get_tile", {"x": tx, "y": ty},
                                              metadata={"phase": "verify_tile", "goal": goal})
                self._record_raw("evidence_get_tile", probe)
                self._record_probe("post_%s_get_tile" % step.action, probe)
                probe_after = self._parse_outcome_state(probe)
                if probe_after is not None:
                    after = probe_after
                    self._current_snapshot = after
                    self.world.update_snapshot(after)
                if probe.data:
                    self.world.ingest_tile(Point(tx, ty), probe.data)
                if probe.transport_failed or not probe.ok:
                    evidence_failure = probe
                else:
                    tile_after = probe.data
                is_resource_tool = (step.expect.get("resourceClear") is True or
                                    str(step.args.get("tool") or "").strip().lower() in ("axe", "pickaxe"))
                if is_resource_tool and after is not None:
                    resource_probe = self.executor.execute(
                        "get_objects", {"x": tx, "y": ty, "radius": 2, "limit": 25, "terrain": False},
                        metadata={"phase": "verify_resource_cleared", "goal": goal},
                    )
                    self._record_raw("evidence_get_objects", resource_probe)
                    self._record_probe("post_%s_get_objects" % step.action, resource_probe)
                    probe_after = self._parse_outcome_state(resource_probe)
                    if probe_after is not None:
                        after = probe_after
                        self._current_snapshot = after
                        self.world.update_snapshot(after)
                    if resource_probe.ok:
                        objects_after = [entry for entry in resource_probe.data.get("objects", [])
                                         if isinstance(entry, dict)]
                        self.world.ingest_objects(resource_probe.data, Point(tx, ty), 2, update_query=False)
                    elif evidence_failure is None or evidence_failure.ok:
                        evidence_failure = resource_probe
                    if (before is not None and after is not None and
                            sum(after.player.item_counts().values()) <= sum(before.player.item_counts().values())):
                        after = self._wait_for_inventory_gain(before, after)
                        if after is not None:
                            self._current_snapshot = after
                            self.world.update_snapshot(after)
        elif step.action == "interact" and after is not None:
            tx, ty = step.args.get("x"), step.args.get("y")
            if isinstance(tx, int) and isinstance(ty, int):
                probe = self.executor.execute(
                    "get_objects", {"x": tx, "y": ty, "radius": 2, "limit": 20, "terrain": False},
                    metadata={"phase": "verify_pickup", "goal": goal},
                )
                self._record_raw("evidence_get_objects", probe)
                self._record_probe("post_interact_get_objects", probe)
                probe_after = self._parse_outcome_state(probe)
                if probe_after is not None:
                    after = probe_after
                    self._current_snapshot = after
                    self.world.update_snapshot(after)
                if probe.ok:
                    objects_after = [entry for entry in probe.data.get("objects", []) if isinstance(entry, dict)]
                    self.world.ingest_objects(probe.data, Point(tx, ty), 2, update_query=False)
                else:
                    evidence_failure = probe
        elif step.action == "get_tile" and outcome.ok and after is not None:
            tx, ty = step.args.get("x"), step.args.get("y")
            if isinstance(tx, int) and isinstance(ty, int):
                self.world.ingest_tile(Point(tx, ty), outcome.data)
        elif step.action == "get_objects" and outcome.ok and after is not None:
            tx, ty = step.args.get("x"), step.args.get("y")
            if isinstance(tx, int) and isinstance(ty, int):
                radius = int(step.args.get("radius", 0) or 0)
                self.world.ingest_objects(outcome.data, Point(tx, ty), radius, update_query=False)

        verification = self.verifier.verify(
            step.action, step.args, before, outcome, after,
            expect=step.expect, tile_after=tile_after, objects_after=objects_after,
        )
        if evidence_failure is not None and evidence_failure.status in ("tick_stall", "process_lost"):
            recovery = self.recovery.recover_failure(
                decision, evidence_failure,
                VerificationResult(ok=False, failures=["evidence query transport failure: %s" % evidence_failure.code]),
                after or before, self.world, self.progress, self.spec,
            )
            record = self._step_record(before, decision, outcome, after, verification, recovery)
            self._append_step(record)
            if self._dynamic_task:
                self.planner.note_outcome(decision, evidence_failure, verification, after, {})
            self._apply_recovery(recovery, record, evidence_failure)
            return self.world.snapshot or before

        if verification.ok:
            applied = self._apply_progress(decision, outcome, verification, after)
            if step.action in ("interact", "use_tool", "harvest", "plant", "consume", "talk"):
                self._world_dirty = True
            if after is not None:
                self.world.update_snapshot(after)
            record = self._step_record(before, decision, outcome, after, verification, None,
                                       progress_applied=applied)
            if self._dynamic_task:
                self.planner.note_outcome(decision, outcome, verification, after, applied)
            if not outcome.ok:
                record["note"] = "action transport/result reported failure but real state proves the intended effect"
                self.report.data["eventLog"].append({
                    "type": "state_override", "time": utc_now(), "action": step.action,
                    "reportedCode": outcome.code, "verifiedEffect": verification.effect,
                    "reason": "goal achieved by real game state despite reported action failure",
                })
            self._append_step(record)
            return self.world.snapshot or after or before

        recovery = self.recovery.recover_failure(
            decision, outcome, verification, after or before, self.world, self.progress, self.spec,
        )
        record = self._step_record(before, decision, outcome, after, verification, recovery)
        self._append_step(record)
        if self._dynamic_task:
            self.planner.note_outcome(decision, outcome, verification, after, {})
        self._apply_recovery(recovery, record, outcome, step)
        return self.world.snapshot or after or before

    def _wait_for_inventory_gain(self, before, after, timeout=2.5):
        """Debris drops are collected asynchronously after a tool breaks Litter."""
        base_total = sum(before.player.item_counts().values())
        best = after
        deadline = min(self._deadline, self.clock() + float(timeout))
        while self.clock() < deadline:
            if sum(best.player.item_counts().values()) > base_total:
                return best
            self.sleeper(0.2)
            try:
                observed = self.observer.observe()
            except ObservationError:
                break
            if observed.session_id != before.session_id:
                break
            best = observed
            if sum(observed.player.item_counts().values()) > base_total:
                return observed
        return best

    def _record_probe(self, kind, outcome, extra=None):
        entry = {
            "time": utc_now(), "kind": kind, "action": outcome.action, "commandId": outcome.command_id,
            "status": outcome.status, "ok": outcome.ok, "code": outcome.code, "attempts": outcome.attempts,
            "uncertain": outcome.uncertain,
        }
        if extra:
            entry.update(extra)
        self.report.append_raw_probe(kind, outcome)
        return entry

    def _record_raw(self, phase, outcome):
        self.report.append_raw_result(phase, outcome)

    def _sync_recoveries(self):
        if self.report is None:
            return
        events = self.recovery.events
        while self._reported_recovery_count < len(events):
            self.report.data["recoveries"].append(events[self._reported_recovery_count])
            self._reported_recovery_count += 1

    def _step_record(self, before, decision, outcome, after, verification, recovery=None, progress_applied=None):
        step = decision.step
        record = {
            "index": len(self.report.data["steps"]) + 1,
            "time": utc_now(),
            "goal": decision.goal,
            "decision": {
                "reason": step.reason if step else decision.reason,
                "planPreview": decision.plan_preview,
                "targetKey": step.target_key if step else "",
                "taskId": decision.task_id,
                "taskKind": decision.task_kind,
                "priority": decision.priority,
                "score": decision.score,
                "rationale": decision.rationale,
                "alternatives": list(decision.alternatives),
                "terminal": decision.terminal,
            },
            "action": outcome.action,
            "args": dict(outcome.args),
            "commandId": outcome.command_id,
            "attempts": outcome.attempts,
            "attemptErrors": outcome.attempt_errors,
            "execution": {
                "status": outcome.status, "ok": outcome.ok, "code": outcome.code,
                "message": outcome.message, "data": outcome.data, "duplicate": outcome.duplicate,
                "startedTick": outcome.started_tick, "tick": outcome.tick,
                "completedAt": outcome.completed_at, "uncertain": outcome.uncertain,
            },
            "stateBefore": snapshot_core_summary(before),
            "stateAfter": snapshot_core_summary(after),
            "verification": verification.summary(),
            "progressApplied": progress_applied or {},
            "recovery": recovery.to_dict() if isinstance(recovery, RecoveryDecision) else None,
        }
        if decision.metadata:
            record["taskExpectation"] = dict(decision.metadata)
        return record

    def _append_step(self, record):
        self.report.data["steps"].append(record)
        self.report.data["goalProgress"] = self.progress.summary(self.spec)
        self.report.data["progress"] = self.progress.to_dict()
        self._sync_recoveries()
        self.report.data["eventLog"].append({
            "type": "step", "time": utc_now(), "index": record["index"], "goal": record["goal"],
            "action": record["action"], "args": record["args"], "commandId": record["commandId"],
            "decision": record["decision"], "verificationOk": record["verification"]["ok"],
            "recovery": record["recovery"]["kind"] if record["recovery"] else None,
        })
        if self._current_snapshot is None or (record["stateAfter"] and
                                              (self._current_snapshot.tick or 0) <= record["stateAfter"]["tick"]):
            pass
        self.report.write(self.report_dir)

    def _apply_progress(self, decision, outcome, verification, after):
        step = decision.step
        goal = decision.goal
        step_goal = getattr(step, "goal", "") or goal
        applied = {}
        if goal == "clear_litter" and step.action == "interact":
            if step.target_key and step.target_key not in self.progress.cleared_keys:
                self.progress.cleared_keys.append(step.target_key)
                self.progress.cleared_litter += 1
                applied = {"cleared_litter": 1, "targetKey": step.target_key}
        elif goal == "till_soil" and step.action == "use_tool" and verification.effect.get("kind") == "soil_tilled":
            point = [int(step.args.get("x")), int(step.args.get("y"))]
            if point not in self.progress.tilled_points:
                self.progress.tilled_points.append(point)
                self.progress.tilled_soil += 1
                applied = {"tilled_soil": 1, "point": point}
        elif goal == "water_soil" and step.action == "use_tool" and verification.effect.get("kind") == "soil_watered":
            point = [int(step.args.get("x")), int(step.args.get("y"))]
            if point not in self.progress.watered_points:
                self.progress.watered_points.append(point)
                self.progress.watered_soil += 1
                applied = {"watered_soil": 1, "point": point}
        elif goal == "harvest_ready" and step.action == "harvest":
            point = [int(step.args.get("x")), int(step.args.get("y"))]
            if point not in self.progress.harvested_points:
                self.progress.harvested_points.append(point)
                self.progress.harvested_ready += 1
                applied = {"harvested_ready": 1, "point": point}
        elif self._dynamic_task and step_goal == "prepare_tool" and step.action == "select_slot":
            slot = step.args.get("slot")
            if isinstance(slot, int) and slot not in self.progress.prepared_tool_slots:
                self.progress.prepared_tool_slots.append(slot)
                applied = {"preparedToolSlot": slot}
        elif self._dynamic_task and goal in ("inspect_tile", "scan_candidate"):
            self.progress.inspected_tiles += 1
            applied = {"inspectedTiles": 1, "stage": goal}
        elif self._dynamic_task and goal == "map_probe_boundary":
            self.progress.map_probes += 1
            applied = {"mapProbes": 1}
        elif self._dynamic_task and goal == "resource_clear" and step.action == "use_tool":
            if verification.effect.get("kind") == "resource_cleared":
                point = [int(step.args.get("x")), int(step.args.get("y"))]
                if point not in self.progress.resource_points:
                    self.progress.resource_points.append(point)
                    self.progress.resource_cleared += 1
                    applied = {"resourceCleared": 1, "point": point,
                               "gained": dict(verification.effect.get("gained") or {})}
        elif self._dynamic_task and goal == "npc_talk" and step.action == "talk":
            npc_name = str(step.args.get("npc") or "")
            if npc_name and npc_name not in self.progress.npc_talked:
                self.progress.npc_talked.append(npc_name)
                applied = {"npcTalked": npc_name}
        elif self._dynamic_task and goal == "plant" and step.action == "plant":
            point = [int(step.args.get("x")), int(step.args.get("y"))]
            if point not in self.progress.planted_points:
                self.progress.planted_points.append(point)
                self.progress.planted_count += 1
                applied = {"planted": 1, "point": point}
        elif self._dynamic_task and goal == "consume" and step.action == "consume":
            self.progress.consumed_count += 1
            applied = {"consumed": int(outcome.data.get("consumed", 1) or 1)}
        return applied

    # ------------------------------------------------------------------ recovery

    def _execute_recovery_menu(self, current, blocker):
        outcome = self.executor.execute(blocker.action, blocker.args,
                                        metadata={"phase": "recovery_close_menu", "goal": "recover_menu"})
        self._record_raw("recovery_close_menu", outcome)
        after = self._parse_outcome_state(outcome)
        if after is None and outcome.status not in ("tick_stall", "process_lost"):
            try:
                after = self.observer.observe()
            except ObservationError:
                after = None
        verification = self.verifier.verify(
            "close_menu", blocker.args, current, outcome, after,
        )
        record = {
            "index": len(self.report.data["steps"]) + 1, "time": utc_now(),
            "goal": "recover_menu", "decision": {"reason": blocker.reason, "planPreview": ["close_menu"], "targetKey": ""},
            "action": outcome.action, "args": dict(outcome.args), "commandId": outcome.command_id,
            "attempts": outcome.attempts, "attemptErrors": outcome.attempt_errors,
            "execution": outcome.summary() | {"data": outcome.data},
            "stateBefore": snapshot_core_summary(current), "stateAfter": snapshot_core_summary(after),
            "verification": verification.summary(), "progressApplied": {}, "recovery": None,
        }
        self._append_step(record)
        if verification.ok and after is not None:
            self.world.update_snapshot(after)
            self._world_dirty = True
            self.report.data["recoveries"].append({
                "decision": {"kind": "menu_closed", "reason": blocker.reason, "code": blocker.code},
                "stepIndex": record["index"],
            })
            self.report.write(self.report_dir)
            return after
        failure = self._handle_unplanned_failure(current, outcome, "recovery_close_menu")
        return None

    def _apply_recovery(self, recovery: RecoveryDecision, record, outcome, step=None):
        if recovery.kind == "replan":
            self.progress.replans += 1
            for key in recovery.blacklist_keys:
                self.world.mark_failed(key, "%s: %s" % (recovery.code, recovery.reason))
            self._world_dirty = True
            self.report.data["recoveries"].append({
                "decision": recovery.to_dict(), "stepIndex": record["index"],
                "failedAction": outcome.action, "failedCode": outcome.code,
                "verificationFailures": record["verification"].get("failures", []),
                "blacklisted": list(recovery.blacklist_keys),
            })
            self.report.write(self.report_dir)
            return
        if recovery.kind == "clear_menu":
            self.report.data["recoveries"].append({"decision": recovery.to_dict(), "stepIndex": record["index"]})
            self._world_dirty = True
            return
        if recovery.kind == "process_recovery":
            self.report.data["recoveries"].append({"decision": recovery.to_dict(), "stepIndex": record["index"]})
            self._try_process_recovery()
            self._stop = (TaskStatus.INTERRUPTED, {"code": recovery.code, "message": recovery.reason})
            return
        self._stop = (TaskStatus.FAILED, {"code": recovery.code, "message": recovery.reason})

    def _handle_unplanned_failure(self, current, outcome, phase):
        verification = VerificationResult(ok=False, failures=["%s transport/result failure: %s" %
                                                              (phase, outcome.code)])
        decision = PlanDecision("act", "%s failed" % phase, goal="observe", step=None)
        rec = self.recovery.recover_failure(decision, outcome, verification, current, self.world,
                                            self.progress, self.spec)
        self._sync_recoveries()
        if rec.kind == "process_recovery":
            self._try_process_recovery()
            return TaskStatus.INTERRUPTED, {"code": rec.code, "message": rec.reason}
        return TaskStatus.FAILED, {"code": rec.code, "message": rec.reason}

    def _try_process_recovery(self):
        restart = getattr(self.control, "restart_game", None)
        if callable(restart):
            try:
                outcome = restart()
                self.report.data["recoveries"].append({
                    "decision": {"kind": "process_recovered", "result": outcome},
                })
            except Exception as exc:  # noqa: BLE001
                self.report.data["recoveries"].append({
                    "decision": {"kind": "process_recovery_failed", "error": "%s: %s" % (type(exc).__name__, exc)},
                })

    # ------------------------------------------------------------------ state parsing / finalize

    def _sync_v4_report(self, current=None, decision=None):
        if not self._dynamic_task or self.report is None:
            return
        summary = self.planner.dynamic_summary(self.progress, self.spec)
        if summary is not None:
            self.report.data["taskBoard"] = summary.get("board")
            self.report.data["longTermGoals"] = summary.get("longTerm")
            self.report.data["taskHistory"] = summary.get("taskHistory", [])
            self.report.data["notRun"] = summary.get("notRun", [])
            self.report.data["mapProbeAttempts"] = summary.get("mapProbeAttempts", 0)
        self.report.data["worldSummary"] = self.world.view_summary()
        self.report.data["memorySummary"] = self.memory.summary()
        if decision is not None:
            self.report.data["lastDecision"] = {
                "kind": decision.kind, "taskId": decision.task_id, "taskKind": decision.task_kind,
                "goal": decision.goal, "score": decision.score, "blockerCode": decision.blocker_code,
                "reason": decision.reason, "rationale": decision.rationale,
                "alternatives": decision.alternatives, "partial": decision.partial,
            }

    def _finalize_memory(self, snapshot):
        if self.report is None or snapshot is None:
            return
        try:
            self.memory.reconcile(snapshot, self.world)
            self.memory.record_fact(
                "player.position", {"location": snapshot.location,
                                    "tile": snapshot.player_tile.to_dict() if snapshot.player_tile else None},
                "structured state snapshot", snapshot,
            )
            self.memory.record_fact("player.inventory", snapshot.player.item_counts(),
                                    "structured inventory", snapshot)
            for point in self.progress.tilled_points:
                self.memory.record_fact(
                    "soil:%d,%d" % (point[0], point[1]),
                    {"kind": "HoeDirt", "realStateVerified": "get_tile post-action", "taskVerifiedInSession": True},
                    "verification:get_tile", snapshot,
                )
            for point in self.progress.watered_points:
                self.memory.record_fact(
                    "soil:%d,%d:watered" % (point[0], point[1]), True,
                    "verification:get_tile.watered", snapshot,
                )
            for point in self.progress.resource_points:
                self.memory.record_fact(
                    "resource_cleared:%d,%d" % (point[0], point[1]),
                    {"removed": True, "inventoryGainVerified": True},
                    "verification:get_objects+inventory", snapshot,
                )
            for npc_name in self.progress.npc_talked:
                self.memory.record_fact("npc_talked:%s" % npc_name, True,
                                        "verification:talk+dialogue state", snapshot)
            self.memory.record_fact(
                "map.visited", {"locations": sorted(self.world.map_records.keys()),
                                "transitions": list(self.world.transitions)},
                "WorldModel observed snapshots/transitions", snapshot,
            )
            self.memory.record_fact("run.summary", {
                "status": self.report.data.get("status"), "tilled": self.progress.tilled_soil,
                "watered": self.progress.watered_soil, "resourcesCleared": self.progress.resource_cleared,
                "mapProbes": self.progress.map_probes,
            }, "AgentController verified progress", snapshot)
            for key, detail in self.world.failure_details.items():
                self.memory.record_inference(
                    "unreachable_or_unusable:" + key,
                    {"reason": detail.get("reason"), "code": detail.get("code")},
                    "Agent inference from one failed action/query in this session; not a permanent map fact",
                    snapshot, status="active",
                )
            for record in self.verification_registry.records.values():
                if record.level != "real_device" or record.status != "PASS":
                    self.memory.record_unverified(
                        "action:" + record.key,
                        {"action": record.action, "variant": record.variant, "level": record.level,
                         "status": record.status, "notes": record.notes},
                        record.evidence or "verification registry", snapshot,
                        needed_evidence="dedicated-save real-device acceptance with raw JSON and state verification",
                    )
            for entry in self.report.data.get("notRun", []) or []:
                if entry.get("status") == "NOT_RUN":
                    self.memory.record_unverified(
                        "run:" + str(entry.get("task")), entry.get("reason"),
                        "runtime not-run report", snapshot,
                        needed_evidence="seed/food/crop/dialogue fixture or verified action on dedicated save",
                    )
            saved = self.memory.save(self.memory_path)
            if saved:
                self.report.data["memoryPersistedTo"] = saved
            self.report.set_memory_export(self.memory.to_dict())
            self.report.data["memorySummary"] = self.memory.summary()
        except Exception as exc:  # noqa: BLE001 - memory trouble must be explicit, not hide game results
            self.report.data["eventLog"].append({
                "type": "memory_persistence_error", "time": utc_now(),
                "error": "%s: %s" % (type(exc).__name__, exc),
            })

    def _parse_outcome_state(self, outcome):
        if not isinstance(outcome.state, dict):
            return None
        try:
            return self.observer.observe(inline_state=outcome.state)
        except ObservationError:
            return None

    def _finalize(self, status, error, capabilities):
        now_mono = self.clock()
        final = None
        if status != TaskStatus.FAILED or not (error and error.get("code") in ("HOST_TICK_STALL", "HOST_PROCESS_LOST")):
            try:
                final = self.observer.observe()
                self._current_snapshot = final
                self.world.update_snapshot(final)
            except Exception:  # noqa: BLE001
                final = self._current_snapshot
        else:
            final = self._current_snapshot
        if self.report is None:
            self.report = AgentReport(self._base_report(final, capabilities, None))
        data = self.report.data
        data["status"] = status
        data["endedAt"] = utc_now()
        data["durationSeconds"] = round(max(0.0, now_mono - (self._started_mono or now_mono)), 3)
        data["final"] = snapshot_core_summary(final)
        data["finalState"] = final.summary() if final is not None else None
        data["stateDiff"] = diff_summaries(data.get("initial"), data.get("final"))
        if final is not None:
            data["lastSessionId"] = final.session_id
            data["lastTick"] = final.tick
            data["lastSnapshotVersion"] = final.snapshot_version
            self.report.set_final_raw(final.raw)
        data["goalProgress"] = self.progress.summary(self.spec)
        data["progress"] = self.progress.to_dict()
        self._sync_recoveries()
        if self._dynamic_task:
            self._finalize_memory(final or self._current_snapshot)
            self._sync_v4_report(final or self._current_snapshot)
        data["error"] = error
        data["result"] = {
            "status": status, "completed": status == TaskStatus.COMPLETED,
            "partial": status == TaskStatus.PARTIAL, "code": error.get("code") if error else "GOALS_COMPLETE",
            "summary": self._result_summary(status, error),
        }
        data["ipc"] = {
            "stateReads": self.observer.state_reads,
            "capabilityReads": self.observer.capability_reads,
            "actionCalls": self.executor.calls if self.executor else 0,
            "commandIds": len({s.get("commandId") for s in data.get("steps", []) if s.get("commandId")}),
        }
        self.report.write(self.report_dir)
        return self.report

    def _result_summary(self, status, error):
        prog = self.progress.summary(self.spec)
        counts = prog["counts"]
        quotas = prog["quotas"]
        if self._dynamic_task:
            text = ("%s [%s]: tilled_soil %d/%d, watered_soil %d/%d, resource_cleared %d/%d, "
                    "npc_talked %d, mapped_transitions %d, stamina %s, clock %s" % (
                        status, self.spec.task, counts["till_soil"], quotas["till_soil"],
                        counts["water_soil"], quotas["water_soil"], self.progress.resource_cleared,
                        self.spec.resource_actions, len(self.progress.npc_talked), len(self.world.transitions),
                        self._current_snapshot.player.stamina if self._current_snapshot else None,
                        self._current_snapshot.clock if self._current_snapshot else None))
            if prog["deferredGoals"]:
                text += "; deferred=" + json.dumps(prog["deferredGoals"], ensure_ascii=False, sort_keys=True)
            if self.report is not None:
                not_run = [e.get("task") for e in self.report.data.get("notRun", []) if e.get("status") == "NOT_RUN"]
                if not_run:
                    text += "; NOT_RUN=" + ",".join(sorted(set(str(x) for x in not_run)))
            if error:
                text += "; %s: %s" % (error.get("code"), error.get("message"))
            return text
        text = ("%s: cleared_litter %d/%d, tilled_soil %d/%d, watered_soil %d/%d" %
                (status, counts["clear_litter"], quotas["clear_litter"], counts["till_soil"], quotas["till_soil"],
                 counts["water_soil"], quotas["water_soil"]))
        if prog["deferredGoals"]:
            text += "; deferred=" + json.dumps(prog["deferredGoals"], ensure_ascii=False, sort_keys=True)
        if error:
            text += "; %s: %s" % (error.get("code"), error.get("message"))
        return text
