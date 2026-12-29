using System.Collections;
using System.Reflection;

namespace MuMu.Automation;

/// <summary>
/// Resolves every game type/member used by the bridge against the live process once. The mod has
/// no compile-time dependency on StardewValley.dll, so all access goes through these exact
/// name/signature bindings. Target: Stardew Valley Android 1.6.15.0 (StardewValley 1.6.15.24354).
/// </summary>
internal sealed class GameBinding
{
    internal const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
    internal const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;
    internal const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    // Types ---------------------------------------------------------------------------------
    internal Type? Game1Type;
    internal Type? FarmerType;
    internal Type? GameLocationType;
    internal Type? SaveGameType;
    internal Type? PathFindControllerType;
    internal Type? NpcType;
    internal Type? FarmType;
    internal Type? DialogueBoxType;
    internal Type? EventType;
    internal Type? CropType;
    internal Type? HoeDirtType;
    internal Type? LocationWeatherType;
    internal Type? UtilityType;
    internal Type? ResponseType;
    internal Type? Vector2Type;
    internal Type? PointType;
    internal Type? ToolType;
    internal Type? ObjectType;
    internal Type? WateringCanType;
    internal Type? MonsterType;
    internal Type? TerrainFeatureType;

    // Game1 static fields ---------------------------------------------------------------
    internal FieldInfo? Year;
    internal FieldInfo? Season;
    internal FieldInfo? DayOfMonth;
    internal FieldInfo? TimeOfDay;
    internal FieldInfo? IsTimePaused;
    internal FieldInfo? HasLoadedGame;
    internal FieldInfo? CurrentLoader;
    internal FieldInfo? Paused;
    internal FieldInfo? NewDay;
    internal FieldInfo? ExitToTitle;
    internal FieldInfo? OutdoorLight;
    internal FieldInfo? IsRainingField;
    internal FieldInfo? IsSnowingField;
    internal FieldInfo? IsLightningField;
    internal FieldInfo? IsDebrisWeatherField;
    internal FieldInfo? DialogueUpField;
    internal FieldInfo? IsQuestionField;
    internal FieldInfo? Game1InstanceField;

    // Game1 properties / methods --------------------------------------------------------
    internal PropertyInfo? Player;
    internal PropertyInfo? CurrentLocation;
    internal PropertyInfo? ActiveMenu;
    internal PropertyInfo? CurrentEventProperty;
    internal PropertyInfo? CurrentMinigame;
    internal PropertyInfo? DateProperty;
    internal PropertyInfo? IsSaving;
    internal MethodInfo? GetGameMode;
    internal MethodInfo? ExitActiveMenu;
    internal MethodInfo? ExitToTitleMethod;
    internal MethodInfo? WarpFarmer;
    internal MethodInfo? GetCurrentEvent;
    internal MethodInfo? GetIsChatting;
    internal MethodInfo? PressUseToolButton;
    internal MethodInfo? TryToCheckAt;
    internal MethodInfo? PressActionButton;
    internal MethodInfo? GetFarm;
    internal MethodInfo? GetLocationFromName;

    // Farmer / Character ---------------------------------------------------------------
    internal PropertyInfo? FarmerPosition;
    internal PropertyInfo? FarmerTilePoint;
    internal PropertyInfo? FarmerFacing;
    internal PropertyInfo? FarmerMoney;
    internal PropertyInfo? FarmerStamina;
    internal PropertyInfo? FarmerMaxStamina;
    internal PropertyInfo? FarmerCanMove;
    internal PropertyInfo? FarmerUsingTool;
    internal PropertyInfo? FarmerCurrentTool;
    internal PropertyInfo? FarmerCurrentItem;
    internal PropertyInfo? FarmerCurrentToolIndex;
    internal PropertyInfo? FarmerItems;
    internal FieldInfo? FarmerHealthField;
    internal FieldInfo? FarmerMaxHealthField;
    internal FieldInfo? FarmerControllerField;
    internal MethodInfo? FarmerGetToolLocation;
    internal MethodInfo? FarmerEatObject;
    internal MethodInfo? ToolDoFunction;

    // Inventory ------------------------------------------------------------------------
    internal PropertyInfo? InventoryItemIndexer;
    internal PropertyInfo? InventoryCount;

    // Location / terrain / dialogue ----------------------------------------------------
    internal MethodInfo? LocationGetWeather;
    internal MethodInfo? LocationIsTilePassable;
    internal MethodInfo? LocationIsWaterTile;
    internal MethodInfo? LocationGetObjectAt;
    internal MethodInfo? LocationAnswerDialogue;
    internal MethodInfo? NpcCheckAction;
    internal MethodInfo? DialogueCloseDialogue;
    internal MethodInfo? DialogueTryOutro;
    internal FieldInfo? DialogueResponsesField;
    internal FieldInfo? DialogueIsQuestionField;
    internal FieldInfo? DialogueFullDialogueField;
    internal FieldInfo? DialogueSelectedResponseField;
    internal PropertyInfo? ResponseKeyProperty;
    internal PropertyInfo? ResponseTextProperty;

    // Pathfinding / Utility / HoeDirt --------------------------------------------------
    internal ConstructorInfo? PathFindCtor;
    internal MethodInfo? PathFindIsPlayerPresent;
    internal MethodInfo? UtilityTryToPlaceItem;
    internal MethodInfo? UtilityPlayerCanPlaceItemHere;
    internal MethodInfo? UtilityTileWithinRadius;
    internal MethodInfo? HoeDirtCanPlant;
    internal MethodInfo? HoeDirtPerformUseAction;
    internal MethodInfo? HoeDirtIsWatered;
    internal MethodInfo? HoeDirtReadyForHarvest;

    private readonly List<string> _missing = new List<string>();
    private readonly List<string> _featureMissing = new List<string>();
    private readonly Dictionary<string, MemberInfo?> _memberCache = new Dictionary<string, MemberInfo?>(StringComparer.Ordinal);

    internal IReadOnlyList<string> Missing => _missing;
    internal IReadOnlyList<string> FeatureMissing => _featureMissing;
    internal bool CoreReady { get; private set; }
    internal bool Bound { get; private set; }

    internal bool EnsureBound()
    {
        if (Bound)
        {
            return true;
        }
        Bound = true;
        Game1Type = Type.GetType("StardewValley.Game1, StardewValley", false);
        if (Game1Type == null)
        {
            return false;
        }

        FarmerType = Type.GetType("StardewValley.Farmer, StardewValley", false);
        GameLocationType = Type.GetType("StardewValley.GameLocation, StardewValley", false);
        SaveGameType = Type.GetType("StardewValley.SaveGame, StardewValley", false);
        PathFindControllerType = Type.GetType("StardewValley.Pathfinding.PathFindController, StardewValley", false);
        NpcType = Type.GetType("StardewValley.NPC, StardewValley", false);
        FarmType = Type.GetType("StardewValley.Farm, StardewValley", false);
        DialogueBoxType = Type.GetType("StardewValley.Menus.DialogueBox, StardewValley", false);
        EventType = Type.GetType("StardewValley.Event, StardewValley", false);
        CropType = Type.GetType("StardewValley.Crop, StardewValley", false);
        HoeDirtType = Type.GetType("StardewValley.TerrainFeatures.HoeDirt, StardewValley", false);
        LocationWeatherType = Type.GetType("StardewValley.Network.LocationWeather, StardewValley", false);
        UtilityType = Type.GetType("StardewValley.Utility, StardewValley", false);
        ResponseType = Type.GetType("StardewValley.Response, StardewValley", false);
        ToolType = Type.GetType("StardewValley.Tool, StardewValley", false);
        ObjectType = Type.GetType("StardewValley.Object, StardewValley", false);
        WateringCanType = Type.GetType("StardewValley.Tools.WateringCan, StardewValley", false);
        MonsterType = Type.GetType("StardewValley.Monsters.Monster, StardewValley", false);
        TerrainFeatureType = Type.GetType("StardewValley.TerrainFeatures.TerrainFeature, StardewValley", false);

        ResolveCore();
        ResolveExtended();
        return true;
    }

    private void ResolveCore()
    {
        _missing.Clear();
        var game = Game1Type!;
        Year = StaticField(game, "year");
        Season = StaticField(game, "season");
        DayOfMonth = StaticField(game, "dayOfMonth");
        TimeOfDay = StaticField(game, "timeOfDay");
        IsTimePaused = StaticField(game, "isTimePaused");
        HasLoadedGame = StaticField(game, "hasLoadedGame");
        CurrentLoader = StaticField(game, "currentLoader");
        Paused = StaticField(game, "paused");
        NewDay = StaticField(game, "newDay");
        ExitToTitle = StaticField(game, "exitToTitle");
        OutdoorLight = StaticField(game, "outdoorLight");
        IsRainingField = StaticField(game, "isRaining");
        IsSnowingField = StaticField(game, "isSnowing");
        IsLightningField = StaticField(game, "isLightning");
        IsDebrisWeatherField = StaticField(game, "isDebrisWeather");
        DialogueUpField = StaticField(game, "dialogueUp");
        IsQuestionField = StaticField(game, "isQuestion");
        Game1InstanceField = StaticField(game, "game1");
        Player = StaticProp(game, "player");
        CurrentLocation = StaticProp(game, "currentLocation");
        ActiveMenu = StaticProp(game, "activeClickableMenu");
        CurrentEventProperty = StaticProp(game, "CurrentEvent");
        CurrentMinigame = StaticProp(game, "currentMinigame");
        DateProperty = StaticProp(game, "Date");
        GetGameMode = StaticMethod(game, "get_gameMode", null);
        ExitActiveMenu = StaticMethod(game, "exitActiveMenu", null);
        ExitToTitleMethod = StaticMethodByArity(game, "ExitToTitle", 1);
        WarpFarmer = StaticMethod(game, "warpFarmer",
            new[] { "System.String", "System.Int32", "System.Int32", "System.Boolean", "System.Boolean" });
        GetCurrentEvent = StaticMethod(game, "get_CurrentEvent", null);
        GetIsChatting = StaticMethod(game, "get_IsChatting", null);
        IsSaving = InstanceProp(game, "IsSaving");

        if (FarmerType != null)
        {
            FarmerPosition = FarmerType.GetProperty("Position", PublicInstance);
            FarmerTilePoint = FarmerType.GetProperty("TilePoint", PublicInstance);
            FarmerFacing = FarmerType.GetProperty("FacingDirection", PublicInstance);
            FarmerMoney = FarmerType.GetProperty("Money", PublicInstance);
            FarmerStamina = FarmerType.GetProperty("Stamina", PublicInstance);
            FarmerMaxStamina = FarmerType.GetProperty("MaxStamina", PublicInstance);
            FarmerCanMove = FarmerType.GetProperty("CanMove", PublicInstance);
            FarmerUsingTool = FarmerType.GetProperty("UsingTool", PublicInstance);
            FarmerCurrentTool = FarmerType.GetProperty("CurrentTool", PublicInstance);
            FarmerCurrentItem = FarmerType.GetProperty("CurrentItem", PublicInstance);
            FarmerCurrentToolIndex = FarmerType.GetProperty("CurrentToolIndex", PublicInstance);
            FarmerItems = FarmerType.GetProperty("Items", PublicInstance);
            FarmerHealthField = FarmerType.GetField("health", PublicInstance);
            FarmerMaxHealthField = FarmerType.GetField("maxHealth", PublicInstance);
            var posType = FarmerPosition?.PropertyType;
            var tileType = FarmerTilePoint?.PropertyType;
            if (posType != null)
            {
                Vector2Type = posType;
            }
            if (tileType != null)
            {
                PointType = tileType;
            }
        }

        var coreItems = new object?[]
        {
            Year, Season, DayOfMonth, TimeOfDay, IsTimePaused, HasLoadedGame, Paused, Player,
            CurrentLocation, ActiveMenu, GetGameMode,
        };
        var coreNames = new[]
        {
            "year", "season", "dayOfMonth", "timeOfDay", "isTimePaused", "hasLoadedGame", "paused",
            "player", "currentLocation", "activeClickableMenu", "get_gameMode",
        };
        for (var i = 0; i < coreItems.Length; i++)
        {
            if (coreItems[i] == null)
            {
                _missing.Add(coreNames[i]);
            }
        }
        foreach (var extra in new object?[] { FarmerPosition, FarmerTilePoint, FarmerFacing, FarmerMoney, FarmerStamina, FarmerMaxStamina })
        {
            if (extra == null && FarmerType == null)
            {
                _missing.Add("Farmer");
                break;
            }
        }
        CoreReady = _missing.Count == 0;
    }

    private void ResolveExtended()
    {
        _featureMissing.Clear();
        var game = Game1Type!;

        PressUseToolButton = StaticMethod(game, "pressUseToolButton", null);
        TryToCheckAt = StaticMethod(game, "tryToCheckAt", new[] { "Microsoft.Xna.Framework.Vector2", "StardewValley.Farmer" });
        PressActionButton = StaticMethod(game, "pressActionButton",
            new[] { "Microsoft.Xna.Framework.Input.KeyboardState", "Microsoft.Xna.Framework.Input.MouseState", "Microsoft.Xna.Framework.Input.GamePadState" });
        GetFarm = StaticMethod(game, "getFarm", null);
        GetLocationFromName = StaticMethod(game, "getLocationFromName", new[] { "System.String" });

        if (SaveGameType != null)
        {
            SaveGameLoad = StaticMethod(SaveGameType, "Load", new[] { "System.String", "System.Boolean", "System.Boolean" });
        }

        if (FarmerType != null)
        {
            FarmerEatObject = InstanceMethod(FarmerType, "eatObject", new[] { "StardewValley.Object", "System.Boolean" });
            FarmerGetToolLocation = InstanceMethod(FarmerType, "GetToolLocation", new[] { "System.Boolean" });
            FarmerControllerField = FarmerType.GetField("controller", PublicInstance);
            var itemsType = FarmerItems?.PropertyType;
            if (itemsType != null)
            {
                InventoryItemIndexer = itemsType.GetProperty("Item", PublicInstance);
                InventoryCount = itemsType.GetProperty("Count", PublicInstance);
            }
        }

        if (GameLocationType != null)
        {
            LocationGetWeather = InstanceMethod(GameLocationType, "GetWeather", Array.Empty<string>());
            LocationIsTilePassable = InstanceMethod(GameLocationType, "isTilePassable", new[] { "Microsoft.Xna.Framework.Vector2" });
            LocationIsWaterTile = InstanceMethod(GameLocationType, "isWaterTile", new[] { "System.Int32", "System.Int32" });
            LocationGetObjectAt = InstanceMethod(GameLocationType, "getObjectAt", new[] { "System.Int32", "System.Int32", "System.Boolean" });
            LocationAnswerDialogue = FindInstanceMethodByParamTypeName(GameLocationType, "answerDialogue", "StardewValley.Response");
        }

        if (ToolType != null)
        {
            ToolDoFunction = InstanceMethod(ToolType, "DoFunction",
                new[] { "StardewValley.GameLocation", "System.Int32", "System.Int32", "System.Int32", "StardewValley.Farmer" });
            AddFeatureMissing("Tool.DoFunction", ToolDoFunction);
        }

        if (DialogueBoxType != null)
        {
            DialogueCloseDialogue = InstanceMethod(DialogueBoxType, "closeDialogue", Array.Empty<string>());
            DialogueTryOutro = DialogueBoxType.GetMethod("tryOutro", NonPublicInstance, null, Type.EmptyTypes, null);
            DialogueResponsesField = DialogueBoxType.GetField("responses", PublicInstance);
            DialogueIsQuestionField = DialogueBoxType.GetField("isQuestion", PublicInstance);
            DialogueFullDialogueField = DialogueBoxType.GetField("fullDialogue", PublicInstance);
            DialogueSelectedResponseField = DialogueBoxType.GetField("selectedResponse", PublicInstance);
        }

        if (ResponseType != null)
        {
            ResponseKeyProperty = ResponseType.GetProperty("responseKey", PublicInstance);
            ResponseTextProperty = ResponseType.GetProperty("responseText", PublicInstance);
            // In 1.6.15 responseKey/responseText are public fields; ReadMember handles fields.
        }

        if (NpcType != null)
        {
            NpcCheckAction = InstanceMethod(NpcType, "checkAction", new[] { "StardewValley.Farmer", "StardewValley.GameLocation" });
        }

        if (PathFindControllerType != null)
        {
            // Locate the public (Character, GameLocation, Point, int finalFacingDirection) ctor by
            // parameter type names; the mod has no compile-time reference to the game types.
            var ctors = PathFindControllerType.GetConstructors(PublicInstance);
            for (var i = 0; i < ctors.Length; i++)
            {
                var ps = ctors[i].GetParameters();
                if (ps.Length == 4 && ps[0].ParameterType.FullName == "StardewValley.Character" &&
                    ps[1].ParameterType.FullName == "StardewValley.GameLocation" &&
                    ps[2].ParameterType.FullName == "Microsoft.Xna.Framework.Point" &&
                    ps[3].ParameterType == typeof(int))
                {
                    PathFindCtor = ctors[i];
                    break;
                }
            }
            PathFindIsPlayerPresent = InstanceMethod(PathFindControllerType, "isPlayerPresent", Array.Empty<string>());
        }

        if (UtilityType != null)
        {
            UtilityTryToPlaceItem = StaticMethod(UtilityType, "tryToPlaceItem",
                new[] { "StardewValley.GameLocation", "StardewValley.Object", "System.Int32", "System.Int32" });
            UtilityPlayerCanPlaceItemHere = StaticMethod(UtilityType, "playerCanPlaceItemHere",
                new[] { "StardewValley.GameLocation", "StardewValley.Item", "System.Int32", "System.Int32", "StardewValley.Farmer", "System.Boolean" });
            UtilityTileWithinRadius = StaticMethod(UtilityType, "tileWithinRadiusOfPlayer",
                new[] { "System.Int32", "System.Int32", "System.Int32", "StardewValley.Farmer" });
        }

        if (HoeDirtType != null)
        {
            HoeDirtCanPlant = InstanceMethod(HoeDirtType, "canPlantThisSeedHere", new[] { "System.String", "System.Boolean" });
            HoeDirtPerformUseAction = InstanceMethod(HoeDirtType, "performUseAction", new[] { "Microsoft.Xna.Framework.Vector2" });
            HoeDirtIsWatered = InstanceMethod(HoeDirtType, "isWatered", Array.Empty<string>());
            HoeDirtReadyForHarvest = InstanceMethod(HoeDirtType, "readyForHarvest", Array.Empty<string>());
        }

        AddFeatureMissing("pressUseToolButton", PressUseToolButton);
        AddFeatureMissing("tryToCheckAt", TryToCheckAt);
        AddFeatureMissing("pressActionButton", PressActionButton);
        AddFeatureMissing("getFarm", GetFarm);
        AddFeatureMissing("getLocationFromName", GetLocationFromName);
        AddFeatureMissing("SaveGame", SaveGameType);
        AddFeatureMissing("SaveGame.Load(string,bool,bool)", SaveGameLoad);
        AddFeatureMissing("Farmer.eatObject", FarmerEatObject);
        AddFeatureMissing("Farmer.GetToolLocation", FarmerGetToolLocation);
        AddFeatureMissing("Character.controller", FarmerControllerField);
        AddFeatureMissing("Inventory", InventoryItemIndexer);
        AddFeatureMissing("GameLocation.GetWeather", LocationGetWeather);
        AddFeatureMissing("GameLocation.isTilePassable", LocationIsTilePassable);
        AddFeatureMissing("GameLocation.isWaterTile", LocationIsWaterTile);
        AddFeatureMissing("GameLocation.getObjectAt", LocationGetObjectAt);
        AddFeatureMissing("GameLocation.answerDialogue", LocationAnswerDialogue);
        AddFeatureMissing("DialogueBox", DialogueBoxType);
        AddFeatureMissing("DialogueBox.closeDialogue", DialogueCloseDialogue);
        AddFeatureMissing("NPC", NpcType);
        AddFeatureMissing("NPC.checkAction", NpcCheckAction);
        AddFeatureMissing("PathFindController", PathFindControllerType);
        AddFeatureMissing("PathFindController.ctor", PathFindCtor);
        AddFeatureMissing("PathFindController.isPlayerPresent", PathFindIsPlayerPresent);
        AddFeatureMissing("Utility.tryToPlaceItem", UtilityTryToPlaceItem);
        AddFeatureMissing("Utility.playerCanPlaceItemHere", UtilityPlayerCanPlaceItemHere);
        AddFeatureMissing("HoeDirt", HoeDirtType);
        AddFeatureMissing("HoeDirt.canPlantThisSeedHere", HoeDirtCanPlant);
        AddFeatureMissing("HoeDirt.performUseAction", HoeDirtPerformUseAction);
    }

    internal MethodInfo? SaveGameLoad;

    private void AddFeatureMissing(string name, object? resolved)
    {
        if (resolved == null)
        {
            _featureMissing.Add(name);
        }
    }

    // ------------------------------------------------------------------ generic member access

    internal object? ReadMember(object? instance, string name)
    {
        if (instance == null)
        {
            return null;
        }
        var type = instance.GetType();
        var key = type.FullName + "|" + name;
        if (!_memberCache.TryGetValue(key, out var member))
        {
            member = FindMember(type, name);
            _memberCache[key] = member;
        }
        if (member == null)
        {
            return null;
        }
        try
        {
            if (member is PropertyInfo p)
            {
                return Unwrap(p.GetValue(instance));
            }
            if (member is FieldInfo f)
            {
                return Unwrap(f.GetValue(instance));
            }
        }
        catch (Exception)
        {
            return null;
        }
        return null;
    }

    private static MemberInfo? FindMember(Type type, string name)
    {
        var prop = type.GetProperty(name, PublicInstance);
        if (prop != null && prop.GetIndexParameters().Length == 0)
        {
            return prop;
        }
        var field = type.GetField(name, PublicInstance);
        return field;
    }

    internal static object? Unwrap(object? value)
    {
        var guard = 0;
        while (value != null && guard++ < 3)
        {
            var type = value.GetType();
            var ns = type.Namespace ?? "";
            if (ns != "Netcode" && ns != "StardewValley.Netcode")
            {
                break;
            }
            var prop = type.GetProperty("Value", PublicInstance);
            if (prop == null)
            {
                break;
            }
            try
            {
                var next = prop.GetValue(value);
                if (ReferenceEquals(next, value))
                {
                    break;
                }
                value = next;
            }
            catch (Exception)
            {
                break;
            }
        }
        return value;
    }

    internal IEnumerable<KeyValuePair<object, object?>> EnumeratePairs(object? collection)
    {
        if (collection == null || collection is string)
        {
            yield break;
        }
        // NetDictionary<...> and OverlaidDictionary enumerate serialized dictionary layers;
        // their public Pairs property yields the live KeyValuePair<TKey,TValue> stream.
        object source = collection;
        var pairsProp = collection.GetType().GetProperty("Pairs", PublicInstance);
        if (pairsProp != null && pairsProp.GetIndexParameters().Length == 0)
        {
            try
            {
                var pairsValue = pairsProp.GetValue(collection);
                if (pairsValue != null)
                {
                    source = pairsValue;
                }
            }
            catch (Exception)
            {
                // Fall through to the collection itself.
            }
        }
        if (source is not IEnumerable enumerable)
        {
            yield break;
        }
        foreach (var item in enumerable)
        {
            if (item == null)
            {
                continue;
            }
            var key = ReadRawMember(item, "Key");
            var value = ReadRawMember(item, "Value");
            if (key != null)
            {
                var unwrappedKey = Unwrap(key);
                if (unwrappedKey != null)
                {
                    yield return new KeyValuePair<object, object?>(unwrappedKey, Unwrap(value));
                }
            }
        }
    }

    internal IEnumerable<object> EnumerateObjects(object? collection)
    {
        if (collection is not IEnumerable enumerable)
        {
            yield break;
        }
        foreach (var item in enumerable)
        {
            if (item != null)
            {
                var value = Unwrap(item);
                if (value != null)
                {
                    yield return value;
                }
            }
        }
    }

    private object? ReadRawMember(object instance, string name)
    {
        var type = instance.GetType();
        var key = type.FullName + "|" + name;
        if (!_memberCache.TryGetValue(key, out var member))
        {
            member = FindMember(type, name);
            _memberCache[key] = member;
        }
        try
        {
            if (member is PropertyInfo p)
            {
                return p.GetValue(instance);
            }
            if (member is FieldInfo f)
            {
                return f.GetValue(instance);
            }
        }
        catch (Exception)
        {
            return null;
        }
        return null;
    }

    internal bool ReadBool(object? instance, string name)
    {
        var value = ReadMember(instance, name);
        return value is bool b && b;
    }

    internal int ReadInt(object? instance, string name)
    {
        return ToInt(ReadMember(instance, name), -1);
    }

    internal string? ReadString(object? instance, string name)
    {
        return ReadMember(instance, name) as string;
    }

    internal bool TryReadVector2(object? boxed, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (boxed == null)
        {
            return false;
        }
        try
        {
            var type = boxed.GetType();
            var fx = type.GetField("X", PublicInstance);
            var fy = type.GetField("Y", PublicInstance);
            if (fx == null || fy == null)
            {
                return false;
            }
            x = ToFloat(fx.GetValue(boxed));
            y = ToFloat(fy.GetValue(boxed));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool TryReadPoint(object? boxed, out int x, out int y)
    {
        x = -1;
        y = -1;
        if (boxed == null)
        {
            return false;
        }
        try
        {
            var type = boxed.GetType();
            var fx = type.GetField("X", PublicInstance);
            var fy = type.GetField("Y", PublicInstance);
            if (fx == null || fy == null)
            {
                return false;
            }
            x = ToInt(fx.GetValue(boxed), -1);
            y = ToInt(fy.GetValue(boxed), -1);
            return x >= 0 && y >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal object? CreatePoint(int x, int y)
    {
        if (PointType == null)
        {
            return null;
        }
        try
        {
            return Activator.CreateInstance(PointType, new object[] { x, y });
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal object? CreateVector2(float x, float y)
    {
        if (Vector2Type == null)
        {
            return null;
        }
        try
        {
            return Activator.CreateInstance(Vector2Type, new object[] { x, y });
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal int ReadGameMode()
    {
        if (GetGameMode == null)
        {
            return -1;
        }
        try
        {
            return ToInt(GetGameMode.Invoke(null, null), -1);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal object? GetPlayer() => StaticPropValue(Player);
    internal object? GetLocation() => StaticPropValue(CurrentLocation);
    internal object? GetActiveMenu() => StaticPropValue(ActiveMenu);
    internal object? ReadCurrentEventObject() => StaticPropValue(CurrentEventProperty);
    internal object? GetMinigame() => StaticPropValue(CurrentMinigame);

    internal object? StaticPropValue(PropertyInfo? prop)
    {
        if (prop == null)
        {
            return null;
        }
        try
        {
            return prop.GetValue(null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal object? ReadStaticField(FieldInfo? field)
    {
        if (field == null)
        {
            return null;
        }
        try
        {
            return Unwrap(field.GetValue(null));
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal bool ReadStaticBool(FieldInfo? field)
    {
        return ReadStaticField(field) is bool b && b;
    }

    internal int ReadStaticInt(FieldInfo? field)
    {
        return ToInt(ReadStaticField(field), -1);
    }

    internal void WriteStaticField(FieldInfo? field, object value)
    {
        if (field == null)
        {
            throw new InvalidOperationException("field not bound");
        }
        field.SetValue(null, value);
    }

    // ------------------------------------------------------------------ static converters

    internal static int ToInt(object? value, int fallback = -1)
    {
        value = Unwrap(value);
        if (value == null) return fallback;
        if (value is int i) return i;
        if (value is byte b) return b;
        if (value is sbyte sb) return sb;
        if (value is short s) return s;
        if (value is ushort us) return us;
        if (value is uint ui) return ui <= int.MaxValue ? (int)ui : fallback;
        if (value is long l) return l >= int.MinValue && l <= int.MaxValue ? (int)l : fallback;
        if (value is ulong ul) return ul <= int.MaxValue ? (int)ul : fallback;
        if (value is float f) return (int)f;
        if (value is double d) return (int)d;
        if (value.GetType().IsEnum)
        {
            try
            {
                return Convert.ToInt32(value);
            }
            catch (Exception)
            {
                return fallback;
            }
        }
        return fallback;
    }

    internal static long ToLong(object? value, long fallback = -1)
    {
        value = Unwrap(value);
        if (value == null) return fallback;
        if (value is long l) return l;
        if (value is int i) return i;
        if (value is ulong ul && ul <= long.MaxValue) return (long)ul;
        if (value is uint ui) return ui;
        return fallback;
    }

    internal static float ToFloat(object? value)
    {
        value = Unwrap(value);
        if (value == null) return 0f;
        if (value is float f) return f;
        if (value is double d) return (float)d;
        if (value is int i) return i;
        if (value is long l) return l;
        return 0f;
    }

    internal static double ToDouble(object? value)
    {
        value = Unwrap(value);
        if (value == null) return 0d;
        if (value is double d) return d;
        if (value is float f) return f;
        if (value is int i) return i;
        if (value is long l) return l;
        return 0d;
    }

    internal static bool ToBool(object? value)
    {
        value = Unwrap(value);
        return value is bool b && b;
    }

    // ------------------------------------------------------------------ resolver helpers

    private static FieldInfo? StaticField(Type? type, string name)
    {
        return type?.GetField(name, PublicStatic);
    }

    private static PropertyInfo? StaticProp(Type? type, string name)
    {
        return type?.GetProperty(name, PublicStatic);
    }

    private static PropertyInfo? InstanceProp(Type? type, string name)
    {
        return type?.GetProperty(name, PublicInstance);
    }

    private static MethodInfo? StaticMethod(Type? type, string name, string[]? paramTypes)
    {
        if (type == null)
        {
            return null;
        }
        var methods = type.GetMethods(PublicStatic);
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            if (!string.Equals(method.Name, name, StringComparison.Ordinal))
            {
                continue;
            }
            if (Matches(method, paramTypes))
            {
                return method;
            }
        }
        return null;
    }

    private static MethodInfo? StaticMethodByArity(Type? type, string name, int arity)
    {
        if (type == null)
        {
            return null;
        }
        var methods = type.GetMethods(PublicStatic);
        for (var i = 0; i < methods.Length; i++)
        {
            if (string.Equals(methods[i].Name, name, StringComparison.Ordinal) &&
                methods[i].GetParameters().Length == arity)
            {
                return methods[i];
            }
        }
        return null;
    }

    private static MethodInfo? InstanceMethod(Type? type, string name, string[]? paramTypes)
    {
        if (type == null)
        {
            return null;
        }
        var methods = type.GetMethods(PublicInstance);
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            if (!string.Equals(method.Name, name, StringComparison.Ordinal))
            {
                continue;
            }
            if (Matches(method, paramTypes))
            {
                return method;
            }
        }
        return null;
    }

    private static MethodInfo? FindInstanceMethodByParamTypeName(Type? type, string name, string paramTypeName)
    {
        if (type == null)
        {
            return null;
        }
        var methods = type.GetMethods(PublicInstance);
        for (var i = 0; i < methods.Length; i++)
        {
            var ps = methods[i].GetParameters();
            if (string.Equals(methods[i].Name, name, StringComparison.Ordinal) && ps.Length == 1 &&
                ps[0].ParameterType.FullName == paramTypeName)
            {
                return methods[i];
            }
        }
        return null;
    }

    private static bool Matches(MethodInfo method, string[]? paramTypes)
    {
        var ps = method.GetParameters();
        if (paramTypes == null)
        {
            return ps.Length == 0;
        }
        if (ps.Length != paramTypes.Length)
        {
            return false;
        }
        for (var p = 0; p < ps.Length; p++)
        {
            if (!string.Equals(ps[p].ParameterType.FullName, paramTypes[p], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}
