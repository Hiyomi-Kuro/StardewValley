"""ActionExecutor: only structured capabilities, unique ids, idempotent transport retries."""

import datetime
import secrets
import time
from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional

try:  # package import from repo root
    from Tools.mumu_control import ControlError, ControlTimeout, ProcessLostError, TickStallError
except ImportError:  # direct script execution with Tools/ on sys.path
    from mumu_control import ControlError, ControlTimeout, ProcessLostError, TickStallError


READ_ONLY_ACTIONS = frozenset({
    "ping", "get_capabilities", "get_state", "get_locations", "get_npcs",
    "get_farm", "get_tile", "get_objects",
})
FARM_ACTIONS = frozenset({
    "walk_to", "interact", "use_tool", "harvest", "plant", "consume",
    "talk", "answer_dialogue", "advance_dialogue", "select_slot", "close_menu",
})


class ActionPolicy:
    """Least-privilege policy for autonomous farm work.

    No screenshot/OCR/touch exists in the control client at all. Cheat mutations (set_time,
    set_stamina, add_money...), world resets and UNSUPPORTED actions are denied to the planner.
    """

    def __init__(self, allowed=None, capabilities=None):
        self.allowed = frozenset(allowed if allowed is not None else (READ_ONLY_ACTIONS | FARM_ACTIONS))
        self.capabilities = capabilities

    def check(self, action):
        if not isinstance(action, str) or not action:
            return "invalid_action", "action must be a non-empty string"
        if action not in self.allowed:
            if self.capabilities is not None and action in self.capabilities.unsupported:
                return "unsupported", self.capabilities.unsupported[action]
            return "policy_denied", "action %s is not in the autonomous farm policy" % action
        if self.capabilities is not None:
            if action in self.capabilities.unsupported:
                return "unsupported", self.capabilities.unsupported[action]
            if not self.capabilities.is_supported(action):
                return "unknown_capability", "mod capabilities do not advertise %s as supported" % action
        return None, None


@dataclass
class ExecutionOutcome:
    action: str
    args: Dict[str, Any]
    command_id: Optional[str]
    ok: bool
    code: str
    message: str = ""
    data: Dict[str, Any] = field(default_factory=dict)
    state: Optional[Dict[str, Any]] = None
    duplicate: bool = False
    started_tick: Optional[int] = None
    tick: Optional[int] = None
    completed_at: str = ""
    status: str = "ok"
    attempts: int = 0
    attempt_errors: List[Dict[str, Any]] = field(default_factory=list)
    error_type: str = ""
    error_message: str = ""
    uncertain: bool = False
    raw_result: Optional[Dict[str, Any]] = None

    @property
    def transport_failed(self):
        return self.status in ("timeout", "tick_stall", "process_lost", "connection_error")

    def summary(self):
        return {
            "action": self.action,
            "args": self.args,
            "command_id": self.command_id,
            "status": self.status,
            "ok": self.ok,
            "code": self.code,
            "message": self.message,
            "data": self.data,
            "duplicate": self.duplicate,
            "startedTick": self.started_tick,
            "tick": self.tick,
            "completedAt": self.completed_at,
            "attempts": self.attempts,
            "attemptErrors": self.attempt_errors,
            "uncertain": self.uncertain,
        }


class ActionExecutor:
    def __init__(self, control, capabilities, policy=None, command_retries=2,
                 retry_backoff=0.15, clock=time.monotonic, sleeper=time.sleep):
        self.control = control
        self.capabilities = capabilities
        self.policy = policy or ActionPolicy(capabilities=capabilities)
        if self.policy.capabilities is None:
            self.policy.capabilities = capabilities
        self.command_retries = max(0, int(command_retries))
        self.retry_backoff = max(0.0, float(retry_backoff))
        self.clock = clock
        self.sleeper = sleeper
        self._sequence = 0
        self._run_token = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%S") + "-" + secrets.token_hex(3)
        self.calls = 0
        self.history = []

    def new_command_id(self, action):
        self._sequence += 1
        safe = "".join(c if c.isalnum() else "-" for c in action)[:32]
        return "agent-%s-%04d-%s" % (self._run_token, self._sequence, safe)

    def validate(self, action):
        return self.policy.check(action)

    def execute(self, action, args=None, command_id=None, timeout=None, retry=None, metadata=None):
        args = dict(args or {})
        status, detail = self.validate(action)
        if status is not None:
            code = {
                "unsupported": "UNSUPPORTED_CAPABILITY",
                "unknown_capability": "UNKNOWN_CAPABILITY",
                "policy_denied": "POLICY_DENIED",
                "invalid_action": "POLICY_DENIED",
            }[status]
            outcome = ExecutionOutcome(
                action=str(action), args=args, command_id=None, ok=False, code=code,
                message=detail or status, status="unsupported" if status in ("unsupported", "unknown_capability") else "policy_denied",
                uncertain=False,
            )
            self.history.append(self._history_entry(outcome, metadata))
            return outcome
        if command_id is None:
            command_id = self.new_command_id(action)
        max_retries = self.command_retries if retry is None else max(0, int(retry))
        attempts = []
        last_exc = None
        for attempt_index in range(max_retries + 1):
            self.calls += 1
            started = self.clock()
            try:
                kwargs = {"command_id": command_id}
                if timeout is not None:
                    kwargs["timeout"] = timeout
                result = self.control.action(action, args, **kwargs)
                duration = round(self.clock() - started, 4)
                if not isinstance(result, dict) or not isinstance(result.get("ok"), bool):
                    raise ControlError("malformed action result")
                attempts.append({"attempt": attempt_index + 1, "status": "result", "duration": duration,
                                 "code": result.get("code")})
                outcome = self._outcome_from_result(action, args, command_id, result, attempt_index + 1, attempts)
                self.history.append(self._history_entry(outcome, metadata))
                return outcome
            except TickStallError as exc:
                duration = round(self.clock() - started, 4)
                attempts.append({"attempt": attempt_index + 1, "status": "tick_stall", "duration": duration,
                                 "error": str(exc)})
                outcome = ExecutionOutcome(
                    action=action, args=args, command_id=command_id, ok=False, code="HOST_TICK_STALL",
                    message=str(exc), status="tick_stall", attempts=attempt_index + 1,
                    attempt_errors=attempts, error_type=type(exc).__name__, error_message=str(exc),
                    uncertain=True,
                )
                self.history.append(self._history_entry(outcome, metadata, exc))
                return outcome
            except ProcessLostError as exc:
                duration = round(self.clock() - started, 4)
                attempts.append({"attempt": attempt_index + 1, "status": "process_lost", "duration": duration,
                                 "error": str(exc)})
                outcome = ExecutionOutcome(
                    action=action, args=args, command_id=command_id, ok=False, code="HOST_PROCESS_LOST",
                    message=str(exc), status="process_lost", attempts=attempt_index + 1,
                    attempt_errors=attempts, error_type=type(exc).__name__, error_message=str(exc),
                    uncertain=True,
                )
                self.history.append(self._history_entry(outcome, metadata, exc))
                return outcome
            except ControlTimeout as exc:
                duration = round(self.clock() - started, 4)
                attempts.append({"attempt": attempt_index + 1, "status": "timeout", "duration": duration,
                                 "error": str(exc)})
                last_exc = exc
            except ControlError as exc:
                duration = round(self.clock() - started, 4)
                attempts.append({"attempt": attempt_index + 1, "status": "connection_error", "duration": duration,
                                 "error": str(exc)})
                last_exc = exc
            except Exception as exc:  # noqa: BLE001 - unknown transport exception must be explicit
                duration = round(self.clock() - started, 4)
                attempts.append({"attempt": attempt_index + 1, "status": "connection_error", "duration": duration,
                                 "error": "%s: %s" % (type(exc).__name__, exc)})
                last_exc = exc
            if attempt_index < max_retries:
                if self.retry_backoff:
                    self.sleeper(self.retry_backoff * (2 ** attempt_index))
        timed_out = isinstance(last_exc, ControlTimeout)
        outcome = ExecutionOutcome(
            action=action, args=args, command_id=command_id, ok=False,
            code="HOST_TIMEOUT" if timed_out else "HOST_CONNECTION_ERROR",
            message=str(last_exc) if last_exc is not None else "transport failure",
            status="timeout" if timed_out else "connection_error", attempts=len(attempts),
            attempt_errors=attempts, error_type=type(last_exc).__name__ if last_exc else "",
            error_message=str(last_exc) if last_exc is not None else "", uncertain=True,
        )
        self.history.append(self._history_entry(outcome, metadata, last_exc))
        return outcome

    def _outcome_from_result(self, action, args, command_id, result, attempts, attempt_log):
        data = result.get("data")
        state = result.get("state")
        ok = bool(result.get("ok"))
        code = str(result.get("code") or ("OK" if ok else "UNKNOWN_ERROR"))
        return ExecutionOutcome(
            action=action,
            args=args,
            command_id=str(result.get("id") or command_id),
            ok=ok,
            code=code,
            message=str(result.get("message") or ""),
            data=dict(data) if isinstance(data, dict) else {},
            state=dict(state) if isinstance(state, dict) else None,
            duplicate=bool(result.get("duplicate")),
            started_tick=result.get("startedTick") if isinstance(result.get("startedTick"), int) else None,
            tick=result.get("tick") if isinstance(result.get("tick"), int) else None,
            completed_at=str(result.get("completedAt") or ""),
            status="ok" if ok else "failed",
            attempts=attempts,
            attempt_errors=list(attempt_log),
            raw_result=result,
            uncertain=False,
        )

    def _history_entry(self, outcome, metadata, exc=None):
        return {
            "time": datetime.datetime.now(datetime.timezone.utc).isoformat(),
            "metadata": dict(metadata or {}),
            "outcome": outcome.summary(),
            "exception": None if exc is None else type(exc).__name__,
        }
