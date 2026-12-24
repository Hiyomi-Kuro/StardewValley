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

/// <summary>Strict states of one classifier-recognized load attempt.</summary>
public enum AttemptState
{
    /// <summary>Not an attempt-owned record (global reset/heartbeat/unknown control signal).</summary>
    NONE = 0,

    /// <summary>Transient state between accepting a new object and registering its identity.</summary>
    CREATED = 1,

    /// <summary>Registered; owns the active pending slot and may advance.</summary>
    REGISTERED = 2,

    /// <summary>The registered enumerator has been driven successfully at least once.</summary>
    ADVANCING = 3,

    /// <summary>Completed exactly once by its own identity on the game-loop thread.</summary>
    COMPLETED = 4,

    /// <summary>Invalidated by reset or an explicit title-mode cancellation; never completes.</summary>
    CANCELLED = 5,

    /// <summary>A newer attempt took the pending slot; this identity is permanently stale.</summary>
    SUPERSEDED = 6,

    /// <summary>A failure/end edge was observed; never reclassified as success.</summary>
    FAILED = 7,

    /// <summary>The evidence is incomplete or inconsistent; never eligible to complete.</summary>
    UNKNOWN = 8,
}

/// <summary>One classified trace row. Strings are diagnostic labels, never save data.</summary>
public readonly struct DiagnosticRecord
{
    public DiagnosticRecord(DiagnosticEvent ev, int attemptId, int mainThreadId,
        AttemptState state, string outcome, string refusal)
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
        State = state;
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

    public AttemptState State { get; }

    public string Outcome { get; }

    public string Refusal { get; }
}

/// <summary>
/// Host-side, bounded state machine for the ordered records emitted by the Phase 2.2-A/B
/// diagnostic bridge.
///
/// <para>The target bridge transports the actual enumerator reference captured in a local at
/// the creation point (and the local read by the advance point). <see cref="DiagnosticRingReader"/>
/// assigns a monotonic anonymous key to each reference without reuse. This classifier assigns
/// a monotonic attempt id once, at creation, and links it to that identity key through a
/// fixed-size table. No decision is made from a global loader reference except the explicitly
/// non-owning load-entry observation.</para>
///
/// <para>An attempt can complete only from REGISTERED/ADVANCING, only with its own identity,
/// only on the recorded game-loop thread, only when MoveNext returned true in mode 3 with
/// hasLoadedGame=true, and only while its creation epoch is unchanged. COMPLETED, CANCELLED,
/// SUPERSEDED, FAILED and UNKNOWN are terminal. A new creation supersedes only a still-active
/// previous attempt. Reset cancels only the currently active non-terminal attempt at its
/// ordered point in the trace; later creations are not touched. Creation during an unfinished
/// reset is recorded as UNKNOWN and cannot complete.</para>
/// </summary>
public sealed class DiagnosticTrace
{
    public const int MaxAttempts = 254;
    public const int MaxIdentityKeys = 255;
    public const int UnknownMode = 63;

    private struct AttemptSlot
    {
        public int AttemptId;
        public int IdentityKey;
        public long Epoch;
        public AttemptState State;
    }

    private readonly AttemptSlot[] _attempts = new AttemptSlot[MaxAttempts + 1];
    private readonly int[] _identityToAttempt = new int[MaxIdentityKeys + 1];
    private int _nextAttemptId = 1;
    private int _activeAttemptId;
    private int _resetDepth;

    public int MainThreadId { get; private set; }

    public int AttemptsCreated { get; private set; }

    public int SupersededAttempts { get; private set; }

    public int CancelledAttempts { get; private set; }

    public int AcceptedCompletions { get; private set; }

    public int DuplicateCompletions { get; private set; }

    public int ForeignAdvances { get; private set; }

    public int StaleAttemptAdvances { get; private set; }

    public int WrongThreadAdvances { get; private set; }

    public int UnknownIdentities { get; private set; }

    public int DuplicateCreations { get; private set; }

    public int UnknownTransitions { get; private set; }

    public int FailedAttempts { get; private set; }

    public int DayEdges { get; private set; }

    public int InvalidEvents { get; private set; }

    public int AttemptIdentityExhausted { get; private set; }

    public int ResetBeginnings { get; private set; }

    public int ResetCompletions { get; private set; }

    public bool ResetInProgress
    {
        get { return _resetDepth > 0; }
    }

    /// <summary>Latest attempt id, including a completed one kept for the following day edge.</summary>
    public int ActiveAttemptId
    {
        get { return _activeAttemptId; }
    }

    /// <summary>Only a non-terminal active attempt is pending; terminal ones never return here.</summary>
    public int PendingAttemptId
    {
        get
        {
            if (_activeAttemptId == 0)
            {
                return 0;
            }

            var state = _attempts[_activeAttemptId].State;
            return state == AttemptState.REGISTERED || state == AttemptState.ADVANCING ||
                   state == AttemptState.CREATED
                ? _activeAttemptId
                : 0;
        }
    }

    public void SetMainThread(int threadId)
    {
        if (MainThreadId == 0 && threadId != 0)
        {
            MainThreadId = threadId;
        }
    }

    public bool TryGetAttemptState(int attemptId, out AttemptState state)
    {
        if (attemptId > 0 && attemptId <= MaxAttempts && _attempts[attemptId].AttemptId == attemptId)
        {
            state = _attempts[attemptId].State;
            return true;
        }

        state = AttemptState.NONE;
        return false;
    }

    public static string StateName(AttemptState state)
    {
        switch (state)
        {
            case AttemptState.NONE:
                return "NONE";
            case AttemptState.CREATED:
                return "CREATED";
            case AttemptState.REGISTERED:
                return "REGISTERED";
            case AttemptState.ADVANCING:
                return "ADVANCING";
            case AttemptState.COMPLETED:
                return "COMPLETED";
            case AttemptState.CANCELLED:
                return "CANCELLED";
            case AttemptState.SUPERSEDED:
                return "SUPERSEDED";
            case AttemptState.FAILED:
                return "FAILED";
            case AttemptState.UNKNOWN:
                return "UNKNOWN";
            default:
                return "UNKNOWN";
        }
    }

    public DiagnosticRecord Process(DiagnosticEvent ev)
    {
        switch (ev.Kind)
        {
            case 1:
                return ResetBegan(ev);
            case 2:
                return ResetCompleted(ev);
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
                return RecordState(ev, 0, AttemptState.UNKNOWN, "InvalidKind", "UnknownSignalKind");
        }
    }

    private DiagnosticRecord ResetBegan(DiagnosticEvent ev)
    {
        ResetBeginnings++;
        var cancelled = 0;
        if (_resetDepth == 0 && _activeAttemptId != 0)
        {
            var active = _activeAttemptId;
            var state = _attempts[active].State;
            if (IsPending(state))
            {
                _attempts[active].State = AttemptState.CANCELLED;
                CancelledAttempts++;
                cancelled = active;
            }

            // A completed/failed attempt is already terminal. Reset merely drops the pointer;
            // it must never turn a completed attempt into a cancellation or touch a later one.
            _activeAttemptId = 0;
        }

        if (_resetDepth < 255)
        {
            _resetDepth++;
        }

        if (cancelled != 0)
        {
            return Record(ev, cancelled, "ResetCancelledPending", "");
        }

        return RecordState(ev, 0, AttemptState.NONE, "ResetBegan", "");
    }

    private DiagnosticRecord ResetCompleted(DiagnosticEvent ev)
    {
        ResetCompletions++;
        if (_resetDepth > 0)
        {
            _resetDepth--;
        }

        return RecordState(ev, 0, AttemptState.NONE, "ResetCompleted", "");
    }

    private DiagnosticRecord WorldLoading(DiagnosticEvent ev)
    {
        // This hook is deliberately observation-only. The game method has no argument or
        // closure carrying the load attempt, so the caller task cannot be attributed here.
        // The record may observe which registered loader is currently in the field, but it
        // never mutates the active attempt, pending state, epoch or completion latch.
        if (!ev.Loaded)
        {
            return RecordState(ev, 0, AttemptState.NONE, "NewGameEntry", "NotLoadAttempt");
        }

        if (ev.IdentityKey == 0 || ev.IdentityKey > MaxIdentityKeys)
        {
            UnknownIdentities++;
            return RecordState(ev, 0, AttemptState.UNKNOWN, "EntryUnknownIdentity",
                "MissingAttemptIdentity");
        }

        var observedAttempt = FindAttempt(ev.IdentityKey);
        if (observedAttempt == 0)
        {
            return RecordState(ev, 0, AttemptState.UNKNOWN, "EntryWithoutPending",
                "NoRegisteredLoaderIdentity");
        }

        var state = _attempts[observedAttempt].State;
        if (_activeAttemptId == 0 || !IsPending(_attempts[_activeAttemptId].State))
        {
            return RecordState(ev, observedAttempt, state, "EntryWithoutPending",
                "NoPendingAttempt");
        }

        if (observedAttempt != _activeAttemptId)
        {
            return RecordState(ev, observedAttempt, state, "EntryIdentityMismatch",
                "ForeignAttemptIdentity");
        }

        if (ev.Epoch != _attempts[observedAttempt].Epoch)
        {
            return RecordState(ev, observedAttempt, state, "EntryIdentityMismatch",
                "ForeignAttemptEpoch");
        }

        return Record(ev, observedAttempt, "EntryMatchesPending", "");
    }

    private DiagnosticRecord Creation(DiagnosticEvent ev)
    {
        if (ev.IdentityKey == 0 || ev.IdentityKey > MaxIdentityKeys)
        {
            UnknownIdentities++;
            return RecordState(ev, 0, AttemptState.UNKNOWN, "CreationWithoutIdentity",
                "MissingAttemptIdentity");
        }

        var existing = FindAttempt(ev.IdentityKey);
        if (existing != 0)
        {
            // A persistent identity is never re-registered under a new attempt id. This also
            // makes an old reference that somehow reappears unable to acquire fresh ownership.
            DuplicateCreations++;
            return Record(ev, existing, "DuplicateCreation", "IdentityAlreadyRegistered");
        }

        if (_nextAttemptId > MaxAttempts)
        {
            AttemptIdentityExhausted++;
            if (_activeAttemptId != 0 && IsPending(_attempts[_activeAttemptId].State))
            {
                _attempts[_activeAttemptId].State = AttemptState.UNKNOWN;
                UnknownTransitions++;
                _activeAttemptId = 0;
            }
            return RecordState(ev, 0, AttemptState.UNKNOWN, "AttemptIdentityExhausted",
                "IdentitySpaceExhausted");
        }

        var attemptId = _nextAttemptId;
        _nextAttemptId++;
        _identityToAttempt[ev.IdentityKey] = attemptId;
        _attempts[attemptId].AttemptId = attemptId;
        _attempts[attemptId].IdentityKey = ev.IdentityKey;
        _attempts[attemptId].Epoch = ev.Epoch;
        _attempts[attemptId].State = AttemptState.CREATED;
        AttemptsCreated++;

        if (_resetDepth > 0)
        {
            // A creation inside an unfinished reset has no provable epoch relation. Keep its
            // persistent identity mapping, but mark it UNKNOWN and never make it active.
            _attempts[attemptId].State = AttemptState.UNKNOWN;
            UnknownTransitions++;
            return Record(ev, attemptId, "AttemptCreatedDuringReset", "ResetInProgress");
        }

        var previous = _activeAttemptId;
        if (previous != 0)
        {
            var previousState = _attempts[previous].State;
            if (IsPending(previousState))
            {
                _attempts[previous].State = AttemptState.SUPERSEDED;
                SupersededAttempts++;
            }
        }

        _attempts[attemptId].State = AttemptState.REGISTERED;
        _activeAttemptId = attemptId;
        return Record(ev, attemptId, "AttemptCreated", "");
    }

    private DiagnosticRecord Advance(DiagnosticEvent ev)
    {
        if (ev.IdentityKey == 0 || ev.IdentityKey > MaxIdentityKeys)
        {
            UnknownIdentities++;
            return RecordState(ev, 0, AttemptState.UNKNOWN, "AdvanceUnknownIdentity",
                "MissingAttemptIdentity");
        }

        var attemptId = FindAttempt(ev.IdentityKey);
        if (attemptId == 0)
        {
            ForeignAdvances++;
            if (_activeAttemptId != 0)
            {
                return Record(ev, _activeAttemptId, "ForeignAttempt", "UnregisteredLoaderIdentity");
            }

            return RecordState(ev, 0, AttemptState.UNKNOWN, "AdvanceWithoutPending",
                "NoPendingAttempt");
        }

        var state = _attempts[attemptId].State;
        if (state == AttemptState.CREATED || state == AttemptState.UNKNOWN)
        {
            UnknownTransitions++;
            return Record(ev, attemptId, "AdvanceFromUnknownState", "AttemptStateNotAdvanceable");
        }

        if (state == AttemptState.COMPLETED)
        {
            if (IsSuccessShape(ev))
            {
                DuplicateCompletions++;
                return Record(ev, attemptId, "DuplicateCompletion", "CompletionAlreadyAccepted");
            }

            return Record(ev, attemptId, "AdvanceAfterCompletion", "AttemptAlreadyCompleted");
        }

        if (!IsPending(state) || attemptId != _activeAttemptId)
        {
            if (_activeAttemptId == 0 && IsTerminal(state))
            {
                return Record(ev, attemptId, "AdvanceWithoutPending", "NoPendingAttempt");
            }

            StaleAttemptAdvances++;
            ForeignAdvances++;
            return Record(ev, attemptId, "ForeignAttempt", StateRefusal(state));
        }

        if (MainThreadId == 0)
        {
            WrongThreadAdvances++;
            return Record(ev, attemptId, "WrongThreadAdvance", "MainThreadUnknown");
        }

        if (ev.ThreadId != MainThreadId)
        {
            WrongThreadAdvances++;
            return Record(ev, attemptId, "WrongThreadAdvance", "AdvanceOnNonMainThread");
        }

        if (ev.Epoch != _attempts[attemptId].Epoch)
        {
            // An advance carrying another epoch cannot be related to the active creation.
            // Fail closed: invalidate this attempt and leave no pending id.
            _attempts[attemptId].State = AttemptState.UNKNOWN;
            UnknownTransitions++;
            _activeAttemptId = 0;
            return Record(ev, attemptId, "StaleEpochAdvance", "ResetEpochChanged");
        }

        if (ev.Moved)
        {
            if (ev.Mode == 3)
            {
                if (!ev.Loaded)
                {
                    _attempts[attemptId].State = AttemptState.FAILED;
                    FailedAttempts++;
                    _activeAttemptId = 0;
                    return Record(ev, attemptId, "LoadFailed", "CompletionWithoutLoadedGame");
                }

                // REGISTERED/ADVANCING -> COMPLETED, exactly once for this identity.
                _attempts[attemptId].State = AttemptState.ADVANCING;
                _attempts[attemptId].State = AttemptState.COMPLETED;
                AcceptedCompletions++;
                return Record(ev, attemptId, "CompletionAccepted", "");
            }

            if (ev.Mode == 0)
            {
                _attempts[attemptId].State = AttemptState.CANCELLED;
                CancelledAttempts++;
                _activeAttemptId = 0;
                return Record(ev, attemptId, "Cancelled", "TitleMode");
            }

            if (ev.Mode == 6)
            {
                _attempts[attemptId].State = AttemptState.ADVANCING;
                return Record(ev, attemptId, "InProgress", "");
            }

            if (ev.Mode == 9)
            {
                _attempts[attemptId].State = AttemptState.FAILED;
                FailedAttempts++;
                _activeAttemptId = 0;
                return Record(ev, attemptId, "LoadFailed", "SelectGameMode");
            }

            _attempts[attemptId].State = AttemptState.UNKNOWN;
            UnknownTransitions++;
            _activeAttemptId = 0;
            return Record(ev, attemptId, "UnknownAdvanceMode", "UnexpectedAdvanceMode");
        }

        _attempts[attemptId].State = AttemptState.FAILED;
        FailedAttempts++;
        _activeAttemptId = 0;
        return Record(ev, attemptId, "LoadFailed",
            ev.Mode == 9 ? "SelectGameMode" : "MoveNextEnded");
    }

    private DiagnosticRecord DayEdge(DiagnosticEvent ev)
    {
        // A day edge is auxiliary evidence only; it can never create, advance or complete a
        // load attempt, and an ordinary cross-day call does not increment completion counts.
        DayEdges++;
        if (_activeAttemptId == 0)
        {
            return RecordState(ev, 0, AttemptState.NONE, "DayEdgeNoAttempt", "");
        }

        var attemptId = _activeAttemptId;
        var state = _attempts[attemptId].State;
        if (state == AttemptState.COMPLETED)
        {
            if (MainThreadId == 0 || ev.ThreadId != MainThreadId)
            {
                return Record(ev, attemptId, "DayEdgeWrongThread", "DayEdgeNotOnMainThread");
            }

            return Record(ev, attemptId, "DayEdgeAfterCompletion", "");
        }

        return Record(ev, attemptId, "DayEdgeCannotComplete", "DayEdgeIsNotLoadCompletion");
    }

    private int FindAttempt(int identityKey)
    {
        if (identityKey <= 0 || identityKey > MaxIdentityKeys)
        {
            return 0;
        }

        var attemptId = _identityToAttempt[identityKey];
        return attemptId > 0 && attemptId <= MaxAttempts && _attempts[attemptId].AttemptId == attemptId
            ? attemptId
            : 0;
    }

    private static bool IsPending(AttemptState state)
    {
        return state == AttemptState.CREATED || state == AttemptState.REGISTERED ||
               state == AttemptState.ADVANCING;
    }

    private static bool IsTerminal(AttemptState state)
    {
        return state == AttemptState.COMPLETED || state == AttemptState.CANCELLED ||
               state == AttemptState.SUPERSEDED || state == AttemptState.FAILED ||
               state == AttemptState.UNKNOWN;
    }

    private static bool IsSuccessShape(DiagnosticEvent ev)
    {
        return ev.Moved && ev.Mode == 3 && ev.Loaded;
    }

    private static string StateRefusal(AttemptState state)
    {
        switch (state)
        {
            case AttemptState.SUPERSEDED:
                return "AttemptSuperseded";
            case AttemptState.CANCELLED:
                return "AttemptCancelled";
            case AttemptState.FAILED:
                return "AttemptFailed";
            case AttemptState.UNKNOWN:
                return "AttemptUnknown";
            default:
                return "AttemptNotActive";
        }
    }

    private DiagnosticRecord Record(DiagnosticEvent ev, int attemptId, string outcome, string refusal)
    {
        var state = AttemptState.NONE;
        if (attemptId > 0 && attemptId <= MaxAttempts && _attempts[attemptId].AttemptId == attemptId)
        {
            state = _attempts[attemptId].State;
        }

        return new DiagnosticRecord(ev, attemptId, MainThreadId, state, outcome, refusal);
    }

    private DiagnosticRecord RecordState(DiagnosticEvent ev, int attemptId, AttemptState state,
        string outcome, string refusal)
    {
        return new DiagnosticRecord(ev, attemptId, MainThreadId, state, outcome, refusal);
    }
}
