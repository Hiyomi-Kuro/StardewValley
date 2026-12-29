using System.Collections.Generic;
using System.Text;

namespace MuMu.Automation;

/// <summary>
/// Reflection-based facade over the running Stardew Valley process. Every member is resolved
/// against the live game types through <see cref="GameBinding"/>; state reads and action
/// execution happen on the game loop thread (IModEvents.OnTick handler).
/// </summary>
internal sealed partial class GameBridge
{
    internal delegate ActionOutcome ActionHandler(Dictionary<string, object?> args, long tick);

    private readonly GameBinding _binding = new GameBinding();
    private readonly List<ActionRegistration> _registrations = new List<ActionRegistration>();
    private readonly Dictionary<string, ActionRegistration> _byName =
        new Dictionary<string, ActionRegistration>(StringComparer.Ordinal);
    private long _snapshotVersion;

    internal GameBridge()
    {
        RegisterActions();
    }

    internal GameBinding Binding => _binding;

    internal bool EnsureBound()
    {
        return _binding.EnsureBound();
    }

    internal bool CoreReady => _binding.CoreReady;

    internal int SupportedActionCount
    {
        get
        {
            var n = 0;
            for (var i = 0; i < _registrations.Count; i++)
            {
                if (_registrations[i].Descriptor.Supported)
                {
                    n++;
                }
            }
            return n;
        }
    }

    internal int UnsupportedActionCount => _registrations.Count - SupportedActionCount;

    internal string MissingText()
    {
        if (_binding.Missing.Count == 0)
        {
            return "";
        }
        var sb = new StringBuilder();
        for (var i = 0; i < _binding.Missing.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }
            sb.Append(_binding.Missing[i]);
        }
        return sb.ToString();
    }

    private void Register(string name, string category, string summary, string[] allowedArgs,
        ActionHandler handler)
    {
        var descriptor = new ActionDescriptor
        {
            Name = name,
            Category = category,
            Summary = summary,
            AllowedArgs = allowedArgs ?? Array.Empty<string>(),
            Supported = true,
        };
        Add(new ActionRegistration { Descriptor = descriptor, Handler = handler });
    }

    private void RegisterUnsupported(string name, string category, string summary, string[] allowedArgs,
        string reason)
    {
        var descriptor = new ActionDescriptor
        {
            Name = name,
            Category = category,
            Summary = summary,
            AllowedArgs = allowedArgs ?? Array.Empty<string>(),
            Supported = false,
            UnsupportedReason = reason,
        };
        Add(new ActionRegistration { Descriptor = descriptor, Handler = null });
    }

    private void Add(ActionRegistration registration)
    {
        _registrations.Add(registration);
        _byName[registration.Descriptor.Name] = registration;
    }

    private void RegisterActions()
    {
        // Read-only / protocol actions. These never mutate game state.
        Register("ping", "control", "Check that the in-game bridge answers on the game loop thread.",
            Array.Empty<string>(), OnPing);
        Register("get_capabilities", "control", "Return the supported/unsupported capability catalogue.",
            Array.Empty<string>(), OnGetCapabilities);
        Register("get_state", "state", "Capture a fresh full base state snapshot (returned inline as result.state).",
            Array.Empty<string>(), OnGetState);
        Register("get_locations", "state", "List loaded game locations (name, type, flags).",
            Array.Empty<string>(), OnGetLocations);
        Register("get_npcs", "state", "List characters in the current or a named location, with friendship data.",
            new[] { "location", "includeMonsters" }, OnGetNpcs);
        Register("get_farm", "state", "List farm buildings and all farm animals with their real state.",
            Array.Empty<string>(), OnGetFarm);
        Register("get_tile", "state", "Inspect one tile: bounds, passability, water, object, terrain feature and characters.",
            new[] { "x", "y" }, OnGetTile);
        Register("get_objects", "state", "List objects (and optionally terrain features) near a tile.",
            new[] { "x", "y", "radius", "limit", "terrain" }, OnGetObjects);

        // Existing core controls (kept argument-compatible with version 1).
        Register("pause_time", "time", "Pause the in-game clock (Game1.isTimePaused = true).",
            Array.Empty<string>(), OnPauseTime);
        Register("resume_time", "time", "Resume the in-game clock (Game1.isTimePaused = false).",
            Array.Empty<string>(), OnResumeTime);
        Register("set_time", "time", "Set the clock (multiple of 10 in [600,2600]) like the built-in debug command.",
            new[] { "time" }, OnSetTime);
        Register("set_money", "player", "Set Farmer.Money to amount in [0, 2147483647].",
            new[] { "amount" }, OnSetMoney);
        Register("add_money", "player", "Add delta to Farmer.Money, clamped to [0, 2147483647].",
            new[] { "delta" }, OnAddMoney);
        Register("set_stamina", "player", "Set Farmer.Stamina (non-negative, clamped to MaxStamina).",
            new[] { "value" }, OnSetStamina);
        Register("warp", "scene", "Warp the farmer with Game1.warpFarmer(location,x,y,false,true).",
            new[] { "location", "x", "y" }, OnWarp);
        Register("close_menu", "menu", "Close the active menu (DialogueBox.closeDialogue or Game1.exitActiveMenu).",
            Array.Empty<string>(), OnCloseMenu);
        Register("load_save", "save", "Load a save by folder name through SaveGame.Load(name,false,false) from the title screen.",
            new[] { "save" }, OnLoadSave);
        Register("exit_to_title", "save", "Return to the title screen through Game1.ExitToTitle(null).",
            Array.Empty<string>(), OnExitToTitle);

        // Inventory and equipment management.
        Register("select_slot", "inventory", "Select a toolbar slot 0..11 as active item (Farmer.CurrentToolIndex).",
            new[] { "slot" }, OnSelectSlot);
        Register("swap_slots", "inventory", "Swap two inventory slots 0..35 by index.",
            new[] { "from", "to" }, OnSwapSlots);
        Register("consume", "inventory", "Eat a food/drink item from the inventory through Farmer.eatObject.",
            new[] { "slot", "item", "timeout_ticks" }, OnConsume);

        // World interaction / tools / farming.
        Register("use_tool", "world", "Use a bound ground tool (Hoe/Hoe, Pickaxe, Axe, WateringCan) on an adjacent tile via its DoFunction.",
            new[] { "slot", "tool", "x", "y" }, OnUseTool);
        Register("plant", "farming", "Plant a seed (toolbar slot 0..11) on an adjacent tilled tile via Utility.tryToPlaceItem.",
            new[] { "slot", "x", "y" }, OnPlant);
        Register("harvest", "farming", "Harvest a mature crop on an adjacent/same tile through HoeDirt.performUseAction.",
            new[] { "x", "y" }, OnHarvest);
        Register("interact", "world", "Run the game's action check (tryToCheckAt) on one tile: pickup, forage, machines, doors, NPCs.",
            new[] { "x", "y" }, OnInteract);
        Register("talk", "npc", "Talk to / gift a nearby NPC through NPC.checkAction.",
            new[] { "npc" }, OnTalk);
        Register("answer_dialogue", "dialogue", "Choose a response in the active DialogueBox question (GameLocation.answerDialogue).",
            new[] { "index", "key" }, OnAnswerDialogue);
        Register("advance_dialogue", "dialogue", "Advance the active dialogue through Game1.pressActionButton with neutral input states.",
            Array.Empty<string>(), OnAdvanceDialogue);

        // Path movement (completes asynchronously on subsequent Tick dispatches).
        Register("walk_to", "movement", "Pathfind and walk the farmer to a tile using PathFindController; completes when arrived or failed.",
            new[] { "x", "y", "max_tiles", "timeout_ticks" }, OnWalkTo);

        // Explicitly not implemented. Registered so agents receive a stable UNSUPPORTED answer
        // and capabilities.json documents the boundary instead of pretending these work.
        RegisterUnsupported("fish", "gameplay", "Cast, hook and finish the fishing minigame.", new[] { "slot", "x", "y" },
            "Fishing cast/hook/minigame needs timing-sensitive input-loop automation; no reliable API-only implementation was verified for 1.6.15.0.");
        RegisterUnsupported("attack", "gameplay", "Targeted melee attack against a monster.", new[] { "target" },
            "Melee swings are animation/mouse-gated (didPlayerJustLeftClick) and combat targeting is not a deterministic API; use_tool intentionally excludes weapons.");
        RegisterUnsupported("sleep", "time", "Sleep in a bed and advance to the next day.", Array.Empty<string>(),
            "Game1.NewDay needs bed/event/fade context; calling it directly can hang in a non-equivalent path or write a save. Not implemented.");
        RegisterUnsupported("new_game", "save", "Create a new save/character/farm.", Array.Empty<string>(),
            "Character creation/farm initialization is a UI state machine and was previously observed to get stuck in Saving on this build; not implemented.");
        RegisterUnsupported("save_game", "save", "Write the current game to disk.", Array.Empty<string>(),
            "Saving writes the player's save folder and needs its own backup/verification protocol; only load_save/exit_to_title are exposed.");
        RegisterUnsupported("craft", "gameplay", "Craft an item from the crafting menu.", new[] { "item" },
            "Crafting UI state machine (CraftingMenu) is not implemented.");
        RegisterUnsupported("shop", "gameplay", "Buy/sell via a shop menu.", new[] { "item", "count" },
            "ShopMenu purchase flow is not implemented.");
        RegisterUnsupported("place_object", "world", "Place a non-seed object or furniture from the inventory.", new[] { "slot", "x", "y" },
            "Only seed placement on tilled soil (plant) is implemented; general object/furniture placement is mouse/tap-state dependent.");
        RegisterUnsupported("equip_item", "inventory", "Equip/unequip armor, rings, hats or boots.", new[] { "slot" },
            "Equipment mutation flows through player menus and was not verified; equipment is read-only in player.equipment.");
    }

    internal string CapabilitiesJson()
    {
        var supported = 0;
        var unsupported = 0;
        for (var i = 0; i < _registrations.Count; i++)
        {
            if (_registrations[i].Descriptor.Supported)
            {
                supported++;
            }
            else
            {
                unsupported++;
            }
        }
        var sb = new StringBuilder(4096);
        sb.Append("{\"schema\":").Append(Protocol.Schema.ToString());
        sb.Append(",\"protocol\":").Append(JsonText.Quote(Protocol.Name));
        sb.Append(",\"mod\":\"MuMu.Automation\"");
        sb.Append(",\"modVersion\":").Append(JsonText.Quote(Protocol.ModVersion));
        sb.Append(",\"gameVersion\":\"1.6.15.0\"");
        sb.Append(",\"supportedCount\":").Append(supported.ToString());
        sb.Append(",\"unsupportedCount\":").Append(unsupported.ToString());
        sb.Append(",\"actions\":[");
        var first = true;
        for (var i = 0; i < _registrations.Count; i++)
        {
            var d = _registrations[i].Descriptor;
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append("{\"name\":").Append(JsonText.Quote(d.Name));
            sb.Append(",\"category\":").Append(JsonText.Quote(d.Category));
            sb.Append(",\"summary\":").Append(JsonText.Quote(d.Summary));
            sb.Append(",\"supported\":").Append(JsonText.Bool(d.Supported));
            sb.Append(",\"args\":[");
            for (var a = 0; a < d.AllowedArgs.Length; a++)
            {
                if (a > 0)
                {
                    sb.Append(',');
                }
                sb.Append(JsonText.Quote(d.AllowedArgs[a]));
            }
            sb.Append(']');
            if (!d.Supported)
            {
                sb.Append(",\"reason\":").Append(JsonText.Quote(d.UnsupportedReason));
            }
            sb.Append('}');
        }
        sb.Append("],\"unsupported\":{");
        first = true;
        for (var i = 0; i < _registrations.Count; i++)
        {
            var d = _registrations[i].Descriptor;
            if (d.Supported)
            {
                continue;
            }
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append(JsonText.Quote(d.Name)).Append(':').Append(JsonText.Quote(d.UnsupportedReason));
        }
        sb.Append("}}");
        return sb.ToString();
    }

    private string SupportedNamesJson()
    {
        var sb = new StringBuilder(512);
        sb.Append('[');
        var first = true;
        for (var i = 0; i < _registrations.Count; i++)
        {
            var d = _registrations[i].Descriptor;
            if (!d.Supported)
            {
                continue;
            }
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append(JsonText.Quote(d.Name));
        }
        sb.Append(']');
        return sb.ToString();
    }

    private string UnsupportedNamesJson()
    {
        var sb = new StringBuilder(256);
        sb.Append('[');
        var first = true;
        for (var i = 0; i < _registrations.Count; i++)
        {
            var d = _registrations[i].Descriptor;
            if (d.Supported)
            {
                continue;
            }
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append(JsonText.Quote(d.Name));
        }
        sb.Append(']');
        return sb.ToString();
    }

    internal ActionOutcome Execute(string action, Dictionary<string, object?> args, long tick)
    {
        if (!_binding.EnsureBound())
        {
            return ActionOutcome.Failure(ErrorCodes.GameNotReady,
                "StardewValley.Game1 assembly/type is not available in this process");
        }
        if (!_byName.TryGetValue(action, out var registration))
        {
            return ActionOutcome.Failure(ErrorCodes.UnknownAction, "unsupported action: " + action);
        }
        var descriptor = registration.Descriptor;
        if (!descriptor.Supported || registration.Handler == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported,
                "action '" + action + "' is UNSUPPORTED: " + descriptor.UnsupportedReason);
        }
        if (args.Count > 0)
        {
            foreach (var key in args.Keys)
            {
                var allowed = false;
                for (var i = 0; i < descriptor.AllowedArgs.Length; i++)
                {
                    if (string.Equals(descriptor.AllowedArgs[i], key, StringComparison.Ordinal))
                    {
                        allowed = true;
                        break;
                    }
                }
                if (!allowed)
                {
                    return ActionOutcome.Failure(ErrorCodes.BadArgument, "unknown argument: " + key);
                }
            }
        }
        var needsCore = action != "ping" && action != "get_capabilities";
        if (needsCore && !_binding.CoreReady)
        {
            return ActionOutcome.Failure(ErrorCodes.BridgeIncomplete,
                "required game members not found: " + MissingText());
        }
        try
        {
            return registration.Handler(args, tick);
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, DescribeException(ex));
        }
    }

    internal static string DescribeException(Exception ex)
    {
        var inner = ex.InnerException ?? ex;
        var message = inner.Message ?? "";
        if (message.Length > 160)
        {
            message = message.Substring(0, 160);
        }
        return inner.GetType().Name + ": " + message;
    }

    // ------------------------------------------------------------------ shared preconditions

    private ActionOutcome? RequireInWorld(out object? player, out object? location)
    {
        player = null;
        location = null;
        if (!_binding.EnsureBound())
        {
            return ActionOutcome.Failure(ErrorCodes.GameNotReady,
                "StardewValley.Game1 assembly/type is not available in this process");
        }
        var mode = _binding.ReadGameMode();
        var hasLoaded = _binding.ReadStaticBool(_binding.HasLoadedGame);
        player = _binding.StaticPropValue(_binding.Player);
        location = _binding.StaticPropValue(_binding.CurrentLocation);
        if (mode != 3 || !hasLoaded || player == null || location == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "action requires the loaded world (mode=" + mode.ToString() +
                ", hasLoadedGame=" + JsonText.Bool(hasLoaded) +
                ", playerPresent=" + JsonText.Bool(player != null) +
                ", locationPresent=" + JsonText.Bool(location != null) + ")");
        }
        return null;
    }

    private bool TryPlayerTile(object player, out int tileX, out int tileY)
    {
        tileX = -1;
        tileY = -1;
        if (_binding.FarmerTilePoint == null)
        {
            return false;
        }
        try
        {
            var tile = _binding.FarmerTilePoint.GetValue(player);
            return _binding.TryReadPoint(tile, out tileX, out tileY);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool ReadLocationName(object? location, out string name)
    {
        name = "";
        if (location == null)
        {
            return false;
        }
        var value = _binding.ReadMember(location, "NameOrUniqueName") as string;
        if (string.IsNullOrEmpty(value))
        {
            value = _binding.ReadMember(location, "Name") as string;
        }
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }
        name = value!;
        return true;
    }

    internal static string? NullableStringJson(string? value)
    {
        return value == null ? "null" : JsonText.Quote(value);
    }

    internal static string IntOrNull(int value)
    {
        return value < 0 ? "null" : value.ToString();
    }
}
