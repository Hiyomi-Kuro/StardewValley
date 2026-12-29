"""Typed, defensive view of the real schema-2 game snapshot and capability catalogue."""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional, Tuple

EXPECTED_PROTOCOL = "mumu-automation/2"
EXPECTED_SCHEMA = 2


class StateParseError(ValueError):
    """The supplied JSON cannot be treated as a mumu-automation/2 state snapshot."""


def _dict(value):
    return value if isinstance(value, dict) else {}


def _list(value):
    return value if isinstance(value, list) else []


def _str(value, default=""):
    return value if isinstance(value, str) else default


def _int(value, default=None):
    if isinstance(value, bool):
        return default
    if isinstance(value, int):
        return value
    return default


def _float(value, default=None):
    if isinstance(value, bool):
        return default
    if isinstance(value, (int, float)):
        return float(value)
    return default


def _bool(value, default=False):
    return value if isinstance(value, bool) else default


@dataclass(frozen=True)
class Point:
    x: int
    y: int

    def distance_to(self, other: "Point") -> int:
        return abs(self.x - other.x) + abs(self.y - other.y)

    def chebyshev_to(self, other: "Point") -> int:
        return max(abs(self.x - other.x), abs(self.y - other.y))

    def adjacent_orthogonal(self, other: "Point") -> bool:
        return abs(self.x - other.x) + abs(self.y - other.y) == 1

    def to_dict(self):
        return {"x": self.x, "y": self.y}


@dataclass
class InventoryItem:
    slot: int
    item_id: str = ""
    qualified_item_id: str = ""
    name: str = ""
    display_name: str = ""
    stack: int = 0
    quality: int = 0
    category: Optional[int] = None
    item_type: str = ""
    is_tool: bool = False
    tool: Dict[str, Any] = field(default_factory=dict)
    raw: Dict[str, Any] = field(default_factory=dict)

    @property
    def label(self) -> str:
        return self.display_name or self.name or self.qualified_item_id or self.item_id or "unknown"

    @property
    def is_seed(self) -> bool:
        return self.category == -74

    @classmethod
    def from_raw(cls, raw, fallback_slot=0):
        raw = _dict(raw)
        return cls(
            slot=_int(raw.get("slot"), fallback_slot),
            item_id=_str(raw.get("itemId")),
            qualified_item_id=_str(raw.get("qualifiedItemId")),
            name=_str(raw.get("name")),
            display_name=_str(raw.get("displayName")),
            stack=_int(raw.get("stack"), 0),
            quality=_int(raw.get("quality"), 0),
            category=_int(raw.get("category")),
            item_type=_str(raw.get("type")),
            is_tool=_bool(raw.get("isTool")),
            tool=dict(_dict(raw.get("tool"))),
            raw=dict(raw),
        )

    def matches(self, name: str) -> bool:
        wanted = name.strip().lower()
        return wanted in {
            self.name.lower(),
            self.display_name.lower(),
            self.item_id.lower(),
            self.qualified_item_id.lower(),
            self.item_type.lower(),
        }

    def summary(self):
        return {
            "slot": self.slot,
            "name": self.name,
            "displayName": self.display_name,
            "itemId": self.item_id,
            "qualifiedItemId": self.qualified_item_id,
            "stack": self.stack,
            "type": self.item_type,
            "isTool": self.is_tool,
        }


@dataclass
class PlayerState:
    present: bool = False
    tile_x: Optional[int] = None
    tile_y: Optional[int] = None
    x: Optional[float] = None
    y: Optional[float] = None
    facing: Optional[int] = None
    money: Optional[int] = None
    health: Optional[int] = None
    max_health: Optional[int] = None
    stamina: Optional[float] = None
    max_stamina: Optional[float] = None
    can_move: bool = False
    using_tool: bool = False
    is_eating: bool = False
    exhausted: bool = False
    is_in_bed: bool = False
    active_slot: Optional[int] = None
    active_item: Optional[InventoryItem] = None
    inventory: List[InventoryItem] = field(default_factory=list)
    inventory_size: Optional[int] = None
    inventory_available: bool = False
    skills: Dict[str, int] = field(default_factory=dict)

    @property
    def tile(self) -> Optional[Point]:
        if self.tile_x is None or self.tile_y is None:
            return None
        return Point(self.tile_x, self.tile_y)

    def item_counts(self) -> Dict[str, int]:
        counts = {}
        for item in self.inventory:
            key = item.name or item.item_id
            counts[key] = counts.get(key, 0) + max(0, item.stack)
        return counts

    def toolbar_items(self) -> List[InventoryItem]:
        return [i for i in self.inventory if 0 <= i.slot <= 11]

    @property
    def capacity(self) -> Optional[int]:
        return self.inventory_size

    @property
    def free_slots(self) -> Optional[int]:
        """Remaining inventory slots, or None when the snapshot did not expose capacity."""
        if not self.inventory_available or self.inventory_size is None:
            return None
        occupied = len({i.slot for i in self.inventory if i.stack > 0 and 0 <= i.slot < self.inventory_size})
        return max(0, self.inventory_size - occupied)

    def seed_items(self) -> List[InventoryItem]:
        return [i for i in self.inventory if i.is_seed and i.stack > 0]

    def seed_count(self) -> int:
        return sum(max(0, i.stack) for i in self.seed_items())

    def find_item(self, name: str) -> Optional[InventoryItem]:
        wanted = name.strip().lower()
        for entry in self.inventory:
            if wanted in {
                entry.name.lower(), entry.display_name.lower(), entry.item_id.lower(),
                entry.qualified_item_id.lower(),
            }:
                return entry
        return None

    def find_tool_slot(self, tool_name: str) -> Optional[int]:
        aliases = {
            "wateringcan": {"wateringcan", "watering can", "can", "watering_can"},
            "hoe": {"hoe"},
            "axe": {"axe"},
            "pickaxe": {"pickaxe"},
            "scythe": {"scythe"},
        }
        wanted = tool_name.strip().lower()
        names = aliases.get(wanted.replace(" ", "").replace("_", ""), {wanted})
        for item in sorted(self.toolbar_items(), key=lambda i: i.slot):
            if not item.is_tool:
                continue
            candidates = {item.name.lower(), item.display_name.lower(), item.item_id.lower(), item.item_type.lower()}
            if candidates & names or wanted in candidates:
                return item.slot
        return None

    def has_tool(self, tool_name: str) -> bool:
        return self.find_tool_slot(tool_name) is not None

    def count_item(self, name: str) -> int:
        wanted = name.strip().lower()
        total = 0
        for item in self.inventory:
            if wanted in {item.name.lower(), item.display_name.lower(), item.item_id.lower(), item.qualified_item_id.lower()}:
                total += max(0, item.stack)
        return total

    def summary(self):
        active = self.active_item.summary() if self.active_item else None
        return {
            "present": self.present,
            "tileX": self.tile_x,
            "tileY": self.tile_y,
            "facing": self.facing,
            "money": self.money,
            "health": self.health,
            "maxHealth": self.max_health,
            "stamina": self.stamina,
            "maxStamina": self.max_stamina,
            "canMove": self.can_move,
            "usingTool": self.using_tool,
            "isEating": self.is_eating,
            "exhausted": self.exhausted,
            "activeSlot": self.active_slot,
            "activeItem": active,
            "inventory": [item.summary() for item in self.inventory],
        }


@dataclass
class GameSnapshot:
    raw: Dict[str, Any]
    schema: int
    protocol: str
    snapshot_version: Optional[int]
    session_id: str
    tick: Optional[int]
    updated_at: str
    bound: bool
    core_ready: bool
    missing: Tuple[str, ...]
    feature_missing: Tuple[str, ...]
    health: Dict[str, Any]
    game_mode: Optional[int]
    mode_name: str
    has_loaded_game: bool
    is_time_paused: bool
    is_saving: bool
    new_day: bool
    active_menu: Optional[str]
    active_menu_detail: Dict[str, Any]
    in_event: bool
    dialogue_up: bool
    is_question: bool
    location_present: bool
    location: Optional[str]
    location_type: Optional[str]
    is_farm: bool
    is_greenhouse: bool
    year: Optional[int]
    season: Optional[int]
    season_name: str
    day_of_month: Optional[int]
    time_of_day: Optional[int]
    clock: str
    weather: Optional[str]
    map_width: Optional[int]
    map_height: Optional[int]
    farm_buildings: Optional[int]
    farm_animals: Optional[int]
    player: PlayerState
    characters: List[Dict[str, Any]]
    quests: List[Dict[str, Any]]
    load_errors: Dict[str, int]

    @property
    def player_tile(self) -> Optional[Point]:
        return self.player.tile if self.player.present else None

    @property
    def is_world_ready(self) -> bool:
        return bool(
            self.bound
            and self.core_ready
            and self.game_mode == 3
            and self.has_loaded_game
            and self.location_present
            and bool(self.location)
            and self.player.present
            and self.player.tile_x is not None
            and self.player.tile_y is not None
        )

    @property
    def is_playable(self) -> bool:
        return bool(
            self.is_world_ready
            and not self.active_menu
            and not self.dialogue_up
            and not self.in_event
            and not self.is_saving
            and not self.new_day
        )

    @property
    def on_farm(self) -> bool:
        return self.location == "Farm" and self.location_type in (None, "", "StardewValley.Farm")

    @property
    def clock_minutes(self) -> Optional[int]:
        """In-game time as minutes after midnight (e.g. 06:10 -> 370)."""
        value = self.time_of_day
        if isinstance(value, int) and not isinstance(value, bool):
            return value // 100 * 60 + value % 100
        text = (self.clock or "").strip()
        if ":" in text:
            try:
                hour, minute = text.split(":", 1)
                return int(hour) * 60 + int(minute)
            except (TypeError, ValueError):
                return None
        return None

    def blocking_reason(self) -> Optional[str]:
        if not self.bound:
            return "bridge_not_bound"
        if not self.core_ready:
            return "bridge_incomplete"
        if self.game_mode != 3 or not self.has_loaded_game or not self.location_present or not self.player.present:
            return "not_in_world:%s" % (self.mode_name or self.game_mode)
        if self.is_saving:
            return "saving"
        if self.new_day:
            return "new_day_transition"
        if self.in_event:
            return "event_active"
        if self.active_menu:
            return "menu_active:%s" % self.active_menu
        if self.dialogue_up:
            return "dialogue_active"
        if self.player.using_tool:
            return "player_using_tool"
        if self.player.is_eating:
            return "player_eating"
        return None

    def summary(self):
        return {
            "schema": self.schema,
            "protocol": self.protocol,
            "snapshotVersion": self.snapshot_version,
            "sessionId": self.session_id,
            "tick": self.tick,
            "updatedAt": self.updated_at,
            "bound": self.bound,
            "coreReady": self.core_ready,
            "missing": list(self.missing),
            "featureMissing": list(self.feature_missing),
            "health": self.health,
            "game": {
                "mode": self.game_mode,
                "modeName": self.mode_name,
                "hasLoadedGame": self.has_loaded_game,
                "isTimePaused": self.is_time_paused,
                "isSaving": self.is_saving,
                "newDay": self.new_day,
                "inEvent": self.in_event,
                "dialogueUp": self.dialogue_up,
                "isQuestion": self.is_question,
                "activeMenu": self.active_menu,
                "activeMenuDetail": self.active_menu_detail,
            },
            "world": {
                "locationPresent": self.location_present,
                "location": self.location,
                "locationType": self.location_type,
                "isFarm": self.is_farm,
                "isGreenhouse": self.is_greenhouse,
                "year": self.year,
                "season": self.season,
                "seasonName": self.season_name,
                "dayOfMonth": self.day_of_month,
                "timeOfDay": self.time_of_day,
                "clock": self.clock,
                "weather": self.weather,
                "map": {"width": self.map_width, "height": self.map_height},
                "farm": {"buildings": self.farm_buildings, "animalsOnFarm": self.farm_animals},
            },
            "player": self.player.summary(),
            "characterCount": len(self.characters),
            "quests": self.quests,
        }


def parse_snapshot(raw: Dict[str, Any]) -> GameSnapshot:
    if not isinstance(raw, dict):
        raise StateParseError("state snapshot must be a JSON object")
    if raw.get("protocol") != EXPECTED_PROTOCOL or raw.get("schema") != EXPECTED_SCHEMA:
        raise StateParseError(
            "unsupported state protocol/schema: %r/%r" % (raw.get("protocol"), raw.get("schema"))
        )
    game = _dict(raw.get("game"))
    world = _dict(raw.get("world"))
    player_raw = _dict(raw.get("player"))
    inventory_raw = _dict(player_raw.get("inventory"))
    items = [
        InventoryItem.from_raw(item_raw, fallback_slot=index)
        for index, item_raw in enumerate(_list(inventory_raw.get("items")))
        if isinstance(item_raw, dict)
    ]
    active_raw = player_raw.get("activeItem")
    active_item = InventoryItem.from_raw(active_raw) if isinstance(active_raw, dict) else None
    skills_raw = _dict(player_raw.get("skills"))
    skills = {
        key: _int(value, 0)
        for key, value in skills_raw.items()
        if isinstance(key, str)
    }
    player = PlayerState(
        present=_bool(player_raw.get("present")),
        tile_x=_int(player_raw.get("tileX")),
        tile_y=_int(player_raw.get("tileY")),
        x=_float(player_raw.get("x")),
        y=_float(player_raw.get("y")),
        facing=_int(player_raw.get("facing")),
        money=_int(player_raw.get("money")),
        health=_int(player_raw.get("health")),
        max_health=_int(player_raw.get("maxHealth")),
        stamina=_float(player_raw.get("stamina")),
        max_stamina=_float(player_raw.get("maxStamina")),
        can_move=_bool(player_raw.get("canMove")),
        using_tool=_bool(player_raw.get("usingTool")),
        is_eating=_bool(player_raw.get("isEating")),
        exhausted=_bool(player_raw.get("exhausted")),
        is_in_bed=_bool(player_raw.get("isInBed")),
        active_slot=_int(player_raw.get("activeSlot")),
        active_item=active_item,
        inventory=items,
        inventory_size=_int(inventory_raw.get("size")),
        inventory_available=_bool(inventory_raw.get("available")),
        skills=skills,
    )
    map_raw = _dict(world.get("map"))
    farm_raw = _dict(world.get("farm"))
    menu_raw = raw.get("activeMenuDetail")
    health_keys = (
        "commandErrors", "tickFaults", "writeErrors", "duplicateCommands", "lastError", "lastCommandId",
    )
    return GameSnapshot(
        raw=raw,
        schema=_int(raw.get("schema"), 0),
        protocol=_str(raw.get("protocol")),
        snapshot_version=_int(raw.get("snapshotVersion")),
        session_id=_str(raw.get("sessionId")),
        tick=_int(raw.get("tick")),
        updated_at=_str(raw.get("updatedAt")),
        bound=_bool(raw.get("bound")),
        core_ready=_bool(raw.get("coreReady")),
        missing=tuple(str(x) for x in _list(raw.get("missing"))),
        feature_missing=tuple(str(x) for x in _list(raw.get("featureMissing"))),
        health={key: raw.get(key) for key in health_keys},
        game_mode=_int(game.get("mode")),
        mode_name=_str(game.get("modeName"), "unknown"),
        has_loaded_game=_bool(game.get("hasLoadedGame")),
        is_time_paused=_bool(game.get("isTimePaused")),
        is_saving=_bool(game.get("isSaving")),
        new_day=_bool(game.get("newDay")),
        active_menu=_str(game.get("activeMenu")) or None,
        active_menu_detail=dict(menu_raw) if isinstance(menu_raw, dict) else {},
        in_event=_bool(game.get("inEvent")),
        dialogue_up=_bool(game.get("dialogueUp")),
        is_question=_bool(game.get("isQuestion")),
        location_present=_bool(world.get("locationPresent")),
        location=_str(world.get("location")) or None,
        location_type=_str(world.get("locationType")) or None,
        is_farm=_bool(world.get("isFarm")),
        is_greenhouse=_bool(world.get("isGreenhouse")),
        year=_int(world.get("year")),
        season=_int(world.get("season")),
        season_name=_str(world.get("seasonName")),
        day_of_month=_int(world.get("dayOfMonth")),
        time_of_day=_int(world.get("timeOfDay")),
        clock=_str(world.get("clock")),
        weather=_str(world.get("weather")) or None,
        map_width=_int(map_raw.get("width")),
        map_height=_int(map_raw.get("height")),
        farm_buildings=_int(farm_raw.get("buildings")),
        farm_animals=_int(farm_raw.get("animalsOnFarm")),
        player=player,
        characters=[c for c in _list(raw.get("characters")) if isinstance(c, dict)],
        quests=[q for q in _list(raw.get("quests")) if isinstance(q, dict)],
        load_errors={},
    )


@dataclass
class Capabilities:
    raw: Dict[str, Any]
    protocol: str
    mod_version: str
    supported: Tuple[str, ...]
    unsupported: Dict[str, str]
    actions: Dict[str, Dict[str, Any]]

    def is_supported(self, action: str) -> bool:
        return action in self.supported and action not in self.unsupported

    def supports_all(self, actions) -> List[str]:
        return [action for action in actions if not self.is_supported(action)]

    @classmethod
    def from_raw(cls, raw):
        if not isinstance(raw, dict):
            raise StateParseError("capabilities.json must be a JSON object")
        if raw.get("protocol") != EXPECTED_PROTOCOL:
            raise StateParseError("unexpected capabilities protocol: %r" % raw.get("protocol"))
        actions = {}
        supported = []
        for entry in _list(raw.get("actions")):
            if not isinstance(entry, dict) or not isinstance(entry.get("name"), str):
                continue
            name = entry["name"]
            actions[name] = dict(entry)
            if entry.get("supported") is True:
                supported.append(name)
        if not supported and isinstance(raw.get("supported"), list):
            supported = [name for name in raw["supported"] if isinstance(name, str)]
        unsupported_raw = raw.get("unsupported")
        if isinstance(unsupported_raw, dict):
            unsupported = {
                str(name): (reason if isinstance(reason, str) else str(reason))
                for name, reason in unsupported_raw.items()
            }
        elif isinstance(unsupported_raw, list):
            unsupported = {name: "unsupported" for name in unsupported_raw if isinstance(name, str)}
        else:
            unsupported = {}
        for name, entry in actions.items():
            if entry.get("supported") is False:
                unsupported.setdefault(name, _str(entry.get("reason"), "unsupported"))
        supported = tuple(dict.fromkeys(name for name in supported if name not in unsupported))
        return cls(
            raw=dict(raw),
            protocol=_str(raw.get("protocol")),
            mod_version=_str(raw.get("modVersion"), "unknown"),
            supported=supported,
            unsupported=unsupported,
            actions=actions,
        )

    def summary(self):
        return {
            "protocol": self.protocol,
            "modVersion": self.mod_version,
            "supported": list(self.supported),
            "unsupported": dict(self.unsupported),
        }


def snapshot_core_summary(snapshot: Optional[GameSnapshot]):
    if snapshot is None:
        return None
    return {
        "sessionId": snapshot.session_id,
        "tick": snapshot.tick,
        "snapshotVersion": snapshot.snapshot_version,
        "mode": snapshot.mode_name,
        "location": snapshot.location,
        "tile": snapshot.player_tile.to_dict() if snapshot.player_tile else None,
        "stamina": snapshot.player.stamina,
        "activeSlot": snapshot.player.active_slot,
        "activeItem": snapshot.player.active_item.label if snapshot.player.active_item else None,
        "clock": snapshot.clock,
        "menu": snapshot.active_menu,
        "inventory": snapshot.player.item_counts(),
    }


def diff_summaries(before: Optional[Dict[str, Any]], after: Optional[Dict[str, Any]]) -> Dict[str, Any]:
    if before is None or after is None:
        return {}
    changed = {}
    for key in sorted(set(before) | set(after)):
        if before.get(key) != after.get(key):
            changed[key] = {"before": before.get(key), "after": after.get(key)}
    return changed
