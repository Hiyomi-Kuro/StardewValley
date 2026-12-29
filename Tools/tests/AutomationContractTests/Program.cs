using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace AutomationContractTests;

/// <summary>
/// Host-side reflection-contract verification of MuMu.Automation against the real, unmodified
/// Stardew Valley 1.6.15.0 game assembly (StardewValley.dll 1.6.15.24354) from the 65 Android
/// reference assemblies. It loads the real metadata and asks the mod's GameBinding to resolve
/// every member by exact name/signature; it does not call into game code or touch a device.
/// </summary>
internal static class Program
{
    private static int _passed;
    private static int _failed;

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
            Console.WriteLine("FAIL " + name + (detail.Length > 0 ? " : " + detail : ""));
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: AutomationContractTests <refs dir containing StardewValley.dll>");
            return 2;
        }
        var refs = Path.GetFullPath(args[0]);
        var gameDll = Path.Combine(refs, "StardewValley.dll");
        if (!File.Exists(gameDll))
        {
            Console.Error.WriteLine("StardewValley.dll not found in " + refs);
            return 2;
        }
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            var candidate = Path.Combine(refs, name.Name + ".dll");
            return File.Exists(candidate) ? ctx.LoadFromAssemblyPath(candidate) : null;
        };
        Assembly game;
        try
        {
            game = AssemblyLoadContext.Default.LoadFromAssemblyPath(gameDll);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("could not load game metadata: " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
        Check("game_assembly_identity", game.GetName().Name == "StardewValley" && game.GetName().Version!.ToString() == "1.6.15.24354",
            game.FullName ?? "");

        var modAssembly = Assembly.Load("MuMu.Automation");
        var bridgeType = modAssembly.GetType("MuMu.Automation.GameBridge", true)!;
        var bridge = Activator.CreateInstance(bridgeType, nonPublic: true)!;
        var ensure = bridgeType.GetMethod("EnsureBound", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var bound = ensure.Invoke(bridge, null) is bool b && b;
        Check("bridge_bound_to_real_assembly", bound);

        var bindingField = bridgeType.GetField("_binding", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var binding = bindingField.GetValue(bridge)!;
        var bindingType = binding.GetType();
        var coreReady = bindingType.GetProperty("CoreReady", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .GetValue(binding) is bool cr && cr;
        Check("core_ready_against_real_assembly", coreReady);

        var missing = ReadStringList(bindingType.GetProperty("Missing", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(binding));
        Check("core_missing_empty", missing.Count == 0, string.Join(",", missing));
        var featureMissing = ReadStringList(bindingType.GetProperty("FeatureMissing", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(binding));
        Check("feature_missing_empty", featureMissing.Count == 0, string.Join(",", featureMissing));

        var bindings = new (string Field, string ExpectedType)[]
        {
            ("Game1Type", "StardewValley.Game1"),
            ("FarmerType", "StardewValley.Farmer"),
            ("GameLocationType", "StardewValley.GameLocation"),
            ("SaveGameType", "StardewValley.SaveGame"),
            ("PathFindControllerType", "StardewValley.Pathfinding.PathFindController"),
            ("NpcType", "StardewValley.NPC"),
            ("FarmType", "StardewValley.Farm"),
            ("DialogueBoxType", "StardewValley.Menus.DialogueBox"),
            ("EventType", "StardewValley.Event"),
            ("CropType", "StardewValley.Crop"),
            ("HoeDirtType", "StardewValley.TerrainFeatures.HoeDirt"),
            ("LocationWeatherType", "StardewValley.Network.LocationWeather"),
            ("UtilityType", "StardewValley.Utility"),
            ("ResponseType", "StardewValley.Response"),
            ("ToolType", "StardewValley.Tool"),
            ("ObjectType", "StardewValley.Object"),
            ("WateringCanType", "StardewValley.Tools.WateringCan"),
        };
        foreach (var (field, expected) in bindings)
        {
            var resolved = bindingType.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(binding) as Type;
            Check("type_" + field, resolved != null && resolved.FullName == expected, resolved?.FullName ?? "null");
        }

        // Every bound member must come from the real game assembly (no synthetic stand-in).
        foreach (var field in bindingType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (!(field.GetValue(binding) is MemberInfo member))
            {
                continue;
            }
            if (member is Type)
            {
                continue;
            }
            var declaring = member.DeclaringType;
            var fromGame = declaring != null && declaring.Assembly == game;
            var fromMonoGame = declaring != null && declaring.Assembly.GetName().Name == "MonoGame.Framework";
            Check("member_is_real_" + field.Name, fromGame || fromMonoGame,
                (declaring?.Assembly.GetName().Name ?? "null") + "::" + declaring?.FullName + "." + member.Name);
        }

        var capsMethod = bridgeType.GetMethod("CapabilitiesJson", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        var caps = capsMethod.Invoke(bridge, null) as string ?? "";
        var parsedOk = false;
        var supported = 0;
        var unsupported = 0;
        try
        {
            using var doc = JsonDocument.Parse(caps);
            supported = doc.RootElement.GetProperty("supportedCount").GetInt32();
            unsupported = doc.RootElement.GetProperty("unsupportedCount").GetInt32();
            parsedOk = doc.RootElement.GetProperty("schema").GetInt32() == 2 &&
                       doc.RootElement.GetProperty("protocol").GetString() == "mumu-automation/2";
        }
        catch (JsonException)
        {
            parsedOk = false;
        }
        Check("capabilities_json_parses", parsedOk, "supported=" + supported + " unsupported=" + unsupported);
        Check("capabilities_have_supported", supported >= 25, "supported=" + supported);
        Check("capabilities_have_unsupported", unsupported >= 8, "unsupported=" + unsupported);

        // Dynamic member names read/written through GameBinding.ReadMember: verify each one
        // exists with the expected public shape on the real 1.6.15.24354 types.
        Type GetTypeField(string field) => (Type)bindingType.GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(binding)!;
        var farmerType = GetTypeField("FarmerType");
        var locationType = GetTypeField("GameLocationType");
        var itemType = game.GetType("StardewValley.Item", true)!;
        var toolType = GetTypeField("ToolType");
        var wateringCanType = GetTypeField("WateringCanType");
        var objectType = GetTypeField("ObjectType");
        var characterType = game.GetType("StardewValley.Character", true)!;
        var npcType = GetTypeField("NpcType");
        var friendshipType = game.GetType("StardewValley.Friendship", true)!;
        var questType = game.GetType("StardewValley.Quests.Quest", true)!;
        var eventType = GetTypeField("EventType");
        var dialogueType = GetTypeField("DialogueBoxType");
        var responseType = GetTypeField("ResponseType");
        var weatherType = GetTypeField("LocationWeatherType");
        var buildingType = game.GetType("StardewValley.Buildings.Building", true)!;
        var animalType = game.GetType("StardewValley.FarmAnimal", true)!;
        var dirtType = GetTypeField("HoeDirtType");
        var cropType = GetTypeField("CropType");
        var treeType = game.GetType("StardewValley.TerrainFeatures.Tree", true)!;
        var pfcType = GetTypeField("PathFindControllerType");
        var dateType = game.GetType("StardewValley.WorldDate", true)!;

        void CheckMembers(string group, Type type, params string[] names)
        {
            var missing = new List<string>();
            foreach (var name in names)
            {
                if (!HasPublicMember(type, name))
                {
                    missing.Add(name);
                }
            }
            Check("dynamic_members_" + group, missing.Count == 0, missing.Count == 0 ? names.Length + " members" : string.Join(",", missing));
        }

        CheckMembers("farmer", farmerType,
            "UsingTool", "isEating", "exhausted", "isInBed", "CurrentToolIndex", "CurrentItem",
            "FarmingLevel", "MiningLevel", "FishingLevel", "ForagingLevel", "CombatLevel", "LuckLevel",
            "DailyLuck", "HouseUpgradeLevel", "deepestMineLevel", "friendshipData", "questLog",
            "hat", "boots", "leftRing", "rightRing", "shirtItem", "pantsItem");
        CheckMembers("item", itemType, "ItemId", "QualifiedItemId", "Name", "DisplayName", "Stack", "Quality", "Category");
        CheckMembers("tool", toolType, "UpgradeLevel", "AttachmentSlotsCount", "IsEfficient", "InstantUse");
        CheckMembers("wateringcan", wateringCanType, "WaterLeft", "IsBottomless");
        CheckMembers("object", objectType, "Type", "Edibility", "bigCraftable", "readyForHarvest", "minutesUntilReady", "heldObject", "CanBeGrabbed", "IsSpawnedObject");
        CheckMembers("character", characterType, "Name", "displayName", "Position", "TilePoint", "FacingDirection", "IsMonster");
        CheckMembers("npc", npcType, "IsVillager", "CanSocialize", "Birthday_Season", "Birthday_Day", "checkAction");
        CheckMembers("friendship", friendshipType, "Points", "GiftsThisWeek", "GiftsToday", "TalkedToToday", "Status", "RoommateMarriage");
        CheckMembers("quest", questType, "id", "questTitle", "questDescription", "currentObjective", "questType", "moneyReward", "daysLeft", "completed", "accepted", "dailyQuest");
        CheckMembers("event", eventType, "id", "eventCommands", "FestivalName", "isFestival", "isWedding", "playerControlSequence", "CurrentCommand");
        CheckMembers("dialoguebox", dialogueType, "isQuestion", "selectedResponse", "dialogueFinished", "fullDialogue", "responses", "closeDialogue");
        Check("dynamic_members_dialoguebox_tryOutro_private", dialogueType.GetMethod("tryOutro", BindingFlags.NonPublic | BindingFlags.Instance) != null);
        CheckMembers("response", responseType, "responseKey", "responseText");
        CheckMembers("weather", weatherType, "Weather", "WeatherForTomorrow", "IsRaining", "IsSnowing", "IsLightning", "IsDebrisWeather", "IsGreenRain");
        CheckMembers("location", locationType, "NameOrUniqueName", "Name", "IsOutdoors", "IsFarm", "IsGreenhouse", "Map", "Objects", "characters", "terrainFeatures", "buildings", "animals", "getObjectAt", "GetWeather", "isTilePassable", "isWaterTile");
        CheckMembers("building", buildingType, "buildingType", "tileX", "tileY", "tilesWide", "tilesHigh", "daysOfConstructionLeft", "daysUntilUpgrade", "upgradeName", "isCabin", "indoors", "owner");
        CheckMembers("animal", animalType, "Name", "displayName", "type", "displayType", "age", "health", "happiness", "fullness", "friendshipTowardFarmer", "buildingTypeILiveIn", "TilePoint");
        CheckMembers("hoedirt", dirtType, "crop", "state", "fertilizer", "isWatered", "readyForHarvest", "canPlantThisSeedHere", "performUseAction");
        CheckMembers("crop", cropType, "ReadyToHarvest", "fullyGrown", "dead", "currentPhase", "phaseToShow", "dayOfCurrentPhase", "forageCrop", "indexOfHarvest");
        CheckMembers("tree", treeType, "growthStage", "treeType", "health", "stump");
        CheckMembers("pathfindcontroller", pfcType, "pathToEndPoint", "endPoint");
        CheckMembers("worlddate", dateType, "DayOfWeek");

        // NetDictionary / OverlaidDictionary expose Pairs (KeyValuePair stream) and the binding
        // must be able to rely on it for terrainFeatures, objects, animals, friendshipData.
        var pairsChecks = new (string Label, Type Type)[]
        {
            ("terrainFeatures", locationType.GetField("terrainFeatures", BindingFlags.Public | BindingFlags.Instance)!.FieldType),
            ("animals", locationType.GetField("animals", BindingFlags.Public | BindingFlags.Instance)!.FieldType),
            ("friendshipData", farmerType.GetField("friendshipData", BindingFlags.Public | BindingFlags.Instance)!.FieldType),
            ("objects", locationType.GetProperty("Objects", BindingFlags.Public | BindingFlags.Instance)!.PropertyType),
        };
        foreach (var (label, type) in pairsChecks)
        {
            var pairs = type.GetProperty("Pairs", BindingFlags.Public | BindingFlags.Instance);
            Check("pairs_property_" + label, pairs != null && typeof(IEnumerable).IsAssignableFrom(pairs.PropertyType), pairs?.PropertyType.FullName ?? "missing");
        }
        var mapProp = locationType.GetProperty("Map", BindingFlags.Public | BindingFlags.Instance);
        var mapType = mapProp?.PropertyType;
        var layersProp = mapType?.GetProperty("Layers", BindingFlags.Public | BindingFlags.Instance);
        Check("map_layers_property", mapType != null && layersProp != null, mapType?.FullName ?? "missing");
        if (layersProp != null)
        {
            var element = layersProp.PropertyType.IsGenericType ? layersProp.PropertyType.GetGenericArguments()[0] : null;
            Check("map_layer_dimensions", element != null && HasPublicMember(element, "LayerWidth") && HasPublicMember(element, "LayerHeight"), element?.FullName ?? "missing");
        }

        Console.WriteLine("\n" + _passed + "/" + (_passed + _failed) + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }

    private static bool HasPublicMember(Type type, string name)
    {
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null && prop.GetIndexParameters().Length == 0)
        {
            return true;
        }
        if (type.GetField(name, BindingFlags.Public | BindingFlags.Instance) != null)
        {
            return true;
        }
        try
        {
            return type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance) != null;
        }
        catch (AmbiguousMatchException)
        {
            return true;
        }
    }

    private static Type? MapLayerType(this Assembly assembly)
    {
        foreach (var t in assembly.GetTypes())
        {
            if (HasPublicMember(t, "LayerWidth") && HasPublicMember(t, "LayerHeight")) return t;
        }
        return null;
    }

    private static List<string> ReadStringList(object? value)
    {
        var list = new List<string>();
        if (value is IEnumerable e)
        {
            foreach (var item in e)
            {
                if (item != null) list.Add(item.ToString() ?? "");
            }
        }
        return list;
    }
}
