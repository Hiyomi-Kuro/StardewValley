using System.Collections;
using System.Collections.Generic;
using System.Text;

namespace MuMu.Automation;

internal sealed partial class GameBridge
{
    // ------------------------------------------------------------------ state snapshot

    internal string CaptureStateJson(long tick, string timestamp, string sessionId, string modVersion, string gameVersion,
        int commandErrors, int tickFaults, int writeErrors, int duplicateCommands, string lastCommandId,
        string lastError)
    {
        var bound = EnsureBound();
        _snapshotVersion++;
        var snapshotVersion = _snapshotVersion;

        var gameMode = -1;
        var hasLoaded = false;
        var timePaused = false;
        var paused = false;
        var newDay = false;
        var exitToTitle = false;
        var isSaving = false;
        var inEvent = false;
        var isChatting = false;
        var dialogueUp = false;
        var isQuestion = false;
        string? activeMenu = null;
        string? minigame = null;
        var loaderPresent = false;
        var year = -1;
        var season = -1;
        var dayOfMonth = -1;
        var timeOfDay = -1;
        string? dayOfWeek = null;
        string? locationName = null;
        string? locationType = null;
        var locationPresent = false;
        var outdoors = false;
        var isFarm = false;
        var isGreenhouse = false;
        var playerPresent = false;
        double posX = 0;
        double posY = 0;
        var tileX = -1;
        var tileY = -1;
        var facing = -1;
        var money = -1;
        var health = -1;
        var maxHealth = -1;
        var maxStamina = -1;
        var stamina = 0.0;
        var staminaOk = false;
        var canMove = false;

        object? player = null;
        object? location = null;
        object? menu = null;

        if (bound)
        {
            var b = _binding;
            gameMode = b.ReadGameMode();
            hasLoaded = b.ReadStaticBool(b.HasLoadedGame);
            timePaused = b.ReadStaticBool(b.IsTimePaused);
            paused = b.ReadStaticBool(b.Paused);
            newDay = b.ReadStaticBool(b.NewDay);
            exitToTitle = b.ReadStaticBool(b.ExitToTitle);
            year = b.ReadStaticInt(b.Year);
            season = b.ReadStaticInt(b.Season);
            dayOfMonth = b.ReadStaticInt(b.DayOfMonth);
            timeOfDay = b.ReadStaticInt(b.TimeOfDay);
            dialogueUp = b.ReadStaticBool(b.DialogueUpField);
            isQuestion = b.ReadStaticBool(b.IsQuestionField);
            loaderPresent = b.ReadStaticField(b.CurrentLoader) != null;

            try
            {
                if (b.Game1InstanceField != null && b.IsSaving != null)
                {
                    var instance = b.ReadStaticField(b.Game1InstanceField);
                    if (instance != null)
                    {
                        var value = b.IsSaving.GetValue(instance);
                        isSaving = value is bool saving && saving;
                    }
                }
            }
            catch (Exception)
            {
                // Optional snapshot field.
            }

            menu = b.GetActiveMenu();
            if (menu != null)
            {
                activeMenu = menu.GetType().FullName ?? menu.GetType().Name;
            }
            var minigameObj = b.GetMinigame();
            if (minigameObj != null)
            {
                minigame = minigameObj.GetType().FullName ?? minigameObj.GetType().Name;
            }
            inEvent = b.ReadCurrentEventObject() != null;
            object? chatting = null;
            if (b.GetIsChatting != null)
            {
                try
                {
                    chatting = b.GetIsChatting.Invoke(null, null);
                }
                catch (Exception)
                {
                    chatting = null;
                }
            }
            isChatting = chatting is bool cb && cb;

            player = b.StaticPropValue(b.Player);
            location = b.StaticPropValue(b.CurrentLocation);
            if (location != null)
            {
                locationPresent = true;
                if (!ReadLocationName(location, out var ln))
                {
                    ln = location.GetType().Name;
                }
                locationName = ln;
                locationType = location.GetType().FullName ?? location.GetType().Name;
                outdoors = b.ReadMember(location, "IsOutdoors") is bool ob && ob;
                isFarm = b.ReadMember(location, "IsFarm") is bool fb && fb;
                isGreenhouse = b.ReadMember(location, "IsGreenhouse") is bool gb && gb;
            }

            if (player != null)
            {
                playerPresent = true;
                ReadPlayerCore(player, out posX, out posY, out tileX, out tileY, out facing, out money,
                    out health, out maxHealth, out stamina, out staminaOk, out maxStamina, out canMove);
                if (b.DateProperty != null)
                {
                    var date = b.StaticPropValue(b.DateProperty);
                    if (date != null)
                    {
                        var dow = b.ReadMember(date, "DayOfWeek");
                        if (dow != null)
                        {
                            dayOfWeek = dow.ToString();
                        }
                    }
                }
            }
        }

        var sb = new StringBuilder(8192);
        sb.Append("{\"schema\":").Append(Protocol.Schema.ToString());
        sb.Append(",\"protocol\":").Append(JsonText.Quote(Protocol.Name));
        sb.Append(",\"snapshotVersion\":").Append(snapshotVersion.ToString());
        sb.Append(",\"sessionId\":").Append(JsonText.Quote(sessionId));
        sb.Append(",\"mod\":\"MuMu.Automation\"");
        sb.Append(",\"modVersion\":").Append(JsonText.Quote(string.IsNullOrEmpty(modVersion) ? Protocol.ModVersion : modVersion));
        sb.Append(",\"tick\":").Append(tick.ToString());
        sb.Append(",\"updatedAt\":").Append(JsonText.Quote(timestamp));
        sb.Append(",\"gameVersion\":").Append(JsonText.Quote(gameVersion));
        sb.Append(",\"bound\":").Append(JsonText.Bool(bound));
        sb.Append(",\"coreReady\":").Append(JsonText.Bool(CoreReady));
        sb.Append(",\"missing\":[");
        for (var i = 0; i < _binding.Missing.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(JsonText.Quote(_binding.Missing[i]));
        }
        sb.Append(']');
        sb.Append(",\"featureMissing\":[");
        for (var i = 0; i < _binding.FeatureMissing.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(JsonText.Quote(_binding.FeatureMissing[i]));
        }
        sb.Append(']');
        sb.Append(",\"commandErrors\":").Append(commandErrors.ToString());
        sb.Append(",\"tickFaults\":").Append(tickFaults.ToString());
        sb.Append(",\"writeErrors\":").Append(writeErrors.ToString());
        sb.Append(",\"duplicateCommands\":").Append(duplicateCommands.ToString());
        sb.Append(",\"lastCommandId\":").Append(JsonText.Quote(lastCommandId));
        sb.Append(",\"lastError\":").Append(JsonText.Quote(lastError));

        sb.Append(",\"capabilities\":{\"supportedCount\":").Append(SupportedActionCount.ToString());
        sb.Append(",\"unsupportedCount\":").Append(UnsupportedActionCount.ToString());
        sb.Append(",\"supported\":").Append(SupportedNamesJson());
        sb.Append(",\"unsupported\":").Append(UnsupportedNamesJson());
        sb.Append('}');

        sb.Append(",\"game\":{");
        sb.Append("\"mode\":").Append(gameMode >= 0 ? gameMode.ToString() : "null");
        sb.Append(",\"modeName\":").Append(JsonText.Quote(ModeName(gameMode)));
        sb.Append(",\"hasLoadedGame\":").Append(JsonText.Bool(hasLoaded));
        sb.Append(",\"isTimePaused\":").Append(JsonText.Bool(timePaused));
        sb.Append(",\"paused\":").Append(JsonText.Bool(paused));
        sb.Append(",\"newDay\":").Append(JsonText.Bool(newDay));
        sb.Append(",\"exitToTitle\":").Append(JsonText.Bool(exitToTitle));
        sb.Append(",\"isSaving\":").Append(JsonText.Bool(isSaving));
        sb.Append(",\"inEvent\":").Append(JsonText.Bool(inEvent));
        sb.Append(",\"isChatting\":").Append(JsonText.Bool(isChatting));
        sb.Append(",\"dialogueUp\":").Append(JsonText.Bool(dialogueUp));
        sb.Append(",\"isQuestion\":").Append(JsonText.Bool(isQuestion));
        sb.Append(",\"activeMenu\":").Append(JsonText.Quote(activeMenu));
        sb.Append(",\"activeMenuType\":").Append(JsonText.Quote(activeMenu));
        sb.Append(",\"currentMinigame\":").Append(JsonText.Quote(minigame));
        sb.Append(",\"loaderPresent\":").Append(JsonText.Bool(loaderPresent));
        sb.Append('}');

        sb.Append(",\"world\":{\"locationPresent\":").Append(JsonText.Bool(locationPresent));
        sb.Append(",\"location\":").Append(JsonText.Quote(locationName));
        sb.Append(",\"locationType\":").Append(JsonText.Quote(locationType));
        sb.Append(",\"outdoors\":").Append(locationPresent ? JsonText.Bool(outdoors) : "null");
        sb.Append(",\"isFarm\":").Append(locationPresent ? JsonText.Bool(isFarm) : "null");
        sb.Append(",\"isGreenhouse\":").Append(locationPresent ? JsonText.Bool(isGreenhouse) : "null");
        sb.Append(",\"year\":").Append(IntOrNull(year));
        sb.Append(",\"season\":").Append(IntOrNull(season));
        sb.Append(",\"seasonName\":").Append(JsonText.Quote(SeasonName(season)));
        sb.Append(",\"dayOfMonth\":").Append(IntOrNull(dayOfMonth));
        sb.Append(",\"dayOfWeek\":").Append(JsonText.Quote(dayOfWeek));
        sb.Append(",\"timeOfDay\":").Append(IntOrNull(timeOfDay));
        sb.Append(",\"clock\":").Append(JsonText.Quote(ClockText(timeOfDay)));
        AppendWeatherJson(sb, location);
        AppendFarmSummaryJson(sb);
        AppendMapSizeJson(sb, location);
        sb.Append('}');

        sb.Append(",\"player\":{\"present\":").Append(JsonText.Bool(playerPresent));
        if (playerPresent && player != null)
        {
            sb.Append(",\"x\":").Append(JsonText.FormatNumber(posX));
            sb.Append(",\"y\":").Append(JsonText.FormatNumber(posY));
            sb.Append(",\"tileX\":").Append(IntOrNull(tileX));
            sb.Append(",\"tileY\":").Append(IntOrNull(tileY));
            sb.Append(",\"facing\":").Append(IntOrNull(facing));
            sb.Append(",\"money\":").Append(IntOrNull(money));
            sb.Append(",\"health\":").Append(IntOrNull(health));
            sb.Append(",\"maxHealth\":").Append(IntOrNull(maxHealth));
            sb.Append(",\"stamina\":").Append(staminaOk ? JsonText.FormatNumber(stamina) : "null");
            sb.Append(",\"maxStamina\":").Append(IntOrNull(maxStamina));
            sb.Append(",\"canMove\":").Append(JsonText.Bool(canMove));
            sb.Append(",\"usingTool\":").Append(JsonText.Bool(_binding.ReadBool(player, "UsingTool")));
            sb.Append(",\"isEating\":").Append(JsonText.Bool(_binding.ReadBool(player, "isEating")));
            sb.Append(",\"exhausted\":").Append(JsonText.Bool(_binding.ReadBool(player, "exhausted")));
            sb.Append(",\"isInBed\":").Append(JsonText.Bool(_binding.ReadBool(player, "isInBed")));
            var slot = _binding.ReadInt(player, "CurrentToolIndex");
            sb.Append(",\"activeSlot\":").Append(slot >= 0 ? slot.ToString() : "null");
            sb.Append(",\"activeItem\":").Append(BuildItemJson(_binding.ReadMember(player, "CurrentItem")));
            sb.Append(",\"skills\":{");
            sb.Append("\"farming\":").Append(_binding.ReadInt(player, "FarmingLevel").ToString());
            sb.Append(",\"mining\":").Append(_binding.ReadInt(player, "MiningLevel").ToString());
            sb.Append(",\"fishing\":").Append(_binding.ReadInt(player, "FishingLevel").ToString());
            sb.Append(",\"foraging\":").Append(_binding.ReadInt(player, "ForagingLevel").ToString());
            sb.Append(",\"combat\":").Append(_binding.ReadInt(player, "CombatLevel").ToString());
            sb.Append(",\"luck\":").Append(_binding.ReadInt(player, "LuckLevel").ToString());
            sb.Append('}');
            sb.Append(",\"dailyLuck\":").Append(JsonText.FormatNumber(GameBinding.ToDouble(_binding.ReadMember(player, "DailyLuck"))));
            sb.Append(",\"houseUpgradeLevel\":").Append(IntOrNull(_binding.ReadInt(player, "HouseUpgradeLevel")));
            sb.Append(",\"deepestMineLevel\":").Append(IntOrNull(_binding.ReadInt(player, "deepestMineLevel")));
            sb.Append(",\"inventory\":").Append(BuildInventoryJson(player));
            sb.Append(",\"equipment\":").Append(BuildEquipmentJson(player));
        }
        sb.Append('}');

        sb.Append(",\"characters\":");
        AppendCharactersArray(sb, location, 32);
        sb.Append(",\"quests\":");
        AppendQuestsArray(sb, player, 24);
        sb.Append(",\"event\":");
        AppendEventJson(sb);
        sb.Append(",\"activeMenuDetail\":");
        AppendMenuDetailJson(sb, menu);
        sb.Append('}');
        return sb.ToString();
    }

    private static string ModeName(int mode)
    {
        if (mode == 0) return "title";
        if (mode == 3) return "playing";
        if (mode == 6) return "loading";
        if (mode == 9) return "loadError";
        if (mode < 0) return "unknown";
        return "mode" + mode.ToString();
    }

    private static string SeasonName(int season)
    {
        if (season == 0) return "spring";
        if (season == 1) return "summer";
        if (season == 2) return "fall";
        if (season == 3) return "winter";
        return "unknown";
    }

    private static string ClockText(int timeOfDay)
    {
        if (timeOfDay < 0)
        {
            return "unknown";
        }
        var hour = (timeOfDay / 100) % 24;
        var minute = timeOfDay % 100;
        if (hour < 0 || minute < 0 || minute > 59)
        {
            return "invalid";
        }
        return Two(hour) + ":" + Two(minute);
    }

    private static string Two(int value)
    {
        return value < 10 ? "0" + value.ToString() : value.ToString();
    }

    private void ReadPlayerCore(object player, out double posX, out double posY, out int tileX,
        out int tileY, out int facing, out int money, out int health, out int maxHealth, out double stamina,
        out bool staminaOk, out int maxStamina, out bool canMove)
    {
        posX = 0;
        posY = 0;
        tileX = -1;
        tileY = -1;
        facing = -1;
        money = -1;
        health = -1;
        maxHealth = -1;
        maxStamina = -1;
        stamina = 0;
        staminaOk = false;
        canMove = false;
        try
        {
            if (_binding.FarmerPosition != null)
            {
                var pos = _binding.FarmerPosition.GetValue(player);
                if (pos != null && _binding.TryReadVector2(pos, out var px, out var py))
                {
                    posX = px;
                    posY = py;
                }
            }
            if (_binding.FarmerTilePoint != null)
            {
                var tile = _binding.FarmerTilePoint.GetValue(player);
                _binding.TryReadPoint(tile, out tileX, out tileY);
            }
            facing = ToPropertyInt(player, _binding.FarmerFacing);
            money = ToPropertyInt(player, _binding.FarmerMoney);
            if (_binding.FarmerHealthField != null)
            {
                health = GameBinding.ToInt(_binding.FarmerHealthField.GetValue(player));
            }
            if (_binding.FarmerMaxHealthField != null)
            {
                maxHealth = GameBinding.ToInt(_binding.FarmerMaxHealthField.GetValue(player));
            }
            if (_binding.FarmerStamina != null)
            {
                var raw = _binding.FarmerStamina.GetValue(player);
                if (raw is float f)
                {
                    stamina = f;
                    staminaOk = true;
                }
                else if (raw is double d)
                {
                    stamina = d;
                    staminaOk = true;
                }
            }
            maxStamina = ToPropertyInt(player, _binding.FarmerMaxStamina);
            canMove = _binding.FarmerCanMove != null && _binding.FarmerCanMove.GetValue(player) is bool b && b;
        }
        catch (Exception)
        {
            // Keep the snapshot readable; the next write retries.
        }
    }

    private static int ToPropertyInt(object instance, System.Reflection.PropertyInfo? prop)
    {
        if (prop == null)
        {
            return -1;
        }
        try
        {
            return GameBinding.ToInt(prop.GetValue(instance), -1);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    // ------------------------------------------------------------------ weather / farm / map

    private void AppendWeatherJson(StringBuilder sb, object? location)
    {
        string? weather = null;
        string? weatherTomorrow = null;
        var raining = _binding.ReadStaticBool(_binding.IsRainingField);
        var snowing = _binding.ReadStaticBool(_binding.IsSnowingField);
        var lightning = _binding.ReadStaticBool(_binding.IsLightningField);
        var debris = _binding.ReadStaticBool(_binding.IsDebrisWeatherField);
        var greenRain = false;
        if (location != null && _binding.LocationGetWeather != null)
        {
            try
            {
                var w = _binding.LocationGetWeather.Invoke(location, null);
                if (w != null)
                {
                    weather = _binding.ReadMember(w, "Weather") as string;
                    weatherTomorrow = _binding.ReadMember(w, "WeatherForTomorrow") as string;
                    raining = _binding.ReadBool(w, "IsRaining");
                    snowing = _binding.ReadBool(w, "IsSnowing");
                    lightning = _binding.ReadBool(w, "IsLightning");
                    debris = _binding.ReadBool(w, "IsDebrisWeather");
                    greenRain = _binding.ReadBool(w, "IsGreenRain");
                }
            }
            catch (Exception)
            {
                // Weather accessor unavailable; keep static flags.
            }
        }
        sb.Append(",\"weather\":").Append(JsonText.Quote(weather));
        sb.Append(",\"weatherForTomorrow\":").Append(JsonText.Quote(weatherTomorrow));
        sb.Append(",\"isRaining\":").Append(JsonText.Bool(raining));
        sb.Append(",\"isSnowing\":").Append(JsonText.Bool(snowing));
        sb.Append(",\"isLightning\":").Append(JsonText.Bool(lightning));
        sb.Append(",\"isDebrisWeather\":").Append(JsonText.Bool(debris));
        sb.Append(",\"isGreenRain\":").Append(JsonText.Bool(greenRain));
    }

    private void AppendFarmSummaryJson(StringBuilder sb)
    {
        object? farm = null;
        if (_binding.GetFarm != null)
        {
            try
            {
                farm = _binding.GetFarm.Invoke(null, null);
            }
            catch (Exception)
            {
                farm = null;
            }
        }
        if (farm == null)
        {
            sb.Append(",\"farm\":null");
            return;
        }
        var buildings = CountCollection(_binding.ReadMember(farm, "buildings"));
        var animals = CountCollection(_binding.ReadMember(farm, "animals"));
        sb.Append(",\"farm\":{\"present\":true,\"buildings\":").Append(buildings.ToString());
        sb.Append(",\"animalsOnFarm\":").Append(animals.ToString());
        sb.Append('}');
    }

    private int CountCollection(object? collection)
    {
        if (collection == null || collection is string)
        {
            return 0;
        }
        if (collection.GetType().GetProperty("Pairs", GameBinding.PublicInstance) != null)
        {
            var pairCount = 0;
            foreach (var _ in _binding.EnumeratePairs(collection))
            {
                pairCount++;
            }
            return pairCount;
        }
        if (collection is ICollection c)
        {
            return c.Count;
        }
        if (collection is IEnumerable enumerable)
        {
            var n = 0;
            foreach (var item in enumerable)
            {
                if (item != null)
                {
                    n++;
                }
            }
            return n;
        }
        return 0;
    }

    private bool TryGetMapSize(object? location, out int width, out int height)
    {
        width = -1;
        height = -1;
        if (location == null)
        {
            return false;
        }
        try
        {
            var map = _binding.ReadMember(location, "Map") ?? _binding.ReadMember(location, "map");
            if (map == null)
            {
                return false;
            }
            var layers = _binding.ReadMember(map, "Layers") as IEnumerable;
            if (layers == null)
            {
                return false;
            }
            foreach (var layer in layers)
            {
                if (layer == null)
                {
                    continue;
                }
                width = _binding.ReadInt(layer, "LayerWidth");
                height = _binding.ReadInt(layer, "LayerHeight");
                return width > 0 && height > 0;
            }
        }
        catch (Exception)
        {
            // Optional data.
        }
        return false;
    }

    private void AppendMapSizeJson(StringBuilder sb, object? location)
    {
        sb.Append(",\"map\":");
        if (TryGetMapSize(location, out var width, out var height))
        {
            sb.Append("{\"width\":").Append(width.ToString()).Append(",\"height\":").Append(height.ToString()).Append('}');
        }
        else
        {
            sb.Append("null");
        }
    }

    // ------------------------------------------------------------------ item / inventory

    internal string BuildItemJson(object? item)
    {
        if (item == null)
        {
            return "null";
        }
        var b = _binding;
        var isTool = b.ToolType != null && b.ToolType.IsInstanceOfType(item);
        var sb = new StringBuilder(256);
        sb.Append("{\"itemId\":").Append(JsonText.Quote(b.ReadMember(item, "ItemId") as string));
        sb.Append(",\"qualifiedItemId\":").Append(JsonText.Quote(b.ReadMember(item, "QualifiedItemId") as string));
        sb.Append(",\"name\":").Append(JsonText.Quote(b.ReadMember(item, "Name") as string));
        sb.Append(",\"displayName\":").Append(JsonText.Quote(b.ReadMember(item, "DisplayName") as string));
        sb.Append(",\"stack\":").Append(b.ReadInt(item, "Stack").ToString());
        sb.Append(",\"quality\":").Append(b.ReadInt(item, "Quality").ToString());
        sb.Append(",\"category\":").Append(b.ReadInt(item, "Category").ToString());
        sb.Append(",\"type\":").Append(JsonText.Quote(item.GetType().Name));
        sb.Append(",\"isTool\":").Append(JsonText.Bool(isTool));
        if (isTool)
        {
            sb.Append(",\"tool\":{\"upgradeLevel\":").Append(b.ReadInt(item, "UpgradeLevel").ToString());
            sb.Append(",\"attachmentSlots\":").Append(b.ReadInt(item, "AttachmentSlotsCount").ToString());
            sb.Append(",\"efficient\":").Append(JsonText.Bool(b.ReadBool(item, "IsEfficient")));
            sb.Append(",\"instantUse\":").Append(JsonText.Bool(b.ReadBool(item, "InstantUse")));
            if (b.WateringCanType != null && b.WateringCanType.IsInstanceOfType(item))
            {
                sb.Append(",\"waterLeft\":").Append(IntOrNull(b.ReadInt(item, "WaterLeft")));
                sb.Append(",\"isBottomless\":").Append(JsonText.Bool(b.ReadBool(item, "IsBottomless")));
            }
            sb.Append('}');
        }
        sb.Append('}');
        return sb.ToString();
    }

    private string BuildInventoryJson(object player)
    {
        if (_binding.FarmerItems == null || _binding.InventoryItemIndexer == null)
        {
            return "{\"available\":false,\"size\":0,\"items\":[]}";
        }
        object? inventory = null;
        try
        {
            inventory = _binding.FarmerItems.GetValue(player);
        }
        catch (Exception)
        {
            inventory = null;
        }
        if (inventory == null)
        {
            return "{\"available\":false,\"size\":0,\"items\":[]}";
        }
        var count = 0;
        if (_binding.InventoryCount != null)
        {
            try
            {
                count = GameBinding.ToInt(_binding.InventoryCount.GetValue(inventory), 0);
            }
            catch (Exception)
            {
                count = 0;
            }
        }
        var sb = new StringBuilder(1024);
        sb.Append("{\"available\":true,\"size\":").Append(count.ToString()).Append(",\"items\":[");
        var first = true;
        for (var i = 0; i < count && i < 64; i++)
        {
            object? item;
            try
            {
                item = _binding.InventoryItemIndexer.GetValue(inventory, new object[] { i });
            }
            catch (Exception)
            {
                continue;
            }
            if (item == null)
            {
                continue;
            }
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append("{\"slot\":").Append(i.ToString()).Append(',');
            var json = BuildItemJson(item);
            sb.Append(json, 1, json.Length - 1);
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private string BuildEquipmentJson(object player)
    {
        var sb = new StringBuilder(256);
        sb.Append('{');
        sb.Append("\"hat\":").Append(BuildItemJson(_binding.ReadMember(player, "hat")));
        sb.Append(",\"boots\":").Append(BuildItemJson(_binding.ReadMember(player, "boots")));
        sb.Append(",\"leftRing\":").Append(BuildItemJson(_binding.ReadMember(player, "leftRing")));
        sb.Append(",\"rightRing\":").Append(BuildItemJson(_binding.ReadMember(player, "rightRing")));
        sb.Append(",\"shirt\":").Append(BuildItemJson(_binding.ReadMember(player, "shirtItem")));
        sb.Append(",\"pants\":").Append(BuildItemJson(_binding.ReadMember(player, "pantsItem")));
        sb.Append('}');
        return sb.ToString();
    }

    internal int GetInventoryCount(object? inventory)
    {
        if (inventory == null || _binding.InventoryCount == null)
        {
            return -1;
        }
        try
        {
            return GameBinding.ToInt(_binding.InventoryCount.GetValue(inventory), -1);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal object? GetInventorySlot(object? inventory, int slot)
    {
        if (inventory == null || _binding.InventoryItemIndexer == null)
        {
            return null;
        }
        try
        {
            return _binding.InventoryItemIndexer.GetValue(inventory, new object[] { slot });
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal bool SetInventorySlot(object? inventory, int slot, object? item)
    {
        if (inventory == null || _binding.InventoryItemIndexer == null)
        {
            return false;
        }
        try
        {
            _binding.InventoryItemIndexer.SetValue(inventory, item, new object[] { slot });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ characters / friendships

    private void AppendCharactersArray(StringBuilder sb, object? location, int limit)
    {
        sb.Append('[');
        if (location != null)
        {
            var first = true;
            var count = 0;
            foreach (var character in _binding.EnumerateObjects(_binding.ReadMember(location, "characters")))
            {
                if (count >= limit)
                {
                    break;
                }
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                count++;
                sb.Append(BuildCharacterJson(character));
            }
        }
        sb.Append(']');
    }

    internal string BuildCharacterJson(object character)
    {
        var b = _binding;
        var isMonster = b.ReadBool(character, "IsMonster") ||
                        (b.MonsterType != null && b.MonsterType.IsInstanceOfType(character));
        var isNpc = b.NpcType != null && b.NpcType.IsInstanceOfType(character) && !isMonster;
        var name = b.ReadMember(character, "Name") as string ?? "";
        var displayName = b.ReadMember(character, "displayName") as string ?? name;
        var sb = new StringBuilder(192);
        sb.Append("{\"kind\":").Append(JsonText.Quote(isMonster ? "monster" : (isNpc ? "npc" : "character")));
        sb.Append(",\"name\":").Append(JsonText.Quote(name));
        sb.Append(",\"displayName\":").Append(JsonText.Quote(displayName));
        var pos = b.ReadMember(character, "Position");
        if (b.TryReadVector2(pos, out var px, out var py))
        {
            sb.Append(",\"x\":").Append(JsonText.FormatNumber(px));
            sb.Append(",\"y\":").Append(JsonText.FormatNumber(py));
        }
        else
        {
            sb.Append(",\"x\":null,\"y\":null");
        }
        var tile = b.ReadMember(character, "TilePoint");
        if (b.TryReadPoint(tile, out var tx, out var ty))
        {
            sb.Append(",\"tileX\":").Append(tx.ToString());
            sb.Append(",\"tileY\":").Append(ty.ToString());
        }
        else
        {
            sb.Append(",\"tileX\":null,\"tileY\":null");
        }
        sb.Append(",\"facing\":").Append(IntOrNull(b.ReadInt(character, "FacingDirection")));
        if (isNpc)
        {
            sb.Append(",\"isVillager\":").Append(JsonText.Bool(b.ReadBool(character, "IsVillager")));
            sb.Append(",\"canSocialize\":").Append(JsonText.Bool(b.ReadBool(character, "CanSocialize")));
            var season = b.ReadMember(character, "Birthday_Season") as string;
            var day = b.ReadInt(character, "Birthday_Day");
            if (!string.IsNullOrEmpty(season) && day > 0)
            {
                sb.Append(",\"birthday\":{\"season\":").Append(JsonText.Quote(season)).Append(",\"day\":").Append(day.ToString()).Append('}');
            }
            else
            {
                sb.Append(",\"birthday\":null");
            }
            sb.Append(",\"friendship\":").Append(BuildFriendshipForName(b.GetPlayer(), name));
        }
        sb.Append('}');
        return sb.ToString();
    }

    private string BuildFriendshipForName(object? player, string npcName)
    {
        if (player == null || string.IsNullOrEmpty(npcName))
        {
            return "null";
        }
        var data = _binding.ReadMember(player, "friendshipData");
        if (data == null)
        {
            return "null";
        }
        foreach (var pair in _binding.EnumeratePairs(data))
        {
            var key = pair.Key as string;
            if (!string.Equals(key, npcName, StringComparison.Ordinal))
            {
                continue;
            }
            var f = GameBinding.Unwrap(pair.Value);
            if (f == null)
            {
                return "null";
            }
            var status = _binding.ReadMember(f, "Status");
            var points = _binding.ReadInt(f, "Points");
            return "{\"points\":" + points.ToString() +
                   ",\"hearts\":" + (points < 0 ? 0 : Math.Min(10, points / 250)).ToString() +
                   ",\"status\":" + JsonText.Quote(status != null ? status.ToString() : null) +
                   ",\"giftsThisWeek\":" + _binding.ReadInt(f, "GiftsThisWeek").ToString() +
                   ",\"giftsToday\":" + _binding.ReadInt(f, "GiftsToday").ToString() +
                   ",\"talkedToToday\":" + JsonText.Bool(_binding.ReadBool(f, "TalkedToToday")) +
                   ",\"roommateMarriage\":" + JsonText.Bool(_binding.ReadBool(f, "RoommateMarriage")) + "}";
        }
        return "null";
    }

    // ------------------------------------------------------------------ quests / event / menu

    private void AppendQuestsArray(StringBuilder sb, object? player, int limit)
    {
        sb.Append('[');
        if (player != null)
        {
            var first = true;
            var count = 0;
            foreach (var quest in _binding.EnumerateObjects(_binding.ReadMember(player, "questLog")))
            {
                if (count >= limit)
                {
                    break;
                }
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                count++;
                sb.Append('{');
                sb.Append("\"id\":").Append(JsonText.Quote(_binding.ReadMember(quest, "id") as string));
                sb.Append(",\"title\":").Append(JsonText.Quote(_binding.ReadMember(quest, "questTitle") as string));
                sb.Append(",\"description\":").Append(JsonText.Quote(_binding.ReadMember(quest, "questDescription") as string));
                sb.Append(",\"objective\":").Append(JsonText.Quote(_binding.ReadMember(quest, "currentObjective") as string));
                sb.Append(",\"questType\":").Append(_binding.ReadInt(quest, "questType").ToString());
                sb.Append(",\"moneyReward\":").Append(_binding.ReadInt(quest, "moneyReward").ToString());
                sb.Append(",\"daysLeft\":").Append(_binding.ReadInt(quest, "daysLeft").ToString());
                sb.Append(",\"completed\":").Append(JsonText.Bool(_binding.ReadBool(quest, "completed")));
                sb.Append(",\"accepted\":").Append(JsonText.Bool(_binding.ReadBool(quest, "accepted")));
                sb.Append(",\"dailyQuest\":").Append(JsonText.Bool(_binding.ReadBool(quest, "dailyQuest")));
                sb.Append('}');
            }
        }
        sb.Append(']');
    }

    private void AppendEventJson(StringBuilder sb)
    {
        var ev = _binding.ReadCurrentEventObject();
        if (ev == null)
        {
            sb.Append("{\"active\":false}");
            return;
        }
        var commands = _binding.ReadMember(ev, "eventCommands") as Array;
        sb.Append("{\"active\":true,\"type\":").Append(JsonText.Quote(ev.GetType().FullName ?? ev.GetType().Name));
        sb.Append(",\"id\":").Append(JsonText.Quote(_binding.ReadMember(ev, "id") as string));
        sb.Append(",\"festivalName\":").Append(JsonText.Quote(_binding.ReadMember(ev, "FestivalName") as string));
        sb.Append(",\"isFestival\":").Append(JsonText.Bool(_binding.ReadBool(ev, "isFestival")));
        sb.Append(",\"isWedding\":").Append(JsonText.Bool(_binding.ReadBool(ev, "isWedding")));
        sb.Append(",\"playerControlSequence\":").Append(JsonText.Bool(_binding.ReadBool(ev, "playerControlSequence")));
        sb.Append(",\"currentCommand\":").Append(_binding.ReadInt(ev, "CurrentCommand").ToString());
        sb.Append(",\"commandCount\":").Append(commands != null ? commands.Length.ToString() : "null");
        sb.Append('}');
    }

    private void AppendMenuDetailJson(StringBuilder sb, object? menu)
    {
        if (menu == null)
        {
            sb.Append("null");
            return;
        }
        var type = menu.GetType().FullName ?? menu.GetType().Name;
        if (_binding.DialogueBoxType == null || !_binding.DialogueBoxType.IsInstanceOfType(menu))
        {
            sb.Append("{\"type\":").Append(JsonText.Quote(type)).Append('}');
            return;
        }
        sb.Append("{\"type\":").Append(JsonText.Quote(type));
        sb.Append(",\"isQuestion\":").Append(JsonText.Bool(_binding.ReadBool(menu, "isQuestion")));
        sb.Append(",\"selectedResponse\":").Append(_binding.ReadInt(menu, "selectedResponse").ToString());
        sb.Append(",\"dialogueFinished\":").Append(JsonText.Bool(_binding.ReadBool(menu, "dialogueFinished")));
        var full = _binding.ReadMember(menu, "fullDialogue") as string;
        sb.Append(",\"fullDialogueLength\":").Append(full != null ? full.Length.ToString() : "null");
        sb.Append(",\"responses\":[");
        var responses = _binding.ReadMember(menu, "responses") as IEnumerable;
        if (responses != null)
        {
            var first = true;
            foreach (var response in responses)
            {
                if (response == null)
                {
                    continue;
                }
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                var key = _binding.ReadMember(response, "responseKey") as string;
                var text = _binding.ReadMember(response, "responseText") as string;
                sb.Append("{\"key\":").Append(JsonText.Quote(key)).Append(",\"text\":").Append(JsonText.Quote(text)).Append('}');
            }
        }
        sb.Append("]}");
    }

    // ------------------------------------------------------------------ read-only actions

    private ActionOutcome OnPing(Dictionary<string, object?> args, long tick)
    {
        var b = EnsureBound();
        return ActionOutcome.Success(
            "{\"pong\":true,\"bound\":" + JsonText.Bool(b) + ",\"coreReady\":" + JsonText.Bool(CoreReady) +
            ",\"schema\":" + Protocol.Schema.ToString() + ",\"protocol\":" + JsonText.Quote(Protocol.Name) + "}");
    }

    private ActionOutcome OnGetCapabilities(Dictionary<string, object?> args, long tick)
    {
        return ActionOutcome.Success(CapabilitiesJson());
    }

    private ActionOutcome OnGetState(Dictionary<string, object?> args, long tick)
    {
        return ActionOutcome.Success("{\"captured\":true}");
    }

    private ActionOutcome OnGetLocations(Dictionary<string, object?> args, long tick)
    {
        var locations = _binding.StaticPropValue(
            _binding.Game1Type!.GetProperty("locations", GameBinding.PublicStatic));
        var items = new StringBuilder(2048);
        items.Append('[');
        var count = 0;
        if (locations is IEnumerable enumerable)
        {
            var first = true;
            foreach (var loc in enumerable)
            {
                if (loc == null)
                {
                    continue;
                }
                if (count >= 250)
                {
                    break;
                }
                if (!ReadLocationName(loc, out var name))
                {
                    name = loc.GetType().Name;
                }
                if (!first) items.Append(',');
                first = false;
                items.Append("{\"name\":").Append(JsonText.Quote(name));
                items.Append(",\"type\":").Append(JsonText.Quote(loc.GetType().FullName ?? loc.GetType().Name));
                items.Append(",\"outdoors\":").Append(JsonText.Bool(_binding.ReadMember(loc, "IsOutdoors") is bool o && o));
                items.Append(",\"isFarm\":").Append(JsonText.Bool(_binding.ReadMember(loc, "IsFarm") is bool f && f));
                items.Append(",\"isGreenhouse\":").Append(JsonText.Bool(_binding.ReadMember(loc, "IsGreenhouse") is bool g && g));
                items.Append('}');
                count++;
            }
        }
        items.Append(']');
        return ActionOutcome.Success("{\"count\":" + count.ToString() + ",\"items\":" + items + "}");
    }

    private ActionOutcome OnGetNpcs(Dictionary<string, object?> args, long tick)
    {
        var reader = new ArgReader(args);
        var includeMonsters = false;
        if (reader.Has("includeMonsters") && !reader.TryGetBool("includeMonsters", out includeMonsters))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "includeMonsters must be a boolean");
        }
        object? location = null;
        if (reader.Has("location"))
        {
            if (!reader.TryGetString("location", out var locationName) || locationName.Length == 0 || locationName.Length > 128)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "location must be a non-empty string (max 128 chars)");
            }
            location = FindLocationByName(locationName);
            if (location == null)
            {
                return ActionOutcome.Failure(ErrorCodes.NotFound, "location not found: " + locationName);
            }
        }
        else
        {
            location = _binding.GetLocation();
        }
        if (location == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no current location");
        }
        ReadLocationName(location, out var foundName);
        var sb = new StringBuilder(2048);
        sb.Append("{\"location\":").Append(JsonText.Quote(foundName)).Append(",\"items\":[");
        var first = true;
        var count = 0;
        foreach (var character in _binding.EnumerateObjects(_binding.ReadMember(location, "characters")))
        {
            var isMonster = _binding.ReadBool(character, "IsMonster") ||
                            (_binding.MonsterType != null && _binding.MonsterType.IsInstanceOfType(character));
            if (isMonster && !includeMonsters)
            {
                continue;
            }
            if (count >= 200)
            {
                break;
            }
            if (!first) sb.Append(',');
            first = false;
            count++;
            sb.Append(BuildCharacterJson(character));
        }
        sb.Append("],\"count\":").Append(count.ToString()).Append('}');
        return ActionOutcome.Success(sb.ToString());
    }

    private object? FindLocationByName(string name)
    {
        var locations = _binding.StaticPropValue(
            _binding.Game1Type?.GetProperty("locations", GameBinding.PublicStatic));
        if (locations is IEnumerable enumerable)
        {
            foreach (var loc in enumerable)
            {
                if (loc == null)
                {
                    continue;
                }
                if (ReadLocationName(loc, out var ln) && string.Equals(ln, name, StringComparison.Ordinal))
                {
                    return loc;
                }
            }
        }
        if (_binding.GetLocationFromName != null)
        {
            try
            {
                return _binding.GetLocationFromName.Invoke(null, new object[] { name });
            }
            catch (Exception)
            {
                return null;
            }
        }
        return null;
    }

    private ActionOutcome OnGetFarm(Dictionary<string, object?> args, long tick)
    {
        var farm = _binding.GetFarm?.Invoke(null, null);
        if (farm == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "Game1.getFarm() returned null (no farm loaded)");
        }
        var sb = new StringBuilder(4096);
        ReadLocationName(farm, out var farmName);
        sb.Append("{\"farm\":").Append(JsonText.Quote(farmName));
        sb.Append(",\"greenhouseUnlocked\":").Append(JsonText.Bool(_binding.ReadBool(farm, "greenhouseUnlocked")));
        sb.Append(",\"buildings\":[");
        var first = true;
        var buildingCount = 0;
        foreach (var building in _binding.EnumerateObjects(_binding.ReadMember(farm, "buildings")))
        {
            if (building == null) continue;
            if (buildingCount >= 200) break;
            if (!first) sb.Append(',');
            first = false;
            buildingCount++;
            string? indoorsName = null;
            var indoors = _binding.ReadMember(building, "indoors");
            if (indoors != null && !ReferenceEquals(indoors, building))
            {
                ReadLocationName(indoors, out var n);
                indoorsName = string.IsNullOrEmpty(n) ? null : n;
            }
            sb.Append('{');
            sb.Append("\"type\":").Append(JsonText.Quote(_binding.ReadString(building, "buildingType")));
            sb.Append(",\"x\":").Append(IntOrNull(_binding.ReadInt(building, "tileX")));
            sb.Append(",\"y\":").Append(IntOrNull(_binding.ReadInt(building, "tileY")));
            sb.Append(",\"width\":").Append(IntOrNull(_binding.ReadInt(building, "tilesWide")));
            sb.Append(",\"height\":").Append(IntOrNull(_binding.ReadInt(building, "tilesHigh")));
            sb.Append(",\"daysOfConstructionLeft\":").Append(IntOrNull(_binding.ReadInt(building, "daysOfConstructionLeft")));
            sb.Append(",\"daysUntilUpgrade\":").Append(IntOrNull(_binding.ReadInt(building, "daysUntilUpgrade")));
            sb.Append(",\"upgradeName\":").Append(JsonText.Quote(_binding.ReadString(building, "upgradeName")));
            sb.Append(",\"isCabin\":").Append(JsonText.Bool(_binding.ReadBool(building, "isCabin")));
            sb.Append(",\"indoors\":").Append(JsonText.Quote(indoorsName));
            sb.Append(",\"ownerId\":").Append(JsonText.Quote(_binding.ReadMember(building, "owner")?.ToString()));
            sb.Append(",\"runtimeType\":").Append(JsonText.Quote(building.GetType().Name));
            sb.Append('}');
        }
        sb.Append("],\"buildingCount\":").Append(buildingCount.ToString());
        sb.Append(",\"animals\":[");
        first = true;
        var animalCount = 0;
        var seen = new List<object>();
        var locations = _binding.StaticPropValue(_binding.Game1Type?.GetProperty("locations", GameBinding.PublicStatic));
        if (locations is IEnumerable locEnum)
        {
            foreach (var loc in locEnum)
            {
                if (loc == null || animalCount >= 300) continue;
                ReadLocationName(loc, out var locName);
                AppendAnimalsFromLocation(sb, loc, locName, seen, ref animalCount, ref first);
            }
        }
        if (!seen.Contains(farm))
        {
            // Ensure the farm's own animals dictionary is included even if locations did not
            // contain the farm instance (defensive; usually it does).
            AppendAnimalsFromLocation(sb, farm, farmName, seen, ref animalCount, ref first);
        }
        sb.Append("],\"animalCount\":").Append(animalCount.ToString()).Append('}');
        return ActionOutcome.Success(sb.ToString());
    }

    private void AppendAnimalsFromLocation(StringBuilder sb, object location, string locationName,
        List<object> seenAnimals, ref int animalCount, ref bool first)
    {
        foreach (var pair in _binding.EnumeratePairs(_binding.ReadMember(location, "animals")))
        {
            if (animalCount >= 300) return;
            var animal = pair.Value;
            if (animal == null) continue;
            var duplicate = false;
            for (var i = 0; i < seenAnimals.Count; i++)
            {
                if (ReferenceEquals(seenAnimals[i], animal))
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate) continue;
            seenAnimals.Add(animal);
            if (!first) sb.Append(',');
            first = false;
            animalCount++;
            sb.Append('{');
            sb.Append("\"location\":").Append(JsonText.Quote(locationName));
            sb.Append(",\"name\":").Append(JsonText.Quote(_binding.ReadString(animal, "Name") ?? _binding.ReadString(animal, "displayName") ?? ""));
            sb.Append(",\"displayName\":").Append(JsonText.Quote(_binding.ReadString(animal, "displayName")));
            sb.Append(",\"type\":").Append(JsonText.Quote(_binding.ReadString(animal, "type")));
            sb.Append(",\"displayType\":").Append(JsonText.Quote(_binding.ReadString(animal, "displayType")));
            sb.Append(",\"age\":").Append(IntOrNull(_binding.ReadInt(animal, "age")));
            sb.Append(",\"health\":").Append(IntOrNull(_binding.ReadInt(animal, "health")));
            sb.Append(",\"happiness\":").Append(IntOrNull(_binding.ReadInt(animal, "happiness")));
            sb.Append(",\"fullness\":").Append(IntOrNull(_binding.ReadInt(animal, "fullness")));
            sb.Append(",\"friendship\":").Append(IntOrNull(_binding.ReadInt(animal, "friendshipTowardFarmer")));
            sb.Append(",\"buildingType\":").Append(JsonText.Quote(_binding.ReadString(animal, "buildingTypeILiveIn")));
            var tile = _binding.ReadMember(animal, "TilePoint");
            if (_binding.TryReadPoint(tile, out var tx, out var ty))
            {
                sb.Append(",\"tileX\":").Append(tx.ToString()).Append(",\"tileY\":").Append(ty.ToString());
            }
            else
            {
                sb.Append(",\"tileX\":null,\"tileY\":null");
            }
            sb.Append('}');
        }
    }

    private ActionOutcome OnGetTile(Dictionary<string, object?> args, long tick)
    {
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("x", out var xRaw) || xRaw < 0 || xRaw > 4095 ||
            !reader.TryGetLong("y", out var yRaw) || yRaw < 0 || yRaw > 4095)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "get_tile requires integer args x and y in [0, 4095]");
        }
        var location = _binding.GetLocation();
        if (location == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no current location");
        }
        var tx = (int)xRaw;
        var ty = (int)yRaw;
        var hasSize = TryGetMapSize(location, out var mapWidth, out var mapHeight);
        var inBounds = !hasSize || (tx < mapWidth && ty < mapHeight);
        var passable = false;
        var water = false;
        if (inBounds)
        {
            if (_binding.LocationIsTilePassable != null && _binding.Vector2Type != null)
            {
                try
                {
                    var vec = _binding.CreateVector2(tx, ty);
                    if (vec != null)
                    {
                        passable = _binding.LocationIsTilePassable.Invoke(location, new[] { vec }) is bool pb && pb;
                    }
                }
                catch (Exception)
                {
                    passable = false;
                }
            }
            if (_binding.LocationIsWaterTile != null)
            {
                try
                {
                    water = _binding.LocationIsWaterTile.Invoke(location, new object[] { tx, ty }) is bool wb && wb;
                }
                catch (Exception)
                {
                    water = false;
                }
            }
        }
        object? tileObject = null;
        if (inBounds && _binding.LocationGetObjectAt != null)
        {
            try
            {
                tileObject = _binding.LocationGetObjectAt.Invoke(location, new object[] { tx, ty, false });
            }
            catch (Exception)
            {
                tileObject = null;
            }
        }
        var sb = new StringBuilder(1024);
        sb.Append("{\"x\":").Append(tx.ToString()).Append(",\"y\":").Append(ty.ToString());
        sb.Append(",\"inBounds\":").Append(JsonText.Bool(inBounds));
        sb.Append(",\"mapWidth\":").Append(IntOrNull(hasSize ? mapWidth : -1));
        sb.Append(",\"mapHeight\":").Append(IntOrNull(hasSize ? mapHeight : -1));
        sb.Append(",\"passable\":").Append(inBounds ? JsonText.Bool(passable) : "null");
        sb.Append(",\"water\":").Append(inBounds ? JsonText.Bool(water) : "null");
        sb.Append(",\"object\":").Append(inBounds ? BuildObjectJson(tileObject) : "null");
        sb.Append(",\"terrainFeature\":");
        if (inBounds)
        {
            var feature = FindTerrainFeature(location, tx, ty);
            sb.Append(feature != null ? BuildTerrainFeatureJson(feature) : "null");
        }
        else
        {
            sb.Append("null");
        }
        sb.Append(",\"characters\":[");
        var first = true;
        if (inBounds)
        {
            foreach (var character in _binding.EnumerateObjects(_binding.ReadMember(location, "characters")))
            {
                var tile = _binding.ReadMember(character, "TilePoint");
                if (!_binding.TryReadPoint(tile, out var cx, out var cy) || cx != tx || cy != ty)
                {
                    continue;
                }
                if (!first) sb.Append(',');
                first = false;
                sb.Append(BuildCharacterJson(character));
            }
        }
        sb.Append("]}");
        return ActionOutcome.Success(sb.ToString());
    }

    private ActionOutcome OnGetObjects(Dictionary<string, object?> args, long tick)
    {
        var reader = new ArgReader(args);
        var player = _binding.GetPlayer();
        var location = _binding.GetLocation();
        if (location == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no current location");
        }
        int centerX;
        int centerY;
        if (reader.Has("x") || reader.Has("y"))
        {
            if (!reader.TryGetLong("x", out var xr) || xr < 0 || xr > 4095 ||
                !reader.TryGetLong("y", out var yr) || yr < 0 || yr > 4095)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must both be integers in [0, 4095]");
            }
            centerX = (int)xr;
            centerY = (int)yr;
        }
        else if (player != null && TryPlayerTile(player, out centerX, out centerY))
        {
            // Centered on the player.
        }
        else
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no player tile; pass x and y");
        }
        var radius = 8;
        if (reader.Has("radius"))
        {
            if (!reader.TryGetLong("radius", out var radiusRaw) || radiusRaw < 0 || radiusRaw > 32)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "radius must be an integer in [0, 32]");
            }
            radius = (int)radiusRaw;
        }
        var limit = 40;
        if (reader.Has("limit"))
        {
            if (!reader.TryGetLong("limit", out var limitRaw) || limitRaw < 1 || limitRaw > 100)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "limit must be an integer in [1, 100]");
            }
            limit = (int)limitRaw;
        }
        var includeTerrain = false;
        if (reader.Has("terrain") && !reader.TryGetBool("terrain", out includeTerrain))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "terrain must be a boolean");
        }

        var found = new List<ObjectAt>();
        var matched = 0;
        var radiusSq = radius * radius;
        foreach (var pair in _binding.EnumeratePairs(_binding.ReadMember(location, "Objects")))
        {
            if (!_binding.TryReadVector2(GameBinding.Unwrap(pair.Key), out var px, out var py))
            {
                continue;
            }
            var ox = (int)px;
            var oy = (int)py;
            var dx = ox - centerX;
            var dy = oy - centerY;
            var distSq = dx * dx + dy * dy;
            if (distSq > radiusSq)
            {
                continue;
            }
            var obj = GameBinding.Unwrap(pair.Value);
            if (obj == null)
            {
                continue;
            }
            matched++;
            InsertSorted(found, new ObjectAt { X = ox, Y = oy, DistSq = distSq, Obj = obj }, limit);
        }
        var sb = new StringBuilder(2048);
        sb.Append("{\"centerX\":").Append(centerX.ToString()).Append(",\"centerY\":").Append(centerY.ToString());
        sb.Append(",\"radius\":").Append(radius.ToString()).Append(",\"matchedObjects\":").Append(matched.ToString());
        sb.Append(",\"objects\":[");
        for (var i = 0; i < found.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"x\":").Append(found[i].X.ToString()).Append(",\"y\":").Append(found[i].Y.ToString());
            sb.Append(",\"distanceSq\":").Append(found[i].DistSq.ToString());
            sb.Append(",\"object\":").Append(BuildObjectJson(found[i].Obj)).Append('}');
        }
        sb.Append(']');
        if (includeTerrain)
        {
            var features = new List<ObjectAt>();
            var matchedFeatures = 0;
            foreach (var pair in _binding.EnumeratePairs(_binding.ReadMember(location, "terrainFeatures")))
            {
                if (!_binding.TryReadVector2(GameBinding.Unwrap(pair.Key), out var fx, out var fy))
                {
                    continue;
                }
                var ox = (int)fx;
                var oy = (int)fy;
                var dx = ox - centerX;
                var dy = oy - centerY;
                var distSq = dx * dx + dy * dy;
                if (distSq > radiusSq) continue;
                var feature = GameBinding.Unwrap(pair.Value);
                if (feature == null) continue;
                matchedFeatures++;
                InsertSorted(features, new ObjectAt { X = ox, Y = oy, DistSq = distSq, Obj = feature }, limit);
            }
            sb.Append(",\"matchedTerrainFeatures\":").Append(matchedFeatures.ToString());
            sb.Append(",\"terrainFeatures\":[");
            for (var i = 0; i < features.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"x\":").Append(features[i].X.ToString()).Append(",\"y\":").Append(features[i].Y.ToString());
                sb.Append(",\"distanceSq\":").Append(features[i].DistSq.ToString());
                sb.Append(",\"terrainFeature\":").Append(BuildTerrainFeatureJson(features[i].Obj)).Append('}');
            }
            sb.Append(']');
        }
        sb.Append('}');
        return ActionOutcome.Success(sb.ToString());
    }

    private sealed class ObjectAt
    {
        internal int X;
        internal int Y;
        internal int DistSq;
        internal object Obj = null!;
    }

    private static void InsertSorted(List<ObjectAt> list, ObjectAt item, int limit)
    {
        var index = list.Count;
        for (var i = 0; i < list.Count; i++)
        {
            if (item.DistSq < list[i].DistSq)
            {
                index = i;
                break;
            }
        }
        list.Insert(index, item);
        if (list.Count > limit)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    internal object? FindTerrainFeature(object location, int x, int y)
    {
        foreach (var pair in _binding.EnumeratePairs(_binding.ReadMember(location, "terrainFeatures")))
        {
            if (!_binding.TryReadVector2(GameBinding.Unwrap(pair.Key), out var fx, out var fy))
            {
                continue;
            }
            if ((int)fx == x && (int)fy == y)
            {
                return GameBinding.Unwrap(pair.Value);
            }
        }
        return null;
    }

    internal string BuildObjectJson(object? obj)
    {
        if (obj == null)
        {
            return "null";
        }
        var b = _binding;
        var sb = new StringBuilder(320);
        sb.Append("{\"itemId\":").Append(JsonText.Quote(b.ReadMember(obj, "ItemId") as string));
        sb.Append(",\"qualifiedItemId\":").Append(JsonText.Quote(b.ReadMember(obj, "QualifiedItemId") as string));
        sb.Append(",\"name\":").Append(JsonText.Quote(b.ReadMember(obj, "Name") as string));
        sb.Append(",\"displayName\":").Append(JsonText.Quote(b.ReadMember(obj, "DisplayName") as string));
        sb.Append(",\"stack\":").Append(b.ReadInt(obj, "Stack").ToString());
        sb.Append(",\"quality\":").Append(b.ReadInt(obj, "Quality").ToString());
        sb.Append(",\"category\":").Append(b.ReadInt(obj, "Category").ToString());
        sb.Append(",\"type\":").Append(JsonText.Quote(b.ReadMember(obj, "Type") as string));
        sb.Append(",\"bigCraftable\":").Append(JsonText.Bool(b.ReadBool(obj, "bigCraftable")));
        sb.Append(",\"readyForHarvest\":").Append(JsonText.Bool(b.ReadBool(obj, "readyForHarvest")));
        sb.Append(",\"minutesUntilReady\":").Append(b.ReadInt(obj, "minutesUntilReady").ToString());
        sb.Append(",\"canBeGrabbed\":").Append(JsonText.Bool(b.ReadBool(obj, "CanBeGrabbed")));
        sb.Append(",\"isSpawnedObject\":").Append(JsonText.Bool(b.ReadBool(obj, "IsSpawnedObject")));
        var held = b.ReadMember(obj, "heldObject");
        if (held != null)
        {
            sb.Append(",\"heldObject\":{\"itemId\":").Append(JsonText.Quote(b.ReadMember(held, "ItemId") as string));
            sb.Append(",\"qualifiedItemId\":").Append(JsonText.Quote(b.ReadMember(held, "QualifiedItemId") as string));
            sb.Append(",\"displayName\":").Append(JsonText.Quote(b.ReadMember(held, "DisplayName") as string));
            sb.Append(",\"stack\":").Append(b.ReadInt(held, "Stack").ToString());
            sb.Append(",\"quality\":").Append(b.ReadInt(held, "Quality").ToString()).Append('}');
        }
        else
        {
            sb.Append(",\"heldObject\":null");
        }
        sb.Append(",\"runtimeType\":").Append(JsonText.Quote(obj.GetType().Name)).Append('}');
        return sb.ToString();
    }

    internal string BuildCropJson(object crop)
    {
        var b = _binding;
        var sb = new StringBuilder(192);
        sb.Append("{\"readyToHarvest\":").Append(JsonText.Bool(b.ReadBool(crop, "ReadyToHarvest")));
        sb.Append(",\"fullyGrown\":").Append(JsonText.Bool(b.ReadBool(crop, "fullyGrown")));
        sb.Append(",\"dead\":").Append(JsonText.Bool(b.ReadBool(crop, "dead")));
        sb.Append(",\"currentPhase\":").Append(IntOrNull(b.ReadInt(crop, "currentPhase")));
        sb.Append(",\"phaseToShow\":").Append(IntOrNull(b.ReadInt(crop, "phaseToShow")));
        sb.Append(",\"dayOfCurrentPhase\":").Append(IntOrNull(b.ReadInt(crop, "dayOfCurrentPhase")));
        sb.Append(",\"forageCrop\":").Append(JsonText.Bool(b.ReadBool(crop, "forageCrop")));
        sb.Append(",\"harvestId\":").Append(JsonText.Quote(b.ReadMember(crop, "indexOfHarvest") as string));
        sb.Append('}');
        return sb.ToString();
    }

    internal string BuildTerrainFeatureJson(object? feature)
    {
        if (feature == null)
        {
            return "null";
        }
        var b = _binding;
        var typeName = feature.GetType().FullName ?? feature.GetType().Name;
        if (b.HoeDirtType != null && b.HoeDirtType.IsInstanceOfType(feature))
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"kind\":\"HoeDirt\",\"watered\":");
            var watered = false;
            if (b.HoeDirtIsWatered != null)
            {
                try { watered = b.HoeDirtIsWatered.Invoke(feature, null) is bool wb && wb; }
                catch (Exception) { watered = false; }
            }
            sb.Append(JsonText.Bool(watered));
            sb.Append(",\"state\":").Append(IntOrNull(b.ReadInt(feature, "state")));
            sb.Append(",\"fertilizer\":").Append(JsonText.Quote(b.ReadString(feature, "fertilizer")));
            sb.Append(",\"crop\":");
            var crop = b.ReadMember(feature, "crop");
            sb.Append(crop != null ? BuildCropJson(crop) : "null");
            sb.Append('}');
            return sb.ToString();
        }
        var generic = new StringBuilder(192);
        generic.Append("{\"kind\":").Append(JsonText.Quote(feature.GetType().Name));
        generic.Append(",\"type\":").Append(JsonText.Quote(typeName));
        var growthStage = b.ReadMember(feature, "growthStage");
        if (growthStage != null)
        {
            generic.Append(",\"growthStage\":").Append(IntOrNull(GameBinding.ToInt(growthStage)));
        }
        var treeType = b.ReadMember(feature, "treeType");
        if (treeType != null)
        {
            generic.Append(",\"treeType\":").Append(JsonText.Quote(treeType as string));
        }
        var health = b.ReadMember(feature, "health");
        if (health != null)
        {
            generic.Append(",\"health\":").Append(JsonText.FormatNumber(GameBinding.ToDouble(health)));
        }
        var stump = b.ReadMember(feature, "stump");
        if (stump != null)
        {
            generic.Append(",\"stump\":").Append(JsonText.Bool(GameBinding.ToBool(stump)));
        }
        generic.Append('}');
        return generic.ToString();
    }
}
