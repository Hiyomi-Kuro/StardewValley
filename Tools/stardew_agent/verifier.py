"""StateVerifier: decides success only from real post-action state/API evidence."""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional

from .models import GameSnapshot, Point, diff_summaries, snapshot_core_summary


def _is_ok(outcome):
    return bool(outcome is not None and getattr(outcome, "ok", False))


@dataclass
class VerificationResult:
    ok: bool
    checks: List[Dict[str, Any]] = field(default_factory=list)
    failures: List[str] = field(default_factory=list)
    state_diff: Dict[str, Any] = field(default_factory=dict)
    effect: Dict[str, Any] = field(default_factory=dict)

    def add(self, name, passed, detail=None):
        self.checks.append({"check": name, "passed": bool(passed), "detail": detail})
        if not passed:
            self.failures.append(name + (": " + str(detail) if detail is not None else ""))

    def summary(self):
        return {
            "ok": self.ok,
            "checks": self.checks,
            "failures": self.failures,
            "stateDiff": self.state_diff,
            "effect": self.effect,
        }


class StateVerifier:
    def verify(self, action, args, before: GameSnapshot, outcome, after: Optional[GameSnapshot],
               expect=None, tile_after=None, objects_after=None) -> VerificationResult:
        expect = dict(expect or {})
        result = VerificationResult(ok=False)
        if after is None:
            result.add("fresh_state_available", False, "no post-action state snapshot")
            return self._finish(result)
        if before is not None:
            result.state_diff = diff_summaries(snapshot_core_summary(before), snapshot_core_summary(after))
        if action == "walk_to":
            self._verify_walk(args, before, outcome, after, expect, result)
        elif action == "interact":
            self._verify_interact(before, outcome, after, objects_after, expect, result)
        elif action == "use_tool":
            self._verify_use_tool(before, outcome, after, tile_after, args, result,
                                  objects_after=objects_after, expect=expect)
        elif action == "harvest":
            self._verify_harvest(before, outcome, after, tile_after, args, result)
        elif action == "plant":
            self._verify_plant(before, outcome, after, tile_after, args, result)
        elif action == "consume":
            self._verify_consume(before, outcome, after, args, result)
        elif action == "close_menu":
            result.add("menu_cleared", after.active_menu is None, {"activeMenu": after.active_menu})
            result.add("dialogue_cleared", not after.dialogue_up, {"dialogueUp": after.dialogue_up})
        elif action == "talk":
            handled = bool(_is_ok(outcome) and outcome.data.get("handled"))
            result.add("talk_handled", handled)
            result.add("dialogue_or_menu_visible",
                       after.active_menu is not None or after.dialogue_up,
                       {"activeMenu": after.active_menu, "dialogueUp": after.dialogue_up})
            result.effect = {"kind": "dialogue", "handled": handled, "activeMenu": after.active_menu,
                             "dialogueUp": after.dialogue_up, "isQuestion": after.is_question,
                             "responses": after.active_menu_detail.get("responses", [])
                             if isinstance(after.active_menu_detail, dict) else []}
        elif action == "advance_dialogue":
            advanced = bool(_is_ok(outcome) and outcome.data.get("advanced"))
            changed = (after.active_menu != before.active_menu or
                       after.dialogue_up != before.dialogue_up or
                       after.active_menu_detail != before.active_menu_detail or
                       after.is_question != before.is_question)
            result.add("dialogue_advanced", advanced or changed,
                       {"advanced": advanced, "stateChanged": changed})
        elif action == "answer_dialogue":
            handled = bool(_is_ok(outcome) and outcome.data.get("handled"))
            details = after.active_menu_detail
            changed = (after.active_menu != before.active_menu or
                       after.dialogue_up != before.dialogue_up or
                       details.get("selectedResponse") != before.active_menu_detail.get("selectedResponse"))
            result.add("answer_accepted", _is_ok(outcome),
                       {"code": outcome.code if outcome else None})
            result.add("answer_effect", handled or changed,
                       {"handled": handled, "stateChanged": changed})
        elif action == "get_tile":
            self._verify_get_tile(outcome, expect, result)
        elif action == "get_objects":
            result.add("objects_query_ok", _is_ok(outcome),
                       {"code": outcome.code if outcome else None})
            data = outcome.data if outcome else {}
            result.add("structured_object_lists_present",
                       isinstance(data.get("objects"), list) and isinstance(data.get("terrainFeatures"), list),
                       {"objectsList": isinstance(data.get("objects"), list),
                        "terrainList": isinstance(data.get("terrainFeatures"), list)})
            result.effect = {"kind": "occupancy_scan", "center": [data.get("centerX"), data.get("centerY")],
                             "radius": data.get("radius"), "matchedObjects": data.get("matchedObjects"),
                             "matchedTerrainFeatures": data.get("matchedTerrainFeatures")}
        else:
            result.add("action_result_ok", _is_ok(outcome),
                       {"status": outcome.status if outcome else None,
                        "code": outcome.code if outcome else None})
        return self._finish(result)

    def _finish(self, result):
        result.ok = bool(result.checks) and not result.failures and all(c["passed"] for c in result.checks)
        return result

    def _verify_walk(self, args, before, outcome, after, expect, result):
        target = Point(int(args.get("x", -1)), int(args.get("y", -1)))
        transition = expect.get("transitionTo")
        if transition:
            if transition == "*":
                changed_location = bool(before is not None and after.location != before.location)
                result.add("transition_location_changed", changed_location,
                           {"before": before.location if before else None, "actual": after.location})
                result.add("transition_world_ready", after.is_world_ready,
                           {"isWorldReady": after.is_world_ready, "location": after.location})
                result.effect = {"kind": "transition", "to": after.location,
                                 "tile": after.player_tile.to_dict() if after.player_tile else None}
                return
            result.add("transition_location", after.location == transition,
                       {"expected": transition, "actual": after.location})
            if before is not None:
                result.add("transition_changed_location", before.location != after.location,
                           {"before": before.location, "after": after.location})
            result.effect = {"kind": "transition", "to": after.location, "tile": after.player_tile.to_dict() if after.player_tile else None}
            return
        arrived_tile = after.player_tile == target and (before is None or after.location == before.location)
        result.add("at_target_tile", arrived_tile,
                   {"expected": target.to_dict(), "actual": after.player_tile.to_dict() if after.player_tile else None})
        result.add("location_unchanged", before is None or after.location == before.location,
                   {"before": before.location if before else None, "after": after.location})
        result.effect = {"kind": "move", "tile": after.player_tile.to_dict() if after.player_tile else None,
                         "arrived": arrived_tile}

    def _verify_get_tile(self, outcome, expect, result):
        result.add("tile_query_ok", _is_ok(outcome),
                   {"code": outcome.code if outcome else None})
        if "arable" not in expect:
            return
        data = outcome.data if outcome else {}
        arable = (
            data.get("inBounds") is True
            and data.get("passable") is True
            and data.get("water") is False
            and data.get("object") is None
            and data.get("terrainFeature") is None
        )
        result.add("tile_arable", arable == bool(expect.get("arable")),
                   {"expected": bool(expect.get("arable")), "arable": arable,
                    "passable": data.get("passable"), "water": data.get("water"),
                    "objectPresent": data.get("object") is not None,
                    "terrainKind": (data.get("terrainFeature") or {}).get("kind")
                    if isinstance(data.get("terrainFeature"), dict) else None})
        result.effect = {"kind": "tile_inspection", "arable": arable,
                         "tile": [data.get("x"), data.get("y")]}

    def _verify_interact(self, before, outcome, after, objects_after, expect, result):
        args = outcome.args if outcome is not None else {}
        x, y = args.get("x"), args.get("y")
        handled = bool(_is_ok(outcome) and outcome.data.get("handled"))
        result.add("action_handled", handled, {"code": outcome.code if outcome else None})
        if objects_after is not None and isinstance(x, int) and isinstance(y, int):
            remaining = [entry for entry in objects_after
                         if entry.get("x") == x and entry.get("y") == y]
            result.add("target_object_removed", not remaining,
                       {"tile": [x, y], "remainingAtTile": len(remaining)})
        elif expect.get("targetObject"):
            result.add("target_object_removed", False, "post-interact get_objects evidence missing")
        if before is not None:
            before_counts = before.player.item_counts()
            after_counts = after.player.item_counts()
            gained = {}
            for name, count in after_counts.items():
                delta = count - before_counts.get(name, 0)
                if delta > 0:
                    gained[name] = delta
            total_delta = sum(after_counts.values()) - sum(before_counts.values())
            result.add("inventory_changed", total_delta > 0 or bool(gained),
                       {"totalDelta": total_delta, "gained": gained})
            result.effect = {"kind": "pickup", "gained": gained, "handled": handled}

    def _verify_use_tool(self, before, outcome, after, tile_after, args, result,
                         objects_after=None, expect=None):
        expect = dict(expect or {})
        tool = str(args.get("tool") or (args.get("slot") if args.get("slot") is not None else "")).strip().lower()
        result.add("tool_result_ok", _is_ok(outcome),
                   {"status": outcome.status if outcome else None, "code": outcome.code if outcome else None})
        if not isinstance(tile_after, dict):
            result.add("post_tile_evidence", False, "get_tile after tool use was not available")
            return
        terrain = tile_after.get("terrainFeature")
        terrain = terrain if isinstance(terrain, dict) else {}
        if expect.get("resourceClear") is True or tool in ("axe", "pickaxe"):
            if not isinstance(objects_after, list):
                result.add("post_objects_evidence", False, "get_objects after resource tool use was not available")
                return
            tx, ty = int(args.get("x", -1)), int(args.get("y", -1))
            remaining = [entry for entry in objects_after
                         if isinstance(entry, dict) and entry.get("x") == tx and entry.get("y") == ty
                         and isinstance(entry.get("object"), dict)]
            result.add("target_resource_removed", not remaining,
                       {"tile": [tx, ty], "remainingAtTile": len(remaining)})
            if before is not None and after is not None:
                before_counts = before.player.item_counts()
                after_counts = after.player.item_counts()
                gained = {name: count - before_counts.get(name, 0) for name, count in after_counts.items()
                          if count - before_counts.get(name, 0) > 0}
                result.add("drop_inventory_gained", bool(gained), {"gained": gained})
            result.effect = {"kind": "resource_cleared",
                             "resourceKind": expect.get("targetKind") or tool,
                             "tile": [tx, ty], "gained": {name: count - before.player.item_counts().get(name, 0)
                                                         for name, count in after.player.item_counts().items()
                                                         if count - before.player.item_counts().get(name, 0) > 0}
                             if before is not None and after is not None else {}}
        elif tool in ("hoe", "1", "hoe "):
            is_dirt = terrain.get("kind") == "HoeDirt"
            result.add("hoe_dirt_created_or_present", is_dirt, {"terrainKind": terrain.get("kind")})
            result.add("dirt_not_watered_yet", is_dirt and terrain.get("watered") is False,
                       {"watered": terrain.get("watered")})
            if before is not None and before.player.stamina is not None and after.player.stamina is not None:
                result.add("stamina_spent_or_unchanged", after.player.stamina <= before.player.stamina + 0.01,
                           {"before": before.player.stamina, "after": after.player.stamina})
            result.effect = {"kind": "soil_tilled", "watered": terrain.get("watered"),
                             "tile": [tile_after.get("x"), tile_after.get("y")]}
        elif tool in ("wateringcan", "watering can", "watering_can", "can", "2"):
            is_watered = terrain.get("kind") == "HoeDirt" and terrain.get("watered") is True
            result.add("soil_is_watered", is_watered,
                       {"terrainKind": terrain.get("kind"), "watered": terrain.get("watered")})
            if before is not None and before.player.active_item is not None and after.player.active_item is not None:
                wb = before.player.active_item.tool.get("waterLeft")
                wa = after.player.active_item.tool.get("waterLeft")
                bottomless = bool(before.player.active_item.tool.get("isBottomless") or
                                  after.player.active_item.tool.get("isBottomless"))
                if isinstance(wb, int) and isinstance(wa, int) and not bottomless:
                    result.add("water_left_decreased", wa < wb, {"before": wb, "after": wa})
            result.effect = {"kind": "soil_watered", "watered": terrain.get("watered"),
                             "tile": [tile_after.get("x"), tile_after.get("y")]}
        else:
            result.add("tile_evidence_present", True)
            result.effect = {"kind": "tool_used", "tool": tool, "terrainKind": terrain.get("kind")}

    def _verify_harvest(self, before, outcome, after, tile_after, args, result):
        result.add("harvest_result_ok", bool(_is_ok(outcome) and outcome.data.get("harvested")),
                   {"code": outcome.code if outcome else None})
        if not isinstance(tile_after, dict):
            result.add("post_tile_evidence", False, "get_tile after harvest was not available")
            return
        terrain = tile_after.get("terrainFeature")
        crop_after = terrain.get("crop") if isinstance(terrain, dict) else None
        before_crop = outcome.data.get("cropBefore") if outcome else None
        ready_before = bool(isinstance(before_crop, dict) and
                            (before_crop.get("readyToHarvest") or before_crop.get("fullyGrown")))
        changed = crop_after is None or not isinstance(crop_after, dict) or crop_after != before_crop
        result.add("crop_removed_or_changed", ready_before and changed,
                   {"before": before_crop, "after": crop_after})
        result.effect = {"kind": "harvest", "cropAfter": crop_after}

    def _verify_plant(self, before, outcome, after, tile_after, args, result):
        result.add("plant_result_ok", bool(_is_ok(outcome) and outcome.data.get("planted")),
                   {"code": outcome.code if outcome else None})
        if not isinstance(tile_after, dict):
            result.add("post_tile_evidence", False, "get_tile after plant was not available")
            return
        terrain = tile_after.get("terrainFeature")
        terrain = terrain if isinstance(terrain, dict) else {}
        crop = terrain.get("crop")
        result.add("crop_present_after_plant", terrain.get("kind") == "HoeDirt" and isinstance(crop, dict),
                   {"terrainKind": terrain.get("kind"), "crop": crop})
        if before is not None:
            seed_candidate = outcome.data.get("seed") if outcome else None
            if isinstance(seed_candidate, dict) and isinstance(args.get("slot"), int):
                slot = args["slot"]
                b = next((i.stack for i in before.player.inventory if i.slot == slot), 0)
                a = next((i.stack for i in after.player.inventory if i.slot == slot), 0)
                result.add("seed_stack_decreased", a < b, {"before": b, "after": a})
        result.effect = {"kind": "plant", "crop": crop}

    def _verify_consume(self, before, outcome, after, args, result):
        consumed = int((outcome.data.get("consumed") if outcome else 0) or 0)
        result.add("consume_result_ok", _is_ok(outcome), {"code": outcome.code if outcome else None})
        result.add("item_consumed", consumed > 0, {"consumed": consumed})
        if before is not None:
            total_before = sum(i.stack for i in before.player.inventory)
            total_after = sum(i.stack for i in after.player.inventory)
            result.add("inventory_decreased", total_after < total_before,
                       {"before": total_before, "after": total_after})
        result.effect = {"kind": "consume", "consumed": consumed,
                         "staminaAfter": after.player.stamina, "healthAfter": after.player.health}
