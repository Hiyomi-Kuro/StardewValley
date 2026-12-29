using System.Reflection;
using System.Text;
using System.Text.Json;
using ModFramework.Runtime;
using MuMu.Automation;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Menus;
using StardewValley.Pathfinding;
using StardewValley.Quests;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace AutomationTests;

internal sealed class TestEvents : IModEvents
{
    internal Action<TickEventArgs>? TickHandler;

    public IDisposable OnGameLaunched(Action<GameLaunchedEventArgs> handler) => new Token();

    public IDisposable OnTick(Action<TickEventArgs> handler)
    {
        TickHandler = handler;
        return new Token();
    }

    private sealed class Token : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class TestLogger : IModLogger
{
    internal readonly List<string> Lines = new List<string>();

    public void Info(string message) => Lines.Add("INFO " + message);

    public void Warn(string message) => Lines.Add("WARN " + message);

    public void Error(string message) => Lines.Add("ERROR " + message);

    public void Error(string message, Exception exception) =>
        Lines.Add("ERROR " + message + " " + exception.GetType().Name);
}

internal sealed class TestContext : IModContext
{
    public string ModId => "MuMu.Automation";
    public string ModName => "MuMu Automation Control Bridge";
        public string ModVersion => "2.1.0";
    public string GameVersion => "1.6.15";
    public string FrameworkVersion => "1.1.0";
    public string ModDirectory { get; }
    public IModLogger Log { get; }
    public IModEvents Events { get; }

    internal TestContext(string modDirectory, TestEvents events, TestLogger log)
    {
        ModDirectory = modDirectory;
        Events = events;
        Log = log;
    }
}

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = new List<string>();

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine("PASS " + name + (detail.Length > 0 ? " : " + detail : ""));
        }
        else
        {
            _failed++;
            Failures.Add(name + " : " + detail);
            Console.WriteLine("FAIL " + name + " : " + detail);
        }
    }

    private static int Main(string[] args)
    {
        var work = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "mumu-mod-host-test");
        var runDir = Path.Combine(work, "run-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Environment.ProcessId);
        Directory.CreateDirectory(runDir);
        var ipc = Path.Combine(runDir, "ipc");
        Console.WriteLine("work=" + runDir);

        ResetTitle();
        var events = new TestEvents();
        var log = new TestLogger();
        var context = new TestContext(runDir, events, log);
        var entry = new AutomationEntry();
        entry.Initialize(context);
        Check("initialize_subscribes_tick", events.TickHandler != null);
        Check("initialize_creates_ipc", Directory.Exists(ipc));
        Check("initialize_logs_ready", log.Lines.Count > 0 && log.Lines[0].Contains("ready"));
        Check("initialize_capabilities_file", File.Exists(Path.Combine(ipc, "capabilities.json")));

        var ctor = typeof(TickEventArgs).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(long), typeof(int) }, null);
        Check("tickargs_ctor_available", ctor != null);
        if (ctor == null)
        {
            Finish();
            return _failed == 0 ? 0 : 1;
        }

        var tick = 0L;
        var handler = events.TickHandler!;
        void DoTick()
        {
            tick++;
            Game1.AdvanceFakeLoading();
            Game1.AdvanceFakeEating();
            Game1.AdvanceFakeMovement();
            var tickArgs = (TickEventArgs)ctor.Invoke(new object[] { tick, 1 });
            handler(tickArgs);
        }

        JsonDocument? ReadJson(string name)
        {
            var path = Path.Combine(ipc, name);
            if (!File.Exists(path)) return null;
            try { return JsonDocument.Parse(File.ReadAllText(path)); }
            catch (JsonException) { return null; }
        }

        var commandPath = Path.Combine(ipc, "command.json");

        void WriteRawCommand(string raw)
        {
            File.WriteAllText(commandPath, raw);
        }

        void WriteCommand(string id, string action, Dictionary<string, object?>? actionArgs, int schema = 2)
        {
            var payload = new Dictionary<string, object?>
            {
                ["schema"] = schema,
                ["id"] = id,
                ["action"] = action,
                ["args"] = actionArgs ?? new Dictionary<string, object?>(),
            };
            File.WriteAllText(commandPath, JsonSerializer.Serialize(payload));
        }

        JsonDocument? RunAction(string action, Dictionary<string, object?>? actionArgs = null,
            string? id = null, int schema = 2, int maxTicks = 400)
        {
            id ??= "cmd-" + (++_idSeq) + "-" + action;
            WriteCommand(id, action, actionArgs, schema);
            for (var i = 0; i < maxTicks; i++)
            {
                DoTick();
                var result = ReadJson("result.json");
                if (result != null)
                {
                    var root = result.RootElement;
                    if (root.TryGetProperty("id", out var rid) && rid.GetString() == id)
                    {
                        return result;
                    }
                }
            }
            Console.WriteLine("no result for " + action + " id=" + id);
            return null;
        }

        void TickMany(int n)
        {
            for (var i = 0; i < n; i++) DoTick();
        }

        JsonDocument? State()
        {
            return ReadJson("state.json");
        }

        static bool Ok(JsonDocument? doc) => doc != null && doc.RootElement.GetProperty("ok").GetBoolean();
        static string Code(JsonDocument? doc) => doc == null ? "<null>" : doc.RootElement.GetProperty("code").GetString() ?? "";
        static JsonElement Data(JsonDocument? doc) => doc!.RootElement.GetProperty("data");
        static JsonElement Root(JsonDocument? doc) => doc!.RootElement;
        static JsonElement InlineState(JsonDocument? doc) => doc!.RootElement.GetProperty("state");

        // 1. Title snapshot ------------------------------------------------------------
        DoTick();
        var initialState = State();
        Check("state_first_tick_written", initialState != null);
        if (initialState != null)
        {
            var root = initialState.RootElement;
            Check("state_schema2", root.GetProperty("schema").GetInt32() == 2 && root.GetProperty("protocol").GetString() == "mumu-automation/2");
            Check("state_snapshot_version", root.GetProperty("snapshotVersion").GetInt64() >= 1);
            Check("state_bound", root.GetProperty("bound").GetBoolean());
            Check("state_core_ready", root.GetProperty("coreReady").GetBoolean());
            Check("state_fake_no_missing", root.GetProperty("missing").GetArrayLength() == 0 && root.GetProperty("featureMissing").GetArrayLength() == 0);
            Check("state_title_mode", root.GetProperty("game").GetProperty("mode").GetInt32() == 0);
            Check("state_player_absent", !root.GetProperty("player").GetProperty("present").GetBoolean());
            Check("state_capabilities_lists", root.GetProperty("capabilities").GetProperty("supported").GetArrayLength() >= 25 &&
                root.GetProperty("capabilities").GetProperty("unsupported").GetArrayLength() >= 8);
            Check("state_health_fields", root.TryGetProperty("commandErrors", out _) && root.TryGetProperty("tickFaults", out _) &&
                root.TryGetProperty("writeErrors", out _) && root.TryGetProperty("duplicateCommands", out _));
        }
        var capsDoc = ReadJson("capabilities.json");
        Check("capabilities_file_parses", capsDoc != null && capsDoc.RootElement.GetProperty("supportedCount").GetInt32() >= 29 &&
            capsDoc.RootElement.GetProperty("unsupported").TryGetProperty("fish", out _));
        capsDoc?.Dispose();

        // 2. Build a rich world --------------------------------------------------------
        ResetWorld();
        var farm = Game1.farm;
        var farmer = Game1.player!;
        Game1.year = 2;
        Game1.season = Season.Summer;
        Game1.dayOfMonth = 12;
        Game1.timeOfDay = 1010;
        farm.Weather.Weather = "Rain";
        farm.Weather.WeatherForTomorrow = "Sun";
        farm.Weather.IsRaining = true;
        farm.AddObject(5, 6, new StardewValley.Object
        {
            ItemId = "390", QualifiedItemId = "(O)390", Name = "Stone", DisplayName = "Stone", Stack = 4, Category = -12,
            CanBeGrabbed = true, IsSpawnedObject = true,
        });
        farm.WaterTiles.Add(new Point(5, 7));
        farm.BlockedTiles.Add(new Point(6, 6));
        farm.SetFeature(7, 7, new HoeDirt { state = 1, crop = new Crop { fullyGrown = true, ReadyToHarvest = true, indexOfHarvest = "24" } });

        farmer.Position = new Vector2(640f, 768f);
        farmer.TilePoint = new Point(10, 12);
        farmer.FacingDirection = 2;
        farmer.Money = 500;
        farmer.health = 90;
        farmer.maxHealth = 100;
        farmer.Stamina = 200f;
        farmer.MaxStamina = 270;
        farmer.FarmingLevel = 2;
        farmer.MiningLevel = 3;
        farmer.FishingLevel = 4;
        farmer.ForagingLevel = 5;
        farmer.CombatLevel = 6;
        farmer.LuckLevel = 1;
        farmer.DailyLuck = 0.05;
        farmer.HouseUpgradeLevel = 1;
        farmer.deepestMineLevel = 15;

        var hoe = new Hoe { ItemId = "Hoe", QualifiedItemId = "(T)Hoe", Name = "Hoe", DisplayName = "Hoe", Category = -99, Stack = 1 };
        var can = new WateringCan { ItemId = "WateringCan", QualifiedItemId = "(T)WateringCan", Name = "Watering Can", DisplayName = "Watering Can", Category = -99, Stack = 1, WaterLeft = 40 };
        var weapon = new MeleeWeapon { ItemId = "RustySword", QualifiedItemId = "(W)10", Name = "Rusty Sword", DisplayName = "Rusty Sword", Category = -98, Stack = 1 };
        var seeds = new StardewValley.Object { ItemId = "472", QualifiedItemId = "(O)472", Name = "Parsnip Seeds", DisplayName = "Parsnip Seeds", Stack = 5, Category = -74 };
        var food = new StardewValley.Object { ItemId = "194", QualifiedItemId = "(O)194", Name = "Fried Egg", DisplayName = "Fried Egg", Stack = 3, Category = -7, Edibility = 20 };
        var stone = new StardewValley.Object { ItemId = "390", QualifiedItemId = "(O)390", Name = "Stone", DisplayName = "Stone", Stack = 10, Category = -12, Edibility = 0 };
        farmer.Items[0] = hoe;
        farmer.Items[1] = can;
        farmer.Items[2] = seeds;
        farmer.Items[3] = food;
        farmer.Items[4] = stone;
        farmer.Items[5] = weapon;
        farmer.CurrentToolIndex = 0;
        farmer.hat = new StardewValley.Object { ItemId = "Hat", QualifiedItemId = "(H)1", Name = "Straw Hat", DisplayName = "Straw Hat", Stack = 1 };
        farmer.boots = new StardewValley.Object { ItemId = "Boots", QualifiedItemId = "(B)1", Name = "Rubber Boots", DisplayName = "Rubber Boots", Stack = 1 };

        var abigail = new NPC
        {
            Name = "Abigail", displayName = "Abigail", TilePoint = new Point(11, 12), Position = new Vector2(11 * 64 + 32, 12 * 64 + 32),
            IsVillager = true, CanSocialize = true, Birthday_Season = "fall", Birthday_Day = 13,
        };
        var bat = new StardewValley.Monsters.Monster { Name = "Bat", displayName = "Bat", TilePoint = new Point(14, 12) };
        farm.characters.Add(abigail);
        farm.characters.Add(bat);
        farmer.friendshipData.Add("Abigail", new Friendship { Points = 500, GiftsThisWeek = 1, GiftsToday = 0, TalkedToToday = false, Status = "Friendly" });
        farmer.questLog.Add(new Quest { id = "q1", questTitle = "Getting Started", questDescription = "Meet everyone", currentObjective = "Talk to 1 person", questType = 1, moneyReward = 100, daysLeft = -1, accepted = true, completed = false });
        farm.buildings.Add(new Building { buildingType = "Barn", tileX = 5, tileY = 8, tilesWide = 4, tilesHigh = 3, isCabin = false, indoors = new GameLocation { NameOrUniqueName = "Barn123" } });
        farm.animals.Add(101, new FarmAnimal { Name = "Bessie", displayName = "Bessie", type = "White Cow", displayType = "Dairy Cow", age = 5, health = 10, happiness = 200, fullness = 100, friendshipTowardFarmer = 75, buildingTypeILiveIn = "Barn", TilePoint = new Point(8, 9) });
        var town = new GameLocation { NameOrUniqueName = "Town", IsOutdoors = true, IsFarm = false };
        town.characters.Add(new NPC { Name = "Lewis", displayName = "Lewis", TilePoint = new Point(20, 20) });
        Game1.locations.Add(town);

        TickMany(15);
        var worldState = State();
        Check("state_world_written", worldState != null);
        if (worldState != null)
        {
            var root = worldState.RootElement;
            var game = root.GetProperty("game");
            var world = root.GetProperty("world");
            var player = root.GetProperty("player");
            Check("state_mode_playing", game.GetProperty("mode").GetInt32() == 3 && game.GetProperty("modeName").GetString() == "playing");
            Check("state_location", world.GetProperty("location").GetString() == "Farm" && world.GetProperty("locationType").GetString() == "StardewValley.Farm" &&
                world.GetProperty("isFarm").GetBoolean() && world.GetProperty("outdoors").GetBoolean());
            Check("state_date_clock", world.GetProperty("year").GetInt32() == 2 && world.GetProperty("season").GetInt32() == 1 &&
                world.GetProperty("seasonName").GetString() == "summer" && world.GetProperty("dayOfMonth").GetInt32() == 12 &&
                world.GetProperty("timeOfDay").GetInt32() == 1010 && world.GetProperty("clock").GetString() == "10:10" &&
                world.GetProperty("dayOfWeek").GetString() == "Monday");
            Check("state_weather", world.GetProperty("weather").GetString() == "Rain" && world.GetProperty("weatherForTomorrow").GetString() == "Sun" &&
                world.GetProperty("isRaining").GetBoolean() && !world.GetProperty("isSnowing").GetBoolean());
            Check("state_map_and_farm_summary", world.GetProperty("map").GetProperty("width").GetInt32() == 80 &&
                world.GetProperty("map").GetProperty("height").GetInt32() == 64 &&
                world.GetProperty("farm").GetProperty("buildings").GetInt32() == 1 &&
                world.GetProperty("farm").GetProperty("animalsOnFarm").GetInt32() == 1);
            Check("state_player_values", player.GetProperty("present").GetBoolean() && player.GetProperty("tileX").GetInt32() == 10 &&
                player.GetProperty("tileY").GetInt32() == 12 && player.GetProperty("money").GetInt32() == 500 &&
                player.GetProperty("health").GetInt32() == 90 && player.GetProperty("maxHealth").GetInt32() == 100 &&
                Math.Abs(player.GetProperty("stamina").GetDouble() - 200.0) < 0.001 &&
                player.GetProperty("maxStamina").GetInt32() == 270 && player.GetProperty("facing").GetInt32() == 2 &&
                player.GetProperty("canMove").GetBoolean());
            Check("state_player_skills", player.GetProperty("skills").GetProperty("farming").GetInt32() == 2 &&
                player.GetProperty("skills").GetProperty("mining").GetInt32() == 3 &&
                player.GetProperty("skills").GetProperty("fishing").GetInt32() == 4 &&
                player.GetProperty("skills").GetProperty("foraging").GetInt32() == 5 &&
                player.GetProperty("skills").GetProperty("combat").GetInt32() == 6 &&
                player.GetProperty("activeSlot").GetInt32() == 0 &&
                player.GetProperty("activeItem").GetProperty("itemId").GetString() == "Hoe" &&
                player.GetProperty("activeItem").GetProperty("isTool").GetBoolean());
            var inv = player.GetProperty("inventory");
            Check("state_inventory", inv.GetProperty("available").GetBoolean() && inv.GetProperty("size").GetInt32() == 36 &&
                inv.GetProperty("items").GetArrayLength() == 6);
            var invItems = inv.GetProperty("items");
            Check("state_inventory_tool_details", invItems[0].GetProperty("slot").GetInt32() == 0 &&
                invItems[1].GetProperty("tool").GetProperty("waterLeft").GetInt32() == 40 &&
                invItems[1].GetProperty("tool").GetProperty("isBottomless").GetBoolean() == false);
            var equip = player.GetProperty("equipment");
            Check("state_equipment", equip.GetProperty("hat").GetProperty("displayName").GetString() == "Straw Hat" &&
                equip.GetProperty("boots").GetProperty("displayName").GetString() == "Rubber Boots" &&
                equip.GetProperty("leftRing").ValueKind == JsonValueKind.Null);
            var chars = root.GetProperty("characters");
            Check("state_characters_npc", chars.GetArrayLength() == 2 &&
                chars[0].GetProperty("kind").GetString() == "npc" && chars[0].GetProperty("name").GetString() == "Abigail" &&
                chars[0].GetProperty("tileX").GetInt32() == 11 && chars[0].GetProperty("birthday").GetProperty("day").GetInt32() == 13 &&
                chars[0].GetProperty("friendship").GetProperty("points").GetInt32() == 500 &&
                chars[0].GetProperty("friendship").GetProperty("hearts").GetInt32() == 2);
            Check("state_characters_monster", chars[1].GetProperty("kind").GetString() == "monster" && chars[1].GetProperty("name").GetString() == "Bat");
            var quests = root.GetProperty("quests");
            Check("state_quests", quests.GetArrayLength() == 1 && quests[0].GetProperty("id").GetString() == "q1" &&
                quests[0].GetProperty("title").GetString() == "Getting Started" && quests[0].GetProperty("moneyReward").GetInt32() == 100);
            Check("state_event_inactive", root.GetProperty("event").GetProperty("active").GetBoolean() == false);
            Check("state_menu_detail_null", root.GetProperty("activeMenuDetail").ValueKind == JsonValueKind.Null);
        }
        var sv1 = State()!.RootElement.GetProperty("snapshotVersion").GetInt64();
        TickMany(15);
        var sv2 = State()!.RootElement.GetProperty("snapshotVersion").GetInt64();
        Check("state_snapshot_version_increments", sv2 > sv1, "v1=" + sv1 + " v2=" + sv2);

        // 3. Read-only actions ---------------------------------------------------------
        var ping = RunAction("ping");
        Check("action_ping", Ok(ping) && Data(ping).GetProperty("pong").GetBoolean() && Data(ping).GetProperty("bound").GetBoolean() &&
            Data(ping).GetProperty("coreReady").GetBoolean() && Data(ping).GetProperty("schema").GetInt32() == 2);
        Check("result_schema2_fields", ping != null && Root(ping).GetProperty("schema").GetInt32() == 2 &&
            Root(ping).GetProperty("protocol").GetString() == "mumu-automation/2" &&
            Root(ping).GetProperty("duplicate").GetBoolean() == false &&
            Root(ping).TryGetProperty("startedTick", out _) && Root(ping).TryGetProperty("tick", out _) &&
            Root(ping).TryGetProperty("completedAt", out _) && Root(ping).GetProperty("state").GetProperty("schema").GetInt32() == 2);
        var getCaps = RunAction("get_capabilities");
        Check("action_get_capabilities", Ok(getCaps) && Data(getCaps).GetProperty("supportedCount").GetInt32() >= 29 &&
            Data(getCaps).GetProperty("unsupported").TryGetProperty("fish", out _) &&
            Data(getCaps).GetProperty("actions").GetArrayLength() >= 38);
        var getState = RunAction("get_state");
        Check("action_get_state", Ok(getState) && Data(getState).GetProperty("captured").GetBoolean() &&
            InlineState(getState).GetProperty("snapshotVersion").GetInt64() > sv2);

        var locations = RunAction("get_locations");
        Check("action_get_locations", Ok(locations) && Data(locations).GetProperty("count").GetInt32() == 2 &&
            Data(locations).GetProperty("items")[0].GetProperty("name").GetString() == "Farm" &&
            Data(locations).GetProperty("items")[1].GetProperty("name").GetString() == "Town");
        var npcs = RunAction("get_npcs");
        Check("action_get_npcs_current", Ok(npcs) && Data(npcs).GetProperty("location").GetString() == "Farm" &&
            Data(npcs).GetProperty("count").GetInt32() == 1 && Data(npcs).GetProperty("items")[0].GetProperty("name").GetString() == "Abigail");
        var npcsAll = RunAction("get_npcs", new() { ["includeMonsters"] = true });
        Check("action_get_npcs_monsters", Ok(npcsAll) && Data(npcsAll).GetProperty("count").GetInt32() == 2);
        var npcsTown = RunAction("get_npcs", new() { ["location"] = "Town" });
        Check("action_get_npcs_location", Ok(npcsTown) && Data(npcsTown).GetProperty("items")[0].GetProperty("name").GetString() == "Lewis");
        var npcsBad = RunAction("get_npcs", new() { ["location"] = "Nowhere" });
        Check("action_get_npcs_missing", !Ok(npcsBad) && Code(npcsBad) == "NOT_FOUND");
        var npcsBadArg = RunAction("get_npcs", new() { ["includeMonsters"] = "yes" });
        Check("action_get_npcs_badarg", !Ok(npcsBadArg) && Code(npcsBadArg) == "BAD_ARGUMENT");

        var farmDoc = RunAction("get_farm");
        Check("action_get_farm_buildings", Ok(farmDoc) && Data(farmDoc).GetProperty("buildingCount").GetInt32() == 1 &&
            Data(farmDoc).GetProperty("buildings")[0].GetProperty("type").GetString() == "Barn" &&
            Data(farmDoc).GetProperty("buildings")[0].GetProperty("x").GetInt32() == 5 &&
            Data(farmDoc).GetProperty("buildings")[0].GetProperty("width").GetInt32() == 4 &&
            Data(farmDoc).GetProperty("buildings")[0].GetProperty("indoors").GetString() == "Barn123");
        Check("action_get_farm_animals", Data(farmDoc).GetProperty("animalCount").GetInt32() == 1 &&
            Data(farmDoc).GetProperty("animals")[0].GetProperty("name").GetString() == "Bessie" &&
            Data(farmDoc).GetProperty("animals")[0].GetProperty("type").GetString() == "White Cow" &&
            Data(farmDoc).GetProperty("animals")[0].GetProperty("friendship").GetInt32() == 75 &&
            Data(farmDoc).GetProperty("animals")[0].GetProperty("location").GetString() == "Farm" &&
            Data(farmDoc).GetProperty("greenhouseUnlocked").GetBoolean());

        var tile = RunAction("get_tile", new() { ["x"] = 5, ["y"] = 6 });
        Check("action_get_tile_object", Ok(tile) && Data(tile).GetProperty("inBounds").GetBoolean() &&
            Data(tile).GetProperty("passable").GetBoolean() && !Data(tile).GetProperty("water").GetBoolean() &&
            Data(tile).GetProperty("object").GetProperty("itemId").GetString() == "390" &&
            Data(tile).GetProperty("object").GetProperty("stack").GetInt32() == 4 &&
            Data(tile).GetProperty("terrainFeature").ValueKind == JsonValueKind.Null);
        var tileWater = RunAction("get_tile", new() { ["x"] = 5, ["y"] = 7 });
        Check("action_get_tile_water", Ok(tileWater) && Data(tileWater).GetProperty("water").GetBoolean());
        var tileBlocked = RunAction("get_tile", new() { ["x"] = 6, ["y"] = 6 });
        Check("action_get_tile_blocked", Ok(tileBlocked) && !Data(tileBlocked).GetProperty("passable").GetBoolean());
        var tileCrop = RunAction("get_tile", new() { ["x"] = 7, ["y"] = 7 });
        Check("action_get_tile_crop", Ok(tileCrop) &&
            Data(tileCrop).GetProperty("terrainFeature").GetProperty("kind").GetString() == "HoeDirt" &&
            Data(tileCrop).GetProperty("terrainFeature").GetProperty("watered").GetBoolean() &&
            Data(tileCrop).GetProperty("terrainFeature").GetProperty("crop").GetProperty("readyToHarvest").GetBoolean() &&
            Data(tileCrop).GetProperty("terrainFeature").GetProperty("crop").GetProperty("harvestId").GetString() == "24");
        var tileChar = RunAction("get_tile", new() { ["x"] = 11, ["y"] = 12 });
        Check("action_get_tile_character", Ok(tileChar) && Data(tileChar).GetProperty("characters").GetArrayLength() == 1 &&
            Data(tileChar).GetProperty("characters")[0].GetProperty("name").GetString() == "Abigail");
        var tileOut = RunAction("get_tile", new() { ["x"] = 200, ["y"] = 3 });
        Check("action_get_tile_out_of_bounds", Ok(tileOut) && !Data(tileOut).GetProperty("inBounds").GetBoolean() &&
            Data(tileOut).GetProperty("passable").ValueKind == JsonValueKind.Null && Data(tileOut).GetProperty("object").ValueKind == JsonValueKind.Null);
        var tileBad = RunAction("get_tile", new() { ["x"] = 5 });
        Check("action_get_tile_badarg", !Ok(tileBad) && Code(tileBad) == "BAD_ARGUMENT");

        farm.AddObject(12, 12, new StardewValley.Object { ItemId = "18", QualifiedItemId = "(O)18", Name = "Daffodil", DisplayName = "Daffodil", Stack = 1, Category = -81, CanBeGrabbed = true });
        farm.AddObject(11, 13, new StardewValley.Object { ItemId = "421", QualifiedItemId = "(O)421", Name = "Sunflower", DisplayName = "Sunflower", Stack = 1, Category = -80, CanBeGrabbed = true });
        var objects = RunAction("get_objects", new() { ["x"] = 10, ["y"] = 12, ["radius"] = 8, ["limit"] = 2, ["terrain"] = true });
        Check("action_get_objects_filter_sort", Ok(objects) && Data(objects).GetProperty("matchedObjects").GetInt32() == 3 &&
            Data(objects).GetProperty("objects").GetArrayLength() == 2 &&
            Data(objects).GetProperty("objects")[0].GetProperty("x").GetInt32() == 11 &&
            Data(objects).GetProperty("objects")[0].GetProperty("y").GetInt32() == 13 &&
            Data(objects).GetProperty("objects")[1].GetProperty("x").GetInt32() == 12 &&
            Data(objects).GetProperty("matchedTerrainFeatures").GetInt32() >= 1 &&
            Data(objects).GetProperty("terrainFeatures").GetArrayLength() >= 1);
        var objectsBad = RunAction("get_objects", new() { ["radius"] = 99 });
        Check("action_get_objects_badarg", !Ok(objectsBad) && Code(objectsBad) == "BAD_ARGUMENT");

        // 4. Core time / money / stamina / warp ---------------------------------------
        var pause = RunAction("pause_time");
        Check("action_pause_time", Ok(pause) && Game1.isTimePaused);
        var resume = RunAction("resume_time");
        Check("action_resume_time", Ok(resume) && !Game1.isTimePaused);
        var setTime = RunAction("set_time", new() { ["time"] = 1230 });
        Check("action_set_time", Ok(setTime) && Game1.timeOfDay == 1230 && Game1.outdoorLight.R == 255 &&
            Data(setTime).GetProperty("previous").GetInt32() == 1010 && Data(setTime).GetProperty("now").GetInt32() == 1230);
        var badTime = RunAction("set_time", new() { ["time"] = 605 });
        Check("action_set_time_invalid", !Ok(badTime) && Code(badTime) == "BAD_ARGUMENT" && Game1.timeOfDay == 1230);
        var setMoney = RunAction("set_money", new() { ["amount"] = 1000 });
        Check("action_set_money", Ok(setMoney) && farmer.Money == 1000 && Data(setMoney).GetProperty("now").GetInt32() == 1000);
        var addMoney = RunAction("add_money", new() { ["delta"] = 250 });
        Check("action_add_money", Ok(addMoney) && farmer.Money == 1250 && Data(addMoney).GetProperty("now").GetInt32() == 1250);
        var clampMoney = RunAction("add_money", new() { ["delta"] = -999999 });
        Check("action_add_money_clamps", Ok(clampMoney) && farmer.Money == 0);
        var badMoney = RunAction("set_money", new() { ["amount"] = -1 });
        Check("action_set_money_invalid", !Ok(badMoney) && Code(badMoney) == "BAD_ARGUMENT");
        farmer.Money = 500;
        var setStamina = RunAction("set_stamina", new() { ["value"] = 42.5 });
        Check("action_set_stamina", Ok(setStamina) && Math.Abs(farmer.Stamina - 42.5f) < 0.001f);
        var staminaClamp = RunAction("set_stamina", new() { ["value"] = 9999 });
        Check("action_set_stamina_clamp", Ok(staminaClamp) && Math.Abs(farmer.Stamina - 270f) < 0.001f);
        var badStamina = RunAction("set_stamina", new() { ["value"] = -3 });
        Check("action_set_stamina_invalid", !Ok(badStamina) && Code(badStamina) == "BAD_ARGUMENT");

        var warp = RunAction("warp", new() { ["location"] = "Town", ["x"] = 22, ["y"] = 33 });
        Check("action_warp", Ok(warp) && Game1.LastWarpLocation == "Town" && Game1.LastWarpX == 22 && Game1.LastWarpY == 33 &&
            !Game1.LastWarpFace && Game1.LastWarpFade);
        // Restore position for subsequent tests.
        farmer.TilePoint = new Point(10, 12);
        farmer.Position = new Vector2(640f, 768f);
        var badWarp = RunAction("warp", new() { ["location"] = "../Farm", ["x"] = 1, ["y"] = 2 });
        Check("action_warp_invalid", !Ok(badWarp) && Code(badWarp) == "BAD_ARGUMENT");

        // 5. Inventory actions --------------------------------------------------------
        var select = RunAction("select_slot", new() { ["slot"] = 3 });
        Check("action_select_slot", Ok(select) && farmer.CurrentToolIndex == 3 &&
            Data(select).GetProperty("item").GetProperty("itemId").GetString() == "194" &&
            Data(select).GetProperty("previous").GetInt32() == 0);
        var selectBad = RunAction("select_slot", new() { ["slot"] = 12 });
        Check("action_select_slot_invalid", !Ok(selectBad) && Code(selectBad) == "BAD_ARGUMENT" && farmer.CurrentToolIndex == 3);
        var swap = RunAction("swap_slots", new() { ["from"] = 2, ["to"] = 7 });
        Check("action_swap_slots", Ok(swap) && ReferenceEquals(farmer.Items[7], seeds) && farmer.Items[2] == null &&
            Data(swap).GetProperty("changed").GetBoolean() &&
            Data(swap).GetProperty("fromItem").GetProperty("itemId").GetString() == "472");
        var swapBack = RunAction("swap_slots", new() { ["from"] = 2, ["to"] = 7 });
        Check("action_swap_slots_roundtrip", Ok(swapBack) && ReferenceEquals(farmer.Items[2], seeds) && farmer.Items[7] == null);
        var swapSame = RunAction("swap_slots", new() { ["from"] = 2, ["to"] = 2 });
        Check("action_swap_slots_noop", Ok(swapSame) && !Data(swapSame).GetProperty("changed").GetBoolean());
        var swapBad = RunAction("swap_slots", new() { ["from"] = 2, ["to"] = 40 });
        Check("action_swap_slots_invalid", !Ok(swapBad) && Code(swapBad) == "BAD_ARGUMENT");

        var consume = RunAction("consume", new() { ["slot"] = 3 });
        Check("action_consume_slot", Ok(consume) && food.Stack == 2 && Farmer.EatCalls == 1 &&
            Math.Abs(farmer.Stamina - 270f) < 0.001f); // fake adds 10 then clamps to MaxStamina
        Check("action_consume_data", Data(consume).GetProperty("consumed").GetInt32() == 1 &&
            Data(consume).GetProperty("stackAfter").GetInt32() == 2 &&
            Data(consume).GetProperty("item").GetProperty("itemId").GetString() == "194");
        var consumeByName = RunAction("consume", new() { ["item"] = "Fried Egg" });
        Check("action_consume_item_name", Ok(consumeByName) && food.Stack == 1);
        var consumeStone = RunAction("consume", new() { ["slot"] = 4 });
        Check("action_consume_nonfood", !Ok(consumeStone) && Code(consumeStone) == "BAD_ARGUMENT");
        var consumeMissing = RunAction("consume", new() { ["item"] = "No Such Food" });
        Check("action_consume_missing", !Ok(consumeMissing) && Code(consumeMissing) == "NOT_FOUND");
        Farmer.EatRefuse = true;
        var consumeRefused = RunAction("consume", new() { ["slot"] = 3 });
        Check("action_consume_refused", !Ok(consumeRefused) && Code(consumeRefused) == "ACTION_FAILED" && food.Stack == 1);
        Farmer.EatRefuse = false;
        // Delayed eating animation (matches real Farmer.eatObject): stack decrements now, effects
        // and completion arrive ticks later through the pending-operation state machine.
        var food2 = new StardewValley.Object { ItemId = "195", QualifiedItemId = "(O)195", Name = "Hashbrowns", DisplayName = "Hashbrowns", Stack = 2, Category = -7, Edibility = 15 };
        farmer.Items[8] = food2;
        farmer.Stamina = 100f;
        Farmer.EatDelayTicks = 3;
        var consumeAsync = RunAction("consume", new() { ["slot"] = 8 });
        Farmer.EatDelayTicks = 0;
        Check("action_consume_async", Ok(consumeAsync) && food2.Stack == 1 && Farmer.EatCalls == 4 &&
            Math.Abs(farmer.Stamina - 110f) < 0.001f && !farmer.isEating &&
            Data(consumeAsync).GetProperty("consumed").GetInt32() == 1 &&
            Data(consumeAsync).GetProperty("stackAfter").GetInt32() == 1 &&
            Data(consumeAsync).GetProperty("ticks").GetInt32() >= 3,
            "ok=" + Ok(consumeAsync) + " stack=" + food2.Stack + " stamina=" + farmer.Stamina + " ticks=" +
            (consumeAsync == null ? -1 : Data(consumeAsync).GetProperty("ticks").GetInt32()));
        var consumePromise = InlineState(consumeAsync).GetProperty("player").GetProperty("stamina").GetDouble();
        Check("action_consume_async_state_after", Math.Abs(consumePromise - 110.0) < 0.001);

        // 6. Tool / plant / harvest / interact ---------------------------------------
        farmer.TilePoint = new Point(10, 12);
        farmer.Position = new Vector2(640f, 768f);
        farmer.CurrentToolIndex = 0;
        farmer.Stamina = 100f;
        var useHoe = RunAction("use_tool", new() { ["slot"] = 0, ["x"] = 10, ["y"] = 11 });
        Check("action_use_tool_hoe", Ok(useHoe) && hoe.DoFunctionCalls == 1 && hoe.LastPower == 1 &&
            hoe.LastX == 10 * 64 + 32 && hoe.LastY == 11 * 64 + 32 && farmer.FacingDirection == 0 &&
            Math.Abs(farmer.Stamina - 98f) < 0.001f && Data(useHoe).GetProperty("tool").GetString() == "Hoe" &&
            Data(useHoe).GetProperty("tileX").GetInt32() == 10 && Data(useHoe).GetProperty("tileY").GetInt32() == 11);
        Check("action_use_tool_hoe_created_dirt", farm.GetDirt(10, 11) != null);
        var useCan = RunAction("use_tool", new() { ["tool"] = "watering_can", ["x"] = 10, ["y"] = 11 });
        Check("action_use_tool_wateringcan", Ok(useCan) && can.DoFunctionCalls == 1 && can.WaterLeft == 39 &&
            farm.GetDirt(10, 11)!.Watered && Data(useCan).GetProperty("waterLeftBefore").GetInt32() == 40 &&
            Data(useCan).GetProperty("waterLeftAfter").GetInt32() == 39 && farmer.CurrentToolIndex == 1);
        var useDiagonal = RunAction("use_tool", new() { ["slot"] = 0, ["x"] = 9, ["y"] = 11 });
        Check("action_use_tool_rejects_diagonal", !Ok(useDiagonal) && Code(useDiagonal) == "PRECONDITION_FAILED");
        var useFar = RunAction("use_tool", new() { ["slot"] = 0, ["x"] = 12, ["y"] = 12 });
        Check("action_use_tool_rejects_far", !Ok(useFar) && Code(useFar) == "PRECONDITION_FAILED");
        var useWeapon = RunAction("use_tool", new() { ["tool"] = "Rusty Sword" });
        Check("action_use_tool_weapon_unsupported", !Ok(useWeapon) && Code(useWeapon) == "UNSUPPORTED");
        var useUnknownTool = RunAction("use_tool", new() { ["tool"] = "NoSuchTool" });
        Check("action_use_tool_not_found", !Ok(useUnknownTool) && Code(useUnknownTool) == "NOT_FOUND");
        var useBadArgs = RunAction("use_tool", new() { ["slot"] = 0, ["x"] = 10 });
        Check("action_use_tool_bad_coords", !Ok(useBadArgs) && Code(useBadArgs) == "BAD_ARGUMENT");
        farmer.CurrentToolIndex = 0;
        farmer.UsingTool = true;
        var useBusy = RunAction("use_tool", new() { ["slot"] = 0 });
        Check("action_use_tool_busy", !Ok(useBusy) && Code(useBusy) == "PRECONDITION_FAILED");
        farmer.UsingTool = false;
        farmer.FacingDirection = 2;
        var beforeFacing = farmer.FacingDirection;
        var useFacing = RunAction("use_tool", new() { ["slot"] = 0 });
        Check("action_use_tool_facing_default", Ok(useFacing) && hoe.DoFunctionCalls == 2 && beforeFacing == 2 &&
            Data(useFacing).GetProperty("tileX").GetInt32() == 10 && Data(useFacing).GetProperty("tileY").GetInt32() == 13);

        // plant on dirt at (11,12) (east of player at 10,12)
        farm.SetFeature(11, 12, new HoeDirt());
        farmer.CurrentToolIndex = 0;
        var plant = RunAction("plant", new() { ["slot"] = 2, ["x"] = 11, ["y"] = 12 });
        Check("action_plant", Ok(plant) && farm.GetDirt(11, 12)!.crop != null && seeds.Stack == 4 &&
            farmer.CurrentToolIndex == 2 && Data(plant).GetProperty("planted").GetBoolean() &&
            Data(plant).GetProperty("stackBefore").GetInt32() == 5 && Data(plant).GetProperty("stackAfter").GetInt32() == 4 &&
            Data(plant).GetProperty("cropAfter").GetProperty("harvestId").GetString() == "472");
        var plantAgain = RunAction("plant", new() { ["slot"] = 2, ["x"] = 11, ["y"] = 12 });
        Check("action_plant_occupied", !Ok(plantAgain) && Code(plantAgain) == "PRECONDITION_FAILED");
        var plantNoDirt = RunAction("plant", new() { ["slot"] = 2, ["x"] = 9, ["y"] = 12 });
        Check("action_plant_no_dirt", !Ok(plantNoDirt) && Code(plantNoDirt) == "PRECONDITION_FAILED");
        var plantFar = RunAction("plant", new() { ["slot"] = 2, ["x"] = 15, ["y"] = 12 });
        Check("action_plant_far", !Ok(plantFar) && Code(plantFar) == "PRECONDITION_FAILED");
        farm.SetFeature(9, 12, new HoeDirt { CanPlantResult = false });
        var plantRefused = RunAction("plant", new() { ["slot"] = 2, ["x"] = 9, ["y"] = 12 });
        Check("action_plant_season_refused", !Ok(plantRefused) && Code(plantRefused) == "PRECONDITION_FAILED");
        farm.SetFeature(9, 12, new HoeDirt());
        Utility.ForcePlaceFailure = true;
        var plantRejected = RunAction("plant", new() { ["slot"] = 2, ["x"] = 9, ["y"] = 12 });
        Check("action_plant_game_rejected", !Ok(plantRejected) && Code(plantRejected) == "ACTION_FAILED" &&
            !Data(plantRejected).GetProperty("planted").GetBoolean() && seeds.Stack == 4);
        Utility.ForcePlaceFailure = false;
        var plantNotSeed = RunAction("plant", new() { ["slot"] = 4, ["x"] = 9, ["y"] = 12 });
        Check("action_plant_not_seed", !Ok(plantNotSeed) && Code(plantNotSeed) == "BAD_ARGUMENT");
        var plantAutoSlot = RunAction("plant", new() { ["x"] = 9, ["y"] = 12 });
        Check("action_plant_auto_slot", Ok(plantAutoSlot) && seeds.Stack == 3 && farmer.CurrentToolIndex == 2 &&
            farm.GetDirt(9, 12)!.crop != null);

        // harvest: use dirt at (7,7): far from player (10,12); move adjacent first
        farmer.TilePoint = new Point(8, 7);
        farmer.Position = new Vector2(8 * 64 + 32, 7 * 64 + 32);
        var harvest = RunAction("harvest", new() { ["x"] = 7, ["y"] = 7 });
        Check("action_harvest", Ok(harvest) && farm.GetDirt(7, 7)!.crop == null &&
            Data(harvest).GetProperty("harvested").GetBoolean() &&
            Data(harvest).GetProperty("cropBefore").GetProperty("harvestId").GetString() == "24");
        var harvestEmpty = RunAction("harvest", new() { ["x"] = 7, ["y"] = 7 });
        Check("action_harvest_empty", !Ok(harvestEmpty) && Code(harvestEmpty) == "PRECONDITION_FAILED");
        farm.SetFeature(6, 7, new HoeDirt { crop = new Crop { fullyGrown = false, ReadyToHarvest = false } });
        var harvestUnripe = RunAction("harvest", new() { ["x"] = 6, ["y"] = 7 });
        Check("action_harvest_unripe", !Ok(harvestUnripe) && Code(harvestUnripe) == "PRECONDITION_FAILED");
        farm.SetFeature(6, 7, new HoeDirt { crop = new Crop { fullyGrown = true, ReadyToHarvest = true }, PerformUseActionResult = false });
        farmer.TilePoint = new Point(7, 7);
        farmer.Position = new Vector2(7 * 64 + 32, 7 * 64 + 32);
        var harvestRefused = RunAction("harvest", new() { ["x"] = 6, ["y"] = 7 });
        Check("action_harvest_refused", !Ok(harvestRefused) && Code(harvestRefused) == "ACTION_FAILED" &&
            farm.GetDirt(6, 7)!.crop != null);
        var harvestFar = RunAction("harvest", new() { ["x"] = 20, ["y"] = 20 });
        Check("action_harvest_far", !Ok(harvestFar) && Code(harvestFar) == "PRECONDITION_FAILED");
        farmer.TilePoint = new Point(8, 7);
        farmer.Position = new Vector2(8 * 64 + 32, 7 * 64 + 32);

        // interact: pick up spawned object at adjacent tile (9,7) (player at 8,7)
        farm.AddObject(9, 7, new StardewValley.Object { ItemId = "18", QualifiedItemId = "(O)18", Name = "Daffodil", DisplayName = "Daffodil", Stack = 1, Category = -81, CanBeGrabbed = true, IsSpawnedObject = true });
        var interact = RunAction("interact", new() { ["x"] = 9, ["y"] = 7 });
        Check("action_interact_pickup", Ok(interact) && Data(interact).GetProperty("handled").GetBoolean() &&
            farm.getObjectAt(9, 7, false) == null && Game1.InteractPickedUpCount == 1 &&
            InlineState(interact).GetProperty("player").GetProperty("inventory").GetProperty("items").GetArrayLength() >= 7);
        var interactNothing = RunAction("interact", new() { ["x"] = 8, ["y"] = 8 });
        Check("action_interact_nothing", Ok(interactNothing) && !Data(interactNothing).GetProperty("handled").GetBoolean());
        var interactFar = RunAction("interact", new() { ["x"] = 20, ["y"] = 20 });
        Check("action_interact_far", !Ok(interactFar) && Code(interactFar) == "PRECONDITION_FAILED");
        // facing-tile default: move player, face right, put object at right tile
        farmer.TilePoint = new Point(9, 13);
        farmer.Position = new Vector2(9 * 64 + 32, 13 * 64 + 32);
        farmer.FacingDirection = 1;
        farm.AddObject(10, 13, new StardewValley.Object { ItemId = "18", QualifiedItemId = "(O)18", Name = "Daffodil", DisplayName = "Daffodil", Stack = 1, Category = -81, CanBeGrabbed = true });
        var interactFacing = RunAction("interact");
        Check("action_interact_facing_tile", Ok(interactFacing) && Data(interactFacing).GetProperty("tileX").GetInt32() == 10 &&
            Data(interactFacing).GetProperty("tileY").GetInt32() == 13 && Data(interactFacing).GetProperty("handled").GetBoolean() &&
            farm.getObjectAt(10, 13, false) == null);

        // 7. NPC dialogue / dialogue actions / menus ---------------------------------
        farmer.TilePoint = new Point(10, 12);
        farmer.Position = new Vector2(640f, 768f);
        farmer.FacingDirection = 2;
        abigail.CheckActionCalls = 0;
        var talk = RunAction("talk", new() { ["npc"] = "Abigail" });
        Check("action_talk", Ok(talk) && abigail.CheckActionCalls == 1 && Game1.dialogueUp &&
            Game1.activeClickableMenu is DialogueBox && Data(talk).GetProperty("handled").GetBoolean() &&
            Data(talk).GetProperty("dialogueUp").GetBoolean() && farmer.FacingDirection == 1,
            "ok=" + Ok(talk) + " calls=" + abigail.CheckActionCalls + " dialogueUp=" + Game1.dialogueUp +
            " menu=" + Game1.activeClickableMenu?.GetType().Name + " facing=" + farmer.FacingDirection +
            " data=" + (talk == null ? "<null>" : Data(talk).ToString()));
        var menuState = RunAction("get_state");
        var detail = InlineState(menuState).GetProperty("activeMenuDetail");
        Check("state_menu_detail_dialogue", detail.GetProperty("type").GetString() == "StardewValley.Menus.DialogueBox" &&
            detail.GetProperty("isQuestion").GetBoolean() && detail.GetProperty("responses").GetArrayLength() == 2 &&
            detail.GetProperty("responses")[0].GetProperty("key").GetString() == "Yes" &&
            detail.GetProperty("responses")[1].GetProperty("text").GetString() == "No thanks" &&
            InlineState(menuState).GetProperty("game").GetProperty("isQuestion").GetBoolean());
        var box = (DialogueBox)Game1.activeClickableMenu!;
        var answerBadIndex = RunAction("answer_dialogue", new() { ["index"] = 5 });
        Check("action_answer_dialogue_bad_index", !Ok(answerBadIndex) && Code(answerBadIndex) == "BAD_ARGUMENT" && farm.AnswerDialogueCalls == 0);
        var answerBadKey = RunAction("answer_dialogue", new() { ["key"] = "Maybe" });
        Check("action_answer_dialogue_bad_key", !Ok(answerBadKey) && Code(answerBadKey) == "NOT_FOUND");
        var answerConflict = RunAction("answer_dialogue", new() { ["index"] = 0, ["key"] = "No" });
        Check("action_answer_dialogue_conflict", !Ok(answerConflict) && Code(answerConflict) == "BAD_ARGUMENT");
        var answer = RunAction("answer_dialogue", new() { ["key"] = "No" });
        Check("action_answer_dialogue", Ok(answer) && farm.AnswerDialogueCalls == 1 && farm.LastAnswer!.responseKey == "No" &&
            box.selectedResponse == -1 && box.OutroCalls == 1 && Data(answer).GetProperty("index").GetInt32() == 1 &&
            Data(answer).GetProperty("handled").GetBoolean());
        box.isQuestion = false;
        var advance = RunAction("advance_dialogue");
        Check("action_advance_dialogue", Ok(advance) && Game1.PressActionCalls == 1 && Data(advance).GetProperty("advanced").GetBoolean());
        var closeDialogue = RunAction("close_menu");
        Check("action_close_dialogue", Ok(closeDialogue) && box.CloseCalls == 1 && Game1.activeClickableMenu == null &&
            !Game1.dialogueUp && Data(closeDialogue).GetProperty("changed").GetBoolean() &&
            Data(closeDialogue).GetProperty("method").GetString() == "DialogueBox.closeDialogue");
        var advanceNone = RunAction("advance_dialogue");
        Check("action_advance_dialogue_none", !Ok(advanceNone) && Code(advanceNone) == "PRECONDITION_FAILED");
        var answerNone = RunAction("answer_dialogue", new() { ["index"] = 0 });
        Check("action_answer_dialogue_none", !Ok(answerNone) && Code(answerNone) == "PRECONDITION_FAILED");
        Game1.activeClickableMenu = new FakeOtherMenu();
        var closeOther = RunAction("close_menu");
        Check("action_close_menu_other", Ok(closeOther) && Game1.activeClickableMenu == null &&
            Data(closeOther).GetProperty("method").GetString() == "Game1.exitActiveMenu" &&
            Data(closeOther).GetProperty("previousMenu").GetString() == "StardewValley.Menus.FakeOtherMenu");
        var closeAgain = RunAction("close_menu");
        Check("action_close_menu_noop", Ok(closeAgain) && !Data(closeAgain).GetProperty("changed").GetBoolean());

        abigail.TilePoint = new Point(16, 12);
        var talkFar = RunAction("talk", new() { ["npc"] = "Abigail" });
        Check("action_talk_far", !Ok(talkFar) && Code(talkFar) == "PRECONDITION_FAILED");
        var talkUnknown = RunAction("talk", new() { ["npc"] = "Nobody" });
        Check("action_talk_unknown", !Ok(talkUnknown) && Code(talkUnknown) == "NOT_FOUND");
        abigail.TilePoint = new Point(11, 12);

        // 8. walk_to (async path movement) ------------------------------------------
        Game1.activeClickableMenu = null;
        farmer.TilePoint = new Point(10, 10);
        farmer.Position = new Vector2(10 * 64 + 32, 10 * 64 + 32);
        farmer.controller = null;
        var walk = RunAction("walk_to", new() { ["x"] = 13, ["y"] = 10 });
        Check("action_walk_to", Ok(walk) && farmer.TilePoint.X == 13 && farmer.TilePoint.Y == 10 && farmer.controller == null &&
            Data(walk).GetProperty("arrived").GetBoolean() && Data(walk).GetProperty("pathLength").GetInt32() == 3 &&
            Data(walk).GetProperty("ticks").GetInt32() >= 3 && Data(walk).GetProperty("fromX").GetInt32() == 10);
        var walkStarted = Root(walk).GetProperty("startedTick").GetInt64();
        var walkEnded = Root(walk).GetProperty("tick").GetInt64();
        Check("walk_to_is_async_across_ticks", walkEnded - walkStarted >= 3, "started=" + walkStarted + " ended=" + walkEnded);
        Check("walk_to_inline_state_moved", InlineState(walk).GetProperty("player").GetProperty("tileX").GetInt32() == 13 &&
            InlineState(walk).GetProperty("player").GetProperty("tileY").GetInt32() == 10);
        var walkNoop = RunAction("walk_to", new() { ["x"] = 13, ["y"] = 10 });
        Check("action_walk_to_already_there", Ok(walkNoop) && Data(walkNoop).GetProperty("alreadyThere").GetBoolean() &&
            Data(walkNoop).GetProperty("arrived").GetBoolean());
        farm.BlockedTiles.Add(new Point(14, 10));
        var walkNoPath = RunAction("walk_to", new() { ["x"] = 14, ["y"] = 10 });
        Check("action_walk_to_no_path", !Ok(walkNoPath) && Code(walkNoPath) == "NO_PATH" && farmer.controller == null);
        farm.BlockedTiles.Remove(new Point(14, 10));
        farmer.TilePoint = new Point(10, 10);
        farmer.Position = new Vector2(10 * 64 + 32, 10 * 64 + 32);
        var walkLimit = RunAction("walk_to", new() { ["x"] = 13, ["y"] = 10, ["max_tiles"] = 1 });
        Check("action_walk_to_limit", !Ok(walkLimit) && Code(walkLimit) == "LIMIT_EXCEEDED" &&
            Data(walkLimit).GetProperty("pathLength").GetInt32() == 3 && farmer.controller == null);
        farmer.TilePoint = new Point(10, 10);
        farmer.Position = new Vector2(10 * 64 + 32, 10 * 64 + 32);
        Game1.HoldFakeMovement = true;
        var walkTimeout = RunAction("walk_to", new() { ["x"] = 11, ["y"] = 10, ["timeout_ticks"] = 60 }, maxTicks: 500);
        Game1.HoldFakeMovement = false;
        Check("action_walk_to_timeout", !Ok(walkTimeout) && Code(walkTimeout) == "ACTION_TIMEOUT" && farmer.controller == null);
        farmer.TilePoint = new Point(10, 10);
        farmer.Position = new Vector2(10 * 64 + 32, 10 * 64 + 32);
        Game1.activeClickableMenu = new FakeOtherMenu();
        var walkMenuBlocked = RunAction("walk_to", new() { ["x"] = 11, ["y"] = 10 });
        Check("action_walk_to_menu_precondition", !Ok(walkMenuBlocked) && Code(walkMenuBlocked) == "PRECONDITION_FAILED");
        Game1.activeClickableMenu = null;
        farmer.controller = new PathFindController(farmer, farm, new Point(20, 10), 2);
        var walkBusy = RunAction("walk_to", new() { ["x"] = 12, ["y"] = 10 });
        Check("action_walk_to_controller_precondition", !Ok(walkBusy) && Code(walkBusy) == "PRECONDITION_FAILED");
        farmer.controller = null;
        farmer.TilePoint = new Point(10, 10);
        farmer.Position = new Vector2(10 * 64 + 32, 10 * 64 + 32);
        var walkBad = RunAction("walk_to", new() { ["x"] = 11, ["y"] = 10, ["max_tiles"] = 0 });
        Check("action_walk_to_badarg", !Ok(walkBad) && Code(walkBad) == "BAD_ARGUMENT");
        // Interrupted walk: remove the controller while in flight, then let the operation observe it.
        WriteCommand("walk-interrupt-1", "walk_to", new() { ["x"] = 10, ["y"] = 20 });
        TickMany(8);
        Check("walk_interrupt_started", farmer.controller != null);
        farmer.controller = null;
        JsonDocument? interrupted = null;
        for (var i = 0; i < 40; i++)
        {
            DoTick();
            var r = ReadJson("result.json");
            if (r != null && r.RootElement.GetProperty("id").GetString() == "walk-interrupt-1")
            {
                interrupted = r;
                break;
            }
        }
        Check("action_walk_to_interrupted", interrupted != null && !Ok(interrupted) && Code(interrupted) == "ACTION_FAILED" &&
            !Data(interrupted).GetProperty("arrived").GetBoolean());

        // 9. Save / title / unsupported / protocol validation -------------------------
        var loadInWorld = RunAction("load_save", new() { ["save"] = "Test Farm" });
        Check("action_load_save_requires_title", !Ok(loadInWorld) && Code(loadInWorld) == "PRECONDITION_FAILED");
        var unsupportedFish = RunAction("fish");
        Check("action_fish_unsupported", !Ok(unsupportedFish) && Code(unsupportedFish) == "UNSUPPORTED" &&
            Root(unsupportedFish).GetProperty("message").GetString()!.Contains("UNSUPPORTED"));
        var unsupportedSleep = RunAction("sleep");
        Check("action_sleep_unsupported", !Ok(unsupportedSleep) && Code(unsupportedSleep) == "UNSUPPORTED");
        var unsupportedAttack = RunAction("attack");
        Check("action_attack_unsupported", !Ok(unsupportedAttack) && Code(unsupportedAttack) == "UNSUPPORTED");
        var unknown = RunAction("definitely_not_an_action");
        Check("action_unknown", !Ok(unknown) && Code(unknown) == "UNKNOWN_ACTION");
        var unknownArg = RunAction("set_time", new() { ["time"] = 600, ["bogus"] = 1 });
        Check("action_unknown_argument_rejected", !Ok(unknownArg) && Code(unknownArg) == "BAD_ARGUMENT" && Game1.timeOfDay == 1230);
        WriteRawCommand("{\"schema\":1,\"id\":\"bad-args-1\",\"action\":\"ping\",\"args\":[1]}");
        TickMany(40);
        var badArgs = ReadJson("result.json");
        Check("args_must_be_object", badArgs != null && badArgs.RootElement.GetProperty("id").GetString() == "bad-args-1" &&
            !badArgs.RootElement.GetProperty("ok").GetBoolean() &&
            badArgs.RootElement.GetProperty("code").GetString() == "BAD_REQUEST");
        WriteRawCommand("{\"schema\":9,\"id\":\"bad-schema-1\",\"action\":\"ping\"}");
        TickMany(40);
        var badSchema = ReadJson("result.json");
        Check("bad_schema_rejected_with_result", badSchema != null && badSchema.RootElement.GetProperty("id").GetString() == "bad-schema-1" &&
            badSchema.RootElement.GetProperty("code").GetString() == "BAD_REQUEST");
        var staleMoneyBefore = Game1.player!.Money;
        WriteRawCommand("{\"schema\":2,\"session\":\"previous-process-session\",\"id\":\"stale-session-1\",\"action\":\"add_money\",\"args\":{\"delta\":5}}");
        JsonDocument? staleResult = null;
        for (var i = 0; i < 60; i++)
        {
            DoTick();
            var r = ReadJson("result.json");
            if (r != null && r.RootElement.GetProperty("id").GetString() == "stale-session-1")
            {
                staleResult = r;
                break;
            }
        }
        Check("stale_session_command_not_executed", staleResult != null &&
            !staleResult.RootElement.GetProperty("ok").GetBoolean() &&
            staleResult.RootElement.GetProperty("code").GetString() == "STALE_SESSION" &&
            Game1.player.Money == staleMoneyBefore &&
            !File.ReadAllText(Path.Combine(ipc, "executed-ids.txt")).Contains("stale-session-1"));
        WriteRawCommand("{bad json");
        TickMany(12);
        Check("invalid_command_does_not_crash", State() != null);
        var afterBad = RunAction("ping");
        Check("valid_command_after_invalid", Ok(afterBad));
        var sbHuge = new StringBuilder();
        sbHuge.Append("{\"schema\":2,\"id\":\"huge-1\",\"action\":\"ping\",\"args\":{\"x\":\"");
        sbHuge.Append('a', 40000);
        sbHuge.Append("\"}}");
        WriteRawCommand(sbHuge.ToString());
        TickMany(12);
        Check("oversized_command_rejected", State() != null && State()!.RootElement.GetProperty("commandErrors").GetInt32() > 0);
        var afterHuge = RunAction("ping");
        Check("valid_command_after_oversized", Ok(afterHuge));

        // 10. Idempotency and cross-restart ring -------------------------------------
        farmer.Money = 1000;
        WriteCommand("idem-money-1", "add_money", new() { ["delta"] = 25 });
        JsonDocument? idemFirst = null;
        for (var i = 0; i < 60; i++)
        {
            DoTick();
            var r = ReadJson("result.json");
            if (r != null && r.RootElement.GetProperty("id").GetString() == "idem-money-1")
            {
                idemFirst = r;
                break;
            }
        }
        Check("idem_first_executes", Ok(idemFirst) && farmer.Money == 1025);
        WriteCommand("idem-money-1", "add_money", new() { ["delta"] = 25 });
        TickMany(30);
        Check("idem_same_id_not_reexecuted", farmer.Money == 1025);
        var lastResult = ReadJson("result.json");
        Check("idem_duplicate_returns_result", lastResult != null && lastResult.RootElement.GetProperty("id").GetString() == "idem-money-1" &&
            Ok(lastResult));
        // Same id with a different action must be rejected as a conflict, never executed.
        WriteCommand("idem-money-1", "set_money", new() { ["amount"] = 1 });
        JsonDocument? conflict = null;
        for (var i = 0; i < 60; i++)
        {
            DoTick();
            var r = ReadJson("result.json");
            if (r != null && r.RootElement.GetProperty("id").GetString() == "idem-money-1" &&
                r.RootElement.GetProperty("action").GetString() == "set_money")
            {
                conflict = r;
                break;
            }
        }
        Check("idem_same_id_different_action_conflict", conflict != null && !Ok(conflict) &&
            Code(conflict) == "DUPLICATE_CONFLICT" && farmer.Money == 1025);
        // Idle ticks over the same command file must not grow the duplicate counter or rewrite state.
        var dupBefore = InlineState(RunAction("get_state")).GetProperty("duplicateCommands").GetInt32();
        TickMany(40);
        var dupAfter = InlineState(RunAction("get_state")).GetProperty("duplicateCommands").GetInt32();
        Check("idem_idle_polling_is_quiet", dupAfter == dupBefore, "before=" + dupBefore + " after=" + dupAfter);
        var ringPath = Path.Combine(ipc, "executed-ids.txt");
        Check("idem_ring_persisted", File.Exists(ringPath) && File.ReadAllText(ringPath).Contains("idem-money-1"));

        // A fresh mod instance (simulated game restart) loads the ring and must not replay the
        // old non-idempotent id even though its cache is empty.
        var events2 = new TestEvents();
        var log2 = new TestLogger();
        var entry2 = new AutomationEntry();
        entry2.Initialize(new TestContext(runDir, events2, log2));
        var handler2 = events2.TickHandler!;
        var tick2 = 0L;
        void DoTick2()
        {
            tick2++;
            Game1.AdvanceFakeMovement();
            handler2((TickEventArgs)ctor.Invoke(new object[] { tick2, 1 }));
        }
        File.Delete(Path.Combine(ipc, "result.json"));
        WriteCommand("idem-money-1", "add_money", new() { ["delta"] = 25 });
        JsonDocument? restartResult = null;
        for (var i = 0; i < 60; i++)
        {
            DoTick2();
            var r = ReadJson("result.json");
            if (r != null && r.RootElement.GetProperty("id").GetString() == "idem-money-1")
            {
                restartResult = r;
                break;
            }
        }
        Check("idem_restart_duplicate_not_reexecuted", restartResult != null && Ok(restartResult) &&
            Code(restartResult) == "DUPLICATE_IGNORED" && farmer.Money == 1025 &&
            Data(restartResult).GetProperty("duplicate").GetBoolean() &&
            !Data(restartResult).GetProperty("executed").GetBoolean());
        var ringLines = File.ReadAllLines(ringPath);
        Check("idem_ring_bounded", ringLines.Length <= 64);

        // 11. exit_to_title / load_save (via title-only state after resetting world) --
        var exitDoc = RunAction("exit_to_title");
        Check("action_exit_to_title", Ok(exitDoc) && Game1.exitToTitle && Data(exitDoc).GetProperty("requested").GetBoolean());
        var exitAgain = RunAction("exit_to_title");
        Check("exit_to_title_rejects_title", !Ok(exitAgain) && Code(exitAgain) == "PRECONDITION_FAILED");

        ResetTitle();
        TickMany(15);
        var titleState = State();
        Check("back_at_title_state", titleState != null && titleState.RootElement.GetProperty("game").GetProperty("mode").GetInt32() == 0);
        var loadBad = RunAction("load_save", new() { ["save"] = "../evil" });
        Check("action_load_save_invalid", !Ok(loadBad) && Code(loadBad) == "BAD_ARGUMENT");
        Game1.activeClickableMenu = new TitleMenu();
        var load = RunAction("load_save", new() { ["save"] = "Test Farm" });
        Check("action_load_save", Ok(load) && SaveGame.LastLoaded == "Test Farm" && SaveGame.LoadCalls == 1 &&
            !SaveGame.LastEmergency && !SaveGame.LastBackup && Data(load).GetProperty("requested").GetBoolean() &&
            Data(load).GetProperty("async").GetBoolean() &&
            Data(load).GetProperty("titleMenuDismissed").GetBoolean() &&
            Game1.activeClickableMenu == null && SaveGame.LastLoaded == "Test Farm",
            "ok=" + Ok(load) + " code=" + Code(load) + " data=" + (load == null ? "<null>" : Data(load).ToString()));
        TickMany(12);
        var loadingState = State();
        Check("load_save_game_finishes_loading", loadingState != null &&
            loadingState.RootElement.GetProperty("game").GetProperty("mode").GetInt32() == 3 &&
            loadingState.RootElement.GetProperty("game").GetProperty("hasLoadedGame").GetBoolean() &&
            loadingState.RootElement.GetProperty("game").GetProperty("activeMenu").ValueKind == JsonValueKind.Null &&
            loadingState.RootElement.GetProperty("world").GetProperty("location").GetString() == "Farm");
        var noOpDismiss = RunAction("close_menu");
        Check("load_save_has_no_stale_title_menu", Ok(noOpDismiss) && Game1.activeClickableMenu == null &&
            !Data(noOpDismiss).GetProperty("changed").GetBoolean());
        var loadNotTitle = RunAction("load_save", new() { ["save"] = "Test Farm" });
        Check("action_load_save_requires_title_loaded", !Ok(loadNotTitle) && Code(loadNotTitle) == "PRECONDITION_FAILED");
        ResetTitle();
        Game1.activeClickableMenu = new FakeOtherMenu();
        var loadUnexpectedMenu = RunAction("load_save", new() { ["save"] = "Test Farm" });
        Check("action_load_save_rejects_unexpected_menu", !Ok(loadUnexpectedMenu) &&
            Code(loadUnexpectedMenu) == "PRECONDITION_FAILED" && SaveGame.LoadCalls == 0 &&
            SaveGame.LastLoaded == null,
            "ok=" + Ok(loadUnexpectedMenu) + " code=" + Code(loadUnexpectedMenu) +
            " last=" + (SaveGame.LastLoaded ?? "<null>") + " loads=" + SaveGame.LoadCalls);
        ResetTitle();
        TickMany(15);

        // 12. Old protocol schema 1 command still accepted by schema 2 mod -------------
        ResetWorld();
        var legacy = RunAction("ping", null, "legacy-schema1", schema: 1);
        Check("schema1_command_still_accepted", Ok(legacy) && Root(legacy).GetProperty("schema").GetInt32() == 2);

        Finish();
        return _failed == 0 ? 0 : 1;
    }

    private static int _idSeq;

    private static void ResetTitle()
    {
        Game1.ResetForWorld();
        Game1.gameMode = 0;
        Game1.hasLoadedGame = false;
        Game1.newDay = false;
        Game1.isTimePaused = false;
        Game1.paused = false;
        Game1.exitToTitle = false;
        Game1.player = null;
        Game1.currentLocation = null;
        Game1.activeClickableMenu = null;
        Game1.currentLoader = null;
        Game1.dialogueUp = false;
        Game1.isQuestion = false;
        Game1.currentEvent = null;
    }

    private static void ResetWorld()
    {
        Game1.ResetForWorld();
    }

    private static void Finish()
    {
        Console.WriteLine("\n" + _passed + "/" + (_passed + _failed) + " passed, " + _failed + " failed");
        if (_failed > 0)
        {
            Console.WriteLine("FAILURES: " + string.Join(" | ", Failures));
        }
    }
}
