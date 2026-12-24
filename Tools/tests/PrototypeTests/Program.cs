using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Phase21.WorldReady;

namespace Phase21PrototypeTests;

/// <summary>
/// Phase 2.1-P.1 host acceptance matrix.
///
/// <para>Section 1 exercises the coordinator with explicit interleavings. Section 2 builds a
/// synthetic assembly with Cecil, injects the three prototype hooks (reset, start, completion),
/// writes it, loads it and executes it. Both are offline: no game assembly is loaded, no device is
/// touched.</para>
///
/// <para>Usage:</para>
/// <code>
/// dotnet run --project Tools/tests/PrototypeTests
/// dotnet run --project Tools/tests/PrototypeTests -- --target &lt;in.dll&gt; &lt;out.dll&gt;
/// dotnet run --project Tools/tests/PrototypeTests -- --verify-target &lt;patched.dll&gt;
/// </code>
/// </summary>
internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static string _work = "";

    internal static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--target")
        {
            return TargetCheck.Apply(args[1], args[2], args.Length > 3 ? args[3] : null);
        }

        if (args.Length >= 2 && args[0] == "--verify-target")
        {
            return TargetCheck.VerifyOnly(args[1], args.Length > 2 ? args[2] : null);
        }

        if (args.Length >= 2 && args[0] == "--inspect-target")
        {
            return TargetCheck.Inspect(args[1], args.Length > 2 ? args[2] : null);
        }

        _work = Path.Combine(Path.GetTempPath(),
            "phase21-prototype-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(_work);
        try
        {
            CoordinatorCases();
            SyntheticCases();
            DiagnosticTraceCases();
        }
        catch (Exception ex)
        {
            Check("suite_completed", false, ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex);
        }
        finally
        {
            PrototypeBridge.Install(null);
            try
            {
                Directory.Delete(_work, true);
            }
            catch (Exception)
            {
                // loaded assemblies can keep files locked on Windows; best effort only
            }
        }

        Console.WriteLine();
        Console.WriteLine(_checks + " checks, " + (_checks - _failures) + " passed, " + _failures + " failed");
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ section 1: coordinator

    private static void CoordinatorCases()
    {
        ColdStartAndNoStart();
        LoadAndNewGameEntries();
        StartGuards();
        PostConsumptionCompletions();
        TitleAndModeGuards();
        ThreadGuards();
        ReloadAndSwitch();
        FailureAndCancel();
        StaleAttemptDoesNotEatNext();
        PendingOnlyModeMisattributes();
        SupersededAttempt();
        ResetEpochClosesStartRace();
        CompleteVersusResetRace();
        ResetLifecycle();
        ResetVersusPending();
        ResetCommitOrder();
        LateCompletionReadsBLoader();
        ResetThreadCases();
        AttemptOwnershipCases();
        CreationEdgeCases();
    }

    // ------------------------------------------- section 1b: P.3 creation-point ownership

    /// <summary>
    /// P.3: the attempt identity is bound at the creation point of the load state machine, and the
    /// <c>loadForNewGame</c> entry is a non-owning observation. These cases pin the counterexample the
    /// P.2 wiring still allowed (a delayed attempt claiming whichever attempt owns
    /// <c>Game1.currentLoader</c>) and the rules that close it.
    /// </summary>
    private static void CreationEdgeCases()
    {
        CreationBindsIdentityOnce();
        StaleLoadEntryCannotClaimNewAttempt();
        LegacyStartEdgeWouldStealAttempt();
        LoadEntryAfterCompletionCreatesNothing();
        CreationWithoutAdvanceIsNeverObserved();
        SecondCreationSupersedesFirst();
        AdvanceMovedUnderTitleConsumes();
        AdvanceFalseUnderSelectGameFails();
        NewGameEntryDoesNotClearLoadPending();
    }

    // ------------------------------------------- section 1c: Phase 2.2-A trace classifier

    /// <summary>
    /// The device instrument emits packed ordered events; this classifier is the only place that
    /// turns them into attempt-owned outcomes. These cases pin the distinctions the device run must
    /// be able to prove: one success, A/B late advance, duplicate completion, reset/cancel, an
    /// ordinary cross-day day edge, an exception that never completes, and identity exhaustion.
    /// </summary>
    private static void DiagnosticTraceCases()
    {
        DiagnosticTraceSuccessOnce();
        DiagnosticTraceLateAdvanceCannotStealB();
        DiagnosticTraceDuplicateCompletion();
        DiagnosticTraceResetCancelsPending();
        DiagnosticTraceCrossDayDoesNotCompleteAgain();
        DiagnosticTraceExceptionLeavesNoCompletion();
        DiagnosticTraceIdentityExhaustionIsRecorded();
        IdentityOwnershipStateMachineCases();
        IdentityRegistryCapacityCases();
        SyntheticTargetBridgePacking();
        SyntheticRingReaderEndToEnd();
        SyntheticTargetBridgeConcurrency();
    }

    private static DiagnosticEvent DEvent(long seq, int kind, int identity, int mode = 6,
        bool moved = false, bool loaded = false, long epoch = 0, int threadId = 1)
    {
        return new DiagnosticEvent(seq, kind, epoch, threadId, mode, moved, loaded, identity);
    }

    private static void DiagnosticTraceSuccessOnce()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        var created = trace.Process(DEvent(1, 4, 11, 6));
        var entry = trace.Process(DEvent(2, 3, 11, 6, false, true));
        var advancing = trace.Process(DEvent(3, 5, 11, 6, true, false));
        var completed = trace.Process(DEvent(4, 5, 11, 3, true, true));
        var day = trace.Process(DEvent(5, 6, 11, 3, false, true));
        Check("diagnostic_trace_success_once",
            created.Outcome == "AttemptCreated" && created.State == AttemptState.REGISTERED &&
            entry.Outcome == "EntryMatchesPending" && entry.State == AttemptState.REGISTERED &&
            advancing.Outcome == "InProgress" && advancing.State == AttemptState.ADVANCING &&
            completed.Outcome == "CompletionAccepted" && completed.State == AttemptState.COMPLETED &&
            trace.PendingAttemptId == 0 && trace.ActiveAttemptId == 1 &&
            trace.AcceptedCompletions == 1 && trace.AttemptsCreated == 1 &&
            day.Outcome == "DayEdgeAfterCompletion" && trace.AcceptedCompletions == 1,
            "states=" + created.State + "/" + entry.State + "/" + advancing.State + "/" +
            completed.State + ", accepted=" + trace.AcceptedCompletions +
            ", pending=" + trace.PendingAttemptId + ", day=" + day.Outcome);
    }

    private static void DiagnosticTraceLateAdvanceCannotStealB()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        trace.Process(DEvent(1, 4, 21, 6));
        trace.Process(DEvent(2, 4, 22, 6));
        var lateA = trace.Process(DEvent(3, 5, 21, 3, true, true));
        var successB = trace.Process(DEvent(4, 5, 22, 3, true, true));
        Check("diagnostic_trace_late_advance_cannot_steal_b",
            lateA.Outcome == "ForeignAttempt" && trace.ForeignAdvances == 1 &&
            trace.SupersededAttempts == 1 && successB.AttemptId == 2 &&
            successB.Outcome == "CompletionAccepted" && trace.AcceptedCompletions == 1,
            "lateA=" + lateA.Outcome + ", successB=" + successB.Outcome +
            ", attempt=" + successB.AttemptId + ", superseded=" + trace.SupersededAttempts);
    }

    private static void DiagnosticTraceDuplicateCompletion()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        trace.Process(DEvent(1, 4, 31, 6));
        trace.Process(DEvent(2, 5, 31, 3, true, true));
        var duplicate = trace.Process(DEvent(3, 5, 31, 3, true, true));
        Check("diagnostic_trace_duplicate_completion",
            duplicate.Outcome == "DuplicateCompletion" && trace.AcceptedCompletions == 1 &&
            trace.DuplicateCompletions == 1 && duplicate.State == AttemptState.COMPLETED &&
            trace.PendingAttemptId == 0,
            "outcome=" + duplicate.Outcome + ", accepted=" + trace.AcceptedCompletions +
            ", duplicates=" + trace.DuplicateCompletions + ", state=" + duplicate.State);
    }

    private static void DiagnosticTraceResetCancelsPending()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        trace.Process(DEvent(1, 4, 41, 6));
        var reset = trace.Process(DEvent(2, 1, 41, DiagnosticTrace.UnknownMode, epoch: 1));
        var lateAdvance = trace.Process(DEvent(3, 5, 41, 3, true, true, 1));
        Check("diagnostic_trace_reset_cancels_pending",
            reset.Outcome == "ResetCancelledPending" && trace.CancelledAttempts == 1 &&
            reset.State == AttemptState.CANCELLED && trace.PendingAttemptId == 0 &&
            lateAdvance.Outcome == "AdvanceWithoutPending" &&
            trace.TryGetAttemptState(1, out var lateState) && lateState == AttemptState.CANCELLED &&
            trace.AcceptedCompletions == 0,
            "reset=" + reset.Outcome + ", pending=" + trace.PendingAttemptId +
            ", late=" + lateAdvance.Outcome + ", accepted=" + trace.AcceptedCompletions);
    }

    private static void DiagnosticTraceCrossDayDoesNotCompleteAgain()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        trace.Process(DEvent(1, 4, 51, 6));
        trace.Process(DEvent(2, 5, 51, 3, true, true));
        var firstDay = trace.Process(DEvent(3, 6, 51, 3, false, true));
        var nextDay = trace.Process(DEvent(4, 6, 51, 3, false, true));
        Check("diagnostic_trace_cross_day_no_extra_completion",
            firstDay.Outcome == "DayEdgeAfterCompletion" &&
            nextDay.Outcome == "DayEdgeAfterCompletion" &&
            trace.AcceptedCompletions == 1 && trace.DayEdges == 2,
            "first=" + firstDay.Outcome + ", next=" + nextDay.Outcome +
            ", accepted=" + trace.AcceptedCompletions + ", days=" + trace.DayEdges);
    }

    private static void DiagnosticTraceExceptionLeavesNoCompletion()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        trace.Process(DEvent(1, 4, 61, 6));
        var reset = trace.Process(DEvent(2, 1, 61, DiagnosticTrace.UnknownMode, epoch: 1));
        Check("diagnostic_trace_exception_no_completion",
            trace.AcceptedCompletions == 0 && trace.CancelledAttempts == 1 &&
            reset.Outcome == "ResetCancelledPending" && trace.PendingAttemptId == 0,
            "accepted=" + trace.AcceptedCompletions + ", cancelled=" + trace.CancelledAttempts);
    }

    private static void DiagnosticTraceIdentityExhaustionIsRecorded()
    {
        var trace = new DiagnosticTrace();
        trace.SetMainThread(1);
        for (var i = 1; i <= DiagnosticTrace.MaxAttempts; i++)
        {
            trace.Process(DEvent(i, 4, i, 6));
        }

        var last = trace.Process(DEvent(DiagnosticTrace.MaxAttempts + 2, 4,
            DiagnosticTrace.MaxIdentityKeys, 6));
        var completionAfterExhaustion = trace.Process(DEvent(DiagnosticTrace.MaxAttempts + 3, 5,
            DiagnosticTrace.MaxAttempts, 3, true, true));
        Check("diagnostic_trace_identity_exhaustion",
            trace.AttemptsCreated == DiagnosticTrace.MaxAttempts &&
            trace.AttemptIdentityExhausted == 1 &&
            last.Outcome == "AttemptIdentityExhausted" && trace.PendingAttemptId == 0 &&
            completionAfterExhaustion.Outcome == "AdvanceFromUnknownState" &&
            trace.AcceptedCompletions == 0,
            "created=" + trace.AttemptsCreated + ", exhausted=" + trace.AttemptIdentityExhausted +
            ", last=" + last.Outcome + ", completed=" + trace.AcceptedCompletions);
    }

    private static void IdentityOwnershipStateMachineCases()
    {
        // 1. Normal single creation/advance/completion is covered above. A completion shape
        // without hasLoadedGame is a failure, never a success.
        var notReady = new DiagnosticTrace();
        notReady.SetMainThread(1);
        notReady.Process(DEvent(1, 4, 101, 6));
        notReady.Process(DEvent(2, 5, 101, 6, true, true));
        var notLoaded = notReady.Process(DEvent(3, 5, 101, 3, true, false));
        Check("completion_requires_loaded_flag",
            notLoaded.Outcome == "LoadFailed" && notLoaded.Refusal == "CompletionWithoutLoadedGame" &&
            notLoaded.State == AttemptState.FAILED && notReady.AcceptedCompletions == 0,
            "outcome=" + notLoaded.Outcome + ", refusal=" + notLoaded.Refusal +
            ", state=" + notLoaded.State);

        // 2/3/4/5. A created first, B supersedes it, A runs late on the old identity. It can
        // neither overwrite B's pending/identity nor consume B's completion.
        var steal = new DiagnosticTrace();
        steal.SetMainThread(1);
        steal.Process(DEvent(1, 4, 201, 6));
        steal.Process(DEvent(2, 5, 201, 6, true, false));
        var createdB = steal.Process(DEvent(3, 4, 202, 6));
        var staleA = steal.Process(DEvent(4, 5, 201, 3, true, true));
        var staleEntryA = steal.Process(DEvent(5, 3, 201, 6, false, true));
        var pendingBeforeB = steal.PendingAttemptId;
        var successB = steal.Process(DEvent(6, 5, 202, 3, true, true));
        Check("stale_load_attempt_cannot_steal_new_attempt",
            createdB.AttemptId == 2 && createdB.State == AttemptState.REGISTERED &&
            staleA.Outcome == "ForeignAttempt" && staleA.Refusal == "AttemptSuperseded" &&
            staleEntryA.Outcome == "EntryIdentityMismatch" && pendingBeforeB == 2 &&
            successB.AttemptId == 2 && successB.Outcome == "CompletionAccepted" &&
            steal.AttemptsCreated == 2 && steal.SupersededAttempts == 1 &&
            steal.ForeignAdvances == 1 && steal.AcceptedCompletions == 1 &&
            steal.TryGetAttemptState(1, out var stateA) && stateA == AttemptState.SUPERSEDED &&
            steal.TryGetAttemptState(2, out var stateB) && stateB == AttemptState.COMPLETED,
            "staleA=" + staleA.Outcome + "/" + staleA.Refusal + ", entryA=" + staleEntryA.Outcome +
            ", pending=" + pendingBeforeB + ", B=" + successB.AttemptId + "/" + successB.State +
            ", accepted=" + steal.AcceptedCompletions);

        // A's late entry before completion must not mutate the pending slot either.
        var entryOnly = new DiagnosticTrace();
        entryOnly.SetMainThread(1);
        entryOnly.Process(DEvent(1, 4, 205, 6));
        entryOnly.Process(DEvent(2, 4, 206, 6));
        var entryA = entryOnly.Process(DEvent(3, 3, 205, 6, false, true));
        Check("stale_entry_cannot_consume_new_pending",
            entryA.Outcome == "EntryIdentityMismatch" &&
            entryA.Refusal == "ForeignAttemptIdentity" &&
            entryOnly.PendingAttemptId == 2 && entryOnly.ActiveAttemptId == 2 &&
            entryOnly.AcceptedCompletions == 0,
            "outcome=" + entryA.Outcome + ", pending=" + entryOnly.PendingAttemptId +
            ", accepted=" + entryOnly.AcceptedCompletions);

        // 6. Reset cancels only its own ordered active attempt; a later B is untouched by the
        // earlier reset and A's late advance cannot touch B.
        var resetThenB = new DiagnosticTrace();
        resetThenB.SetMainThread(1);
        resetThenB.Process(DEvent(1, 4, 211, 6));
        var resetOpen = resetThenB.Process(DEvent(2, 1, 0, DiagnosticTrace.UnknownMode, epoch: 1));
        var resetDone = resetThenB.Process(DEvent(3, 2, 0, DiagnosticTrace.UnknownMode, epoch: 1));
        var createdAfterReset = resetThenB.Process(DEvent(4, 4, 212, 6, epoch: 1));
        var lateAAfterReset = resetThenB.Process(DEvent(5, 5, 211, 3, true, true, epoch: 1));
        var successAfterReset = resetThenB.Process(DEvent(6, 5, 212, 3, true, true, epoch: 1));
        Check("reset_does_not_cancel_later_attempt",
            resetOpen.Outcome == "ResetCancelledPending" &&
            resetDone.Outcome == "ResetCompleted" &&
            createdAfterReset.AttemptId == 2 &&
            lateAAfterReset.Outcome == "ForeignAttempt" && successAfterReset.AttemptId == 2 &&
            successAfterReset.Outcome == "CompletionAccepted" &&
            resetThenB.CancelledAttempts == 1 && resetThenB.SupersededAttempts == 0 &&
            resetThenB.AcceptedCompletions == 1 && resetThenB.ResetInProgress == false,
            "reset=" + resetOpen.Outcome + "/" + resetDone.Outcome +
            ", lateA=" + lateAAfterReset.Outcome + ", B=" + successAfterReset.Outcome +
            ", cancelled=" + resetThenB.CancelledAttempts);

        // Creation between ResetBegan/ResetCompleted is ambiguous and must stay UNKNOWN.
        var resetWindow = new DiagnosticTrace();
        resetWindow.SetMainThread(1);
        resetWindow.Process(DEvent(1, 1, 0, DiagnosticTrace.UnknownMode, epoch: 1));
        var duringReset = resetWindow.Process(DEvent(2, 4, 215, 6, epoch: 1));
        resetWindow.Process(DEvent(3, 2, 0, DiagnosticTrace.UnknownMode, epoch: 1));
        var duringAdvance = resetWindow.Process(DEvent(4, 5, 215, 3, true, true, epoch: 1));
        var afterWindow = resetWindow.Process(DEvent(5, 4, 216, 6, epoch: 1));
        var afterWindowComplete = resetWindow.Process(DEvent(6, 5, 216, 3, true, true, epoch: 1));
        Check("creation_during_reset_is_unknown_not_success",
            duringReset.Outcome == "AttemptCreatedDuringReset" &&
            duringReset.Refusal == "ResetInProgress" && duringReset.State == AttemptState.UNKNOWN &&
            duringAdvance.Outcome == "AdvanceFromUnknownState" &&
            resetWindow.AcceptedCompletions == 1 && afterWindow.AttemptId == 2 &&
            afterWindowComplete.Outcome == "CompletionAccepted",
            "during=" + duringReset.Outcome + "/" + duringReset.State +
            ", advance=" + duringAdvance.Outcome + ", after=" + afterWindowComplete.Outcome);

        // 7. B completed first, then A arrives late; A remains stale and cannot duplicate/alter B.
        var completedThenLateA = new DiagnosticTrace();
        completedThenLateA.SetMainThread(1);
        completedThenLateA.Process(DEvent(1, 4, 221, 6));
        completedThenLateA.Process(DEvent(2, 4, 222, 6));
        var bComplete = completedThenLateA.Process(DEvent(3, 5, 222, 3, true, true));
        var lateAAfterB = completedThenLateA.Process(DEvent(4, 5, 221, 3, true, true));
        var duplicateB = completedThenLateA.Process(DEvent(5, 5, 222, 3, true, true));
        Check("completed_b_then_late_a_remains_foreign",
            bComplete.Outcome == "CompletionAccepted" &&
            lateAAfterB.Outcome == "ForeignAttempt" &&
            duplicateB.Outcome == "DuplicateCompletion" &&
            completedThenLateA.AcceptedCompletions == 1 &&
            completedThenLateA.DuplicateCompletions == 1 &&
            completedThenLateA.TryGetAttemptState(1, out var aLateState) &&
            aLateState == AttemptState.SUPERSEDED &&
            completedThenLateA.TryGetAttemptState(2, out var bLateState) &&
            bLateState == AttemptState.COMPLETED,
            "B=" + bComplete.Outcome + ", lateA=" + lateAAfterB.Outcome +
            ", dupB=" + duplicateB.Outcome + ", accepted=" + completedThenLateA.AcceptedCompletions);

        // 8/9. A same-save reload and a different-save switch each create a fresh object
        // identity and a fresh attempt; completion count maps one-to-one to completed attempts.
        var reload = new DiagnosticTrace();
        reload.SetMainThread(1);
        reload.Process(DEvent(1, 4, 231, 6));
        reload.Process(DEvent(2, 5, 231, 3, true, true));
        reload.Process(DEvent(3, 4, 232, 6));
        reload.Process(DEvent(4, 5, 232, 3, true, true));
        var completedSlots = 0;
        for (var id = 1; id <= reload.AttemptsCreated; id++)
        {
            if (reload.TryGetAttemptState(id, out var state) && state == AttemptState.COMPLETED)
            {
                completedSlots++;
            }
        }
        Check("reload_and_switch_completion_matches_completed_identities",
            reload.AttemptsCreated == 2 && reload.AcceptedCompletions == 2 &&
            completedSlots == reload.AcceptedCompletions && reload.SupersededAttempts == 0 &&
            reload.DuplicateCompletions == 0,
            "attempts=" + reload.AttemptsCreated + ", accepted=" + reload.AcceptedCompletions +
            ", completedSlots=" + completedSlots);

        // 10. A duplicate creation of the same persistent identity is refused, never re-keyed.
        var duplicateCreation = new DiagnosticTrace();
        duplicateCreation.SetMainThread(1);
        duplicateCreation.Process(DEvent(1, 4, 241, 6));
        var secondCreate = duplicateCreation.Process(DEvent(2, 4, 241, 6));
        var completionAfterDuplicate = duplicateCreation.Process(DEvent(3, 5, 241, 3, true, true));
        Check("duplicate_creation_cannot_rekey_identity",
            secondCreate.Outcome == "DuplicateCreation" &&
            secondCreate.Refusal == "IdentityAlreadyRegistered" &&
            duplicateCreation.DuplicateCreations == 1 && duplicateCreation.AttemptsCreated == 1 &&
            completionAfterDuplicate.AttemptId == 1 &&
            completionAfterDuplicate.Outcome == "CompletionAccepted",
            "secondCreate=" + secondCreate.Outcome + ", attempts=" + duplicateCreation.AttemptsCreated +
            ", completion=" + completionAfterDuplicate.Outcome);

        // 11. Explicit title-mode cancellation is terminal.
        var cancelled = new DiagnosticTrace();
        cancelled.SetMainThread(1);
        cancelled.Process(DEvent(1, 4, 251, 6));
        var cancel = cancelled.Process(DEvent(2, 5, 251, 0, true, false));
        var afterCancel = cancelled.Process(DEvent(3, 5, 251, 3, true, true));
        Check("cancelled_attempt_cannot_complete_later",
            cancel.Outcome == "Cancelled" && cancel.State == AttemptState.CANCELLED &&
            afterCancel.Outcome == "AdvanceWithoutPending" &&
            cancelled.CancelledAttempts == 1 && cancelled.AcceptedCompletions == 0,
            "cancel=" + cancel.Outcome + "/" + cancel.State + ", later=" + afterCancel.Outcome +
            ", accepted=" + cancelled.AcceptedCompletions);

        // 12/15. A failure edge (mode 9 / exception path) is FAILED; reload after it receives a
        // new identity, and the old failed attempt remains unable to complete.
        var failedReload = new DiagnosticTrace();
        failedReload.SetMainThread(1);
        failedReload.Process(DEvent(1, 4, 61, 6));
        var failed = failedReload.Process(DEvent(2, 5, 61, 9, false, false));
        var failedLate = failedReload.Process(DEvent(3, 5, 61, 3, true, true));
        var reloadAfterFailure = failedReload.Process(DEvent(4, 4, 62, 6));
        var successAfterFailure = failedReload.Process(DEvent(5, 5, 62, 3, true, true));
        Check("failed_attempt_reload_gets_new_identity",
            failed.Outcome == "LoadFailed" && failed.Refusal == "SelectGameMode" &&
            failed.State == AttemptState.FAILED && failedLate.Outcome == "AdvanceWithoutPending" &&
            reloadAfterFailure.AttemptId == 2 && successAfterFailure.AttemptId == 2 &&
            successAfterFailure.Outcome == "CompletionAccepted" &&
            failedReload.FailedAttempts == 1 && failedReload.AcceptedCompletions == 1,
            "failed=" + failed.Outcome + "/" + failed.Refusal + ", late=" + failedLate.Outcome +
            ", reload=" + reloadAfterFailure.AttemptId + "/" + successAfterFailure.Outcome);

        // 14. Lost/unknown identity never completes and never automatically repairs itself.
        var lost = new DiagnosticTrace();
        lost.SetMainThread(1);
        lost.Process(DEvent(1, 4, 71, 6));
        var lostAdvance = lost.Process(DEvent(2, 5, 0, 3, true, true));
        var lostCompletion = lost.Process(DEvent(3, 5, 0, 3, true, true));
        var lostCreate = lost.Process(DEvent(4, 4, 0, 6));
        Check("unknown_or_lost_identity_never_completes",
            lostAdvance.Outcome == "AdvanceUnknownIdentity" &&
            lostCompletion.Outcome == "AdvanceUnknownIdentity" &&
            lostCreate.Outcome == "CreationWithoutIdentity" &&
            lost.UnknownIdentities == 3 && lost.AttemptsCreated == 1 &&
            lost.PendingAttemptId == 1 && lost.AcceptedCompletions == 0,
            "advance=" + lostAdvance.Outcome + ", completion=" + lostCompletion.Outcome +
            ", create=" + lostCreate.Outcome + ", pending=" + lost.PendingAttemptId);

        // New-game entry is a non-owning observation and must not clear an active load attempt.
        var newGame = new DiagnosticTrace();
        newGame.SetMainThread(1);
        newGame.Process(DEvent(1, 4, 81, 6));
        var newGameEntry = newGame.Process(DEvent(2, 3, 0, 6, false, false));
        var newGameStateUnchanged = newGame.PendingAttemptId == 1 &&
            newGame.TryGetAttemptState(1, out var ngState) && ngState == AttemptState.REGISTERED;
        var afterNewGame = newGame.Process(DEvent(3, 5, 81, 3, true, true));
        Check("new_game_entry_does_not_clear_load_pending",
            newGameEntry.Outcome == "NewGameEntry" &&
            newGameEntry.Refusal == "NotLoadAttempt" && newGameStateUnchanged &&
            afterNewGame.Outcome == "CompletionAccepted" &&
            afterNewGame.State == AttemptState.COMPLETED,
            "newGame=" + newGameEntry.Outcome + "/" + newGameEntry.Refusal +
            ", pendingBefore=" + newGameStateUnchanged + ", after=" + afterNewGame.Outcome);

        // 16/17. An unexpected advance path (including a hypothetical Mode 7 observation) and
        // an unknown signal never create a success. With no advance at all the load stays
        // REGISTERED (the S7 "instrument blind spot", not a pass).
        var unknownPath = new DiagnosticTrace();
        unknownPath.SetMainThread(1);
        unknownPath.Process(DEvent(1, 4, 91, 6));
        var mode7Like = unknownPath.Process(DEvent(2, 5, 91, 7, true, true, threadId: 1));
        var afterUnknownPath = unknownPath.Process(DEvent(3, 5, 91, 3, true, true));
        var invalidKind = unknownPath.Process(DEvent(4, 99, 91, 6));
        Check("unknown_advance_mode_and_invalid_signal_never_succeed",
            mode7Like.Outcome == "UnknownAdvanceMode" &&
            mode7Like.Refusal == "UnexpectedAdvanceMode" &&
            mode7Like.State == AttemptState.UNKNOWN &&
            afterUnknownPath.Outcome == "AdvanceFromUnknownState" &&
            invalidKind.Outcome == "InvalidKind" && unknownPath.InvalidEvents == 1 &&
            unknownPath.AcceptedCompletions == 0,
            "mode7Like=" + mode7Like.Outcome + "/" + mode7Like.State +
            ", later=" + afterUnknownPath.Outcome + ", invalid=" + invalidKind.Outcome);

        var mode7Blind = new DiagnosticTrace();
        mode7Blind.SetMainThread(1);
        mode7Blind.Process(DEvent(1, 4, 92, 6));
        var blindKnown = mode7Blind.TryGetAttemptState(1, out var blindState);
        Check("mode7_unobserved_path_is_not_completion",
            mode7Blind.PendingAttemptId == 1 && mode7Blind.AcceptedCompletions == 0 &&
            blindKnown && blindState == AttemptState.REGISTERED,
            "pending=" + mode7Blind.PendingAttemptId + ", accepted=" +
            mode7Blind.AcceptedCompletions + ", state=" + blindState);

        // Wrong thread, wrong epoch, and an unregistered old identity all fail closed without
        // disturbing the legitimate active attempt.
        var guards = new DiagnosticTrace();
        guards.SetMainThread(1);
        guards.Process(DEvent(1, 4, 93, 6, epoch: 5));
        var wrongThread = guards.Process(DEvent(2, 5, 93, 3, true, true, epoch: 5, threadId: 2));
        var wrongEpoch = guards.Process(DEvent(3, 5, 93, 3, true, true, epoch: 6, threadId: 1));
        var afterEpochVoid = guards.Process(DEvent(4, 5, 93, 3, true, true, epoch: 5, threadId: 1));
        var nextAttempt = guards.Process(DEvent(5, 4, 94, 6, epoch: 6));
        var unregisteredForeign = guards.Process(DEvent(6, 5, 99, 3, true, true, epoch: 6, threadId: 1));
        var nextComplete = guards.Process(DEvent(7, 5, 94, 3, true, true, epoch: 6, threadId: 1));
        Check("wrong_thread_and_cross_epoch_are_fenced",
            wrongThread.Outcome == "WrongThreadAdvance" &&
            wrongThread.Refusal == "AdvanceOnNonMainThread" &&
            guards.WrongThreadAdvances == 1 &&
            wrongEpoch.Outcome == "StaleEpochAdvance" &&
            wrongEpoch.Refusal == "ResetEpochChanged" &&
            afterEpochVoid.Outcome == "AdvanceFromUnknownState" &&
            nextAttempt.AttemptId == 2 &&
            unregisteredForeign.Outcome == "ForeignAttempt" &&
            nextComplete.AttemptId == 2 && nextComplete.Outcome == "CompletionAccepted" &&
            guards.AcceptedCompletions == 1,
            "wrongThread=" + wrongThread.Outcome + ", wrongEpoch=" + wrongEpoch.Outcome +
            ", next=" + nextComplete.AttemptId + "/" + nextComplete.Outcome);

        var unknownMain = new DiagnosticTrace();
        unknownMain.Process(DEvent(1, 4, 98, 6));
        var noMain = unknownMain.Process(DEvent(2, 5, 98, 3, true, true));
        Check("completion_without_main_thread_reference_refused",
            noMain.Outcome == "WrongThreadAdvance" && noMain.Refusal == "MainThreadUnknown" &&
            unknownMain.AcceptedCompletions == 0,
            "outcome=" + noMain.Outcome + ", refusal=" + noMain.Refusal);
    }

    /// <summary>
    /// SYNTHETIC_EXEC: emit the real target bridge into a synthetic assembly, load it and call the
    /// hooks. This executes the .cctor, the packed ring writer and the hook argument order; it does
    /// not execute game code.
    /// </summary>
    private static void SyntheticTargetBridgePacking()
    {
        var fixture = SyntheticFixture.Build("diagnostic-bridge");
        TargetBridgeEmitter.Emit(fixture.Module);
        var path = Path.Combine(_work, "diagnostic-bridge.dll");
        fixture.Module.Write(path);

        var assembly = Assembly.LoadFrom(path);
        var bridge = assembly.GetType("Phase21.Prototype.WorldReadyBridge", true)!;
        var setMain = bridge.GetMethod("SetMainThread", BindingFlags.Public | BindingFlags.Static)!;
        var resetBegan = bridge.GetMethod("ResetBegan", BindingFlags.Public | BindingFlags.Static)!;
        var created = bridge.GetMethod("LoadEnumeratorCreated",
            BindingFlags.Public | BindingFlags.Static)!;
        var worldLoading = bridge.GetMethod("WorldLoading",
            BindingFlags.Public | BindingFlags.Static)!;
        var advanced = bridge.GetMethod("LoadAdvanced", BindingFlags.Public | BindingFlags.Static)!;
        var identity = new object();

        setMain.Invoke(null, new object[] { 77 });
        resetBegan.Invoke(null, null);
        created.Invoke(null, new object[] { 1L, 6, identity });
        worldLoading.Invoke(null, new object[] { 1L, true, 6, identity });
        advanced.Invoke(null, new object[] { identity, 3, true, true });
        worldLoading.Invoke(null, new object[] { 1L, false, 6, null! });

        var seq = (long)bridge.GetField("Seq", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
        var ring = (long[])bridge.GetField("Ring", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;
        var identities = (object[])bridge.GetField("Identities",
            BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var main = (int)bridge.GetField("MainThreadId", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

        var first = ring[0];
        var second = ring[1];
        var third = ring[2];
        var fourth = ring[3];
        var fifth = ring[4];
        var firstKind = (int)(first & 0xF);
        var secondKind = (int)((second >> 0) & 0xF);
        var secondMode = (int)((second >> 24) & 0x3F);
        var secondEpoch = (long)((ulong)second >> 32);
        var thirdKind = (int)(third & 0xF);
        var thirdEpoch = (long)((ulong)third >> 32);
        var thirdMode = (int)((third >> 24) & 0x3F);
        var thirdMoved = ((third >> 30) & 1) != 0;
        var thirdLoaded = ((third >> 31) & 1) != 0;
        var fourthKind = (int)(fourth & 0xF);
        var fourthMode = (int)((fourth >> 24) & 0x3F);
        var fourthMoved = ((fourth >> 30) & 1) != 0;
        var fourthLoaded = ((fourth >> 31) & 1) != 0;
        var fifthKind = (int)(fifth & 0xF);
        var fifthMoved = ((fifth >> 30) & 1) != 0;
        var fifthLoaded = ((fifth >> 31) & 1) != 0;
        var threadId = (int)((second >> 4) & 0xFFFFF);
        var syncRoot = bridge.GetField("SyncRoot", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);
        var recordFaults = (int)bridge.GetField("RecordFaults",
            BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        Check("synthetic_target_bridge_packing",
            seq == 5 && firstKind == 1 && secondKind == 4 && secondMode == 6 &&
            secondEpoch == 1 && thirdKind == 3 && thirdMode == 6 &&
            !thirdMoved && thirdLoaded && thirdEpoch == 1 &&
            fourthKind == 5 && fourthMode == 3 && fourthMoved && fourthLoaded &&
            fifthKind == 3 && !fifthMoved && !fifthLoaded &&
            ReferenceEquals(identities[1], identity) && ReferenceEquals(identities[2], identity) &&
            ReferenceEquals(identities[3], identity) && identities[4] is null &&
            main == 77 && threadId > 0 && syncRoot is not null && recordFaults == 0,
            "seq=" + seq + ", kinds=" + firstKind + "/" + secondKind + "/" + thirdKind + "/" +
            fourthKind + "/" + fifthKind + ", entryMode=" + thirdMode + ", entryMoved=" +
            thirdMoved + ", entryLoaded=" + thirdLoaded + ", completion=" + fourthMode + "/" +
            fourthMoved + "/" + fourthLoaded + ", newgameMoved=" + fifthMoved +
            ", newgameLoaded=" + fifthLoaded + ", faults=" + recordFaults);
    }

    /// <summary>
    /// SYNTHETIC_EXEC: the exact reader shared by the device mod decodes the real emitted ring,
    /// assigns one anonymous key to the creation/advance object and classifies one completion.
    /// It also checks that a ring overrun is reported as dropped rather than silently skipped.
    /// </summary>
    private static void SyntheticRingReaderEndToEnd()
    {
        var fixture = SyntheticFixture.Build("diagnostic-reader");
        TargetBridgeEmitter.Emit(fixture.Module);
        var path = Path.Combine(_work, "diagnostic-reader.dll");
        fixture.Module.Write(path);

        var assembly = Assembly.LoadFrom(path);
        var bridge = assembly.GetType("Phase21.Prototype.WorldReadyBridge", true)!;
        var setMain = bridge.GetMethod("SetMainThread", BindingFlags.Public | BindingFlags.Static)!;
        var resetBegan = bridge.GetMethod("ResetBegan", BindingFlags.Public | BindingFlags.Static)!;
        var resetCompleted = bridge.GetMethod("ResetCompleted",
            BindingFlags.Public | BindingFlags.Static)!;
        var created = bridge.GetMethod("LoadEnumeratorCreated",
            BindingFlags.Public | BindingFlags.Static)!;
        var advanced = bridge.GetMethod("LoadAdvanced", BindingFlags.Public | BindingFlags.Static)!;
        var identity = new object();

        setMain.Invoke(null, new object[] { 77 });
        resetBegan.Invoke(null, null);
        resetCompleted.Invoke(null, null);
        created.Invoke(null, new object[] { 1L, 6, identity });
        advanced.Invoke(null, new object[] { identity, 3, true, true });

        var seqField = bridge.GetField("Seq", BindingFlags.Public | BindingFlags.Static)!;
        var ringField = bridge.GetField("Ring", BindingFlags.Public | BindingFlags.Static)!;
        var identityField = bridge.GetField("Identities", BindingFlags.Public | BindingFlags.Static)!;
        var ring = (long[])ringField.GetValue(null)!;
        var identities = (object[])identityField.GetValue(null)!;
        var seq = (long)seqField.GetValue(null)!;

        var reader = new DiagnosticRingReader(ring, identities);
        var events = new List<DiagnosticEvent>();
        reader.Read(seq, events);

        var trace = new DiagnosticTrace();
        trace.SetMainThread(events[0].ThreadId);
        var outcomes = new List<string>();
        foreach (var item in events)
        {
            outcomes.Add(trace.Process(item).Outcome);
        }

        var oneKey = events.Count == 4 && events[2].IdentityKey > 0 &&
                     events[2].IdentityKey == events[3].IdentityKey;

        // Overflow: 40 more reset records; the reader had already consumed 4, so 8 are lost.
        for (var i = 0; i < 40; i++)
        {
            resetBegan.Invoke(null, null);
        }

        var seq2 = (long)seqField.GetValue(null)!;
        var events2 = new List<DiagnosticEvent>();
        reader.Read(seq2, events2);
        var overflowOk = reader.Dropped == 8 && events2.Count == 32 &&
                         events2[0].Seq == seq2 - 32;

        Check("synthetic_ring_reader_end_to_end",
            oneKey && events.Count == 4 && outcomes.Count == 4 &&
            outcomes[0] == "ResetBegan" && outcomes[1] == "ResetCompleted" &&
            outcomes[2] == "AttemptCreated" && outcomes[3] == "CompletionAccepted" &&
            trace.AttemptsCreated == 1 && trace.AcceptedCompletions == 1 &&
            overflowOk,
            "events=" + events.Count + ", outcomes=" + string.Join("/", outcomes) +
            ", identity=" + (events.Count > 2 ? events[2].IdentityKey : -1) +
            ", accepted=" + trace.AcceptedCompletions +
            ", dropped=" + reader.Dropped + ", overflowEvents=" + events2.Count);
    }

    private static void IdentityRegistryCapacityCases()
    {
        var reader = new DiagnosticRingReader(new long[32], new object?[32]);
        var keeper = new object();
        var firstKey = reader.IdentityKey(keeper);
        var lastKey = 0;
        for (var i = 2; i <= DiagnosticRingReader.MaxIdentities; i++)
        {
            lastKey = reader.IdentityKey(new object());
        }

        var overflowKey = reader.IdentityKey(new object());
        var keptAgain = reader.IdentityKey(keeper);
        var nullKey = reader.IdentityKey(null);
        Check("identity_registry_capacity_exhaustion_never_reuses",
            firstKey == 1 && lastKey == DiagnosticRingReader.MaxIdentities &&
            overflowKey == 0 && reader.IdentityExhausted == 1 &&
            reader.IdentityCount == DiagnosticRingReader.MaxIdentities &&
            keptAgain == firstKey && nullKey == 0,
            "first=" + firstKey + ", last=" + lastKey + ", overflow=" + overflowKey +
            ", keptAgain=" + keptAgain + ", exhausted=" + reader.IdentityExhausted +
            ", count=" + reader.IdentityCount);
    }

    /// <summary>
    /// SYNTHETIC_EXEC: the emitted bridge serializes concurrent creation/advance calls through
    /// its target-resident Monitor. All threads use the real emitted IL; the reader drains the
    /// fixed ring afterwards and checks sequence continuity, identity mapping and fault count.
    /// </summary>
    private static void SyntheticTargetBridgeConcurrency()
    {
        var fixture = SyntheticFixture.Build("diagnostic-concurrency");
        TargetBridgeEmitter.Emit(fixture.Module);
        var path = Path.Combine(_work, "diagnostic-concurrency.dll");
        fixture.Module.Write(path);

        var assembly = Assembly.LoadFrom(path);
        var bridge = assembly.GetType("Phase21.Prototype.WorldReadyBridge", true)!;
        var setMain = bridge.GetMethod("SetMainThread", BindingFlags.Public | BindingFlags.Static)!;
        var created = bridge.GetMethod("LoadEnumeratorCreated",
            BindingFlags.Public | BindingFlags.Static)!;
        var advanced = bridge.GetMethod("LoadAdvanced", BindingFlags.Public | BindingFlags.Static)!;
        var seqField = bridge.GetField("Seq", BindingFlags.Public | BindingFlags.Static)!;
        var ringField = bridge.GetField("Ring", BindingFlags.Public | BindingFlags.Static)!;
        var identityField = bridge.GetField("Identities", BindingFlags.Public | BindingFlags.Static)!;
        var faultsField = bridge.GetField("RecordFaults", BindingFlags.Public | BindingFlags.Static)!;

        setMain.Invoke(null, new object[] { 1 });
        var identities = new object[4];
        for (var i = 0; i < identities.Length; i++)
        {
            identities[i] = new object();
        }

        created.Invoke(null, new object[] { 0L, 6, identities[0] });
        Exception? workerFailure = null;
        var threads = new Thread[identities.Length];
        for (var i = 0; i < threads.Length; i++)
        {
            var identity = identities[i];
            threads[i] = new Thread(() =>
            {
                try
                {
                    for (var n = 0; n < 4; n++)
                    {
                        advanced.Invoke(null, new object[] { identity, 6, true, false });
                        Thread.Yield();
                    }
                }
                catch (Exception ex)
                {
                    workerFailure = ex;
                }
            });
        }

        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        var seq = (long)seqField.GetValue(null)!;
        var ring = (long[])ringField.GetValue(null)!;
        var savedIdentities = (object[])identityField.GetValue(null)!;
        var faults = (int)faultsField.GetValue(null)!;
        var reader = new DiagnosticRingReader(ring, savedIdentities);
        var events = new List<DiagnosticEvent>();
        reader.Read(seq, events);

        var seqOk = events.Count == 17;
        var expectedMode = true;
        var expectedMoved = true;
        var expectedLoaded = true;
        for (var i = 0; i < events.Count; i++)
        {
            var item = events[i];
            seqOk &= item.Seq == i && item.Kind == (i == 0 ? 4 : 5) && item.ThreadId > 0;
            expectedMode &= item.Mode == 6;
            expectedMoved &= i == 0 ? !item.Moved : item.Moved;
            expectedLoaded &= !item.Loaded;
        }

        var firstWorkerKey = events.Count > 1 ? events[0].IdentityKey : -1;
        var distinctKeys = new HashSet<int>();
        for (var i = 1; i < events.Count; i++)
        {
            distinctKeys.Add(events[i].IdentityKey);
        }

        var firstWorkerCount = 0;
        foreach (var item in events)
        {
            if (item.IdentityKey == firstWorkerKey)
            {
                firstWorkerCount++;
            }
        }
        var workerKeysConsistent = events.Count > 1 && events[0].IdentityKey > 0 &&
                                   firstWorkerCount == 5 && distinctKeys.Count == 4 &&
                                   !distinctKeys.Contains(-1);
        Check("synthetic_target_bridge_concurrent_writes_serialized",
            workerFailure is null && seq == 17 && seqOk && expectedMode && expectedMoved &&
            expectedLoaded && faults == 0 && reader.Dropped == 0 && reader.IdentityCount == 4 &&
            workerKeysConsistent,
            "seq=" + seq + ", events=" + events.Count + ", dropped=" + reader.Dropped +
            ", identityCount=" + reader.IdentityCount + ", keys=" + distinctKeys.Count +
            ", faults=" + faults + ", workerFailure=" + (workerFailure?.GetType().Name ?? "none"));
    }

    private static void CreationBindsIdentityOnce()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader(true, true, true);
        var begun = c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid,
            out var id, out var refusal);
        var entry = c.NoteLoadEntry(true, loader, WorldReadyCoordinator.LoadingGameMode, Tid);
        var outcome = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);
        Check("creation_edge_binds_identity",
            begun && entry == LoadEntryObservation.MatchesPending &&
            outcome.Kind == AdvanceOutcomeKind.Completed && c.ObservationCount == 1 &&
            outcome.AttemptId == id && outcome.Observation is { AttemptOwnershipProven: true } &&
            c.SupersededAttempts == 0,
            "begun=" + begun + ", refusal=" + refusal + ", entry=" + entry + ", kind=" + outcome.Kind +
            ", observations=" + c.ObservationCount);
    }

    /// <summary>
    /// The counterexample from the brief: A's worker task has not entered <c>loadForNewGame</c> yet,
    /// a reset happened, B already stored L_B, and A's entry then reads the global L_B. With the
    /// creation-point wiring this can only be recorded; B keeps its pending attempt and completes once.
    /// </summary>
    private static void StaleLoadEntryCannotClaimNewAttempt()
    {
        var c = NewOwnershipCoordinator();
        var loaderB = new TestLoader(true, true, true);
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var idB, out _);

        // A's delayed worker: no causal link to any attempt, so only the global is visible.
        var entry = c.NoteLoadEntry(true, loaderB, WorldReadyCoordinator.LoadingGameMode, Tid);

        var stillB = c.PendingAttemptId == idB;
        var observationsBefore = c.ObservationCount;
        var outcome = c.Advance(loaderB, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);
        Check("stale_load_entry_cannot_claim_new_attempt",
            entry == LoadEntryObservation.MatchesPending && stillB && observationsBefore == 0 &&
            c.SupersededAttempts == 0 && c.LoadEntryIdentityMatches == 1 &&
            outcome.Kind == AdvanceOutcomeKind.Completed && outcome.AttemptId == idB &&
            c.ObservationCount == 1,
            "entry=" + entry + ", pendingStillB=" + stillB + ", superseded=" + c.SupersededAttempts +
            ", observations=" + c.ObservationCount + ", attempt=" + outcome.AttemptId + "/" + idB);
    }

    /// <summary>
    /// Negative control: the P.2 start edge called <c>BeginLoad</c> with whatever
    /// <c>Game1.currentLoader</c> held at the delayed entry, so A's late entry <b>did</b> supersede B
    /// and B's real success was then attributed to A's attempt id. Pinned here so the change cannot be
    /// reverted silently.
    /// </summary>
    private static void LegacyStartEdgeWouldStealAttempt()
    {
        var c = NewOwnershipCoordinator();
        var loaderB = new TestLoader(true, true, true);
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var idB, out _);

        // P.2 shape: the delayed entry calls BeginLoad(global currentLoader).
        var accepted = c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid,
            out var idA, out _);
        var stolen = accepted && idA != idB && c.PendingAttemptId == idA && c.SupersededAttempts == 1;
        var outcome = c.Advance(loaderB, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);
        Check("legacy_start_edge_would_steal_attempt",
            stolen && outcome.AttemptId == idA && c.ObservationCount == 1,
            "stolen=" + stolen + ", attemptWasA=" + (outcome.AttemptId == idA) +
            ", superseded=" + c.SupersededAttempts + ", observations=" + c.ObservationCount);
    }

    private static void LoadEntryAfterCompletionCreatesNothing()
    {
        var c = NewOwnershipCoordinator();
        var loaderB = new TestLoader(true, true, true);
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _, out _);
        c.Advance(loaderB, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);

        var entry = c.NoteLoadEntry(true, loaderB, WorldReadyCoordinator.PlayingGameMode, Tid);
        Check("load_entry_after_completion_creates_nothing",
            entry == LoadEntryObservation.NoPendingAttempt && c.ObservationCount == 1 &&
            c.PendingAttemptId == 0 && c.LoadEntryWithoutPending == 1 && c.SupersededAttempts == 0,
            "entry=" + entry + ", observations=" + c.ObservationCount + ", pending=" +
            c.PendingAttemptId);
    }

    /// <summary>
    /// Creation without a single effective advance must never produce an observation; the reset
    /// boundary is what closes it, and it is counted as cancelled rather than superseded.
    /// </summary>
    private static void CreationWithoutAdvanceIsNeverObserved()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader(true);
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var id, out _);
        var created = c.PendingAttemptId == id && c.AttemptsCreated == 1 && c.AdvancesObserved == 0 &&
                      c.ObservationCount == 0;

        c.TryBeginReset(Tid, "test", out _, out _);
        Check("creation_without_advance_is_never_observed",
            created && c.CancelledAttempts == 1 && c.PendingAttemptId == 0 && c.ObservationCount == 0,
            "created=" + created + ", cancelled=" + c.CancelledAttempts + ", observations=" +
            c.ObservationCount);
    }

    private static void SecondCreationSupersedesFirst()
    {
        var c = NewOwnershipCoordinator();
        var a = new TestLoader(true, true);
        var b = new TestLoader(true, true);
        c.BeginLoad(a, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var idA, out _);
        c.BeginLoad(b, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var idB, out _);
        var superseded = idA != idB && c.PendingAttemptId == idB && c.SupersededAttempts == 1;

        var stale = c.Advance(a, WorldReadyCoordinator.LoadingGameMode, true, true, Tid);
        var fresh = c.Advance(b, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);
        Check("second_creation_supersedes_first",
            superseded && stale.Refusal == RefusalKind.ForeignAttemptIdentity &&
            stale.PendingPreserved && fresh.Kind == AdvanceOutcomeKind.Completed &&
            c.ObservationCount == 1,
            "superseded=" + c.SupersededAttempts + ", stale=" + stale.Refusal + ", fresh=" +
            fresh.Kind + ", observations=" + c.ObservationCount);
    }

    /// <summary>
    /// <c>ExitToTitle</c> inside <c>MoveNext</c> after the mode flip leaves <c>moved=true</c> and mode
    /// 0. That is a cancelled attempt, not "still loading" (which would leak the pending forever) and
    /// not a success.
    /// </summary>
    private static void AdvanceMovedUnderTitleConsumes()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader(true);
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _, out _);
        var outcome = c.Advance(loader, WorldReadyCoordinator.TitleScreenGameMode, true, true, Tid);
        Check("advance_moved_under_title_consumes",
            outcome.Kind == AdvanceOutcomeKind.Cancelled && outcome.Refusal == RefusalKind.TitleMode &&
            outcome.PendingCleared && c.ObservationCount == 0 && c.PendingAttemptId == 0 &&
            c.OwnedTerminalWithoutObservation == 1,
            "kind=" + outcome.Kind + ", refusal=" + outcome.Refusal + ", observations=" +
            c.ObservationCount + ", pending=" + c.PendingAttemptId);
    }

    /// <summary>
    /// The real failure edge sets mode 9 (<c>selectGameScreen</c>) and returns false; the P.2 note said
    /// "still mode 6". Both are consumed without an observation, but the reason must be <c>LoadFailed</c>.
    /// </summary>
    private static void AdvanceFalseUnderSelectGameFails()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader(false);
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _, out _);
        var outcome = c.Advance(loader, 9, false, false, Tid);
        Check("advance_false_under_select_game_fails",
            outcome.Kind == AdvanceOutcomeKind.Failed && outcome.Refusal == RefusalKind.LoadFailed &&
            outcome.PendingCleared && c.ObservationCount == 0,
            "kind=" + outcome.Kind + ", refusal=" + outcome.Refusal + ", observations=" +
            c.ObservationCount);
    }

    /// <summary>
    /// A new-game entry is not allowed to destroy a pending load attempt: new games stay UNKNOWN, so
    /// the load attempt keeps its identity and can still finish.
    /// </summary>
    private static void NewGameEntryDoesNotClearLoadPending()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader(true, true);
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var id, out _);
        var entry = c.NoteLoadEntry(false, null, 2, Tid);
        var preserved = c.PendingAttemptId == id;
        var outcome = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, true, true, Tid);
        Check("new_game_entry_does_not_clear_load_pending",
            entry == LoadEntryObservation.NewGame && preserved && c.NewGameEntriesObserved == 1 &&
            c.SupersededAttempts == 0 && outcome.Kind == AdvanceOutcomeKind.Completed &&
            c.ObservationCount == 1,
            "entry=" + entry + ", preserved=" + preserved + ", superseded=" + c.SupersededAttempts +
            ", observations=" + c.ObservationCount);
    }

    private static void ColdStartAndNoStart()
    {
        var c = NewCoordinator();
        var outcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, null, Tid);
        Check("cold_start_completion_zero", !outcome.Accepted &&
                                            outcome.Refusal == RefusalKind.NoPendingAttempt &&
                                            c.ObservationCount == 0,
            "refusal=" + outcome.Refusal);
    }

    private static void LoadAndNewGameEntries()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        var begun = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid,
            out var id, out var refusal);
        var outcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("load_entry_exactly_one", begun && outcome.Accepted && c.ObservationCount == 1 &&
                                        outcome.AttemptId == id &&
                                        outcome.Observation is { AttributionProven: true } &&
                                        outcome.Observation.AttemptOwnershipProven == false &&
                                        outcome.Observation.Kind == AttemptKind.Load,
            "begun=" + begun + ", refusal=" + refusal + ", result=" + outcome.Refusal);

        c = NewCoordinator();
        begun = c.TryBeginAttempt(false, 0, null, Tid, out id, out refusal);
        outcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, null, Tid);
        Check("new_game_entry_exactly_one", begun && outcome.Accepted && c.ObservationCount == 1 &&
                                            outcome.Observation is
                                            {
                                                Kind: AttemptKind.NewGame,
                                                AttributionProven: false,
                                                Basis: AttributionBasis.None,
                                            },
            "begun=" + begun + ", refusal=" + refusal + ", result=" + outcome.Refusal);
    }

    private static void StartGuards()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        var begun = c.TryBeginAttempt(true, 0, loader, Tid, out _, out var refusal);
        Check("read_start_outside_load_mode_refused",
            !begun && refusal == RefusalKind.StartOutsideLoadMode, "refusal=" + refusal);

        begun = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, null, Tid, out _,
            out refusal);
        Check("read_start_without_loader_refused",
            !begun && refusal == RefusalKind.StartWithoutLoaderEvidence, "refusal=" + refusal);
    }

    private static void PostConsumptionCompletions()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);

        var duplicate = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        var menu = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        var crossDay = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("post_consumption_completions_zero",
            !duplicate.Accepted && !menu.Accepted && !crossDay.Accepted && c.ObservationCount == 1,
            "duplicate=" + duplicate.Refusal + ", menu=" + menu.Refusal + ", crossDay=" + crossDay.Refusal);
    }

    private static void TitleAndModeGuards()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        var title = c.Complete(0, true, loader, Tid);
        var restored = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("title_completion_then_restore_zero",
            !title.Accepted && title.Refusal == RefusalKind.TitleMode &&
            !restored.Accepted && restored.Refusal == RefusalKind.NoPendingAttempt &&
            c.ObservationCount == 0,
            "title=" + title.Refusal + ", restored=" + restored.Refusal);

        c = NewCoordinator();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        var notPlaying = c.Complete(7, true, loader, Tid);
        var later = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("not_playing_mode_zero",
            !notPlaying.Accepted && notPlaying.Refusal == RefusalKind.NotPlayingMode &&
            !later.Accepted && c.ObservationCount == 0,
            "notPlaying=" + notPlaying.Refusal + ", later=" + later.Refusal);

        c = NewCoordinator();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        var notLoaded = c.Complete(WorldReadyCoordinator.PlayingGameMode, false, loader, Tid);
        Check("world_not_loaded_zero",
            !notLoaded.Accepted && notLoaded.Refusal == RefusalKind.WorldNotLoaded &&
            c.ObservationCount == 0,
            "refusal=" + notLoaded.Refusal);
    }

    private static void ThreadGuards()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        CompletionOutcome? wrong = null;
        var thread = new Thread(() =>
        {
            wrong = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader,
                Environment.CurrentManagedThreadId);
        });
        thread.Start();
        thread.Join();
        var later = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("wrong_thread_completion_zero",
            wrong is { Accepted: false, Refusal: RefusalKind.WrongThread } &&
            !later.Accepted && c.ObservationCount == 0,
            "wrong=" + wrong?.Refusal + ", later=" + later.Refusal);

        var unknown = new WorldReadyCoordinator();
        unknown.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        var noAuthority = unknown.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("unknown_loop_thread_zero",
            !noAuthority.Accepted && noAuthority.Refusal == RefusalKind.UnknownGameLoopThread &&
            unknown.ObservationCount == 0,
            "refusal=" + noAuthority.Refusal);
    }

    private static void ReloadAndSwitch()
    {
        var c = NewCoordinator();
        var first = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, first, Tid, out var firstId, out _);
        c.Complete(WorldReadyCoordinator.PlayingGameMode, true, first, Tid);
        c.ResetWorld(Tid, "return-to-title");

        var second = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, second, Tid, out var secondId, out _);
        var secondOutcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, second, Tid);
        Check("same_day_reload_plus_one",
            secondOutcome.Accepted && secondId > firstId && c.ObservationCount == 2 &&
            secondOutcome.Observation is { AttributionProven: true },
            "observations=" + c.ObservationCount);

        c.ResetWorld(Tid, "switch-save");
        var third = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, third, Tid, out _, out _);
        var thirdOutcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, third, Tid);
        Check("switch_save_plus_one", thirdOutcome.Accepted && c.ObservationCount == 3,
            "observations=" + c.ObservationCount);
    }

    private static void FailureAndCancel()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        c.ResetWorld(Tid, "cancel");
        var late = c.Complete(0, true, loader, Tid);
        var restored = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("cancel_then_late_completion_zero",
            c.ObservationCount == 0 && c.PendingAttemptId == 0 && !late.Accepted && !restored.Accepted,
            "late=" + late.Refusal + ", restored=" + restored.Refusal + ", pending=" + c.PendingAttemptId);
    }

    private static void StaleAttemptDoesNotEatNext()
    {
        var c = NewCoordinator();
        var loaderA = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderA, Tid, out _, out _);
        c.ResetWorld(Tid, "cancel A");

        var loaderB = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB, Tid, out var bId, out _);
        var stale = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderA, Tid);
        var preserved = c.PendingAttemptId == bId;

        var fresh = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);
        Check("stale_a_completion_does_not_eat_b",
            !stale.Accepted && stale.Refusal == RefusalKind.StaleLoaderEvidence &&
            stale.PendingPreserved && preserved &&
            fresh.Accepted && c.ObservationCount == 1 && fresh.AttemptId == bId,
            "stale=" + stale.Refusal + ", preserved=" + preserved + ", fresh=" + fresh.Accepted);
    }

    private static void PendingOnlyModeMisattributes()
    {
        var c = new WorldReadyCoordinator(CorrelationMode.PendingOnly);
        c.TrySetGameLoopThread(Tid);
        var loaderA = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderA, Tid, out _, out _);
        c.ResetWorld(Tid, "cancel A");

        var loaderB = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB, Tid, out var bId, out _);
        var stale = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderA, Tid);
        var fresh = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);
        Check("pending_only_misattributes_b",
            stale.Accepted && stale.AttemptId == bId && !fresh.Accepted &&
            c.ObservationCount == 1,
            "staleAccepted=" + stale.Accepted + ", fresh=" + fresh.Refusal +
            " (model proof: a tokenless design cannot tell A's completion from B's)");
    }

    private static void SupersededAttempt()
    {
        var c = NewCoordinator();
        var loaderA = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderA, Tid, out _, out _);
        var loaderB = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB, Tid, out var bId, out _);
        var old = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderA, Tid);
        var current = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);
        Check("superseded_attempt_cannot_consume",
            c.SupersededAttempts == 1 && !old.Accepted &&
            old.Refusal == RefusalKind.StaleLoaderEvidence &&
            current.Accepted && current.AttemptId == bId && c.ObservationCount == 1,
            "superseded=" + c.SupersededAttempts + ", old=" + old.Refusal);
    }

    private static void ResetEpochClosesStartRace()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        var epochReadByCallSite = c.ResetEpoch;

        // The worker read the epoch (and believes the load is live) ...
        c.ResetWorld(Tid, "cancel raced with start");
        // ... then the reset lands before the coordinator records the start.
        var begun = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid,
            epochReadByCallSite, out _, out var refusal);
        Check("stale_epoch_start_refused",
            !begun && refusal == RefusalKind.ResetEpochChanged && c.PendingAttemptId == 0,
            "refusal=" + refusal);
    }

    private static void CompleteVersusResetRace()
    {
        var violations = 0;
        var accepted = 0;
        for (var i = 0; i < 100; i++)
        {
            var c = NewCoordinator();
            var loader = new TestLoader();
            c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);

            CompletionOutcome? outcome = null;
            using var barrier = new Barrier(2);
            var thread = new Thread(() =>
            {
                barrier.SignalAndWait();
                outcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
            });
            thread.Start();
            barrier.SignalAndWait();
            c.ResetWorld(Tid, "race");
            thread.Join();

            if (c.ObservationCount > 1 || c.PendingAttemptId != 0)
            {
                violations++;
            }

            if (outcome is { Accepted: true })
            {
                accepted++;
                if (c.ObservationCount != 1)
                {
                    violations++;
                }
            }
            else if (c.ObservationCount != 0)
            {
                violations++;
            }
        }

        Check("complete_versus_reset_race_invariants", violations == 0,
            "100 races, accepted=" + accepted + ", violations=" + violations);
    }

    private static void ResetLifecycle()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out var id, out _);
        var began = c.TryBeginReset(Tid, "title", out var epoch, out var refusal);
        Check("reset_cancels_pending_and_bumps_epoch",
            began && refusal == RefusalKind.None && epoch == 1 && c.ResetEpoch == 1 &&
            c.PendingAttemptId == 0 && c.CancelledAttempts == 1 && c.ResetInProgress &&
            c.ResetCount == 1,
            "began=" + began + ", epoch=" + epoch + ", cancelled=" + c.CancelledAttempts +
            ", pending=" + c.PendingAttemptId + " (cancelled attempt " + id + ")");

        var completed = c.TryCompleteReset(Tid, out var completeRefusal);
        Check("reset_completion_clears_latch",
            completed && completeRefusal == RefusalKind.None && !c.ResetInProgress &&
            c.CompletedResetCount == 1,
            "completed=" + completed + ", latch=" + c.ResetInProgress);

        // A second completion with no reset in progress is refused, and the latch stays clear.
        var again = c.TryCompleteReset(Tid, out var againRefusal);
        Check("duplicate_reset_completion_refused",
            !again && againRefusal == RefusalKind.NoResetInProgress && !c.ResetInProgress,
            "refusal=" + againRefusal);
    }

    private static void ResetVersusPending()
    {
        // Start inside the reset window: epoch is current, the fields are the previous world's.
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginReset(Tid, "title", out var epoch, out _);
        var begun = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid,
            epoch, out _, out var refusal);
        var completed = c.TryCompleteReset(Tid, out _);
        Check("reset_in_progress_refuses_start",
            !begun && refusal == RefusalKind.ResetInProgress && c.PendingAttemptId == 0 &&
            c.RefusalCount(RefusalKind.ResetInProgress) == 1 && completed,
            "refusal=" + refusal + ", epoch=" + epoch);

        // Negative control: without the in-progress guard the same start is accepted.
        var uncheckedCoordinator = new WorldReadyCoordinator(CorrelationMode.LoaderIdentity,
            honorResetInProgress: false);
        uncheckedCoordinator.TrySetGameLoopThread(Tid);
        uncheckedCoordinator.TryBeginReset(Tid, "title", out var uncheckedEpoch, out _);
        var uncheckedBegun = uncheckedCoordinator.TryBeginAttempt(true,
            WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, uncheckedEpoch, out _, out var uncheckedRefusal);
        Check("reset_guard_absent_accepts_window_start",
            uncheckedBegun && uncheckedRefusal == RefusalKind.None &&
            uncheckedCoordinator.PendingAttemptId != 0,
            "begun=" + uncheckedBegun + ", pending=" + uncheckedCoordinator.PendingAttemptId +
            " (negative control: this is the window the guard closes)");

        // Completion inside the reset window is refused, and does not become "no pending".
        c = NewCoordinator();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        c.TryBeginReset(Tid, "title", out _, out _);
        var outcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("reset_in_progress_refuses_completion",
            !outcome.Accepted && outcome.Refusal == RefusalKind.ResetInProgress &&
            c.ObservationCount == 0,
            "refusal=" + outcome.Refusal);

        // A repeated reset bumps the epoch again and cancels nothing more.
        c = NewCoordinator();
        c.TryBeginReset(Tid, "first", out _, out _);
        c.TryCompleteReset(Tid, out _);
        c.TryBeginReset(Tid, "second", out var secondEpoch, out _);
        c.TryCompleteReset(Tid, out _);
        Check("repeated_reset_counts_and_epoch",
            secondEpoch == 2 && c.ResetCount == 2 && c.CompletedResetCount == 2 &&
            c.CancelledAttempts == 0 && c.PendingAttemptId == 0,
            "epoch=" + secondEpoch + ", resets=" + c.ResetCount + ", cancelled=" + c.CancelledAttempts);

        // Normal retry after a reset still produces exactly one observation.
        c = NewCoordinator();
        var retryLoader = new TestLoader();
        c.TryBeginReset(Tid, "title", out _, out _);
        c.TryCompleteReset(Tid, out _);
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, retryLoader, Tid,
            c.ResetEpoch, out var retryId, out _);
        var retry = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, retryLoader, Tid);
        Check("reset_then_retry_plus_one",
            retry.Accepted && retry.AttemptId == retryId && c.ObservationCount == 1,
            "observed=" + c.ObservationCount);

        // A new game after a reset has no loader token: accepted, but attribution stays unproven.
        c = NewCoordinator();
        c.TryBeginReset(Tid, "title", out _, out _);
        c.TryCompleteReset(Tid, out _);
        var ngBegun = c.TryBeginAttempt(false, 0, null, Tid, c.ResetEpoch, out _, out var ngRefusal);
        var ng = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, null, Tid);
        Check("new_game_after_reset_unproven",
            ngBegun && ng.Accepted && c.ObservationCount == 1 &&
            ng.Observation is { Kind: AttemptKind.NewGame, Basis: AttributionBasis.None } &&
            ng.Observation.AttemptOwnershipProven == false,
            "begun=" + ngBegun + ", refusal=" + ngRefusal + ", basis=" + ng.Observation?.Basis);

        // An aborted reset (exception before the normal return) keeps the latch; the next
        // completed reset heals it.
        c = NewCoordinator();
        c.TryBeginReset(Tid, "throws", out _, out _);
        var afterAbort = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader,
            Tid, c.ResetEpoch, out _, out var abortRefusal);
        c.TryBeginReset(Tid, "next reset", out _, out _);
        c.TryCompleteReset(Tid, out _);
        var afterHeal = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader,
            Tid, c.ResetEpoch, out _, out var healedRefusal);
        Check("reset_abnormal_exit_then_next_reset_heals",
            !afterAbort && abortRefusal == RefusalKind.ResetInProgress && afterHeal &&
            healedRefusal == RefusalKind.None,
            "afterAbort=" + abortRefusal + ", afterHeal=" + afterHeal + "/" + healedRefusal);

        // A stale-epoch start must not touch the newer pending attempt.
        c = NewCoordinator();
        var epochBefore = c.ResetEpoch;
        c.TryBeginReset(Tid, "title", out _, out _);
        c.TryCompleteReset(Tid, out _);
        var loaderB = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB, Tid,
            c.ResetEpoch, out var bId, out _);
        var staleBegin = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB,
            Tid, epochBefore, out _, out var staleBeginRefusal);
        var bStillPending = c.PendingAttemptId == bId;
        var bOutcome = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);
        Check("stale_epoch_begin_preserves_newer_pending",
            !staleBegin && staleBeginRefusal == RefusalKind.ResetEpochChanged && bStillPending &&
            bOutcome.Accepted && bOutcome.AttemptId == bId && c.ObservationCount == 1,
            "staleBegin=" + staleBeginRefusal + ", bPending=" + bStillPending);
    }

    private static void ResetCommitOrder()
    {
        // Completion committed first, reset second: the observation stands, the reset only bumps
        // the epoch and cancels nothing.
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        c.TryBeginReset(Tid, "title", out var epoch, out _);
        c.TryCompleteReset(Tid, out _);
        Check("completion_then_reset_keeps_one",
            c.ObservationCount == 1 && c.CancelledAttempts == 0 && epoch == 1 &&
            string.Join(">", c.Signals.Select(s => s.Kind)) ==
            "StartAccepted>CompletionAccepted>ResetBegan>ResetCompleted",
            "observations=" + c.ObservationCount + ", signals=" + SignalPath(c));

        // Reset committed first, completion second: nothing to consume.
        c = NewCoordinator();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out _, out _);
        c.TryBeginReset(Tid, "title", out _, out _);
        var duringReset = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        c.TryCompleteReset(Tid, out _);
        var afterReset = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loader, Tid);
        Check("reset_then_completion_order",
            !duringReset.Accepted && duringReset.Refusal == RefusalKind.ResetInProgress &&
            !afterReset.Accepted && afterReset.Refusal == RefusalKind.NoPendingAttempt &&
            c.ObservationCount == 0,
            "during=" + duringReset.Refusal + ", after=" + afterReset.Refusal);
    }

    /// <summary>
    /// Counterexample for loader identity: a delayed completion of attempt A reads whatever
    /// <c>currentLoader</c> holds now, which is B's loader. Reference equality then matches and the
    /// completion is accepted as B. This is why loader identity is recorded as
    /// <see cref="AttributionBasis.LoaderReference"/> and never as proven ownership.
    /// </summary>
    private static void LateCompletionReadsBLoader()
    {
        var c = NewCoordinator();
        var loaderA = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderA, Tid, out _, out _);
        c.TryBeginReset(Tid, "cancel A", out _, out _);
        c.TryCompleteReset(Tid, out _);

        var loaderB = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loaderB, Tid,
            c.ResetEpoch, out var bId, out _);

        // A's late completion: it reads the global currentLoader, which is now B's object.
        var lateA = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);
        var bLater = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, loaderB, Tid);

        Check("late_completion_reads_b_loader",
            lateA.Accepted && lateA.AttemptId == bId &&
            lateA.Observation is { Basis: AttributionBasis.LoaderReference } &&
            lateA.Observation.AttemptOwnershipProven == false &&
            !bLater.Accepted && bLater.Refusal == RefusalKind.AlreadyConsumed &&
            c.ObservationCount == 1,
            "acceptedAsB=" + (lateA.AttemptId == bId) + ", basis=" + lateA.Observation?.Basis +
            ", bRealCompletion=" + bLater.Refusal +
            " (loader identity cannot prove this completion belongs to B)");
    }

    private static void ResetThreadCases()
    {
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid, out var id, out _);
        var epochBefore = c.ResetEpoch;

        RefusalKind wrongRefusal = RefusalKind.None;
        var began = true;
        var thread = new Thread(() =>
        {
            began = c.TryBeginReset(Environment.CurrentManagedThreadId, "wrong thread", out _,
                out wrongRefusal);
        });
        thread.Start();
        thread.Join();
        Check("reset_wrong_thread_refused_preserves_pending",
            !began && wrongRefusal == RefusalKind.WrongThread && c.ResetEpoch == epochBefore &&
            !c.ResetInProgress && c.PendingAttemptId == id &&
            c.ResetRefusalCount(RefusalKind.WrongThread) == 1,
            "began=" + began + ", refusal=" + wrongRefusal + ", pending=" + c.PendingAttemptId);

        // A reset completion from the wrong thread is refused too, and does not clear the latch.
        c.TryBeginReset(Tid, "title", out _, out _);
        RefusalKind wrongComplete = RefusalKind.None;
        var completed = true;
        var completeThread = new Thread(() =>
        {
            completed = c.TryCompleteReset(Environment.CurrentManagedThreadId, out wrongComplete);
        });
        completeThread.Start();
        completeThread.Join();
        Check("reset_completion_wrong_thread_refused",
            !completed && wrongComplete == RefusalKind.WrongThread && c.ResetInProgress,
            "completed=" + completed + ", refusal=" + wrongComplete);
        c.TryCompleteReset(Tid, out _);

        // With no thread authority the reset boundary is accepted but nothing else is claimed.
        var unknown = new WorldReadyCoordinator();
        var unknownBegun = unknown.TryBeginReset(Tid, "no authority", out var unknownEpoch, out _);
        var unknownCompleted = unknown.TryCompleteReset(Tid, out _);
        Check("reset_on_unknown_thread_accepted",
            unknownBegun && unknownCompleted && unknownEpoch == 1 && unknown.ResetCount == 1 &&
            unknown.GameLoopThreadId == 0,
            "began=" + unknownBegun + ", epoch=" + unknownEpoch);

        // Correct thread: accepted, and the signal trace records the ordering.
        var ordered = NewCoordinator();
        ordered.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid,
            out _, out _);
        ordered.TryBeginReset(Tid, "title", out _, out _);
        ordered.TryCompleteReset(Tid, out _);
        Check("reset_correct_thread_signal_order",
            SignalPath(ordered) == "StartAccepted>ResetBegan>ResetCompleted",
            "signals=" + SignalPath(ordered));
    }

    // ------------------------------------------------------- section 1b: attempt ownership (P.2)

    private static WorldReadyCoordinator NewOwnershipCoordinator()
    {
        var coordinator = new WorldReadyCoordinator(CorrelationMode.StateMachineIdentity);
        coordinator.TrySetGameLoopThread(Tid);
        return coordinator;
    }

    private static void AttemptOwnershipCases()
    {
        OwnershipCompletionOnce();
        ForeignIdentityPreservesNewerPending();
        StaleAdvanceWithNewerIdentityCannotComplete();
        MissingIdentityPreservesPending();
        UnprovenPendingIdentityRefused();
        OwnedWrongThreadPreserves();
        OwnedNotReadyConsumesWithoutObservation();
        FailedLoadConsumesWithoutObservation();
        AdvanceDuringResetRefused();
        DayStartedEdgeCannotCompleteLoad();
        ReloadAndCrossDay();
        AdvanceVersusResetRace();
    }

    private static void OwnershipCompletionOnce()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        var begun = c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid,
            out var id, out var refusal);
        var first = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        var second = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("ownership_completion_once",
            begun && refusal == RefusalKind.None &&
            first.Kind == AdvanceOutcomeKind.Completed && first.OwnershipVerified &&
            first.AttemptId == id &&
            first.Observation is
            {
                AttemptOwnershipProven: true,
                Basis: AttributionBasis.LoadStateMachine,
                Kind: AttemptKind.Load,
            } &&
            !second.Kind.Equals(AdvanceOutcomeKind.Completed) &&
            second.Refusal == RefusalKind.AlreadyConsumed &&
            c.ObservationCount == 1,
            "begun=" + begun + ", kind=" + first.Kind + ", basis=" + first.Observation?.Basis +
            ", ownership=" + first.Observation?.AttemptOwnershipProven +
            ", duplicate=" + second.Refusal + ", observations=" + c.ObservationCount);
    }

    private static void ForeignIdentityPreservesNewerPending()
    {
        var c = NewOwnershipCoordinator();
        var loaderA = new TestLoader();
        c.BeginLoad(loaderA, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _, out _);
        c.TryBeginReset(Tid, "cancel A", out _, out _);
        c.TryCompleteReset(Tid, out _);

        var loaderB = new TestLoader();
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var bId,
            out _);

        // A's completion edge names A's own object: it is foreign to B and must not touch it.
        var foreign = c.Advance(loaderA, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        var preserved = c.PendingAttemptId == bId;

        var real = c.Advance(loaderB, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("foreign_identity_preserves_newer_pending",
            foreign.Kind == AdvanceOutcomeKind.Refused &&
            foreign.Refusal == RefusalKind.ForeignAttemptIdentity && foreign.PendingPreserved &&
            preserved && real.Kind == AdvanceOutcomeKind.Completed && real.AttemptId == bId &&
            c.ObservationCount == 1 && c.RefusalCount(RefusalKind.ForeignAttemptIdentity) == 1,
            "foreign=" + foreign.Refusal + ", preserved=" + preserved + ", observations=" +
            c.ObservationCount);
    }

    /// <summary>
    /// The P.2 replacement for counterexample B: A's late advance that reads B's loader object still
    /// cannot observe or clear B, because B is still in the loading mode. Only an advance that sees
    /// the playing mode — that is, B's own enumerator flipping it — can complete B.
    /// </summary>
    private static void StaleAdvanceWithNewerIdentityCannotComplete()
    {
        var c = NewOwnershipCoordinator();
        var loaderA = new TestLoader();
        c.BeginLoad(loaderA, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _, out _);
        c.TryBeginReset(Tid, "cancel A", out _, out _);
        c.TryCompleteReset(Tid, out _);

        var loaderB = new TestLoader();
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var bId,
            out _);

        var stale = c.Advance(loaderB, WorldReadyCoordinator.LoadingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        var preserved = c.PendingAttemptId == bId;
        var observedAfterStale = c.ObservationCount;

        var real = c.Advance(loaderB, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("stale_advance_cannot_complete_b",
            stale.Kind == AdvanceOutcomeKind.InProgress && preserved && observedAfterStale == 0 &&
            real.Kind == AdvanceOutcomeKind.Completed && real.AttemptId == bId &&
            c.ObservationCount == 1,
            "stale=" + stale.Kind + ", observedAfterStale=" + observedAfterStale +
            ", real=" + real.Kind + ", observations=" + c.ObservationCount);
    }

    private static void MissingIdentityPreservesPending()
    {
        var c = NewOwnershipCoordinator();
        var loaderB = new TestLoader();
        c.BeginLoad(loaderB, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var bId,
            out _);

        var missing = c.Advance(null, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("missing_identity_preserves_pending",
            missing.Kind == AdvanceOutcomeKind.Refused &&
            missing.Refusal == RefusalKind.MissingAttemptIdentity && missing.PendingPreserved &&
            c.PendingAttemptId == bId && c.ObservationCount == 0,
            "refusal=" + missing.Refusal + ", pending=" + c.PendingAttemptId +
            ", observations=" + c.ObservationCount);
    }

    private static void UnprovenPendingIdentityRefused()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        // The legacy start edge records a loader but no proven identity.
        c.TryBeginAttempt(true, WorldReadyCoordinator.LoadingGameMode, loader, Tid, out var id,
            out _);
        var advance = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("unproven_pending_identity_refused",
            advance.Kind == AdvanceOutcomeKind.Refused &&
            advance.Refusal == RefusalKind.MissingAttemptIdentity && advance.PendingPreserved &&
            c.PendingAttemptId == id && c.ObservationCount == 0,
            "refusal=" + advance.Refusal + ", pending=" + c.PendingAttemptId);
    }

    private static void OwnedWrongThreadPreserves()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var id,
            out _);

        LoadAdvanceOutcome? off = null;
        var thread = new Thread(() =>
        {
            off = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
                hasLoadedGame: true, Environment.CurrentManagedThreadId);
        });
        thread.Start();
        thread.Join();

        Check("owned_wrong_thread_preserves",
            off is
            {
                Kind: AdvanceOutcomeKind.Refused,
                Refusal: RefusalKind.OwnedButWrongThread,
                OwnershipVerified: true,
                PendingPreserved: true,
            } &&
            c.PendingAttemptId == id && c.ObservationCount == 0 &&
            c.RefusalCount(RefusalKind.OwnedButWrongThread) == 1,
            "wrong=" + off?.Refusal + ", owned=" + off?.OwnershipVerified +
            ", pending=" + c.PendingAttemptId + " (defined: preserve, an off-thread advance is not " +
            "trustworthy evidence the attempt ended)");
    }

    private static void OwnedNotReadyConsumesWithoutObservation()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _,
            out _);
        var advance = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: false, Tid);
        Check("owned_not_ready_consumes_without_observation",
            advance.Kind == AdvanceOutcomeKind.Failed && advance.OwnershipVerified &&
            advance.Refusal == RefusalKind.OwnedButWorldNotLoaded && advance.PendingCleared &&
            !advance.PendingPreserved && c.PendingAttemptId == 0 && c.ObservationCount == 0 &&
            c.OwnedTerminalWithoutObservation == 1,
            "refusal=" + advance.Refusal + ", cleared=" + advance.PendingCleared +
            ", observations=" + c.ObservationCount + ", ownedTerminal=" +
            c.OwnedTerminalWithoutObservation);
    }

    private static void FailedLoadConsumesWithoutObservation()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _,
            out _);
        var advance = c.Advance(loader, WorldReadyCoordinator.LoadingGameMode, moved: false,
            hasLoadedGame: false, Tid);
        Check("failed_load_consumes_without_observation",
            advance.Kind == AdvanceOutcomeKind.Failed && advance.OwnershipVerified &&
            advance.Refusal == RefusalKind.LoadFailed && advance.PendingCleared &&
            c.PendingAttemptId == 0 && c.ObservationCount == 0 &&
            c.OwnedTerminalWithoutObservation == 1,
            "refusal=" + advance.Refusal + ", observations=" + c.ObservationCount);
    }

    private static void AdvanceDuringResetRefused()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _,
            out _);
        c.TryBeginReset(Tid, "title", out _, out _);
        var advance = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);
        Check("advance_during_reset_refused",
            advance.Kind == AdvanceOutcomeKind.Refused &&
            advance.Refusal == RefusalKind.ResetInProgress && c.ObservationCount == 0 &&
            c.PendingAttemptId == 0,
            "refusal=" + advance.Refusal + ", observations=" + c.ObservationCount);
    }

    /// <summary>
    /// The OnDayStarted edge cannot complete a P.2 load attempt: it carries no identity, and the real
    /// success path leaves <c>currentLoader</c> either null or pointing at a newer attempt.
    /// </summary>
    private static void DayStartedEdgeCannotCompleteLoad()
    {
        var c = NewOwnershipCoordinator();
        var loader = new TestLoader();
        c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var id,
            out _);
        var dayStarted = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, null, Tid);
        Check("day_started_edge_cannot_complete_load",
            !dayStarted.Accepted &&
            dayStarted.Refusal == RefusalKind.MissingAttemptIdentity &&
            dayStarted.PendingPreserved && c.PendingAttemptId == id && c.ObservationCount == 0,
            "refusal=" + dayStarted.Refusal + ", preserved=" + c.PendingAttemptId +
            " (the day-started hook reads a global, not an attempt identity)");
    }

    private static void ReloadAndCrossDay()
    {
        var c = NewOwnershipCoordinator();
        var first = new TestLoader();
        c.BeginLoad(first, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var firstId,
            out _);
        c.Advance(first, WorldReadyCoordinator.PlayingGameMode, moved: true, hasLoadedGame: true, Tid);
        var crossDay = c.Complete(WorldReadyCoordinator.PlayingGameMode, true, null, Tid);

        var second = new TestLoader();
        c.BeginLoad(second, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out var secondId,
            out _);
        var secondOutcome = c.Advance(second, WorldReadyCoordinator.PlayingGameMode, moved: true,
            hasLoadedGame: true, Tid);

        Check("reload_plus_one_cross_day_zero",
            secondOutcome.Kind == AdvanceOutcomeKind.Completed && secondId > firstId &&
            !crossDay.Accepted && c.ObservationCount == 2,
            "observations=" + c.ObservationCount + ", crossDay=" + crossDay.Refusal +
            " (a normal cross-day is not a first-load completion)");
    }

    private static void AdvanceVersusResetRace()
    {
        var violations = 0;
        var completedWins = 0;
        var resetWins = 0;
        var concurrent = 0;

        for (var i = 0; i < 100; i++)
        {
            var c = NewOwnershipCoordinator();
            var loader = new TestLoader();
            c.BeginLoad(loader, WorldReadyCoordinator.LoadingGameMode, c.ResetEpoch, Tid, out _,
                out _);

            if (i % 3 == 0)
            {
                // Deterministic ordering 1: the completion commits, then the reset lands.
                var outcome = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
                    hasLoadedGame: true, Tid);
                c.TryBeginReset(Tid, "after completion", out _, out _);
                if (outcome.Kind == AdvanceOutcomeKind.Completed && c.ObservationCount == 1 &&
                    c.PendingAttemptId == 0)
                {
                    completedWins++;
                }
                else
                {
                    violations++;
                }

                continue;
            }

            if (i % 3 == 1)
            {
                // Deterministic ordering 2: the reset commits first, then the advance arrives.
                c.TryBeginReset(Tid, "before completion", out _, out _);
                var outcome = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
                    hasLoadedGame: true, Tid);
                if (outcome.Kind != AdvanceOutcomeKind.Completed && c.ObservationCount == 0)
                {
                    resetWins++;
                }
                else
                {
                    violations++;
                }

                continue;
            }

            // Genuine concurrency: both threads released together, invariants only.
            concurrent++;
            LoadAdvanceOutcome? raced = null;
            using var barrier = new Barrier(2);
            var thread = new Thread(() =>
            {
                barrier.SignalAndWait();
                raced = c.Advance(loader, WorldReadyCoordinator.PlayingGameMode, moved: true,
                    hasLoadedGame: true, Tid);
            });
            thread.Start();
            barrier.SignalAndWait();
            c.TryBeginReset(Tid, "race", out _, out _);
            thread.Join();

            if (c.ObservationCount > 1)
            {
                violations++;
            }

            if (raced is { Kind: AdvanceOutcomeKind.Completed })
            {
                if (c.ObservationCount != 1)
                {
                    violations++;
                }
            }
            else if (c.ObservationCount != 0)
            {
                violations++;
            }
        }

        Check("advance_versus_reset_race_invariants",
            violations == 0 && completedWins > 0 && resetWins > 0 && concurrent > 0,
            "100 races: completionFirst=" + completedWins + ", resetFirst=" + resetWins +
            ", concurrent=" + concurrent + ", violations=" + violations);
    }

    // ------------------------------------------------------------------ section 2: synthetic IL

    private static void SyntheticCases()
    {
        SyntheticSuccess();
        SyntheticBranchToRet();
        SyntheticExceptionNoCompletion();
        SyntheticRejections();
        SyntheticEHEndBoundary();
        SyntheticStaleCompletionThroughHooks();
        SyntheticResetThroughHooks();
        SyntheticStaleStartRace();
        SyntheticMidResetWindow();
        SyntheticLateCompletionReadsBLoader();
        SyntheticResetExceptionLeavesLatch();
        SyntheticResetShapeRejections();
        SyntheticEpochOrderRegression();
        SyntheticResetEHEndBoundary();
        SyntheticOwnershipCases();
    }

    private static void SyntheticOwnershipCases()
    {
        SyntheticAdvanceShape();
        SyntheticAdvanceCompletesOnce();
        SyntheticAdvanceForeignIdentity();
        SyntheticAdvanceWrongThread();
        SyntheticAdvanceMissingRejected();
        SyntheticAdvanceHookShapeRejected();
        SyntheticCreationCases();
    }

    // -------------------------------------------------- section 2b: P.3 creation edge (executed)

    private static void SyntheticCreationCases()
    {
        SyntheticCreationShape();
        SyntheticCreationIdentityIsFactoryResult();
        SyntheticCreationCompletesOnce();
        SyntheticStaleEntryDoesNotSteal();
        SyntheticCreationEdgeMissingRejected();
    }

    private static void SyntheticCreationShape()
    {
        var fixture = SyntheticFixture.Build("create-shape");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type,
            SyntheticFixture.SaveGameType);
        var result = PrototypeInjector.Inject(targets, fixture.Hooks);
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);
        Check("synthetic_creation_shape",
            result.LoaderCreationCalls == 1 && verification.Ok &&
            verification.LoaderCreationCalls == 1 &&
            verification.LoaderCreationIdentityFromFactory && verification.LoaderWriteIntact &&
            verification.LoaderCreationSiteUnprotected && verification.LoaderCreationEpochFirst &&
            result.LoaderCreationMaxStackBefore == 2 && result.LoaderCreationMaxStackAfter == 3,
            "calls=" + verification.LoaderCreationCalls + ", fromFactory=" +
            verification.LoaderCreationIdentityFromFactory + ", writeIntact=" +
            verification.LoaderWriteIntact + ", epochFirst=" + verification.LoaderCreationEpochFirst +
            ", unprotected=" + verification.LoaderCreationSiteUnprotected + ", maxstack=" +
            result.LoaderCreationMaxStackBefore + "->" + result.LoaderCreationMaxStackAfter +
            ", problems=" + string.Join("; ", verification.Problems));
    }

    /// <summary>
    /// The identity the hook receives must be the object the creation call returned, not a value read
    /// back from <c>currentLoader</c>.
    /// </summary>
    private static void SyntheticCreationIdentityIsFactoryResult()
    {
        var fixture = SyntheticFixture.Build("create-id");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type,
            SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "create-id");

        var sink = new RecordingSink();
        PrototypeBridge.Install(sink);
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var identity = sink.LastCreationIdentity;
            var stored = GetStatic<object>(assembly, "currentLoader");
            Check("synthetic_creation_identity_is_factory_result",
                sink.CreationCount == 1 && identity is not null &&
                ReferenceEquals(identity, SyntheticGate.LastCreated) &&
                ReferenceEquals(identity, stored) && sink.LastCreationGameMode == 6,
                "calls=" + sink.CreationCount + ", isFactory=" +
                ReferenceEquals(identity, SyntheticGate.LastCreated) + ", isStored=" +
                ReferenceEquals(identity, stored) + ", mode=" + sink.LastCreationGameMode);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// Creation -> non-owning entry -> advance twice: exactly one observation, owned by the created
    /// state machine, and a duplicate advance cannot produce a second one.
    /// </summary>
    private static void SyntheticCreationCompletesOnce()
    {
        var fixture = SyntheticFixture.Build("create-once");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type,
            SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "create-once");

        var coordinator = NewOwnershipCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var pending = coordinator.PendingAttemptId;
            var created = coordinator.AttemptsCreated == 1 && pending != 0;

            InvokeLoad(assembly, true);
            var entryMatches = coordinator.LoadEntryIdentityMatches == 1;

            SetStatic(assembly, "hasLoadedGame", true);
            InvokeAdvance(assembly);
            var stillPending = coordinator.PendingAttemptId == pending;

            // The enumerator itself performs the success handoff by flipping the mode.
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);
            var observed = coordinator.ObservationCount;
            InvokeAdvance(assembly);

            Check("synthetic_creation_completes_once",
                created && entryMatches && stillPending && observed == 1 &&
                coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptOwnershipProven &&
                coordinator.Observations[0].AttemptId == pending,
                "created=" + created + ", entryMatches=" + entryMatches + ", stillPending=" +
                stillPending + ", observations=" + coordinator.ObservationCount);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// The brief's counterexample, executed through the injected IL: A's delayed worker enters
    /// <c>loadForNewGame(true)</c> after B already owns <c>currentLoader</c>. The entry may only be
    /// recorded; B keeps the pending attempt and completes exactly once.
    /// </summary>
    private static void SyntheticStaleEntryDoesNotSteal()
    {
        var fixture = SyntheticFixture.Build("create-stale");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type,
            SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "create-stale");

        var coordinator = NewOwnershipCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var pendingB = coordinator.PendingAttemptId;

            // A's entry: the same global loader, but A has no identity of its own.
            InvokeLoad(assembly, true);
            var stillB = coordinator.PendingAttemptId == pendingB;
            var superseded = coordinator.SupersededAttempts;
            var observationsBefore = coordinator.ObservationCount;

            SetStatic(assembly, "hasLoadedGame", true);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);

            Check("synthetic_stale_entry_does_not_steal",
                stillB && superseded == 0 && observationsBefore == 0 &&
                coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptId == pendingB &&
                coordinator.LoadEntryIdentityMatches == 1,
                "stillB=" + stillB + ", superseded=" + superseded + ", observations=" +
                coordinator.ObservationCount + ", attempt=" +
                (coordinator.ObservationCount == 1 ? coordinator.Observations[0].AttemptId : 0) + "/" +
                pendingB);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticCreationEdgeMissingRejected()
    {
        var fixture = SyntheticFixture.Build("create-missing", withCreation: false);
        CheckThrows("synthetic_creation_edge_missing_rejected", () =>
            PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type,
                SyntheticFixture.SaveGameType));
    }

    private static void SyntheticAdvanceShape()
    {
        var fixture = SyntheticFixture.Build("adv-shape");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        var result = PrototypeInjector.Inject(targets, fixture.Hooks);
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);
        Check("synthetic_advance_shape",
            result.AdvanceCalls == 1 && verification.Ok && verification.AdvanceCalls == 1 &&
            verification.AdvanceIdentityFromLocal && verification.AdvanceGuardsIntact &&
            verification.AdvanceSiteUnprotected,
            "adv=" + verification.AdvanceCalls + ", identityFromLocal=" +
            verification.AdvanceIdentityFromLocal + ", guards=" + verification.AdvanceGuardsIntact +
            ", unprotected=" + verification.AdvanceSiteUnprotected + ", maxstack=" +
            result.AdvanceMaxStackBefore + "->" + result.AdvanceMaxStackAfter + ", problems=" +
            string.Join("; ", verification.Problems));
    }

    /// <summary>
    /// Write -> reload -> execute: the identity-carrying completion edge completes a load attempt once
    /// and ignores its duplicate, entirely through the injected IL, the bridge and the coordinator.
    /// </summary>
    private static void SyntheticAdvanceCompletesOnce()
    {
        var fixture = SyntheticFixture.Build("adv-once");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "adv-once");

        var coordinator = NewOwnershipCoordinator();
        var sink = new CoordinatorSink(coordinator);
        PrototypeBridge.Install(sink);
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true, true };
            InvokeCreation(assembly);
            SetStatic(assembly, "hasLoadedGame", true);

            var pending = coordinator.PendingAttemptId;
            InvokeAdvance(assembly);
            var stillPending = coordinator.PendingAttemptId == pending;

            // The enumerator itself performs the success handoff by flipping the mode.
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);
            var observed = coordinator.ObservationCount;
            InvokeAdvance(assembly);

            Check("synthetic_advance_completes_once",
                stillPending && observed == 1 && coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptOwnershipProven &&
                coordinator.Observations[0].Basis == AttributionBasis.LoadStateMachine &&
                coordinator.Observations[0].AttemptId == pending &&
                coordinator.RefusalCount(RefusalKind.AlreadyConsumed) == 1,
                "pendingAfterFirst=" + stillPending + ", observations=" + coordinator.ObservationCount +
                ", basis=" + (coordinator.ObservationCount == 1
                    ? coordinator.Observations[0].Basis
                    : AttributionBasis.None) +
                ", ownership=" + (coordinator.ObservationCount == 1 &&
                                  coordinator.Observations[0].AttemptOwnershipProven));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// A -> reset -> B -> A's advance naming A's object: refused as foreign, B preserved, B then
    /// completes exactly once. Runs through the injected IL, not the coordinator alone.
    /// </summary>
    private static void SyntheticAdvanceForeignIdentity()
    {
        var fixture = SyntheticFixture.Build("adv-foreign");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "adv-foreign");

        var coordinator = NewOwnershipCoordinator();
        var sink = new CoordinatorSink(coordinator);
        PrototypeBridge.Install(sink);
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true, true };
            InvokeCreation(assembly);
            var loaderA = SyntheticGate.LastCreated;
            SetStatic(assembly, "hasLoadedGame", true);

            InvokeReset(assembly);

            SyntheticGate.NextLoaderScript = new[] { true, true, true };
            InvokeCreation(assembly);
            var loaderB = SyntheticGate.LastCreated;
            SetStatic(assembly, "hasLoadedGame", true);
            var bId = coordinator.PendingAttemptId;

            // A's stale advance can only see the loading mode and A's own object.
            SetStatic(assembly, "currentLoader", loaderA);
            InvokeAdvance(assembly);
            var preserved = coordinator.PendingAttemptId == bId;

            SetStatic(assembly, "currentLoader", loaderB);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);

            Check("synthetic_advance_foreign_identity_preserves_b",
                preserved && coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptId == bId &&
                coordinator.RefusalCount(RefusalKind.ForeignAttemptIdentity) == 1,
                "preserved=" + preserved + ", observations=" + coordinator.ObservationCount +
                ", foreignRefusals=" + coordinator.RefusalCount(RefusalKind.ForeignAttemptIdentity));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticAdvanceWrongThread()
    {
        var fixture = SyntheticFixture.Build("adv-thread");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "adv-thread");

        var coordinator = NewOwnershipCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true, true };
            InvokeCreation(assembly);
            SetStatic(assembly, "hasLoadedGame", true);
            var pending = coordinator.PendingAttemptId;
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);

            var thread = new Thread(() => InvokeAdvance(assembly));
            thread.Start();
            thread.Join();

            Check("synthetic_advance_wrong_thread_preserves",
                coordinator.RefusalCount(RefusalKind.OwnedButWrongThread) == 1 &&
                coordinator.PendingAttemptId == pending && coordinator.ObservationCount == 0,
                "wrongThreadRefusals=" +
                coordinator.RefusalCount(RefusalKind.OwnedButWrongThread) +
                ", pending=" + coordinator.PendingAttemptId + ", observations=" +
                coordinator.ObservationCount);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticAdvanceMissingRejected()
    {
        var fixture = SyntheticFixture.Build("adv-missing", withAdvance: false);
        CheckThrows("synthetic_advance_edge_missing_rejected", () =>
            PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType));
    }

    private static void SyntheticAdvanceHookShapeRejected()
    {
        var fixture = SyntheticFixture.Build("adv-hookshape");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        var bad = new MethodReference(PrototypeInjector.AdvanceHookName, fixture.Module.TypeSystem.Void,
            fixture.AdvanceHook.DeclaringType)
        {
            HasThis = false,
        };
        bad.Parameters.Add(new ParameterDefinition(fixture.Module.TypeSystem.Object));
        var badHooks = new PrototypeHooks(fixture.ResetBeganHook, fixture.ResetCompletedHook,
            fixture.GetResetEpochHook, fixture.StartHook, fixture.CompletionHook, bad,
            fixture.LoadEnumeratorCreatedHook);
        CheckThrows("synthetic_advance_hook_shape_rejected", () =>
            PrototypeInjector.Inject(targets, badHooks));
    }

    private static void SyntheticSuccess()
    {
        var fixture = SyntheticFixture.Build("ok");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        var result = PrototypeInjector.Inject(targets, fixture.Hooks);
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);
        Check("synthetic_injection_shape",
            result.WorldLoadingCalls == 1 && result.DayCompletedCalls == 1 &&
            result.ResetEntryCalls == 1 && result.ResetCompletedCalls == 1 &&
            verification.Ok && verification.EpochReadFirst,
            "reset=" + result.ResetEntryCalls + "/" + result.ResetCompletedCalls +
            ", start=" + result.WorldLoadingCalls + ", completion=" + result.DayCompletedCalls +
            ", epochFirst=" + verification.EpochReadFirst +
            ", problems=" + string.Join("; ", verification.Problems));

        var assembly = Load(fixture, "ok");
        var recorder = new RecordingSink();
        PrototypeBridge.Install(recorder);
        try
        {
            var loader = new TestLoader();
            SetStatic(assembly, "currentLoader", loader);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.LoadScreenGameMode);
            var startThread = new Thread(() => InvokeLoad(assembly, true));
            startThread.Start();
            startThread.Join();

            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeDayStarted(assembly);

            Check("synthetic_hooks_execute_once",
                recorder.LoadingCount == 1 && recorder.CompletedCount == 1 &&
                recorder.LastLoadedGame && recorder.LastGameMode == WorldReadyCoordinator.PlayingGameMode &&
                recorder.LastHasLoadedGame && ReferenceEquals(recorder.LastLoader, loader),
                "loading=" + recorder.LoadingCount + ", completed=" + recorder.CompletedCount +
                ", mode=" + recorder.LastGameMode);

            Check("synthetic_start_thread_differs_from_completion",
                recorder.LoadingThreadId != recorder.CompletedThreadId,
                "start=" + recorder.LoadingThreadId + ", completion=" + recorder.CompletedThreadId);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }

        // End-to-end: real hook IL -> bridge -> coordinator. P.3: the attempt is registered at the
        // creation boundary (SaveGame.LoadAfterPermissionCheck), not at loadForNewGame.
        var coordinator = NewCoordinator();
        var sink = new CoordinatorSink(coordinator);
        PrototypeBridge.Install(sink);
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, false };
            InvokeCreation(assembly);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeAdvance(assembly);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);

            Check("synthetic_end_to_end_one_observation",
                coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptOwnershipProven &&
                coordinator.Observations[0].Kind == AttemptKind.Load,
                "observations=" + coordinator.ObservationCount + ", notes=" + string.Join("; ", sink.Notes));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticBranchToRet()
    {
        var fixture = SyntheticFixture.Build("branch", withFinally: false);
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);

        var assembly = Load(fixture, "branch");
        var recorder = new RecordingSink();
        PrototypeBridge.Install(recorder);
        try
        {
            SetStatic(assembly, "_gameMode", (byte)0);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeDayStarted(assembly);
            Check("synthetic_branch_to_ret_runs_completion",
                verification.Ok && recorder.CompletedCount == 1 &&
                GetStatic<int>(assembly, "BodyCount") == 0,
                "completed=" + recorder.CompletedCount + ", body=" + GetStatic<int>(assembly, "BodyCount"));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }

        // The same signal is refused by the coordinator when nothing is pending.
        var coordinator = NewCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            InvokeDayStarted(assembly);
            Check("synthetic_title_mode_completion_refused",
                coordinator.ObservationCount == 0 &&
                coordinator.RefusalCount(RefusalKind.NoPendingAttempt) == 1,
                "observations=" + coordinator.ObservationCount);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticExceptionNoCompletion()
    {
        var fixture = SyntheticFixture.Build("throw", throws: true);
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);

        var assembly = Load(fixture, "throw");
        var recorder = new RecordingSink();
        PrototypeBridge.Install(recorder);
        try
        {
            var threw = false;
            try
            {
                InvokeDayStarted(assembly);
            }
            catch (TargetInvocationException)
            {
                threw = true;
            }

            Check("synthetic_exception_no_completion",
                threw && recorder.CompletedCount == 0,
                "threw=" + threw + ", completed=" + recorder.CompletedCount);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticRejections()
    {
        var fixture = SyntheticFixture.Build("missing-state", withState: false);
        CheckThrows("synthetic_missing_state_rejected", () =>
            PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType));

        var ambiguous = SyntheticFixture.Build("ambiguous");
        var second = new MethodDefinition("loadForNewGame",
            Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig,
            ambiguous.Module.TypeSystem.Void);
        second.Parameters.Add(new ParameterDefinition("loadedGame", Mono.Cecil.ParameterAttributes.None,
            ambiguous.Module.TypeSystem.Boolean));
        second.Body.GetILProcessor().Emit(OpCodes.Ret);
        ambiguous.Game1.Methods.Add(second);
        CheckThrows("synthetic_ambiguous_overload_rejected", () =>
            PrototypeInjector.Resolve(ambiguous.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType));

        var retInTry = SyntheticFixture.Build("ret-in-try", retInsideTry: true);
        var retInTryTargets = PrototypeInjector.Resolve(retInTry.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        CheckThrows("synthetic_ret_in_try_rejected", () =>
            PrototypeInjector.Inject(retInTryTargets, retInTry.Hooks));

        var handlerOnly = SyntheticFixture.Build("handler-only", handlerOnlyRet: true);
        var handlerTargets = PrototypeInjector.Resolve(handlerOnly.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        CheckThrows("synthetic_handler_only_ret_rejected", () =>
            PrototypeInjector.Inject(handlerTargets, handlerOnly.Hooks));

        var twice = SyntheticFixture.Build("twice");
        var twiceTargets = PrototypeInjector.Resolve(twice.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(twiceTargets, twice.Hooks);
        CheckThrows("synthetic_double_inject_rejected", () =>
            PrototypeInjector.Inject(twiceTargets, twice.Hooks));

        var bypass = SyntheticFixture.Build("bypass", withFinally: false);
        var bypassTargets = PrototypeInjector.Resolve(bypass.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        var ret = bypass.OnDayStarted.Body.Instructions.Last();
        var bil = bypass.OnDayStarted.Body.GetILProcessor();
        bil.InsertBefore(ret, bil.Create(OpCodes.Call, bypass.CompletionHook));
        bil.InsertBefore(bypass.OnDayStarted.Body.Instructions[0], bil.Create(OpCodes.Br, ret));
        var bypassReport = PrototypeInjector.Verify(bypassTargets, bypass.Hooks);
        Check("synthetic_bypass_edge_rejected", !bypassReport.Ok,
            string.Join("; ", bypassReport.Problems));
    }

    private static void SyntheticEHEndBoundary()
    {
        var fixture = SyntheticFixture.Build("eh-end", withFinally: false);
        var method = fixture.OnDayStarted;
        var il = method.Body.GetILProcessor();
        method.Body.Instructions.Clear();
        method.Body.ExceptionHandlers.Clear();

        var tryStart = il.Create(OpCodes.Nop);
        var ret = il.Create(OpCodes.Ret);
        var leave = il.Create(OpCodes.Leave_S, ret);
        var handlerStart = il.Create(OpCodes.Pop);
        var handlerLeave = il.Create(OpCodes.Leave_S, ret);

        il.Append(tryStart);
        il.Append(leave);
        il.Append(handlerStart);
        il.Append(handlerLeave);
        il.Append(ret);

        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            TryStart = tryStart,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = ret,
            CatchType = fixture.Module.ImportReference(typeof(Exception)),
        });

        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var eh = method.Body.ExceptionHandlers[0];
        var hookStart = ret.Previous!.Previous!.Previous!.Previous!;
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);

        var assembly = Load(fixture, "eh-end");
        var recorder = new RecordingSink();
        PrototypeBridge.Install(recorder);
        try
        {
            InvokeDayStarted(assembly);
            Check("synthetic_handler_end_moves_with_hook",
                verification.Ok && ReferenceEquals(eh.HandlerEnd, hookStart) &&
                recorder.CompletedCount == 1,
                "handlerEndMoved=" + ReferenceEquals(eh.HandlerEnd, hookStart) +
                ", completed=" + recorder.CompletedCount);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticStaleCompletionThroughHooks()
    {
        var fixture = SyntheticFixture.Build("stale");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);

        var assembly = Load(fixture, "stale");
        var coordinator = NewCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var loaderA = SyntheticGate.LastCreated;

            coordinator.ResetWorld(Tid, "cancel A");

            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var loaderB = SyntheticGate.LastCreated;
            var pendingB = coordinator.PendingAttemptId;

            // Legacy (LoaderIdentity) completion edge: A's late completion reads A's loader and is
            // refused as stale, so B survives; B's own completion is then accepted by reference
            // equality — which is exactly why the identity mode is required (P.2 §4.4).
            SetStatic(assembly, "currentLoader", loaderA);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeDayStarted(assembly);
            var preserved = coordinator.PendingAttemptId == pendingB;
            var staleRefusals = coordinator.RefusalCount(RefusalKind.StaleLoaderEvidence);

            SetStatic(assembly, "currentLoader", loaderB);
            InvokeDayStarted(assembly);

            Check("synthetic_stale_completion_preserves_b",
                preserved && staleRefusals == 1 && coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptId == pendingB &&
                coordinator.Observations[0].AttemptOwnershipProven == false,
                "preserved=" + preserved + ", observations=" + coordinator.ObservationCount +
                ", staleRefusals=" + staleRefusals + ", basis=" +
                (coordinator.ObservationCount == 1
                    ? coordinator.Observations[0].Basis.ToString()
                    : "-"));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>Reset hooks fire from the injected IL and the latch closes on the normal return.</summary>
    private static void SyntheticResetThroughHooks()
    {
        var fixture = SyntheticFixture.Build("reset-ok");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "reset-ok");

        var coordinator = NewCoordinator();
        var sink = new CoordinatorSink(coordinator);
        PrototypeBridge.Install(sink);
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, false };
            InvokeCreation(assembly);
            SetStatic(assembly, "hasLoadedGame", true);

            InvokeReset(assembly);

            Check("synthetic_reset_hooks_execute_once",
                coordinator.ResetCount == 1 && coordinator.CompletedResetCount == 1 &&
                !coordinator.ResetInProgress && coordinator.ResetEpoch == 1 &&
                coordinator.PendingAttemptId == 0 && coordinator.CancelledAttempts == 1 &&
                GetStatic<int>(assembly, "ResetCount") == 1,
                "resets=" + coordinator.ResetCount + "/" + coordinator.CompletedResetCount +
                ", epoch=" + coordinator.ResetEpoch + ", cancelled=" + coordinator.CancelledAttempts +
                ", fixtureResets=" + GetStatic<int>(assembly, "ResetCount"));

            Check("synthetic_reset_clears_game_fields",
                GetStatic<byte>(assembly, "_gameMode") == 0 &&
                GetStatic<object?>(assembly, "currentLoader") is null &&
                !GetStatic<bool>(assembly, "hasLoadedGame"),
                "mode=" + GetStatic<byte>(assembly, "_gameMode") +
                ", loaderNull=" + (GetStatic<object?>(assembly, "currentLoader") is null) +
                ", hasLoadedGame=" + GetStatic<bool>(assembly, "hasLoadedGame"));

            // A start after the completed reset is accepted under the new epoch.
            SyntheticGate.NextLoaderScript = new[] { true, false };
            InvokeCreation(assembly);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeAdvance(assembly);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            InvokeAdvance(assembly);
            Check("synthetic_epoch_read_before_mode",
                coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].ResetEpoch == 1,
                "observations=" + coordinator.ObservationCount +
                ", observedEpoch=" + (coordinator.ObservationCount == 1
                    ? coordinator.Observations[0].ResetEpoch
                    : -1));
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// Race 1 (counterexample C): the worker read the epoch, then the reset lands, then the stale
    /// start is committed. Goes through the written assembly, the injected IL, the bridge and the
    /// coordinator. Deterministic: the test-side sink blocks between the epoch read and the commit.
    /// </summary>
    private static void SyntheticStaleStartRace()
    {
        var fixture = SyntheticFixture.Build("reset-race");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "reset-race");

        var coordinator = NewCoordinator();
        var sink = new PausingSink(coordinator);
        PrototypeBridge.Install(sink);
        try
        {
            var loaderA = new TestLoader();
            SetStatic(assembly, "currentLoader", loaderA);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.LoadScreenGameMode);
            SetStatic(assembly, "hasLoadedGame", true);

            // Worker creates the state machine, reads the epoch (0) and blocks before the coordinator
            // records the start. P.3: the creation edge is where identity and epoch are bound.
            sink.PauseOnCreation = true;
            var worker = new Thread(() => InvokeCreation(assembly));
            worker.Start();
            if (!sink.Reached.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("stale-start race gate was never reached");
            }

            // Reset lands on the game-loop (this) thread while the worker is still blocked.
            InvokeReset(assembly);
            var epochAfterReset = coordinator.ResetEpoch;
            sink.Resume.Set();
            worker.Join(TimeSpan.FromSeconds(30));
            sink.PauseOnCreation = false;

            var staleRefused = coordinator.RefusalCount(RefusalKind.ResetEpochChanged) == 1;

            // B starts under the new epoch and completes exactly once.
            SyntheticGate.NextLoaderScript = new[] { true, false };
            InvokeCreation(assembly);
            var bId = coordinator.PendingAttemptId;
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeAdvance(assembly);

            var order = SignalPath(coordinator);
            Check("synthetic_stale_epoch_start_refused_e2e",
                staleRefused && coordinator.ObservationCount == 1 &&
                coordinator.Observations[0].AttemptId == bId &&
                coordinator.Observations[0].ResetEpoch == epochAfterReset &&
                order == "ResetBegan>ResetCompleted>StartRefused:ResetEpochChanged" +
                    ">StartAccepted>CompletionAccepted",
                "staleRefused=" + staleRefused + ", observations=" + coordinator.ObservationCount +
                ", bAttempt=" + bId + ", signals=" + order);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// Race 2 (the reset window): the epoch is already incremented but the title fields have not
    /// been cleaned yet. A start that reads the current epoch and the previous world's fields must
    /// not be accepted. The fixture blocks inside the reset body after the entry hook.
    /// </summary>
    private static void SyntheticMidResetWindow()
    {
        var fixture = SyntheticFixture.Build("reset-window");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "reset-window");

        var coordinator = NewCoordinator();
        var sink = new CoordinatorSink(coordinator);
        PrototypeBridge.Install(sink);
        SyntheticGate.Open(paused: true);
        try
        {
            // Previous world still visible: mode 6, loader A, hasLoadedGame true.
            var loaderA = new TestLoader();
            SetStatic(assembly, "currentLoader", loaderA);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.LoadScreenGameMode);
            SetStatic(assembly, "hasLoadedGame", true);

            var during = new Thread(() =>
            {
                if (!SyntheticGate.Reached.Wait(TimeSpan.FromSeconds(30)))
                {
                    SyntheticGate.Release();
                    return;
                }

                // Inside the window: epoch is current, the fields are the previous world's.
                InvokeCreation(assembly);
                SyntheticGate.Release();
            });
            during.Start();

            // Blocks inside the reset body, after the ResetBegan hook.
            InvokeReset(assembly);
            during.Join(TimeSpan.FromSeconds(30));

            var refusedInWindow = coordinator.RefusalCount(RefusalKind.ResetInProgress) == 1;
            var noPendingInWindow = coordinator.PendingAttemptId == 0;

            // After the reset completed, a fresh start and completion are accepted exactly once.
            SyntheticGate.NextLoaderScript = new[] { true, false };
            InvokeCreation(assembly);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeAdvance(assembly);

            Check("synthetic_mid_reset_window_start_refused_e2e",
                refusedInWindow && noPendingInWindow && coordinator.ObservationCount == 1 &&
                coordinator.CompletedResetCount == 1 &&
                SignalPath(coordinator) ==
                "ResetBegan>StartRefused:ResetInProgress>ResetCompleted>StartAccepted" +
                ">CompletionAccepted",
                "refusedInWindow=" + refusedInWindow + ", pendingInWindow=" +
                !noPendingInWindow + ", observations=" + coordinator.ObservationCount +
                ", signals=" + SignalPath(coordinator));
        }
        finally
        {
            SyntheticGate.Open(paused: false);
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>
    /// Counterexample for loader identity, end to end: A's delayed completion reads B's global
    /// loader, so the accepted observation is B's id even though the signal came from A.
    /// </summary>
    private static void SyntheticLateCompletionReadsBLoader()
    {
        var fixture = SyntheticFixture.Build("reset-late");
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var assembly = Load(fixture, "reset-late");

        var coordinator = NewCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var loaderA = SyntheticGate.LastCreated;

            InvokeReset(assembly);

            SyntheticGate.NextLoaderScript = new[] { true, true };
            InvokeCreation(assembly);
            var loaderB = SyntheticGate.LastCreated;
            var bId = coordinator.PendingAttemptId;

            // A's delayed completion runs now; the legacy edge reads currentLoader == L_B and accepts
            // it as B's success purely by reference equality. That is the P.1 counterexample: the
            // attempt id and thread come from B's registration, not from A's signal.
            SetStatic(assembly, "currentLoader", loaderB);
            SetStatic(assembly, "_gameMode", (byte)WorldReadyCoordinator.PlayingGameMode);
            SetStatic(assembly, "hasLoadedGame", true);
            InvokeDayStarted(assembly);
            var acceptedObservation = coordinator.Observations.Count == 1
                ? coordinator.Observations[0]
                : null;
            InvokeDayStarted(assembly);

            Check("synthetic_late_completion_reads_b_loader",
                acceptedObservation != null && acceptedObservation.AttemptId == bId &&
                acceptedObservation.Basis == AttributionBasis.LoaderReference &&
                acceptedObservation.AttemptOwnershipProven == false &&
                coordinator.ObservationCount == 1 &&
                coordinator.RefusalCount(RefusalKind.AlreadyConsumed) == 1,
                "acceptedAsB=" + (acceptedObservation?.AttemptId == bId) +
                ", basis=" + acceptedObservation?.Basis +
                ", bRealCompletion=AlreadyConsumed" +
                " (loader identity is reference equality, not attempt ownership)");
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    /// <summary>A reset that throws never reaches its normal return: the latch stays set.</summary>
    private static void SyntheticResetExceptionLeavesLatch()
    {
        var throwing = SyntheticFixture.Build("reset-throws", resetShape: ResetShape.ThrowsBeforeCleanup);
        var throwingTargets = PrototypeInjector.Resolve(throwing.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(throwingTargets, throwing.Hooks);
        var throwingAssembly = Load(throwing, "reset-throws");

        var normal = SyntheticFixture.Build("reset-heal");
        var normalTargets = PrototypeInjector.Resolve(normal.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(normalTargets, normal.Hooks);
        var normalAssembly = Load(normal, "reset-heal");

        var coordinator = NewCoordinator();
        PrototypeBridge.Install(new CoordinatorSink(coordinator));
        try
        {
            var loader = new TestLoader();
            SetStatic(throwingAssembly, "currentLoader", loader);
            SetStatic(throwingAssembly, "_gameMode", (byte)WorldReadyCoordinator.LoadScreenGameMode);
            SetStatic(throwingAssembly, "hasLoadedGame", true);

            var threw = false;
            try
            {
                InvokeReset(throwingAssembly);
            }
            catch (TargetInvocationException)
            {
                threw = true;
            }

            var latchStuck = coordinator.ResetInProgress && coordinator.CompletedResetCount == 0;

            // A start while the latch is stuck is refused. P.3: the start edge is the creation boundary.
            InvokeCreation(throwingAssembly);
            var startRefused = coordinator.RefusalCount(RefusalKind.ResetInProgress) == 1;

            // A later reset that does reach its normal return heals the latch.
            InvokeReset(normalAssembly);
            var healed = !coordinator.ResetInProgress;

            InvokeCreation(throwingAssembly);
            var startAccepted = coordinator.PendingAttemptId != 0;

            Check("synthetic_reset_exception_leaves_latch",
                threw && latchStuck && startRefused && healed && startAccepted &&
                coordinator.ResetCount == 2 && coordinator.CompletedResetCount == 1,
                "threw=" + threw + ", latchStuck=" + latchStuck + ", startRefused=" + startRefused +
                ", healed=" + healed + ", startAccepted=" + startAccepted);
        }
        finally
        {
            PrototypeBridge.Install(null);
        }
    }

    private static void SyntheticResetShapeRejections()
    {
        var retInTry = SyntheticFixture.Build("reset-ret-try", resetShape: ResetShape.RetInsideTry);
        var retInTryTargets = PrototypeInjector.Resolve(retInTry.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        CheckThrows("synthetic_reset_ret_in_try_rejected", () =>
            PrototypeInjector.Inject(retInTryTargets, retInTry.Hooks));

        var handlerOnly = SyntheticFixture.Build("reset-handler-only",
            resetShape: ResetShape.HandlerOnlyRet);
        var handlerOnlyTargets = PrototypeInjector.Resolve(handlerOnly.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        CheckThrows("synthetic_reset_handler_only_ret_rejected", () =>
            PrototypeInjector.Inject(handlerOnlyTargets, handlerOnly.Hooks));

        var withFinally = SyntheticFixture.Build("reset-finally", resetShape: ResetShape.WithFinally);
        var withFinallyTargets = PrototypeInjector.Resolve(withFinally.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        var result = PrototypeInjector.Inject(withFinallyTargets, withFinally.Hooks);
        var verification = PrototypeInjector.Verify(withFinallyTargets, withFinally.Hooks);
        Check("synthetic_reset_with_finally_accepted",
            result.ResetCompletedCalls == 1 && verification.Ok &&
            verification.ResetNormalReturns == 1 && verification.ResetHandlerReturns == 0,
            "completedSites=" + result.ResetCompletedCalls + ", normalReturns=" +
            verification.ResetNormalReturns + ", problems=" + string.Join("; ", verification.Problems));
    }

    /// <summary>
    /// Negative control for the instruction order: reading <c>gameMode</c> before the reset epoch
    /// must be rejected by the verifier, because that is exactly the wiring that leaves the
    /// reset window open.
    /// </summary>
    private static void SyntheticEpochOrderRegression()
    {
        var fixture = SyntheticFixture.Build("epoch-order", withFinally: false);
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);

        // Rewrite the start sequence as: get_gameMode, ldarg, GetResetEpoch, currentLoader, call.
        var load = fixture.LoadForNewGame.Body;
        var first = load.Instructions[0];
        var getEpoch = first;
        var loadFlag = first.Next!;
        var getMode = loadFlag.Next!;
        var loadLoader = getMode.Next!;
        var call = loadLoader.Next!;

        // Swap the epoch read behind the mode read.
        getEpoch.OpCode = getMode.OpCode;
        getEpoch.Operand = getMode.Operand;
        getMode.OpCode = OpCodes.Call;
        getMode.Operand = fixture.GetResetEpochHook;

        var report = PrototypeInjector.Verify(targets, fixture.Hooks);
        Check("negative_epoch_read_after_mode_rejected",
            !report.EpochReadFirst && !report.Ok,
            "epochFirst=" + report.EpochReadFirst + ", problems=" +
            string.Join("; ", report.Problems));

        // Model-level negative control: the epoch-less Begin overload accepts a start whose
        // evidence was read before the reset. That is the "old wiring" that regresses.
        var c = NewCoordinator();
        var loader = new TestLoader();
        c.TryBeginReset(Tid, "title", out _, out _);
        c.TryCompleteReset(Tid, out _);
        var accepted = c.TryBeginAttempt(true, WorldReadyCoordinator.LoadScreenGameMode, loader, Tid,
            out var id, out var refusal);
        Check("negative_epochless_begin_accepts_start",
            accepted && refusal == RefusalKind.None && id != 0,
            "accepted=" + accepted + ", refusal=" + refusal +
            " (negative control: without the epoch argument this start cannot be told apart)");
    }

    private static void SyntheticResetEHEndBoundary()
    {
        var fixture = SyntheticFixture.Build("reset-eh-end", resetShape: ResetShape.HandlerEndsAtRet);
        var targets = PrototypeInjector.Resolve(fixture.Module, SyntheticFixture.Game1Type, SyntheticFixture.SaveGameType);
        PrototypeInjector.Inject(targets, fixture.Hooks);
        var eh = fixture.ResetGameStateOnTitleScreen.Body.ExceptionHandlers[0];
        var ret = fixture.ResetGameStateOnTitleScreen.Body.Instructions.Last();
        var hookStart = ret.Previous!;
        var verification = PrototypeInjector.Verify(targets, fixture.Hooks);
        Check("synthetic_reset_handler_end_moves_with_hook",
            verification.Ok && ReferenceEquals(eh.HandlerEnd, hookStart) &&
            verification.ResetNormalReturns == 1,
            "handlerEndMoved=" + ReferenceEquals(eh.HandlerEnd, hookStart) +
            ", epochFirst=" + verification.EpochReadFirst);
    }

    // ------------------------------------------------------------------ helpers

    private static int Tid
    {
        get { return Environment.CurrentManagedThreadId; }
    }

    private static WorldReadyCoordinator NewCoordinator()
    {
        var coordinator = new WorldReadyCoordinator();
        coordinator.TrySetGameLoopThread(Tid);
        return coordinator;
    }

    private static string SignalPath(WorldReadyCoordinator coordinator)
    {
        return string.Join(">", coordinator.Signals.Select(s =>
            s.Refusal == RefusalKind.None ? s.Kind.ToString() : s.Kind + ":" + s.Refusal));
    }

    private static Assembly Load(SyntheticFixture fixture, string tag)
    {
        var path = Path.Combine(_work, fixture.AssemblyName + "." + tag + ".dll");
        fixture.Module.Write(path);
        return Assembly.LoadFrom(path);
    }

    private static void InvokeLoad(Assembly assembly, bool loadedGame)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var instance = Activator.CreateInstance(type)
                       ?? throw new InvalidOperationException("synthetic Game1 ctor failed");
        var method = type.GetMethod("loadForNewGame", BindingFlags.Public | BindingFlags.Instance)
                     ?? throw new InvalidOperationException("loadForNewGame missing");
        method.Invoke(instance, new object[] { loadedGame });
    }

    private static void InvokeDayStarted(Assembly assembly)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var method = type.GetMethod("OnDayStarted", BindingFlags.Public | BindingFlags.Static)
                     ?? throw new InvalidOperationException("OnDayStarted missing");
        method.Invoke(null, null);
    }

    private static void InvokeReset(Assembly assembly)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var instance = Activator.CreateInstance(type)
                       ?? throw new InvalidOperationException("synthetic Game1 ctor failed");
        var method = type.GetMethod(PrototypeInjector.ResetMethodName,
                         BindingFlags.Public | BindingFlags.Instance)
                     ?? throw new InvalidOperationException("ResetGameStateOnTitleScreen missing");
        method.Invoke(instance, null);
    }

    /// <summary>Drives the injected loading-mode advance edge.</summary>
    private static void InvokeAdvance(Assembly assembly)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var instance = Activator.CreateInstance(type)
                       ?? throw new InvalidOperationException("synthetic Game1 ctor failed");
        var method = type.GetMethod(PrototypeInjector.AdvanceMethodName,
                         BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
                     ?? throw new InvalidOperationException("UpdateTitleScreenDuringLoadingMode missing");
        method.Invoke(instance, null);
    }

    /// <summary>Invokes the injected attempt-creation edge (<c>SaveGame.LoadAfterPermissionCheck</c>).</summary>
    private static void InvokeCreation(Assembly assembly)
    {
        var type = assembly.GetType(SyntheticFixture.SaveGameType)
                   ?? throw new InvalidOperationException("synthetic SaveGame missing");
        var method = type.GetMethod(PrototypeInjector.LoaderCreationMethodName,
                         BindingFlags.Public | BindingFlags.Static)
                     ?? throw new InvalidOperationException("LoadAfterPermissionCheck missing");
        method.Invoke(null, null);
    }

    private static void SetStatic(Assembly assembly, string fieldName, object? value)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new InvalidOperationException("field missing: " + fieldName);
        field.SetValue(null, value);
    }

    private static T GetStatic<T>(Assembly assembly, string fieldName)
    {
        var type = assembly.GetType(SyntheticFixture.Game1Type)
                   ?? throw new InvalidOperationException("synthetic Game1 missing");
        var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new InvalidOperationException("field missing: " + fieldName);
        return (T)field.GetValue(null)!;
    }

    private static void CheckThrows(string name, Action action)
    {
        var threw = false;
        try
        {
            action();
        }
        catch (PrototypeInjectionException)
        {
            threw = true;
        }

        Check(name, threw, threw ? "refused as expected" : "no refusal");
    }

    private static void Check(string name, bool ok, string detail)
    {
        _checks++;
        if (!ok)
        {
            _failures++;
        }

        Console.WriteLine((ok ? "PASS " : "FAIL ") + name.PadRight(52) + " " + detail);
    }

    private sealed class RecordingSink : IWorldReadySink
    {
        public int LoadingCount;
        public int CompletedCount;
        public int ResetBeganCount;
        public int ResetCompletedCount;
        public bool LastLoadedGame;
        public int LastGameMode;
        public bool LastHasLoadedGame;
        public object? LastLoader;
        public long LastStartEpoch = -1;
        public int LoadingThreadId;
        public int CompletedThreadId;
        public long Epoch;

        public long CurrentResetEpoch
        {
            get { return Epoch; }
        }

        public void OnResetBegan(long resetEpoch, int threadId)
        {
            ResetBeganCount++;
            Epoch++;
        }

        public void OnResetCompleted(long resetEpoch, int threadId, bool completed)
        {
            ResetCompletedCount++;
        }

        public void OnWorldLoading(long resetEpoch, bool loadedGame, int gameMode, object? loader,
            int threadId)
        {
            LoadingCount++;
            LastLoadedGame = loadedGame;
            LastLoader = loader;
            LastStartEpoch = resetEpoch;
            LoadingThreadId = threadId;
        }

        public int CreationCount;
        public long LastCreationEpoch = -1;
        public int LastCreationGameMode = -1;
        public object? LastCreationIdentity;
        public int CreationThreadId;

        public void OnLoadEnumeratorCreated(long resetEpoch, int gameMode, object identity,
            int threadId)
        {
            CreationCount++;
            LastCreationEpoch = resetEpoch;
            LastCreationGameMode = gameMode;
            LastCreationIdentity = identity;
            CreationThreadId = threadId;
        }

        public void OnDayCompleted(int gameMode, bool hasLoadedGame, object? loader, int threadId)
        {
            CompletedCount++;
            LastGameMode = gameMode;
            LastHasLoadedGame = hasLoadedGame;
            LastLoader = loader;
            CompletedThreadId = threadId;
        }

        public int AdvanceCount;
        public bool LastAdvanceMoved;
        public int LastAdvanceGameMode = -1;
        public bool LastAdvanceHasLoadedGame;
        public object? LastAdvanceLoader;

        public void OnLoadAdvanced(object? loader, int gameMode, bool moved, bool hasLoadedGame,
            int threadId)
        {
            AdvanceCount++;
            LastAdvanceLoader = loader;
            LastAdvanceGameMode = gameMode;
            LastAdvanceMoved = moved;
            LastAdvanceHasLoadedGame = hasLoadedGame;
        }
    }

    /// <summary>
    /// Test-side sink that blocks between the injected epoch read and the coordinator commit, so
    /// the "read epoch, then reset, then commit" interleaving is deterministic instead of timing
    /// dependent.
    /// </summary>
    private sealed class PausingSink : IWorldReadySink
    {
        private readonly CoordinatorSink _inner;

        public readonly ManualResetEventSlim Reached = new ManualResetEventSlim(false);
        public readonly ManualResetEventSlim Resume = new ManualResetEventSlim(false);

        /// <summary>P.3: pause inside the creation edge instead of the loadForNewGame entry.</summary>
        public bool PauseOnCreation;

        public PausingSink(WorldReadyCoordinator coordinator)
        {
            _inner = new CoordinatorSink(coordinator);
        }

        public long CurrentResetEpoch
        {
            get { return _inner.CurrentResetEpoch; }
        }

        public void OnResetBegan(long resetEpoch, int threadId)
        {
            _inner.OnResetBegan(resetEpoch, threadId);
        }

        public void OnResetCompleted(long resetEpoch, int threadId, bool completed)
        {
            _inner.OnResetCompleted(resetEpoch, threadId, completed);
        }

        public void OnWorldLoading(long resetEpoch, bool loadedGame, int gameMode, object? loader,
            int threadId)
        {
            Reached.Set();
            if (!Resume.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("stale-start race gate was never released");
            }

            _inner.OnWorldLoading(resetEpoch, loadedGame, gameMode, loader, threadId);
        }

        public void OnDayCompleted(int gameMode, bool hasLoadedGame, object? loader, int threadId)
        {
            _inner.OnDayCompleted(gameMode, hasLoadedGame, loader, threadId);
        }

        public void OnLoadEnumeratorCreated(long resetEpoch, int gameMode, object identity,
            int threadId)
        {
            if (PauseOnCreation)
            {
                Reached.Set();
                if (!Resume.Wait(TimeSpan.FromSeconds(30)))
                {
                    throw new TimeoutException("creation-start race gate was never released");
                }
            }

            _inner.OnLoadEnumeratorCreated(resetEpoch, gameMode, identity, threadId);
        }

        public void OnLoadAdvanced(object? loader, int gameMode, bool moved, bool hasLoadedGame,
            int threadId)
        {
            _inner.OnLoadAdvanced(loader, gameMode, moved, hasLoadedGame, threadId);
        }
    }
}
