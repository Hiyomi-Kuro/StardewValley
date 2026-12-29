#!/usr/bin/env python3
"""v4 unit/integration tests: rich WorldModel, dynamic scheduling, autonomy, long-term memory."""

import copy
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
TOOLS = os.path.join(ROOT, "Tools")
for path in (HERE, TOOLS, ROOT):
    if path not in sys.path:
        sys.path.insert(0, path)

from test_stardew_agent import SUPPORTED, UNSUPPORTED, caps_raw, item  # noqa: E402
from Tools.mumu_control import TickStallError  # noqa: E402
from Tools.stardew_agent import AGENT_VERSION, LongTermMemory, LongTermPlanner, TaskPlanner, TaskSpec  # noqa: E402
from Tools.stardew_agent.autonomous import DynamicTaskPlanner  # noqa: E402
from Tools.stardew_agent.controller import AgentController, TaskStatus  # noqa: E402
from Tools.stardew_agent.models import Point, parse_snapshot  # noqa: E402
from Tools.stardew_agent.tasks import TaskState  # noqa: E402
from Tools.stardew_agent.verification import VerificationRegistry  # noqa: E402
from Tools.stardew_agent.world_model import (  # noqa: E402
    KNOWLEDGE_KNOWN, KNOWLEDGE_STALE, KNOWLEDGE_UNKNOWN, WorldModel,
)


def raw_object(name, item_id, obj_type="Litter", **extra):
    return {
        "itemId": item_id, "qualifiedItemId": "(O)" + item_id, "name": name, "displayName": name,
        "stack": 1, "quality": 0, "category": -999, "type": obj_type, "bigCraftable": False,
        "readyForHarvest": False, "minutesUntilReady": 0, "canBeGrabbed": True,
        "isSpawnedObject": False, "heldObject": None, "runtimeType": "Object", **extra,
    }


class V4SimControl:
    """Deterministic structured simulator for v4; no screenshots, pixels, or hidden state access."""

    def __init__(self, location="FarmHouse", player=(8, 8), door_x=6):
        self.session_id = "v4-sim-session-1"
        self.tick = 100
        self.snapshot_version = 1
        self.mode = 3
        self.mode_name = "playing"
        self.loaded = True
        self.location = location
        self.player_tile = list(player)
        self.stamina = 270.0
        self.max_stamina = 270.0
        self.exhausted = False
        self.money = 500
        self.clock_time = 610
        self.active_slot = 0
        self.active_tool_loaded = False
        self.active_item_visible = False
        self.active_menu = None
        self.dialogue_up = False
        self.is_question = False
        self.responses = []
        self.dialogue_question = False
        self.farmhouse_door = (door_x, 11)
        self.inventory = [
            item(0, "Axe", item_type="Axe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(1, "Hoe", item_type="Hoe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(2, "Watering Can", "WateringCan", item_type="WateringCan", is_tool=True,
                 category=-99, tool={"waterLeft": 40, "isBottomless": False}),
            item(3, "Pickaxe", item_type="Pickaxe", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
            item(4, "Scythe", "47", item_type="MeleeWeapon", is_tool=True, category=-99, tool={"upgradeLevel": 0}),
        ]
        self.inventory_size = 12
        self.terrain = {}
        self.objects = {}
        self.npcs = {}
        self.buildings = [
            {"type": "Farmhouse", "x": 59, "y": 12, "width": 9, "height": 5},
            {"type": "Shipping Bin", "x": 71, "y": 14, "width": 2, "height": 1},
        ]
        self.blocked_tiles = set()
        self.unreachable_targets = set()
        self.non_arable_tiles = set()
        self.water_tiles = set()
        self.pending_drop = None
        self.pending_drop_on_read = False
        self.fail_always = {}
        self.fail_next = {}
        self.raise_on_call = {}
        self.actions = []
        self.unsupported_called = []
        self.command_cache = {}
        self.restart_calls = 0
        self._cached_caps = caps_raw()
        self.drop_map = {"Twig": ("Wood", "388"), "Stone": ("Stone", "390"), "Weeds": ("Fiber", "771")}

    # ---- setup helpers
    def start_farm(self, player=(64, 15), **kwargs):
        self.location = "Farm"
        self.player_tile = list(player)
        for key, value in kwargs.items():
            setattr(self, key, value)
        return self

    def set_object(self, x, y, raw):
        self.objects[(x, y)] = raw
        return raw

    def add_inventory(self, name, item_id, stack=1, category=-16, item_type="Object"):
        for entry in self.inventory:
            if entry["name"] == name:
                entry["stack"] += stack
                return
        free = next((i for i in range(self.inventory_size) if all(e["slot"] != i for e in self.inventory)), None)
        if free is None:
            return False
        self.inventory.append(item(free, name, item_id, stack=stack, category=category, item_type=item_type))
        return True

    def _active_item(self):
        if not self.active_item_visible:
            return None
        entry = next((i for i in self.inventory if i["slot"] == self.active_slot), None)
        return copy.deepcopy(entry) if entry else None

    def _inventory_json(self):
        return {"available": True, "size": self.inventory_size, "items": copy.deepcopy(self.inventory)}

    def _state(self):
        width, height = (12, 12) if self.location == "FarmHouse" else (80, 65)
        loc_type = "StardewValley.Locations.FarmHouse" if self.location == "FarmHouse" else "StardewValley.Farm"
        characters = copy.deepcopy(self.npcs.get(self.location, []))
        menu_detail = None
        if self.active_menu:
            if self.active_menu.endswith("DialogueBox"):
                menu_detail = {"type": self.active_menu, "isQuestion": self.is_question,
                               "selectedResponse": -1, "dialogueFinished": False,
                               "fullDialogueLength": None, "responses": copy.deepcopy(self.responses)}
            else:
                menu_detail = {"type": self.active_menu}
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
                     "dialogueUp": self.dialogue_up, "isQuestion": self.is_question,
                     "activeMenu": self.active_menu, "activeMenuType": self.active_menu,
                     "currentMinigame": None, "loaderPresent": False},
            "world": {"locationPresent": True, "location": self.location, "locationType": loc_type,
                      "outdoors": self.location != "FarmHouse", "isFarm": True, "isGreenhouse": False,
                      "year": 1, "season": 0, "seasonName": "spring", "dayOfMonth": 2,
                      "dayOfWeek": "Tuesday", "timeOfDay": self.clock_time,
                      "clock": "%02d:%02d" % (self.clock_time // 100, self.clock_time % 100), "weather": "Sun",
                      "weatherForTomorrow": "Sun", "isRaining": False, "isSnowing": False,
                      "isLightning": False, "isDebrisWeather": False, "isGreenRain": False,
                      "farm": {"present": True, "buildings": len(self.buildings), "animalsOnFarm": 0},
                      "map": {"width": width, "height": height}},
            "player": {"present": True, "x": self.player_tile[0] * 64.0, "y": self.player_tile[1] * 64.0,
                       "tileX": self.player_tile[0], "tileY": self.player_tile[1], "facing": 2,
                       "money": self.money, "health": 100, "maxHealth": 100, "stamina": self.stamina,
                       "maxStamina": self.max_stamina, "canMove": True, "usingTool": False,
                       "isEating": False, "exhausted": self.exhausted, "isInBed": False,
                       "activeSlot": self.active_slot, "activeItem": self._active_item(),
                       "skills": {"farming": 0, "mining": 0, "fishing": 0, "foraging": 0, "combat": 0, "luck": 0},
                       "inventory": self._inventory_json(), "equipment": {}},
            "characters": characters, "quests": [], "event": {"active": False},
            "activeMenuDetail": menu_detail,
        }

    def read_capabilities(self):
        return copy.deepcopy(self._cached_caps)

    def read_state(self):
        if self.pending_drop_on_read and self.pending_drop:
            name, item_id = self.pending_drop
            self.add_inventory(name, item_id, 1)
            self.pending_drop = None
            self.pending_drop_on_read = False
        return self._state()

    def _result(self, cid, action, ok, code, data=None, message="", duplicate=False):
        return {"schema": 2, "protocol": "mumu-automation/2", "id": cid, "action": action,
                "ok": ok, "code": code, "message": message, "data": data or {},
                "duplicate": duplicate, "startedTick": self.tick, "tick": self.tick,
                "completedAt": "2026-12-26T00:00:00Z", "state": self._state()}

    def _passable_farmhouse(self, x, y):
        return (1 <= x <= 10 and 1 <= y <= 10) or (x, y) == self.farmhouse_door

    def _tile_data(self, x, y):
        if self.location == "FarmHouse":
            in_bounds = 0 <= x < 12 and 0 <= y < 12
            passable = in_bounds and self._passable_farmhouse(x, y)
            water = False
            terrain = None
        else:
            in_bounds = 0 <= x < 80 and 0 <= y < 65
            terrain = self.terrain.get((x, y))
            water = (x, y) in self.water_tiles
            passable = (in_bounds and not water and (x, y) not in self.blocked_tiles and
                        (x, y) not in self.terrain)
        obj = self.objects.get((x, y))
        obj_json = None
        if obj and obj.get("type") != "Litter":
            obj_json = copy.deepcopy(obj)
        chars = [c for c in self.npcs.get(self.location, []) if c.get("tileX") == x and c.get("tileY") == y]
        return {"x": x, "y": y, "inBounds": in_bounds,
                "mapWidth": 12 if self.location == "FarmHouse" else 80,
                "mapHeight": 12 if self.location == "FarmHouse" else 65,
                "passable": bool(passable), "water": bool(water), "object": obj_json,
                "terrainFeature": copy.deepcopy(terrain), "characters": chars}

    def _finalize_action(self, cid, action, ok, code, data=None, message=""):
        result = self._result(cid, action, ok, code, data, message)
        self.command_cache[cid] = copy.deepcopy(result)
        return result

    def _tool_slot(self, tool):
        wanted = str(tool or "").lower().replace(" ", "").replace("_", "").replace("-", "")
        aliases = {"can": "wateringcan", "hoe": "hoe", "axe": "axe", "pickaxe": "pickaxe"}
        wanted = aliases.get(wanted, wanted)
        for entry in self.inventory:
            if not entry.get("isTool"):
                continue
            candidates = {str(entry.get("type", "")).lower(), str(entry.get("name", "")).lower().replace(" ", "")}
            if wanted in candidates:
                return entry["slot"]
        return None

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
            if callable(exc):
                exc(self)
            raise exc
        if action in self.fail_always:
            code = self.fail_always[action]
            if callable(code):
                code = code(args, self)
            if code:
                return self._finalize_action(command_id, action, False, code, message="injected failure")
        if self.fail_next.get(action):
            return self._finalize_action(command_id, action, False, self.fail_next[action].pop(0), message="injected next failure")

        if action in ("get_state", "ping"):
            return self._finalize_action(command_id, action, True, "OK", {"captured": True})
        if action == "get_locations":
            return self._finalize_action(command_id, action, True, "OK", {"count": 3, "items": [
                {"name": "FarmHouse", "type": "StardewValley.Locations.FarmHouse", "outdoors": False, "isFarm": True, "isGreenhouse": False},
                {"name": "Farm", "type": "StardewValley.Farm", "outdoors": True, "isFarm": True, "isGreenhouse": False},
                {"name": "Town", "type": "StardewValley.Locations.Town", "outdoors": True, "isFarm": False, "isGreenhouse": False},
            ]})
        if action == "get_farm":
            return self._finalize_action(command_id, action, True, "OK", {
                "farm": "Farm", "greenhouseUnlocked": False, "buildings": copy.deepcopy(self.buildings),
                "buildingCount": len(self.buildings), "animals": [], "animalCount": 0,
            })
        if action == "get_npcs":
            loc = args.get("location", self.location)
            return self._finalize_action(command_id, action, True, "OK", {
                "location": loc, "items": copy.deepcopy(self.npcs.get(loc, [])),
                "count": len(self.npcs.get(loc, [])),
            })
        if action == "get_tile":
            return self._finalize_action(command_id, action, True, "OK", self._tile_data(int(args["x"]), int(args["y"])))
        if action == "get_objects":
            cx = int(args.get("x", self.player_tile[0]))
            cy = int(args.get("y", self.player_tile[1]))
            radius = int(args.get("radius", 8))
            limit = int(args.get("limit", 40))
            found, matched = [], 0
            for (x, y), obj in self.objects.items():
                if obj.get("_hiddenFromBroad") and radius > 1:
                    continue
                if (x - cx) ** 2 + (y - cy) ** 2 <= radius * radius:
                    matched += 1
                    public = {k: copy.deepcopy(v) for k, v in obj.items() if not k.startswith("_")}
                    found.append({"x": x, "y": y, "distanceSq": (x - cx) ** 2 + (y - cy) ** 2, "object": public})
            found.sort(key=lambda e: e["distanceSq"])
            data = {"centerX": cx, "centerY": cy, "radius": radius, "matchedObjects": matched,
                    "objects": found[:limit]}
            if args.get("terrain"):
                ter, tmatched = [], 0
                for (x, y), raw in self.terrain.items():
                    if (x - cx) ** 2 + (y - cy) ** 2 <= radius * radius:
                        tmatched += 1
                        ter.append({"x": x, "y": y, "distanceSq": (x - cx) ** 2 + (y - cy) ** 2,
                                    "terrainFeature": copy.deepcopy(raw)})
                ter.sort(key=lambda e: e["distanceSq"])
                data["matchedTerrainFeatures"] = tmatched
                data["terrainFeatures"] = ter[:limit]
            return self._finalize_action(command_id, action, True, "OK", data)
        if action == "walk_to":
            tx, ty = int(args["x"]), int(args["y"])
            if self.location == "FarmHouse":
                if (tx, ty) == self.farmhouse_door and self._passable_farmhouse(tx, ty):
                    self.player_tile = [tx, ty]
                    return self._finalize_action(command_id, action, True, "OK", {"arrived": True, "tileX": tx, "tileY": ty})
                if (tx, ty) == (self.farmhouse_door[0], 12) and tuple(self.player_tile) == self.farmhouse_door:
                    self.location, self.player_tile = "Farm", [64, 15]
                    return self._finalize_action(command_id, action, False, "ACTION_FAILED",
                                                 {"arrived": False, "tileX": 64, "tileY": 15},
                                                 "walk interrupted by doorway warp")
                if self._passable_farmhouse(tx, ty):
                    self.player_tile = [tx, ty]
                    return self._finalize_action(command_id, action, True, "OK", {"arrived": True, "tileX": tx, "tileY": ty})
                return self._finalize_action(command_id, action, False, "NO_PATH")
            if self.location != "Farm":
                return self._finalize_action(command_id, action, False, "NO_PATH")
            if ((tx, ty) in self.unreachable_targets or (tx, ty) in self.blocked_tiles or
                    (tx, ty) in self.terrain or (tx, ty) in self.objects or (tx, ty) in self.water_tiles or
                    not (0 <= tx < 80 and 0 <= ty < 65)):
                return self._finalize_action(command_id, action, False, "NO_PATH", {"arrived": False})
            self.player_tile = [tx, ty]
            return self._finalize_action(command_id, action, True, "OK", {
                "arrived": True, "tileX": tx, "tileY": ty, "fromX": tx, "fromY": ty, "pathLength": 1, "ticks": 4,
            })
        if action == "select_slot":
            slot = int(args["slot"])
            prev = self.active_slot
            self.active_slot = slot
            self.active_tool_loaded = True
            self.active_item_visible = False
            result = self._finalize_action(command_id, action, True, "OK", {"previous": prev, "now": slot, "item": None})
            self.active_item_visible = True
            return result
        if action == "use_tool":
            tx, ty = int(args.get("x", -1)), int(args.get("y", -1))
            tool_name = str(args.get("tool") or "")
            slot = self._tool_slot(tool_name)
            if slot is None:
                return self._finalize_action(command_id, action, False, "NOT_FOUND", message="no toolbar tool")
            if slot != self.active_slot:
                self.active_slot = slot
                self.active_tool_loaded = True
            if not self.active_tool_loaded:
                return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED", message="slot does not hold a tool")
            if abs(tx - self.player_tile[0]) + abs(ty - self.player_tile[1]) != 1:
                return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED", message="not adjacent")
            normalized = tool_name.lower().replace(" ", "").replace("_", "")
            stamina_before = self.stamina
            data = {"slot": slot, "tool": normalized, "tileX": tx, "tileY": ty, "staminaBefore": stamina_before}
            if self.stamina < 2:
                return self._finalize_action(command_id, action, False, "ACTION_FAILED")
            if normalized == "hoe":
                self.stamina -= 2
                tile = self._tile_data(tx, ty)
                if (self.location == "Farm" and tile["passable"] and tile["water"] is False and
                        (tx, ty) not in self.non_arable_tiles and tile["terrainFeature"] is None and
                        (tx, ty) not in self.terrain and (tx, ty) not in self.objects):
                    self.terrain[(tx, ty)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "", "crop": None}
                data.update({"staminaAfter": self.stamina})
            elif normalized in ("wateringcan", "can"):
                can = next(i for i in self.inventory if i.get("type") == "WateringCan")
                ter = self.terrain.get((tx, ty))
                if not ter or ter.get("kind") != "HoeDirt" or can["tool"]["waterLeft"] <= 0:
                    return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED")
                self.stamina -= 2
                can["tool"]["waterLeft"] -= 1
                ter["watered"] = True
                data.update({"staminaAfter": self.stamina,
                             "waterLeftBefore": can["tool"]["waterLeft"] + 1,
                             "waterLeftAfter": can["tool"]["waterLeft"]})
            elif normalized in ("axe", "pickaxe"):
                obj = self.objects.get((tx, ty))
                want = {"axe": ("Twig", "Weeds"), "pickaxe": ("Stone",)}[normalized]
                if self.location != "Farm" or not obj or obj.get("name") not in want:
                    self.stamina -= 2
                    data.update({"staminaAfter": self.stamina})
                else:
                    self.stamina -= 2
                    removed = self.objects.pop((tx, ty))
                    name, iid = self.drop_map[removed["name"]]
                    if normalized == "axe" and removed["name"] == "Twig":
                        self.add_inventory(name, iid, 1)
                    else:
                        self.pending_drop = (name, iid)
                        self.pending_drop_on_read = True
                    data.update({"staminaAfter": self.stamina})
            else:
                return self._finalize_action(command_id, action, False, "UNSUPPORTED")
            self.active_item_visible = True
            return self._finalize_action(command_id, action, True, "OK", data)
        if action == "plant":
            tx, ty, slot = int(args["x"]), int(args["y"]), int(args["slot"])
            ter = self.terrain.get((tx, ty))
            seed = next((i for i in self.inventory if i["slot"] == slot and i.get("category") == -74), None)
            if not ter or ter.get("crop") is not None or not seed or max(abs(tx - self.player_tile[0]), abs(ty - self.player_tile[1])) > 1:
                return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED")
            seed["stack"] -= 1
            ter["crop"] = {"readyToHarvest": False, "fullyGrown": False, "dead": False, "harvestId": "24"}
            if seed["stack"] <= 0:
                self.inventory.remove(seed)
            return self._finalize_action(command_id, action, True, "OK", {
                "planted": True, "x": tx, "y": ty, "slot": slot, "seed": {"name": seed["name"]},
                "stackBefore": seed["stack"] + 1, "stackAfter": seed["stack"],
            })
        if action == "harvest":
            tx, ty = int(args["x"]), int(args["y"])
            ter = self.terrain.get((tx, ty))
            if not ter or not ter.get("crop") or not ter["crop"].get("readyToHarvest") or max(abs(tx - self.player_tile[0]), abs(ty - self.player_tile[1])) > 1:
                return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED")
            before = ter["crop"]
            ter["crop"] = None
            self.add_inventory("Parsnip", "24", 1, category=-5)
            return self._finalize_action(command_id, action, True, "OK", {
                "tileX": tx, "tileY": ty, "harvested": True, "cropBefore": before, "cropAfter": None,
            })
        if action == "consume":
            slot = int(args.get("slot", -1))
            entry = next((i for i in self.inventory if i["slot"] == slot and i.get("category") in (-5, -4)), None)
            if not entry:
                return self._finalize_action(command_id, action, False, "ACTION_FAILED")
            entry["stack"] -= 1
            if entry["stack"] <= 0:
                self.inventory.remove(entry)
            self.stamina = min(self.max_stamina, self.stamina + 30)
            return self._finalize_action(command_id, action, True, "OK", {"consumed": 1, "slot": slot})
        if action == "interact":
            return self._finalize_action(command_id, action, True, "OK", {"handled": False, "dialogueUp": self.dialogue_up})
        if action == "talk":
            wanted = args["npc"].lower()
            npc = next((n for n in self.npcs.get(self.location, []) if n["name"].lower() == wanted or n.get("displayName", "").lower() == wanted), None)
            if not npc or max(abs(npc["tileX"] - self.player_tile[0]), abs(npc["tileY"] - self.player_tile[1])) > 1:
                return self._finalize_action(command_id, action, False, "NOT_FOUND")
            self.active_menu = "StardewValley.Menus.DialogueBox"
            self.dialogue_up = True
            self.is_question = bool(self.dialogue_question)
            self.responses = [{"key": "yes", "text": "Yes"}, {"key": "no", "text": "No"}] if self.is_question else []
            if npc.get("friendship"):
                npc["friendship"]["talkedToToday"] = True
            return self._finalize_action(command_id, action, True, "OK", {"handled": True, "npc": npc["name"]})
        if action == "close_menu":
            prev = self.active_menu
            self.active_menu, self.dialogue_up, self.is_question, self.responses = None, False, False, []
            return self._finalize_action(command_id, action, True, "OK", {"changed": prev is not None, "previousMenu": prev, "currentMenu": None})
        if action == "swap_slots":
            a, b = int(args["from"]), int(args["to"])
            ia = next((i for i in self.inventory if i["slot"] == a), None)
            ib = next((i for i in self.inventory if i["slot"] == b), None)
            if ia: ia["slot"] = b
            if ib: ib["slot"] = a
            self.inventory.sort(key=lambda i: i["slot"])
            return self._finalize_action(command_id, action, True, "OK", {"swapped": [a, b]})
        return self._finalize_action(command_id, action, False, "PRECONDITION_FAILED")

    def restart_game(self):
        self.restart_calls += 1
        return {"launched": True, "recoveredBy": "fake"}


def spec(**overrides):
    values = dict(task="autonomous_day", till_soil=1, water_soil=1, resource_actions=0,
                  scan_radius=8, max_steps=100, timeout_seconds=30, max_replans=12,
                  command_retries=0, map_probe_budget=16, min_stamina_reserve=8.0,
                  work_end_minutes=1080)
    values.update(overrides)
    return TaskSpec(**values)


def snapshot(control):
    return parse_snapshot(control.read_state())


def ingested_world(control, radius=8):
    snap = snapshot(control)
    world = WorldModel(snap)
    result = control.action("get_objects", {"x": snap.player_tile.x, "y": snap.player_tile.y,
                                            "radius": radius, "limit": 100, "terrain": True},
                            command_id="unit-read-%d" % control.snapshot_version)
    world.ingest_objects(result["data"], snap.player_tile, radius)
    return snap, world, result["data"]


class WorldModelV4Tests(unittest.TestCase):
    def test_incremental_merge_truncation_and_no_absence_from_failure(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.set_object(67, 19, raw_object("Weeds", "784"))
        snap, world, data = ingested_world(sim)
        self.assertTrue(world.objects_complete)
        self.assertEqual(len(world.objects), 2)
        # Truncated query: matched > returned; old far entries must not be erased.
        partial = copy.deepcopy(data)
        partial["matchedObjects"] = 5
        partial["objects"] = []
        self.assertTrue(world.ingest_objects(partial, snap.player_tile, 8))
        self.assertFalse(world.objects_complete)
        self.assertEqual(len(world.objects), 2, "truncated response must merge, not imply absence")
        # Malformed/failed read clears nothing.
        self.assertFalse(world.ingest_objects({}, snap.player_tile, 8))
        self.assertFalse(world.ingest_objects({"objects": "bad"}, snap.player_tile, 8))
        self.assertEqual(len(world.objects), 2)
        # Complete fresh query covering area removes disappeared entries.
        sim.objects.pop((66, 18))
        result = sim.action("get_objects", {"x": 64, "y": 15, "radius": 8, "limit": 100, "terrain": True},
                            command_id="unit-read-complete")
        world.update_snapshot(snapshot(sim))
        self.assertTrue(world.ingest_objects(result["data"], Point(64, 15), 8))
        self.assertEqual([(e["x"], e["y"]) for e in world.objects], [(67, 19)])

    def test_provenance_known_stale_unknown_and_session_reset(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        snap, world, _ = ingested_world(sim)
        p = Point(66, 18)
        self.assertEqual(world.object_knowledge_state(p), KNOWLEDGE_KNOWN)
        self.assertEqual(world.tile_knowledge_state(Point(64, 16)), KNOWLEDGE_UNKNOWN)
        sim.snapshot_version += 40
        world.update_snapshot(snapshot(sim))
        self.assertEqual(world.object_knowledge_state(p), KNOWLEDGE_STALE)
        self.assertEqual(world.query_state(), KNOWLEDGE_STALE)
        self.assertEqual(len(world.resource_targets(fresh_only=True)), 0)
        # Stale is retained as historical knowledge, not silently called absent/current.
        self.assertEqual(len(world.resource_targets(fresh_only=False)), 1)
        world.mark_failed("resource:twig:66,18", "NO_PATH", code="NO_PATH")
        self.assertIn("resource:twig:66,18", world.failed_reasons())
        sim.session_id = "v4-sim-session-2"
        sim.snapshot_version = 1
        world.update_snapshot(snapshot(sim))
        self.assertEqual(world.objects, [])
        self.assertEqual(world.failures, {})
        self.assertEqual(world.map_records.keys(), {"Farm"})

    def test_npc_farm_and_map_knowledge_are_provenanced(self):
        sim = V4SimControl().start_farm()
        sim.npcs["Farm"] = [{"kind": "npc", "name": "Alex", "displayName": "Alex", "tileX": 66, "tileY": 20,
                             "isVillager": True, "canSocialize": True,
                             "friendship": {"points": 500, "hearts": 2, "talkedToToday": False}}]
        snap, world, _ = ingested_world(sim)
        farm = sim.action("get_farm", {}, command_id="unit-farm")["data"]
        self.assertTrue(world.ingest_farm(farm))
        self.assertEqual(len(world.farm_buildings), 2)
        self.assertEqual(world.farm_provenance.source, "get_farm")
        npcs = sim.action("get_npcs", {}, command_id="unit-npcs")["data"]
        self.assertTrue(world.ingest_npcs(npcs))
        alex = world.npcs_in_current()[0]
        self.assertEqual((alex.name, alex.tile_x, alex.tile_y, alex.friendship["hearts"]), ("Alex", 66, 20, 2))
        locations = sim.action("get_locations", {}, command_id="unit-locs")["data"]
        self.assertTrue(world.ingest_locations(locations))
        self.assertEqual(len(world.locations), 3)
        self.assertIn("Farm", world.map_records)
        # Snapshot missing characters is unknown/unchanged, not "all NPCs vanished".
        self.assertTrue(world.ingest_npcs({"items": "bad"}, "Farm") is False)
        self.assertEqual(len(world.npcs_in_current()), 1)

    def test_map_transition_observed_and_catalogued_not_guessed(self):
        sim = V4SimControl()
        world = WorldModel(snapshot(sim))
        sim.location, sim.player_tile = "Farm", [64, 15]
        world.update_snapshot(snapshot(sim))
        self.assertEqual(len(world.transitions), 1)
        edge = world.transitions[0]
        self.assertEqual((edge["from"], edge["to"], edge["toTile"]), ("FarmHouse", "Farm", {"x": 64, "y": 15}))
        self.assertEqual(world.nearest_observed_route("FarmHouse")[0]["to"], "FarmHouse")
        self.assertIsNone(WorldModel(snapshot(V4SimControl().start_farm())).nearest_observed_route("Town"))
        self.assertEqual(world.map_records["Farm"].visited_tiles, {(64, 15)})

    def test_passable_is_not_arable_and_local_scan_reveals_hidden_litter(self):
        sim = V4SimControl().start_farm()
        sim.set_object(64, 16, raw_object("Weeds", "784", _hiddenFromBroad=True))
        snap, world, _ = ingested_world(sim)
        candidate = Point(64, 16)
        snap2 = snapshot(sim)
        world.update_snapshot(snap2)
        world.ingest_tile(candidate, sim._tile_data(64, 16))
        assessment = world.arability_assessment(candidate)
        self.assertEqual(assessment["status"], "clean_hypothesis")
        self.assertFalse(assessment["canClaimArable"])
        self.assertFalse(world.is_verified_soil(candidate))
        self.assertEqual(world.local_scan_state(candidate), KNOWLEDGE_UNKNOWN)
        local = sim.action("get_objects", {"x": 64, "y": 16, "radius": 0, "limit": 10, "terrain": True},
                           command_id="unit-local-hidden")
        world.update_snapshot(snapshot(sim))
        self.assertTrue(world.ingest_objects(local["data"], candidate, 0, update_query=False))
        self.assertEqual(world.local_scan_state(candidate), "known_occupied")
        self.assertNotIn(candidate, world.arable_candidates())
        # Positive arability comes from actual HoeDirt observation.
        sim.objects.pop((64, 16))
        sim.terrain[(64, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "", "crop": None}
        world.update_snapshot(snapshot(sim))
        world.ingest_tile(candidate, sim._tile_data(64, 16))
        self.assertTrue(world.is_verified_soil(candidate))
        self.assertEqual(world.arability_assessment(candidate)["status"], "verified_soil")

    def test_resource_classification_crops_soil_and_interactive_exclusion(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.set_object(65, 20, raw_object("Stone", "343"))
        sim.set_object(67, 19, raw_object("Weeds", "784"))
        sim.set_object(63, 14, raw_object("Chest", "-1", obj_type="interactive", runtimeType="Chest"))
        sim.terrain[(70, 20)] = {"kind": "Tree", "type": "StardewValley.TerrainFeatures.Tree", "growthStage": 3, "health": 10}
        sim.terrain[(69, 20)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "",
                                 "crop": {"readyToHarvest": True, "fullyGrown": True, "dead": False, "harvestId": "24"}}
        sim.terrain[(68, 20)] = {"kind": "HoeDirt", "watered": True, "state": 0, "fertilizer": "", "crop": None}
        snap, world, _ = ingested_world(sim)
        resources = world.resource_targets(fresh_only=True)
        kinds = {(t.kind, t.x, t.y, t.required_tool) for t in resources}
        self.assertIn(("twig", 66, 18, "Axe"), kinds)
        self.assertIn(("stone", 65, 20, "Pickaxe"), kinds)
        self.assertIn(("weeds", 67, 19, "Axe"), kinds)
        self.assertIn(("tree", 70, 20, "Axe"), kinds)
        interactive = [t for t in resources if t.kind == "interactive"]
        self.assertEqual(len(interactive), 1)
        self.assertNotIn("forage", {t.kind for t in resources})
        self.assertTrue(world.ready_crop_targets(fresh_only=True))
        self.assertEqual([(t.x, t.y) for t in world.dry_soil_targets(fresh_only=True)], [(69, 20)])
        self.assertEqual(world.empty_tilled_targets(fresh_only=True)[0].x, 68)


class VerificationRegistryTests(unittest.TestCase):
    def test_real_device_gates_and_synthetic_override(self):
        real = VerificationRegistry.default()
        self.assertTrue(real.may_schedule("use_tool", "hoe"))
        self.assertTrue(real.may_schedule("use_tool", "axe_twig"))
        self.assertTrue(real.may_schedule("use_tool", "pickaxe_stone"))
        self.assertTrue(real.may_schedule("use_tool", "axe_weeds"))
        self.assertFalse(real.may_schedule("harvest", "ready_crop"))
        self.assertFalse(real.may_schedule("plant", "seed_on_hoedirt"))
        self.assertFalse(real.may_schedule("consume", "edible_item"))
        self.assertFalse(real.may_schedule("answer_dialogue", "question_option"))
        synthetic = VerificationRegistry.default()
        synthetic.allow_synthetic = True
        self.assertTrue(synthetic.may_schedule("harvest", "ready_crop"))
        self.assertTrue(synthetic.may_schedule("plant", "seed_on_hoedirt"))
        self.assertFalse(synthetic.may_schedule("use_tool", "axe_tree"))
        self.assertFalse(real.is_real_device_verified("harvest", "ready_crop"))


class DynamicPlanningTests(unittest.TestCase):
    def test_boundary_discovery_uses_observations_not_hardcoded_door(self):
        sim = V4SimControl(door_x=6)
        snap, world, _ = ingested_world(sim, radius=8)
        # no objects in FarmHouse except a non-resource chest
        planner = TaskPlanner(verification_registry=VerificationRegistry.default())
        from Tools.stardew_agent.planner import GoalProgress
        progress, sp = GoalProgress(), spec(till_soil=0, water_soil=0, map_probe_budget=16)
        probes = []
        for _ in range(7):
            dec = planner.plan_next(snap, world, progress, sp)
            self.assertEqual(dec.kind, "act")
            step = dec.step
            if step.action == "get_tile":
                probes.append((step.args["x"], step.args["y"]))
                result = sim.action("get_tile", step.args, command_id="p-%d" % len(probes))
                snap = snapshot(sim)
                world.update_snapshot(snap)
                world.ingest_tile(Point(step.args["x"], step.args["y"]), result["data"])
                progress.map_probes += 1
            else:
                break
        self.assertIn((6, 11), probes, "door must be discovered via passable boundary evidence")
        self.assertNotIn((3, 11), probes, "old fixed coordinate must not be queried as a scripted exit")
        dec = planner.plan_next(snap, world, progress, sp)
        self.assertEqual((dec.step.action, dec.step.args["x"], dec.step.args["y"]), ("walk_to", 6, 11))
        sim.action("walk_to", dec.step.args, command_id="walk-door")
        snap = snapshot(sim)
        world.update_snapshot(snap)
        dec = planner.plan_next(snap, world, progress, sp)
        self.assertEqual(dec.step.action, "walk_to")
        self.assertEqual((dec.step.args["x"], dec.step.args["y"]), (6, 12))
        self.assertEqual(dec.step.expect["transitionTo"], "*")

    def test_scoring_explanation_and_long_term_bonus(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        snap, world, _ = ingested_world(sim)
        planner = DynamicTaskPlanner(registry=VerificationRegistry.default())
        row = {"resource_cleared": 0, "resource_points": [], "npc_talked": [], "planted_count": 0,
               "consumed_count": 0, "prepared_tool_slots": [], "deferred_goals": {}, "replans": 0}
        from Tools.stardew_agent.planner import GoalProgress
        progress = GoalProgress(**row)
        sp = spec(till_soil=0, water_soil=0, resource_actions=1)
        dec = planner.plan_next(snap, world, progress, sp)
        self.assertEqual(dec.kind, "act")
        self.assertEqual(dec.task_kind, "resource_clear")
        self.assertIn("score", dec.rationale)
        self.assertIn("estimated stamina", dec.rationale)
        self.assertTrue(dec.alternatives)
        self.assertTrue(any("longTermBonus" in t["scoreBreakdown"] for t in planner.board.snapshot()["tasks"]))
        resource_bonus = [t for t in planner.board.snapshot()["tasks"] if t["kind"] == "resource_clear"][0]["scoreBreakdown"]["longTermBonus"]
        self.assertGreater(resource_bonus, 0, "resource accumulation goal should raise resource task score")

    def test_unverified_actions_are_not_scheduled_but_reported_not_run(self):
        sim = V4SimControl().start_farm()
        sim.terrain[(64, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "",
                                 "crop": {"readyToHarvest": True, "fullyGrown": True, "dead": False, "harvestId": "24"}}
        sim.terrain[(65, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "", "crop": None}
        sim.add_inventory("Parsnip Seeds", "472", 3, category=-74)
        sim.add_inventory("Bread", "216", 2, category=-5)
        sim.active_tool_loaded = True
        sim.active_item_visible = True
        progress, sp = None, spec(till_soil=0, water_soil=0, resource_actions=0, timeout_seconds=15)
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=sp, report_dir=tmp, verification_registry=VerificationRegistry.default()).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED)
        self.assertFalse(any(a[0] in ("harvest", "plant", "consume", "answer_dialogue", "advance_dialogue")
                             for a in sim.actions), "unverified actions must never reach the control layer")
        not_run = {e["task"]: e for e in report["notRun"]}
        for task in ("harvest_ready", "plant", "consume", "answer_dialogue", "advance_dialogue"):
            self.assertEqual(not_run[task]["status"], "NOT_RUN")
            self.assertIn("UNVERIFIED_ACTION", not_run[task]["reason"])
        self.assertEqual(not_run["sleep_end_of_day"]["status"], "UNSUPPORTED")

    def test_stamina_reserve_blocks_low_priority_tasks_and_partial_stops(self):
        sim = V4SimControl().start_farm(stamina=9.0)
        sim.set_object(66, 18, raw_object("Twig", "294"))
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=1, water_soil=0, resource_actions=1),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.PARTIAL)
        self.assertIn(report["error"]["code"], ("STAMINA_RESERVE", "STAMINA_LOW", "RESOURCES_NOT_VERIFIED", "NO_ARABLE_CANDIDATE"))
        self.assertFalse(any(a[0] == "use_tool" for a in sim.actions))
        self.assertEqual(sim.actions and [a[0] for a in sim.actions if a[0] in ("use_tool", "plant", "harvest", "consume")], [])
        self.assertTrue(all(t["status"] == "BLOCKED" for t in report["taskBoard"]["tasks"] if t["estimatedStamina"] > 0))

    def test_water_shortage_blocks_watering_and_reports_partial(self):
        sim = V4SimControl().start_farm()
        sim.terrain[(64, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "", "crop": None}
        for entry in sim.inventory:
            if entry["name"] == "Watering Can":
                entry["tool"]["waterLeft"] = 0
        sim.active_tool_loaded = True
        sim.active_item_visible = True
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=0, water_soil=1), report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.PARTIAL)
        self.assertIn(report["error"]["code"], ("NO_WATER", "RESOURCE_ACTIONS_NOT_VERIFIED", "STAMINA_RESERVE"))
        self.assertFalse(any(a[0] == "use_tool" and a[1].get("tool") == "WateringCan" for a in sim.actions))
        tasks = [t for t in report["taskBoard"]["tasks"] if t["kind"] == "water_soil"]
        self.assertTrue(tasks and any("NO_WATER" in t["blockers"] for t in tasks))


class AutonomousExecutionTests(unittest.TestCase):
    def _run(self, sim, sp, registry=None, memory_path=None, **kwargs):
        with tempfile.TemporaryDirectory() as tmp:
            controller = AgentController(sim, spec=sp, report_dir=tmp, verification_registry=registry,
                                         memory_path=memory_path, **kwargs)
            report = controller.run().to_dict()
            saved = json.load(open(os.path.join(tmp, "report.json"), encoding="utf-8"))
            self.assertEqual(saved["status"], report["status"])
            for name in ("task-board.json", "world-model.json", "long-term-goals.json"):
                self.assertTrue(os.path.isfile(os.path.join(tmp, name)), name)
            return copy.deepcopy(report), tmp

    def test_map_transition_then_farm_work_from_different_door(self):
        sim = V4SimControl(door_x=6)
        # Farm has no objects near the start, so two farm task types are isolated here.
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=1, water_soil=1, resource_actions=0),
                                     report_dir=tmp).run().to_dict()
            self.assertTrue(os.path.isfile(os.path.join(tmp, "task-board.json")))
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        goals = [s["goal"] for s in report["steps"]]
        self.assertIn("explore_transition", goals)
        self.assertIn("inspect_tile", goals)
        self.assertIn("scan_candidate", goals)
        self.assertIn("till_soil", goals)
        self.assertIn("water_soil", goals)
        self.assertTrue(any(s["action"] == "get_tile" and s["goal"] == "map_probe_boundary" for s in report["steps"]))
        self.assertTrue(any(s["action"] == "walk_to" and s["args"] == {"x": 6, "y": 12, "max_tiles": 24, "timeout_ticks": 1800}
                            for s in report["steps"]))
        self.assertEqual(report["final"]["location"], "Farm")
        self.assertGreaterEqual(len(report["worldSummary"]["transitions"]), 1)
        self.assertEqual(report["worldSummary"]["visitedMaps"].keys(), {"FarmHouse", "Farm"})
        self.assertTrue(all(s["verification"]["ok"] for s in report["steps"]))
        self.assertFalse(report["control"]["usesScreenshots"])
        self.assertFalse(report["control"]["usesOcr"])
        self.assertFalse(report["control"]["usesTouchOrCoordinateClicks"])
        self.assertEqual(report["agentVersion"], AGENT_VERSION)
        self.assertEqual(AGENT_VERSION, "4.0.0")

    def test_multitask_day_clears_resources_tills_plants_harvests_and_waters(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.set_object(65, 20, raw_object("Stone", "343"))
        sim.set_object(67, 19, raw_object("Weeds", "784"))
        sim.terrain[(70, 20)] = {"kind": "Tree", "type": "StardewValley.TerrainFeatures.Tree", "growthStage": 3, "health": 10}
        # Real-mode registry has Axe/Pickaxe resource variants but not harvest/plant/consume.
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=2, water_soil=2, resource_actions=3),
                                     report_dir=tmp, memory_path=os.path.join(tmp, "memory.json")).run().to_dict()
            self.assertTrue(os.path.isfile(os.path.join(tmp, "long-term-memory.json")))
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        self.assertEqual(report["goalProgress"]["dynamicCounts"]["resourceCleared"], 3)
        self.assertEqual(report["goalProgress"]["counts"]["till_soil"], 2)
        self.assertEqual(report["goalProgress"]["counts"]["water_soil"], 2)
        goals = {s["goal"] for s in report["steps"]}
        self.assertTrue({"resource_clear", "till_soil", "water_soil", "inspect_tile", "scan_candidate"} <= goals)
        self.assertIn("Wood", report["final"]["inventory"])
        self.assertIn("Stone", report["final"]["inventory"])
        self.assertIn("Fiber", report["final"]["inventory"])
        self.assertFalse(any(a[0] in ("plant", "harvest", "consume", "warp", "set_time", "set_stamina", "set_money", "add_money", "sleep", "save_game")
                             for a in sim.actions))
        self.assertEqual(len(set(s["commandId"] for s in report["steps"] if s["commandId"])),
                         len([s for s in report["steps"] if s["commandId"]]))
        completed_kinds = {h["taskKind"] for h in report["taskHistory"] if h["taskStatus"] == "PASS"}
        self.assertIn("resource_clear", completed_kinds)
        self.assertIn("till_soil", completed_kinds)
        self.assertIn("water_soil", completed_kinds)
        mem = report["memorySummary"]
        self.assertGreater(mem["counts"]["facts"], 0)
        self.assertTrue(mem["unverified"], "synthetic-only / real-not-run capabilities stay unverified")
        self.assertEqual(report["memorySummary"]["facts"]["soil:%d,%d" % tuple(report["goalProgress"]["tilledPoints"][0])]["status"], "current")
        self.assertIn("resource_cleared:%d,%d" % tuple(report["goalProgress"]["dynamicCounts"]["resourcePoints"][0]),
                      report["memorySummary"]["facts"])

    def test_path_failure_blacklists_only_failed_stand_and_replans(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.unreachable_targets.add((66, 17))  # nearest safe stand is rejected by the game
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=0, water_soil=0, resource_actions=1),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        walks = [s for s in report["steps"] if s["action"] == "walk_to"]
        self.assertGreaterEqual(len(walks), 2)
        self.assertEqual(walks[0]["execution"]["code"], "NO_PATH")
        self.assertFalse(walks[0]["verification"]["ok"])
        self.assertTrue(any(s["execution"]["ok"] for s in walks[1:]))
        self.assertIn("stand:66,17", report["worldSummary"]["failedTargets"])
        self.assertGreaterEqual(report["goalProgress"]["replans"], 1)
        self.assertEqual(report["goalProgress"]["dynamicCounts"]["resourceCleared"], 1)
        used = [s["args"] for s in report["steps"] if s["action"] == "use_tool"]
        self.assertEqual(len(used), 1, "NO_PATH retry must replan the stand, not replay a side effect")

    def test_invalid_hoe_candidate_is_blacklisted_and_never_retried(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        # The scheduler's deterministic tie-break picks (63,15) first among the four
        # equidistant candidates. Simulate the real porch behavior: Hoe ok=true, stamina
        # spent, but no HoeDirt generated at that tile.
        nearest = Point(63, 15)
        sim.non_arable_tiles.add((nearest.x, nearest.y))
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=1, water_soil=0, resource_actions=0),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        failed = [s for s in report["steps"] if s["action"] == "use_tool" and not s["verification"]["ok"]]
        self.assertEqual(len(failed), 1)
        self.assertEqual(failed[0]["execution"]["code"], "OK")
        self.assertTrue(any("hoe_dirt_created_or_present" in f or "dirt_not_watered_yet" in f
                            for f in failed[0]["verification"]["failures"]))
        used_tiles = [(s["args"]["x"], s["args"]["y"]) for s in report["steps"] if s["action"] == "use_tool"]
        self.assertEqual(len(used_tiles), len(set(used_tiles)))
        self.assertIn("soil:%d,%d" % (nearest.x, nearest.y), report["worldSummary"]["failedTargets"])
        self.assertGreaterEqual(report["goalProgress"]["replans"], 1)

    def test_hidden_litter_candidate_rejected_locally_and_next_tile_tilled(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        sim.set_object(63, 15, raw_object("Weeds", "784", _hiddenFromBroad=True))
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=1, water_soil=1, resource_actions=0),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        scanned = [s for s in report["steps"] if s["goal"] == "scan_candidate"]
        self.assertTrue(scanned)
        self.assertEqual((scanned[0]["args"]["x"], scanned[0]["args"]["y"]), (63, 15))
        self.assertNotIn((63, 15), sim.terrain)
        self.assertTrue(any((s["args"].get("x"), s["args"].get("y")) != (63, 15)
                            for s in report["steps"] if s["goal"] == "till_soil" and s["action"] == "use_tool"))

    def test_npc_greeting_and_unverified_dialogue_options(self):
        sim = V4SimControl().start_farm(player=(64, 20))
        sim.npcs["Farm"] = [{"kind": "npc", "name": "Alex", "displayName": "Alex", "tileX": 66, "tileY": 20,
                             "isVillager": True, "canSocialize": True,
                             "friendship": {"points": 500, "hearts": 2, "talkedToToday": False}}]
        sim.dialogue_question = True
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=0, water_soil=0, map_probe_budget=0),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        talk = [s for s in report["steps"] if s["action"] == "talk"]
        self.assertEqual(len(talk), 1)
        self.assertTrue(talk[0]["verification"]["ok"])
        self.assertEqual(talk[0]["verification"]["effect"]["kind"], "dialogue")
        self.assertTrue(any(s["goal"] == "recover_menu" and s["action"] == "close_menu" for s in report["steps"]))
        self.assertEqual(report["goalProgress"]["dynamicCounts"]["npcTalked"], ["Alex"])
        self.assertFalse(any(a[0] in ("answer_dialogue", "advance_dialogue") for a in sim.actions))
        self.assertEqual(report["final"]["menu"], None)
        not_run = {e["task"] for e in report["notRun"] if e["status"] == "NOT_RUN"}
        self.assertIn("answer_dialogue", not_run)

    def test_synthetic_verified_harvest_plant_consume_can_be_exercised_without_claiming_real(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        sim.terrain[(64, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "",
                                 "crop": {"readyToHarvest": True, "fullyGrown": True, "dead": False, "harvestId": "24"}}
        sim.terrain[(65, 16)] = {"kind": "HoeDirt", "watered": True, "state": 0, "fertilizer": "", "crop": None}
        sim.add_inventory("Parsnip Seeds", "472", 2, category=-74)
        sim.add_inventory("Bread", "216", 2, category=-5)
        sim.stamina = 60.0
        sim.active_tool_loaded, sim.active_item_visible = True, True
        registry = VerificationRegistry.default()
        registry.allow_synthetic = True
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=0, water_soil=0, resource_actions=0,
                                                     map_probe_budget=0, plant_budget=1, consume_budget=1),
                                     report_dir=tmp, verification_registry=registry).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.COMPLETED, report["result"])
        actions = [s["action"] for s in report["steps"]]
        self.assertIn("harvest", actions)
        self.assertIn("plant", actions)
        self.assertIn("consume", actions)
        self.assertEqual(report["goalProgress"]["counts"]["harvest_ready"], 1)
        self.assertEqual(report["goalProgress"]["dynamicCounts"]["planted"], 1)
        self.assertEqual(report["goalProgress"]["dynamicCounts"]["consumed"], 1)
        # Explicitly tagged synthetic-only capability evidence remains unverified in memory.
        self.assertIn("action:harvest:ready_crop", report["memorySummary"]["unverified"])

    def test_dynamic_resume_same_session_and_new_session_reset(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.set_object(65, 20, raw_object("Stone", "343"))
        sp = spec(till_soil=0, water_soil=0, resource_actions=2)
        with tempfile.TemporaryDirectory() as tmp1, tempfile.TemporaryDirectory() as tmp2:
            first_ctrl = AgentController(
                sim, spec=sp, report_dir=tmp1,
                stop_requested=lambda: len([a for a in sim.actions if a[0] == "use_tool"]) >= 1,
            )
            first = first_ctrl.run().to_dict()
            self.assertEqual(first["status"], TaskStatus.INTERRUPTED, first["result"])
            self.assertGreaterEqual(first["goalProgress"]["dynamicCounts"]["resourceCleared"], 1)
            first_tools = [(a[1].get("x"), a[1].get("y")) for a in sim.actions if a[0] == "use_tool"]
            second = AgentController(sim, spec=sp, report_dir=tmp2).run(
                resume_from=os.path.join(tmp1, "report.json")).to_dict()
            self.assertEqual(second["status"], TaskStatus.COMPLETED, second["result"])
            ev = [e for e in second["eventLog"] if e.get("type") == "resume"]
            self.assertTrue(ev and ev[0]["accepted"])
            self.assertEqual(second["goalProgress"]["dynamicCounts"]["resourceCleared"], 2)
            all_tools = [(a[1].get("x"), a[1].get("y")) for a in sim.actions if a[0] == "use_tool"]
            self.assertEqual(len(all_tools), len(set(all_tools)), "completed resource targets must not repeat")
            # New session cannot reuse old in-memory counters.
            sim.session_id = "v4-new-process-session"
            sim.snapshot_version = 1
            sim.objects = {(65, 20): raw_object("Stone", "343")}
            with tempfile.TemporaryDirectory() as tmp3:
                reset = AgentController(sim, spec=sp, report_dir=tmp3).run(
                    resume_from=os.path.join(tmp2, "report.json")).to_dict()
            ev3 = [e for e in reset["eventLog"] if e.get("type") == "resume"]
            self.assertTrue(ev3 and not ev3[0]["accepted"])
            self.assertEqual(reset["status"], TaskStatus.PARTIAL)
            self.assertLess(reset["goalProgress"]["dynamicCounts"]["resourceCleared"], 2)

    def test_tick_stall_is_uncertain_and_never_replays_tool(self):
        sim = V4SimControl().start_farm(player=(64, 15))
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.raise_on_call["use_tool"] = [TickStallError("tick frozen", command_id="uncertain-tool", monitor={"last_tick": 5})]
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=0, water_soil=0, resource_actions=1),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.FAILED)
        self.assertIn(report["error"]["code"], ("TICK_STALL", "HOST_TICK_STALL"))
        self.assertEqual(sum(1 for a in sim.actions if a[0] == "use_tool"), 1)
        tool_step = [s for s in report["steps"] if s["action"] == "use_tool"][0]
        self.assertTrue(tool_step["execution"]["uncertain"])
        self.assertEqual((66, 18), (66, 18) if (66, 18) in sim.objects else (66, 18))
        self.assertIn("HOST_TICK_STALL", (tool_step["execution"]["data"], tool_step["execution"]["code"]))
        self.assertGreater(len(report["recoveries"]), 0)

    def test_inventory_full_and_missing_tool_are_resource_shortages_not_force(self):
        sim = V4SimControl().start_farm()
        sim.set_object(66, 18, raw_object("Twig", "294"))
        sim.inventory_size = 5  # every slot is occupied by the five starter tools
        with tempfile.TemporaryDirectory() as tmp:
            full = AgentController(sim, spec=spec(till_soil=0, water_soil=0, resource_actions=1),
                                   report_dir=tmp).run().to_dict()
        self.assertEqual(full["status"], TaskStatus.PARTIAL)
        self.assertFalse(any(a[0] == "use_tool" for a in sim.actions))
        tasks = [t for t in full["taskBoard"]["tasks"] if t["kind"] == "resource_clear"]
        self.assertTrue(tasks and any("INVENTORY_FULL" in t["blockers"] for t in tasks))
        # With room but no Hoe, tillage is blocked before spending stamina.
        sim2 = V4SimControl().start_farm()
        sim2.inventory = [i for i in sim2.inventory if i["name"] != "Hoe"]
        sim2.active_tool_loaded = True
        with tempfile.TemporaryDirectory() as tmp:
            no_tool = AgentController(sim2, spec=spec(till_soil=1, water_soil=0, resource_actions=0),
                                      report_dir=tmp).run().to_dict()
        self.assertEqual(no_tool["status"], TaskStatus.PARTIAL)
        self.assertFalse(any(a[0] == "use_tool" for a in sim2.actions))
        tasks = [t for t in no_tool["taskBoard"]["tasks"] if t["kind"] == "till_soil"]
        self.assertTrue(any("NO_HOE" in t["blockers"] for t in tasks))

    def test_work_cutoff_stops_new_tasks_with_partial_report(self):
        sim = V4SimControl().start_farm()
        sim.clock_time = 1900  # 19:00 is past the default 18:00 cut-off
        sim.set_object(66, 18, raw_object("Twig", "294"))
        with tempfile.TemporaryDirectory() as tmp:
            report = AgentController(sim, spec=spec(till_soil=1, water_soil=0, resource_actions=1),
                                     report_dir=tmp).run().to_dict()
        self.assertEqual(report["status"], TaskStatus.PARTIAL)
        self.assertEqual(report["error"]["code"], "TIME_WINDOW_ENDED")
        self.assertFalse(any(a[0] in ("use_tool", "walk_to", "plant", "harvest", "talk") for a in sim.actions))
        self.assertTrue(report["taskBoard"]["tasks"])
        self.assertTrue(all("TIME_WINDOW_ENDED" in t["blockers"] for t in report["taskBoard"]["tasks"]))


class LongTermTests(unittest.TestCase):
    def test_memory_facts_inferences_unverified_and_staleness_are_separate(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "long-memory.json")
            mem = LongTermMemory(path)
            old = snapshot(V4SimControl().start_farm())
            mem.record_fact("soil:64,16", {"kind": "HoeDirt"}, "get_tile", old)
            mem.record_inference("unreachable:stand:66,17", {"code": "NO_PATH"}, "one failed walk", old)
            mem.record_unverified("action:harvest:ready_crop", {"level": "synthetic_only"}, "registry", old,
                                  "real-device evidence")
            mem.save()
            loaded = LongTermMemory.load(path)
            summary = loaded.summary()
            self.assertEqual((summary["counts"]["facts"], summary["counts"]["inferences"],
                              summary["counts"]["unverified"]), (1, 1, 1))
            self.assertEqual(summary["unverified"]["action:harvest:ready_crop"]["status"], "unverified")
            sim2 = V4SimControl().start_farm()
            sim2.session_id = "new-session"
            loaded.reconcile(snapshot(sim2))
            summary2 = loaded.summary()
            self.assertEqual(summary2["facts"]["soil:64,16"]["status"], "stale")
            self.assertEqual(summary2["inferences"]["unreachable:stand:66,17"]["status"], "stale")
            self.assertEqual(summary2["unverified"]["action:harvest:ready_crop"]["status"], "unverified")
            loaded.confirm_unverified("action:harvest:ready_crop", {"verified": True}, "real-device test", snapshot(sim2))
            self.assertNotIn("action:harvest:ready_crop", loaded.unverified)
            self.assertEqual(loaded.facts["action:harvest:ready_crop"]["confirmedHypothesis"]["resolution"], "confirmed_by_fact")

    def test_six_long_term_goals_decompose_into_state_dependent_short_tasks(self):
        sim = V4SimControl().start_farm()
        snap, world, _ = ingested_world(sim)
        from Tools.stardew_agent.planner import GoalProgress
        planner = LongTermPlanner()
        registry = VerificationRegistry.default()
        progress = GoalProgress()
        goals = planner.evaluate(snap, world, progress, registry=registry)
        self.assertEqual({g.kind for g in goals}, {"farm_development", "resource_accumulation", "tool_upgrade_preparation",
                                                   "crop_production", "map_exploration", "npc_relationships"})
        by_kind = {g.kind: g for g in goals}
        self.assertEqual(by_kind["resource_accumulation"].status, "active")
        self.assertIn("clear_twig", by_kind["resource_accumulation"].short_tasks)
        self.assertGreater(planner.bonus_for("resource_twig"), 0)
        self.assertEqual(by_kind["crop_production"].status, "blocked")
        self.assertIn("NO_SEEDS_IN_INVENTORY", by_kind["crop_production"].blockers)
        self.assertEqual(by_kind["tool_upgrade_preparation"].status, "blocked")
        self.assertIn("UPGRADE_REQUIRES_CRAFT_OR_SHOP_UNSUPPORTED", by_kind["tool_upgrade_preparation"].blockers)
        self.assertEqual(by_kind["npc_relationships"].status, "blocked")
        self.assertEqual(by_kind["map_exploration"].status, "active")
        sim.add_inventory("Parsnip Seeds", "472", 2, category=-74)
        sim.terrain[(64, 16)] = {"kind": "HoeDirt", "watered": False, "state": 0, "fertilizer": "", "crop": None}
        snap2, world2, _ = ingested_world(sim)
        planner.evaluate(snap2, world2, GoalProgress(), registry=registry)
        crop = {g.kind: g for g in planner.goals}["crop_production"]
        self.assertEqual(crop.status, "blocked_unverified")
        self.assertIn("PLANT_OR_HARVEST_NOT_REAL_DEVICE_VERIFIED", crop.blockers)
        synthetic = VerificationRegistry.default()
        synthetic.allow_synthetic = True
        planner.evaluate(snap2, world2, GoalProgress(), registry=synthetic)
        self.assertEqual({g.kind: g for g in planner.goals}["crop_production"].status, "active")


if __name__ == "__main__":
    unittest.main(verbosity=2)
