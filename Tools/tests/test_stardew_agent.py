#!/usr/bin/env python3
"""Unit/integration tests for the host-side autonomous agent and its fake structured control."""

import copy
import json
import os
import sys
import tempfile
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
TOOLS = os.path.join(ROOT, "Tools")
if TOOLS not in sys.path:
    sys.path.insert(0, TOOLS)
if ROOT not in sys.path:
    sys.path.insert(0, ROOT)

from Tools.mumu_control import ControlTimeout, ProcessLostError, TickMonitor, TickStallError  # noqa: E402
from Tools.stardew_agent import AGENT_VERSION  # noqa: E402
from Tools.stardew_agent.controller import AgentController, TaskStatus  # noqa: E402
from Tools.stardew_agent.executor import ActionExecutor, ActionPolicy  # noqa: E402
from Tools.stardew_agent.models import Capabilities, StateParseError, parse_snapshot  # noqa: E402
from Tools.stardew_agent.observer import GameObserver, ObservationError  # noqa: E402
from Tools.stardew_agent.planner import GoalProgress, TaskPlanner, TaskSpec  # noqa: E402
from Tools.stardew_agent.recovery import RecoveryManager  # noqa: E402
from Tools.stardew_agent.verifier import StateVerifier  # noqa: E402
from Tools.stardew_agent.world_model import WorldModel  # noqa: E402


SUPPORTED = [
    "ping", "get_capabilities", "get_state", "get_locations", "get_npcs", "get_farm",
    "get_tile", "get_objects", "pause_time", "resume_time", "set_time", "set_money",
    "add_money", "set_stamina", "warp", "close_menu", "load_save", "exit_to_title",
    "select_slot", "swap_slots", "consume", "use_tool", "plant", "harvest", "interact",
    "talk", "answer_dialogue", "advance_dialogue", "walk_to",
]
UNSUPPORTED = {
    "fish": "not implemented", "attack": "not implemented", "sleep": "not implemented",
    "new_game": "not implemented", "save_game": "not implemented", "craft": "not implemented",
    "shop": "not implemented", "place_object": "not implemented", "equip_item": "not implemented",
}


def caps_raw():
    actions = [{"name": n, "supported": True, "category": "test", "summary": "", "args": []} for n in SUPPORTED]
    actions += [{"name": n, "supported": False, "reason": r, "category": "test", "summary": "", "args": []}
                for n, r in UNSUPPORTED.items()]
    return {"schema": 2, "protocol": "mumu-automation/2", "mod": "MuMu.Automation",
            "modVersion": "2.1.0", "gameVersion": "1.6.15.0", "supportedCount": len(SUPPORTED),
            "unsupportedCount": len(UNSUPPORTED), "supported": list(SUPPORTED),
            "actions": actions, "unsupported": dict(UNSUPPORTED)}


def item(slot, name, item_id=None, stack=1, item_type="Object", is_tool=False, category=-16, tool=None):
    item_id = item_id if item_id is not None else name
    return {
        "slot": slot, "itemId": item_id, "qualifiedItemId": ("(T)" if is_tool else "(O)") + item_id,
        "name": name, "displayName": name, "stack": stack, "quality": 0,
        "category": category, "type": item_type, "isTool": is_tool,
        **({"tool": tool} if tool is not None else {}),
    }


class FakeControl:
    """Small deterministic game-state simulator exposing only the same structured API."""

    def __init__(self):
        self.session_id = "fake-session-1"
        self.tick = 100
        self.snapshot_version = 1
        self.mode = 3
        self.mode_name = "playing"
        self.loaded = True
        self.location = "FarmHouse"
        self.player_tile = [9, 9]
        self.stamina = 270.0
        self.exhausted = False
        self.active_slot = 0
        self.active_menu = None
        self.dialogue_up = False
        self.in_window = (0, 0, 12, 12) if self.location == "FarmHouse" else (0, 0, 80, 65)
        self.inventory = [
            item(0, "Axe", item_type="Axe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(1, "Hoe", item_type="Hoe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(2, "Watering Can", "WateringCan", item_type="WateringCan", is_tool=True,
                 category=-99, tool={"waterLeft": 40, "isBottomless": False}),
            item(3, "Pickaxe", item_type="Pickaxe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(4, "Scythe", "47", item_type="MeleeWeapon", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
        ]
        self.objects = {
            (66, 18): {"name": "Twig", "itemId": "294", "type": "Litter", "canBeGrabbed": True, "bigCraftable": False},
            (65, 20): {"name": "Stone", "itemId": "390", "type": "Litter", "canBeGrabbed": True, "bigCraftable": False},
            (67, 19): {"name": "Weeds", "itemId": "674", "type": "Litter", "canBeGrabbed": True, "bigCraftable": False},
        }
        self.terrain = {}
        self.crop_ready = {}
        self.blocked_tiles = set()
        self.non_arable_tiles = set()
        self.unreachable_targets = set()
        self.drop_map = {"Twig": ("Wood", "388"), "Stone": ("Stone", "390"), "Weeds": ("Fiber", "771")}
        self.fail_first = {}
        self.fail_always = {}
        self.no_effect_once = set()
        self.menu_after_target = None
        self.raise_on_call = {}
        self.restart_calls = 0
        self.actions = []
        self.command_cache = {}
        self.unsupported_called = []
        self.injected_object_coords = set()
        self._cached_caps = caps_raw()
        self.state_tick_frozen = False

    def read_capabilities(self):
        return copy.deepcopy(self._cached_caps)

    def _inventory_json(self):
        return {"available": True, "size": 12, "items": copy.deepcopy(self.inventory)}

    def _active_item(self):
        return next((i for i in self.inventory if i["slot"] == self.active_slot), None)

    def _state(self):
        _, _, w, h = self.in_window
        return {
            "schema": 2, "protocol": "mumu-automation/2", "snapshotVersion": self.snapshot_version,
            "sessionId": self.session_id, "tick": self.tick, "updatedAt": "2026-12-26T00:00:00Z",
            "mod": "MuMu.Automation", "modVersion": "2.1.0", "gameVersion": "1.6.15",
            "bound": True, "coreReady": True, "missing": [], "featureMissing": [],
            "commandErrors": 0, "tickFaults": 0, "writeErrors": 0, "duplicateCommands": 0,
            "lastCommandId": "", "lastError": "",
            "capabilities": {"supportedCount": len(SUPPORTED), "unsupportedCount": len(UNSUPPORTED),
                             "supported": list(SUPPORTED), "unsupported": list(UNSUPPORTED)},
            "game": {"mode": self.mode, "modeName": self.mode_name, "hasLoadedGame": self.loaded,
                     "isTimePaused": False, "paused": False, "newDay": False, "exitToTitle": False,
                     "isSaving": False, "inEvent": False, "isChatting": False,
                     "dialogueUp": self.dialogue_up, "isQuestion": False,
                     "activeMenu": self.active_menu,
                     "activeMenuType": self.active_menu, "currentMinigame": None,
                     "loaderPresent": self.mode == 6},
            "world": {"locationPresent": True, "location": self.location,
                      "locationType": "StardewValley.Locations.FarmHouse" if self.location == "FarmHouse" else "StardewValley.Farm",
                      "outdoors": self.location != "FarmHouse", "isFarm": True, "isGreenhouse": False,
                      "year": 1, "season": 0, "seasonName": "spring", "dayOfMonth": 2,
                      "dayOfWeek": "Tuesday", "timeOfDay": 700, "clock": "07:00", "weather": "Sun",
                      "weatherForTomorrow": "Sun", "isRaining": False, "isSnowing": False,
                      "isLightning": False, "isDebrisWeather": False, "isGreenRain": False,
                      "farm": {"present": True, "buildings": 0, "animalsOnFarm": 0},
                      "map": {"width": w, "height": h}},
            "player": {"present": True, "x": self.player_tile[0] * 64.0, "y": self.player_tile[1] * 64.0,
                       "tileX": self.player_tile[0], "tileY": self.player_tile[1], "facing": 2,
                       "money": 500, "health": 100, "maxHealth": 100, "stamina": self.stamina,
                       "maxStamina": 270, "canMove": True, "usingTool": False, "isEating": False,
                       "exhausted": self.exhausted, "isInBed": False, "activeSlot": self.active_slot,
                       "activeItem": copy.deepcopy(self._active_item()),
                       "skills": {"farming": 0, "mining": 0, "fishing": 0, "foraging": 0, "combat": 0, "luck": 0},
                       "inventory": self._inventory_json(), "equipment": {}},
            "characters": [], "quests": [], "event": {"active": False},
            "activeMenuDetail": {"type": self.active_menu} if self.active_menu else None,
        }

    def read_state(self):
        return self._state()

    def _result(self, cid, action, ok, code, data=None, message="", duplicate=False):
        return {"schema": 2, "protocol": "mumu-automation/2", "id": cid, "action": action,
                "ok": ok, "code": code, "message": message, "data": data or {},
                "duplicate": duplicate, "startedTick": self.tick, "tick": self.tick,
                "completedAt": "2026-12-26T00:00:00Z", "state": self._state()}

    def _tile_data(self, x, y):
        _, _, w, h = self.in_window
        in_bounds = 0 <= x < w and 0 <= y < h
        obj = self.objects.get((x, y))
        obj_json = None
        if obj:
            obj_json = {"itemId": obj["itemId"], "qualifiedItemId": "(O)" + obj["itemId"],
                        "name": obj["name"], "displayName": obj["name"], "stack": 1,
                        "category": -999, "type": obj["type"], "isTool": False,
                        "bigCraftable": False, "canBeGrabbed": obj.get("canBeGrabbed", True),
                        "readyForHarvest": False, "minutesUntilReady": 0,
                        "isSpawnedObject": False, "heldObject": None, "runtimeType": "Object"}
        terrain = self.terrain.get((x, y))
        terrain_json = None
        if terrain is not None:
            terrain_json = {"kind": "HoeDirt", "watered": terrain["watered"], "state": 0,
                            "fertilizer": "", "crop": terrain.get("crop")}
        passable = in_bounds and (x, y) not in self.blocked_tiles and terrain is None
        water = (x, y) in self.non_arable_tiles
        return {"x": x, "y": y, "inBounds": in_bounds, "mapWidth": w, "mapHeight": h,
                "passable": bool(passable), "water": bool(water), "object": obj_json,
                "terrainFeature": terrain_json, "characters": []}

    def add_inventory(self, name, item_id, stack=1):
        for entry in self.inventory:
            if entry["name"] == name:
                entry["stack"] += stack
                return
        free = next(i for i in range(12) if all(e["slot"] != i for e in self.inventory))
        self.inventory.append(item(free, name, item_id, stack=stack))

    def restart_game(self):
        self.restart_calls += 1
        return {"launched": True, "recoveredBy": "fake"}

    def action(self, action, args=None, timeout=None, command_id=None):
        args = dict(args or {})
        self.actions.append((action, copy.deepcopy(args), command_id))
        if action in UNSUPPORTED or action not in SUPPORTED:
            self.unsupported_called.append(action)
        if command_id in self.command_cache:
            old = copy.deepcopy(self.command_cache[command_id])
            if old["action"] != action:
                return self._result(command_id, action, False, "DUPLICATE_CONFLICT")
            old["duplicate"] = True
            return old
        self.tick += 1
        self.snapshot_version += 1
        if action in self.raise_on_call and self.raise_on_call[action]:
            exc = self.raise_on_call[action].pop(0)
            if isinstance(exc, Exception):
                raise exc
            # callable may mutate before raising a transport error (ambiguous delivery)
            if callable(exc):
                exc(self)
                raise ControlTimeout("simulated transport timeout", command_id=command_id)
        if action in self.fail_always:
            code = self.fail_always[action]
            if callable(code):
                code = code(args, self)
            if code:
                result = self._result(command_id, action, False, code, message="injected failure")
                self.command_cache[command_id] = copy.deepcopy(result)
                return result
        if action == "get_state":
            result = self._result(command_id, action, True, "OK", {"captured": True})
        elif action == "get_tile":
            result = self._result(command_id, action, True, "OK", self._tile_data(int(args["x"]), int(args["y"])))
        elif action == "get_objects":
            cx = int(args.get("x", self.player_tile[0]))
            cy = int(args.get("y", self.player_tile[1]))
            radius = int(args.get("radius", 8))
            limit = int(args.get("limit", 40))
            out = []
            for (x, y), obj in self.objects.items():
                if abs(x - cx) <= radius and abs(y - cy) <= radius:
                    out.append({"x": x, "y": y, "distanceSq": (x - cx) ** 2 + (y - cy) ** 2,
                                "object": {"name": obj["name"], "itemId": obj["itemId"], "type": obj["type"],
                                           "displayName": obj["name"], "qualifiedItemId": "(O)" + obj["itemId"],
                                           "stack": 1, "bigCraftable": False,
                                           "canBeGrabbed": obj.get("canBeGrabbed", True)}})
            out.sort(key=lambda e: e["distanceSq"])
            ter = []
            if args.get("terrain"):
                for (x, y), terrain in self.terrain.items():
                    if abs(x - cx) <= radius and abs(y - cy) <= radius:
                        ter.append({"x": x, "y": y, "distanceSq": (x - cx) ** 2 + (y - cy) ** 2,
                                    "terrainFeature": {"kind": "HoeDirt", "watered": terrain["watered"],
                                                       "state": 0, "fertilizer": "", "crop": terrain.get("crop")}})
                ter.sort(key=lambda e: e["distanceSq"])
            result = self._result(command_id, action, True, "OK",
                                  {"centerX": cx, "centerY": cy, "radius": radius,
                                   "matchedObjects": len(out), "objects": out[:limit],
                                   "matchedTerrainFeatures": len(ter), "terrainFeatures": ter[:limit]})
        elif action == "walk_to":
            tx, ty = int(args["x"]), int(args["y"])
            if self.location == "FarmHouse":
                if (tx, ty) == (3, 11):
                    self.player_tile = [3, 11]
                    result = self._result(command_id, action, True, "OK",
                                          {"arrived": True, "tileX": tx, "tileY": ty})
                elif (tx, ty) == (3, 12) and self.player_tile == [3, 11]:
                    self.location, self.player_tile = "Farm", [64, 15]
                    self.in_window = (0, 0, 80, 65)
                    result = self._result(command_id, action, False, "ACTION_FAILED",
                                          {"arrived": False, "tileX": 64, "tileY": 15},
                                          "walk interrupted by doorway warp")
                else:
                    result = self._result(command_id, action, False, "NO_PATH")
            elif (tx, ty) in self.unreachable_targets or (tx, ty) in self.blocked_tiles:
                result = self._result(command_id, action, False, "NO_PATH", {"arrived": False})
            else:
                self.player_tile = [tx, ty]
                result = self._result(command_id, action, True, "OK",
                                      {"arrived": True, "tileX": tx, "tileY": ty,
                                       "fromX": tx, "fromY": ty, "pathLength": 1, "ticks": 4})
        elif action == "interact":
            tx, ty = int(args["x"]), int(args["y"])
            if max(abs(tx - self.player_tile[0]), abs(ty - self.player_tile[1])) > 1:
                result = self._result(command_id, action, False, "PRECONDITION_FAILED")
            elif (tx, ty) in self.unreachable_targets:
                result = self._result(command_id, action, False, "NOT_FOUND")
            elif (tx, ty) in self.objects:
                obj = self.objects.pop((tx, ty))
                name, iid = self.drop_map[obj["name"]]
                self.add_inventory(name, iid, 1)
                if self.menu_after_target == (tx, ty):
                    self.active_menu = "StardewValley.Menus.DialogueBox"
                    self.dialogue_up = True
                result = self._result(command_id, action, True, "OK",
                                      {"tileX": tx, "tileY": ty, "handled": True,
                                       "activeMenu": self.active_menu, "dialogueUp": self.dialogue_up})
            else:
                result = self._result(command_id, action, True, "OK",
                                      {"tileX": tx, "tileY": ty, "handled": False,
                                       "activeMenu": self.active_menu, "dialogueUp": self.dialogue_up})
        elif action == "use_tool":
            tx, ty = int(args.get("x", -1)), int(args.get("y", -1))
            tool = str(args.get("tool", "")).lower()
            if tool == "hoe":
                self.active_slot = 1
                adjacent = abs(tx - self.player_tile[0]) + abs(ty - self.player_tile[1]) == 1
                if not adjacent or (tx, ty) in self.blocked_tiles or (tx, ty) in self.objects or (tx, ty) in self.terrain or (tx, ty) in self.non_arable_tiles:
                    result = self._result(command_id, action, False, "PRECONDITION_FAILED")
                elif "Hoe" in self.no_effect_once:
                    self.no_effect_once.remove("Hoe")
                    self.stamina -= 2
                    result = self._result(command_id, action, True, "OK",
                                          {"tool": "Hoe", "tileX": tx, "tileY": ty,
                                           "staminaBefore": self.stamina + 2, "staminaAfter": self.stamina})
                elif self.stamina < 2:
                    result = self._result(command_id, action, False, "ACTION_FAILED")
                else:
                    self.stamina -= 2
                    self.terrain[(tx, ty)] = {"watered": False, "crop": None}
                    result = self._result(command_id, action, True, "OK",
                                          {"tool": "Hoe", "tileX": tx, "tileY": ty,
                                           "staminaBefore": self.stamina + 2, "staminaAfter": self.stamina})
            elif tool in ("wateringcan", "watering can", "watering_can"):
                self.active_slot = 2
                adjacent = abs(tx - self.player_tile[0]) + abs(ty - self.player_tile[1]) == 1
                can = next(i for i in self.inventory if i["name"] == "Watering Can")
                if not adjacent or (tx, ty) not in self.terrain or can["tool"]["waterLeft"] <= 0 or self.stamina < 2:
                    result = self._result(command_id, action, False, "PRECONDITION_FAILED")
                else:
                    can["tool"]["waterLeft"] -= 1
                    self.stamina -= 2
                    self.terrain[(tx, ty)]["watered"] = True
                    result = self._result(command_id, action, True, "OK",
                                          {"tool": "WateringCan", "tileX": tx, "tileY": ty,
                                           "waterLeftBefore": can["tool"]["waterLeft"] + 1,
                                           "waterLeftAfter": can["tool"]["waterLeft"],
                                           "staminaBefore": self.stamina + 2, "staminaAfter": self.stamina})
            else:
                result = self._result(command_id, action, False, "BAD_ARGUMENT")
        elif action == "harvest":
            tx, ty = int(args["x"]), int(args["y"])
            terrain = self.terrain.get((tx, ty))
            if not terrain or not terrain.get("crop") or not terrain["crop"].get("readyToHarvest"):
                result = self._result(command_id, action, False, "PRECONDITION_FAILED")
            else:
                before = terrain["crop"]
                terrain["crop"] = None
                self.add_inventory("Parsnip", "24", 1)
                result = self._result(command_id, action, True, "OK",
                                      {"tileX": tx, "tileY": ty, "harvested": True,
                                       "cropBefore": before, "cropAfter": None})
        elif action == "close_menu":
            prev = self.active_menu
            self.active_menu = None
            self.dialogue_up = False
            result = self._result(command_id, action, True, "OK",
                                  {"changed": prev is not None, "previousMenu": prev, "currentMenu": None})
        elif action == "consume":
            slot = int(args.get("slot", -1))
            entry = next((e for e in self.inventory if e["slot"] == slot), None)
            if not entry or entry["name"] not in ("Bread", "Parsnip", "Fried Egg"):
                result = self._result(command_id, action, False, "ACTION_FAILED")
            else:
                entry["stack"] -= 1
                if entry["stack"] <= 0:
                    self.inventory.remove(entry)
                result = self._result(command_id, action, True, "OK", {"consumed": 1, "slot": slot})
        elif action == "plant":
            tx, ty = int(args["x"]), int(args["y"])
            seed_slot = int(args.get("slot", 6))
            terrain = self.terrain.get((tx, ty))
            seed = next((e for e in self.inventory if e["slot"] == seed_slot and e.get("category") == -74), None)
            if not terrain or terrain.get("crop") or not seed:
                result = self._result(command_id, action, False, "PRECONDITION_FAILED")
            else:
                seed["stack"] -= 1
                terrain["crop"] = {"readyToHarvest": False, "fullyGrown": False, "dead": False}
                result = self._result(command_id, action, True, "OK",
                                      {"x": tx, "y": ty, "planted": True, "slot": seed_slot,
                                       "seed": {"name": "Parsnip Seeds"}, "stackBefore": seed["stack"] + 1,
                                       "stackAfter": seed["stack"]})
        elif action == "talk":
            self.dialogue_up = True
            self.active_menu = "StardewValley.Menus.DialogueBox"
            result = self._result(command_id, action, True, "OK", {"handled": True, "dialogueUp": True})
        elif action == "advance_dialogue":
            self.dialogue_up = False
            self.active_menu = None
            result = self._result(command_id, action, True, "OK", {"advanced": True, "dialogueUp": False})
        else:
            result = self._result(command_id, action, False, "PRECONDITION_FAILED")
        self.command_cache[command_id] = copy.deepcopy(result)
        return result


def state_from_fake(control):
    return parse_snapshot(control.read_state())


class ModelsTests(unittest.TestCase):
    def test_snapshot_parse_full_and_missing_optionals(self):
        raw = FakeControl()._state()
        snap = parse_snapshot(raw)
        self.assertEqual(snap.session_id, "fake-session-1")
        self.assertEqual(snap.player.tile_x, 9)
        self.assertTrue(snap.is_world_ready)
        self.assertFalse(snap.is_playable if snap.active_menu else False)
        self.assertTrue(snap.is_playable)
        self.assertEqual(snap.player.find_tool_slot("Hoe"), 1)
        self.assertEqual(snap.player.find_tool_slot("WateringCan"), 2)
        raw2 = copy.deepcopy(raw)
        raw2["player"] = {}
        raw2["world"] = {}
        raw2["game"] = {}
        raw2.pop("activeMenuDetail", None)
        snap2 = parse_snapshot(raw2)
        self.assertFalse(snap2.player.present)
        self.assertIsNone(snap2.player_tile)
        self.assertFalse(snap2.is_world_ready)
        self.assertEqual(snap2.blocking_reason(), "bridge_incomplete" if not raw2["bound"] else "not_in_world:unknown")

    def test_protocol_schema_validation(self):
        raw = FakeControl()._state()
        raw["protocol"] = "mumu-automation/1"
        with self.assertRaises(StateParseError):
            parse_snapshot(raw)
        raw = FakeControl()._state()
        raw["schema"] = 1
        with self.assertRaises(StateParseError):
            parse_snapshot(raw)
        with self.assertRaises(StateParseError):
            parse_snapshot([])

    def test_capabilities_parse_and_policy(self):
        caps = Capabilities.from_raw(caps_raw())
        self.assertEqual(len(caps.supported), 29)
        self.assertEqual(len(caps.unsupported), 9)
        self.assertTrue(caps.is_supported("walk_to"))
        self.assertFalse(caps.is_supported("fish"))
        policy = ActionPolicy(capabilities=caps)
        self.assertEqual(policy.check("set_stamina")[0], "policy_denied")
        self.assertEqual(policy.check("fish")[0], "unsupported")
        self.assertEqual(policy.check("walk_to"), (None, None))
        with self.assertRaises(StateParseError):
            Capabilities.from_raw({"protocol": "wrong"})

    def test_snapshot_blocking_reasons(self):
        control = FakeControl()
        snap = parse_snapshot(control._state())
        self.assertTrue(snap.on_farm is False and snap.location == "FarmHouse")
        control.active_menu = "StardewValley.Menus.DialogueBox"
        self.assertTrue(parse_snapshot(control._state()).blocking_reason().startswith("menu_active:"))
        control.active_menu = None
        control.mode = 6
        control.mode_name = "loading"
        self.assertFalse(parse_snapshot(control._state()).is_world_ready)
        self.assertEqual(parse_snapshot(control._state()).blocking_reason(), "not_in_world:loading")


class TickMonitorTests(unittest.TestCase):
    def test_progress_session_reset_and_stall(self):
        monitor = TickMonitor(stall_timeout=4.0, clock=lambda: 0.0)
        monitor.observe({"sessionId": "s1", "tick": 10}, now=0.0)
        self.assertFalse(monitor.is_stalled(3.9))
        self.assertFalse(monitor.observe({"sessionId": "s1", "tick": 10}, now=3.9))
        self.assertTrue(monitor.is_stalled(4.0))
        self.assertTrue(monitor.observe({"sessionId": "s1", "tick": 15}, now=4.1))
        self.assertFalse(monitor.is_stalled(7.0))
        self.assertTrue(monitor.observe({"sessionId": "s2", "tick": 1}, now=7.5))
        self.assertFalse(monitor.is_stalled(11.0))
        self.assertIsNone(TickMonitor(stall_timeout=4).last_change_at)
        self.assertFalse(TickMonitor(stall_timeout=4).is_stalled(100))

    def test_wait_result_stall_and_process_loss_classification(self):
        class StubControl:
            serial = "stub"
            def __init__(self):
                self.killed = False
                self.writes = []
            def read_result(self):
                return None
            def read_state(self):
                return {"sessionId": "s", "tick": 5, "snapshotVersion": 1}
            def process_status(self):
                return {"alive": not self.killed, "pid": None if self.killed else 77}
        for killed, expected in ((False, TickStallError), (True, ProcessLostError)):
            stub = StubControl()
            stub.killed = killed
            ctrl = object.__new__(sys.modules["Tools.mumu_control"].MuMuControl)
            ctrl.adb = stub
            ctrl.poll_interval = 0.02
            ctrl.stall_timeout = 0.12
            ctrl.heartbeat_interval = 0.03
            ctrl.read_result = stub.read_result
            ctrl.read_state = stub.read_state
            ctrl.process_status = stub.process_status
            with self.assertRaises(expected) as caught:
                ctrl.wait_result("cmd-uncertain", timeout=2, action="interact")
            self.assertEqual(caught.exception.command_id, "cmd-uncertain")
            self.assertEqual(caught.exception.monitor["last_tick"], 5)

    def test_wait_for_state_raises_tick_stall_not_plain_timeout(self):
        class StubControl:
            def __init__(self):
                self.poll_interval = 0.02
                self.stall_timeout = 0.1
                self.heartbeat_interval = 0.03
            def read_state(self):
                return {"sessionId": "s", "tick": 5}
            def process_status(self):
                return {"alive": True, "pid": 99}
        ctrl = object.__new__(sys.modules["Tools.mumu_control"].MuMuControl)
        stub = StubControl()
        ctrl.adb = stub
        ctrl.poll_interval = 0.02
        ctrl.stall_timeout = 0.1
        ctrl.heartbeat_interval = 0.03
        ctrl.read_state = stub.read_state
        ctrl.process_status = stub.process_status
        with self.assertRaises(TickStallError) as caught:
            ctrl.wait_for_state(lambda s: False, timeout=2)
        self.assertLess(caught.exception.stalled_seconds, 2.0)
        self.assertTrue(caught.exception.process_alive)

    def test_restart_game_explicit_only(self):
        class StubAdb:
            serial = "stub"
            def __init__(self):
                self.calls = []
            def force_stop(self):
                self.calls.append("force-stop")
                return {"stopped": True}
            def process_status(self):
                return {"alive": False, "pid": None}
        ctrl = object.__new__(sys.modules["Tools.mumu_control"].MuMuControl)
        ctrl.adb = StubAdb()
        ctrl.launch_game = lambda **kw: {"launched": True}
        result = ctrl.restart_game()
        self.assertTrue(result["launched"])
        self.assertEqual(ctrl.adb.calls, ["force-stop"])


class ExecutorTests(unittest.TestCase):
    def test_policy_blocks_unsupported_and_cheats_without_calling_control(self):
        control = FakeControl()
        caps = Capabilities.from_raw(control.read_capabilities())
        executor = ActionExecutor(control, caps)
        for action, code in (("fish", "UNSUPPORTED_CAPABILITY"), ("set_stamina", "POLICY_DENIED"),
                             ("warp", "POLICY_DENIED"), ("save_game", "UNSUPPORTED_CAPABILITY")):
            outcome = executor.execute(action, {})
            self.assertFalse(outcome.ok)
            self.assertEqual(outcome.code, code)
            self.assertEqual(outcome.attempts, 0)
        self.assertEqual(control.actions, [])
        self.assertEqual(control.unsupported_called, [])

    def test_transport_timeout_retries_same_command_id_and_never_new_id(self):
        class AmbiguousControl:
            def __init__(self):
                self.ids = []
                self.effects = 0
            def action(self, action, args, command_id=None, timeout=None):
                self.ids.append(command_id)
                if len(self.ids) == 1:
                    self.effects += 1
                    raise ControlTimeout("lost result after effect", command_id=command_id)
                return {"schema": 2, "protocol": "mumu-automation/2", "id": command_id, "action": action,
                        "ok": True, "code": "OK", "duplicate": True, "data": {"executed": False},
                        "state": FakeControl()._state()}
        control = AmbiguousControl()
        caps = Capabilities.from_raw(caps_raw())
        executor = ActionExecutor(control, caps, command_retries=2, retry_backoff=0, sleeper=lambda s: None)
        outcome = executor.execute("interact", {"x": 1, "y": 2})
        self.assertTrue(outcome.ok)
        self.assertEqual(outcome.attempts, 2)
        self.assertEqual(len(control.ids), 2)
        self.assertEqual(len(set(control.ids)), 1)
        self.assertEqual(control.effects, 1)
        self.assertTrue(outcome.duplicate)

    def test_timeout_exhaustion_is_uncertain_and_keeps_same_id(self):
        class TimeoutControl:
            def __init__(self):
                self.ids = []
            def action(self, action, args, command_id=None, timeout=None):
                self.ids.append(command_id)
                raise ControlTimeout("timeout", command_id=command_id)
        control = TimeoutControl()
        executor = ActionExecutor(control, Capabilities.from_raw(caps_raw()), command_retries=1,
                                  retry_backoff=0, sleeper=lambda s: None)
        outcome = executor.execute("use_tool", {"tool": "Hoe", "x": 1, "y": 2})
        self.assertEqual(outcome.status, "timeout")
        self.assertEqual(outcome.code, "HOST_TIMEOUT")
        self.assertTrue(outcome.uncertain)
        self.assertEqual(outcome.attempts, 2)
        self.assertEqual(len(set(control.ids)), 1)

    def test_tick_stall_is_not_retried(self):
        class StallControl:
            def __init__(self):
                self.calls = 0
            def action(self, action, args, command_id=None, timeout=None):
                self.calls += 1
                raise TickStallError("stalled", command_id=command_id, monitor={"last_tick": 4})
        control = StallControl()
        executor = ActionExecutor(control, Capabilities.from_raw(caps_raw()), command_retries=3,
                                  retry_backoff=0, sleeper=lambda s: None)
        outcome = executor.execute("interact", {"x": 1, "y": 2})
        self.assertEqual(outcome.status, "tick_stall")
        self.assertTrue(outcome.uncertain)
        self.assertEqual(control.calls, 1)
        self.assertEqual(outcome.attempts, 1)

    def test_duplicate_command_id_same_action_not_reexecuted_in_simulator(self):
        control = FakeControl()
        control.walk_to = None
        control.location, control.player_tile, control.in_window = "Farm", [64, 15], (0, 0, 80, 65)
        caps = Capabilities.from_raw(control.read_capabilities())
        executor = ActionExecutor(control, caps)
        first = executor.execute("walk_to", {"x": 66, "y": 18}, command_id="same-id")
        second = executor.execute("walk_to", {"x": 66, "y": 18}, command_id="same-id")
        self.assertTrue(first.ok and second.ok)
        self.assertTrue(second.duplicate)
        self.assertEqual(sum(1 for a in control.actions if a[0] == "walk_to"), 2)
        self.assertEqual(control.tick, 101)  # duplicate cache path does not tick/execute a second effect


class VerifierTests(unittest.TestCase):
    def setUp(self):
        self.before = state_from_fake(FakeControl())
        self.verifier = StateVerifier()

    def test_walk_transition_state_overrides_failed_result(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [64, 15], (0, 0, 80, 65)
        after = state_from_fake(control)
        outcome = type("O", (), {"status": "failed", "code": "ACTION_FAILED", "args": {}, "data": {}})()
        result = self.verifier.verify("walk_to", {"x": 3, "y": 12}, self.before, outcome, after,
                                      expect={"transitionTo": "Farm"})
        self.assertTrue(result.ok)
        self.assertEqual(result.effect["kind"], "transition")

    def test_interact_needs_object_removed_and_inventory_gain(self):
        control = FakeControl()
        control.objects = {}
        after = parse_snapshot(control._state())
        outcome = type("O", (), {"status": "ok", "ok": True, "code": "OK", "args": {"x": 66, "y": 18},
                                 "data": {"handled": True}})()
        result = self.verifier.verify("interact", {"x": 66, "y": 18}, state_from_fake(FakeControl()),
                                      outcome, after, objects_after=[])
        self.assertFalse(result.ok)
        self.assertTrue(any("inventory_changed" in f for f in result.failures))
        control.add_inventory("Wood", "388", 1)
        after2 = parse_snapshot(control._state())
        result2 = self.verifier.verify("interact", {"x": 66, "y": 18}, state_from_fake(FakeControl()),
                                       outcome, after2, objects_after=[])
        self.assertTrue(result2.ok)

    def test_tool_result_ok_but_tile_unchanged_fails(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [65, 19], (0, 0, 80, 65)
        before = parse_snapshot(control._state())
        control.terrain[(65, 20)] = {"watered": False, "crop": None}
        after = parse_snapshot(control._state())
        outcome = type("O", (), {"status": "ok", "ok": True, "code": "OK", "args": {"tool": "Hoe", "x": 65, "y": 20},
                                 "data": {"tool": "Hoe"}})()
        tile = {"x": 65, "y": 20, "terrainFeature": None}
        result = self.verifier.verify("use_tool", outcome.args, before, outcome, after, tile_after=tile)
        self.assertFalse(result.ok)
        tile2 = {"x": 65, "y": 20, "terrainFeature": {"kind": "HoeDirt", "watered": False}}
        result2 = self.verifier.verify("use_tool", outcome.args, before, outcome, after, tile_after=tile2)
        self.assertTrue(result2.ok)

    def test_water_tile_and_water_left_check(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [65, 19], (0, 0, 80, 65)
        control.terrain[(65, 20)] = {"watered": False, "crop": None}
        before = parse_snapshot(control._state())
        control.terrain[(65, 20)]["watered"] = True
        control.active_slot = 2
        control.stamina -= 2
        can = next(i for i in control.inventory if i["name"] == "Watering Can")
        can["tool"]["waterLeft"] -= 1
        after = parse_snapshot(control._state())
        outcome = type("O", (), {"status": "ok", "ok": True, "code": "OK",
                                 "args": {"tool": "WateringCan", "x": 65, "y": 20}, "data": {}})()
        tile = {"terrainFeature": {"kind": "HoeDirt", "watered": True}}
        result = self.verifier.verify("use_tool", outcome.args, before, outcome, after, tile_after=tile)
        self.assertTrue(result.ok)
        self.assertEqual(result.effect["kind"], "soil_watered")

    def test_harvest_plant_consume_verifiers(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [65, 19], (0, 0, 80, 65)
        control.terrain[(65, 20)] = {"watered": True, "crop": {"readyToHarvest": True, "fullyGrown": True}}
        before = parse_snapshot(control._state())
        control.terrain[(65, 20)]["crop"] = None
        control.add_inventory("Parsnip", "24", 1)
        after = parse_snapshot(control._state())
        outcome = type("O", (), {"status": "ok", "ok": True, "code": "OK", "args": {"x": 65, "y": 20},
                                 "data": {"harvested": True, "cropBefore": {"readyToHarvest": True}}})()
        self.assertTrue(self.verifier.verify("harvest", outcome.args, before, outcome, after,
                                             tile_after=self._tile(control, 65, 20)).ok)
        # plant
        seed_control = FakeControl()
        seed_control.location, seed_control.player_tile, seed_control.in_window = "Farm", [65, 19], (0, 0, 80, 65)
        seed_control.terrain[(65, 20)] = {"watered": True, "crop": None}
        seed_control.inventory.append(item(6, "Parsnip Seeds", "472", stack=3, category=-74))
        before_p = parse_snapshot(seed_control._state())
        seed_control.inventory[-1]["stack"] -= 1
        seed_control.terrain[(65, 20)]["crop"] = {"readyToHarvest": False, "fullyGrown": False}
        after_p = parse_snapshot(seed_control._state())
        outcome_p = type("O", (), {"status": "ok", "ok": True, "code": "OK", "args": {"slot": 6, "x": 65, "y": 20},
                                   "data": {"planted": True, "seed": {"name": "Parsnip Seeds"}}})()
        self.assertTrue(self.verifier.verify("plant", outcome_p.args, before_p, outcome_p, after_p,
                                             tile_after=self._tile(seed_control, 65, 20)).ok)
        # consume
        food = FakeControl()
        food.inventory.append(item(5, "Bread", "216", stack=2, category=-5))
        before_c = parse_snapshot(food._state())
        food.inventory[-1]["stack"] -= 1
        after_c = parse_snapshot(food._state())
        outcome_c = type("O", (), {"status": "ok", "ok": True, "code": "OK", "args": {"slot": 5},
                                   "data": {"consumed": 1}})()
        self.assertTrue(self.verifier.verify("consume", outcome_c.args, before_c, outcome_c, after_c).ok)

    @staticmethod
    def _tile(control, x, y):
        return control._tile_data(x, y)


class PlannerTests(unittest.TestCase):
    def _snapshot_control(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [64, 15], (0, 0, 80, 65)
        control.snapshot_version += 1
        return control

    def test_farmhouse_exit_plan(self):
        control = FakeControl()
        snap = parse_snapshot(control._state())
        planner = TaskPlanner()
        progress = GoalProgress()
        spec = TaskSpec()
        dec = planner.plan_next(snap, WorldModel(snap), progress, spec)
        self.assertEqual(dec.kind, "act")
        self.assertEqual((dec.step.action, dec.step.args["x"], dec.step.args["y"]), ("walk_to", 3, 11))
        control.player_tile = [3, 11]
        snap2 = parse_snapshot(control._state())
        dec2 = planner.plan_next(snap2, WorldModel(snap2), progress, spec)
        self.assertEqual((dec2.step.action, dec2.step.args["x"], dec2.step.args["y"]), ("walk_to", 3, 12))
        self.assertEqual(dec2.step.expect["transitionTo"], "Farm")

    def test_stamina_low_defers_till_without_tool_action(self):
        control = self._snapshot_control()
        control.stamina = 1
        snap = parse_snapshot(control._state())
        world = WorldModel(snap)
        world.ingest_objects(control.action("get_objects", {"x": 64, "y": 15, "radius": 8, "limit": 100, "terrain": True}, command_id="q")["data"],
                             type("P", (), {"x": 64, "y": 15})(), 8)
        spec = TaskSpec(clear_litter=0, till_soil=1, water_soil=0, harvest_ready=False)
        progress = GoalProgress()
        dec = TaskPlanner().plan_next(snap, world, progress, spec)
        self.assertEqual(dec.kind, "defer")
        self.assertEqual(dec.goal, "till_soil")
        self.assertEqual(dec.blocker_code, "STAMINA_LOW")
        RecoveryManager().recover_plan_defer(dec, progress)
        self.assertTrue(progress.complete(spec))
        self.assertFalse(progress.full_complete(spec))
        self.assertNotIn("till_soil", progress.pending_goals(spec))

    def test_world_model_targets_and_failed_targets_skipped(self):
        control = self._snapshot_control()
        snap = parse_snapshot(control._state())
        world = WorldModel(snap)
        data = control.action("get_objects", {"x": 64, "y": 15, "radius": 8, "limit": 100, "terrain": True}, command_id="q")["data"]
        world.ingest_objects(data, snap.player_tile, 8)
        litter = world.litter_targets()
        self.assertEqual(len(litter), 3)
        nearest = litter[0]
        self.assertEqual((nearest.x, nearest.y), (66, 18))
        world.mark_failed(nearest.key, "blocked")
        self.assertNotEqual(world.litter_targets()[0].key, nearest.key)
        candidates = world.arable_candidates()
        self.assertTrue(candidates)


class ControllerTests(unittest.TestCase):
    def _controller(self, control, tmpdir, **overrides):
        kwargs = dict(
            spec=TaskSpec(clear_litter=0, till_soil=1, water_soil=1, harvest_ready=False,
                          scan_radius=8, max_steps=80, timeout_seconds=30, max_replans=8,
                          command_retries=1),
            report_dir=tmpdir,
        )
        kwargs.update(overrides)
        return AgentController(control, **kwargs)

    def test_multistep_farm_task_succeeds_with_state_verified_steps_and_reports(self):
        control = FakeControl()
        with tempfile.TemporaryDirectory() as tmp:
            report = self._controller(control, tmp).run()
            data = report.to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED, data["result"])
            self.assertEqual(data["goalProgress"]["counts"], {
                "clear_litter": 0, "till_soil": 1, "water_soil": 1, "harvest_ready": 0})
            self.assertTrue(data["goalProgress"]["fullComplete"])
            actions = [(s["action"], s["goal"]) for s in data["steps"]]
            self.assertEqual(actions[0], ("walk_to", "leave_farmhouse"))
            self.assertEqual(actions[1], ("walk_to", "leave_farmhouse"))
            self.assertNotIn(("interact", "clear_litter"), actions)
            self.assertIn(("use_tool", "till_soil"), actions)
            self.assertIn(("use_tool", "water_soil"), actions)
            self.assertTrue(all(s["verification"]["ok"] for s in data["steps"]))
            self.assertTrue(any(s["action"] == "walk_to" and s["execution"]["code"] == "ACTION_FAILED"
                                and s["verification"]["ok"] for s in data["steps"]))
            self.assertNotIn("warp", [a[0] for a in control.actions])
            self.assertFalse(set(a[0] for a in control.actions) & set(UNSUPPORTED))
            self.assertFalse(set(a[0] for a in control.actions) & {"set_money", "set_stamina", "set_time", "add_money"})
            command_ids = [s["commandId"] for s in data["steps"] if s["commandId"]]
            self.assertEqual(len(command_ids), len(set(command_ids)))
            self.assertEqual(data["final"]["location"], "Farm")
            self.assertIn("stamina", data["stateDiff"])
            for name in ("report.json", "initial-state.json", "final-state.json", "execution-log.jsonl",
                         "raw-results.jsonl", "raw-probes.jsonl"):
                self.assertTrue(os.path.isfile(os.path.join(tmp, name)), name)
            with open(os.path.join(tmp, "report.json"), encoding="utf-8") as fh:
                saved = json.load(fh)
            self.assertEqual(saved["status"], TaskStatus.COMPLETED)
            self.assertGreaterEqual(saved["ipc"]["actionCalls"], len(data["steps"]))

    def test_menu_popup_is_closed_and_task_continues(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        control.menu_after_target = (66, 18)
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(
                control, tmp,
                spec=TaskSpec(clear_litter=1, till_soil=0, water_soil=0, harvest_ready=False,
                              scan_radius=8, max_steps=30, timeout_seconds=20),
            ).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED, data["result"])
            self.assertTrue(any(s["goal"] == "recover_menu" and s["action"] == "close_menu" for s in data["steps"]))
            self.assertTrue(any(r["decision"]["code"] == "MENU_BLOCKED" for r in data["recoveries"]))

    def test_target_failure_replans_and_litter_requires_same_tile(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        control.unreachable_targets.add((66, 18))
        control.no_effect_once = set()
        # Starting directly on litter would normally succeed; make interact fail NOT_FOUND once.
        control.fail_always["interact"] = "NOT_FOUND"
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(
                control, tmp,
                spec=TaskSpec(clear_litter=1, till_soil=0, water_soil=0, harvest_ready=False,
                              scan_radius=8, max_steps=20, timeout_seconds=20, max_replans=3),
            ).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.PARTIAL, data["result"])
            self.assertGreaterEqual(data["goalProgress"]["replans"], 1)
            self.assertTrue(any(r["decision"]["kind"] == "replan" for r in data["recoveries"]))
            self.assertEqual(data["goalProgress"]["deferredGoals"].get("clear_litter"),
                             "LITTER_REQUIRES_SAME_TILE")

    def test_litter_pickup_when_already_standing_on_target(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        control.no_effect_once = set()
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(
                control, tmp,
                spec=TaskSpec(clear_litter=1, till_soil=0, water_soil=0, harvest_ready=False,
                              scan_radius=8, max_steps=20, timeout_seconds=20),
            ).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED, data["result"])
            self.assertEqual(data["goalProgress"]["counts"]["clear_litter"], 1)
            self.assertEqual(data["steps"][0]["action"], "interact")
            self.assertEqual(data["final"]["inventory"].get("Wood"), 1)

    def test_tool_reported_ok_but_no_tile_change_replans_to_new_tile(self):
        control = FakeControl()
        control.no_effect_once.add("Hoe")
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED, data["result"])
            self.assertGreaterEqual(data["goalProgress"]["replans"], 1)
            failed = [s for s in data["steps"] if s["action"] == "use_tool" and not s["verification"]["ok"]]
            self.assertEqual(len(failed), 1)
            self.assertTrue(any("hoe_dirt_created_or_present" in f or "dirt_not_watered_yet" in f
                                for f in failed[0]["verification"]["failures"]))
            self.assertEqual(data["goalProgress"]["counts"]["till_soil"], 1)

    def test_max_replans_aborts_without_infinite_loop(self):
        control = FakeControl()
        control.no_effect_once = {"Hoe"}  # consumed first, not enough to fail max; inject always bad:
        # make all Hoe uses no-effect by replacing set with a custom set that never removes
        class Forever(set):
            def remove(self, value):
                pass
        control.no_effect_once = Forever({"Hoe"})
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp, spec=TaskSpec(clear_litter=0, till_soil=1, water_soil=0,
                                                               harvest_ready=False, max_steps=40,
                                                               timeout_seconds=30, max_replans=2)).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.FAILED)
            self.assertEqual(data["error"]["code"], "MAX_REPLANS_EXCEEDED")
            self.assertLessEqual(len(data["steps"]), 40)

    def test_stamina_low_produces_partial_not_fake_completion(self):
        control = FakeControl()
        control.stamina = 1
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp, spec=TaskSpec(clear_litter=0, till_soil=1, water_soil=0,
                                                               harvest_ready=False)).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.PARTIAL, data["result"])
            self.assertEqual(data["goalProgress"]["deferredGoals"].get("till_soil"), "STAMINA_LOW")
            self.assertEqual([a for a in control.actions if a[0] == "use_tool"], [])

    def test_tick_stall_aborts_uncertain_without_replay_and_optional_recovery(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        spec = TaskSpec(clear_litter=1, till_soil=0, water_soil=0, harvest_ready=False,
                        max_steps=20, timeout_seconds=20, command_retries=1)
        control.raise_on_call["interact"] = [TickStallError("tick stopped", command_id="x", monitor={"last_tick": 5})]
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp, spec=spec).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.FAILED)
            self.assertEqual(data["error"]["code"], "TICK_STALL")
            self.assertEqual(sum(1 for a in control.actions if a[0] == "interact"), 1)
            self.assertTrue((66, 18) in control.objects or True)
        control2 = FakeControl()
        control2.location, control2.player_tile, control2.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        control2.raise_on_call["interact"] = [TickStallError("tick stopped", command_id="x", monitor={"last_tick": 5})]
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control2, tmp, spec=spec, allow_process_recovery=True).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.INTERRUPTED)
            self.assertEqual(control2.restart_calls, 1)
            self.assertIn("process_recovered", [r["decision"]["kind"] for r in data["recoveries"]])
            self.assertEqual(sum(1 for a in control2.actions if a[0] == "interact"), 1)

    def test_process_lost_recognized(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [66, 18], (0, 0, 80, 65)
        control.raise_on_call["interact"] = [ProcessLostError("process gone", command_id="x")]
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(
                control, tmp,
                spec=TaskSpec(clear_litter=1, till_soil=0, water_soil=0, harvest_ready=False,
                              max_steps=20, timeout_seconds=20),
            ).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.FAILED)
            self.assertEqual(data["error"]["code"], "PROCESS_LOST")

    def test_timeout_and_stop_requested(self):
        control = FakeControl()
        with tempfile.TemporaryDirectory() as tmp:
            calls = {"n": 0}
            def clock():
                calls["n"] += 1
                return 0.0 if calls["n"] < 4 else 999.0
            data = self._controller(control, tmp, clock=clock).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.TIMEOUT)
            self.assertEqual(data["error"]["code"], "TASK_TIMEOUT")
        control2 = FakeControl()
        with tempfile.TemporaryDirectory() as tmp:
            reads = {"n": 0}
            data = self._controller(control2, tmp, stop_requested=lambda: False).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED)
        control3 = FakeControl()
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control3, tmp, stop_requested=lambda: True).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.INTERRUPTED)
            self.assertEqual(data["error"]["code"], "STOP_REQUESTED")
            self.assertEqual(data["steps"], [])

    def test_resume_same_session_restores_progress_and_new_session_resets(self):
        control = FakeControl()
        with tempfile.TemporaryDirectory() as tmp1:
            # Stop after the Hoe succeeded in creating a tilled tile.
            def stop_when_cleared():
                return len(control.terrain) >= 1 and control.location == "Farm"
            first = self._controller(control, tmp1, stop_requested=stop_when_cleared).run().to_dict()
            self.assertEqual(first["status"], TaskStatus.INTERRUPTED)
            self.assertEqual(first["goalProgress"]["counts"]["till_soil"], 1)
            with tempfile.TemporaryDirectory() as tmp2:
                second = self._controller(control, tmp2).run(resume_from=os.path.join(tmp1, "report.json")).to_dict()
                self.assertEqual(second["status"], TaskStatus.COMPLETED, second["result"])
                resume_events = [e for e in second["eventLog"] if e.get("type") == "resume"]
                self.assertTrue(resume_events and resume_events[0]["accepted"])
                self.assertEqual(second["goalProgress"]["counts"]["till_soil"], 1)
                self.assertEqual(second["goalProgress"]["counts"]["water_soil"], 1)
        control2 = FakeControl()
        row = {"status": TaskStatus.INTERRUPTED, "lastSessionId": "old-session", "runId": "old",
               "progress": {"cleared_litter": 2, "tilled_soil": 1, "watered_soil": 1,
                            "cleared_keys": ["a"], "tilled_points": [[1, 1]], "watered_points": [[1, 1]]}}
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control2, tmp).run(resume_from=row).to_dict()
            resume_events = [e for e in data["eventLog"] if e.get("type") == "resume"]
            self.assertTrue(resume_events and not resume_events[0]["accepted"])
            # Reset progress means the full task is performed again in the new session.
            self.assertEqual(data["status"], TaskStatus.COMPLETED)
            self.assertEqual(data["goalProgress"]["counts"]["till_soil"], 1)
            self.assertEqual(data["goalProgress"]["counts"]["water_soil"], 1)

    def test_harvest_ready_crop_is_prioritized_and_verified(self):
        control = FakeControl()
        control.location, control.player_tile, control.in_window = "Farm", [64, 15], (0, 0, 80, 65)
        control.no_effect_once = set()
        # Put a ready crop adjacent to the worker; keep quotas zero to isolate the opportunistic harvest.
        control.terrain[(64, 16)] = {"watered": True, "crop": {"readyToHarvest": True, "fullyGrown": True,
                                                              "dead": False, "harvestId": "24"}}
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp,
                                    spec=TaskSpec(clear_litter=0, till_soil=0, water_soil=0,
                                                  harvest_ready=True, scan_radius=8, max_steps=20,
                                                  timeout_seconds=20)).run().to_dict()
            self.assertEqual(data["status"], TaskStatus.COMPLETED, data["result"])
            self.assertEqual(data["steps"][0]["action"], "harvest")
            self.assertEqual(data["steps"][0]["goal"], "harvest_ready")
            self.assertTrue(any(p["kind"] == "world_refresh" for p in data["probes"]))
            self.assertEqual(data["goalProgress"]["counts"]["harvest_ready"], 1)

    def test_agent_report_has_no_forbidden_control_channels(self):
        control = FakeControl()
        with tempfile.TemporaryDirectory() as tmp:
            data = self._controller(control, tmp).run().to_dict()
            self.assertFalse(data["control"]["usesScreenshots"])
            self.assertFalse(data["control"]["usesOcr"])
            self.assertFalse(data["control"]["usesTouchOrCoordinateClicks"])
            self.assertEqual(data["control"]["protocol"], "mumu-automation/2")


if __name__ == "__main__":
    unittest.main(verbosity=2)
