"""Unified task records and the per-cycle task board used by the v4 planner."""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional


class TaskState:
    CANDIDATE = "CANDIDATE"
    SELECTED = "SELECTED"
    ELIGIBLE = "ELIGIBLE"
    BLOCKED = "BLOCKED"
    DEFERRED = "DEFERRED"
    COMPLETED = "PASS"
    FAILED = "FAIL"
    NOT_RUN = "NOT_RUN"
    UNVERIFIED = "UNVERIFIED"
    UNREACHABLE = "UNREACHABLE"
    SUPERSEDED = "SUPERSEDED"


@dataclass
class Task:
    id: str
    kind: str
    goal: str
    title: str
    preconditions: List[str] = field(default_factory=list)
    target: Dict[str, Any] = field(default_factory=dict)
    required_items: List[str] = field(default_factory=list)
    estimated_stamina: float = 0.0
    estimated_game_minutes: float = 1.0
    base_priority: float = 50.0
    priority: float = 0.0
    urgency: float = 0.0
    benefit: float = 0.0
    success_criteria: List[str] = field(default_factory=list)
    failure_reasons: List[str] = field(default_factory=list)
    recovery_strategy: str = "refresh state, blacklist the failed target, and choose another plan"
    dependencies: List[str] = field(default_factory=list)
    status: str = TaskState.CANDIDATE
    blockers: List[str] = field(default_factory=list)
    score_breakdown: Dict[str, float] = field(default_factory=dict)
    explanation: str = ""
    metadata: Dict[str, Any] = field(default_factory=dict)

    @property
    def eligible(self) -> bool:
        return self.status in (TaskState.SELECTED, TaskState.ELIGIBLE)

    def to_dict(self):
        return {
            "id": self.id, "kind": self.kind, "goal": self.goal, "title": self.title,
            "status": self.status, "preconditions": list(self.preconditions),
            "target": dict(self.target), "requiredItems": list(self.required_items),
            "estimatedStamina": self.estimated_stamina,
            "estimatedGameMinutes": self.estimated_game_minutes,
            "priority": round(self.priority, 3), "basePriority": self.base_priority,
            "urgency": self.urgency, "benefit": self.benefit,
            "successCriteria": list(self.success_criteria),
            "failureReasons": list(self.failure_reasons),
            "recoveryStrategy": self.recovery_strategy,
            "dependencies": list(self.dependencies), "blockers": list(self.blockers),
            "scoreBreakdown": {k: round(v, 3) for k, v in self.score_breakdown.items()},
            "explanation": self.explanation, "metadata": dict(self.metadata),
        }


class TaskBoard:
    """Dynamic per-plan snapshot. Completed history lives in the planner/controller."""

    def __init__(self):
        self.tasks: List[Task] = []
        self.selected_id: Optional[str] = None
        self.decision_reason: str = ""
        self.not_run: List[Dict[str, Any]] = []

    def add(self, task: Task) -> Task:
        self.tasks.append(task)
        return task

    def by_id(self, task_id):
        return next((t for t in self.tasks if t.id == task_id), None)

    def eligible(self):
        return sorted((t for t in self.tasks if t.eligible),
                      key=lambda t: (-t.priority, t.estimated_stamina, t.id))

    def select(self, task: Optional[Task], reason=""):
        for entry in self.tasks:
            if entry.status == TaskState.SELECTED:
                entry.status = TaskState.ELIGIBLE
        self.selected_id = task.id if task else None
        self.decision_reason = reason
        if task is not None:
            task.status = TaskState.SELECTED

    def alternatives(self, limit=6):
        return [
            {"id": t.id, "kind": t.kind, "status": t.status,
             "score": round(t.priority, 3), "blockers": list(t.blockers),
             "estimatedStamina": t.estimated_stamina, "estimatedGameMinutes": t.estimated_game_minutes}
            for t in sorted(self.tasks, key=lambda x: (-x.priority, x.id))[:limit]
        ]

    def counts(self):
        counts: Dict[str, int] = {}
        for task in self.tasks:
            counts[task.status] = counts.get(task.status, 0) + 1
        return counts

    def snapshot(self):
        return {
            "selected": self.selected_id,
            "decisionReason": self.decision_reason,
            "counts": self.counts(),
            "tasks": [t.to_dict() for t in self.tasks],
            "alternatives": self.alternatives(),
            "notRun": list(self.not_run),
        }
