"""Host-side autonomous Stardew Valley agent built on the MuMu Automation v2 IPC API."""

from .controller import AgentController, AgentReport, TaskStatus
from .executor import ActionExecutor, ActionPolicy, ExecutionOutcome
from .models import Capabilities, GameSnapshot, StateParseError, parse_snapshot
from .observer import GameObserver, ObservationError
from .planner import GoalProgress, PlanDecision, TaskPlanner, TaskSpec
from .recovery import RecoveryDecision, RecoveryManager
from .verifier import StateVerifier, VerificationResult
from .world_model import WorldModel
from .autonomous import DynamicTaskPlanner
from .long_term import LongTermGoal, LongTermMemory, LongTermPlanner
from .tasks import Task, TaskBoard, TaskState
from .verification import VerificationRecord, VerificationRegistry

__all__ = [
    "ActionExecutor",
    "ActionPolicy",
    "AgentController",
    "AgentReport",
    "Capabilities",
    "DynamicTaskPlanner",
    "ExecutionOutcome",
    "GameObserver",
    "GameSnapshot",
    "GoalProgress",
    "LongTermGoal",
    "LongTermMemory",
    "LongTermPlanner",
    "ObservationError",
    "PlanDecision",
    "RecoveryDecision",
    "RecoveryManager",
    "StateParseError",
    "StateVerifier",
    "TaskPlanner",
    "Task",
    "TaskBoard",
    "TaskSpec",
    "TaskStatus",
    "TaskState",
    "VerificationResult",
    "WorldModel",
    "VerificationRecord",
    "VerificationRegistry",
    "parse_snapshot",
]

AGENT_VERSION = "4.0.0"
