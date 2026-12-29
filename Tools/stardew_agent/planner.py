"""TaskPlanner: state-driven, multi-step farm work planning with explicit preconditions."""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional

from .models import GameSnapshot, Point
from .world_model import WorldModel

HOE_STAMINA_COST = 2.0
WATER_STAMINA_COST = 2.0


@dataclass
class TaskSpec:
    task: str = "farm_daily"
    target_location: str = "Farm"
    clear_litter: int = 0
    till_soil: int = 1
    water_soil: int = 1
    harvest_ready: bool = True
    scan_radius: int = 8
    max_steps: int = 80
    timeout_seconds: float = 240.0
    max_replans: int = 8
    command_retries: int = 2
    exit_inside_x: int = 3
    exit_inside_y: int = 11
    exit_threshold_x: int = 3
    exit_threshold_y: int = 12
    work_x: int = -1
    work_y: int = -1
    # ---- v4 autonomous_day / long_term controls (legacy farm_daily ignores these) ----
    resource_actions: int = 0
    map_probe_budget: int = 32
    max_exploration_transitions: int = 1
    explore_map: bool = True
    explore_beyond_farm: bool = False
    min_stamina_reserve: float = 8.0
    work_end_minutes: int = 1080
    max_npc_greetings: int = 2
    harvest_ready_budget: int = 6
    plant_budget: int = 6
    consume_budget: int = 2

    def validate(self):
        if self.task not in ("farm_daily", "autonomous_day", "long_term"):
            raise ValueError("unsupported task: %s" % self.task)
        for name in ("clear_litter", "till_soil", "water_soil", "max_steps", "max_replans", "command_retries",
                     "resource_actions", "map_probe_budget", "max_npc_greetings", "harvest_ready_budget",
                     "plant_budget", "consume_budget"):
            value = getattr(self, name)
            if not isinstance(value, int) or isinstance(value, bool) or value < 0:
                raise ValueError("%s must be a non-negative integer" % name)
        if not isinstance(self.scan_radius, int) or isinstance(self.scan_radius, bool) or not (3 <= self.scan_radius <= 32):
            raise ValueError("scan_radius must be an integer in [3, 32]")
        if self.max_steps < 1:
            raise ValueError("max_steps must be positive")
        if self.timeout_seconds <= 0:
            raise ValueError("timeout_seconds must be positive")
        if (self.work_x >= 0) != (self.work_y >= 0):
            raise ValueError("work_x and work_y must be provided together")
        if self.work_x < -1 or self.work_y < -1 or self.work_x > 4095 or self.work_y > 4095:
            raise ValueError("work tile coordinates must be in [0,4095] or both -1")
        if isinstance(self.max_exploration_transitions, bool) or not isinstance(self.max_exploration_transitions, int):
            raise ValueError("max_exploration_transitions must be an integer")
        if self.max_exploration_transitions < -1 or self.max_exploration_transitions > 32:
            raise ValueError("max_exploration_transitions must be in [-1,32] (-1 disables the cap)")
        if self.map_probe_budget > 500:
            raise ValueError("map_probe_budget must be <= 500")
        if not isinstance(self.explore_map, bool) or not isinstance(self.explore_beyond_farm, bool):
            raise ValueError("explore_map/explore_beyond_farm must be booleans")
        if isinstance(self.min_stamina_reserve, bool) or not isinstance(self.min_stamina_reserve, (int, float)):
            raise ValueError("min_stamina_reserve must be numeric")
        if self.min_stamina_reserve < 0 or self.min_stamina_reserve > 269:
            raise ValueError("min_stamina_reserve must be in [0,269]")
        if isinstance(self.work_end_minutes, int) and isinstance(self.work_end_minutes, bool):
            raise ValueError("work_end_minutes must be an integer minute-of-day")
        if not isinstance(self.work_end_minutes, int) or not (0 <= self.work_end_minutes <= 1560):
            raise ValueError("work_end_minutes must be an integer in [0,1560]")

    @classmethod
    def from_dict(cls, data):
        allowed = {f.name for f in cls.__dataclass_fields__.values()}
        clean = {k: v for k, v in dict(data or {}).items() if k in allowed}
        spec = cls(**clean)
        spec.validate()
        return spec

    def to_dict(self):
        return {name: getattr(self, name) for name in self.__dataclass_fields__}


@dataclass
class GoalProgress:
    cleared_litter: int = 0
    tilled_soil: int = 0
    watered_soil: int = 0
    harvested_ready: int = 0
    cleared_keys: List[str] = field(default_factory=list)
    tilled_points: List[List[int]] = field(default_factory=list)
    watered_points: List[List[int]] = field(default_factory=list)
    harvested_points: List[List[int]] = field(default_factory=list)
    deferred_goals: Dict[str, str] = field(default_factory=dict)
    replans: int = 0
    # v4 dynamic counters. Kept separate from the legacy four-count summary used by v3 tests.
    resource_cleared: int = 0
    resource_points: List[List[int]] = field(default_factory=list)
    npc_talked: List[str] = field(default_factory=list)
    planted_count: int = 0
    planted_points: List[List[int]] = field(default_factory=list)
    consumed_count: int = 0
    map_probes: int = 0
    inspected_tiles: int = 0
    prepared_tool_slots: List[int] = field(default_factory=list)

    def count(self, goal):
        return {
            "clear_litter": self.cleared_litter,
            "till_soil": self.tilled_soil,
            "water_soil": self.watered_soil,
            "harvest_ready": self.harvested_ready,
        }.get(goal, 0)

    def quota(self, spec: TaskSpec, goal):
        return {
            "clear_litter": spec.clear_litter,
            "till_soil": spec.till_soil,
            "water_soil": spec.water_soil,
            "harvest_ready": 0,
        }.get(goal, 0)

    def required_goals(self, spec: TaskSpec):
        return [g for g in ("clear_litter", "till_soil", "water_soil") if self.quota(spec, g) > 0]

    def pending_goals(self, spec: TaskSpec):
        return [
            g for g in self.required_goals(spec)
            if self.count(g) < self.quota(spec, g) and g not in self.deferred_goals
        ]

    def met(self, spec: TaskSpec, goal):
        return self.count(goal) >= self.quota(spec, goal) or goal in self.deferred_goals

    def complete(self, spec: TaskSpec):
        return all(self.met(spec, goal) for goal in self.required_goals(spec))

    def full_complete(self, spec: TaskSpec):
        return all(self.count(goal) >= self.quota(spec, goal) for goal in self.required_goals(spec))

    def summary(self, spec: TaskSpec):
        return {
            "requiredGoals": self.required_goals(spec),
            "counts": {
                "clear_litter": self.cleared_litter,
                "till_soil": self.tilled_soil,
                "water_soil": self.watered_soil,
                "harvest_ready": self.harvested_ready,
            },
            "quotas": {
                "clear_litter": spec.clear_litter,
                "till_soil": spec.till_soil,
                "water_soil": spec.water_soil,
            },
            "clearedKeys": list(self.cleared_keys),
            "tilledPoints": list(self.tilled_points),
            "wateredPoints": list(self.watered_points),
            "harvestedPoints": list(self.harvested_points),
            "dynamicCounts": {
                "resourceCleared": self.resource_cleared,
                "npcTalked": list(self.npc_talked),
                "planted": self.planted_count,
                "consumed": self.consumed_count,
                "mapProbes": self.map_probes,
                "inspectedTiles": self.inspected_tiles,
                "preparedToolSlots": list(self.prepared_tool_slots),
                "resourcePoints": list(self.resource_points),
                "plantedPoints": list(self.planted_points),
            },
            "deferredGoals": dict(self.deferred_goals),
            "replans": self.replans,
            "complete": self.complete(spec),
            "fullComplete": self.full_complete(spec),
        }

    def to_dict(self):
        return {
            "cleared_litter": self.cleared_litter,
            "tilled_soil": self.tilled_soil,
            "watered_soil": self.watered_soil,
            "harvested_ready": self.harvested_ready,
            "cleared_keys": list(self.cleared_keys),
            "tilled_points": [list(p) for p in self.tilled_points],
            "watered_points": [list(p) for p in self.watered_points],
            "harvested_points": [list(p) for p in self.harvested_points],
            "deferred_goals": dict(self.deferred_goals),
            "replans": self.replans,
            "resource_cleared": self.resource_cleared,
            "resource_points": [list(p) for p in self.resource_points],
            "npc_talked": list(self.npc_talked),
            "planted_count": self.planted_count,
            "planted_points": [list(p) for p in self.planted_points],
            "consumed_count": self.consumed_count,
            "map_probes": self.map_probes,
            "inspected_tiles": self.inspected_tiles,
            "prepared_tool_slots": list(self.prepared_tool_slots),
        }

    @classmethod
    def from_dict(cls, data):
        data = dict(data or {})
        fields = {f.name for f in cls.__dataclass_fields__.values()}
        return cls(**{k: v for k, v in data.items() if k in fields})


@dataclass
class PlanStep:
    action: str
    args: Dict[str, Any]
    goal: str
    reason: str
    expect: Dict[str, Any] = field(default_factory=dict)
    target_key: str = ""

    def to_dict(self):
        return {
            "action": self.action,
            "args": dict(self.args),
            "goal": self.goal,
            "reason": self.reason,
            "expect": dict(self.expect),
            "targetKey": self.target_key,
        }


@dataclass
class PlanDecision:
    kind: str  # act | defer | finish | blocked
    reason: str
    goal: str = ""
    step: Optional[PlanStep] = None
    plan_preview: List[str] = field(default_factory=list)
    blocker_code: str = ""
    partial: bool = False
    task_id: str = ""
    task_kind: str = ""
    priority: float = 0.0
    score: float = 0.0
    alternatives: List[Dict[str, Any]] = field(default_factory=list)
    rationale: str = ""
    terminal: bool = True
    metadata: Dict[str, Any] = field(default_factory=dict)

    def to_dict(self):
        return {
            "kind": self.kind,
            "goal": self.goal,
            "reason": self.reason,
            "step": self.step.to_dict() if self.step else None,
            "planPreview": list(self.plan_preview),
            "blockerCode": self.blocker_code,
            "partial": self.partial,
            "taskId": self.task_id,
            "taskKind": self.task_kind,
            "priority": self.priority,
            "score": self.score,
            "alternatives": list(self.alternatives),
            "rationale": self.rationale,
            "terminal": self.terminal,
            "metadata": dict(self.metadata),
        }


class TaskPlanner:
    def __init__(self, verification_registry=None, long_term_memory=None, long_term_planner=None):
        self.verification_registry = verification_registry
        self.long_term_memory = long_term_memory
        self.long_term_planner = long_term_planner
        self._dynamic = None

    def _dynamic_planner(self):
        if self._dynamic is None:
            from .autonomous import DynamicTaskPlanner
            self._dynamic = DynamicTaskPlanner(
                registry=self.verification_registry, long_term=self.long_term_planner,
                memory=self.long_term_memory,
            )
        return self._dynamic

    def note_outcome(self, decision, outcome, verification, after=None, applied=None):
        if self._dynamic is not None and decision is not None and getattr(decision, "task_id", ""):
            self._dynamic.note_outcome(decision, outcome, verification, after, applied)

    def dynamic_summary(self, progress=None, spec=None):
        if self._dynamic is None:
            return None
        return self._dynamic.summary(progress, spec)

    def _preview(self, spec, progress, current=None):
        preview = []
        if current:
            preview.append(current)
        for goal in progress.pending_goals(spec):
            if goal == current_goal_name(current):
                continue
            preview.append("%s (%d/%d)" % (goal, progress.count(goal), progress.quota(spec, goal)))
        return preview

    def plan_next(self, snapshot: GameSnapshot, world: WorldModel, progress: GoalProgress, spec: TaskSpec) -> PlanDecision:
        if spec.task in ("autonomous_day", "long_term"):
            return self._dynamic_planner().plan_next(snapshot, world, progress, spec)
        if not snapshot.is_world_ready:
            return PlanDecision("blocked", "world is not in a playable loaded state",
                                blocker_code="NOT_IN_WORLD")
        player = snapshot.player_tile
        player_state = snapshot.player
        if snapshot.location == "FarmHouse":
            inside = Point(spec.exit_inside_x, spec.exit_inside_y)
            threshold = Point(spec.exit_threshold_x, spec.exit_threshold_y)
            if player != inside:
                step = PlanStep(
                    action="walk_to",
                    args={"x": inside.x, "y": inside.y, "max_tiles": 32, "timeout_ticks": 1200},
                    goal="leave_farmhouse",
                    reason="leave the farmhouse through the south doorway to reach outdoor farm work",
                    expect={"target": [inside.x, inside.y]},
                    target_key="exit_inside:%d,%d" % (inside.x, inside.y),
                )
                return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                    plan_preview=self._preview(spec, progress, "walk_to doorway (3,11)"))
            step = PlanStep(
                action="walk_to",
                args={"x": threshold.x, "y": threshold.y, "max_tiles": 32, "timeout_ticks": 1500},
                goal="leave_farmhouse",
                reason="step through the farmhouse threshold; the game may report ACTION_FAILED on warp, so verify location",
                expect={"transitionTo": spec.target_location},
                target_key="exit_threshold:%d,%d" % (threshold.x, threshold.y),
            )
            return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                plan_preview=self._preview(spec, progress, "walk_to threshold (3,12)"))
        if snapshot.location != spec.target_location:
            return PlanDecision("blocked", "agent is at %s, expected FarmHouse or %s" %
                                (snapshot.location, spec.target_location), blocker_code="WRONG_LOCATION")
        # 1. Harvest mature crops first (opportunistic; not required when this save has none).
        if spec.harvest_ready and "harvest_ready" not in progress.deferred_goals:
            ready = world.ready_crop_targets()
            if ready:
                target = ready[0]
                decision = self._harvest_plan(snapshot, world, target, player, progress, spec)
                if decision is not None:
                    return decision
        if progress.complete(spec):
            partial = not progress.full_complete(spec)
            return PlanDecision("finish", "all required farm goals are achieved or explicitly deferred",
                                plan_preview=[], partial=partial)
        require_goals = progress.required_goals(spec)
        pending = progress.pending_goals(spec)
        if not pending:
            return PlanDecision("finish", "all required farm goals are achieved or explicitly deferred",
                                partial=not progress.full_complete(spec))

        # 2. Water existing or freshly tilled dry soil toward the water quota.
        if "water_soil" in pending:
            dry = world.dry_soil_targets()
            if dry:
                target = dry[0]
                decision = self._water_plan(snapshot, world, target, player, progress, spec)
                if decision is not None:
                    return decision
            elif "till_soil" not in pending:
                return PlanDecision("defer", "no unwatered tilled soil is visible within scan radius",
                                    goal="water_soil", blocker_code="NO_DRY_SOIL",
                                    plan_preview=self._preview(spec, progress, "water_soil"))

        # 3. Clear nearby litter.
        if "clear_litter" in pending:
            litter = world.litter_targets()
            if not litter:
                return PlanDecision("defer", "no reachable litter targets remain in scan radius",
                                    goal="clear_litter", blocker_code="NO_LITTER_TARGETS",
                                    plan_preview=self._preview(spec, progress, "clear_litter"))
            target = litter[0]
            # GameLocation.checkAction only removes Litter when the farmer occupies that
            # exact tile; a structured walk_to cannot path onto occupied litter.  Only pick
            # it up when the real state already places the player on it; otherwise defer
            # instead of looping on handled=false or trying an unverified tool shortcut.
            if player == target.point:
                step = PlanStep(
                    action="interact",
                    args={"x": target.x, "y": target.y},
                    goal="clear_litter",
                    reason="clear nearby %s at (%d,%d) using the game's real action check" % (target.name, target.x, target.y),
                    expect={"targetObject": target.name},
                    target_key=target.key,
                )
            else:
                return PlanDecision(
                    "defer",
                    "litter at (%d,%d) is not on the player's current tile; the game's checkAction "
                    "only collects Litter from the occupied tile and walk_to rejects occupied targets"
                    % (target.x, target.y),
                    goal="clear_litter", blocker_code="LITTER_REQUIRES_SAME_TILE",
                    plan_preview=self._preview(spec, progress, "clear_litter"),
                )
            return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                plan_preview=self._preview(spec, progress, "clear_litter %s %s" % (target.name, target.point.to_dict())))

        # 4. Till a verified clean tile, then let the next observation decide where to water.
        if "till_soil" in pending:
            decision = self._till_plan(snapshot, world, player, progress, spec)
            if decision is not None:
                return decision
        return PlanDecision("finish", "no pending goals remain for this cycle",
                            partial=not progress.full_complete(spec))

    def _has_watering_can(self, snapshot, player):
        item = next((i for i in player.inventory if i.name.lower() in ("watering can", "wateringcan") or
                     i.item_type.lower() == "wateringcan"), None)
        if item is None:
            return False, "water_left=missing"
        water_left = item.tool.get("waterLeft")
        bottomless = item.tool.get("isBottomless") is True
        if isinstance(water_left, int) and water_left <= 0 and not bottomless:
            return False, "water_left=0"
        return True, "water_left=%s" % water_left

    def _harvest_plan(self, snapshot, world, target, player, progress, spec):
        if player.chebyshev_to(target.point) <= 1:
            step = PlanStep("harvest", {"x": target.x, "y": target.y}, "harvest_ready",
                            "harvest the ready crop at (%d,%d) and verify crop removal" % (target.x, target.y),
                            {"tile": [target.x, target.y]}, target.key)
            return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                plan_preview=self._preview(spec, progress, "harvest_ready"))
        stands = world.stand_tiles(target.point)
        if not stands:
            return PlanDecision("defer", "ready crop has no standable adjacent tile",
                                goal="harvest_ready", blocker_code="NO_STAND_TILE",
                                plan_preview=self._preview(spec, progress, "harvest_ready"))
        stand = stands[0]
        step = PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                        "harvest_ready", "route adjacent to the ready crop at (%d,%d)" % (target.x, target.y),
                        {"target": [stand.x, stand.y]}, "stand:%d,%d" % (stand.x, stand.y))
        return PlanDecision("act", step.reason, goal=step.goal, step=step,
                            plan_preview=self._preview(spec, progress, "harvest_ready"))

    def _water_plan(self, snapshot, world, target, player, progress, spec):
        player_state = snapshot.player
        has_can, detail = self._has_watering_can(snapshot, player_state)
        if not has_can:
            return PlanDecision("defer", "WateringCan cannot water (%s)" % detail,
                                goal="water_soil", blocker_code="NO_WATER",
                                plan_preview=self._preview(spec, progress, "water_soil"))
        stamina = player_state.stamina if player_state.stamina is not None else 0.0
        if player_state.exhausted or stamina < WATER_STAMINA_COST:
            return PlanDecision("defer", "stamina %.1f below WateringCan cost %.1f" % (stamina, WATER_STAMINA_COST),
                                goal="water_soil", blocker_code="STAMINA_LOW",
                                plan_preview=self._preview(spec, progress, "water_soil"))
        stands = world.stand_tiles(target.point)
        if not stands:
            return PlanDecision("defer", "no safe orthogonal stand tile remains for watering (%d,%d)" % (target.x, target.y),
                                goal="water_soil", blocker_code="NO_STAND_TILE",
                                plan_preview=self._preview(spec, progress, "water_soil"))
        stand = stands[0]
        if player != stand:
            step = PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                            "water_soil", "move orthogonally adjacent to dry soil at (%d,%d)" % (target.x, target.y),
                            {"target": [stand.x, stand.y]}, "stand:%d,%d" % (stand.x, stand.y))
        else:
            step = PlanStep("use_tool", {"tool": "WateringCan", "x": target.x, "y": target.y},
                            "water_soil", "water the dry tilled soil at (%d,%d) and verify watered=true" % (target.x, target.y),
                            {"tile": [target.x, target.y]}, "water_tile:%d,%d" % (target.x, target.y))
        return PlanDecision("act", step.reason, goal=step.goal, step=step,
                            plan_preview=self._preview(spec, progress, "water_soil"))

    def _till_plan(self, snapshot, world, player, progress, spec):
        player_state = snapshot.player
        if not player_state.has_tool("Hoe"):
            return PlanDecision("defer", "Hoe is not present in the toolbar",
                                goal="till_soil", blocker_code="NO_HOE",
                                plan_preview=self._preview(spec, progress, "till_soil"))
        stamina = player_state.stamina if player_state.stamina is not None else 0.0
        if player_state.exhausted or stamina < HOE_STAMINA_COST:
            return PlanDecision("defer", "stamina %.1f below Hoe cost %.1f" % (stamina, HOE_STAMINA_COST),
                                goal="till_soil", blocker_code="STAMINA_LOW",
                                plan_preview=self._preview(spec, progress, "till_soil"))
        if spec.work_x >= 0 and not world.is_failed("soil:%d,%d" % (spec.work_x, spec.work_y)):
            candidates = [Point(spec.work_x, spec.work_y)]
        else:
            candidates = world.arable_candidates(limit=12)
        while candidates:
            candidate = candidates[0]
            key = "soil:%d,%d" % (candidate.x, candidate.y)
            if not world.is_cached_arable(candidate):
                step = PlanStep("get_tile", {"x": candidate.x, "y": candidate.y},
                                "till_soil", "inspect clean candidate (%d,%d) before tilling" % (candidate.x, candidate.y),
                                {"arable": True}, key)
                return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                    plan_preview=self._preview(spec, progress, "till_soil at %s" % candidate.to_dict()))
            stands = world.stand_tiles(candidate)
            if not stands:
                world.mark_failed(key, "no standable orthogonal tile")
                candidates = world.arable_candidates(limit=12)
                continue
            stand = stands[0]
            if player != stand:
                step = PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                                "till_soil", "walk to orthogonal work tile (%d,%d) for tilling (%d,%d)" %
                                (stand.x, stand.y, candidate.x, candidate.y),
                                {"target": [stand.x, stand.y], "workTile": [candidate.x, candidate.y]},
                                "stand:%d,%d" % (stand.x, stand.y))
            else:
                step = PlanStep("use_tool", {"tool": "Hoe", "x": candidate.x, "y": candidate.y},
                                "till_soil", "till the verified clean tile (%d,%d) with the Hoe" % (candidate.x, candidate.y),
                                {"tile": [candidate.x, candidate.y], "tool": "Hoe"},
                                "till:%d,%d" % (candidate.x, candidate.y))
            return PlanDecision("act", step.reason, goal=step.goal, step=step,
                                plan_preview=self._preview(spec, progress, "till_soil at %s" % candidate.to_dict()))
        return PlanDecision("defer", "no clean verified arable candidate tiles remain in scan radius",
                            goal="till_soil", blocker_code="NO_ARABLE_TILE",
                            plan_preview=self._preview(spec, progress, "till_soil"))


def current_goal_name(preview_entry):
    if not preview_entry:
        return None
    text = str(preview_entry)
    return text.split(" ", 1)[0]
