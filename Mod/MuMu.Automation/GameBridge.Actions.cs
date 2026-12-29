using System.Collections;
using System.Collections.Generic;
using System.Text;

namespace MuMu.Automation;

internal sealed partial class GameBridge
{
    // ------------------------------------------------------------------ time / player core

    private ActionOutcome OnPauseTime(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var previous = _binding.ReadStaticBool(_binding.IsTimePaused);
        _binding.WriteStaticField(_binding.IsTimePaused, true);
        return ActionOutcome.Success("{\"previous\":" + JsonText.Bool(previous) + ",\"now\":true}");
    }

    private ActionOutcome OnResumeTime(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var previous = _binding.ReadStaticBool(_binding.IsTimePaused);
        _binding.WriteStaticField(_binding.IsTimePaused, false);
        return ActionOutcome.Success("{\"previous\":" + JsonText.Bool(previous) + ",\"now\":false}");
    }

    private ActionOutcome OnSetTime(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("time", out var requested) || requested < 600 || requested > 2600 || requested % 10 != 0)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "time must be a multiple of 10 in [600, 2600]");
        }
        var previous = _binding.ReadStaticInt(_binding.TimeOfDay);
        _binding.WriteStaticField(_binding.TimeOfDay, (int)requested);
        var lightReset = false;
        if (_binding.OutdoorLight != null)
        {
            try
            {
                var white = _binding.OutdoorLight.FieldType.GetProperty("White", GameBinding.PublicStatic);
                if (white != null)
                {
                    var value = white.GetValue(null);
                    _binding.OutdoorLight.SetValue(null, value);
                    lightReset = true;
                }
            }
            catch (Exception)
            {
                lightReset = false;
            }
        }
        var now = _binding.ReadStaticInt(_binding.TimeOfDay);
        if (now != requested)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                "time readback mismatch after set_time",
                "{\"expected\":" + requested.ToString() + ",\"now\":" + IntOrNull(now) + "}");
        }
        return ActionOutcome.Success("{\"previous\":" + IntOrNull(previous) + ",\"now\":" + now.ToString() +
                                     ",\"lightReset\":" + JsonText.Bool(lightReset) + "}");
    }

    private ActionOutcome OnSetMoney(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("amount", out var amount) || amount < 0 || amount > int.MaxValue)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "amount must be an integer in [0, 2147483647]");
        }
        if (_binding.FarmerMoney == null || !_binding.FarmerMoney.CanRead || !_binding.FarmerMoney.CanWrite)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.Money property not found");
        }
        var previous = GameBinding.ToInt(_binding.FarmerMoney.GetValue(player), -1);
        _binding.FarmerMoney.SetValue(player, (int)amount, null);
        var now = GameBinding.ToInt(_binding.FarmerMoney.GetValue(player), -1);
        if (previous < 0 || now != amount)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "Farmer.Money readback mismatch",
                "{\"previous\":" + IntOrNull(previous) + ",\"expected\":" + amount.ToString() + ",\"now\":" + IntOrNull(now) + "}");
        }
        return ActionOutcome.Success("{\"previous\":" + previous.ToString() + ",\"now\":" + now.ToString() + "}");
    }

    private ActionOutcome OnAddMoney(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("delta", out var delta) || delta < -int.MaxValue || delta > int.MaxValue)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "delta must be an integer in [-2147483647, 2147483647]");
        }
        if (_binding.FarmerMoney == null || !_binding.FarmerMoney.CanRead || !_binding.FarmerMoney.CanWrite)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.Money property not found");
        }
        var previous = GameBinding.ToInt(_binding.FarmerMoney.GetValue(player), -1);
        if (previous < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "could not read Farmer.Money");
        }
        var computed = previous + delta;
        if (computed < 0) computed = 0;
        if (computed > int.MaxValue) computed = int.MaxValue;
        _binding.FarmerMoney.SetValue(player, (int)computed, null);
        var now = GameBinding.ToInt(_binding.FarmerMoney.GetValue(player), -1);
        if (now != computed)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "Farmer.Money readback mismatch",
                "{\"previous\":" + previous.ToString() + ",\"expected\":" + computed.ToString() + ",\"now\":" + IntOrNull(now) + "}");
        }
        return ActionOutcome.Success("{\"previous\":" + previous.ToString() + ",\"delta\":" + delta.ToString() +
                                     ",\"now\":" + now.ToString() + "}");
    }

    private ActionOutcome OnSetStamina(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetDouble("value", out var requested) || double.IsNaN(requested) || double.IsInfinity(requested) || requested < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "value must be a non-negative finite number");
        }
        if (_binding.FarmerStamina == null || !_binding.FarmerStamina.CanRead || !_binding.FarmerStamina.CanWrite)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.Stamina property not found");
        }
        var previous = GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player));
        var maxStamina = _binding.FarmerMaxStamina != null
            ? GameBinding.ToInt(_binding.FarmerMaxStamina.GetValue(player), -1)
            : -1;
        if (maxStamina > 0 && requested > maxStamina)
        {
            requested = maxStamina;
        }
        _binding.FarmerStamina.SetValue(player, (float)requested, null);
        var now = GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player));
        if (Math.Abs(now - requested) > 0.01)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "Farmer.Stamina readback mismatch",
                "{\"previous\":" + JsonText.FormatNumber(previous) + ",\"expected\":" + JsonText.FormatNumber(requested) +
                ",\"now\":" + JsonText.FormatNumber(now) + "}");
        }
        return ActionOutcome.Success("{\"previous\":" + JsonText.FormatNumber(previous) +
                                     ",\"now\":" + JsonText.FormatNumber(now) +
                                     ",\"maxStamina\":" + IntOrNull(maxStamina) + "}");
    }

    // ------------------------------------------------------------------ scene / save / menu

    private ActionOutcome OnWarp(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetString("location", out var location) || !IsSafeLocationName(location))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument,
                "location must be a non-empty string (max 128 chars, no path separators/control chars)");
        }
        if (!reader.TryGetLong("x", out var xRaw) || xRaw < 0 || xRaw > 4095 ||
            !reader.TryGetLong("y", out var yRaw) || yRaw < 0 || yRaw > 4095)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
        }
        if (_binding.WarpFarmer == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Game1.warpFarmer(string,int,int,bool,bool) not found");
        }
        _binding.WarpFarmer.Invoke(null, new object?[] { location, (int)xRaw, (int)yRaw, false, true });
        return ActionOutcome.Success("{\"location\":" + JsonText.Quote(location) + ",\"x\":" + xRaw.ToString() +
                                     ",\"y\":" + yRaw.ToString() + ",\"fade\":true,\"requested\":true}");
    }

    private ActionOutcome OnCloseMenu(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var menu = _binding.GetActiveMenu();
        if (menu == null)
        {
            return ActionOutcome.Success("{\"changed\":false,\"previousMenu\":null}");
        }
        var previousType = menu.GetType().FullName ?? menu.GetType().Name;
        var method = "";
        if (_binding.DialogueBoxType != null && _binding.DialogueBoxType.IsInstanceOfType(menu) &&
            _binding.DialogueCloseDialogue != null)
        {
            _binding.DialogueCloseDialogue.Invoke(menu, null);
            method = "DialogueBox.closeDialogue";
        }
        else if (_binding.ExitActiveMenu != null)
        {
            _binding.ExitActiveMenu.Invoke(null, null);
            method = "Game1.exitActiveMenu";
        }
        else
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "no menu close API is bound");
        }
        var after = _binding.GetActiveMenu();
        var changed = !ReferenceEquals(after, menu);
        return ActionOutcome.Success("{\"changed\":" + JsonText.Bool(changed) +
                                     ",\"previousMenu\":" + JsonText.Quote(previousType) +
                                     ",\"method\":" + JsonText.Quote(method) +
                                     ",\"currentMenu\":" + JsonText.Quote(after == null ? null : after.GetType().FullName) + "}");
    }

    private ActionOutcome OnLoadSave(Dictionary<string, object?> args, long tick)
    {
        var mode = _binding.ReadGameMode();
        var loader = _binding.ReadStaticField(_binding.CurrentLoader);
        if (mode != 0 || loader != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "load_save requires title screen with no active loader (mode=" + mode.ToString() +
                ", loaderPresent=" + JsonText.Bool(loader != null) + ")");
        }
        var reader = new ArgReader(args);
        if (!reader.TryGetString("save", out var save) || !IsSafeSaveName(save))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument,
                "save must be a save folder name (1..128 chars, no path separators, ':' or '..' or control chars)");
        }
        if (_binding.SaveGameLoad == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "SaveGame.Load(string,bool,bool) not found");
        }
        // The normal LoadGameMenu slot path (SaveFileSlot.Activate) immediately calls
        // Game1.exitActiveMenu() as part of starting a load. Calling SaveGame.Load while the
        // title menu is still active violates that lifecycle: the game enters mode=6 and
        // keeps updating the stale TitleMenu while background loader tasks rebuild the world.
        // On MuMu/Houdini this reproducibly freezes the main loop in mode=6. Dismiss only the
        // known TitleMenu, and only before starting the asynchronous load.
        var activeMenu = _binding.GetActiveMenu();
        var dismissedTitleMenu = false;
        if (activeMenu != null)
        {
            var activeType = activeMenu.GetType().FullName ?? activeMenu.GetType().Name;
            if (!string.Equals(activeType, "StardewValley.Menus.TitleMenu", StringComparison.Ordinal))
            {
                return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                    "load_save requires no unexpected active menu (activeMenu=" + activeType + ")");
            }
            if (_binding.ExitActiveMenu == null)
            {
                return ActionOutcome.Failure(ErrorCodes.Unsupported, "Game1.exitActiveMenu() not found");
            }
            _binding.ExitActiveMenu.Invoke(null, null);
            if (_binding.GetActiveMenu() != null)
            {
                return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                    "could not dismiss TitleMenu before SaveGame.Load");
            }
            dismissedTitleMenu = true;
        }
        _binding.SaveGameLoad.Invoke(null, new object?[] { save, false, false });
        // Loading is asynchronous in the game; the host waits for real world-ready state.
        // No stale TitleMenu remains because it was dismissed before the load began.
        return ActionOutcome.Success("{\"save\":" + JsonText.Quote(save) + ",\"requested\":true,\"async\":true" +
                                     ",\"titleMenuDismissed\":" + JsonText.Bool(dismissedTitleMenu) + "}");
    }

    private ActionOutcome OnExitToTitle(Dictionary<string, object?> args, long tick)
    {
        var mode = _binding.ReadGameMode();
        if (mode == 0)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "already on title screen");
        }
        if (_binding.ExitToTitleMethod == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Game1.ExitToTitle(Action) not found");
        }
        _binding.ExitToTitleMethod.Invoke(null, new object?[] { null });
        return ActionOutcome.Success("{\"requested\":true}");
    }

    // ------------------------------------------------------------------ inventory

    private ActionOutcome OnSelectSlot(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("slot", out var slotRaw) || slotRaw < 0 || slotRaw > 11)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot must be an integer in [0, 11]");
        }
        if (_binding.FarmerCurrentToolIndex == null || !_binding.FarmerCurrentToolIndex.CanRead ||
            !_binding.FarmerCurrentToolIndex.CanWrite)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.CurrentToolIndex property not found");
        }
        var previous = GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1);
        _binding.FarmerCurrentToolIndex.SetValue(player, (int)slotRaw, null);
        var now = GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1);
        if (now != slotRaw)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "CurrentToolIndex readback mismatch",
                "{\"expected\":" + slotRaw.ToString() + ",\"now\":" + IntOrNull(now) + "}");
        }
        var item = _binding.FarmerCurrentItem != null ? _binding.FarmerCurrentItem.GetValue(player) : null;
        return ActionOutcome.Success("{\"previous\":" + IntOrNull(previous) + ",\"now\":" + now.ToString() +
                                     ",\"item\":" + BuildItemJson(item) + "}");
    }

    private ActionOutcome OnSwapSlots(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("from", out var fromRaw) || fromRaw < 0 || fromRaw > 35 ||
            !reader.TryGetLong("to", out var toRaw) || toRaw < 0 || toRaw > 35)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "from and to must be integers in [0, 35]");
        }
        var inventory = _binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null;
        var count = GetInventoryCount(inventory);
        if (count < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "inventory is not readable");
        }
        var from = (int)fromRaw;
        var to = (int)toRaw;
        if (from >= count || to >= count)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument,
                "slot index out of range for inventory size " + count.ToString());
        }
        var fromItem = GetInventorySlot(inventory, from);
        var toItem = GetInventorySlot(inventory, to);
        if (from == to || ReferenceEquals(fromItem, toItem))
        {
            return ActionOutcome.Success("{\"from\":" + from.ToString() + ",\"to\":" + to.ToString() +
                                         ",\"changed\":false,\"fromItem\":" + BuildItemJson(fromItem) +
                                         ",\"toItem\":" + BuildItemJson(toItem) + "}");
        }
        if (!SetInventorySlot(inventory, from, toItem) || !SetInventorySlot(inventory, to, fromItem))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "inventory slot write failed");
        }
        var afterFrom = GetInventorySlot(inventory, from);
        var afterTo = GetInventorySlot(inventory, to);
        var ok = ReferenceEquals(afterFrom, toItem) && ReferenceEquals(afterTo, fromItem);
        if (!ok)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "inventory swap readback mismatch");
        }
        return ActionOutcome.Success("{\"from\":" + from.ToString() + ",\"to\":" + to.ToString() +
                                     ",\"changed\":true,\"fromItem\":" + BuildItemJson(fromItem) +
                                     ",\"toItem\":" + BuildItemJson(toItem) + "}");
    }

    private ActionOutcome OnConsume(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        var inventory = _binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null;
        var count = GetInventoryCount(inventory);
        if (count < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "inventory is not readable");
        }
        var slot = -1;
        if (reader.Has("slot"))
        {
            if (!reader.TryGetLong("slot", out var slotRaw) || slotRaw < 0 || slotRaw > 35)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot must be an integer in [0, 35]");
            }
            slot = (int)slotRaw;
            if (slot >= count)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot index out of range for inventory size " + count.ToString());
            }
        }
        else if (reader.Has("item"))
        {
            if (!reader.TryGetString("item", out var wanted) || wanted.Length == 0 || wanted.Length > 128)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "item must be a non-empty string (max 128 chars)");
            }
            for (var i = 0; i < count; i++)
            {
                var candidate = GetInventorySlot(inventory, i);
                if (candidate == null) continue;
                if (ItemMatches(candidate, wanted))
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
            {
                return ActionOutcome.Failure(ErrorCodes.NotFound, "no inventory item matches: " + wanted);
            }
        }
        else
        {
            var active = _binding.FarmerCurrentToolIndex != null
                ? GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1)
                : -1;
            if (active < 0 || active >= count)
            {
                return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no active inventory slot");
            }
            slot = active;
        }
        var item = GetInventorySlot(inventory, slot);
        if (item == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "inventory slot " + slot.ToString() + " is empty");
        }
        if (_binding.ObjectType == null || !_binding.ObjectType.IsInstanceOfType(item))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "inventory item is not an edible Object");
        }
        var edibility = _binding.ReadInt(item, "Edibility");
        if (edibility <= 0)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "item is not edible (Edibility=" + edibility.ToString() + ")");
        }
        if (_binding.FarmerEatObject == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.eatObject not found");
        }
        var timeoutTicks = 900L;
        if (reader.Has("timeout_ticks"))
        {
            if (!reader.TryGetLong("timeout_ticks", out timeoutTicks) || timeoutTicks < 60 || timeoutTicks > 3600)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "timeout_ticks must be an integer in [60, 3600]");
            }
        }
        var stackBefore = _binding.ReadInt(item, "Stack");
        var healthBefore = _binding.FarmerHealthField != null ? GameBinding.ToInt(_binding.FarmerHealthField.GetValue(player)) : -1;
        var staminaBefore = _binding.FarmerStamina != null ? GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player)) : 0;
        var itemJson = BuildItemJson(item);
        try
        {
            _binding.FarmerEatObject.Invoke(player, new object?[] { item, false });
        }
        catch (System.Reflection.TargetInvocationException tie)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                "Farmer.eatObject failed: " + DescribeException(tie.InnerException ?? tie));
        }
        var eatingNow = _binding.ReadBool(player, "isEating");
        if (eatingNow)
        {
            // Farmer.eatObject starts the eating animation; the game's own callers
            // (Farmer.eatHeldObject / InventoryPage) decrement the stack at this point.
            var stackRemaining = stackBefore > 0 ? stackBefore - 1 : 0;
            var stackWritten = false;
            if (stackRemaining <= 0)
            {
                stackWritten = SetInventorySlot(inventory, slot, null);
            }
            else
            {
                try
                {
                    var stackProp = item.GetType().GetProperty("Stack", GameBinding.PublicInstance);
                    if (stackProp != null && stackProp.CanWrite)
                    {
                        stackProp.SetValue(item, stackRemaining, null);
                        stackWritten = _binding.ReadInt(item, "Stack") == stackRemaining;
                    }
                }
                catch (Exception)
                {
                    stackWritten = false;
                }
            }
            if (!stackWritten)
            {
                return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                    "eating animation started but the inventory stack could not be decremented",
                    "{\"slot\":" + slot.ToString() + ",\"item\":" + itemJson + ",\"eatingStarted\":true}");
            }
            return ActionOutcome.Started(new PendingOperation
            {
                Action = "consume",
                Slot = slot,
                StackBefore = stackBefore,
                HealthBefore = healthBefore,
                StaminaBefore = staminaBefore,
                ItemJson = itemJson,
                DeadlineTick = tick + timeoutTicks,
            });
        }
        // No animation started: either the game declined (buff/fullness guard) or the
        // test double consumed synchronously. Read the real inventory and report honestly.
        var after = GetInventorySlot(inventory, slot);
        var stackAfter = after != null ? _binding.ReadInt(after, "Stack") : 0;
        var consumed = stackBefore - stackAfter;
        if (after != null && !ReferenceEquals(after, item))
        {
            // Defensive: game may replace the slot with a different stack.
            if (after.GetType() != item.GetType()) stackAfter = 0;
        }
        var healthAfter = _binding.FarmerHealthField != null ? GameBinding.ToInt(_binding.FarmerHealthField.GetValue(player)) : -1;
        var staminaAfter = _binding.FarmerStamina != null ? GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player)) : 0;
        var data = BuildConsumeData(slot, itemJson, consumed, stackBefore, stackAfter, healthBefore, healthAfter,
            staminaBefore, staminaAfter, 0);
        if (consumed <= 0)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "game declined to consume the item", data);
        }
        return ActionOutcome.Success(data);
    }

    private static string BuildConsumeData(int slot, string itemJson, int consumed, int stackBefore, int stackAfter,
        int healthBefore, int healthAfter, double staminaBefore, double staminaAfter, long ticks)
    {
        return "{\"slot\":" + slot.ToString() + ",\"item\":" + itemJson +
               ",\"consumed\":" + (consumed > 0 ? consumed.ToString() : "0") +
               ",\"stackBefore\":" + stackBefore.ToString() + ",\"stackAfter\":" + stackAfter.ToString() +
               ",\"healthBefore\":" + IntOrNull(healthBefore) + ",\"healthAfter\":" + IntOrNull(healthAfter) +
               ",\"staminaBefore\":" + JsonText.FormatNumber(staminaBefore) +
               ",\"staminaAfter\":" + JsonText.FormatNumber(staminaAfter) +
               ",\"ticks\":" + ticks.ToString() + "}";
    }

    private ActionOutcome? AdvanceConsume(PendingOperation op, long tick)
    {
        var player = _binding.GetPlayer();
        if (player == null)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "player disappeared during consume");
        }
        var eating = _binding.ReadBool(player, "isEating");
        if (eating && tick < op.DeadlineTick)
        {
            return null;
        }
        var inventory = _binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null;
        var count = GetInventoryCount(inventory);
        var stackAfter = 0;
        if (count > 0 && op.Slot >= 0 && op.Slot < count)
        {
            var after = GetInventorySlot(inventory, op.Slot);
            if (after != null)
            {
                stackAfter = _binding.ReadInt(after, "Stack");
            }
        }
        var consumed = op.StackBefore - stackAfter;
        if (consumed < 0) consumed = 0;
        var healthAfter = _binding.FarmerHealthField != null ? GameBinding.ToInt(_binding.FarmerHealthField.GetValue(player)) : -1;
        var staminaAfter = _binding.FarmerStamina != null ? GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player)) : 0;
        var data = BuildConsumeData(op.Slot, op.ItemJson, consumed, op.StackBefore, stackAfter, op.HealthBefore,
            healthAfter, op.StaminaBefore, staminaAfter, tick - op.StartedTick);
        if (eating)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionTimeout,
                "eating animation did not finish before timeout_ticks", data);
        }
        if (consumed <= 0)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "item was not consumed", data);
        }
        return ActionOutcome.Success(data);
    }

    private bool ItemMatches(object item, string wanted)
    {
        var q = _binding.ReadMember(item, "QualifiedItemId") as string;
        var id = _binding.ReadMember(item, "ItemId") as string;
        var name = _binding.ReadMember(item, "Name") as string;
        var display = _binding.ReadMember(item, "DisplayName") as string;
        return string.Equals(q, wanted, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(id, wanted, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(display, wanted, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ tools / plant / harvest

    private static bool IsSupportedGroundToolType(string typeName)
    {
        return typeName == "Hoe" || typeName == "Pickaxe" || typeName == "Axe" || typeName == "WateringCan";
    }

    private ActionOutcome OnUseTool(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out var location);
        if (pre != null) return pre;
        if (_binding.ToolDoFunction == null || _binding.FarmerCurrentTool == null || _binding.FarmerCurrentToolIndex == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "tool members are not bound");
        }
        var reader = new ArgReader(args);
        var hasSlot = reader.Has("slot");
        var hasTool = reader.Has("tool");
        if (hasSlot && hasTool)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "pass either slot or tool, not both");
        }
        if (reader.Has("x") != reader.Has("y"))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be provided together");
        }
        if (_binding.ReadBool(player, "UsingTool") || _binding.ReadBool(player, "isEating"))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "player is busy using a tool or eating");
        }
        if (_binding.GetActiveMenu() != null || _binding.ReadCurrentEventObject() != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "an active menu or event blocks tool use");
        }
        if (!TryPlayerTile(player!, out var tileX, out var tileY))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read player tile");
        }

        var count = GetInventoryCount(_binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null);
        var slot = GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1);
        if (hasSlot)
        {
            if (!reader.TryGetLong("slot", out var slotRaw) || slotRaw < 0 || slotRaw > 11)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot must be an integer in [0, 11]");
            }
            slot = (int)slotRaw;
        }
        else if (hasTool)
        {
            if (!reader.TryGetString("tool", out var wantedTool) || wantedTool.Length == 0 || wantedTool.Length > 64)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "tool must be a non-empty string (max 64 chars)");
            }
            slot = FindToolbarToolSlot(player!, wantedTool, count);
            if (slot < 0)
            {
                return ActionOutcome.Failure(ErrorCodes.NotFound, "no toolbar tool matches: " + wantedTool);
            }
        }
        if (slot < 0 || (count >= 0 && slot >= count))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no active toolbar slot");
        }
        var previousSlot = GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1);
        if (slot != previousSlot)
        {
            _binding.FarmerCurrentToolIndex.SetValue(player, slot, null);
            if (GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1) != slot)
            {
                return ActionOutcome.Failure(ErrorCodes.ActionFailed, "could not select tool slot " + slot.ToString());
            }
        }
        var tool = _binding.FarmerCurrentTool.GetValue(player);
        if (tool == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "slot " + slot.ToString() + " does not hold a tool");
        }
        var typeName = tool.GetType().Name;
        if (!IsSupportedGroundToolType(typeName))
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported,
                "use_tool supports Hoe/Pickaxe/Axe/WateringCan; tool '" + typeName +
                "' needs the animation/input path and is not implemented");
        }
        var targetX = tileX;
        var targetY = tileY;
        var facing = GameBinding.ToInt(_binding.FarmerFacing != null ? _binding.FarmerFacing.GetValue(player) : null, 2);
        if (reader.Has("x"))
        {
            if (!reader.TryGetLong("x", out var tx) || tx < 0 || tx > 4095 ||
                !reader.TryGetLong("y", out var ty) || ty < 0 || ty > 4095)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
            }
            targetX = (int)tx;
            targetY = (int)ty;
            var dx = targetX - tileX;
            var dy = targetY - tileY;
            if (Math.Abs(dx) + Math.Abs(dy) != 1)
            {
                return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                    "tool target must be orthogonally adjacent to the player at (" + tileX + "," + tileY + ")");
            }
            facing = dx == 0 ? (dy < 0 ? 0 : 2) : (dx > 0 ? 1 : 3);
            if (_binding.FarmerFacing == null || !_binding.FarmerFacing.CanWrite)
            {
                return ActionOutcome.Failure(ErrorCodes.Unsupported, "Farmer.FacingDirection is not writable");
            }
            _binding.FarmerFacing.SetValue(player, facing, null);
        }
        else
        {
            if (facing == 0) targetY = tileY - 1;
            else if (facing == 1) targetX = tileX + 1;
            else if (facing == 2) targetY = tileY + 1;
            else if (facing == 3) targetX = tileX - 1;
        }
        var staminaBefore = _binding.FarmerStamina != null ? GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player)) : 0;
        var waterBefore = _binding.WateringCanType != null && _binding.WateringCanType.IsInstanceOfType(tool)
            ? _binding.ReadInt(tool, "WaterLeft")
            : -1;
        var tileInfo = "(" + targetX + "," + targetY + ")";
        try
        {
            _binding.ToolDoFunction.Invoke(tool, new object?[] { location, targetX * 64 + 32, targetY * 64 + 32, 1, player });
        }
        catch (System.Reflection.TargetInvocationException tie)
        {
            var inner = tie.InnerException ?? tie;
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "tool DoFunction failed: " + DescribeException(inner));
        }
        var staminaAfter = _binding.FarmerStamina != null ? GameBinding.ToDouble(_binding.FarmerStamina.GetValue(player)) : 0;
        var waterAfter = _binding.WateringCanType != null && _binding.WateringCanType.IsInstanceOfType(tool)
            ? _binding.ReadInt(tool, "WaterLeft")
            : -1;
        var data = "{\"slot\":" + slot.ToString() + ",\"tool\":" + JsonText.Quote(typeName) +
                   ",\"tileX\":" + targetX.ToString() + ",\"tileY\":" + targetY.ToString() +
                   ",\"facing\":" + facing.ToString() + ",\"power\":1" +
                   ",\"staminaBefore\":" + JsonText.FormatNumber(staminaBefore) +
                   ",\"staminaAfter\":" + JsonText.FormatNumber(staminaAfter) +
                   ",\"waterLeftBefore\":" + IntOrNull(waterBefore) +
                   ",\"waterLeftAfter\":" + IntOrNull(waterAfter) + "}";
        return ActionOutcome.Success(data, "tool processed " + tileInfo);
    }

    private int FindToolbarToolSlot(object player, string wanted, int count)
    {
        var inventory = _binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null;
        for (var i = 0; i < 12 && (count < 0 || i < count); i++)
        {
            var item = GetInventorySlot(inventory, i);
            if (item == null || _binding.ToolType == null || !_binding.ToolType.IsInstanceOfType(item))
            {
                continue;
            }
            var typeName = item.GetType().Name;
            if (string.Equals(typeName, wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(typeName, NormalizeToolAlias(wanted), StringComparison.OrdinalIgnoreCase) ||
                ItemMatches(item, wanted))
            {
                return i;
            }
        }
        return -1;
    }

    private static string NormalizeToolAlias(string wanted)
    {
        var w = wanted.Replace("_", "").Replace("-", "").Replace(" ", "");
        if (string.Equals(w, "wateringcan", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(w, "can", StringComparison.OrdinalIgnoreCase)) return "WateringCan";
        if (string.Equals(w, "hoe", StringComparison.OrdinalIgnoreCase)) return "Hoe";
        if (string.Equals(w, "pickaxe", StringComparison.OrdinalIgnoreCase)) return "Pickaxe";
        if (string.Equals(w, "axe", StringComparison.OrdinalIgnoreCase)) return "Axe";
        return wanted;
    }

    private ActionOutcome OnPlant(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out var location);
        if (pre != null) return pre;
        if (_binding.HoeDirtType == null || _binding.HoeDirtCanPlant == null || _binding.UtilityTryToPlaceItem == null ||
            _binding.FarmerItems == null || _binding.FarmerCurrentToolIndex == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "planting members (HoeDirt/Utility) are not fully bound");
        }
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("x", out var xRaw) || xRaw < 0 || xRaw > 4095 ||
            !reader.TryGetLong("y", out var yRaw) || yRaw < 0 || yRaw > 4095)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
        }
        var x = (int)xRaw;
        var y = (int)yRaw;
        if (!TryPlayerTile(player!, out var ptX, out var ptY))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read player tile");
        }
        if (Math.Max(Math.Abs(x - ptX), Math.Abs(y - ptY)) > 1)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "plant target must be within one tile of the player at (" + ptX + "," + ptY + ")");
        }
        var inventory = _binding.FarmerItems != null ? _binding.FarmerItems.GetValue(player) : null;
        var count = GetInventoryCount(inventory);
        if (count < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "inventory is not readable");
        }
        var slot = -1;
        if (reader.Has("slot"))
        {
            if (!reader.TryGetLong("slot", out var slotRaw) || slotRaw < 0 || slotRaw > 11)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot must be an integer in [0, 11]");
            }
            slot = (int)slotRaw;
            if (slot >= count)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot index out of range for inventory size " + count.ToString());
            }
        }
        else
        {
            for (var i = 0; i < 12 && i < count; i++)
            {
                var candidate = GetInventorySlot(inventory, i);
                if (candidate != null && _binding.ReadInt(candidate, "Category") == -74)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
            {
                return ActionOutcome.Failure(ErrorCodes.NotFound, "no seed (category -74) found in toolbar slots 0..11");
            }
        }
        var seed = GetInventorySlot(inventory, slot);
        if (seed == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "inventory slot " + slot.ToString() + " is empty");
        }
        if (_binding.ObjectType == null || !_binding.ObjectType.IsInstanceOfType(seed) ||
            _binding.ReadInt(seed, "Category") != -74)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "slot " + slot.ToString() + " does not hold a seed (category -74)");
        }
        var feature = FindTerrainFeature(location!, x, y);
        if (feature == null || _binding.HoeDirtType == null || !_binding.HoeDirtType.IsInstanceOfType(feature))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "target tile has no tilled soil (HoeDirt)");
        }
        if (_binding.ReadMember(feature, "crop") != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "target tile already has a crop");
        }
        var itemId = _binding.ReadMember(seed, "ItemId") as string ?? "";
        bool canPlant;
        try
        {
            canPlant = _binding.HoeDirtCanPlant.Invoke(feature, new object?[] { itemId, false }) is bool cp && cp;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "HoeDirt.canPlantThisSeedHere failed: " + DescribeException(ex));
        }
        if (!canPlant)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "the game refuses this seed on this tile/season (canPlantThisSeedHere=false)");
        }
        var stackBefore = _binding.ReadInt(seed, "Stack");
        var previousSlot = GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1);
        if (slot != previousSlot)
        {
            _binding.FarmerCurrentToolIndex.SetValue(player, slot, null);
            if (GameBinding.ToInt(_binding.FarmerCurrentToolIndex.GetValue(player), -1) != slot)
            {
                return ActionOutcome.Failure(ErrorCodes.ActionFailed, "could not select seed slot " + slot.ToString());
            }
        }
        var seedJson = BuildItemJson(seed);
        object? placeResult;
        try
        {
            placeResult = _binding.UtilityTryToPlaceItem.Invoke(null, new object?[] { location, seed, x * 64 + 32, y * 64 + 32 });
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "Utility.tryToPlaceItem failed: " + DescribeException(ex));
        }
        var featureAfter = FindTerrainFeature(location!, x, y);
        var cropAfter = featureAfter != null ? _binding.ReadMember(featureAfter, "crop") : null;
        var seedAfter = GetInventorySlot(inventory, slot);
        var stackAfter = seedAfter != null ? _binding.ReadInt(seedAfter, "Stack") : 0;
        var planted = cropAfter != null || stackAfter < stackBefore;
        var data = "{\"slot\":" + slot.ToString() + ",\"seed\":" + seedJson +
                   ",\"tileX\":" + x.ToString() + ",\"tileY\":" + y.ToString() +
                   ",\"planted\":" + JsonText.Bool(planted) +
                   ",\"stackBefore\":" + stackBefore.ToString() + ",\"stackAfter\":" + stackAfter.ToString() +
                   ",\"cropAfter\":" + (cropAfter != null ? BuildCropJson(cropAfter) : "null") +
                   ",\"placeReturned\":" + JsonText.Bool(placeResult is bool pr && pr) + "}";
        if (!planted)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "seed was not planted (game placement rejected)", data);
        }
        return ActionOutcome.Success(data);
    }

    private ActionOutcome OnHarvest(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out var location);
        if (pre != null) return pre;
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("x", out var xRaw) || xRaw < 0 || xRaw > 4095 ||
            !reader.TryGetLong("y", out var yRaw) || yRaw < 0 || yRaw > 4095)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
        }
        var x = (int)xRaw;
        var y = (int)yRaw;
        if (!TryPlayerTile(player!, out var ptX, out var ptY))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read player tile");
        }
        if (Math.Max(Math.Abs(x - ptX), Math.Abs(y - ptY)) > 1)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "harvest target must be within one tile of the player at (" + ptX + "," + ptY + ")");
        }
        if (_binding.HoeDirtType == null || _binding.HoeDirtPerformUseAction == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "HoeDirt harvest members are not bound");
        }
        var feature = FindTerrainFeature(location!, x, y);
        if (feature == null || !_binding.HoeDirtType.IsInstanceOfType(feature))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "target tile has no tilled soil (HoeDirt)");
        }
        var crop = _binding.ReadMember(feature, "crop");
        if (crop == null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "target tile has no crop");
        }
        var ready = _binding.ReadBool(crop, "ReadyToHarvest") || _binding.ReadBool(crop, "fullyGrown");
        if (!ready)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "crop is not fully grown/ready to harvest",
                "{\"crop\":" + BuildCropJson(crop) + "}");
        }
        var beforeJson = BuildCropJson(crop);
        var vec = _binding.CreateVector2(x, y);
        if (vec == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Vector2 construction failed");
        }
        bool harvested;
        try
        {
            harvested = _binding.HoeDirtPerformUseAction.Invoke(feature, new[] { vec }) is bool hb && hb;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "HoeDirt.performUseAction failed: " + DescribeException(ex));
        }
        var featureAfter = FindTerrainFeature(location!, x, y);
        var cropAfter = featureAfter != null ? _binding.ReadMember(featureAfter, "crop") : null;
        var data = "{\"tileX\":" + x.ToString() + ",\"tileY\":" + y.ToString() +
                   ",\"harvested\":" + JsonText.Bool(harvested) + ",\"cropBefore\":" + beforeJson +
                   ",\"cropAfter\":" + (cropAfter != null ? BuildCropJson(cropAfter) : "null") + "}";
        if (!harvested)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "game declined harvest (HoeDirt.performUseAction=false)", data);
        }
        return ActionOutcome.Success(data);
    }

    // ------------------------------------------------------------------ interaction / NPC / dialogue

    private ActionOutcome OnInteract(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out _);
        if (pre != null) return pre;
        if (_binding.TryToCheckAt == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Game1.tryToCheckAt(Vector2,Farmer) not found");
        }
        var reader = new ArgReader(args);
        if (reader.Has("x") != reader.Has("y"))
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be provided together (or omit both for the facing tile)");
        }
        if (!TryPlayerTile(player!, out var tileX, out var tileY))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read player tile");
        }
        var targetX = tileX;
        var targetY = tileY;
        if (reader.Has("x"))
        {
            if (!reader.TryGetLong("x", out var tx) || tx < 0 || tx > 4095 ||
                !reader.TryGetLong("y", out var ty) || ty < 0 || ty > 4095)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
            }
            targetX = (int)tx;
            targetY = (int)ty;
        }
        else
        {
            var facing = GameBinding.ToInt(_binding.FarmerFacing != null ? _binding.FarmerFacing.GetValue(player) : null, 2);
            if (facing == 0) targetY = tileY - 1;
            else if (facing == 1) targetX = tileX + 1;
            else if (facing == 2) targetY = tileY + 1;
            else if (facing == 3) targetX = tileX - 1;
        }
        if (Math.Max(Math.Abs(targetX - tileX), Math.Abs(targetY - tileY)) > 1)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "interact target must be within one tile of the player at (" + tileX + "," + tileY + ")");
        }
        var vec = _binding.CreateVector2(targetX, targetY);
        if (vec == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Vector2 construction failed");
        }
        bool handled;
        try
        {
            handled = _binding.TryToCheckAt.Invoke(null, new object?[] { vec, player }) is bool hb && hb;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "tryToCheckAt failed: " + DescribeException(ex));
        }
        var menu = _binding.GetActiveMenu();
        var data = "{\"tileX\":" + targetX.ToString() + ",\"tileY\":" + targetY.ToString() +
                   ",\"handled\":" + JsonText.Bool(handled) +
                   ",\"activeMenu\":" + JsonText.Quote(menu == null ? null : menu.GetType().FullName) +
                   ",\"dialogueUp\":" + JsonText.Bool(_binding.ReadStaticBool(_binding.DialogueUpField)) + "}";
        return ActionOutcome.Success(data);
    }

    private ActionOutcome OnTalk(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out var location);
        if (pre != null) return pre;
        if (_binding.NpcCheckAction == null || _binding.NpcType == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "NPC.checkAction is not bound");
        }
        if (_binding.FarmerCanMove != null && !(_binding.FarmerCanMove.GetValue(player) is bool canMove && canMove))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "player cannot interact right now (Farmer.CanMove=false)");
        }
        var reader = new ArgReader(args);
        if (!reader.TryGetString("npc", out var wanted) || wanted.Length == 0 || wanted.Length > 128)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "npc must be a non-empty name (max 128 chars)");
        }
        object? target = null;
        string? targetName = null;
        foreach (var character in _binding.EnumerateObjects(_binding.ReadMember(location, "characters")))
        {
            if (_binding.ReadBool(character, "IsMonster") ||
                (_binding.MonsterType != null && _binding.MonsterType.IsInstanceOfType(character)) ||
                !_binding.NpcType.IsInstanceOfType(character))
            {
                continue;
            }
            var name = _binding.ReadMember(character, "Name") as string ?? "";
            var display = _binding.ReadMember(character, "displayName") as string ?? "";
            if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(display, wanted, StringComparison.OrdinalIgnoreCase))
            {
                target = character;
                targetName = name;
                break;
            }
        }
        if (target == null)
        {
            return ActionOutcome.Failure(ErrorCodes.NotFound, "NPC not found in current location: " + wanted);
        }
        var tile = _binding.ReadMember(target, "TilePoint");
        if (!_binding.TryReadPoint(tile, out var nx, out var ny) || !TryPlayerTile(player!, out var px, out var py))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read NPC/player tile");
        }
        if (Math.Max(Math.Abs(nx - px), Math.Abs(ny - py)) > 1)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "NPC " + targetName + " at (" + nx + "," + ny + ") is not adjacent to the player at (" + px + "," + py + ")");
        }
        var dx = nx - px;
        var dy = ny - py;
        var facing = Math.Abs(dx) >= Math.Abs(dy) ? (dx > 0 ? 1 : 3) : (dy > 0 ? 2 : 0);
        if (_binding.FarmerFacing != null && _binding.FarmerFacing.CanWrite)
        {
            _binding.FarmerFacing.SetValue(player, facing, null);
        }
        bool handled;
        try
        {
            handled = _binding.NpcCheckAction.Invoke(target, new object?[] { player, location }) is bool hb && hb;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "NPC.checkAction failed: " + DescribeException(ex));
        }
        var menu = _binding.GetActiveMenu();
        var data = "{\"npc\":" + JsonText.Quote(targetName) + ",\"name\":" + JsonText.Quote(_binding.ReadMember(target, "Name") as string) +
                   ",\"tileX\":" + nx.ToString() + ",\"tileY\":" + ny.ToString() +
                   ",\"handled\":" + JsonText.Bool(handled) +
                   ",\"activeMenu\":" + JsonText.Quote(menu == null ? null : menu.GetType().FullName) +
                   ",\"dialogueUp\":" + JsonText.Bool(_binding.ReadStaticBool(_binding.DialogueUpField)) + "}";
        return ActionOutcome.Success(data);
    }

    private ActionOutcome OnAnswerDialogue(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out var location);
        if (pre != null) return pre;
        var menu = _binding.GetActiveMenu();
        if (menu == null || _binding.DialogueBoxType == null || !_binding.DialogueBoxType.IsInstanceOfType(menu))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "answer_dialogue requires an active DialogueBox (current menu: " +
                (menu == null ? "none" : menu.GetType().FullName) + ")");
        }
        if (_binding.LocationAnswerDialogue == null || _binding.DialogueResponsesField == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "DialogueBox/answerDialogue members are not bound");
        }
        var responses = _binding.DialogueResponsesField.GetValue(menu) as Array;
        if (responses == null || responses.Length == 0)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "the active DialogueBox has no responses");
        }
        var reader = new ArgReader(args);
        var index = -1;
        if (reader.Has("index"))
        {
            if (!reader.TryGetLong("index", out var idx) || idx < 0 || idx >= responses.Length)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument,
                    "index must be an integer in [0, " + (responses.Length - 1).ToString() + "]");
            }
            index = (int)idx;
        }
        if (reader.Has("key"))
        {
            if (!reader.TryGetString("key", out var key) || key.Length == 0 || key.Length > 128)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "key must be a non-empty string (max 128 chars)");
            }
            var keyIndex = -1;
            for (var i = 0; i < responses.Length; i++)
            {
                var response = responses.GetValue(i);
                var rk = _binding.ReadMember(response, "responseKey") as string;
                if (string.Equals(rk, key, StringComparison.OrdinalIgnoreCase))
                {
                    keyIndex = i;
                    break;
                }
            }
            if (keyIndex < 0)
            {
                return ActionOutcome.Failure(ErrorCodes.NotFound, "no response with key: " + key);
            }
            if (index < 0)
            {
                index = keyIndex;
            }
            else if (index != keyIndex)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "index and key refer to different responses");
            }
        }
        if (index < 0)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "answer_dialogue requires index or key");
        }
        var chosen = responses.GetValue(index);
        var chosenKey = _binding.ReadMember(chosen, "responseKey") as string;
        var chosenText = _binding.ReadMember(chosen, "responseText") as string;
        bool handled;
        try
        {
            handled = _binding.LocationAnswerDialogue.Invoke(location, new[] { chosen }) is bool hb && hb;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "answerDialogue failed: " + DescribeException(ex));
        }
        try
        {
            if (_binding.DialogueSelectedResponseField != null)
            {
                _binding.DialogueSelectedResponseField.SetValue(menu, -1);
            }
            if (_binding.DialogueTryOutro != null)
            {
                _binding.DialogueTryOutro.Invoke(menu, null);
            }
        }
        catch (Exception)
        {
            // Mirroring the game's cleanup is best-effort; the answer itself was already delivered.
        }
        var data = "{\"index\":" + index.ToString() + ",\"key\":" + JsonText.Quote(chosenKey) +
                   ",\"text\":" + JsonText.Quote(chosenText) + ",\"handled\":" + JsonText.Bool(handled) +
                   ",\"dialogueUp\":" + JsonText.Bool(_binding.ReadStaticBool(_binding.DialogueUpField)) + "}";
        if (!handled)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "the game did not handle the selected response", data);
        }
        return ActionOutcome.Success(data);
    }

    private ActionOutcome OnAdvanceDialogue(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out _, out _);
        if (pre != null) return pre;
        var dialogueUp = _binding.ReadStaticBool(_binding.DialogueUpField);
        var menu = _binding.GetActiveMenu();
        if (!dialogueUp && (menu == null || _binding.DialogueBoxType == null || !_binding.DialogueBoxType.IsInstanceOfType(menu)))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "no active dialogue to advance");
        }
        var boxAsQuestion = menu != null && _binding.DialogueBoxType != null &&
                            _binding.DialogueBoxType.IsInstanceOfType(menu) && _binding.ReadBool(menu, "isQuestion");
        if (boxAsQuestion || (menu == null && _binding.ReadStaticBool(_binding.IsQuestionField)))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                "the active dialogue is a question; use answer_dialogue with index or key");
        }
        if (_binding.PressActionButton == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "Game1.pressActionButton is not bound");
        }
        object?[] stateArgs;
        try
        {
            var ps = _binding.PressActionButton.GetParameters();
            stateArgs = new object?[ps.Length];
            for (var i = 0; i < ps.Length; i++)
            {
                stateArgs[i] = System.Activator.CreateInstance(ps[i].ParameterType);
            }
            var advanced = _binding.PressActionButton.Invoke(null, stateArgs) is bool ab && ab;
            return ActionOutcome.Success("{\"advanced\":" + JsonText.Bool(advanced) +
                                         ",\"dialogueUp\":" + JsonText.Bool(_binding.ReadStaticBool(_binding.DialogueUpField)) + "}");
        }
        catch (Exception ex)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "pressActionButton failed: " + DescribeException(ex));
        }
    }

    // ------------------------------------------------------------------ path movement

    private ActionOutcome OnWalkTo(Dictionary<string, object?> args, long tick)
    {
        var pre = RequireInWorld(out var player, out var location);
        if (pre != null) return pre;
        if (_binding.PathFindCtor == null || _binding.FarmerControllerField == null || _binding.PointType == null)
        {
            return ActionOutcome.Failure(ErrorCodes.Unsupported, "PathFindController bindings are not available");
        }
        var reader = new ArgReader(args);
        if (!reader.TryGetLong("x", out var xRaw) || xRaw < 0 || xRaw > 4095 ||
            !reader.TryGetLong("y", out var yRaw) || yRaw < 0 || yRaw > 4095)
        {
            return ActionOutcome.Failure(ErrorCodes.BadArgument, "x and y must be integers in [0, 4095]");
        }
        var maxTiles = 40;
        if (reader.Has("max_tiles"))
        {
            if (!reader.TryGetLong("max_tiles", out var mt) || mt < 1 || mt > 64)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "max_tiles must be an integer in [1, 64]");
            }
            maxTiles = (int)mt;
        }
        var timeoutTicks = 3600L;
        if (reader.Has("timeout_ticks"))
        {
            if (!reader.TryGetLong("timeout_ticks", out var tt) || tt < 60 || tt > 14400)
            {
                return ActionOutcome.Failure(ErrorCodes.BadArgument, "timeout_ticks must be an integer in [60, 14400]");
            }
            timeoutTicks = tt;
        }
        if (_binding.GetActiveMenu() != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "an active menu blocks path movement");
        }
        if (_binding.ReadCurrentEventObject() != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "an active event blocks path movement");
        }
        if (_binding.ReadBool(player, "UsingTool") || _binding.ReadBool(player, "isEating"))
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "player is busy using a tool or eating");
        }
        if (_binding.FarmerControllerField.GetValue(player) != null)
        {
            return ActionOutcome.Failure(ErrorCodes.PreconditionFailed, "player already has an active path controller");
        }
        if (!TryPlayerTile(player!, out var startX, out var startY))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "cannot read player tile");
        }
        var targetX = (int)xRaw;
        var targetY = (int)yRaw;
        if (startX == targetX && startY == targetY)
        {
            return ActionOutcome.Success("{\"arrived\":true,\"alreadyThere\":true,\"tileX\":" + startX.ToString() +
                                         ",\"tileY\":" + startY.ToString() + ",\"steps\":0}");
        }
        var point = _binding.CreatePoint(targetX, targetY);
        if (point == null)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "could not construct Point(" + targetX + "," + targetY + ")");
        }
        var facing = GameBinding.ToInt(_binding.FarmerFacing != null ? _binding.FarmerFacing.GetValue(player) : null, 2);
        if (facing < 0 || facing > 3) facing = 2;
        object? controller;
        try
        {
            controller = _binding.PathFindCtor.Invoke(new object?[] { player, location, point, facing });
        }
        catch (System.Reflection.TargetInvocationException tie)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "PathFindController construction failed: " +
                                                                   DescribeException(tie.InnerException ?? tie));
        }
        if (controller == null)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "PathFindController construction returned null");
        }
        var path = _binding.ReadMember(controller, "pathToEndPoint");
        var pathCount = 0;
        if (path != null)
        {
            pathCount = GameBinding.ToInt(_binding.ReadMember(path, "Count"), 0);
        }
        if (pathCount <= 0)
        {
            return ActionOutcome.Failure(ErrorCodes.NoPath,
                "no path from (" + startX + "," + startY + ") to (" + targetX + "," + targetY + ")",
                "{\"fromX\":" + startX + ",\"fromY\":" + startY + ",\"toX\":" + targetX + ",\"toY\":" + targetY + "}");
        }
        if (pathCount > maxTiles)
        {
            return ActionOutcome.Failure(ErrorCodes.LimitExceeded,
                "path needs " + pathCount + " steps, above max_tiles=" + maxTiles,
                "{\"pathLength\":" + pathCount + ",\"maxTiles\":" + maxTiles + "}");
        }
        if (_binding.PathFindIsPlayerPresent != null)
        {
            bool playerPresent;
            try
            {
                playerPresent = _binding.PathFindIsPlayerPresent.Invoke(controller, null) is bool pp && pp;
            }
            catch (Exception ex)
            {
                return ActionOutcome.Failure(ErrorCodes.ActionFailed, "PathFindController.isPlayerPresent failed: " + DescribeException(ex));
            }
            if (!playerPresent)
            {
                return ActionOutcome.Failure(ErrorCodes.PreconditionFailed,
                    "current location.farmers is empty; the game's PathFindController would teleport instead of walking");
            }
        }
        _binding.FarmerControllerField.SetValue(player, controller);
        if (!ReferenceEquals(_binding.FarmerControllerField.GetValue(player), controller))
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "Farmer.controller assignment did not stick");
        }
        var op = new PendingOperation
        {
            Action = "walk_to",
            StartedTick = tick,
            DeadlineTick = tick + timeoutTicks,
            TargetX = targetX,
            TargetY = targetY,
            StartX = startX,
            StartY = startY,
            Location = _binding.ReadMember(location, "NameOrUniqueName") as string ?? "",
            PathLength = pathCount,
            Controller = controller,
        };
        return ActionOutcome.Started(op);
    }

    /// <summary>Advances an async operation. Returns null while it is still running.</summary>
    internal ActionOutcome? AdvanceOperation(PendingOperation op, long tick)
    {
        if (op.Action == "consume")
        {
            return AdvanceConsume(op, tick);
        }
        if (op.Action != "walk_to")
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "unknown pending operation: " + op.Action);
        }
        var player = _binding.GetPlayer();
        var location = _binding.GetLocation();
        if (player == null || location == null)
        {
            return ActionOutcome.Failure(ErrorCodes.ActionFailed, "world/player disappeared during walk_to");
        }
        var locationName = _binding.ReadMember(location, "NameOrUniqueName") as string ?? "";
        if (!string.Equals(locationName, op.Location, StringComparison.Ordinal))
        {
            ClearControllerIfOwned(player, op);
            return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                "location changed during walk_to (" + op.Location + " -> " + locationName + ")",
                "{\"tileX\":null,\"tileY\":null,\"targetX\":" + op.TargetX + ",\"targetY\":" + op.TargetY + "}");
        }
        if (!TryPlayerTile(player!, out var tileX, out var tileY))
        {
            return null;
        }
        var controller = _binding.FarmerControllerField?.GetValue(player);
        var arrived = tileX == op.TargetX && tileY == op.TargetY;
        if (arrived)
        {
            ClearControllerIfOwned(player, op);
            return ActionOutcome.Success("{\"arrived\":true,\"alreadyThere\":false,\"tileX\":" + tileX +
                                         ",\"tileY\":" + tileY + ",\"fromX\":" + op.StartX + ",\"fromY\":" + op.StartY +
                                         ",\"pathLength\":" + op.PathLength +
                                         ",\"ticks\":" + (tick - op.StartedTick) + "}");
        }
        if (controller == null || !ReferenceEquals(controller, op.Controller))
        {
            ClearControllerIfOwned(player, op);
            return ActionOutcome.Failure(ErrorCodes.ActionFailed,
                "walk_to ended without reaching the target tile (blocked or interrupted)",
                "{\"arrived\":false,\"tileX\":" + tileX + ",\"tileY\":" + tileY +
                ",\"targetX\":" + op.TargetX + ",\"targetY\":" + op.TargetY +
                ",\"fromX\":" + op.StartX + ",\"fromY\":" + op.StartY +
                ",\"pathLength\":" + op.PathLength + ",\"ticks\":" + (tick - op.StartedTick) + "}");
        }
        if (tick >= op.DeadlineTick)
        {
            ClearControllerIfOwned(player, op);
            if (_binding.FarmerControllerField != null)
            {
                _binding.FarmerControllerField.SetValue(player, null);
            }
            return ActionOutcome.Failure(ErrorCodes.ActionTimeout,
                "walk_to did not reach the target before timeout_ticks",
                "{\"arrived\":false,\"tileX\":" + tileX + ",\"tileY\":" + tileY +
                ",\"targetX\":" + op.TargetX + ",\"targetY\":" + op.TargetY +
                ",\"fromX\":" + op.StartX + ",\"fromY\":" + op.StartY +
                ",\"pathLength\":" + op.PathLength + ",\"ticks\":" + (tick - op.StartedTick) + "}");
        }
        return null;
    }

    private void ClearControllerIfOwned(object player, PendingOperation op)
    {
        if (_binding.FarmerControllerField == null)
        {
            return;
        }
        try
        {
            var current = _binding.FarmerControllerField.GetValue(player);
            if (current != null && ReferenceEquals(current, op.Controller))
            {
                _binding.FarmerControllerField.SetValue(player, null);
            }
        }
        catch (Exception)
        {
            // Never let cleanup mask the real result.
        }
    }

    // ------------------------------------------------------------------ validation helpers

    private static bool IsSafeSaveName(string save)
    {
        if (save.Length == 0 || save.Length > 128)
        {
            return false;
        }
        if (save[0] == ' ' || save[save.Length - 1] == ' ')
        {
            return false;
        }
        for (var i = 0; i < save.Length; i++)
        {
            var c = save[i];
            if (c < 0x20 || c == 0x7F || c == '/' || c == '\\' || c == ':')
            {
                return false;
            }
            if (c == '.' && i + 1 < save.Length && save[i + 1] == '.')
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSafeLocationName(string location)
    {
        if (location.Length == 0 || location.Length > 128)
        {
            return false;
        }
        for (var i = 0; i < location.Length; i++)
        {
            var c = location[i];
            if (c < 0x20 || c == 0x7F || c == '/' || c == '\\')
            {
                return false;
            }
        }
        return true;
    }
}
