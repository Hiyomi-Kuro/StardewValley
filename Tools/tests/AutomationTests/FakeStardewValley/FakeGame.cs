using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Microsoft.Xna.Framework
{
    public struct Vector2
    {
        public float X;
        public float Y;

        public Vector2(float x, float y)
        {
            X = x;
            Y = y;
        }
    }

    public struct Point
    {
        public int X;
        public int Y;

        public Point(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    public struct Color
    {
        public byte R;
        public byte G;
        public byte B;
        public byte A;

        public static Color White => new Color { R = 255, G = 255, B = 255, A = 255 };
    }

    public struct Rectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }
}

namespace Microsoft.Xna.Framework.Input
{
    public struct KeyboardState
    {
    }

    public struct MouseState
    {
    }

    public struct GamePadState
    {
    }
}

namespace StardewValley
{
    using Microsoft.Xna.Framework;
    using StardewValley.Buildings;
    using StardewValley.Inventories;
    using StardewValley.Menus;
    using StardewValley.Network;
    using StardewValley.Pathfinding;
    using StardewValley.Quests;
    using StardewValley.TerrainFeatures;

    public enum Season
    {
        Spring = 0,
        Summer = 1,
        Fall = 2,
        Winter = 3,
    }

    public class WorldDate
    {
        public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;
    }

    public class Character
    {
        public Vector2 Position { get; set; }
        public Point TilePoint { get; set; }
        public int FacingDirection { get; set; } = 2;
        public string Name { get; set; } = "";
        public string displayName { get; set; } = "";
        public virtual bool IsMonster => false;
        public PathFindController? controller;
    }

    public class Farmer : Character
    {
        public static int EatCalls;
        public static bool EatRefuse;
        public static int EatDelayTicks;
        public static int EatPendingTicks;
        public static Object? EatPendingObject;

        public int Money { get; set; } = 500;
        public float Stamina { get; set; } = 270f;
        public int MaxStamina { get; set; } = 270;
        public bool CanMove { get; set; } = true;
        public bool UsingTool { get; set; }
        public int health = 100;
        public int maxHealth = 100;
        public bool isEating;
        public bool exhausted;
        public bool isInBed;

        public int CurrentToolIndex { get; set; }
        public Inventory Items { get; } = new Inventory();
        public Item? CurrentItem
        {
            get
            {
                if (CurrentToolIndex < 0 || CurrentToolIndex >= Items.Count) return null;
                return Items[CurrentToolIndex];
            }
        }
        public Tool? CurrentTool => CurrentItem as Tool;
        public Object? ActiveObject => CurrentItem as Object;

        public FakePairs<string, Friendship> friendshipData = new FakePairs<string, Friendship>();
        public List<Quest> questLog = new List<Quest>();
        public object? hat, boots, leftRing, rightRing, shirtItem, pantsItem;

        public int FarmingLevel { get; set; }
        public int MiningLevel { get; set; }
        public int FishingLevel { get; set; }
        public int ForagingLevel { get; set; }
        public int CombatLevel { get; set; }
        public int LuckLevel { get; set; }
        public double DailyLuck { get; set; }
        public int HouseUpgradeLevel { get; set; }
        public int deepestMineLevel { get; set; }

        public Vector2 GetToolLocation(bool ignoreClick)
        {
            return new Vector2(TilePoint.X * 64 + 32, TilePoint.Y * 64 + 32);
        }

        public void eatObject(Object o, bool overrideFullness)
        {
            EatCalls++;
            if (EatRefuse) return;
            if (EatDelayTicks > 0)
            {
                isEating = true;
                EatPendingObject = o;
                EatPendingTicks = EatDelayTicks;
                return;
            }
            var slot = -1;
            for (var i = 0; i < Items.Count; i++)
            {
                if (ReferenceEquals(Items[i], o))
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0 || o.Stack <= 0) return;
            o.Stack--;
            if (o.Stack <= 0) Items[slot] = null;
            Stamina = Math.Min(MaxStamina, Stamina + 10f);
        }
    }

    public class Item
    {
        public string ItemId { get; set; } = "";
        public string QualifiedItemId { get; set; } = "";
        public string Name { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string TypeDefinitionId { get; set; } = "";
        public int Stack { get; set; } = 1;
        public int Quality { get; set; }
        public int Category { get; set; }
    }

    public class Object : Item
    {
        public int Edibility { get; set; } = 10;
        public string Type { get; set; } = "Basic";
        public bool bigCraftable;
        public bool readyForHarvest;
        public int minutesUntilReady;
        public Object? heldObject;
        public bool CanBeGrabbed { get; set; } = true;
        public bool IsSpawnedObject { get; set; } = true;
    }

    public class CraftingRecipeObject : Object
    {
        public string Type => "Crafting";
    }

    public abstract class Tool : Item
    {
        public int UpgradeLevel { get; set; }
        public int AttachmentSlotsCount { get; set; }
        public bool IsEfficient { get; set; }
        public bool InstantUse { get; set; }
        public int DoFunctionCalls;
        public int LastX;
        public int LastY;
        public int LastPower;
        public GameLocation? LastLocation;

        public virtual void DoFunction(GameLocation location, int x, int y, int power, Farmer who)
        {
            DoFunctionCalls++;
            LastX = x;
            LastY = y;
            LastPower = power;
            LastLocation = location;
        }
    }

    public class Friendship
    {
        public int Points { get; set; }
        public int GiftsThisWeek { get; set; }
        public int GiftsToday { get; set; }
        public bool TalkedToToday { get; set; }
        public string Status { get; set; } = "Friendly";
        public bool RoommateMarriage { get; set; }
    }

    public class Response
    {
        public string responseKey = "";
        public string responseText = "";

        public Response(string key, string text)
        {
            responseKey = key;
            responseText = text;
        }
    }

    public class ObjectPickupArgs
    {
        public int x;
        public int y;
        public Object obj = null!;
    }

    public class OverlaidPairs
    {
        public List<KeyValuePair<Vector2, Object>> Pairs { get; } = new List<KeyValuePair<Vector2, Object>>();
    }

    public class FakePairs<TKey, TValue>
    {
        public List<KeyValuePair<TKey, TValue>> Pairs { get; } = new List<KeyValuePair<TKey, TValue>>();

        public void Add(TKey key, TValue value)
        {
            Pairs.Add(new KeyValuePair<TKey, TValue>(key, value));
        }
    }

    public static class FakeData
    {
        public static Item CreateItem(string id, string name, int stack = 1, int category = 0)
        {
            var obj = new Object
            {
                ItemId = id,
                QualifiedItemId = "(O)" + id,
                Name = name,
                DisplayName = name,
                Stack = stack,
                Category = category,
            };
            return obj;
        }
    }

    public class GameLocation
    {
        public string NameOrUniqueName { get; set; } = "Farm";
        public string DisplayName { get; set; } = "Farm";
        public bool IsOutdoors { get; set; } = true;
        public bool IsFarm { get; set; } = true;
        public bool IsGreenhouse { get; set; }

        public List<NPC> characters = new List<NPC>();
        public List<long> charactersLong = new List<long>();
        public OverlaidPairs Objects { get; } = new OverlaidPairs();
        public FakePairs<Vector2, TerrainFeature> terrainFeatures = new FakePairs<Vector2, TerrainFeature>();
        public FakePairs<long, FarmAnimal> animals = new FakePairs<long, FarmAnimal>();
        public List<Building> buildings = new List<Building>();
        public Map Map { get; set; } = new Map();
        public Network.LocationWeather Weather { get; set; } = new Network.LocationWeather();
        public List<Point> WaterTiles { get; } = new List<Point>();
        public List<Point> BlockedTiles { get; } = new List<Point>();
        public int AnswerDialogueCalls;
        public Response? LastAnswer;
        public bool AnswerDialogueResult = true;
        public int CheckActionCalls;

        public Network.LocationWeather GetWeather() => Weather;

        public bool isTilePassable(Vector2 vector)
        {
            var x = (int)vector.X;
            var y = (int)vector.Y;
            foreach (var p in BlockedTiles)
            {
                if (p.X == x && p.Y == y) return false;
            }
            return true;
        }

        public bool isWaterTile(int x, int y)
        {
            foreach (var p in WaterTiles)
            {
                if (p.X == x && p.Y == y) return true;
            }
            return false;
        }

        public Object? getObjectAt(int x, int y, bool ignorePassables)
        {
            foreach (var pair in Objects.Pairs)
            {
                if ((int)pair.Key.X == x && (int)pair.Key.Y == y) return pair.Value;
            }
            return null;
        }

        public void AddObject(int x, int y, Object obj)
        {
            Objects.Pairs.Add(new KeyValuePair<Vector2, Object>(new Vector2(x, y), obj));
        }

        public bool RemoveObjectAt(int x, int y)
        {
            for (var i = 0; i < Objects.Pairs.Count; i++)
            {
                if ((int)Objects.Pairs[i].Key.X == x && (int)Objects.Pairs[i].Key.Y == y)
                {
                    Objects.Pairs.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public TerrainFeature? GetFeature(int x, int y)
        {
            foreach (var pair in terrainFeatures.Pairs)
            {
                if ((int)pair.Key.X == x && (int)pair.Key.Y == y) return pair.Value;
            }
            return null;
        }

        public HoeDirt? GetDirt(int x, int y)
        {
            return GetFeature(x, y) as HoeDirt;
        }

        public void SetFeature(int x, int y, TerrainFeature feature)
        {
            for (var i = 0; i < terrainFeatures.Pairs.Count; i++)
            {
                if ((int)terrainFeatures.Pairs[i].Key.X == x && (int)terrainFeatures.Pairs[i].Key.Y == y)
                {
                    terrainFeatures.Pairs[i] = new KeyValuePair<Vector2, TerrainFeature>(new Vector2(x, y), feature);
                    return;
                }
            }
            terrainFeatures.Pairs.Add(new KeyValuePair<Vector2, TerrainFeature>(new Vector2(x, y), feature));
        }

        public bool answerDialogue(Response answer)
        {
            AnswerDialogueCalls++;
            LastAnswer = answer;
            return AnswerDialogueResult;
        }

        public bool checkAction(int x, int y, Farmer who)
        {
            CheckActionCalls++;
            return false;
        }
    }

    public class Farm : GameLocation
    {
        public bool greenhouseUnlocked = true;

        public Farm()
        {
            NameOrUniqueName = "Farm";
            DisplayName = "Farm";
            IsOutdoors = true;
            IsFarm = true;
        }
    }

    public class Map
    {
        public int Width = 80;
        public int Height = 64;
        public List<MapLayer> Layers { get; } = new List<MapLayer> { new MapLayer() };
    }

    public class MapLayer
    {
        public int LayerWidth = 80;
        public int LayerHeight = 64;
    }

    public class NPC : Character
    {
        public bool IsVillager { get; set; } = true;
        public bool CanSocialize { get; set; } = true;
        public string Birthday_Season { get; set; } = "spring";
        public int Birthday_Day { get; set; } = 1;
        public int CheckActionCalls;
        public bool CheckActionResult = true;

        public virtual bool checkAction(Farmer who, GameLocation location)
        {
            CheckActionCalls++;
            if (CheckActionResult)
            {
                Game1.dialogueUp = true;
                Game1.isQuestion = true;
                Game1.activeClickableMenu = new DialogueBox
                {
                    responses = new[] { new Response("Yes", "Yes please"), new Response("No", "No thanks") },
                    isQuestion = true,
                    fullDialogue = "Hello from " + Name,
                };
            }
            return CheckActionResult;
        }
    }

    public class FarmAnimal
    {
        public string Name { get; set; } = "";
        public string displayName { get; set; } = "";
        public string type { get; set; } = "Cow";
        public string displayType { get; set; } = "Dairy Cow";
        public int age { get; set; } = 1;
        public int health { get; set; } = 5;
        public int happiness { get; set; } = 200;
        public int fullness { get; set; } = 100;
        public int friendshipTowardFarmer { get; set; } = 50;
        public string buildingTypeILiveIn { get; set; } = "Barn";
        public Vector2 Position { get; set; }
        public Point TilePoint { get; set; }
    }

}

namespace StardewValley.Network
{
    public class LocationWeather
    {
        public string Weather { get; set; } = "Sun";
        public string WeatherForTomorrow { get; set; } = "Rain";
        public bool IsRaining { get; set; }
        public bool IsSnowing { get; set; }
        public bool IsLightning { get; set; }
        public bool IsDebrisWeather { get; set; }
        public bool IsGreenRain { get; set; }
    }
}

namespace StardewValley.TerrainFeatures
{
    public abstract class TerrainFeature
    {
        public virtual bool performUseAction(Microsoft.Xna.Framework.Vector2 tileLocation)
        {
            return false;
        }
    }

    public class HoeDirt : TerrainFeature
    {
        public int state;
        public string fertilizer = "";
        public Crop? crop { get; set; }
        public bool Watered { get; set; }
        public bool CanPlantResult { get; set; } = true;
        public bool PerformUseActionResult { get; set; } = true;
        public int PerformUseActionCalls;
        public bool CanPlantCalls;
        public bool isWatered() => Watered || (state & 1) != 0;
        public bool readyForHarvest() => crop != null && crop.ReadyToHarvest;
        public bool canPlantThisSeedHere(string itemId, bool isFertilizer)
        {
            CanPlantCalls = true;
            return CanPlantResult && crop == null;
        }
        public override bool performUseAction(Microsoft.Xna.Framework.Vector2 tileLocation)
        {
            PerformUseActionCalls++;
            if (!PerformUseActionResult) return false;
            if (crop != null) crop = null;
            return true;
        }
    }

    public class Tree : TerrainFeature
    {
        public int growthStage = 5;
        public string treeType = "1";
        public float health = 10f;
        public bool stump;
    }
}

namespace StardewValley
{
    using StardewValley.TerrainFeatures;

    public class Crop
    {
        public bool ReadyToHarvest { get; set; }
        public bool fullyGrown { get; set; }
        public bool dead;
        public int currentPhase;
        public int phaseToShow;
        public int dayOfCurrentPhase;
        public bool forageCrop;
        public string indexOfHarvest = "24";
    }

    public class Event
    {
        public string id = "";
        public string[] eventCommands = new string[0];
        public string FestivalName { get; set; } = "";
        public bool isFestival;
        public bool isWedding;
        public bool playerControlSequence { get; set; }
        public int CurrentCommand { get; set; }
    }
}

namespace StardewValley.Pathfinding
{
    using Microsoft.Xna.Framework;
    using StardewValley;

    public class PathFindController
    {
        public List<Point>? pathToEndPoint;
        public Point endPoint;
        public Character? character;
        public GameLocation? location;

        public PathFindController(Character c, GameLocation location, Point endPoint, int finalFacingDirection)
        {
            character = c;
            this.location = location;
            this.endPoint = endPoint;
            var blocked = false;
            foreach (var b in location.BlockedTiles)
            {
                if (b.X == endPoint.X && b.Y == endPoint.Y) blocked = true;
            }
            if (blocked || endPoint.X < 0 || endPoint.Y < 0 || endPoint.X >= 80 || endPoint.Y >= 64)
            {
                pathToEndPoint = new List<Point>();
                return;
            }
            var current = c.TilePoint;
            var path = new List<Point>();
            var x = current.X;
            var y = current.Y;
            while (x != endPoint.X)
            {
                x += x < endPoint.X ? 1 : -1;
                path.Add(new Point(x, y));
            }
            while (y != endPoint.Y)
            {
                y += y < endPoint.Y ? 1 : -1;
                path.Add(new Point(x, y));
            }
            pathToEndPoint = path;
        }

        public bool update(GameTime time)
        {
            return pathToEndPoint == null || pathToEndPoint.Count == 0;
        }

        public bool isPlayerPresent()
        {
            return true;
        }
    }

    public struct GameTime
    {
    }
}

namespace StardewValley.Monsters
{
    public class Monster : StardewValley.NPC
    {
        public override bool IsMonster => true;
    }
}

namespace StardewValley.Quests
{
    public class Quest
    {
        public string id = "";
        public string questTitle { get; set; } = "";
        public string questDescription { get; set; } = "";
        public string currentObjective { get; set; } = "";
        public int questType = 1;
        public int moneyReward;
        public int daysLeft = -1;
        public bool completed;
        public bool accepted = true;
        public bool dailyQuest;
    }
}

namespace StardewValley.Buildings
{
    using StardewValley;

    public class Building
    {
        public string buildingType = "Barn";
        public int tileX = 5;
        public int tileY = 6;
        public int tilesWide = 4;
        public int tilesHigh = 3;
        public int daysOfConstructionLeft = 0;
        public int daysUntilUpgrade = 0;
        public string upgradeName = "";
        public bool isCabin { get; set; }
        public GameLocation? indoors;
        public long owner = 1;
    }
}

namespace StardewValley.Menus
{
    using StardewValley;

    public class DialogueBox
    {
        public Response[] responses = new Response[0];
        public bool isQuestion;
        public string fullDialogue = "";
        public bool dialogueFinished;
        public int selectedResponse = -1;
        public int CloseCalls;
        public int OutroCalls;

        public void closeDialogue()
        {
            CloseCalls++;
            if (ReferenceEquals(Game1.activeClickableMenu, this))
            {
                Game1.activeClickableMenu = null;
            }
            Game1.dialogueUp = false;
        }

        private void tryOutro()
        {
            OutroCalls++;
        }
    }

    public class FakeOtherMenu
    {
    }

    public class TitleMenu
    {
    }
}

namespace StardewValley.Inventories
{
    using StardewValley;

    public class Inventory : IList<Item?>
    {
        private readonly Item?[] _items = new Item?[36];

        public Item? this[int index]
        {
            get => _items[index];
            set => _items[index] = value;
        }

        public int Count => _items.Length;
        public bool IsReadOnly => false;

        public int IndexOf(Item? item) => Array.IndexOf(_items, item);
        public void Insert(int index, Item? item) => throw new NotSupportedException();
        public void RemoveAt(int index) => _items[index] = null;
        public void Add(Item? item) => throw new NotSupportedException();
        public void Clear() => Array.Clear(_items, 0, _items.Length);
        public bool Contains(Item? item) => IndexOf(item) >= 0;
        public void CopyTo(Item?[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public bool Remove(Item? item)
        {
            var i = IndexOf(item);
            if (i < 0) return false;
            _items[i] = null;
            return true;
        }
        public IEnumerator<Item?> GetEnumerator() => ((IEnumerable<Item?>)_items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }
}

namespace StardewValley.Tools
{
    using StardewValley;
    using StardewValley.TerrainFeatures;

    public class Hoe : Tool
    {
        public int LastTilledX = -1;
        public int LastTilledY = -1;

        public override void DoFunction(GameLocation location, int x, int y, int power, Farmer who)
        {
            base.DoFunction(location, x, y, power, who);
            var tx = x / 64;
            var ty = y / 64;
            LastTilledX = tx;
            LastTilledY = ty;
            if (location.GetDirt(tx, ty) == null)
            {
                location.SetFeature(tx, ty, new HoeDirt());
            }
            who.Stamina = Math.Max(0f, who.Stamina - 2f);
        }
    }

    public class Pickaxe : Tool
    {
        public override void DoFunction(GameLocation location, int x, int y, int power, Farmer who)
        {
            base.DoFunction(location, x, y, power, who);
            who.Stamina = Math.Max(0f, who.Stamina - 2f);
        }
    }

    public class Axe : Tool
    {
        public override void DoFunction(GameLocation location, int x, int y, int power, Farmer who)
        {
            base.DoFunction(location, x, y, power, who);
            who.Stamina = Math.Max(0f, who.Stamina - 2f);
        }
    }

    public class WateringCan : Tool
    {
        public int WaterLeft { get; set; } = 40;
        public bool IsBottomless { get; set; }

        public override void DoFunction(GameLocation location, int x, int y, int power, Farmer who)
        {
            base.DoFunction(location, x, y, power, who);
            if (!IsBottomless && WaterLeft > 0) WaterLeft--;
            var dirt = location.GetDirt(x / 64, y / 64);
            if (dirt != null)
            {
                dirt.Watered = true;
                dirt.state |= 1;
            }
            who.Stamina = Math.Max(0f, who.Stamina - 2f);
        }
    }

    public class MeleeWeapon : Tool
    {
    }
}

namespace StardewValley
{
    using System.Collections;
    using Microsoft.Xna.Framework;
    using StardewValley.Buildings;
    using StardewValley.Menus;
    using StardewValley.Quests;
    using StardewValley.Tools;

    public static class Utility
    {
        public static int TryPlaceCalls;
        public static bool ForcePlaceFailure;

        public static bool tryToPlaceItem(GameLocation location, Object item, int x, int y)
        {
            TryPlaceCalls++;
            if (ForcePlaceFailure) return false;
            var tx = x / 64;
            var ty = y / 64;
            var dirt = location.GetDirt(tx, ty);
            if (dirt == null || dirt.crop != null || item.Stack <= 0) return false;
            dirt.crop = new Crop
            {
                fullyGrown = false,
                ReadyToHarvest = false,
                indexOfHarvest = item.ItemId,
                currentPhase = 0,
                phaseToShow = 0,
                dayOfCurrentPhase = 0,
            };
            item.Stack--;
            return true;
        }

        public static bool playerCanPlaceItemHere(GameLocation location, Item item, int x, int y, Farmer who, bool contains)
        {
            return true;
        }

        public static bool tileWithinRadiusOfPlayer(int xTile, int yTile, int tileRadius, Farmer f)
        {
            return Math.Max(Math.Abs(xTile - f.TilePoint.X), Math.Abs(yTile - f.TilePoint.Y)) <= tileRadius;
        }
    }

    public class SaveGame
    {
        public static string? LastLoaded;
        public static bool LastEmergency;
        public static bool LastBackup;
        public static int LoadCalls;
        public static bool HoldLoad;

        public static void Load(string save, bool emergency, bool backup)
        {
            LastLoaded = save;
            LastEmergency = emergency;
            LastBackup = backup;
            LoadCalls++;
            Game1.gameMode = 6;
            Game1.hasLoadedGame = false;
            Game1.pendingLoadTicks = 2;
            Game1.pendingLoadSave = save;
        }
    }

    public class Game1
    {
        public static int year = 1;
        public static Season season = Season.Spring;
        public static int dayOfMonth = 1;
        public static int timeOfDay = 600;
        public static bool isTimePaused;
        public static bool hasLoadedGame;
        public static bool paused;
        public static bool newDay;
        public static bool exitToTitle;
        public static IEnumerator<int>? currentLoader;
        public static Color outdoorLight;
        public static Game1 game1 = new Game1();
        public static Farmer? player { get; set; }
        public static GameLocation? currentLocation { get; set; }
        public static object? activeClickableMenu { get; set; }
        public static byte gameMode;
        public static bool isRaining;
        public static bool isSnowing;
        public static bool isLightning;
        public static bool isDebrisWeather;
        public static bool dialogueUp;
        public static bool isQuestion;
        public static object? currentMinigame;
        public static Event? currentEvent;
        public static WorldDate Date { get; } = new WorldDate();

        public static string? LastWarpLocation;
        public static int LastWarpX;
        public static int LastWarpY;
        public static bool LastWarpFace;
        public static bool LastWarpFade;
        public static int ExitToTitleCalls;
        public static int PressActionCalls;
        public static int TryToCheckAtCalls;
        public static int LastCheckTileX = -1;
        public static int LastCheckTileY = -1;
        public static int InteractPickedUpCount;
        public static bool HoldFakeMovement;
        public static int pendingLoadTicks;
        public static string? pendingLoadSave;

        private static readonly List<GameLocation> _locations = new List<GameLocation>();
        public static List<GameLocation> locations => _locations;
        public static Farm farm = new Farm();

        public bool IsSaving { get; set; }

        public static byte get_gameMode() => gameMode;

        public static void exitActiveMenu()
        {
            activeClickableMenu = null;
        }

        public static void ExitToTitle(Action? callback)
        {
            ExitToTitleCalls++;
            exitToTitle = true;
            gameMode = 0;
        }

        public static void warpFarmer(string location, int x, int y, bool faceDirectionAfterWarp, bool fade)
        {
            LastWarpLocation = location;
            LastWarpX = x;
            LastWarpY = y;
            LastWarpFace = faceDirectionAfterWarp;
            LastWarpFade = fade;
            if (player != null)
            {
                player.TilePoint = new Point(x, y);
                player.Position = new Vector2(x * 64f, y * 64f);
            }
        }

        public static Event? CurrentEvent => currentEvent;
        public static bool get_IsChatting() => dialogueUp;

        public static Farm getFarm() => farm;

        public static GameLocation? getLocationFromName(string name)
        {
            foreach (var loc in _locations)
            {
                if (loc.NameOrUniqueName == name) return loc;
            }
            return null;
        }

        public static bool pressActionButton(Microsoft.Xna.Framework.Input.KeyboardState kb,
            Microsoft.Xna.Framework.Input.MouseState mouse, Microsoft.Xna.Framework.Input.GamePadState pad)
        {
            PressActionCalls++;
            if (!dialogueUp) return false;
            if (activeClickableMenu is DialogueBox box)
            {
                if (box.isQuestion) return true;
                if (!box.dialogueFinished) box.dialogueFinished = true;
                return true;
            }
            dialogueUp = false;
            return true;
        }

        public static bool pressUseToolButton()
        {
            return true;
        }

        public static bool tryToCheckAt(Vector2 grabTile, Farmer who)
        {
            TryToCheckAtCalls++;
            var x = (int)grabTile.X;
            var y = (int)grabTile.Y;
            LastCheckTileX = x;
            LastCheckTileY = y;
            if (currentLocation == null) return false;
            foreach (var npc in currentLocation.characters.ToArray())
            {
                if (npc.IsMonster) continue;
                if (npc.TilePoint.X == x && npc.TilePoint.Y == y)
                {
                    return npc.checkAction(who, currentLocation);
                }
            }
            var obj = currentLocation.getObjectAt(x, y, false);
            if (obj != null && obj.CanBeGrabbed)
            {
                var slot = -1;
                for (var i = 0; i < who.Items.Count; i++)
                {
                    if (who.Items[i] == null)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot >= 0)
                {
                    who.Items[slot] = obj;
                    currentLocation.RemoveObjectAt(x, y);
                    InteractPickedUpCount++;
                    return true;
                }
            }
            return false;
        }

        public static void AdvanceFakeMovement()
        {
            if (HoldFakeMovement) return;
            if (player?.controller == null) return;
            var pc = (Pathfinding.PathFindController)player.controller;
            if (pc.pathToEndPoint == null || pc.pathToEndPoint.Count == 0)
            {
                player.controller = null;
                return;
            }
            var next = pc.pathToEndPoint[0];
            pc.pathToEndPoint.RemoveAt(0);
            player.TilePoint = next;
            player.Position = new Vector2(next.X * 64f + 32f, next.Y * 64f + 32f);
            if (pc.pathToEndPoint.Count == 0)
            {
                player.controller = null;
            }
        }

        public static void AdvanceFakeEating()
        {
            if (Farmer.EatPendingTicks > 0)
            {
                Farmer.EatPendingTicks--;
                if (Farmer.EatPendingTicks == 0)
                {
                    if (player != null)
                    {
                        player.Stamina = Math.Min(player.MaxStamina, player.Stamina + 10f);
                        player.isEating = false;
                    }
                    Farmer.EatPendingObject = null;
                }
            }
        }

        public static void AdvanceFakeLoading()
        {
            if (pendingLoadTicks <= 0 || SaveGame.HoldLoad) return;
            pendingLoadTicks--;
            if (pendingLoadTicks == 0)
            {
                gameMode = 3;
                hasLoadedGame = true;
                currentLocation = farm;
                player ??= new Farmer
                {
                    TilePoint = new Point(10, 10),
                    Position = new Vector2(10 * 64 + 32, 10 * 64 + 32),
                };
            }
        }

        public static void ResetForWorld()
        {
            gameMode = 3;
            hasLoadedGame = true;
            newDay = false;
            exitToTitle = false;
            isTimePaused = false;
            paused = false;
            year = 1;
            season = Season.Spring;
            dayOfMonth = 1;
            timeOfDay = 600;
            outdoorLight = default;
            activeClickableMenu = null;
            currentLoader = null;
            isRaining = false;
            isSnowing = false;
            isLightning = false;
            isDebrisWeather = false;
            dialogueUp = false;
            isQuestion = false;
            currentMinigame = null;
            currentEvent = null;
            player = new Farmer();
            farm = new Farm();
            currentLocation = farm;
            _locations.Clear();
            _locations.Add(farm);
            SaveGame.LastLoaded = null;
            SaveGame.LoadCalls = 0;
            SaveGame.HoldLoad = false;
            pendingLoadTicks = 0;
            pendingLoadSave = null;
            Farmer.EatCalls = 0;
            Farmer.EatRefuse = false;
            Farmer.EatDelayTicks = 0;
            Farmer.EatPendingTicks = 0;
            Farmer.EatPendingObject = null;
            Utility.TryPlaceCalls = 0;
            Utility.ForcePlaceFailure = false;
            ExitToTitleCalls = 0;
            PressActionCalls = 0;
            TryToCheckAtCalls = 0;
            LastCheckTileX = -1;
            LastCheckTileY = -1;
            InteractPickedUpCount = 0;
            HoldFakeMovement = false;
        }
    }
}
