"""Long-horizon goals plus a provenance-separated persistent farm memory.

Three buckets are deliberately never merged:
  * facts        - directly observed through structured game state / API results;
  * inferences   - Agent conclusions from observations (for example NO_PATH);
  * unverified   - hypotheses or action variants not yet accepted on the real device.
"""

from dataclasses import dataclass, field
import datetime
import json
import os
from typing import Any, Dict, Iterable, List, Optional

from .world_model import KNOWLEDGE_STALE


def _now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


class LongTermMemory:
    VERSION = 1

    def __init__(self, path: Optional[str] = None):
        self.path = path
        self.scope: Dict[str, Any] = {}
        self.facts: Dict[str, Dict[str, Any]] = {}
        self.inferences: Dict[str, Dict[str, Any]] = {}
        self.unverified: Dict[str, Dict[str, Any]] = {}

    @classmethod
    def load(cls, path=None):
        memory = cls(path)
        if path and os.path.isfile(path):
            try:
                with open(path, "r", encoding="utf-8-sig") as fh:
                    data = json.load(fh)
            except (OSError, ValueError):
                data = {}
            if isinstance(data, dict):
                memory.scope = dict(data.get("scope") or {})
                memory.facts = {k: dict(v) for k, v in (data.get("facts") or {}).items() if isinstance(v, dict)}
                memory.inferences = {k: dict(v) for k, v in (data.get("inferences") or {}).items() if isinstance(v, dict)}
                memory.unverified = {k: dict(v) for k, v in (data.get("unverified") or {}).items() if isinstance(v, dict)}
        return memory

    def reconcile(self, snapshot, world=None):
        """Mark prior-session observations stale rather than silently treating them as current."""
        session = getattr(snapshot, "session_id", None)
        if not session:
            return
        previous = self.scope.get("sessionId")
        if previous and previous != session:
            for bucket in (self.facts, self.inferences):
                for entry in bucket.values():
                    if entry.get("status") in ("current", "active", "confirmed"):
                        entry["status"] = KNOWLEDGE_STALE
                        entry["staleReason"] = "game session changed from %s to %s" % (previous, session)
        self.scope.update({
            "sessionId": session,
            "location": getattr(snapshot, "location", None),
            "snapshotVersion": getattr(snapshot, "snapshot_version", None),
            "tick": getattr(snapshot, "tick", None),
            "lastReconciledAt": _now(),
        })
        if world is not None:
            self.scope["knownLocations"] = sorted(world.locations.keys())
            self.scope["visitedLocations"] = sorted(world.map_records.keys())

    def _context(self, snapshot=None, source=""):
        session = getattr(snapshot, "session_id", None)
        if session and not self.scope.get("sessionId"):
            self.scope["sessionId"] = session
        return {
            "sessionId": session,
            "location": getattr(snapshot, "location", None),
            "snapshotVersion": getattr(snapshot, "snapshot_version", None),
            "tick": getattr(snapshot, "tick", None),
            "source": source,
            "recordedAt": _now(),
        }

    def record_fact(self, key: str, value: Any, source: str, snapshot=None, status="current"):
        entry = {"kind": "fact", "value": value, "status": status}
        entry.update(self._context(snapshot, source))
        self.facts[key] = entry
        if key in self.unverified:
            old = self.unverified.pop(key)
            old["resolution"] = "confirmed_by_fact"
            old["resolvedAt"] = _now()
            old["resolvedBy"] = source
            self.facts[key]["confirmedHypothesis"] = old
        return entry

    def record_inference(self, key: str, value: Any, basis: str, snapshot=None, status="active"):
        entry = {"kind": "inference", "value": value, "status": status, "basis": basis}
        entry.update(self._context(snapshot, "agent_inference"))
        self.inferences[key] = entry
        return entry

    def record_unverified(self, key: str, hypothesis: Any, source: str, snapshot=None,
                          needed_evidence=""):
        entry = {
            "kind": "unverified", "hypothesis": hypothesis, "status": "unverified",
            "neededEvidence": needed_evidence,
        }
        entry.update(self._context(snapshot, source))
        self.unverified[key] = entry
        return entry

    def refute_inference(self, key: str, evidence: str, snapshot=None):
        entry = self.inferences.get(key)
        if not entry:
            return None
        entry.update({"status": "refuted", "refutedBy": evidence, "refutedAt": _now()})
        if snapshot is not None:
            entry["refutedSessionId"] = snapshot.session_id
        return entry

    def confirm_unverified(self, key: str, value: Any, source: str, snapshot=None):
        return self.record_fact(key, value, source, snapshot)

    def refute_unverified(self, key: str, evidence: str, snapshot=None):
        entry = self.unverified.get(key)
        if not entry:
            return None
        entry.update({"status": "refuted", "refutedBy": evidence, "refutedAt": _now()})
        if snapshot is not None:
            entry["refutedSessionId"] = snapshot.session_id
        return entry

    def active_facts(self):
        return {k: v for k, v in self.facts.items() if v.get("status") in ("current", "confirmed")}

    def summary(self):
        def compact(bucket):
            counts: Dict[str, int] = {}
            for entry in bucket.values():
                status = str(entry.get("status") or "unknown")
                counts[status] = counts.get(status, 0) + 1
            return dict(bucket), counts

        facts, fact_counts = compact(self.facts)
        inferences, inference_counts = compact(self.inferences)
        unverified, unverified_counts = compact(self.unverified)
        return {
            "path": self.path,
            "scope": dict(self.scope),
            "counts": {
                "facts": len(facts), "inferences": len(inferences), "unverified": len(unverified),
                "factStatus": fact_counts, "inferenceStatus": inference_counts,
                "unverifiedStatus": unverified_counts,
            },
            "facts": facts,
            "inferences": inferences,
            "unverified": unverified,
        }

    def to_dict(self):
        return {
            "schema": self.VERSION, "scope": dict(self.scope), "facts": self.facts,
            "inferences": self.inferences, "unverified": self.unverified,
        }

    def save(self, path=None):
        target = path or self.path
        if not target:
            return None
        parent = os.path.dirname(os.path.abspath(target))
        os.makedirs(parent, exist_ok=True)
        tmp = target + ".tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(self.to_dict(), fh, ensure_ascii=False, indent=2)
        os.replace(tmp, target)
        return os.path.abspath(target)


@dataclass
class LongTermGoal:
    id: str
    kind: str
    title: str
    description: str
    target: Dict[str, Any]
    progress: Dict[str, Any] = field(default_factory=dict)
    status: str = "pending"
    weight: float = 1.0
    short_tasks: List[str] = field(default_factory=list)
    blockers: List[str] = field(default_factory=list)
    evidence: List[str] = field(default_factory=list)

    def to_dict(self):
        return {
            "id": self.id, "kind": self.kind, "title": self.title,
            "description": self.description, "target": dict(self.target),
            "progress": dict(self.progress), "status": self.status,
            "weight": self.weight, "shortTasks": list(self.short_tasks),
            "blockers": list(self.blockers), "evidence": list(self.evidence),
        }


class LongTermPlanner:
    """Decomposes persistent goals into state-dependent short task kinds and weights."""

    def __init__(self):
        self.goals: List[LongTermGoal] = []
        self.task_bonuses: Dict[str, float] = {}
        self.last_evaluation_version = None

    def _goal(self, goal_id):
        return next((g for g in self.goals if g.id == goal_id), None)

    def evaluate(self, snapshot, world, progress, spec=None, registry=None) -> List[LongTermGoal]:
        if snapshot is None or world is None:
            return []
        player = snapshot.player
        terrain = [e.get("terrainFeature") for e in world.terrain_features if isinstance(e.get("terrainFeature"), dict)]
        soil_total = sum(1 for t in terrain if t.get("kind") == "HoeDirt")
        watered_total = sum(1 for t in terrain if t.get("kind") == "HoeDirt" and t.get("watered") is True)
        ready_total = sum(1 for t in terrain if t.get("kind") == "HoeDirt" and isinstance(t.get("crop"), dict)
                          and (t["crop"].get("readyToHarvest") or t["crop"].get("fullyGrown")) and not t["crop"].get("dead"))
        crops_total = sum(1 for t in terrain if t.get("kind") == "HoeDirt" and isinstance(t.get("crop"), dict))
        inventory = player.item_counts()
        tool_levels = [int(i.tool.get("upgradeLevel", 0) or 0) for i in player.inventory if i.is_tool]
        max_tool_level = max(tool_levels or [0])
        seed_count = player.seed_count()
        resources = {
            "wood": inventory.get("Wood", 0), "stone": inventory.get("Stone", 0),
            "fiber": inventory.get("Fiber", 0),
        }
        npcs = world.npcs_in_current()
        visited_maps = len(world.map_records)
        transitions = len(world.transitions)
        talked = len(getattr(progress, "npc_talked", []) or [])
        targets = {
            "farm": {"tilledSoil": 4, "wateredSoil": 4, "readyCrops": 1},
            "resources": {"Wood": 2, "Stone": 2, "Fiber": 2},
            "upgrade": {"minToolUpgradeLevel": 1},
            "crop": {"planted": 1, "harvested": 1},
            "map": {"visitedMaps": 2, "observedTransitions": 1},
            "npc": {"greeted": 1},
        }
        farm = LongTermGoal(
            "goal:farm_development", "farm_development", "farm development",
            "Expand productive tilled/watered farmland and harvest when verified crops exist.",
            targets["farm"], {"tilledSoil": soil_total, "wateredSoil": watered_total,
                              "readyCrops": ready_total, "harvested": progress.harvested_ready},
        )
        if soil_total >= 4 and ready_total >= 1 and progress.harvested_ready >= 1:
            farm.status = "completed"
        else:
            farm.status = "active"
        farm.short_tasks = ["till_soil", "water_soil", "harvest_ready"]
        if registry is not None and not registry.may_schedule("harvest", "ready_crop"):
            farm.blockers.append("HARVEST_UNVERIFIED_ON_REAL_DEVICE")

        res_goal = LongTermGoal(
            "goal:resource_accumulation", "resource_accumulation", "resource accumulation",
            "Gather Wood, Stone and Fiber from discovered farm debris using verified tools.",
            targets["resources"], dict(resources), weight=1.2,
        )
        if all(resources[k.lower()] >= targets["resources"][k] for k in targets["resources"]):
            res_goal.status = "completed"
        else:
            res_goal.status = "active"
        res_goal.short_tasks = ["clear_twig", "break_stone", "clear_weeds"]
        for kind, variant in (("twig", "axe_twig"), ("stone", "pickaxe_stone"), ("weeds", "axe_weeds")):
            if registry is not None and not registry.may_schedule("use_tool", variant):
                res_goal.blockers.append("UNVERIFIED:%s" % variant)

        upgrade = LongTermGoal(
            "goal:tool_upgrade_preparation", "tool_upgrade_preparation", "tool upgrade preparation",
            "Accumulate materials and track tool tiers; actual upgrade requires unsupported craft/shop flows.",
            targets["upgrade"], {"highestToolUpgradeLevel": max_tool_level, "materials": resources},
            weight=0.4,
        )
        if max_tool_level >= 1:
            upgrade.status = "completed"
        elif registry is not None and not (registry.is_real_device_verified("craft") or registry.is_real_device_verified("shop")):
            upgrade.status = "blocked"
            upgrade.blockers.append("UPGRADE_REQUIRES_CRAFT_OR_SHOP_UNSUPPORTED")
            upgrade.short_tasks = ["resource_accumulation"]
        else:
            upgrade.status = "active"

        crop = LongTermGoal(
            "goal:crop_production", "crop_production", "crop production plan",
            "Plant available seeds on tilled soil, water them, and harvest after growth is verified.",
            targets["crop"], {"seedsInInventory": seed_count, "cropsObserved": crops_total,
                              "harvested": progress.harvested_ready, "planted": progress.planted_count},
            weight=1.0,
        )
        if progress.planted_count >= 1 and progress.harvested_ready >= 1:
            crop.status = "completed"
        elif seed_count <= 0:
            crop.status = "blocked"
            crop.blockers.append("NO_SEEDS_IN_INVENTORY")
            crop.short_tasks = ["acquire_seeds_requires_shop_unsupported", "till_soil", "water_soil"]
        elif registry is not None and not (registry.may_schedule("plant", "seed_on_hoedirt")
                                           and registry.may_schedule("harvest", "ready_crop")):
            crop.status = "blocked_unverified"
            crop.blockers.append("PLANT_OR_HARVEST_NOT_REAL_DEVICE_VERIFIED")
            crop.short_tasks = ["till_soil", "water_soil"]
        else:
            crop.status = "active"
            crop.short_tasks = ["plant", "water_soil", "harvest_ready"]

        explore = LongTermGoal(
            "goal:map_exploration", "map_exploration", "map exploration progress",
            "Discover exits from passable map-boundary observations, record visited positions and traverse only observed/game-pathed routes.",
            targets["map"], {"visitedMaps": visited_maps, "observedTransitions": transitions,
                              "visitedLocations": sorted(world.map_records.keys()),
                              "cataloguedLocations": len(world.locations)},
            weight=0.8,
        )
        explore.status = "completed" if visited_maps >= 2 and transitions >= 1 else "active"
        explore.short_tasks = ["map_probe_boundary", "explore_transition"]

        npc_goal = LongTermGoal(
            "goal:npc_relationships", "npc_relationships", "NPC relationship development",
            "Greet social NPCs reachable in the current location; advanced dialogue options remain gated.",
            targets["npc"], {"nearbyNpcs": len(npcs), "greetedThisRun": talked,
                              "knownFriendships": {n.name: dict(n.friendship) for n in npcs}},
            weight=0.9,
        )
        if talked >= 1:
            npc_goal.status = "completed"
        elif not npcs:
            npc_goal.status = "blocked"
            npc_goal.blockers.append("NO_NPC_OBSERVED_IN_CURRENT_LOCATION")
        elif registry is not None and not registry.may_schedule("talk", "npc_greet"):
            npc_goal.status = "blocked_unverified"
            npc_goal.blockers.append("TALK_NOT_REAL_DEVICE_VERIFIED")
        else:
            npc_goal.status = "active"
            npc_goal.short_tasks = ["npc_greet"]
            if registry is not None and not registry.may_schedule("answer_dialogue", "question_option"):
                npc_goal.blockers.append("DIALOGUE_OPTIONS_NOT_REAL_DEVICE_VERIFIED")
        self.goals = [farm, res_goal, upgrade, crop, explore, npc_goal]
        bonuses: Dict[str, float] = {}

        def add(key, amount):
            bonuses[key] = bonuses.get(key, 0.0) + amount

        if farm.status == "active":
            add("till_soil", 4.0)
            add("water_soil", 6.0)
            add("harvest_ready", 8.0)
        if res_goal.status == "active":
            for kind, label in (("twig", "wood"), ("stone", "stone"), ("weeds", "fiber")):
                if resources[label] < targets["resources"][label.capitalize()]:
                    add("resource_" + kind, 7.0 * res_goal.weight)
        if crop.status == "active":
            add("plant", 12.0)
            add("water_soil", 2.0)
        if explore.status == "active":
            add("map_probe_boundary", 1.0)
            add("explore_transition", 2.0)
        if npc_goal.status == "active":
            add("npc_greet", 8.0)
        self.task_bonuses = bonuses
        self.last_evaluation_version = snapshot.snapshot_version
        return self.goals

    def bonus_for(self, task_kind: str) -> float:
        return float(self.task_bonuses.get(task_kind, 0.0))

    def summary(self):
        return {
            "evaluatedAtSnapshotVersion": self.last_evaluation_version,
            "taskBonuses": dict(sorted(self.task_bonuses.items())),
            "goals": [g.to_dict() for g in self.goals],
        }
