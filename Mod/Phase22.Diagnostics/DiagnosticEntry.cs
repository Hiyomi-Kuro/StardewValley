using System.Reflection;
using System.Text;
using ModFramework.Runtime;
using Phase21.WorldReady;

namespace Phase22.Diagnostics;

/// <summary>
/// Phase 2.2-A device trace reader.
///
/// <para>It is intentionally a normal manifest mod: the loader starts it with the other mods,
/// before the title screen. It subscribes only to the existing <c>Tick</c> event, reads the
/// fixed ring that the explicit diagnostic APK injected into <c>StardewValley.dll</c>, and writes
/// an ordered, anonymous trace to its own package directory.</para>
///
/// <para>It never calls a save event, never reads a save file and never records a save name,
/// character name, raw path or save content. The only identity is an anonymous ordinal assigned
/// by reference equality inside this process; the target bridge never stores the object in text.</para>
/// </summary>
public sealed class DiagnosticEntry : IModEntry
{
    private const string BridgeTypeName = "Phase21.Prototype.WorldReadyBridge, StardewValley";
    private const string TraceFileName = "phase22-trace.txt";
    private const int RingCapacity = 32;
    private const long HeartbeatEveryTicks = 600;

    private readonly DiagnosticTrace _trace = new DiagnosticTrace();
    private readonly StringBuilder _log = new StringBuilder(16384);
    private readonly List<DiagnosticEvent> _buffer = new List<DiagnosticEvent>(RingCapacity);

    private IModContext? _context;
    private IModEvents? _events;
    private string _path = "";
    private Type? _bridge;
    private FieldInfo? _sequence;
    private FieldInfo? _ring;
    private FieldInfo? _identities;
    private FieldInfo? _mainThread;
    private MethodInfo? _setMainThread;
    private DiagnosticRingReader? _reader;
    private FieldInfo? _year;
    private FieldInfo? _season;
    private FieldInfo? _dayOfMonth;
    private MemberInfo? _player;
    private MemberInfo? _location;
    private long _snapshotSeq;
    private int _snapshotAttempt;
    private int _snapshotMode;
    private bool _snapshotLoaded;
    private bool _completionSnapshotPending;
    private bool _daySnapshotPending;
    private bool _completionSnapshotDone;
    private bool _daySnapshotDone;
    private long _ticks;
    private int _readErrors;
    private int _writeErrors;
    private int _bridgeRefusals;
    private bool _bound;
    private bool _mainThreadSet;
    private bool _headerWritten;

    public void Initialize(IModContext context)
    {
        _context = context;
        _path = Path.Combine(context.ModDirectory, TraceFileName);
        _events = context.Events;
        _events.OnTick(OnTick);
    }

    private void OnTick(TickEventArgs args)
    {
        _ticks++;
        if (!_bound && !TryBind())
        {
            return;
        }

        if (!_mainThreadSet && _setMainThread is not null)
        {
            try
            {
                _setMainThread.Invoke(null, new object[] { args.ThreadId });
                _trace.SetMainThread(args.ThreadId);
                _mainThreadSet = true;
            }
            catch (Exception)
            {
                _bridgeRefusals++;
            }
        }

        Drain();
        if (_completionSnapshotPending && !_completionSnapshotDone)
        {
            AppendWorldSnapshot("after_completion");
            _completionSnapshotPending = false;
            _completionSnapshotDone = true;
            Flush();
        }
        else if (_daySnapshotPending && !_daySnapshotDone)
        {
            AppendWorldSnapshot("after_day");
            _daySnapshotPending = false;
            _daySnapshotDone = true;
            Flush();
        }

        if (_ticks == 1 && !_headerWritten)
        {
            AppendHeader();
            _headerWritten = true;
        }

        if (_ticks == 1 || _ticks % HeartbeatEveryTicks == 0)
        {
            AppendHeartbeat();
            Flush();
        }
    }

    private bool TryBind()
    {
        try
        {
            _bridge = Type.GetType(BridgeTypeName, false);
            if (_bridge is null)
            {
                return false;
            }

            _sequence = _bridge.GetField("Seq", BindingFlags.Public | BindingFlags.Static);
            _ring = _bridge.GetField("Ring", BindingFlags.Public | BindingFlags.Static);
            _identities = _bridge.GetField("Identities", BindingFlags.Public | BindingFlags.Static);
            _mainThread = _bridge.GetField("MainThreadId", BindingFlags.Public | BindingFlags.Static);
            _setMainThread = _bridge.GetMethod("SetMainThread",
                BindingFlags.Public | BindingFlags.Static);
            var ring = _ring?.GetValue(null) as long[];
            var identities = _identities?.GetValue(null) as object[];
            if (ring is not null && identities is not null)
            {
                _reader = new DiagnosticRingReader(ring, identities);
            }

            _bound = _sequence is not null && _reader is not null &&
                     _mainThread is not null && _setMainThread is not null;
            if (!_bound)
            {
                _bridgeRefusals++;
            }

            // Optional world snapshot fields. Missing fields are recorded as unknown, never fatal.
            var game = Type.GetType("StardewValley.Game1, StardewValley", false);
            if (game is not null)
            {
                _player = FindStaticMember(game, "player", "_player");
                _location = FindStaticMember(game, "currentLocation", "_currentLocation");
                _year = game.GetField("year", BindingFlags.Public | BindingFlags.Static);
                _season = game.GetField("season", BindingFlags.Public | BindingFlags.Static);
                _dayOfMonth = game.GetField("dayOfMonth", BindingFlags.Public | BindingFlags.Static);
            }

            return _bound;
        }
        catch (Exception)
        {
            _bridgeRefusals++;
            return false;
        }
    }

    private void Drain()
    {
        if (_sequence is null || _reader is null)
        {
            return;
        }

        try
        {
            var published = (long)_sequence.GetValue(null)!;
            if (published <= _reader.NextSequence)
            {
                return;
            }

            _buffer.Clear();
            _reader.Read(published, _buffer);
            foreach (var item in _buffer)
            {
                var record = _trace.Process(item);
                AppendRecord(record);
                if (record.Outcome == "AttemptCreated" || record.Outcome == "ResetCancelledPending")
                {
                    _completionSnapshotPending = false;
                    _daySnapshotPending = false;
                    _completionSnapshotDone = false;
                    _daySnapshotDone = false;
                }

                if (record.Outcome == "CompletionAccepted")
                {
                    _snapshotSeq = record.Seq;
                    _snapshotAttempt = record.AttemptId;
                    _snapshotMode = record.Mode;
                    _snapshotLoaded = record.Loaded;
                    _completionSnapshotPending = true;
                }

                if (record.Outcome == "DayEdgeAfterCompletion")
                {
                    _daySnapshotPending = true;
                }
            }

            if (!_headerWritten)
            {
                AppendHeader();
                _headerWritten = true;
            }

            Flush();
        }
        catch (Exception)
        {
            _readErrors++;
        }
    }

    private void AppendHeader()
    {
        var loaderThread = 0;
        var firstTickThread = 0;
        try
        {
            var snapshot = EventDiagnostics.Capture();
            loaderThread = snapshot.LoaderThreadId;
            firstTickThread = snapshot.FirstTickThreadId;
        }
        catch (Exception)
        {
            _readErrors++;
        }

        _log.Append("P22TRACE|schema=1")
            .Append("|mainTid=").Append(_trace.MainThreadId)
            .Append("|loaderTid=").Append(loaderThread)
            .Append("|firstTickTid=").Append(firstTickThread)
            .Append("|attempts=").Append(_trace.AttemptsCreated)
            .Append("|accepted=").Append(_trace.AcceptedCompletions)
            .Append("|cancelled=").Append(_trace.CancelledAttempts)
            .Append("|superseded=").Append(_trace.SupersededAttempts)
            .Append('\n');
    }

    private void AppendRecord(DiagnosticRecord record)
    {
        _log.Append("R|").Append(record.Seq)
            .Append('|').Append(record.Kind)
            .Append('|').Append(record.AttemptId)
            .Append('|').Append(record.Epoch)
            .Append('|').Append(record.ThreadId)
            .Append('|').Append(record.MainThreadId)
            .Append('|').Append(record.IdentityKey)
            .Append('|').Append(record.Mode)
            .Append('|').Append(record.Moved ? 1 : 0)
            .Append('|').Append(record.Loaded ? 1 : 0)
            .Append('|').Append(record.Outcome)
            .Append('|').Append(record.Refusal)
            .Append('\n');
    }

    private void AppendWorldSnapshot(string phase)
    {
        _log.Append("W|").Append(phase)
            .Append('|').Append(_snapshotSeq)
            .Append('|').Append(_snapshotAttempt)
            .Append('|').Append(_snapshotMode)
            .Append('|').Append(_snapshotLoaded ? 1 : 0)
            .Append('|').Append(ReadField(_player) is null ? 0 : 1)
            .Append('|').Append(ReadField(_location) is null ? 0 : 1)
            .Append('|').Append(ReadInt(_year))
            .Append('|').Append(ReadInt(_season))
            .Append('|').Append(ReadInt(_dayOfMonth))
            .Append('|').Append(_trace.MainThreadId)
            .Append('\n');
    }

    private static MemberInfo? FindStaticMember(Type type, string propertyName, string fieldName)
    {
        var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
        if (property is not null && property.GetGetMethod() is not null)
        {
            return property;
        }

        return type.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static) ??
               type.GetField(propertyName, BindingFlags.NonPublic | BindingFlags.Static);
    }

    private static object? ReadField(MemberInfo? member)
    {
        if (member is null)
        {
            return null;
        }

        try
        {
            return member switch
            {
                FieldInfo field => field.GetValue(null),
                PropertyInfo property => property.GetValue(null),
                _ => null,
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int ReadInt(FieldInfo? field)
    {
        var value = ReadField(field);
        if (value is null)
        {
            return -1;
        }

        try
        {
            return Convert.ToInt32(value);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private void AppendHeartbeat()
    {
        _log.Append("H|").Append(_ticks)
            .Append('|').Append(_trace.MainThreadId)
            .Append('|').Append(_trace.AttemptsCreated)
            .Append('|').Append(_trace.AcceptedCompletions)
            .Append('|').Append(_trace.CancelledAttempts)
            .Append('|').Append(_trace.SupersededAttempts)
            .Append('|').Append(_reader?.Dropped ?? 0)
            .Append('|').Append(_reader?.IdentityCount ?? 0)
            .Append('|').Append(_reader?.IdentityExhausted ?? 0)
            .Append('|').Append(_readErrors)
            .Append('|').Append(_writeErrors)
            .Append('|').Append(_bridgeRefusals)
            .Append('\n');
    }

    private void Flush()
    {
        try
        {
            File.WriteAllText(_path, _log.ToString());
        }
        catch (Exception)
        {
            _writeErrors++;
        }
    }
}
