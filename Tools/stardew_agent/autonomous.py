"""Dynamic v4 task planner: observe -> discover tasks -> score -> explain -> act."""

from dataclasses import dataclass
import datetime
from typing import Any, Dict, List, Optional, Tuple

from .long_term import LongTermMemory, LongTermPlanner
from .models import Point
from .tasks import Task, TaskBoard, TaskState
from .verification import VerificationRegistry, variant_for_use_tool
from .world_model import KNOWLEDGE_KNOWN, KNOWLEDGE_STALE, ResourceTarget


HOE_STAMINA_COST = 2.0
WATER_STAMINA_COST = 2.0
TOOL_USE_STAMINA_COST = 2.0


def _utc_now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


class DynamicTaskPlanner:
    """Stateful scheduler layered behind ``TaskPlanner.plan_next``.

    The only mutable game knowledge it uses comes from ``GameSnapshot`` and
    ``WorldModel``.  Budgets and counters live in GoalProgress so an interrupted run
    can resume in the same game session.
    """

    def __init__(self, registry=None, long_term=None, memory=None):
        self.registry = registry or VerificationRegistry.default()
        self.long_term = long_term or LongTermPlanner()
        self.memory = memory or LongTermMemory()
        self.board = TaskBoard()
        self.history: List[Dict[str, Any]] = []
        self._completed_terminal: set = set()
        self._map_probe_attempts = 0
        self._last_task: Optional[Task] = None
        self._not_run: List[Dict[str, Any]] = []

    # ------------------------------------------------------------------ public API

    def plan_next(self, snapshot, world, progress, spec):
        from .planner import PlanDecision

        self.long_term.evaluate(snapshot, world, progress, spec, self.registry)
        self.board = self._build_board(snapshot, world, progress, spec)
        self._not_run = self._build_not_run(snapshot, world, progress, spec)
        eligible = self.board.eligible()
        if not eligible:
            partial, blocker, detail = self._finish_state(snapshot, world, progress, spec)
            reason = self._no_action_reason(snapshot, world, progress, spec, blocker, detail)
            self.board.select(None, reason)
            self._mark_deferred(progress, spec, blocker, detail)
            self._last_task = None
            return PlanDecision(
                "finish", reason, blocker_code=blocker, partial=partial,
                plan_preview=["no eligible actionable task", "blocker=%s" % blocker],
                task_id="", task_kind="finish", priority=0.0, score=0.0,
                alternatives=self.board.alternatives(),
                rationale=self._finish_rationale(snapshot, world, progress, spec, eligible),
            )
        chosen = eligible[0]
        self.board.select(chosen, chosen.explanation)
        self._last_task = chosen
        decision = self._materialize(chosen, snapshot, world, progress, spec)
        if decision is None:
            # Materialization should only fail if preconditions changed between generation
            # and step building. Treat that as a bounded deferral, never a blind action.
            self.board.select(None, "selected task %s could not be materialized safely" % chosen.id)
            chosen.status = TaskState.BLOCKED
            chosen.blockers.append("PRECONDITION_CHANGED_DURING_MATERIALIZATION")
            return PlanDecision(
                "finish", "task %s changed during planning; replan from fresh observation" % chosen.id,
                blocker_code="PRECONDITION_CHANGED", partial=True,
                alternatives=self.board.alternatives(),
                task_id=chosen.id, task_kind=chosen.kind, priority=chosen.priority, score=chosen.priority,
                rationale=chosen.explanation,
            )
        return decision

    def note_outcome(self, decision, outcome, verification, after=None, applied=None):
        """Record a real action attempt. Called by AgentController after verification."""
        record = {
            "time": _utc_now(), "taskId": decision.task_id, "taskKind": decision.task_kind,
            "goal": decision.goal, "action": outcome.action, "args": dict(outcome.args),
            "commandId": outcome.command_id, "executionCode": outcome.code,
            "executionStatus": outcome.status, "verificationOk": bool(verification.ok),
            "verificationFailures": list(verification.failures),
            "effect": dict(verification.effect), "terminal": bool(decision.terminal),
            "progressApplied": dict(applied or {}),
        }
        before_snap = decision.metadata.get("_task") if isinstance(decision.metadata, dict) else None
        if isinstance(after, object) and after is not None and hasattr(after, "player"):
            record["staminaAfter"] = after.player.stamina
            record["inventoryAfter"] = after.player.item_counts()
        if decision.task_kind == "map_probe_boundary":
            self._map_probe_attempts += 1
        task = self.board.by_id(decision.task_id) if self.board is not None else None
        if verification.ok and decision.terminal:
            if task is not None:
                task.status = TaskState.COMPLETED
            self._completed_terminal.add(decision.task_id)
            record["taskStatus"] = TaskState.COMPLETED
        elif verification.ok:
            record["taskStatus"] = "IN_PROGRESS"
        else:
            if task is not None and decision.terminal:
                task.status = TaskState.FAILED if outcome.status not in ("tick_stall", "process_lost") else TaskState.DEFERRED
            record["taskStatus"] = "ATTEMPT_FAILED_TERMINAL" if decision.terminal else "ATTEMPT_FAILED_NONTERMINAL"
        self.history.append(record)
        # Keep history bounded in long sessions; report evidence remains in steps/raw JSONL.
        if len(self.history) > 400:
            self.history = self.history[-400:]

    def summary(self, progress=None, spec=None):
        return {
            "board": self.board.snapshot(),
            "longTerm": self.long_term.summary(),
            "taskHistory": list(self.history),
            "notRun": list(self._not_run),
            "mapProbeAttempts": self._map_probe_attempts,
        }

    # ------------------------------------------------------------------ board construction

    def _build_board(self, snapshot, world, progress, spec):
        board = TaskBoard()
        self.board = board
        loc = snapshot.location
        if loc != spec.target_location:
            self._build_map_tasks(board, snapshot, world, progress, spec)
            self._maybe_return_task(board, snapshot, world, progress, spec)
            if loc == "FarmHouse" and not board.tasks:
                self._add_structural_task(board, snapshot, world, progress, spec)
            self._score_all(board, snapshot, world, spec)
            return board
        self._build_farm_tasks(board, snapshot, world, progress, spec)
        self._build_resource_tasks(board, snapshot, world, progress, spec)
        self._build_npc_tasks(board, snapshot, world, progress, spec)
        self._build_map_tasks(board, snapshot, world, progress, spec)
        self._maybe_return_task(board, snapshot, world, progress, spec)
        self._score_all(board, snapshot, world, spec)
        return board

    def _new_task(self, **kwargs):
        task = Task(**kwargs)
        self.board.add(task)
        return task

    def _score_all(self, board, snapshot, world, spec):
        for task in board.tasks:
            self._score_task(task, snapshot, world, spec)

    def _score_task(self, task: Task, snapshot, world, spec):
        player = snapshot.player
        target = task.target
        if isinstance(target.get("x"), int) and isinstance(target.get("y"), int) and snapshot.player_tile:
            distance = snapshot.player_tile.distance_to(Point(target["x"], target["y"]))
        else:
            distance = 0
        bonuses = self.long_term.bonus_for(task.kind)
        time_bonus_key = "resource_" + str(task.metadata.get("resourceKind") or "")
        if task.kind == "resource_clear" and time_bonus_key in self.long_term.task_bonuses:
            bonuses = self.long_term.bonus_for(time_bonus_key)
        already_blocked = task.status in (TaskState.BLOCKED, TaskState.NOT_RUN, TaskState.DEFERRED)
        now = snapshot.clock_minutes
        if not already_blocked and now is not None and now >= spec.work_end_minutes:
            task.status = TaskState.BLOCKED
            task.blockers.append("TIME_WINDOW_ENDED")
        if not already_blocked and (player.exhausted or (player.stamina is not None and player.stamina <= spec.min_stamina_reserve)):
            task.status = TaskState.BLOCKED
            task.blockers.append("STAMINA_RESERVE")
        if not already_blocked and task.estimated_stamina > 0:
            if player.stamina is None:
                task.status = TaskState.BLOCKED
                task.blockers.append("STAMINA_UNKNOWN")
            elif player.stamina - task.estimated_stamina < spec.min_stamina_reserve:
                task.status = TaskState.BLOCKED
                task.blockers.append("STAMINA_RESERVE")
        if not already_blocked and task.metadata.get("needsInventorySlot") and player.free_slots == 0:
            predicted = str(task.metadata.get("predictedItem") or "")
            existing = player.find_item(predicted) if predicted and predicted != "forage item" else None
            if existing is None:
                task.status = TaskState.BLOCKED
                task.blockers.append("INVENTORY_FULL")
        if not already_blocked and now is not None:
            remaining = max(0.0, float(spec.work_end_minutes - now))
            if remaining < max(1.0, task.estimated_game_minutes):
                task.status = TaskState.BLOCKED
                task.blockers.append("INSUFFICIENT_WORK_TIME")
        if task.kind == "resource_clear" and not already_blocked:
            required_tool = str(task.metadata.get("requiredTool") or "")
            if required_tool and not player.has_tool(required_tool):
                task.status = TaskState.BLOCKED
                task.blockers.append("MISSING_TOOL:%s" % required_tool)
        distance_penalty = distance * 0.35
        time_penalty = task.estimated_game_minutes * 0.15
        score = task.base_priority + bonuses + task.benefit + task.urgency - distance_penalty - time_penalty
        task.priority = max(0.0, score)
        task.score_breakdown = {
            "base": task.base_priority, "longTermBonus": bonuses, "benefit": task.benefit,
            "urgency": task.urgency, "distancePenalty": -distance_penalty,
            "timePenalty": -time_penalty, "total": task.priority,
        }
        if task.status == TaskState.CANDIDATE:
            task.status = TaskState.BLOCKED if task.blockers else TaskState.ELIGIBLE
        if task.eligible:
            task.explanation = self._explain(task, distance, len(self.board.eligible()))
        elif task.blockers:
            task.explanation = "%s is not executable now: %s" % (task.title, ", ".join(task.blockers))

    def _explain(self, task, distance, eligible_count):
        parts = [
            "score %.2f = base %.1f + long-term %.1f + benefit %.1f + urgency %.1f - distance %.1f (Manhattan %d) - time %.1f"
            % (task.priority, task.base_priority, task.score_breakdown.get("longTermBonus", 0.0),
               task.benefit, task.urgency, distance * 0.35, distance,
               task.estimated_game_minutes * 0.15),
        ]
        if task.preconditions:
            parts.append("preconditions: " + "; ".join(task.preconditions))
        parts.append("estimated stamina %.1f, game time %.1f min, %d eligible tasks compared"
                     % (task.estimated_stamina, task.estimated_game_minutes, eligible_count))
        return "; ".join(parts)

    # ------------------------------------------------------------------ map exploration

    def _boundary_layout(self, snapshot, world):
        loc = snapshot.location
        record = world.map_records.get(loc) if loc else None
        width = snapshot.map_width if snapshot.map_width is not None else (record.width if record else None)
        height = snapshot.map_height if snapshot.map_height is not None else (record.height if record else None)
        if not isinstance(width, int) or not isinstance(height, int) or width <= 0 or height <= 0:
            return []
        player = snapshot.player_tile or Point(0, 0)
        # Generic map edges, not hard-coded door coordinates. We exhaust the nearest
        # candidate edge first; interior rooms normally expose their opening on the south wall.
        edges = []
        bottom = [(abs(x - player.x), x, height - 1, 0, 1) for x in range(width)]
        edges.append(sorted(bottom))
        right = [(abs(y - player.y), width - 1, y, 1, 0) for y in range(height - 1)]
        edges.append(sorted(right))
        left = [(abs(y - player.y), 0, y, -1, 0) for y in range(height - 1)]
        edges.append(sorted(left))
        top = [(abs(x - player.x), x, 0, 0, -1) for x in range(width - 1)]
        edges.append(sorted(top))
        return edges

    def _build_map_tasks(self, board, snapshot, world, progress, spec):
        if not spec.explore_map:
            return
        loc = snapshot.location
        target_is_farm = loc == spec.target_location
        if target_is_farm and not spec.explore_beyond_farm:
            return
        if spec.max_exploration_transitions >= 0 and len(world.transitions) >= spec.max_exploration_transitions:
            return
        if self._map_probe_attempts >= spec.map_probe_budget:
            return
        edges = self._boundary_layout(snapshot, world)
        if not edges:
            return
        player = snapshot.player_tile
        forced = loc != spec.target_location and loc == "FarmHouse"
        for edge in edges:
            known_passable = []
            unknown = []
            for _, x, y, dx, dy in edge:
                point = Point(x, y)
                if (world.is_failed("map_probe:%s:%d,%d" % (loc, x, y)) or
                        world.is_failed("exit_step:%s:%d,%d" % (loc, x, y)) or
                        world.is_failed("stand:%d,%d" % (x, y))):
                    continue
                state = world.tile_knowledge_state(point)
                tile = world.tile_at(point)
                if state == KNOWLEDGE_KNOWN and isinstance(tile, dict):
                    if tile.get("passable") is True and tile.get("water") is not True:
                        known_passable.append((x, y, dx, dy))
                elif state in ("unknown", KNOWLEDGE_STALE) and len(unknown) < 4:
                    unknown.append((x, y, dx, dy))
            if known_passable:
                x, y, dx, dy = known_passable[0]
                out_x, out_y = x + dx, y + dy
                if out_x < 0 or out_y < 0:
                    continue
                is_at = player is not None and player.x == x and player.y == y
                task_id = "map:exit:%s:%d,%d" % (loc, x, y)
                if task_id in self._completed_terminal:
                    continue
                title = ("step through discovered opening (%d,%d) and verify a real location transition" % (x, y)
                         if is_at else "walk to discovered passable boundary opening (%d,%d)" % (x, y))
                task = self._new_task(
                    id=task_id, kind="explore_transition", goal="explore_transition", title=title,
                    preconditions=["boundary tile observed passable in current snapshot TTL",
                                   "outward step uses game PathFindController and real location check"],
                    target={"kind": "map_opening", "x": x, "y": y, "outwardX": out_x,
                            "outwardY": out_y, "direction": [dx, dy], "atBoundary": is_at},
                    required_items=[], estimated_stamina=0.0,
                    estimated_game_minutes=max(1.0, ((player.distance_to(Point(x, y)) if player else 0) * 0.12) + 1.0),
                    base_priority=97.0 if forced else 30.0,
                    benefit=8.0 if forced else 3.0, urgency=4.0 if forced else 0.0,
                    success_criteria=["player location differs from previous location and is world-ready"]
                    if is_at else ["player reaches observed boundary tile without location change"],
                    failure_reasons=["NO_PATH", "outward step did not trigger a location transition"],
                    recovery_strategy="blacklist this candidate exit and continue boundary exploration; never replay a failed transition blindly",
                    metadata={"location": loc, "atBoundary": is_at, "forcedExit": forced,
                              "terminal": is_at, "mapWidth": snapshot.map_width, "mapHeight": snapshot.map_height},
                )
                task.metadata["terminal"] = is_at
                return
            if unknown and self._map_probe_attempts + len([h for h in self.history if h.get("taskKind") == "map_probe_boundary" and not h.get("verificationOk")]) < spec.map_probe_budget + 20:
                for x, y, dx, dy in unknown:
                    if self._map_probe_attempts >= spec.map_probe_budget:
                        return
                    task_id = "map:probe:%s:%d,%d" % (loc, x, y)
                    if task_id in self._completed_terminal:
                        continue
                    self._new_task(
                        id=task_id, kind="map_probe_boundary", goal="map_probe_boundary",
                        title="probe map-boundary tile (%d,%d) for a passable opening" % (x, y),
                        preconditions=["tile knowledge unknown or stale", "read-only get_tile query"],
                        target={"x": x, "y": y, "outwardX": x + dx, "outwardY": y + dy, "direction": [dx, dy]},
                        required_items=[], estimated_stamina=0.0, estimated_game_minutes=1.0,
                        base_priority=91.0 if forced else 26.0, benefit=3.0 if forced else 1.0,
                        urgency=3.0 if forced else 0.0,
                        success_criteria=["get_tile returns structured tile evidence", "world map knowledge updated incrementally"],
                        failure_reasons=["read-only query failure", "tile not passable"],
                        recovery_strategy="keep prior knowledge on failure; blacklist failed probe and inspect next boundary tile",
                        metadata={"location": loc, "edge": [dx, dy], "needsInventorySlot": False},
                    )
                return

    # ------------------------------------------------------------------ farm tasks

    def _build_farm_tasks(self, board, snapshot, world, progress, spec):
        player = snapshot.player
        for crop in world.ready_crop_targets(fresh_only=True)[:6]:
            if not self.registry.may_schedule("harvest", "ready_crop"):
                continue
            if progress.harvested_ready >= max(1, spec.harvest_ready_budget):
                continue
            tid = "task:harvest:%d,%d" % (crop.x, crop.y)
            if tid in self._completed_terminal:
                continue
            stands = world.safe_stand_tiles(crop.point)
            blockers = []
            if not stands and not (player.tile and player.tile.chebyshev_to(crop.point) <= 1):
                blockers.append("NO_SAFE_STAND_TILE")
            task = self._new_task(
                id=tid, kind="harvest_ready", goal="harvest_ready",
                title="harvest mature crop at (%d,%d)" % (crop.x, crop.y),
                preconditions=["fresh terrain shows mature non-dead crop", "real harvest action registered as verified"],
                target={"kind": "crop", "x": crop.x, "y": crop.y, "cropKey": crop.key},
                required_items=[], estimated_stamina=0.0,
                estimated_game_minutes=max(1.0, self._distance(snapshot, crop.point) * 0.1 + 1.0),
                base_priority=86.0, benefit=12.0, urgency=12.0,
                success_criteria=["crop present/harvested evidence changes and get_tile confirms it"],
                failure_reasons=["NOT_READY", "stamina", "target vanished"],
                recovery_strategy="blacklist crop target and replan; harvest is never guessed from ok=true",
                metadata={"needsInventorySlot": True, "predictedItem": "harvest produce"},
            )
            if blockers:
                task.status = TaskState.BLOCKED
                task.blockers.extend(blockers)

        dry = world.dry_soil_targets(fresh_only=True)
        need_water = progress.watered_soil < spec.water_soil
        if need_water and dry:
            can = self._watering_can(player)
            can_ok, water_detail = self._can_has_water(can)
            for soil in dry[:12]:
                if progress.watered_soil >= spec.water_soil:
                    break
                tid = "task:water:%d,%d" % (soil.x, soil.y)
                if tid in self._completed_terminal:
                    continue
                stands = world.safe_stand_tiles(soil.point)
                task = self._new_task(
                    id=tid, kind="water_soil", goal="water_soil",
                    title="water dry tilled soil at (%d,%d)" % (soil.x, soil.y),
                    preconditions=["fresh terrain feature is HoeDirt with watered=false",
                                   "WateringCan in inventory with waterLeft>0 or bottomless",
                                   "orthogonal safe stand tile exists"],
                    target={"kind": "soil", "x": soil.x, "y": soil.y, "cropPresent": soil.has_crop},
                    required_items=["WateringCan (%s)" % water_detail], estimated_stamina=WATER_STAMINA_COST,
                    estimated_game_minutes=max(1.0, self._distance(snapshot, soil.point) * 0.1 + 2.0),
                    base_priority=78.0, benefit=8.0 + (4.0 if soil.has_crop else 0.0), urgency=8.0 + (6.0 if soil.crop_ready else 0.0),
                    success_criteria=["get_tile after action reports HoeDirt.watered=true", "waterLeft decreased unless bottomless"],
                    failure_reasons=["NO_WATER", "NO_CAN", "STAMINA_RESERVE", "NO_SAFE_STAND_TILE", "NO_PATH"],
                    recovery_strategy="defer when water/stamina missing; blacklist failed stand tile and retry another adjacent stand",
                    metadata={"needsInventorySlot": False},
                )
                if can is None:
                    task.status = TaskState.BLOCKED
                    task.blockers.append("NO_WATERING_CAN")
                elif not can_ok:
                    task.status = TaskState.BLOCKED
                    task.blockers.append("NO_WATER")
                if not stands and (player.tile is None or player.tile.distance_to(soil.point) != 1):
                    task.status = TaskState.BLOCKED
                    task.blockers.append("NO_SAFE_STAND_TILE")

        if progress.tilled_soil < spec.till_soil and self.registry.may_schedule("use_tool", "hoe"):
            hypotheses = world.tilling_hypotheses(limit=18)
            for hyp in hypotheses:
                point = hyp.point
                if world.is_failed("soil:%d,%d" % (point.x, point.y)):
                    continue
                tile_state = world.tile_knowledge_state(point)
                local_state = world.local_scan_state(point)
                if local_state == "known_occupied":
                    continue
                if tile_state != KNOWLEDGE_KNOWN:
                    tid = "task:inspect:%d,%d" % (point.x, point.y)
                    if tid in self._completed_terminal:
                        continue
                    self._new_task(
                        id=tid, kind="inspect_tile", goal="inspect_tile",
                        title="inspect candidate tile (%d,%d) read-only before any tillage" % (point.x, point.y),
                        preconditions=["tile is within current surveyed area and not in failed soil set"],
                        target={"kind": "tile", "x": point.x, "y": point.y},
                        required_items=[], estimated_stamina=0.0, estimated_game_minutes=1.0,
                        base_priority=68.0, benefit=1.0,
                        success_criteria=["fresh get_tile evidence ingested; clean tile remains only a hypothesis"],
                        failure_reasons=["read-only query failure"],
                        recovery_strategy="keep old knowledge and try next candidate; never assume missing data means empty",
                        metadata={"stage": "tile_inspection"},
                    )
                    continue
                assessment = world.arability_assessment(point)
                if assessment["status"] != "clean_hypothesis":
                    continue
                if local_state != "known_clear":
                    tid = "task:scan:%d,%d" % (point.x, point.y)
                    if tid in self._completed_terminal:
                        continue
                    self._new_task(
                        id=tid, kind="scan_candidate", goal="scan_candidate",
                        title="locally verify exact tile (%d,%d) has no hidden Litter/terrain" % (point.x, point.y),
                        preconditions=["fresh get_tile is a clean *hypothesis* only",
                                       "broad get_objects was truncated or not local to this tile"],
                        target={"kind": "candidate_tile", "x": point.x, "y": point.y},
                        required_items=[], estimated_stamina=0.0, estimated_game_minutes=1.0,
                        base_priority=69.0, benefit=2.0,
                        success_criteria=["complete radius-0 get_objects + terrain read confirms exact tile unoccupied"],
                        failure_reasons=["read-only query failure", "hidden Litter or terrain present"],
                        recovery_strategy="mark occupied locally and choose another candidate; do not spend stamina on it",
                        metadata={"stage": "occupancy_verification"},
                    )
                    continue
                tid = "task:till:%d,%d" % (point.x, point.y)
                if tid in self._completed_terminal:
                    continue
                stands = world.safe_stand_tiles(point)
                task = self._new_task(
                    id=tid, kind="till_soil", goal="till_soil",
                    title="till clean verified-empty candidate (%d,%d) with Hoe" % (point.x, point.y),
                    preconditions=["fresh get_tile clean hypothesis (not passable=true alone)",
                                   "complete local get_objects proves no hidden Litter/terrain at exact tile",
                                   "Hoe in toolbar", "orthogonal safe stand exists"],
                    target={"kind": "soil_candidate", "x": point.x, "y": point.y},
                    required_items=["Hoe"], estimated_stamina=HOE_STAMINA_COST,
                    estimated_game_minutes=max(1.0, self._distance(snapshot, point) * 0.1 + 2.0),
                    base_priority=74.0, benefit=6.0, urgency=1.0,
                    success_criteria=["get_tile evidence after Hoe shows terrainFeature.kind=HoeDirt", "stamina spent is consistent"],
                    failure_reasons=["NO_HOE", "STAMINA_RESERVE", "NO_ARABLE_TILE", "NO_PATH", "NO_HOE_DIRT_GENERATED"],
                    recovery_strategy="if ok=true but no HoeDirt, blacklist soil:x,y permanently for this run and choose another candidate",
                    metadata={"needsInventorySlot": False, "standCandidates": [p.to_dict() for p in stands[:4]]},
                )
                if not player.has_tool("Hoe"):
                    task.status = TaskState.BLOCKED
                    task.blockers.append("NO_HOE")
                if not stands and (player.tile is None or player.tile.distance_to(point) != 1):
                    task.status = TaskState.BLOCKED
                    task.blockers.append("NO_SAFE_STAND_TILE")
                break

        seeds = player.seed_items()
        if seeds and self.registry.may_schedule("plant", "seed_on_hoedirt") and progress.planted_count < spec.plant_budget:
            for soil in world.empty_tilled_targets(fresh_only=True)[:6]:
                tid = "task:plant:%d,%d" % (soil.x, soil.y)
                if tid in self._completed_terminal:
                    continue
                if world.is_failed("plant:%d,%d" % (soil.x, soil.y)):
                    continue
                seed = seeds[0]
                self._new_task(
                    id=tid, kind="plant", goal="plant",
                    title="plant %s in empty tilled soil (%d,%d)" % (seed.label, soil.x, soil.y),
                    preconditions=["seed category -74 in toolbar", "fresh HoeDirt with crop=null"],
                    target={"kind": "soil", "x": soil.x, "y": soil.y, "seedSlot": seed.slot, "seedName": seed.label},
                    required_items=[seed.label], estimated_stamina=0.0,
                    estimated_game_minutes=max(1.0, self._distance(snapshot, soil.point) * 0.1 + 1.0),
                    base_priority=82.0, benefit=12.0, urgency=6.0,
                    success_criteria=["get_tile shows crop present", "seed stack decreased"],
                    failure_reasons=["SEED_REJECTED", "NO_HOE_DIRT", "NO_STAND_TILE"],
                    recovery_strategy="blacklist tile/seed placement and replan; never infer planting from action ok",
                    metadata={"needsInventorySlot": False, "terminal": True},
                )

        if self.registry.may_schedule("consume", "edible_item") and player.stamina is not None:
            low_threshold = max(25.0, float(player.max_stamina or 270.0) * 0.25)
            if player.stamina < low_threshold and progress.consumed_count < spec.consume_budget:
                for entry in player.inventory:
                    if entry.category in (-5, -4) and entry.stack > 0:
                        tid = "task:consume:%d" % entry.slot
                        if tid in self._completed_terminal:
                            continue
                        if world.is_failed("consume:%d" % entry.slot):
                            continue
                        self._new_task(
                            id=tid, kind="consume", goal="consume",
                            title="eat %s to restore stamina before low-priority work" % entry.label,
                            preconditions=["edible inventory item identified", "consume verified on real device"],
                            target={"kind": "inventory", "slot": entry.slot, "item": entry.label},
                            required_items=[entry.label], estimated_stamina=-15.0, estimated_game_minutes=2.0,
                            base_priority=74.0, benefit=10.0, urgency=10.0,
                            success_criteria=["inventory stack decreased and action reports consumed"],
                            failure_reasons=["NOT_EDIBLE", "ALREADY_FULL", "CONSUME_UNVERIFIED"],
                            recovery_strategy="defer consumption and stop low-priority work when stamina reserve reached",
                            metadata={"needsInventorySlot": False},
                        )

    # ------------------------------------------------------------------ resources / NPC

    def _build_resource_tasks(self, board, snapshot, world, progress, spec):
        if progress.resource_cleared >= spec.resource_actions:
            return
        player = snapshot.player
        targets = world.resource_targets(fresh_only=True)
        by_kind: Dict[str, int] = {}
        for target in targets:
            if progress.resource_cleared >= spec.resource_actions:
                break
            kind_key = target.kind
            if by_kind.get(kind_key, 0) >= 5:
                continue
            tool = target.required_tool
            if target.action != "use_tool" or tool not in ("Axe", "Pickaxe"):
                continue
            variant = "%s_%s" % (tool.lower(), target.kind)
            if target.kind in ("tree", "boulder"):
                variant = "%s_%s" % (tool.lower(), target.kind)
            if not self.registry.may_schedule("use_tool", variant):
                continue
            tid = "task:clear:%s:%d,%d" % (target.kind, target.x, target.y)
            if tid in self._completed_terminal or world.is_failed(target.key):
                continue
            stands = world.safe_stand_tiles(target.point)
            task = self._new_task(
                id=tid, kind="resource_clear", goal="resource_clear",
                title="clear %s at (%d,%d) with %s for %s" %
                      (target.name, target.x, target.y, tool, "/".join(target.estimated_yield)),
                preconditions=["resource observed in fresh structured objects/terrain",
                               "verified real action variant use_tool:%s" % variant,
                               "%s present in toolbar" % tool, "orthogonal safe stand exists",
                               "inventory has room or predicted drop stack exists"],
                target={"kind": "resource", "resourceKind": target.kind, "x": target.x, "y": target.y,
                        "name": target.name, "itemId": target.item_id, "resourceKey": target.key},
                required_items=[tool], estimated_stamina=TOOL_USE_STAMINA_COST,
                estimated_game_minutes=max(1.0, self._distance(snapshot, target.point) * 0.1 + 2.0),
                base_priority=70.0, benefit={"twig": 7.0, "stone": 7.0, "weeds": 5.0, "tree": 8.0, "boulder": 7.0}.get(target.kind, 4.0),
                urgency=0.0,
                success_criteria=["post-action get_objects has no object at target tile",
                                  "inventory count of predicted yield increases after bounded debris pickup wait"],
                failure_reasons=["NO_PATH", "STAMINA_RESERVE", "NO_GAIN_OR_OBJECT_REMAINS", "INVENTORY_FULL"],
                recovery_strategy="one non-idempotent tool use per target; on failure blacklist resource key and select another verified target",
                metadata={"needsInventorySlot": True, "predictedItem": target.estimated_yield[0],
                          "requiredTool": tool, "tool": tool, "resourceKind": target.kind,
                          "variant": variant, "standCandidates": [p.to_dict() for p in stands[:4]]},
            )
            if not player.has_tool(tool):
                task.status = TaskState.BLOCKED
                task.blockers.append("MISSING_TOOL:%s" % tool)
            if not stands and (player.tile is None or not player.tile.adjacent_orthogonal(target.point)):
                task.status = TaskState.BLOCKED
                task.blockers.append("NO_SAFE_STAND_TILE")
            by_kind[kind_key] = by_kind.get(kind_key, 0) + 1
            # Only one tentative task per resource kind is needed for top-N comparison.
            if len(by_kind) >= 3 and all(v >= 2 for v in by_kind.values()):
                break

    def _build_npc_tasks(self, board, snapshot, world, progress, spec):
        if not self.registry.may_schedule("talk", "npc_greet"):
            return
        talked = set(progress.npc_talked)
        count = 0
        for npc in world.npcs_in_current():
            if count >= spec.max_npc_greetings or len(talked) >= spec.max_npc_greetings:
                break
            point = npc.point
            if point is None or npc.name in talked or npc.kind == "monster":
                continue
            tid = "task:talk:%s:%d,%d" % (npc.name, point.x, point.y)
            if tid in self._completed_terminal:
                continue
            if world.is_failed("npc:talk:%s:%d,%d" % (npc.name, point.x, point.y)):
                continue
            near = snapshot.player_tile is not None and snapshot.player_tile.chebyshev_to(point) <= 1
            stands = world.safe_stand_tiles(point)
            task = self._new_task(
                id=tid, kind="npc_greet", goal="npc_talk",
                title="talk to %s at (%d,%d) and verify dialogue opens" % (npc.label, point.x, point.y),
                preconditions=["fresh get_npcs/state characters identifies social NPC", "talk variant real-device verified",
                               "player within one tile (Chebyshev)"],
                target={"kind": "npc", "name": npc.name, "x": point.x, "y": point.y,
                        "friendship": dict(npc.friendship)},
                required_items=[], estimated_stamina=0.0,
                estimated_game_minutes=max(1.0, self._distance(snapshot, point) * 0.1 + 1.0),
                base_priority=64.0, benefit=6.0, urgency=4.0 if npc.friendship.get("talkedToToday") is False else 2.0,
                success_criteria=["talk result handled=true", "fresh state shows DialogueBox/dialogueUp or menu"],
                failure_reasons=["NPC_NOT_ADJACENT", "NO_PATH", "DIALOGUE_UNVERIFIED_OPTIONS"],
                recovery_strategy="walk to safe adjacent tile; if dialogue opens with a question, use only verified dialogue actions, otherwise close_menu and defer",
                metadata={"npc": npc.name, "terminal": True},
            )
            if not near and not stands:
                task.status = TaskState.BLOCKED
                task.blockers.append("NO_SAFE_STAND_TILE")
            count += 1

    def _maybe_return_task(self, board, snapshot, world, progress, spec):
        if snapshot.location in ("Farm", "FarmHouse"):
            return
        now = snapshot.clock_minutes
        player = snapshot.player
        low_time = now is not None and now >= spec.work_end_minutes
        low_stamina = player.exhausted or (player.stamina is not None and player.stamina <= spec.min_stamina_reserve)
        if not (low_time or low_stamina):
            return
        route = world.nearest_observed_route("Farm")
        task = self._new_task(
            id="task:return_farm:%s" % snapshot.location, kind="return_farm", goal="return_farm",
            title="return to the farm before continuing low-priority work",
            preconditions=["time>=work_end or stamina<=reserve", "route composed only of observed map transitions"],
            target={"destination": "Farm", "from": snapshot.location}, required_items=[],
            estimated_stamina=0.0, estimated_game_minutes=1.0, base_priority=120.0, benefit=20.0, urgency=20.0,
            success_criteria=["player location is Farm or FarmHouse"], failure_reasons=["RETURN_ROUTE_UNKNOWN"],
            recovery_strategy="stop safely on farm property; do not guess warp coordinates or sleep",
            metadata={"route": route or []},
        )
        if not route:
            task.status = TaskState.BLOCKED
            task.blockers.append("RETURN_ROUTE_UNKNOWN")

    def _add_structural_task(self, board, snapshot, world, progress, spec):
        # The boundary scanner normally supplies tasks. If map dimensions are absent, ask
        # for a fresh structured state read rather than falling back to lane geometry.
        self._new_task(
            id="map:await-dimensions", kind="inspect_map", goal="inspect_map",
            title="map dimensions unavailable; refresh structured state before boundary exploration",
            preconditions=["snapshot world.map missing"], target={"x": snapshot.player.tile_x or 0, "y": snapshot.player.tile_y or 0},
            required_items=[], estimated_stamina=0.0, estimated_game_minutes=1.0, base_priority=10.0,
            success_criteria=["real map dimensions available"], failure_reasons=["MAP_DIMENSIONS_UNKNOWN"],
            recovery_strategy="do not move blindly without map bounds or observed exits",
            metadata={"blocker": "MAP_DIMENSIONS_UNKNOWN"},
        ).status = TaskState.BLOCKED

    # ------------------------------------------------------------------ action materialization

    def _materialize(self, task, snapshot, world, progress, spec):
        from .planner import PlanDecision, PlanStep

        kind = task.kind
        meta = dict(task.metadata or {})
        step = None
        terminal = bool(meta.get("terminal", kind in (
            "till_soil", "water_soil", "resource_clear", "npc_greet", "harvest_ready",
            "plant", "consume", "explore_transition", "return_farm",
        )))
        if kind == "inspect_tile":
            x, y = task.target["x"], task.target["y"]
            step = PlanStep("get_tile", {"x": x, "y": y}, "inspect_tile",
                            "read-only inspection of candidate (%d,%d); passable/clean is still only a hypothesis" % (x, y),
                            {"query": "tile"}, "soil:%d,%d" % (x, y))
            terminal = True
        elif kind == "scan_candidate":
            x, y = task.target["x"], task.target["y"]
            step = PlanStep("get_objects", {"x": x, "y": y, "radius": 0, "limit": 10, "terrain": True},
                            "scan_candidate",
                            "complete local occupancy read at exact tile (%d,%d) to rule out hidden Litter/terrain" % (x, y),
                            {"query": "candidate_occupancy", "radius": 0}, "scan:%d,%d" % (x, y))
            terminal = True
        elif kind == "map_probe_boundary":
            x, y = task.target["x"], task.target["y"]
            step = PlanStep("get_tile", {"x": x, "y": y}, "map_probe_boundary",
                            "read-only boundary probe for passable openings at (%d,%d)" % (x, y),
                            {"query": "boundary_probe"}, "map_probe:%s:%d,%d" % (task.metadata["location"], x, y))
            terminal = True
        elif kind == "explore_transition":
            x, y = task.target["x"], task.target["y"]
            player = snapshot.player_tile
            if not task.target.get("atBoundary"):
                step = PlanStep("walk_to", {"x": x, "y": y, "max_tiles": 40, "timeout_ticks": 2400},
                                "explore_transition", "walk to the discovered passable boundary opening at (%d,%d)" % (x, y),
                                {"target": [x, y]}, "stand:%d,%d" % (x, y))
                terminal = False
            else:
                ox, oy = task.target["outwardX"], task.target["outwardY"]
                step = PlanStep("walk_to", {"x": ox, "y": oy, "max_tiles": 24, "timeout_ticks": 1800},
                                "explore_transition",
                                "step outward from opening (%d,%d) toward (%d,%d); verify an actual location transition" % (x, y, ox, oy),
                                {"transitionTo": "*", "outward": [ox, oy]}, "exit_step:%s:%d,%d" % (task.metadata["location"], x, y))
                terminal = True
        elif kind == "till_soil":
            step = self._tool_step(task, snapshot, world, progress, "Hoe", "till_soil",
                                   task.target["x"], task.target["y"],
                                   {"tile": [task.target["x"], task.target["y"]], "tool": "Hoe"},
                                   "till:x,y".replace("x,y", "%d,%d" % (task.target["x"], task.target["y"])),
                                   "till clean verified-empty candidate (%d,%d); success requires real HoeDirt" % (task.target["x"], task.target["y"]))
        elif kind == "water_soil":
            x, y = task.target["x"], task.target["y"]
            step = self._tool_step(task, snapshot, world, progress, "WateringCan", "water_soil", x, y,
                                   {"tile": [x, y], "tool": "WateringCan"},
                                   "water_tile:%d,%d" % (x, y),
                                   "water dry HoeDirt at (%d,%d); success requires get_tile watered=true" % (x, y))
        elif kind == "harvest_ready":
            x, y = task.target["x"], task.target["y"]
            player = snapshot.player_tile
            if player is None or player.chebyshev_to(Point(x, y)) > 1:
                stands = world.safe_stand_tiles(Point(x, y))
                if not stands:
                    return None
                stand = stands[0]
                step = PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                                "harvest_ready", "move next to mature crop (%d,%d)" % (x, y),
                                {"target": [stand.x, stand.y]}, "stand:%d,%d" % (stand.x, stand.y))
                terminal = False
            else:
                step = PlanStep("harvest", {"x": x, "y": y}, "harvest_ready",
                                "harvest mature crop at (%d,%d)" % (x, y), {"tile": [x, y]}, "crop:%d,%d" % (x, y))
        elif kind == "plant":
            x, y = task.target["x"], task.target["y"]
            slot = task.target["seedSlot"]
            stand_decision = self._adjacent_or_walk(task, snapshot, world, Point(x, y), "plant")
            if stand_decision is not None:
                step, terminal = stand_decision
            else:
                step = PlanStep("plant", {"slot": slot, "x": x, "y": y}, "plant",
                                "plant %s on empty HoeDirt (%d,%d)" % (task.target.get("seedName"), x, y),
                                {"tile": [x, y], "seedSlot": slot}, "plant:%d,%d" % (x, y))
        elif kind == "consume":
            slot = task.target["slot"]
            step = PlanStep("consume", {"slot": slot}, "consume",
                            "consume edible item in slot %d to recover stamina" % slot,
                            {"slot": slot}, "consume:%d" % slot)
        elif kind == "resource_clear":
            x, y = task.target["x"], task.target["y"]
            tool = meta["tool"]
            desired_slot = snapshot.player.find_tool_slot(tool)
            if (desired_slot is not None and snapshot.player.active_slot == desired_slot and
                    snapshot.player.active_item is None and desired_slot not in progress.prepared_tool_slots):
                step = PlanStep("select_slot", {"slot": desired_slot}, "prepare_tool",
                                "%s is in the reported active slot but activeItem is null/stowed; select slot %d once before using it"
                                % (tool, desired_slot),
                                {"prepareTool": tool, "slot": desired_slot}, "prepare_tool:%d" % desired_slot)
                terminal = False
            else:
                stand_decision = self._adjacent_or_walk(task, snapshot, world, Point(x, y), "resource_clear")
                if stand_decision is not None:
                    step, terminal = stand_decision
                else:
                    step = PlanStep("use_tool", {"tool": tool, "x": x, "y": y}, "resource_clear",
                                    "use verified %s variant %s on %s at (%d,%d); verify removal and drop" %
                                    (tool, meta["variant"], task.target.get("name"), x, y),
                                    {"resourceClear": True, "targetKind": meta["resourceKind"],
                                     "tile": [x, y], "tool": tool}, task.target["resourceKey"])
                    terminal = True
        elif kind == "npc_greet":
            x, y = task.target["x"], task.target["y"]
            player = snapshot.player_tile
            if player is not None and player.chebyshev_to(Point(x, y)) <= 1:
                step = PlanStep("talk", {"npc": task.target["name"]}, "npc_talk",
                                "talk to nearby %s at (%d,%d) and verify dialogue opens" % (task.target["name"], x, y),
                                {"npc": task.target["name"]}, "npc:talk:%s:%d,%d" % (task.target["name"], x, y))
                terminal = True
            else:
                stands = world.safe_stand_tiles(Point(x, y))
                if not stands:
                    return None
                stand = stands[0]
                step = PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                                "npc_talk", "move adjacent to %s at (%d,%d)" % (task.target["name"], x, y),
                                {"target": [stand.x, stand.y]}, "stand:%d,%d" % (stand.x, stand.y))
                terminal = False
        elif kind == "return_farm":
            # No reverse doorway coordinate has been verified for a general map; a known
            # route must be materialized in a future extension. This task remains a safe stop.
            return None
        else:
            return None
        if step is None:
            return None
        if kind in ("till_soil", "water_soil") and step.action in ("walk_to", "select_slot"):
            terminal = False
        preview = []
        if task.title:
            preview.append(task.title)
        for alt in self.board.alternatives(limit=4):
            if alt["id"] != task.id:
                preview.append("%s score=%.2f status=%s" % (alt["id"], alt["score"], alt["status"]))
        return PlanDecision(
            "act", step.reason, goal=task.goal, step=step, plan_preview=preview,
            task_id=task.id, task_kind=task.kind, priority=task.priority, score=task.priority,
            alternatives=self.board.alternatives(), rationale=task.explanation,
            terminal=terminal,
            metadata={"estimatedStamina": task.estimated_stamina, "estimatedGameMinutes": task.estimated_game_minutes,
                      "successCriteria": list(task.success_criteria), "recoveryStrategy": task.recovery_strategy},
        )

    def _adjacent_or_walk(self, task, snapshot, world, target_point, goal):
        from .planner import PlanStep

        player = snapshot.player_tile
        if player is not None and player.adjacent_orthogonal(target_point):
            return None
        stands = world.safe_stand_tiles(target_point)
        if not stands:
            return None
        stand = stands[0]
        return (PlanStep("walk_to", {"x": stand.x, "y": stand.y, "max_tiles": 40, "timeout_ticks": 2400},
                         goal, "move to safe orthogonal work tile (%d,%d) for target (%d,%d)" %
                         (stand.x, stand.y, target_point.x, target_point.y),
                         {"target": [stand.x, stand.y], "workTile": [target_point.x, target_point.y]},
                         "stand:%d,%d" % (stand.x, stand.y)), False)

    def _tool_step(self, task, snapshot, world, progress, tool, goal, x, y, expect, terminal_key, reason):
        from .planner import PlanStep

        slot = snapshot.player.find_tool_slot(tool)
        if (slot is not None and snapshot.player.active_slot == slot and snapshot.player.active_item is None and
                slot not in progress.prepared_tool_slots):
            return PlanStep("select_slot", {"slot": slot}, "prepare_tool",
                            "%s is in reported active slot %d but activeItem is null/stowed; select slot once before tool use"
                            % (tool, slot),
                            {"prepareTool": tool, "slot": slot}, "prepare_tool:%d" % slot)
        adjacent = self._adjacent_or_walk(task, snapshot, world, Point(x, y), goal)
        if adjacent is not None:
            step, _ = adjacent
            return step
        return PlanStep("use_tool", {"tool": tool, "x": x, "y": y}, goal, reason, expect, terminal_key)

    @staticmethod
    def _distance(snapshot, point):
        player = snapshot.player_tile
        return player.distance_to(point) if player is not None else 0

    @staticmethod
    def _watering_can(player):
        return next((i for i in player.inventory if i.is_tool and (
            i.item_type.lower() == "wateringcan" or i.name.lower() in ("watering can", "wateringcan"))), None)

    def _can_has_water(self, can):
        if can is None:
            return False, "missing"
        left = can.tool.get("waterLeft")
        bottomless = can.tool.get("isBottomless") is True
        if isinstance(left, int) and left <= 0 and not bottomless:
            return False, "water_left=0"
        return True, "water_left=%s" % left

    # ------------------------------------------------------------------ no-action and not-run reporting

    def _finish_state(self, snapshot, world, progress, spec):
        met_till = progress.tilled_soil >= spec.till_soil
        met_water = progress.watered_soil >= spec.water_soil
        met_resource = progress.resource_cleared >= spec.resource_actions
        if met_till and met_water and met_resource:
            return False, "GOALS_COMPLETE", "all requested farm/resource quotas are verified by real state"
        now = snapshot.clock_minutes
        if now is not None and now >= spec.work_end_minutes:
            return True, "TIME_WINDOW_ENDED", "work cut-off reached at %s" % snapshot.clock
        if snapshot.player.exhausted or (snapshot.player.stamina is not None and
                                         snapshot.player.stamina <= spec.min_stamina_reserve):
            return True, "STAMINA_RESERVE", "stamina %.1f at reserve %.1f" % (
                snapshot.player.stamina if snapshot.player.stamina is not None else -1, spec.min_stamina_reserve)
        blockers = []
        for task in self.board.tasks:
            blockers.extend(task.blockers)
        joined = " ".join(blockers)
        if not met_resource and ("UNVERIFIED" in joined or not self.registry.may_schedule("use_tool", "axe_twig")):
            return True, "RESOURCE_ACTIONS_NOT_VERIFIED", "requested resource quota cannot be scheduled without verified actions"
        if not met_till:
            if "STAMINA_RESERVE" in blockers:
                return True, "STAMINA_RESERVE", "remaining stamina cannot fund another Hoe use above reserve"
            return True, "NO_ARABLE_CANDIDATE", "no untried clean candidate hypothesis remains; invalid Hoe outcomes are blacklisted"
        if not met_water:
            if "NO_WATER" in joined or "NO_WATERING_CAN" in joined:
                return True, "NO_WATER", "watering quota cannot be met with current WateringCan water"
            return True, "NO_DRY_SOIL", "no fresh unwatered HoeDirt target remains within observed area"
        return True, "GOALS_PENDING", "requested quotas remain unsatisfied; all remaining tasks are blocked"

    def _mark_deferred(self, progress, spec, blocker, detail):
        if progress.tilled_soil < spec.till_soil:
            progress.deferred_goals.setdefault("till_soil", blocker if blocker != "NO_ARABLE_CANDIDATE" else "NO_ARABLE_TILE")
        if progress.watered_soil < spec.water_soil:
            progress.deferred_goals.setdefault("water_soil", blocker)
        if progress.resource_cleared < spec.resource_actions:
            progress.deferred_goals.setdefault("resource_clear", blocker)

    def _finish_rationale(self, snapshot, world, progress, spec, eligible):
        counts = self.board.counts()
        return (
            "No eligible task remains. Quotas verified: till %d/%d, water %d/%d, resources %d/%d; "
            "task board states=%s; clock=%s stamina=%s reserve=%.1f workEnd=%s."
            % (progress.tilled_soil, spec.till_soil, progress.watered_soil, spec.water_soil,
               progress.resource_cleared, spec.resource_actions, counts, snapshot.clock,
               snapshot.player.stamina, spec.min_stamina_reserve, spec.work_end_minutes)
        )

    def _no_action_reason(self, snapshot, world, progress, spec, blocker, detail):
        board_counts = self.board.counts()
        return (
            "%s: %s (till=%d/%d, water=%d/%d, resources=%d/%d, stamina=%s, clock=%s, board=%s)"
            % (blocker, detail, progress.tilled_soil, spec.till_soil,
               progress.watered_soil, spec.water_soil, progress.resource_cleared,
               spec.resource_actions, snapshot.player.stamina, snapshot.clock, board_counts)
        )

    def _build_not_run(self, snapshot, world, progress, spec):
        entries = []

        def add(name, status, reason, required=False):
            entries.append({"task": name, "status": status, "reason": reason, "requiredForCurrentQuotas": bool(required)})

        if not self.registry.may_schedule("harvest", "ready_crop"):
            add("harvest_ready", "NOT_RUN", "UNVERIFIED_ACTION:harvest:ready_crop not accepted on real device")
        elif not world.ready_crop_targets(fresh_only=True):
            add("harvest_ready", "NOT_RUN", "NO_MATURE_CROP_OBSERVED")
        if not self.registry.may_schedule("plant", "seed_on_hoedirt"):
            add("plant", "NOT_RUN", "UNVERIFIED_ACTION:plant:seed_on_hoedirt not accepted on real device")
        elif snapshot.player.seed_count() <= 0:
            add("plant", "NOT_RUN", "NO_SEEDS_IN_INVENTORY")
        if not self.registry.may_schedule("consume", "edible_item"):
            add("consume", "NOT_RUN", "UNVERIFIED_ACTION:consume:edible_item not accepted on real device")
        elif not any(i.category in (-5, -4) for i in snapshot.player.inventory):
            add("consume", "NOT_RUN", "NO_EDIBLE_ITEM_IN_INVENTORY")
        if not self.registry.may_schedule("answer_dialogue", "question_option"):
            add("answer_dialogue", "NOT_RUN", "UNVERIFIED_ACTION:answer_dialogue:question_option not accepted on real device")
        if not self.registry.may_schedule("advance_dialogue", "npc_dialogue"):
            add("advance_dialogue", "NOT_RUN", "UNVERIFIED_ACTION:advance_dialogue:npc_dialogue not accepted on real device")
        unverified_kinds = []
        for target in world.resource_targets(fresh_only=True):
            if target.kind in ("tree", "boulder", "grass", "forage", "interactive") or not target.required_tool:
                label = target.kind
                if label not in unverified_kinds:
                    unverified_kinds.append(label)
        for kind in unverified_kinds:
            tool = {"tree": "axe", "boulder": "pickaxe", "grass": "scythe", "forage": "interact", "interactive": "interact"}.get(kind, "unknown")
            add("resource_" + kind, "NOT_RUN", "UNVERIFIED_OR_UNSUPPORTED_ACTION:%s_%s" % (tool, kind))
        add("sleep_end_of_day", "UNSUPPORTED", "capability sleep is UNSUPPORTED; Agent never calls it or forges day rollover")
        add("save_game", "UNSUPPORTED", "capability save_game is UNSUPPORTED; tests restore/verify disk hashes instead of saving")
        return entries
