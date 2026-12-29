"""WorldModel: evidence-backed, incrementally updated view of the game world.

Every mutable fact carries provenance (session, location, snapshot version/tick and the
read-only query that produced it).  A missing/failed query is *not* evidence that a
target does not exist.  Only a complete successful query may retire old entries inside
its coverage.  Unknown, known, stale and unreachable are therefore distinct states.
"""

from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional, Set, Tuple

from .models import GameSnapshot, Point


KNOWLEDGE_UNKNOWN = "unknown"
KNOWLEDGE_KNOWN = "known"
KNOWLEDGE_STALE = "stale"
KNOWLEDGE_UNREACHABLE = "unreachable"


@dataclass(frozen=True)
class Provenance:
    session_id: str
    location: Optional[str]
    snapshot_version: Optional[int]
    tick: Optional[int]
    source: str
    updated_at: str = ""

    def to_dict(self):
        return {
            "sessionId": self.session_id, "location": self.location,
            "snapshotVersion": self.snapshot_version, "tick": self.tick,
            "source": self.source, "updatedAt": self.updated_at,
        }


@dataclass
class MapRecord:
    location: str
    width: Optional[int] = None
    height: Optional[int] = None
    visited_tiles: Set[Tuple[int, int]] = field(default_factory=set)
    connections: List[Dict[str, Any]] = field(default_factory=list)
    first_seen_version: Optional[int] = None
    last_seen_version: Optional[int] = None

    def to_dict(self):
        return {
            "location": self.location, "width": self.width, "height": self.height,
            "visitedTileCount": len(self.visited_tiles), "visitedTiles": [list(p) for p in sorted(self.visited_tiles)],
            "connections": list(self.connections), "firstSeenVersion": self.first_seen_version,
            "lastSeenVersion": self.last_seen_version,
        }


@dataclass(frozen=True)
class LitterTarget:
    x: int
    y: int
    name: str
    item_id: str = ""
    item_type: str = "Litter"
    can_be_grabbed: bool = True

    @property
    def point(self) -> Point:
        return Point(self.x, self.y)

    @property
    def key(self) -> str:
        return "litter:%d,%d:%s" % (self.x, self.y, self.name.lower())

    def to_dict(self):
        return {"kind": "litter", "x": self.x, "y": self.y, "name": self.name,
                "itemId": self.item_id, "itemType": self.item_type}


@dataclass(frozen=True)
class CropTarget:
    x: int
    y: int
    harvest_id: str = ""
    watered: bool = False
    crop: Dict[str, Any] = field(default_factory=dict)

    @property
    def point(self) -> Point:
        return Point(self.x, self.y)

    @property
    def key(self) -> str:
        return "crop:%d,%d" % (self.x, self.y)

    def to_dict(self):
        return {"kind": "ready_crop", "x": self.x, "y": self.y, "harvestId": self.harvest_id,
                "watered": self.watered}


@dataclass(frozen=True)
class SoilTarget:
    x: int
    y: int
    watered: bool = False
    has_crop: bool = False
    crop_ready: bool = False

    @property
    def point(self) -> Point:
        return Point(self.x, self.y)

    @property
    def key(self) -> str:
        return "soil:%d,%d" % (self.x, self.y)

    def to_dict(self):
        return {"kind": "soil", "x": self.x, "y": self.y, "watered": self.watered,
                "hasCrop": self.has_crop, "cropReady": self.crop_ready}


@dataclass(frozen=True)
class ResourceTarget:
    """A resource-bearing entity discovered from real objects/terrain data."""

    kind: str
    x: int
    y: int
    name: str
    item_id: str = ""
    source: str = "object"
    required_tool: str = ""
    action: str = ""
    can_be_grabbed: bool = False
    runtime_type: str = ""
    growth_stage: Optional[int] = None
    metadata: Dict[str, Any] = field(default_factory=dict)

    @property
    def point(self) -> Point:
        return Point(self.x, self.y)

    @property
    def key(self) -> str:
        return "resource:%s:%d,%d" % (self.kind, self.x, self.y)

    @property
    def estimated_yield(self) -> List[str]:
        # Estimates used only for ranking; actual inventory delta is always verified.
        return {
            "twig": ["Wood"], "stone": ["Stone"], "weeds": ["Fiber"], "grass": ["Fiber"],
            "tree": ["Wood", "Sap"], "forage": ["forage item"],
        }.get(self.kind, [self.name or self.kind])

    def to_dict(self):
        return {
            "kind": self.kind, "x": self.x, "y": self.y, "name": self.name,
            "itemId": self.item_id, "source": self.source, "requiredTool": self.required_tool,
            "action": self.action, "canBeGrabbed": self.can_be_grabbed,
            "runtimeType": self.runtime_type, "growthStage": self.growth_stage,
            "estimatedYield": self.estimated_yield, "key": self.key,
        }


@dataclass(frozen=True)
class TileHypothesis:
    """A tilling *hypothesis* supported by a clean tile observation, never a guarantee."""

    x: int
    y: int
    evidence: str

    @property
    def point(self) -> Point:
        return Point(self.x, self.y)

    def to_dict(self):
        return {"x": self.x, "y": self.y, "evidence": self.evidence,
                "arability": "hypothesis_unverified_until_hoedirt_observed"}


@dataclass
class NPCInfo:
    name: str
    display_name: str = ""
    kind: str = "npc"
    tile_x: Optional[int] = None
    tile_y: Optional[int] = None
    is_villager: bool = False
    can_socialize: bool = False
    friendship: Dict[str, Any] = field(default_factory=dict)
    raw: Dict[str, Any] = field(default_factory=dict)

    @property
    def point(self) -> Optional[Point]:
        if self.tile_x is None or self.tile_y is None:
            return None
        return Point(self.tile_x, self.tile_y)

    @property
    def label(self) -> str:
        return self.display_name or self.name

    def to_dict(self):
        return {
            "name": self.name, "displayName": self.display_name, "kind": self.kind,
            "tileX": self.tile_x, "tileY": self.tile_y, "isVillager": self.is_villager,
            "canSocialize": self.can_socialize, "friendship": dict(self.friendship),
        }


class WorldModel:
    # Staleness limits are snapshot-version based; tests may call freshness with explicit limits.
    DEFAULT_TILE_TTL_VERSIONS = 6
    DEFAULT_QUERY_TTL_VERSIONS = 12

    def __init__(self, snapshot: Optional[GameSnapshot] = None):
        self.snapshot = None
        self.current_location = None
        self.session_id = None
        self._reset_session_state()
        if snapshot is not None:
            self.update_snapshot(snapshot)

    def _reset_session_state(self):
        self._object_store: Dict[str, Dict[Tuple[int, int], Dict[str, Any]]] = {}
        self._terrain_store: Dict[str, Dict[Tuple[int, int], Dict[str, Any]]] = {}
        self._tiles_by_loc: Dict[str, Dict[Tuple[int, int], Dict[str, Any]]] = {}
        self._object_prov: Dict[Tuple[str, int, int], Provenance] = {}
        self._terrain_prov: Dict[Tuple[str, int, int], Provenance] = {}
        self._tile_prov: Dict[Tuple[str, int, int], Provenance] = {}
        self._local_clear: Dict[Tuple[str, int, int], Tuple[Provenance, bool]] = {}
        self.objects: List[Dict[str, Any]] = []
        self.terrain_features: List[Dict[str, Any]] = []
        self.tile_cache: Dict[Tuple[int, int], Dict[str, Any]] = {}
        self.query_center = None
        self.query_radius = None
        self.query_tick = None
        self.query_snapshot_version = None
        self.query_provenance: Optional[Provenance] = None
        self.objects_complete = False
        self.terrain_complete = False
        self.failures: Dict[str, str] = {}
        self.failure_details: Dict[str, Dict[str, Any]] = {}
        self.map_records: Dict[str, MapRecord] = {}
        self.locations: Dict[str, Dict[str, Any]] = {}
        self.npcs_by_location: Dict[str, Dict[str, NPCInfo]] = {}
        self.npc_provenance: Optional[Provenance] = None
        self.farm_buildings: List[Dict[str, Any]] = []
        self.farm_animals: List[Dict[str, Any]] = []
        self.farm_provenance: Optional[Provenance] = None
        self.transitions: List[Dict[str, Any]] = []
        self._transitions_recorded = 0
        self._last_progress_location: Optional[str] = None
        self._last_progress_tile: Optional[Tuple[int, int]] = None

    @property
    def player_tile(self):
        return self.snapshot.player_tile if self.snapshot is not None else None

    def _prov(self, source: str) -> Provenance:
        snap = self.snapshot
        return Provenance(
            session_id=snap.session_id if snap else "", location=snap.location if snap else None,
            snapshot_version=snap.snapshot_version if snap else None, tick=snap.tick if snap else None,
            source=source, updated_at=snap.updated_at if snap else "",
        )

    def _activate_location(self, location: Optional[str]):
        self.current_location = location
        self.objects = []
        self.terrain_features = []
        self.tile_cache = {}
        self.query_center = None
        self.query_radius = None
        self.query_tick = None
        self.query_snapshot_version = None
        self.query_provenance = None
        self.objects_complete = False
        self.terrain_complete = False
        if not location:
            return
        objs = self._object_store.setdefault(location, {})
        ters = self._terrain_store.setdefault(location, {})
        self.tile_cache = self._tiles_by_loc.setdefault(location, {})
        self.objects = sorted((dict(v) for v in objs.values()),
                              key=lambda e: (int(e.get("distanceSq", 0) or 0), e.get("y", 0), e.get("x", 0)))
        self.terrain_features = sorted((dict(v) for v in ters.values()),
                                       key=lambda e: (int(e.get("distanceSq", 0) or 0), e.get("y", 0), e.get("x", 0)))

    def update_snapshot(self, snapshot: GameSnapshot, clear_queries=False):
        previous = self.snapshot
        if previous is not None and previous.session_id != snapshot.session_id:
            self._reset_session_state()
            previous = None
        self.snapshot = snapshot
        self.session_id = snapshot.session_id
        location_changed = previous is not None and previous.location != snapshot.location
        activated = False
        if previous is None or self.current_location != snapshot.location:
            if location_changed:
                before_tile = previous.player_tile if previous is not None else None
                self._record_transition(previous.location, before_tile, snapshot)
            self._activate_location(snapshot.location)
            activated = True
        if clear_queries and snapshot.location and not activated:
            self._object_store[snapshot.location] = {}
            self._terrain_store[snapshot.location] = {}
            self._tiles_by_loc[snapshot.location] = {}
            for mapping in (self._object_prov, self._terrain_prov, self._tile_prov):
                for key in [k for k in mapping if k[0] == snapshot.location]:
                    mapping.pop(key, None)
            self._activate_location(snapshot.location)
        if snapshot.location:
            record = self.map_records.get(snapshot.location)
            if record is None:
                record = MapRecord(snapshot.location, first_seen_version=snapshot.snapshot_version)
                self.map_records[snapshot.location] = record
            if snapshot.map_width is not None:
                record.width = snapshot.map_width
            if snapshot.map_height is not None:
                record.height = snapshot.map_height
            record.last_seen_version = snapshot.snapshot_version
            if snapshot.player_tile is not None:
                record.visited_tiles.add((snapshot.player_tile.x, snapshot.player_tile.y))
            loc = self.locations.setdefault(snapshot.location, {})
            loc.update({
                "name": snapshot.location, "type": snapshot.location_type, "visited": True,
                "isFarm": snapshot.is_farm, "isGreenhouse": snapshot.is_greenhouse,
            })
            # Snapshot.characters is a real, complete per-tick list when present. A missing
            # field is not interpreted as an empty location.
            raw = snapshot.raw if isinstance(snapshot.raw, dict) else {}
            if isinstance(raw.get("characters"), list):
                self._ingest_characters(raw["characters"], snapshot.location, "state.characters")
        self._last_progress_location = snapshot.location
        self._last_progress_tile = ((snapshot.player_tile.x, snapshot.player_tile.y)
                                    if snapshot.player_tile is not None else None)

    def _record_transition(self, from_location, from_tile, snapshot):
        edge = {
            "from": from_location,
            "fromTile": {"x": from_tile.x, "y": from_tile.y} if from_tile is not None else None,
            "to": snapshot.location, "toTile": snapshot.player_tile.to_dict() if snapshot.player_tile else None,
            "observedAtVersion": snapshot.snapshot_version, "kind": "observed_transition",
        }
        self.transitions.append(edge)
        self._transitions_recorded += 1
        if from_location and from_location in self.map_records:
            self.map_records[from_location].connections.append(dict(edge))
        if snapshot.location:
            record = self.map_records.setdefault(snapshot.location, MapRecord(snapshot.location))
            record.connections.append(dict(edge))

    def ingest_objects(self, data, center: Point, radius: int, update_query: bool = True) -> bool:
        """Merge a successful get_objects response; failed/malformed data clears nothing."""
        if self.snapshot is None or not isinstance(data, dict) or not isinstance(center, Point):
            return False
        location = self.snapshot.location
        if not location:
            return False
        raw_objects = data.get("objects")
        terrain_key_present = "terrainFeatures" in data
        if not isinstance(raw_objects, list) and not (terrain_key_present and isinstance(data.get("terrainFeatures"), list)):
            return False
        prov = self._prov("get_objects")
        store_objs = self._object_store.setdefault(location, {})
        store_ters = self._terrain_store.setdefault(location, {})
        radius = max(0, int(radius))
        objects_complete = False
        terrain_complete = False
        if isinstance(raw_objects, list):
            entries = []
            for entry in raw_objects:
                if not isinstance(entry, dict) or not isinstance(entry.get("object"), dict):
                    continue
                x, y = entry.get("x"), entry.get("y")
                if isinstance(x, int) and isinstance(y, int):
                    entries.append((x, y, dict(entry)))
            matched = data.get("matchedObjects")
            objects_complete = isinstance(matched, int) and matched <= len(entries)
            if objects_complete:
                for key, old in list(store_objs.items()):
                    if (old["x"] - center.x) ** 2 + (old["y"] - center.y) ** 2 <= radius * radius:
                        store_objs.pop(key, None)
                        self._object_prov.pop((location, key[0], key[1]), None)
            for x, y, entry in entries:
                entry.setdefault("distanceSq", (x - center.x) ** 2 + (y - center.y) ** 2)
                store_objs[(x, y)] = entry
                self._object_prov[(location, x, y)] = prov
        if terrain_key_present and isinstance(data.get("terrainFeatures"), list):
            entries = []
            for entry in data["terrainFeatures"]:
                if not isinstance(entry, dict) or not isinstance(entry.get("terrainFeature"), dict):
                    continue
                x, y = entry.get("x"), entry.get("y")
                if isinstance(x, int) and isinstance(y, int):
                    entries.append((x, y, dict(entry)))
            matched = data.get("matchedTerrainFeatures")
            terrain_complete = isinstance(matched, int) and matched <= len(entries)
            if terrain_complete:
                for key, old in list(store_ters.items()):
                    if (old["x"] - center.x) ** 2 + (old["y"] - center.y) ** 2 <= radius * radius:
                        store_ters.pop(key, None)
                        self._terrain_prov.pop((location, key[0], key[1]), None)
            for x, y, entry in entries:
                entry.setdefault("distanceSq", (x - center.x) ** 2 + (y - center.y) ** 2)
                store_ters[(x, y)] = entry
                self._terrain_prov[(location, x, y)] = prov
        # A bounded local occupancy query can prove whether one candidate tile holds an
        # object/terrain feature even when the broad radius query was truncated at limit.
        if (not update_query and isinstance(raw_objects, list) and terrain_key_present and
                objects_complete and terrain_complete):
            occupied_here = any((x, y) == (center.x, center.y) for x, y in store_objs) or \
                            any((x, y) == (center.x, center.y) for x, y in store_ters)
            self._local_clear[(location, center.x, center.y)] = (prov, not occupied_here)
        self.objects = sorted((dict(v) for v in store_objs.values()),
                              key=lambda e: (int(e.get("distanceSq", 0) or 0), e.get("y", 0), e.get("x", 0)))
        self.terrain_features = sorted((dict(v) for v in store_ters.values()),
                                       key=lambda e: (int(e.get("distanceSq", 0) or 0), e.get("y", 0), e.get("x", 0)))
        if update_query:
            self.query_center = center
            self.query_radius = radius
            self.query_provenance = prov
            self.objects_complete = objects_complete
            self.terrain_complete = terrain_complete
            if self.snapshot is not None:
                self.query_tick = self.snapshot.tick
                self.query_snapshot_version = self.snapshot.snapshot_version
        return True

    def ingest_tile(self, point: Point, data) -> bool:
        if not isinstance(data, dict) or not isinstance(point, Point):
            return False
        if "passable" not in data and "terrainFeature" not in data:
            return False
        location = self.current_location
        if not location:
            return False
        copy = dict(data)
        self._tiles_by_loc.setdefault(location, {})[(point.x, point.y)] = copy
        self._tile_prov[(location, point.x, point.y)] = self._prov("get_tile")
        ters = self._terrain_store.setdefault(location, {})
        terrain = data.get("terrainFeature")
        if isinstance(terrain, dict):
            ters[(point.x, point.y)] = {
                "x": point.x, "y": point.y, "distanceSq": 0, "terrainFeature": dict(terrain),
            }
            self._terrain_prov[(location, point.x, point.y)] = self._prov("get_tile")
        elif "terrainFeature" in data and terrain is None:
            ters.pop((point.x, point.y), None)
            self._terrain_prov.pop((location, point.x, point.y), None)
        if location == self.current_location:
            self.tile_cache = self._tiles_by_loc[location]
            self.terrain_features = sorted((dict(v) for v in ters.values()),
                                           key=lambda e: (int(e.get("distanceSq", 0) or 0), e.get("y", 0), e.get("x", 0)))
        return True

    def ingest_locations(self, data) -> bool:
        if isinstance(data, dict):
            items = data.get("items")
        else:
            items = data
        if not isinstance(items, list):
            return False
        known = set()
        for item in items:
            if not isinstance(item, dict) or not isinstance(item.get("name"), str):
                continue
            name = item["name"]
            known.add(name)
            existing = self.locations.setdefault(name, {"name": name})
            existing.update({
                "name": name, "type": item.get("type"), "outdoors": item.get("outdoors"),
                "isFarm": item.get("isFarm"), "isGreenhouse": item.get("isGreenhouse"),
                "catalogued": True,
            })
            existing.setdefault("visited", name == self.current_location)
        self.locations_catalog_count = len(known)
        return True

    def _parse_npc(self, raw):
        if not isinstance(raw, dict):
            return None
        kind = str(raw.get("kind") or "character")
        if kind == "monster":
            return None
        name = str(raw.get("name") or "").strip()
        if not name:
            return None
        tx = raw.get("tileX")
        ty = raw.get("tileY")
        return NPCInfo(
            name=name, display_name=str(raw.get("displayName") or name), kind=kind,
            tile_x=tx if isinstance(tx, int) and not isinstance(tx, bool) else None,
            tile_y=ty if isinstance(ty, int) and not isinstance(ty, bool) else None,
            is_villager=raw.get("isVillager") is True, can_socialize=raw.get("canSocialize") is True,
            friendship=dict(raw.get("friendship")) if isinstance(raw.get("friendship"), dict) else {},
            raw=dict(raw),
        )

    def _ingest_characters(self, items, location, source):
        if not isinstance(items, list) or not location:
            return False
        parsed = {}
        for raw in items:
            info = self._parse_npc(raw)
            if info is not None:
                parsed[info.name] = info
        self.npcs_by_location[location] = parsed
        self.npc_provenance = self._prov(source)
        return True

    def ingest_npcs(self, data, location=None) -> bool:
        if not isinstance(data, dict) or not isinstance(data.get("items"), list):
            return False
        loc = location or data.get("location") or self.current_location
        if not isinstance(loc, str) or not loc:
            return False
        # A successful get_npcs response is complete for the requested location. We keep
        # monsters out of the social model; valid empty lists mean "none observed now".
        return self._ingest_characters(data["items"], loc, "get_npcs")

    def ingest_farm(self, data) -> bool:
        if not isinstance(data, dict) or not isinstance(data.get("buildings"), list):
            return False
        if not isinstance(data.get("animals"), list):
            return False
        self.farm_buildings = [dict(b) for b in data["buildings"] if isinstance(b, dict)]
        self.farm_animals = [dict(a) for a in data["animals"] if isinstance(a, dict)]
        self.farm_provenance = self._prov("get_farm")
        return True

    def mark_failed(self, key: str, reason: str, code: str = ""):
        self.failures[key] = str(reason)
        self.failure_details[key] = {
            "reason": str(reason), "code": code, "status": KNOWLEDGE_UNREACHABLE,
            "recordedAt": self._prov("recovery").to_dict(),
        }

    def is_failed(self, key: str) -> bool:
        return key in self.failures

    def failed_reasons(self):
        return dict(self.failures)

    def _revive_failed(self, keys):
        for key in keys:
            if key in self.failures:
                self.failures.pop(key, None)
                self.failure_details.pop(key, None)

    def provenance_state(self, prov: Optional[Provenance], ttl_versions: Optional[int] = None) -> str:
        if self.snapshot is None or prov is None:
            return KNOWLEDGE_UNKNOWN
        if prov.session_id != self.snapshot.session_id or prov.location != self.snapshot.location:
            return KNOWLEDGE_STALE
        if prov.snapshot_version is None or self.snapshot.snapshot_version is None:
            return KNOWLEDGE_UNKNOWN
        delta = self.snapshot.snapshot_version - prov.snapshot_version
        if delta < 0:
            return KNOWLEDGE_STALE
        ttl = self.DEFAULT_TILE_TTL_VERSIONS if ttl_versions is None else ttl_versions
        return KNOWLEDGE_KNOWN if delta <= ttl else KNOWLEDGE_STALE

    def tile_knowledge_state(self, point: Point, ttl_versions: Optional[int] = None) -> str:
        loc = self.current_location
        if not loc or (point.x, point.y) not in self.tile_cache:
            return KNOWLEDGE_UNKNOWN
        return self.provenance_state(self._tile_prov.get((loc, point.x, point.y)), ttl_versions)

    def object_knowledge_state(self, point: Point, ttl_versions: Optional[int] = None) -> str:
        loc = self.current_location
        if not loc or (point.x, point.y) not in self._object_store.get(loc, {}):
            return KNOWLEDGE_UNKNOWN
        return self.provenance_state(self._object_prov.get((loc, point.x, point.y)), ttl_versions)

    def terrain_knowledge_state(self, point: Point, ttl_versions: Optional[int] = None) -> str:
        loc = self.current_location
        if not loc or (point.x, point.y) not in self._terrain_store.get(loc, {}):
            return KNOWLEDGE_UNKNOWN
        return self.provenance_state(self._terrain_prov.get((loc, point.x, point.y)), ttl_versions)

    def query_state(self, ttl_versions: Optional[int] = None) -> str:
        if self.query_provenance is None:
            return KNOWLEDGE_UNKNOWN
        ttl = self.DEFAULT_QUERY_TTL_VERSIONS if ttl_versions is None else ttl_versions
        return self.provenance_state(self.query_provenance, ttl)

    def local_scan_state(self, point: Point) -> str:
        """unknown | known_clear | known_occupied | stale for a bounded local occupancy read."""
        loc = self.current_location
        if not loc or (loc, point.x, point.y) not in self._local_clear:
            return KNOWLEDGE_UNKNOWN
        prov, clear = self._local_clear[(loc, point.x, point.y)]
        state = self.provenance_state(prov, self.DEFAULT_TILE_TTL_VERSIONS)
        if state != KNOWLEDGE_KNOWN:
            return state
        return "known_clear" if clear else "known_occupied"

    def tile_at(self, point: Point) -> Optional[Dict[str, Any]]:
        return self.tile_cache.get((point.x, point.y))

    def is_tile_fresh(self, point: Point) -> bool:
        return self.tile_knowledge_state(point) == KNOWLEDGE_KNOWN

    def object_at(self, point: Point) -> Optional[Dict[str, Any]]:
        for entry in self.objects:
            if entry.get("x") == point.x and entry.get("y") == point.y:
                return entry
        return None

    def terrain_at(self, point: Point) -> Optional[Dict[str, Any]]:
        for entry in self.terrain_features:
            if entry.get("x") == point.x and entry.get("y") == point.y:
                return entry.get("terrainFeature")
        return None

    def _crop_info(self, terrain):
        if not isinstance(terrain, dict) or terrain.get("kind") != "HoeDirt":
            return None
        crop = terrain.get("crop")
        return crop if isinstance(crop, dict) else None

    def _entry_fresh(self, kind: str, entry: Dict[str, Any], fresh_only: bool) -> bool:
        if not fresh_only:
            return True
        loc = self.current_location
        x, y = entry.get("x"), entry.get("y")
        if not loc or not isinstance(x, int) or not isinstance(y, int):
            return False
        mapping = self._terrain_prov if kind == "terrain" else self._object_prov
        return self.provenance_state(mapping.get((loc, x, y))) == KNOWLEDGE_KNOWN

    def ready_crop_targets(self, fresh_only=False) -> List[CropTarget]:
        targets = []
        for entry in self.terrain_features:
            if not self._entry_fresh("terrain", entry, fresh_only):
                continue
            terrain = entry.get("terrainFeature")
            crop = self._crop_info(terrain)
            if not crop:
                continue
            ready = bool(crop.get("readyToHarvest") or crop.get("fullyGrown"))
            if not ready or crop.get("dead") is True:
                continue
            x, y = entry.get("x"), entry.get("y")
            if not isinstance(x, int) or not isinstance(y, int):
                continue
            target = CropTarget(x, y, str(crop.get("harvestId") or ""),
                                bool(terrain.get("watered")), dict(crop))
            if not self.is_failed(target.key):
                targets.append(target)
        return sorted(targets, key=lambda t: self._distance_to_player(t.point))

    def dry_soil_targets(self, fresh_only=False) -> List[SoilTarget]:
        targets = []
        for entry in self.terrain_features:
            if not self._entry_fresh("terrain", entry, fresh_only):
                continue
            terrain = entry.get("terrainFeature")
            if not isinstance(terrain, dict) or terrain.get("kind") != "HoeDirt":
                continue
            if terrain.get("watered") is True:
                continue
            x, y = entry.get("x"), entry.get("y")
            if not isinstance(x, int) or not isinstance(y, int):
                continue
            crop = self._crop_info(terrain)
            ready = bool(crop and (crop.get("readyToHarvest") or crop.get("fullyGrown")))
            target = SoilTarget(x, y, False, crop is not None, ready)
            if not self.is_failed(target.key):
                targets.append(target)
        return sorted(targets, key=lambda t: self._distance_to_player(t.point))

    def empty_tilled_targets(self, fresh_only=False) -> List[SoilTarget]:
        targets = []
        for entry in self.terrain_features:
            if not self._entry_fresh("terrain", entry, fresh_only):
                continue
            terrain = entry.get("terrainFeature")
            if not isinstance(terrain, dict) or terrain.get("kind") != "HoeDirt":
                continue
            if self._crop_info(terrain) is not None:
                continue
            x, y = entry.get("x"), entry.get("y")
            if isinstance(x, int) and isinstance(y, int):
                target = SoilTarget(x, y, bool(terrain.get("watered")), False, False)
                if not self.is_failed("soil:%d,%d" % (x, y)):
                    targets.append(target)
        return sorted(targets, key=lambda t: self._distance_to_player(t.point))

    def litter_targets(self, fresh_only=False) -> List[LitterTarget]:
        targets = []
        for entry in self.objects:
            if not self._entry_fresh("object", entry, fresh_only):
                continue
            obj = entry.get("object")
            if not isinstance(obj, dict):
                continue
            if obj.get("type") != "Litter" or obj.get("bigCraftable") is True:
                continue
            x, y = entry.get("x"), entry.get("y")
            if not isinstance(x, int) or not isinstance(y, int):
                continue
            target = LitterTarget(
                x=x, y=y, name=str(obj.get("name") or obj.get("displayName") or "Litter"),
                item_id=str(obj.get("itemId") or ""), item_type=str(obj.get("type") or "Litter"),
                can_be_grabbed=obj.get("canBeGrabbed") is True,
            )
            if not self.is_failed(target.key):
                targets.append(target)
        return sorted(targets, key=lambda t: self._distance_to_player(t.point))

    def _classify_object(self, x, y, obj) -> ResourceTarget:
        name = str(obj.get("name") or obj.get("displayName") or obj.get("runtimeType") or "object")
        lower = name.strip().lower()
        item_id = str(obj.get("itemId") or "")
        runtime = str(obj.get("runtimeType") or "")
        obj_type = str(obj.get("type") or "")
        can_grab = obj.get("canBeGrabbed") is True
        kind, tool, action = "object", "", ""
        if lower in ("twig", "crystal fruit twig") or item_id == "294":
            kind, tool, action = "twig", "Axe", "use_tool"
        elif lower == "stone" or (obj_type == "Litter" and item_id in ("390", "343", "450")):
            kind, tool, action = "stone", "Pickaxe", "use_tool"
        elif lower in ("weeds", "weed") or item_id in ("674", "675", "784"):
            kind, tool, action = "weeds", "Axe", "use_tool"
        elif obj.get("bigCraftable") is True or obj_type.lower() == "interactive" or runtime in ("Chest", "ShippingBin"):
            kind, action = "interactive", "interact"
        elif can_grab or obj.get("isSpawnedObject") is True:
            kind, action = "forage", "interact"
        elif obj_type == "Litter":
            kind = "litter_other"
        return ResourceTarget(
            kind=kind, x=x, y=y, name=name, item_id=item_id, source="object",
            required_tool=tool, action=action, can_be_grabbed=can_grab,
            runtime_type=runtime, metadata={"type": obj_type, "qualifiedItemId": obj.get("qualifiedItemId")},
        )

    def _classify_terrain(self, x, y, terrain) -> Optional[ResourceTarget]:
        kind_raw = str(terrain.get("kind") or "")
        lower = kind_raw.strip().lower()
        if lower == "tree":
            return ResourceTarget(
                kind="tree", x=x, y=y, name=kind_raw, source="terrain", required_tool="Axe",
                action="use_tool", runtime_type=str(terrain.get("type") or ""),
                growth_stage=terrain.get("growthStage") if isinstance(terrain.get("growthStage"), int) else None,
                metadata={"health": terrain.get("health"), "treeType": terrain.get("treeType"),
                          "stump": terrain.get("stump")},
            )
        if lower in ("grass", "grass_blue"):
            return ResourceTarget(
                kind="grass", x=x, y=y, name=kind_raw, source="terrain",
                action="use_scythe_unverified", runtime_type=str(terrain.get("type") or ""),
            )
        if lower in ("boulder", "large_rock", "rock"):
            return ResourceTarget(
                kind="boulder", x=x, y=y, name=kind_raw, source="terrain",
                required_tool="Pickaxe", action="use_tool", runtime_type=str(terrain.get("type") or ""),
                metadata={"health": terrain.get("health")},
            )
        if lower == "hoedirt":
            return None
        return ResourceTarget(
            kind="terrain_" + (lower or "unknown"), x=x, y=y, name=kind_raw, source="terrain",
            action="unverified", runtime_type=str(terrain.get("type") or ""),
        )

    def resource_targets(self, fresh_only=False) -> List[ResourceTarget]:
        targets = []
        for entry in self.objects:
            if not self._entry_fresh("object", entry, fresh_only):
                continue
            obj = entry.get("object")
            x, y = entry.get("x"), entry.get("y")
            if isinstance(obj, dict) and isinstance(x, int) and isinstance(y, int):
                target = self._classify_object(x, y, obj)
                if not self.is_failed(target.key):
                    targets.append(target)
        for entry in self.terrain_features:
            if not self._entry_fresh("terrain", entry, fresh_only):
                continue
            terrain = entry.get("terrainFeature")
            x, y = entry.get("x"), entry.get("y")
            if isinstance(terrain, dict) and isinstance(x, int) and isinstance(y, int):
                target = self._classify_terrain(x, y, terrain)
                if target is not None and not self.is_failed(target.key):
                    targets.append(target)
        return sorted(targets, key=lambda t: (self._distance_to_player(t.point), t.kind, t.x, t.y))

    def npcs_in_current(self) -> List[NPCInfo]:
        if not self.current_location:
            return []
        values = list(self.npcs_by_location.get(self.current_location, {}).values())
        return sorted(values, key=lambda n: (n.tile_x if n.tile_x is not None else 4096,
                                             n.tile_y if n.tile_y is not None else 4096, n.name))

    def _distance_to_player(self, point: Point) -> int:
        player = self.player_tile
        if player is None:
            return abs(point.x) + abs(point.y)
        return player.distance_to(point)

    def is_cached_arable(self, point: Point) -> bool:
        """Legacy v3 name: a clean-tile *heuristic*, not proof of game arability."""
        tile = self.tile_at(point)
        if tile is None:
            return False
        return (
            tile.get("inBounds") is True
            and tile.get("passable") is True
            and tile.get("water") is False
            and tile.get("object") is None
            and tile.get("terrainFeature") is None
        )

    def is_verified_soil(self, point: Point) -> bool:
        """Only an observed HoeDirt (or explicit game diggable flag) is positive evidence."""
        tile = self.tile_at(point)
        if not isinstance(tile, dict) or not self.is_tile_fresh(point):
            return False
        terrain = tile.get("terrainFeature")
        return (isinstance(terrain, dict) and terrain.get("kind") == "HoeDirt") or tile.get("diggable") is True

    def arability_assessment(self, point: Point) -> Dict[str, Any]:
        """Return an explicit epistemic status; passable=true alone never means arable."""
        tile = self.tile_at(point)
        if tile is None:
            return {"status": KNOWLEDGE_UNKNOWN, "canClaimArable": False, "source": None}
        state = self.tile_knowledge_state(point)
        if state != KNOWLEDGE_KNOWN:
            return {"status": state, "canClaimArable": False, "source": self._tile_prov.get(
                (self.current_location or "", point.x, point.y)).to_dict()
                if self.current_location and (self.current_location, point.x, point.y) in self._tile_prov else None}
        terrain = tile.get("terrainFeature")
        if isinstance(terrain, dict) and terrain.get("kind") == "HoeDirt":
            return {"status": "verified_soil", "canClaimArable": True, "source": "get_tile.terrainFeature=HoeDirt"}
        if tile.get("diggable") is True:
            return {"status": "game_reported_diggable", "canClaimArable": True, "source": "get_tile.diggable=true"}
        if tile.get("inBounds") is not True or tile.get("passable") is not True or tile.get("water") is True \
                or tile.get("object") is not None or terrain is not None:
            return {"status": "observed_not_clean", "canClaimArable": False,
                    "reason": "out_of_bounds/blocked/water/object/terrain"}
        return {"status": "clean_hypothesis", "canClaimArable": False,
                "reason": "clean passable observation is only a candidate; real HoeDirt is required"}

    def tilling_hypotheses(self, limit=32) -> List[TileHypothesis]:
        snapshot = self.snapshot
        player = self.player_tile
        if snapshot is None or player is None or self.query_center is None or self.query_radius is None:
            return []
        occupied = set()
        for store in (self._object_store.get(self.current_location or "", {}),
                      self._terrain_store.get(self.current_location or "", {})):
            occupied.update(store.keys())
        candidates = []
        radius = self.query_radius
        center = self.query_center
        width = snapshot.map_width or self.map_records.get(self.current_location or "", MapRecord("")).width or 4096
        height = snapshot.map_height or self.map_records.get(self.current_location or "", MapRecord("")).height or 4096
        min_x, max_x = max(0, center.x - radius), min(width - 1, center.x + radius)
        min_y, max_y = max(0, center.y - radius), min(height - 1, center.y + radius)
        for y in range(min_y, max_y + 1):
            for x in range(min_x, max_x + 1):
                if (x, y) in occupied or (x, y) == (player.x, player.y):
                    continue
                if self.is_failed("soil:%d,%d" % (x, y)):
                    continue
                point = Point(x, y)
                state = self.tile_knowledge_state(point)
                if state == KNOWLEDGE_KNOWN:
                    assessment = self.arability_assessment(point)
                    if assessment["status"] != "clean_hypothesis":
                        continue
                    evidence = "fresh get_tile clean hypothesis; arability remains unverified"
                elif state == KNOWLEDGE_UNKNOWN:
                    evidence = "unknown tile inside surveyed object/terrain area; inspect with get_tile first"
                else:
                    continue
                if not self._has_safe_stand(point, exclude_failed=True, require_known=False):
                    continue
                candidates.append((player.distance_to(point), y, x, TileHypothesis(
                    x, y, evidence + " (radius=%d, queryVersion=%s)" % (radius, self.query_snapshot_version))))
        candidates.sort(key=lambda item: item[:3])
        return [item[3] for item in candidates[:limit]]

    def arable_candidates(self, limit=32) -> List[Point]:
        """Compatibility wrapper returning points of :meth:`tilling_hypotheses`."""
        return [h.point for h in self.tilling_hypotheses(limit=limit)]

    def _has_safe_stand(self, target: Point, exclude_failed=True, require_known=False) -> bool:
        snap = self.snapshot
        width = snap.map_width if snap else None
        height = snap.map_height if snap else None
        for dx, dy in ((0, -1), (1, 0), (0, 1), (-1, 0)):
            point = Point(target.x + dx, target.y + dy)
            if point.x < 0 or point.y < 0:
                continue
            if isinstance(width, int) and point.x >= width:
                continue
            if isinstance(height, int) and point.y >= height:
                continue
            if exclude_failed and (self.is_failed("stand:%d,%d" % (point.x, point.y)) or
                                   self.is_failed("reach:%d,%d" % (point.x, point.y))):
                continue
            if self.stand_block_reason(point) is None:
                if not require_known or self.is_tile_fresh(point) or self.player_tile == point:
                    return True
        return False

    def stand_block_reason(self, point: Point) -> Optional[str]:
        if self.snapshot is not None:
            width, height = self.snapshot.map_width, self.snapshot.map_height
            if isinstance(width, int) and (point.x < 0 or point.x >= width):
                return "out_of_bounds_x"
            if isinstance(height, int) and (point.y < 0 or point.y >= height):
                return "out_of_bounds_y"
        if point.x < 0 or point.y < 0:
            return "out_of_bounds"
        if self.object_at(point) is not None:
            return "occupied_by_object"
        if self.terrain_at(point) is not None:
            return "occupied_by_terrain"
        tile = self.tile_at(point)
        if tile is not None:
            if tile.get("passable") is False:
                return "impassable_tile"
            if tile.get("water") is True:
                return "water_tile"
        return None

    def safe_stand_tiles(self, target: Point) -> List[Point]:
        points = [Point(target.x, target.y - 1), Point(target.x + 1, target.y),
                  Point(target.x, target.y + 1), Point(target.x - 1, target.y)]
        player = self.player_tile
        valid = []
        for point in points:
            if self.is_failed("stand:%d,%d" % (point.x, point.y)) or self.is_failed("reach:%d,%d" % (point.x, point.y)):
                continue
            if self.stand_block_reason(point) is not None:
                continue
            if player is not None and point == player:
                distance = -1
            elif player is not None:
                distance = player.distance_to(point)
            else:
                distance = 0
            valid.append((distance, point.y, point.x, point))
        valid.sort(key=lambda item: item[:3])
        return [item[3] for item in valid]

    def stand_tiles(self, target: Point) -> List[Point]:
        """Legacy v3 helper retained; v4 uses safe_stand_tiles (no occupied candidates)."""
        player = self.player_tile
        points = [Point(target.x, target.y - 1), Point(target.x + 1, target.y),
                  Point(target.x, target.y + 1), Point(target.x - 1, target.y)]
        snapshot = self.snapshot
        width = snapshot.map_width if snapshot else None
        height = snapshot.map_height if snapshot else None
        valid = []
        for point in points:
            if point.x < 0 or point.y < 0:
                continue
            if self.is_failed("stand:%d,%d" % (point.x, point.y)):
                continue
            if isinstance(width, int) and point.x >= width:
                continue
            if isinstance(height, int) and point.y >= height:
                continue
            occupied = self.object_at(point) is not None or self.terrain_at(point) is not None
            tile = self.tile_at(point)
            blocked = occupied or (tile is not None and (tile.get("passable") is False or tile.get("water") is True))
            if player is not None and point == player:
                distance = -1
            elif player is not None:
                distance = player.distance_to(point)
            else:
                distance = 0
            valid.append((1 if blocked else 0, distance, point.y, point.x, point))
        valid.sort(key=lambda item: item[:4])
        return [item[4] for item in valid]

    def nearest_observed_route(self, destination: str) -> Optional[List[Dict[str, Any]]]:
        """Breadth-first search over *observed* transition edges only (never guessed exits)."""
        origin = self.current_location
        if not origin or not destination or origin == destination:
            return [] if origin == destination else None
        # Edges are mostly directed observations. For return planning a confirmed physical
        # doorway may be traversed both ways, but we only propose the reverse after the
        # forward transition was actually observed in this session.
        adjacency: Dict[str, List[Dict[str, Any]]] = {}
        for edge in self.transitions:
            a, b = edge.get("from"), edge.get("to")
            if a and b:
                adjacency.setdefault(a, []).append({"to": b, "edge": edge, "direction": "observed"})
                adjacency.setdefault(b, []).append({"to": a, "edge": edge, "direction": "reverse_of_observed_doorway"})
        queue = [(origin, [])]
        seen = {origin}
        while queue:
            loc, route = queue.pop(0)
            for step in adjacency.get(loc, []):
                nxt = step["to"]
                candidate = route + [step]
                if nxt == destination:
                    return candidate
                if nxt not in seen:
                    seen.add(nxt)
                    queue.append((nxt, candidate))
        return None

    def view_summary(self):
        loc = self.current_location or (self.snapshot.location if self.snapshot else None)
        record = self.map_records.get(loc) if loc else None
        return {
            "location": loc,
            "sessionId": self.session_id,
            "snapshotVersion": self.snapshot.snapshot_version if self.snapshot else None,
            "queryCenter": self.query_center.to_dict() if self.query_center else None,
            "queryRadius": self.query_radius,
            "queryState": self.query_state(),
            "queryVersion": self.query_snapshot_version,
            "objects": len(self.objects),
            "terrainFeatures": len(self.terrain_features),
            "objectsComplete": self.objects_complete,
            "terrainComplete": self.terrain_complete,
            "litterTargets": [t.to_dict() for t in self.litter_targets()],
            "readyCropTargets": [t.to_dict() for t in self.ready_crop_targets()],
            "drySoilTargets": [t.to_dict() for t in self.dry_soil_targets()],
            "resources": [t.to_dict() for t in self.resource_targets()],
            "npcs": [n.to_dict() for n in self.npcs_in_current()],
            "buildings": len(self.farm_buildings),
            "animals": len(self.farm_animals),
            "tilesInspected": len(self.tile_cache),
            "tileStates": {
                state: sum(1 for x, y in self.tile_cache if self.tile_knowledge_state(Point(x, y)) == state)
                for state in (KNOWLEDGE_KNOWN, KNOWLEDGE_STALE, KNOWLEDGE_UNKNOWN)
            },
            "visitedMaps": {name: rec.to_dict() for name, rec in self.map_records.items()},
            "transitions": list(self.transitions),
            "locationsCatalogued": len(self.locations),
            "locations": {name: dict(data) for name, data in self.locations.items()},
            "farmBuildings": list(self.farm_buildings),
            "farmAnimals": list(self.farm_animals),
            "failedTargets": dict(self.failures),
            "failureDetails": {k: dict(v) for k, v in self.failure_details.items()},
            "standingBlockedCandidate": None,
        }
