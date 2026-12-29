using System.Collections.Generic;
using System.Text;
using ModFramework.Runtime;

namespace MuMu.Automation;

/// <summary>
/// Ordinary manifest mod that runs inside the game process.
///
/// It does no game access during <c>Initialize</c>: it only creates its own <c>ipc/</c> directory,
/// loads the persisted command-id ring, writes the static capability catalogue and subscribes to
/// the framework's <c>Tick</c> event. Every state read and every action runs on the game loop
/// thread from the <c>OnTick</c> handler.
///
/// IPC files (inside this mod's package directory, reached by the host only through adb file
/// transfer):
///   ipc/command.json         host -> mod   {"schema":2,"id":"...","action":"...","args":{...}}
///   ipc/result.json          mod  -> host  latest completed command result (id matched by host)
///   ipc/state.json           mod  -> host  latest real game state snapshot (schema 2)
///   ipc/capabilities.json    mod  -> host  static supported/unsupported capability catalogue
///   ipc/executed-ids.txt     mod internal  bounded ring (64) of executed command ids
///
/// There is no screenshot, coordinate, touch event, P/Invoke or native code in this path.
/// </summary>
public sealed class AutomationEntry : IModEntry
{
    private const string IpcDirectoryName = "ipc";
    private const int StateEveryTicks = Protocol.DefaultStateEveryTicks;
    private const int PollEveryTicks = Protocol.DefaultPollEveryTicks;

    private readonly GameBridge _bridge = new GameBridge();
    private readonly List<string> _executedIds = new List<string>();
    private readonly List<CachedResult> _resultCache = new List<CachedResult>();
    private IModContext? _context;
    private string _ipcDirectory = "";
    private string _commandPath = "";
    private string _resultPath = "";
    private string _statePath = "";
    private string _capabilitiesPath = "";
    private string _executedIdsPath = "";
    private string _legacyLastIdPath = "";
    private string _lastCommandId = "";
    private string _sessionId = "";
    private string _lastError = "";
    private string _lastInvalidText = "";
    private string? _pendingResult;
    private PendingOperation? _activeOperation;
    private string _activeCommandId = "";
    private string _activeAction = "";
    private string _lastResultId = "";
    private string _lastResultAction = "";
    private int _commandErrors;
    private int _writeErrors;
    private int _tickFaults;
    private int _duplicateCommands;
    private long _ticks;

    private sealed class CachedResult
    {
        internal string Id = "";
        internal string Action = "";
        internal string Json = "";
    }

    public void Initialize(IModContext context)
    {
        _context = context;
        _ipcDirectory = Path.Combine(context.ModDirectory, IpcDirectoryName);
        _commandPath = Path.Combine(_ipcDirectory, "command.json");
        _resultPath = Path.Combine(_ipcDirectory, "result.json");
        _statePath = Path.Combine(_ipcDirectory, "state.json");
        _capabilitiesPath = Path.Combine(_ipcDirectory, "capabilities.json");
        _executedIdsPath = Path.Combine(_ipcDirectory, "executed-ids.txt");
        _legacyLastIdPath = Path.Combine(_ipcDirectory, "last-command-id.txt");
        _sessionId = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'");

        try
        {
            if (!Directory.Exists(_ipcDirectory))
            {
                Directory.CreateDirectory(_ipcDirectory);
            }
        }
        catch (Exception ex)
        {
            SaturatingIncrement(ref _writeErrors);
            context.Log.Error("ipc directory could not be created (" + ex.GetType().Name + ")");
        }

        LoadExecutedIds();
        try
        {
            if (!TryWriteTextAtomic(_capabilitiesPath, _bridge.CapabilitiesJson()))
            {
                context.Log.Error("capabilities catalogue could not be written");
            }
        }
        catch (Exception ex)
        {
            SaturatingIncrement(ref _writeErrors);
            context.Log.Error("capabilities catalogue failed (" + ex.GetType().Name + ")");
        }

        context.Log.Info("control bridge ready (protocol " + Protocol.Name + ", ipc: command.json/state.json/result.json/capabilities.json)");
        context.Events.OnTick(OnTick);
    }

    private void LoadExecutedIds()
    {
        try
        {
            string? text = null;
            if (File.Exists(_executedIdsPath))
            {
                text = File.ReadAllText(_executedIdsPath);
            }
            else if (File.Exists(_legacyLastIdPath))
            {
                text = File.ReadAllText(_legacyLastIdPath);
            }
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            var lines = text!.Split('\n');
            for (var i = 0; i < lines.Length && _executedIds.Count < Protocol.MaxExecutedIds; i++)
            {
                var id = lines[i].Trim();
                if (IsValidCommandId(id) && !_executedIds.Contains(id))
                {
                    _executedIds.Add(id);
                }
            }
            if (_executedIds.Count > 0)
            {
                _lastCommandId = _executedIds[0];
            }
        }
        catch (Exception)
        {
            // A missing/unreadable ring only reduces cross-restart history; the bridge still runs.
        }
    }

    private void OnTick(TickEventArgs args)
    {
        _ticks = args.TickCount;
        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            SaturatingIncrement(ref _tickFaults);
            if (_tickFaults == 1)
            {
                try
                {
                    _context?.Log.Error("tick fault (" + ex.GetType().Name + ")");
                }
                catch (Exception)
                {
                    // Logging must never reach the game loop.
                }
            }
        }
    }

    private void TickCore()
    {
        if (_pendingResult != null)
        {
            if (TryWriteTextAtomic(_resultPath, _pendingResult))
            {
                _pendingResult = null;
            }
            else
            {
                WriteStateIfDue();
                return;
            }
        }

        if (_activeOperation != null)
        {
            ActionOutcome? outcome;
            try
            {
                outcome = _bridge.AdvanceOperation(_activeOperation, _ticks);
            }
            catch (Exception ex)
            {
                outcome = ActionOutcome.Failure(ErrorCodes.ActionFailed, GameBridge.DescribeException(ex));
            }
            if (outcome != null)
            {
                var op = _activeOperation;
                _activeOperation = null;
                _activeCommandId = "";
                _activeAction = "";
                SafeLog("action=" + op.Action + " completed code=" + outcome.Code + " id=" + op.CommandId);
                FinalizeCommand(op.CommandId, op.Action, outcome, op.StartedTick, false);
            }
            else
            {
                WriteStateIfDue();
                return;
            }
        }

        WriteStateIfDue();

        if (_ticks == 1 || _ticks % PollEveryTicks == 0)
        {
            PollCommand();
        }
    }

    private void WriteStateIfDue()
    {
        if (_ticks == 1 || _ticks % StateEveryTicks == 0)
        {
            WriteState();
        }
    }

    private void PollCommand()
    {
        if (!File.Exists(_commandPath))
        {
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(_commandPath);
        }
        catch (Exception)
        {
            RecordCommandError("command read failed", null);
            return;
        }

        if (text.Length > Protocol.MaxCommandBytes || text.Length > MiniJson.MaxLength)
        {
            RecordCommandError("command too large", text);
            return;
        }

        if (!MiniJson.TryParse(text, out var parsed, out var parseError) ||
            parsed is not Dictionary<string, object?> doc)
        {
            RecordCommandError("invalid command json: " + parseError, text);
            return;
        }

        if (!TryGetString(doc, "id", out var id) || !IsValidCommandId(id))
        {
            RecordCommandError("command requires id (1..128 chars, [A-Za-z0-9._:-])", text);
            return;
        }

        string action;
        if (!TryGetString(doc, "action", out action) || action.Length == 0 || action.Length > 64)
        {
            EmitRejected(id, "", ErrorCodes.BadRequest, "command requires action (1..64 chars)");
            return;
        }
        if (string.Equals(_lastResultId, id, StringComparison.Ordinal) &&
            string.Equals(_lastResultAction, action, StringComparison.Ordinal))
        {
            // The command file still holds the command whose result is already published.
            return;
        }

        // Session-scoped commands: a command written for an earlier game process must never be
        // executed by a newly started process (for example after a crash/force-stop left an
        // unconsumed command.json behind). The host learns sessionId from state.json and echoes
        // it in command.session. Commands without a session field remain accepted for
        // compatibility, but the supplied host always scopes its commands.
        if (doc.TryGetValue("session", out var rawSession) && rawSession != null)
        {
            if (rawSession is not string commandSession || commandSession.Length == 0 || commandSession.Length > 64)
            {
                EmitRejected(id, action, ErrorCodes.BadRequest, "session must be a non-empty string (max 64 chars)");
                return;
            }
            if (!string.Equals(commandSession, _sessionId, StringComparison.Ordinal))
            {
                var stale = ActionOutcome.Failure(ErrorCodes.StaleSession,
                    "command belongs to an earlier game session; it was not executed",
                    "{\"executed\":false,\"commandSession\":" + JsonText.Quote(commandSession) +
                    ",\"currentSession\":" + JsonText.Quote(_sessionId) + "}");
                EmitImmediate(id, action, stale);
                return;
            }
        }

        var schemaOk = false;
        var schema = 0L;
        if (doc.TryGetValue("schema", out var schemaRaw))
        {
            schema = SchemaToLong(schemaRaw);
            schemaOk = schema == 1 || schema == 2;
        }
        if (!schemaOk)
        {
            EmitRejected(id, action, ErrorCodes.BadRequest, "command schema must be 1 or 2");
            return;
        }

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (doc.TryGetValue("args", out var rawArgs) && rawArgs != null)
        {
            if (rawArgs is Dictionary<string, object?> map)
            {
                args = map;
            }
            else
            {
                EmitRejected(id, action, ErrorCodes.BadRequest, "args must be a JSON object");
                return;
            }
        }

        if (_executedIds.Contains(id))
        {
            HandleDuplicate(id, action);
            return;
        }

        // Persist the command id before performing any side effect. If the ring cannot be
        // written, do not run the command at all; the host may retry the same id safely.
        _executedIds.Insert(0, id);
        while (_executedIds.Count > Protocol.MaxExecutedIds)
        {
            _executedIds.RemoveAt(_executedIds.Count - 1);
        }
        if (!TryPersistExecutedIds())
        {
            _executedIds.RemoveAt(0);
            var persistFailure = ActionOutcome.Failure(ErrorCodes.PersistFailed,
                "could not persist the executed-command id ring; command was not executed");
            EmitImmediate(id, action, persistFailure);
            return;
        }

        ActionOutcome outcome;
        try
        {
            outcome = _bridge.Execute(action, args, _ticks);
        }
        catch (Exception ex)
        {
            outcome = ActionOutcome.Failure(ErrorCodes.ActionFailed, GameBridge.DescribeException(ex));
        }

        if (outcome.Pending != null)
        {
            outcome.Pending.CommandId = id;
            outcome.Pending.Action = action;
            outcome.Pending.StartedTick = _ticks;
            _activeOperation = outcome.Pending;
            _activeCommandId = id;
            _activeAction = action;
            _lastCommandId = id;
            try
            {
                _context?.Log.Info("action=" + action + " started id=" + id);
            }
            catch (Exception)
            {
                // Logging must never reach the game loop.
            }
            WriteStateIfDue();
            return;
        }

        FinalizeCommand(id, action, outcome, _ticks, false);
    }

    private void FinalizeCommand(string id, string action, ActionOutcome outcome, long startedTick, bool duplicate)
    {
        _lastCommandId = id;
        var timestamp = DateTimeOffset.Now.ToString("O");
        var stateJson = CaptureState(timestamp);
        var result = BuildResult(id, action, outcome, startedTick, timestamp, stateJson, duplicate);
        CacheResult(id, action, result);
        _lastResultId = id;
        _lastResultAction = action;
        if (!TryWriteTextAtomic(_resultPath, result))
        {
            _pendingResult = result;
        }
        try
        {
            _context?.Log.Info("action=" + action + " ok=" + JsonText.Bool(outcome.Ok) +
                               " code=" + outcome.Code + " id=" + id);
        }
        catch (Exception)
        {
            // Never let logging affect the game loop.
        }
    }

    private void EmitRejected(string id, string action, string code, string message)
    {
        RecordCommandError(message, null);
        EmitImmediate(id, action, ActionOutcome.Failure(code, message));
    }

    private void EmitImmediate(string id, string action, ActionOutcome outcome)
    {
        _lastCommandId = id;
        var timestamp = DateTimeOffset.Now.ToString("O");
        var stateJson = CaptureState(timestamp);
        var result = BuildResult(id, action, outcome, _ticks, timestamp, stateJson, false);
        _lastResultId = id;
        _lastResultAction = action;
        if (!TryWriteTextAtomic(_resultPath, result))
        {
            _pendingResult = result;
        }
    }

    private void HandleDuplicate(string id, string action)
    {
        CachedResult? cached = null;
        for (var i = 0; i < _resultCache.Count; i++)
        {
            if (string.Equals(_resultCache[i].Id, id, StringComparison.Ordinal))
            {
                cached = _resultCache[i];
                break;
            }
        }
        if (string.Equals(_lastResultId, id, StringComparison.Ordinal) &&
            string.Equals(_lastResultAction, action, StringComparison.Ordinal))
        {
            // The command file still holds the command whose result is already published in
            // result.json. Idle polling must not rewrite files or inflate duplicate counters.
            return;
        }
        SaturatingIncrement(ref _duplicateCommands);
        if (cached != null)
        {
            string result;
            if (string.Equals(cached.Action, action, StringComparison.Ordinal))
            {
                // Exact original result (with its original state snapshot) is re-emitted; the
                // command body is never executed a second time.
                result = cached.Json;
            }
            else
            {
                var conflict = ActionOutcome.Failure(ErrorCodes.DuplicateConflict,
                    "command id was already executed with a different action (" + cached.Action + ")",
                    "{\"duplicate\":true,\"executed\":false,\"originalAction\":" + JsonText.Quote(cached.Action) +
                    ",\"requestedAction\":" + JsonText.Quote(action) + "}");
                result = BuildResult(id, action, conflict, _ticks, DateTimeOffset.Now.ToString("O"), CaptureState(DateTimeOffset.Now.ToString("O")), true);
            }
            if (!TryWriteTextAtomic(_resultPath, result))
            {
                _pendingResult = result;
            }
            _lastResultId = id;
            _lastResultAction = action;
            return;
        }
        var duplicate = ActionOutcome.DuplicateIgnored(
            "{\"duplicate\":true,\"executed\":false}",
            "command id was already executed earlier; it was not executed again");
        var fresh = BuildResult(id, action, duplicate, _ticks, DateTimeOffset.Now.ToString("O"), CaptureState(DateTimeOffset.Now.ToString("O")), true);
        if (!TryWriteTextAtomic(_resultPath, fresh))
        {
            _pendingResult = fresh;
        }
        _lastResultId = id;
        _lastResultAction = action;
    }

    private void CacheResult(string id, string action, string json)
    {
        for (var i = 0; i < _resultCache.Count; i++)
        {
            if (string.Equals(_resultCache[i].Id, id, StringComparison.Ordinal))
            {
                _resultCache.RemoveAt(i);
                break;
            }
        }
        _resultCache.Insert(0, new CachedResult { Id = id, Action = action, Json = json });
        while (_resultCache.Count > Protocol.MaxCachedResults)
        {
            _resultCache.RemoveAt(_resultCache.Count - 1);
        }
    }

    private string CaptureState(string timestamp)
    {
        return _bridge.CaptureStateJson(_ticks, timestamp, _sessionId,
            _context?.ModVersion ?? Protocol.ModVersion, _context?.GameVersion ?? "unknown",
            _commandErrors, _tickFaults, _writeErrors, _duplicateCommands, _lastCommandId, _lastError);
    }

    private void WriteState()
    {
        var stateJson = CaptureState(DateTimeOffset.Now.ToString("O"));
        TryWriteTextAtomic(_statePath, stateJson);
    }

    private bool TryPersistExecutedIds()
    {
        var sb = new StringBuilder(2048);
        for (var i = 0; i < _executedIds.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }
            sb.Append(_executedIds[i]);
        }
        return TryWriteTextAtomic(_executedIdsPath, sb.ToString());
    }

    private bool TryWriteTextAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        try
        {
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, true);
            return true;
        }
        catch (Exception ex)
        {
            SaturatingIncrement(ref _writeErrors);
            if (_writeErrors == 1)
            {
                try
                {
                    _context?.Log.Error("ipc write failed (" + ex.GetType().Name + ")");
                }
                catch (Exception)
                {
                    // Ignore logging failures.
                }
            }
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch (Exception)
            {
                // A stale .tmp file is harmless; the next write replaces it.
            }
            return false;
        }
    }

    private void RecordCommandError(string message, string? source)
    {
        _lastError = message;
        if (source == null || !string.Equals(source, _lastInvalidText, StringComparison.Ordinal))
        {
            _lastInvalidText = source ?? message;
            SaturatingIncrement(ref _commandErrors);
        }
    }

    private void SafeLog(string message)
    {
        try
        {
            _context?.Log.Info(message);
        }
        catch (Exception)
        {
            // Logging must never affect the game loop.
        }
    }

    private string BuildResult(string id, string action, ActionOutcome outcome, long startedTick, string timestamp,
        string stateJson, bool duplicate)
    {
        var sb = new StringBuilder(4096);
        sb.Append("{\"schema\":").Append(Protocol.Schema.ToString());
        sb.Append(",\"protocol\":").Append(JsonText.Quote(Protocol.Name));
        sb.Append(",\"id\":").Append(JsonText.Quote(id));
        sb.Append(",\"action\":").Append(JsonText.Quote(action));
        sb.Append(",\"ok\":").Append(JsonText.Bool(outcome.Ok));
        sb.Append(",\"code\":").Append(JsonText.Quote(outcome.Code));
        sb.Append(",\"message\":").Append(JsonText.Quote(outcome.Message));
        sb.Append(",\"data\":").Append(outcome.DataJson.Length == 0 ? "{}" : outcome.DataJson);
        sb.Append(",\"duplicate\":").Append(JsonText.Bool(duplicate));
        sb.Append(",\"startedTick\":").Append(startedTick.ToString());
        sb.Append(",\"tick\":").Append(_ticks.ToString());
        sb.Append(",\"completedAt\":").Append(JsonText.Quote(timestamp));
        sb.Append(",\"state\":").Append(stateJson.Length == 0 ? "null" : stateJson);
        sb.Append('}');
        return sb.ToString();
    }

    private static bool IsValidCommandId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128)
        {
            return false;
        }
        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                     c == '-' || c == '_' || c == '.' || c == ':';
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    private static long SchemaToLong(object? raw)
    {
        if (raw is long l) return l;
        if (raw is int i) return i;
        if (raw is JsonNumber n)
        {
            return MiniJson.TryParseLong(n.Raw, out var parsed) ? parsed : long.MinValue;
        }
        return long.MinValue;
    }

    private static bool TryGetString(Dictionary<string, object?> doc, string key, out string value)
    {
        value = "";
        if (!doc.TryGetValue(key, out var raw) || raw is not string text)
        {
            return false;
        }
        value = text;
        return true;
    }

    private static void SaturatingIncrement(ref int counter)
    {
        if (counter < int.MaxValue)
        {
            counter++;
        }
    }
}
