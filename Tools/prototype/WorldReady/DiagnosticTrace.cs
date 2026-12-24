namespace Phase21.WorldReady;

/// <summary>One ordered observation decoded from the injected target bridge.</summary>
public readonly struct DiagnosticEvent
{
    public DiagnosticEvent(long seq, int kind, long epoch, int threadId, int mode, bool moved,
        bool loaded, int identityKey)
    {
        Seq = seq;
        Kind = kind;
        Epoch = epoch;
        ThreadId = threadId;
        Mode = mode;
        Moved = moved;
        Loaded = loaded;
        IdentityKey = identityKey;
    }

    public long Seq { get; }

    /// <summary>1 reset began, 2 reset completed, 3 load entry, 4 creation, 5 advance, 6 day edge.</summary>
    public int Kind { get; }

    public long Epoch { get; }

    public int ThreadId { get; }

    /// <summary>Game mode, or 63 when the hook has no mode argument.</summary>
    public int Mode { get; }

    public bool Moved { get; }

    public bool Loaded { get; }

    /// <summary>Anonymous identity ordinal; 0 means the reader could not identify the object.</summary>
    public int IdentityKey { get; }
}

/// <summary>One classified trace row. Strings are diagnostic labels, never save data.</summary>
public readonly struct DiagnosticRecord
{
    public DiagnosticRecord(DiagnosticEvent ev, int attemptId, int mainThreadId, string outcome,
        string refusal)
    {
        Seq = ev.Seq;
        Kind = ev.Kind;
        AttemptId = attemptId;
        Epoch = ev.Epoch;
        ThreadId = ev.ThreadId;
        MainThreadId = mainThreadId;
        IdentityKey = ev.IdentityKey;
        Mode = ev.Mode;
        Moved = ev.Moved;
        Loaded = ev.Loaded;
        Outcome = outcome;
        Refusal = refusal;
    }

    public long Seq { get; }

    public int Kind { get; }

    public int AttemptId { get; }

    public long Epoch { get; }

    public int ThreadId { get; }

    public int MainThreadId { get; }

    public int IdentityKey { get; }

    public int Mode { get; }

    public bool Moved { get; }

    public bool Loaded { get; }

    public string Outcome { get; }

    public string Refusal { get; }
}

/// <summary>
/// Host-side classifier for the ordered records emitted by the Phase 2.2-A bridge.
///
/// <para>It deliberately does not know where the game is or what the save is called. It sees only
/// an anonymous identity ordinal, the epoch, the game mode, the <c>MoveNext</c> result, the
/// <c>hasLoadedGame</c> flag and the managed thread id. That is enough to separate a successful
/// handoff from a late/foreign advance, a duplicate completion, a reset/cancel and an ordinary
/// cross-day day edge.</para>
///
/// <para>The trace is a diagnostic instrument, not the public event implementation. Only one
/// attempt can be pending at a time; a second creation supersedes the first. Identity keys are
/// assigned monotonically by the reader and are never reused in one process run.</para>
/// </summary>
public sealed class DiagnosticTrace
{
    public const int MaxAttempts = 254;
    public const int UnknownMode = 63;

    private int _nextAttemptId = 1;
    private int _pendingAttemptId;
    private int _pendingIdentityKey;
    private bool _completed;

    public int MainThreadId { get; private set; }

    public int AttemptsCreated { get; private set; }

    public int SupersededAttempts { get; private set; }

    public int CancelledAttempts { get; private set; }

    public int AcceptedCompletions { get; private set; }

    public int DuplicateCompletions { get; private set; }

    public int ForeignAdvances { get; private set; }

    public int UnknownIdentities { get; private set; }

    public int DayEdges { get; private set; }

    public int InvalidEvents { get; private set; }

    public int AttemptIdentityExhausted { get; private set; }

    public int PendingAttemptId
    {
        get { return _pendingAttemptId; }
    }

    public void SetMainThread(int threadId)
    {
        if (MainThreadId == 0 && threadId != 0)
        {
            MainThreadId = threadId;
        }
    }

    public DiagnosticRecord Process(DiagnosticEvent ev)
    {
        switch (ev.Kind)
        {
            case 1:
                return ResetBegan(ev);
            case 2:
                return Record(ev, _pendingAttemptId, "ResetCompleted", "");
            case 3:
                return WorldLoading(ev);
            case 4:
                return Creation(ev);
            case 5:
                return Advance(ev);
            case 6:
                return DayEdge(ev);
            default:
                InvalidEvents++;
                return Record(ev, _pendingAttemptId, "InvalidKind", "UnknownSignalKind");
        }
    }

    private DiagnosticRecord ResetBegan(DiagnosticEvent ev)
    {
        if (_pendingAttemptId == 0)
        {
            return Record(ev, 0, "ResetBegan", "");
        }

        CancelledAttempts++;
        var cancelled = _pendingAttemptId;
        _pendingAttemptId = 0;
        _pendingIdentityKey = 0;
        _completed = false;
        return Record(ev, cancelled, "ResetCancelledPending", "");
    }

    private DiagnosticRecord WorldLoading(DiagnosticEvent ev)
    {
        if (!ev.Loaded)
        {
            return Record(ev, 0, "NewGameEntry", "NotLoadAttempt");
        }

        if (_pendingAttemptId == 0)
        {
            return Record(ev, 0, "EntryWithoutPending", "NoPendingAttempt");
        }

        if (ev.IdentityKey == 0)
        {
            UnknownIdentities++;
            return Record(ev, _pendingAttemptId, "EntryUnknownIdentity", "MissingAttemptIdentity");
        }

        if (ev.IdentityKey != _pendingIdentityKey)
        {
            return Record(ev, _pendingAttemptId, "EntryIdentityMismatch", "ForeignAttemptIdentity");
        }

        return Record(ev, _pendingAttemptId, "EntryMatchesPending", "");
    }

    private DiagnosticRecord Creation(DiagnosticEvent ev)
    {
        if (ev.IdentityKey == 0)
        {
            UnknownIdentities++;
            _pendingAttemptId = 0;
            _pendingIdentityKey = 0;
            _completed = false;
            return Record(ev, 0, "CreationWithoutIdentity", "MissingAttemptIdentity");
        }

        if (_nextAttemptId > MaxAttempts)
        {
            AttemptIdentityExhausted++;
            _pendingAttemptId = 0;
            _pendingIdentityKey = 0;
            _completed = false;
            return Record(ev, 0, "AttemptIdentityExhausted", "IdentitySpaceExhausted");
        }

        if (_pendingAttemptId != 0)
        {
            SupersededAttempts++;
        }

        var attemptId = _nextAttemptId;
        _nextAttemptId++;
        _pendingAttemptId = attemptId;
        _pendingIdentityKey = ev.IdentityKey;
        _completed = false;
        AttemptsCreated++;
        return Record(ev, attemptId, "AttemptCreated", "");
    }

    private DiagnosticRecord Advance(DiagnosticEvent ev)
    {
        if (_pendingAttemptId == 0)
        {
            return Record(ev, 0, "AdvanceWithoutPending", "NoPendingAttempt");
        }

        if (ev.IdentityKey == 0)
        {
            UnknownIdentities++;
            return Record(ev, _pendingAttemptId, "AdvanceUnknownIdentity", "MissingAttemptIdentity");
        }

        if (ev.IdentityKey != _pendingIdentityKey)
        {
            ForeignAdvances++;
            return Record(ev, _pendingAttemptId, "ForeignAttempt", "ForeignAttemptIdentity");
        }

        if (ev.Moved && ev.Mode == 3 && ev.Loaded)
        {
            if (_completed)
            {
                DuplicateCompletions++;
                return Record(ev, _pendingAttemptId, "DuplicateCompletion", "CompletionAlreadyAccepted");
            }

            _completed = true;
            AcceptedCompletions++;
            return Record(ev, _pendingAttemptId, "CompletionAccepted", "");
        }

        if (ev.Moved && ev.Mode == 0)
        {
            CancelledAttempts++;
            var cancelled = _pendingAttemptId;
            _pendingAttemptId = 0;
            _pendingIdentityKey = 0;
            _completed = false;
            return Record(ev, cancelled, "Cancelled", "TitleMode");
        }

        if (!ev.Moved && ev.Mode != 3)
        {
            var failed = _pendingAttemptId;
            _pendingAttemptId = 0;
            _pendingIdentityKey = 0;
            _completed = false;
            return Record(ev, failed, "LoadFailed", ev.Mode == 9 ? "SelectGameMode" : "LoadEnded");
        }

        return Record(ev, _pendingAttemptId, "InProgress", "");
    }

    private DiagnosticRecord DayEdge(DiagnosticEvent ev)
    {
        DayEdges++;
        if (_pendingAttemptId == 0)
        {
            return Record(ev, 0, "DayEdgeNoAttempt", "");
        }

        if (_completed)
        {
            return Record(ev, _pendingAttemptId, "DayEdgeAfterCompletion", "");
        }

        return Record(ev, _pendingAttemptId, "DayEdgeCannotComplete", "DayEdgeIsNotLoadCompletion");
    }

    private DiagnosticRecord Record(DiagnosticEvent ev, int attemptId, string outcome, string refusal)
    {
        return new DiagnosticRecord(ev, attemptId, MainThreadId, outcome, refusal);
    }
}
