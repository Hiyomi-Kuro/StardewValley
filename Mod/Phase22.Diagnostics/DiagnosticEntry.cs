using System.Reflection;
using System.Text;
using ModFramework.Runtime;
using Phase21.WorldReady;

namespace Phase22.Diagnostics;

/// <summary>
/// Phase 2.2-B2 device trace reader (schema 2).
///
/// <para>It is intentionally a normal manifest mod: the loader starts it with the other mods,
/// before the title screen. It subscribes only to the existing <c>Tick</c> event, reads the
/// fixed ring that the explicit diagnostic APK injected into <c>StardewValley.dll</c>, runs the
/// bounded attempt state machine shared with host tests, and writes an ordered anonymous trace
/// to its own package directory.</para>
///
/// <para>It never calls a save event, never reads a save file and never records a save name,
/// character name, farm name, raw path or save content. The only identity is an anonymous
/// ordinal assigned by reference equality inside this process; the target bridge never stores
/// the object in text. The reader owns only a fixed number of records/snapshots and never lets
/// its in-memory trace grow without bound.</para>
/// </summary>
public sealed class DiagnosticEntry : IModEntry
{
    private const string BridgeTypeName = "Phase21.Prototype.WorldReadyBridge, StardewValley";
    private const string TraceFileName = "phase22-trace.txt";
    private const int RingCapacity = 32;
    private const int RecordCapacity = 4096;
    private const int FlushIntervalTicks = 60;
    private const long HeartbeatEveryTicks = 600;

    private struct WorldSnapshot
    {
        public bool Present;
        public string Phase;
        public long Seq;
        public int Attempt;
        public int Mode;
        public bool Loaded;
        public int Player;
        public int Location;
        public int Year;
        public int Season;
        public int Day;
        public int MainTid;
        public int CurrentTid;
    }

    private readonly DiagnosticTrace _trace = new DiagnosticTrace();
    private readonly StringBuilder _log = new StringBuilder(16384);
    private readonly List<DiagnosticEvent> _buffer = new List<DiagnosticEvent>(RingCapacity);
    private readonly DiagnosticRecord[] _records = new DiagnosticRecord[RecordCapacity];

    private IModContext? _context;
    private IModEvents? _events;
    private string _path = "";
    private Type? _bridge;
    private FieldInfo? _sequence;
    private FieldInfo? _ring;
    private FieldInfo? _identities;
    private FieldInfo? _mainThread;
    private FieldInfo? _recordFaults;
    private MethodInfo? _setMainThread;
    private object? _syncRoot;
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
    private WorldSnapshot _completionSnapshot;
    private WorldSnapshot _daySnapshot;
    private long _ticks;
    private int _storedRecords;
    private int _logDropped;
    private int _readErrors;
    private int _writeErrors;
    private int _bridgeRefusals;
    private int _lastTickThreadId;
    private bool _bound;
    private bool _mainThreadSet;
    private bool _dirty;
    private bool _important;

    public void Initialize(IModContext context)
    {
        _context = context;
        _path = Path.Combine(context.ModDirectory, TraceFileName);
        _events = context.Events;
        _events.OnTick(OnTick);
    }

    private void OnTick(TickEventArgs args)
    {
        try
        {
            TickCore(args);
        }
        catch (Exception)
        {
            // Diagnostic failures never propagate into the game loop or Mod Framework.
            SaturatingIncrement(ref _readErrors);
        }
    }

    private void TickCore(TickEventArgs args)
    {
        _ticks++;
        _lastTickThreadId = args.ThreadId;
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
                SaturatingIncrement(ref _bridgeRefusals);
            }
        }

        Drain();
        if (_completionSnapshotPending && !_completionSnapshotDone)
        {
            _completionSnapshot = CaptureSnapshot("after_completion");
            _completionSnapshotPending = false;
            _completionSnapshotDone = true;
            _dirty = true;
            _important = true;
        }
        else if (_daySnapshotPending && !_daySnapshotDone)
        {
            _daySnapshot = CaptureSnapshot("after_day");
            _daySnapshotPending = false;
            _daySnapshotDone = true;
            _dirty = true;
            _important = true;
        }

        var heartbeatDue = _ticks == 1 || _ticks % HeartbeatEveryTicks == 0;
        var intervalDue = _ticks % FlushIntervalTicks == 0;
        if (heartbeatDue || (_dirty && (_important || intervalDue)))
        {
            Flush();
            _dirty = false;
            _important = false;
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
            _recordFaults = _bridge.GetField("RecordFaults", BindingFlags.Public | BindingFlags.Static);
            _setMainThread = _bridge.GetMethod("SetMainThread",
                BindingFlags.Public | BindingFlags.Static);
            var syncField = _bridge.GetField("SyncRoot", BindingFlags.Public | BindingFlags.Static);
            _syncRoot = syncField?.GetValue(null);
            var ring = _ring?.GetValue(null) as long[];
            var identities = _identities?.GetValue(null) as object[];
            if (ring is not null && identities is not null)
            {
                _reader = new DiagnosticRingReader(ring, identities);
            }

            _bound = _sequence is not null && _reader is not null &&
                     _mainThread is not null && _setMainThread is not null &&
                     _syncRoot is not null && _recordFaults is not null;
            if (!_bound)
            {
                SaturatingIncrement(ref _bridgeRefusals);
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
            SaturatingIncrement(ref _bridgeRefusals);
            return false;
        }
    }

    private void Drain()
    {
        if (_sequence is null || _reader is null || _syncRoot is null)
        {
            return;
        }

        try
        {
            _buffer.Clear();
            var haveNew = false;
            lock (_syncRoot)
            {
                // The target bridge uses the same monitor for Seq/Ring/Identities updates.
                // Holding it while copying at most 32 entries prevents a torn slot read.
                var published = (long)_sequence.GetValue(null)!;
                if (published > _reader.NextSequence)
                {
                    _reader.Read(published, _buffer);
                    haveNew = _buffer.Count > 0;
                }
            }

            if (!haveNew)
            {
                return;
            }

            foreach (var item in _buffer)
            {
                var record = _trace.Process(item);
                AppendRecord(record);
                _dirty = true;
                if (record.Outcome != "InProgress")
                {
                    _important = true;
                }

                if (record.Outcome == "AttemptCreated" ||
                    record.Outcome == "ResetCancelledPending" ||
                    record.Outcome == "ResetBegan" ||
                    record.Outcome == "Cancelled" ||
                    record.Outcome == "LoadFailed")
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
        }
        catch (Exception)
        {
            SaturatingIncrement(ref _readErrors);
        }
    }

    private void AppendRecord(DiagnosticRecord record)
    {
        if (_storedRecords < _records.Length)
        {
            _records[_storedRecords] = record;
            _storedRecords++;
            return;
        }

        // The trace is a fixed-capacity diagnostic window. Overflow is explicit and invalidates
        // acceptance; the old record is never silently overwritten and memory never grows.
        SaturatingIncrement(ref _logDropped);
    }

    private WorldSnapshot CaptureSnapshot(string phase)
    {
        return new WorldSnapshot
        {
            Present = true,
            Phase = phase,
            Seq = _snapshotSeq,
            Attempt = _snapshotAttempt,
            Mode = _snapshotMode,
            Loaded = _snapshotLoaded,
            Player = ReadField(_player) is null ? 0 : 1,
            Location = ReadField(_location) is null ? 0 : 1,
            Year = ReadInt(_year),
            Season = ReadInt(_season),
            Day = ReadInt(_dayOfMonth),
            MainTid = _trace.MainThreadId,
            CurrentTid = _lastTickThreadId,
        };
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
            SaturatingIncrement(ref _readErrors);
        }

        _log.Append("P22TRACE|schema=2")
            .Append("|mainTid=").Append(_trace.MainThreadId)
            .Append("|loaderTid=").Append(loaderThread)
            .Append("|firstTickTid=").Append(firstTickThread)
            .Append("|attempts=").Append(_trace.AttemptsCreated)
            .Append("|accepted=").Append(_trace.AcceptedCompletions)
            .Append("|cancelled=").Append(_trace.CancelledAttempts)
            .Append("|superseded=").Append(_trace.SupersededAttempts)
            .Append('\n');
    }

    private void AppendRecordText(DiagnosticRecord record)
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
            .Append('|').Append(DiagnosticTrace.StateName(record.State))
            .Append('\n');
    }

    private void AppendWorldSnapshot(WorldSnapshot snapshot)
    {
        _log.Append("W|").Append(snapshot.Phase)
            .Append('|').Append(snapshot.Seq)
            .Append('|').Append(snapshot.Attempt)
            .Append('|').Append(snapshot.Mode)
            .Append('|').Append(snapshot.Loaded ? 1 : 0)
            .Append('|').Append(snapshot.Player)
            .Append('|').Append(snapshot.Location)
            .Append('|').Append(snapshot.Year)
            .Append('|').Append(snapshot.Season)
            .Append('|').Append(snapshot.Day)
            .Append('|').Append(snapshot.MainTid)
            .Append('|').Append(snapshot.CurrentTid)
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

    private int BridgeRecordFaults()
    {
        var value = ReadInt(_recordFaults);
        return value < 0 ? 0 : value;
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
            .Append('|').Append(_logDropped)
            .Append('|').Append(BridgeRecordFaults())
            .Append('|').Append(_trace.DuplicateCreations)
            .Append('|').Append(_trace.WrongThreadAdvances)
            .Append('|').Append(_trace.StaleAttemptAdvances)
            .Append('|').Append(_trace.FailedAttempts)
            .Append('|').Append(_trace.UnknownTransitions)
            .Append('\n');
    }

    private void Flush()
    {
        try
        {
            _log.Clear();
            AppendHeader();
            for (var i = 0; i < _storedRecords; i++)
            {
                AppendRecordText(_records[i]);
            }

            if (_completionSnapshot.Present)
            {
                AppendWorldSnapshot(_completionSnapshot);
            }

            if (_daySnapshot.Present)
            {
                AppendWorldSnapshot(_daySnapshot);
            }

            AppendHeartbeat();
            File.WriteAllText(_path, _log.ToString());
        }
        catch (Exception)
        {
            SaturatingIncrement(ref _writeErrors);
        }
    }

    private static void SaturatingIncrement(ref int counter)
    {
        if (counter < int.MaxValue)
        {
            counter++;
        }
    }
}
