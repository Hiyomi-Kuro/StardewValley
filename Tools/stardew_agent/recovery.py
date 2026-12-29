"""RecoveryManager: bounded replanning, menu recovery and explicit failure classification."""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional

from .planner import GoalProgress, PlanDecision, TaskSpec
from .world_model import WorldModel


@dataclass
class RecoveryDecision:
    kind: str  # replan | clear_menu | defer | process_recovery | abort | wait
    reason: str
    code: str = ""
    blacklist_keys: List[str] = field(default_factory=list)
    goal: str = ""
    action: str = ""
    args: Dict[str, Any] = field(default_factory=dict)

    def to_dict(self):
        return {
            "kind": self.kind,
            "reason": self.reason,
            "code": self.code,
            "blacklistKeys": list(self.blacklist_keys),
            "goal": self.goal,
            "action": self.action,
            "args": dict(self.args),
        }


class RecoveryManager:
    def __init__(self, max_replans=8, allow_process_recovery=False):
        self.max_replans = int(max_replans)
        self.allow_process_recovery = bool(allow_process_recovery)
        self.events: List[Dict[str, Any]] = []

    def record(self, decision: RecoveryDecision, **context):
        event = {"decision": decision.to_dict()}
        event.update(context)
        self.events.append(event)
        return decision

    def recover_blocker(self, snapshot):
        reason = snapshot.blocking_reason()
        if reason is None:
            return None
        if reason.startswith("menu_active:"):
            decision = RecoveryDecision(
                "clear_menu",
                "a menu popped up unexpectedly (%s); close it with structured close_menu and replan" % reason,
                code="MENU_BLOCKED", action="close_menu", args={"reason": "unexpected_menu"},
            )
            return self.record(decision, observedMenu=snapshot.active_menu)
        if reason.startswith("dialogue_active"):
            decision = RecoveryDecision(
                "clear_menu", "dialogue is blocking field work; close it and replan",
                code="DIALOGUE_BLOCKED", action="close_menu", args={"reason": "unexpected_dialogue"},
            )
            return self.record(decision, observedDialogue=True)
        if reason in ("player_using_tool", "player_eating", "saving", "new_day_transition"):
            decision = RecoveryDecision("wait", "player/game is busy (%s); wait for real state" % reason,
                                        code="BUSY")
            return self.record(decision)
        return self.record(RecoveryDecision("abort", "world blocker cannot be recovered safely: %s" % reason,
                                            code="WORLD_BLOCKED"))

    def recover_plan_defer(self, decision: PlanDecision, progress: GoalProgress, goal=None):
        goal = goal or decision.goal
        reason = decision.reason or decision.blocker_code or "unavailable"
        old = progress.deferred_goals.get(goal)
        progress.deferred_goals[goal] = decision.blocker_code or decision.reason
        return self.record(RecoveryDecision("defer", "defer goal %s: %s" % (goal, reason),
                                            code=decision.blocker_code or "GOAL_DEFERRED", goal=goal),
                           previousDeferral=old)

    def recover_failure(self, plan_decision: PlanDecision, outcome, verification, snapshot, world: WorldModel,
                        progress: GoalProgress, spec: TaskSpec):
        step = plan_decision.step
        goal = plan_decision.goal
        target_key = step.target_key if step is not None else ""
        status = outcome.status
        code = outcome.code
        if status == "tick_stall":
            if self.allow_process_recovery:
                return self.record(RecoveryDecision(
                    "process_recovery",
                    "game Tick stalled; treat %s as uncertain, recover process without replaying it" % outcome.action,
                    code="TICK_STALL"), outcome=outcome.summary())
            return self.record(RecoveryDecision(
                "abort", "game Tick stalled; command %s is uncertain and will not be replayed" % outcome.command_id,
                code="TICK_STALL"), outcome=outcome.summary())
        if status == "process_lost":
            if self.allow_process_recovery:
                return self.record(RecoveryDecision(
                    "process_recovery", "game process was lost; recover explicitly and resume from verified state",
                    code="PROCESS_LOST"), outcome=outcome.summary())
            return self.record(RecoveryDecision("abort", "game process is gone; task cannot continue safely",
                                                code="PROCESS_LOST"))
        if outcome.uncertain:
            return self.record(RecoveryDecision(
                "abort", "transport failed with uncertain effect for %s (id=%s, code=%s); refuse blind replay" %
                (outcome.action, outcome.command_id, code), code="UNCERTAIN_EFFECT"), outcome=outcome.summary())
        if code in ("POLICY_DENIED", "UNSUPPORTED_CAPABILITY", "UNKNOWN_CAPABILITY", "UNSUPPORTED"):
            return self.record(RecoveryDecision("abort", "capability/policy violation: %s %s" % (outcome.action, code),
                                                code=code))
        if code in ("BAD_ARGUMENT", "BAD_REQUEST", "BRIDGE_INCOMPLETE"):
            return self.record(RecoveryDecision("abort", "non-retryable protocol error: %s %s" % (code, outcome.message),
                                                code=code))
        current_menu = snapshot.active_menu if snapshot is not None else None
        if current_menu or (snapshot is not None and snapshot.dialogue_up):
            decision = RecoveryDecision(
                "clear_menu", "unexpected menu/dialogue blocks recovery; close it then replan [%s]" % code,
                code="MENU_BLOCKED", action="close_menu", args={},
            )
            return self.record(decision, failedAction=outcome.summary())
        keys = []
        if target_key:
            if target_key.startswith("soil:"):
                keys = [target_key]
            elif target_key.startswith("stand:"):
                keys = [target_key]
            elif target_key.startswith("litter:"):
                keys = [target_key]
            elif target_key.startswith("till:") or target_key.startswith("water_tile:"):
                # Tile-specific action can become invalid if soil/target changed; retire the soil target.
                parts = target_key.rsplit(":", 1)[-1]
                if "," in parts:
                    x, y = parts.split(",", 1)
                    keys = ["soil:%s,%s" % (x, y)]
            elif target_key.startswith("scan:"):
                # A failed local occupancy query is not evidence of occupancy, but do not
                # spin on the same candidate during this bounded run.
                parts = target_key.rsplit(":", 1)[-1]
                if "," in parts:
                    x, y = parts.split(",", 1)
                    keys = ["soil:%s,%s" % (x, y)]
            elif target_key.startswith(("resource:", "map_probe:", "exit_step:", "plant:", "consume:",
                                        "npc:talk:", "prepare_tool:")):
                keys = [target_key]
        if goal == "leave_farmhouse":
            return self.record(RecoveryDecision("abort", "could not exit FarmHouse: %s %s" % (code, outcome.message),
                                                code=code))
        if code in ("NO_PATH", "ACTION_TIMEOUT", "ACTION_FAILED", "NOT_FOUND", "PRECONDITION_FAILED",
                    "PATH_BLOCKED", "VERIFICATION_FAILED", "GOAL_TARGET_GONE") or not outcome.ok or not verification.ok:
            if not keys and target_key:
                keys = [target_key]
            if progress.replans >= self.max_replans:
                return self.record(RecoveryDecision("abort", "maximum replan budget %d exhausted (last=%s)" %
                                                    (self.max_replans, code), code="MAX_REPLANS_EXCEEDED"))
            return self.record(RecoveryDecision(
                "replan", "action %s failed verification/result (%s); refresh state and choose next plan" % (outcome.action, code),
                code=code, blacklist_keys=keys, goal=goal), outcome=outcome.summary(),
                               verification=verification.summary(), blacklisted=keys)
        return self.record(RecoveryDecision("abort", "unhandled failure: %s %s" % (code, outcome.message), code=code))
