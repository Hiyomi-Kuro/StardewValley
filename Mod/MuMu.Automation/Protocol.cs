using System.Collections.Generic;

namespace MuMu.Automation;

/// <summary>Protocol constants shared by the in-game bridge and the host CLI.</summary>
internal static class Protocol
{
    internal const int Schema = 2;
    internal const string Name = "mumu-automation/2";
    internal const string ModVersion = "2.1.0";
    internal const int DefaultPollEveryTicks = 4;
    internal const int DefaultStateEveryTicks = 15;
    internal const int MaxCommandBytes = 32 * 1024;
    internal const int MaxExecutedIds = 64;
    internal const int MaxCachedResults = 16;
}

/// <summary>Stable error codes returned in result.code.</summary>
internal static class ErrorCodes
{
    internal const string Ok = "OK";
    internal const string Pending = "PENDING";
    internal const string DuplicateIgnored = "DUPLICATE_IGNORED";
    internal const string DuplicateConflict = "DUPLICATE_CONFLICT";
    internal const string StaleSession = "STALE_SESSION";
    internal const string BadRequest = "BAD_REQUEST";
    internal const string BadArgument = "BAD_ARGUMENT";
    internal const string UnknownAction = "UNKNOWN_ACTION";
    internal const string PreconditionFailed = "PRECONDITION_FAILED";
    internal const string Unsupported = "UNSUPPORTED";
    internal const string GameNotReady = "GAME_NOT_READY";
    internal const string BridgeIncomplete = "BRIDGE_INCOMPLETE";
    internal const string ActionFailed = "ACTION_FAILED";
    internal const string ActionTimeout = "ACTION_TIMEOUT";
    internal const string NotFound = "NOT_FOUND";
    internal const string NoPath = "NO_PATH";
    internal const string LimitExceeded = "LIMIT_EXCEEDED";
    internal const string PersistFailed = "PERSIST_FAILED";
}

internal sealed class ActionOutcome
{
    internal bool Ok { get; private set; }
    internal string Code { get; private set; } = ErrorCodes.Ok;
    internal string Message { get; private set; } = "";
    internal string DataJson { get; private set; } = "{}";
    internal PendingOperation? Pending { get; private set; }

    internal static ActionOutcome Success(string dataJson, string message = "")
    {
        return new ActionOutcome
        {
            Ok = true,
            Code = ErrorCodes.Ok,
            Message = message,
            DataJson = string.IsNullOrEmpty(dataJson) ? "{}" : dataJson,
        };
    }

    internal static ActionOutcome Failure(string code, string message, string dataJson = "{}")
    {
        return new ActionOutcome
        {
            Ok = false,
            Code = code,
            Message = message,
            DataJson = string.IsNullOrEmpty(dataJson) ? "{}" : dataJson,
        };
    }

    internal static ActionOutcome Started(PendingOperation operation)
    {
        return new ActionOutcome
        {
            Ok = true,
            Code = ErrorCodes.Pending,
            Message = "",
            DataJson = "{}",
            Pending = operation,
        };
    }

    internal static ActionOutcome DuplicateIgnored(string dataJson, string message)
    {
        return new ActionOutcome
        {
            Ok = true,
            Code = ErrorCodes.DuplicateIgnored,
            Message = message,
            DataJson = string.IsNullOrEmpty(dataJson) ? "{}" : dataJson,
        };
    }
}

internal sealed class ActionDescriptor
{
    internal string Name = "";
    internal string Category = "";
    internal string Summary = "";
    internal string[] AllowedArgs = new string[0];
    internal bool Supported = true;
    internal string UnsupportedReason = "";
}

/// <summary>Per-action metadata + handler registration. New actions are added by registering
/// one descriptor and (for supported actions) one delegate in GameBridge's constructor.</summary>
internal sealed class ActionRegistration
{
    internal ActionDescriptor Descriptor = new ActionDescriptor();
    internal GameBridge.ActionHandler? Handler;
}

internal sealed class PendingOperation
{
    internal string CommandId = "";
    internal string Action = "";
    internal long StartedTick;
    internal long DeadlineTick;
    internal int TargetX;
    internal int TargetY;
    internal int StartX;
    internal int StartY;
    internal string Location = "";
    internal int PathLength;
    internal object? Controller;
    internal string Extra = "";
    internal int Slot = -1;
    internal int StackBefore;
    internal int HealthBefore = -1;
    internal double StaminaBefore;
    internal string ItemJson = "null";
}

/// <summary>Typed access to the parsed command args object. Unknown keys are rejected before
/// the handler runs using the descriptor's allow-list.</summary>
internal sealed class ArgReader
{
    private readonly Dictionary<string, object?> _args;

    internal ArgReader(Dictionary<string, object?> args)
    {
        _args = args;
    }

    internal bool Has(string key)
    {
        return _args.ContainsKey(key) && _args[key] != null;
    }

    internal bool TryGetString(string key, out string value)
    {
        value = "";
        if (!_args.TryGetValue(key, out var raw) || raw is not string s)
        {
            return false;
        }
        value = s;
        return true;
    }

    internal bool TryGetLong(string key, out long value)
    {
        value = 0;
        if (!_args.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }
        if (raw is long l)
        {
            value = l;
            return true;
        }
        if (raw is int i)
        {
            value = i;
            return true;
        }
        if (raw is JsonNumber n)
        {
            return MiniJson.TryParseLong(n.Raw, out value);
        }
        return false;
    }

    internal bool TryGetDouble(string key, out double value)
    {
        value = 0;
        if (!_args.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }
        if (raw is JsonNumber n)
        {
            return MiniJson.TryParseDouble(n.Raw, out value);
        }
        if (raw is long l)
        {
            value = l;
            return true;
        }
        if (raw is int i)
        {
            value = i;
            return true;
        }
        return false;
    }

    internal bool TryGetBool(string key, out bool value)
    {
        value = false;
        if (!_args.TryGetValue(key, out var raw) || raw is not bool b)
        {
            return false;
        }
        value = b;
        return true;
    }
}
