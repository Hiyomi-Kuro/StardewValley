using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Phase21.WorldReady;

/// <summary>
/// Emits a self-contained bridge type into a <b>temporary copy</b> of the game assembly.
///
/// <para>Why in-module: the temporary copy is never installed and never executed, so it must not
/// acquire an AssemblyRef to a prototype assembly that does not exist on a device. The emitted
/// bridge only stores counters and the observed arguments; it proves the call sites, the argument
/// shape and the instruction order, not runtime behaviour.</para>
///
/// <para><b>Capability difference from the test bridge.</b> The synthetic fixture calls
/// <c>Phase21.WorldReady.PrototypeBridge</c>, which forwards to a live
/// <c>WorldReadyCoordinator</c> (epoch comparison, pending attempt, latch, observations). This
/// target bridge only counts calls and remembers the last arguments: its <c>EpochCounter</c> is a
/// stand-in, not the coordinator's epoch, and it implements no refusal semantics. Each bridge is
/// therefore verified by its own written-out structural check and the report never attributes
/// coordinator behaviour to the target bridge.</para>
///
/// <para><b>Phase 2.2-A diagnostic extension.</b> In addition to the counters, the bridge keeps a
/// fixed 32-entry ring of packed, ordered events plus a parallel array of the observed identity
/// objects. The diagnostic mod reads those fields through reflection, assigns anonymous attempt
/// ids and writes the ordered trace. The ring is bounded and overwrites the oldest entry; the
/// reader detects overwrite from the sequence gap. No save name, path or content is stored.</para>
/// </summary>
public static class TargetBridgeEmitter
{
    public const string DefaultNamespace = "Phase21.Prototype";
    public const string DefaultTypeName = "WorldReadyBridge";
    public const int TraceCapacity = 32;
    public const string SequenceField = "Seq";
    public const string RingField = "Ring";
    public const string IdentityRingField = "Identities";
    public const string MainThreadField = "MainThreadId";
    public const string SyncRootField = "SyncRoot";
    public const string RecordFaultsField = "RecordFaults";
    public const string SetMainThreadMethod = "SetMainThread";
    public const string RecordMethod = "Record";

    public static PrototypeHooks Emit(ModuleDefinition module, string typeNamespace = DefaultNamespace,
        string typeName = DefaultTypeName)
    {
        if (module.GetType(typeNamespace, typeName) != null)
        {
            throw new PrototypeInjectionException(
                "bridge type already present: " + typeNamespace + "." + typeName);
        }

        var type = new TypeDefinition(typeNamespace, typeName,
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class |
            TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        module.Types.Add(type);

        var resetBeganCalls = AddField(type, "ResetBeganCalls", module.TypeSystem.Int32);
        var resetCompletedCalls = AddField(type, "ResetCompletedCalls", module.TypeSystem.Int32);
        var getEpochCalls = AddField(type, "GetResetEpochCalls", module.TypeSystem.Int32);
        var epochCounter = AddField(type, "EpochCounter", module.TypeSystem.Int64);
        var lastEpochAtStart = AddField(type, "LastResetEpochAtStart", module.TypeSystem.Int64);
        var lastResetEpochOnExit = AddField(type, "LastResetEpochOnExit", module.TypeSystem.Int64);
        var worldLoadingCalls = AddField(type, "WorldLoadingCalls", module.TypeSystem.Int32);
        var dayCompletedCalls = AddField(type, "DayCompletedCalls", module.TypeSystem.Int32);
        var lastLoadedGame = AddField(type, "LastLoadedGame", module.TypeSystem.Boolean);
        var lastHasLoadedGame = AddField(type, "LastHasLoadedGame", module.TypeSystem.Boolean);
        var lastGameMode = AddField(type, "LastGameMode", module.TypeSystem.Int32);
        var lastLoaderWasNull = AddField(type, "LastLoaderWasNull", module.TypeSystem.Boolean);
        var loadAdvancedCalls = AddField(type, "LoadAdvancedCalls", module.TypeSystem.Int32);
        var lastAdvanceGameMode = AddField(type, "LastAdvanceGameMode", module.TypeSystem.Int32);
        var lastAdvanceMoved = AddField(type, "LastAdvanceMoved", module.TypeSystem.Boolean);
        var lastAdvanceHasLoadedGame =
            AddField(type, "LastAdvanceHasLoadedGame", module.TypeSystem.Boolean);
        var lastAdvanceLoaderWasNull =
            AddField(type, "LastAdvanceLoaderWasNull", module.TypeSystem.Boolean);
        var loadEnumeratorCreatedCalls =
            AddField(type, "LoadEnumeratorCreatedCalls", module.TypeSystem.Int32);
        var lastCreationResetEpoch =
            AddField(type, "LastCreationResetEpoch", module.TypeSystem.Int64);
        var lastCreationGameMode = AddField(type, "LastCreationGameMode", module.TypeSystem.Int32);
        var lastCreationLoaderWasNull =
            AddField(type, "LastCreationLoaderWasNull", module.TypeSystem.Boolean);

        // Phase 2.2-A ordered trace storage. The arrays are allocated by the emitted .cctor so
        // every hook can record without a null check or lazy initialization.
        var sequence = AddField(type, SequenceField, module.TypeSystem.Int64);
        var ring = AddField(type, RingField, new ArrayType(module.TypeSystem.Int64, 1));
        var identities = AddField(type, IdentityRingField, new ArrayType(module.TypeSystem.Object, 1));
        var mainThread = AddField(type, MainThreadField, module.TypeSystem.Int32);
        var syncRoot = AddField(type, SyncRootField, module.TypeSystem.Object);
        var recordFaults = AddField(type, RecordFaultsField, module.TypeSystem.Int32);
        EmitStaticConstructor(module, type, ring, identities, syncRoot);

        var threadIdGetter = FindThreadIdGetter(module);
        var monitorEnter = FindMonitorMethod(module, "Enter");
        var monitorExit = FindMonitorMethod(module, "Exit");
        var exceptionType = FindExceptionType(module);
        var record = EmitRecordMethod(module, type, sequence, ring, identities,
            threadIdGetter, monitorEnter, monitorExit, exceptionType, syncRoot, recordFaults);

        // void SetMainThread(int threadId): MainThreadId = threadId;
        var setMainThread = NewStaticVoid(module, type, SetMainThreadMethod);
        setMainThread.Parameters.Add(new ParameterDefinition("threadId", ParameterAttributes.None,
            module.TypeSystem.Int32));
        var setMainThreadIl = setMainThread.Body.GetILProcessor();
        setMainThreadIl.Emit(OpCodes.Ldarg_0);
        setMainThreadIl.Emit(OpCodes.Stsfld, mainThread);
        setMainThreadIl.Emit(OpCodes.Ret);

        // void ResetBegan(): record(kind=1, epoch=current, mode=unknown); counters...
        var resetBegan = NewStaticVoid(module, type, PrototypeInjector.ResetEntryHookName);
        var beganIl = resetBegan.Body.GetILProcessor();
        EmitRecordPrefix(beganIl, record, 1);
        EmitUnknownMode(beganIl);
        EmitBool(beganIl, false);
        EmitBool(beganIl, false);
        beganIl.Emit(OpCodes.Ldsfld, epochCounter);
        beganIl.Emit(OpCodes.Ldnull);
        beganIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(beganIl, resetBeganCalls);
        EmitLongIncrement(beganIl, epochCounter);
        beganIl.Emit(OpCodes.Ret);

        // void ResetCompleted(): record(kind=2, epoch=current); counters...
        var resetCompleted = NewStaticVoid(module, type, PrototypeInjector.ResetExitHookName);
        var completedResetIl = resetCompleted.Body.GetILProcessor();
        EmitRecordPrefix(completedResetIl, record, 2);
        EmitUnknownMode(completedResetIl);
        EmitBool(completedResetIl, false);
        EmitBool(completedResetIl, false);
        completedResetIl.Emit(OpCodes.Ldsfld, epochCounter);
        completedResetIl.Emit(OpCodes.Ldnull);
        completedResetIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(completedResetIl, resetCompletedCalls);
        completedResetIl.Emit(OpCodes.Ldsfld, epochCounter);
        completedResetIl.Emit(OpCodes.Stsfld, lastResetEpochOnExit);
        completedResetIl.Emit(OpCodes.Ret);

        // long GetResetEpoch(): GetResetEpochCalls++; return EpochCounter;
        var getEpoch = new MethodDefinition(PrototypeInjector.ResetEpochGetterName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Int64);
        type.Methods.Add(getEpoch);
        var epochIl = getEpoch.Body.GetILProcessor();
        EmitIntIncrement(epochIl, getEpochCalls);
        epochIl.Emit(OpCodes.Ldsfld, epochCounter);
        epochIl.Emit(OpCodes.Ret);

        // void WorldLoading(long resetEpoch, bool loadedGame, int gameMode, object loader)
        var worldLoading = NewStaticVoid(module, type, PrototypeInjector.StartHookName);
        worldLoading.Parameters.Add(new ParameterDefinition("resetEpoch", ParameterAttributes.None,
            module.TypeSystem.Int64));
        worldLoading.Parameters.Add(new ParameterDefinition("loadedGame", ParameterAttributes.None,
            module.TypeSystem.Boolean));
        worldLoading.Parameters.Add(new ParameterDefinition("gameMode", ParameterAttributes.None,
            module.TypeSystem.Int32));
        worldLoading.Parameters.Add(new ParameterDefinition("loader", ParameterAttributes.None,
            module.TypeSystem.Object));
        var loadingIl = worldLoading.Body.GetILProcessor();
        EmitRecordPrefix(loadingIl, record, 3);
        // Record(kind, mode, moved, loaded, epoch, identity). The observation's loadedGame
        // argument belongs in the "loaded" bit. Phase 2.2-A accidentally pushed it first, so a
        // real load (true) was encoded as moved=true/loaded=false and was classified as a new
        // game entry. Keep the exact order here pinned by TargetCheck and synthetic execution.
        loadingIl.Emit(OpCodes.Ldarg_2);
        EmitBool(loadingIl, false);
        loadingIl.Emit(OpCodes.Ldarg_1);
        loadingIl.Emit(OpCodes.Ldarg_0);
        loadingIl.Emit(OpCodes.Ldarg_3);
        loadingIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(loadingIl, worldLoadingCalls);
        loadingIl.Emit(OpCodes.Ldarg_0);
        loadingIl.Emit(OpCodes.Stsfld, lastEpochAtStart);
        loadingIl.Emit(OpCodes.Ldarg_1);
        loadingIl.Emit(OpCodes.Stsfld, lastLoadedGame);
        loadingIl.Emit(OpCodes.Ldarg_2);
        loadingIl.Emit(OpCodes.Stsfld, lastGameMode);
        EmitNullCheck(loadingIl, lastLoaderWasNull, 3);
        loadingIl.Emit(OpCodes.Ret);

        // void DayCompleted(int gameMode, bool hasLoadedGame, object loader)
        var dayCompleted = NewStaticVoid(module, type, PrototypeInjector.CompletionHookName);
        dayCompleted.Parameters.Add(new ParameterDefinition("gameMode", ParameterAttributes.None,
            module.TypeSystem.Int32));
        dayCompleted.Parameters.Add(new ParameterDefinition("hasLoadedGame", ParameterAttributes.None,
            module.TypeSystem.Boolean));
        dayCompleted.Parameters.Add(new ParameterDefinition("loader", ParameterAttributes.None,
            module.TypeSystem.Object));
        var completedIl = dayCompleted.Body.GetILProcessor();
        EmitRecordPrefix(completedIl, record, 6);
        completedIl.Emit(OpCodes.Ldarg_0);
        EmitBool(completedIl, false);
        completedIl.Emit(OpCodes.Ldarg_1);
        completedIl.Emit(OpCodes.Ldsfld, epochCounter);
        completedIl.Emit(OpCodes.Ldarg_2);
        completedIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(completedIl, dayCompletedCalls);
        completedIl.Emit(OpCodes.Ldarg_0);
        completedIl.Emit(OpCodes.Stsfld, lastGameMode);
        completedIl.Emit(OpCodes.Ldarg_1);
        completedIl.Emit(OpCodes.Stsfld, lastHasLoadedGame);
        EmitNullCheck(completedIl, lastLoaderWasNull, 2);
        completedIl.Emit(OpCodes.Ret);

        // void LoadAdvanced(object loader, int gameMode, bool moved, bool hasLoadedGame)
        var loadAdvanced = NewStaticVoid(module, type, PrototypeInjector.AdvanceHookName);
        loadAdvanced.Parameters.Add(new ParameterDefinition("loader", ParameterAttributes.None,
            module.TypeSystem.Object));
        loadAdvanced.Parameters.Add(new ParameterDefinition("gameMode", ParameterAttributes.None,
            module.TypeSystem.Int32));
        loadAdvanced.Parameters.Add(new ParameterDefinition("moved", ParameterAttributes.None,
            module.TypeSystem.Boolean));
        loadAdvanced.Parameters.Add(new ParameterDefinition("hasLoadedGame",
            ParameterAttributes.None, module.TypeSystem.Boolean));
        var advanceIl = loadAdvanced.Body.GetILProcessor();
        EmitRecordPrefix(advanceIl, record, 5);
        advanceIl.Emit(OpCodes.Ldarg_1);
        advanceIl.Emit(OpCodes.Ldarg_2);
        advanceIl.Emit(OpCodes.Ldarg_3);
        advanceIl.Emit(OpCodes.Ldsfld, epochCounter);
        advanceIl.Emit(OpCodes.Ldarg_0);
        advanceIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(advanceIl, loadAdvancedCalls);
        advanceIl.Emit(OpCodes.Ldarg_1);
        advanceIl.Emit(OpCodes.Stsfld, lastAdvanceGameMode);
        advanceIl.Emit(OpCodes.Ldarg_2);
        advanceIl.Emit(OpCodes.Stsfld, lastAdvanceMoved);
        advanceIl.Emit(OpCodes.Ldarg_3);
        advanceIl.Emit(OpCodes.Stsfld, lastAdvanceHasLoadedGame);
        EmitNullCheck(advanceIl, lastAdvanceLoaderWasNull, 0);
        advanceIl.Emit(OpCodes.Ret);

        // void LoadEnumeratorCreated(long resetEpoch, int gameMode, object identity)
        var loadEnumeratorCreated = NewStaticVoid(module, type,
            PrototypeInjector.LoaderCreationHookName);
        loadEnumeratorCreated.Parameters.Add(new ParameterDefinition("resetEpoch",
            ParameterAttributes.None, module.TypeSystem.Int64));
        loadEnumeratorCreated.Parameters.Add(new ParameterDefinition("gameMode",
            ParameterAttributes.None, module.TypeSystem.Int32));
        loadEnumeratorCreated.Parameters.Add(new ParameterDefinition("identity",
            ParameterAttributes.None, module.TypeSystem.Object));
        var creationIl = loadEnumeratorCreated.Body.GetILProcessor();
        EmitRecordPrefix(creationIl, record, 4);
        creationIl.Emit(OpCodes.Ldarg_1);
        EmitBool(creationIl, false);
        EmitBool(creationIl, false);
        creationIl.Emit(OpCodes.Ldarg_0);
        creationIl.Emit(OpCodes.Ldarg_2);
        creationIl.Emit(OpCodes.Call, record);
        EmitIntIncrement(creationIl, loadEnumeratorCreatedCalls);
        creationIl.Emit(OpCodes.Ldarg_0);
        creationIl.Emit(OpCodes.Stsfld, lastCreationResetEpoch);
        creationIl.Emit(OpCodes.Ldarg_1);
        creationIl.Emit(OpCodes.Stsfld, lastCreationGameMode);
        EmitNullCheck(creationIl, lastCreationLoaderWasNull, 2);
        creationIl.Emit(OpCodes.Ret);

        return new PrototypeHooks(resetBegan, resetCompleted, getEpoch, worldLoading, dayCompleted,
            loadAdvanced, loadEnumeratorCreated);
    }

    private static void EmitStaticConstructor(ModuleDefinition module, TypeDefinition type,
        FieldDefinition ring, FieldDefinition identities, FieldDefinition syncRoot)
    {
        var cctor = new MethodDefinition(".cctor",
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
            MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        type.Methods.Add(cctor);
        var il = cctor.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4, TraceCapacity);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Int64);
        il.Emit(OpCodes.Stsfld, ring);
        il.Emit(OpCodes.Ldc_I4, TraceCapacity);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Object);
        il.Emit(OpCodes.Stsfld, identities);
        var objectCtor = new MethodReference(".ctor", module.TypeSystem.Void, module.TypeSystem.Object)
        {
            HasThis = true,
        };
        il.Emit(OpCodes.Newobj, objectCtor);
        il.Emit(OpCodes.Stsfld, syncRoot);
        il.Emit(OpCodes.Ret);
    }

    /// <summary>
    /// Emits the single serialized writer shared by all hooks. Packing keeps the ring at
    /// 32 * 8 bytes; the identity object is stored in a parallel array so the reader can use
    /// reference equality. A target-resident monitor serializes writers and reader snapshots.
    /// Monitor, not Interlocked, is used because the target MonoVM image does not expose
    /// System.Threading.Interlocked through System.Runtime, while its own game code already
    /// carries Monitor.Enter(object, bool&) and Monitor.Exit(object) member references.
    ///
    /// <code>
    /// bits  0..3   kind
    /// bits  4..23  managed thread id (20 bits)
    /// bits 24..29  game mode (6 bits; 63 means "not applicable")
    /// bit  30      moved
    /// bit  31      hasLoadedGame
    /// bits 32..63  reset epoch (low 32 bits)
    /// </code>
    /// </summary>
    private static MethodDefinition EmitRecordMethod(ModuleDefinition module, TypeDefinition type,
        FieldDefinition sequence, FieldDefinition ring, FieldDefinition identities,
        MethodReference threadIdGetter, MethodReference monitorEnter, MethodReference monitorExit,
        TypeReference exceptionType, FieldDefinition syncRoot, FieldDefinition recordFaults)
    {
        var record = new MethodDefinition(RecordMethod,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        record.Parameters.Add(new ParameterDefinition("kind", ParameterAttributes.None,
            module.TypeSystem.Int32));
        record.Parameters.Add(new ParameterDefinition("mode", ParameterAttributes.None,
            module.TypeSystem.Int32));
        record.Parameters.Add(new ParameterDefinition("moved", ParameterAttributes.None,
            module.TypeSystem.Boolean));
        record.Parameters.Add(new ParameterDefinition("loaded", ParameterAttributes.None,
            module.TypeSystem.Boolean));
        record.Parameters.Add(new ParameterDefinition("epoch", ParameterAttributes.None,
            module.TypeSystem.Int64));
        record.Parameters.Add(new ParameterDefinition("identity", ParameterAttributes.None,
            module.TypeSystem.Object));
        type.Methods.Add(record);

        var body = record.Body;
        body.InitLocals = true;
        body.MaxStackSize = 8;
        var il = body.GetILProcessor();
        var seqLocal = new VariableDefinition(module.TypeSystem.Int64);
        var indexLocal = new VariableDefinition(module.TypeSystem.Int32);
        var wordLocal = new VariableDefinition(module.TypeSystem.Int64);
        var syncLocal = new VariableDefinition(module.TypeSystem.Object);
        var lockTakenLocal = new VariableDefinition(module.TypeSystem.Boolean);
        body.Variables.Add(seqLocal);
        body.Variables.Add(indexLocal);
        body.Variables.Add(wordLocal);
        body.Variables.Add(syncLocal);
        body.Variables.Add(lockTakenLocal);

        var skipMoved = il.Create(OpCodes.Nop);
        var skipLoaded = il.Create(OpCodes.Nop);
        var innerEnd = il.Create(OpCodes.Nop);
        var afterFinally = il.Create(OpCodes.Ret);

        // object sync = SyncRoot; bool lockTaken = false;
        il.Emit(OpCodes.Ldsfld, syncRoot);
        il.Emit(OpCodes.Stloc, syncLocal);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, lockTakenLocal);

        // Outer try/finally owns the lock; inner try/catch isolates record faults. A single
        // try region cannot legally have sibling catch and finally handlers in IL, so the
        // catch lives inside the outer try.
        var outerTryStart = il.Create(OpCodes.Nop);
        il.Append(outerTryStart);
        var innerTryStart = il.Create(OpCodes.Ldloc, syncLocal);
        il.Append(innerTryStart);
        il.Emit(OpCodes.Ldloca, lockTakenLocal);
        il.Emit(OpCodes.Call, monitorEnter);

        // long seq = Seq; int index = (int)(seq & (TraceCapacity - 1));
        il.Emit(OpCodes.Ldsfld, sequence);
        il.Emit(OpCodes.Stloc, seqLocal);
        il.Emit(OpCodes.Ldloc, seqLocal);
        il.Emit(OpCodes.Ldc_I4, TraceCapacity - 1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Stloc, indexLocal);

        // long word = kind;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, wordLocal);

        // word |= ((long)Environment.CurrentManagedThreadId & 0xFFFFF) << 4;
        il.Emit(OpCodes.Call, threadIdGetter);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ldc_I4, 0xFFFFF);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Ldc_I4_4);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, wordLocal);

        // word |= ((long)(mode & 63)) << 24;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)63);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)24);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, wordLocal);

        // if (moved) word |= 1L << 30;
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Brfalse, skipMoved);
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)30);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, wordLocal);
        il.Append(skipMoved);

        // if (loaded) word |= 1L << 31;
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Brfalse, skipLoaded);
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)31);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, wordLocal);
        il.Append(skipLoaded);

        // word |= ((long)(uint)epoch) << 32;
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Ldarg, 4);
        il.Emit(OpCodes.Conv_U4);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)32);
        il.Emit(OpCodes.Shl);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, wordLocal);

        // Ring[index] = word; Identities[index] = identity; Seq = seq + 1;
        il.Emit(OpCodes.Ldsfld, ring);
        il.Emit(OpCodes.Ldloc, indexLocal);
        il.Emit(OpCodes.Ldloc, wordLocal);
        il.Emit(OpCodes.Stelem_I8);
        il.Emit(OpCodes.Ldsfld, identities);
        il.Emit(OpCodes.Ldloc, indexLocal);
        il.Emit(OpCodes.Ldarg, 5);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldloc, seqLocal);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, sequence);
        var leaveTry = il.Create(OpCodes.Leave, innerEnd);
        il.Append(leaveTry);

        // catch (Exception) { RecordFaults = RecordFaults + 1; }
        var catchStart = il.Create(OpCodes.Pop);
        il.Append(catchStart);
        EmitIntIncrement(il, recordFaults);
        var leaveCatch = il.Create(OpCodes.Leave, innerEnd);
        il.Append(leaveCatch);
        il.Append(innerEnd);
        var leaveOuter = il.Create(OpCodes.Leave, afterFinally);
        il.Append(leaveOuter);

        // finally { if (lockTaken) Monitor.Exit(sync); }
        var finallyStart = il.Create(OpCodes.Ldloc, lockTakenLocal);
        il.Append(finallyStart);
        var skipExit = il.Create(OpCodes.Endfinally);
        il.Emit(OpCodes.Brfalse, skipExit);
        il.Emit(OpCodes.Ldloc, syncLocal);
        il.Emit(OpCodes.Call, monitorExit);
        il.Append(skipExit);
        il.Append(afterFinally);
        body.MaxStackSize = Math.Max(body.MaxStackSize, 8);
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            TryStart = innerTryStart,
            TryEnd = catchStart,
            HandlerStart = catchStart,
            HandlerEnd = innerEnd,
            CatchType = exceptionType,
        });
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = outerTryStart,
            TryEnd = finallyStart,
            HandlerStart = finallyStart,
            HandlerEnd = afterFinally,
        });

        return record;
    }

    private static void EmitRecordPrefix(ILProcessor il, MethodReference record, int kind)
    {
        il.Emit(OpCodes.Ldc_I4, kind);
    }

    private static void EmitUnknownMode(ILProcessor il)
    {
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)63);
    }

    private static void EmitBool(ILProcessor il, bool value)
    {
        il.Emit(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
    }

    /// <summary>
    /// Reuses the game's own <c>System.Environment::get_CurrentManagedThreadId</c> member reference.
    /// Importing the host's net8.0 member would add an AssemblyRef that the shipped assembly does
    /// not have, which is both a needless identity change and a runtime binding hazard.
    /// </summary>
    private static MethodReference FindThreadIdGetter(ModuleDefinition module)
    {
        foreach (var type in AllTypes(module.Types))
        {
            foreach (var method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is MethodReference candidate &&
                        string.Equals(candidate.Name, "get_CurrentManagedThreadId",
                            StringComparison.Ordinal) &&
                        string.Equals(candidate.DeclaringType.FullName, "System.Environment",
                            StringComparison.Ordinal))
                    {
                        return candidate;
                    }
                }
            }
        }

        // Synthetic fixtures need not reference System.Environment. Reusing the module's core
        // library scope keeps the reference inside an AssemblyRef that already exists.
        var environment = new TypeReference("System", "Environment", module,
            module.TypeSystem.CoreLibrary);
        return new MethodReference("get_CurrentManagedThreadId", module.TypeSystem.Int32,
            environment)
        {
            HasThis = false,
        };
    }

    /// <summary>
    /// Reuses the game's existing System.Threading.Monitor member references. Synthetic fixtures
    /// have no such reference; constructing it against the module's existing core library keeps
    /// the AssemblyRef set unchanged for the real target.
    /// </summary>
    private static MethodReference FindMonitorMethod(ModuleDefinition module, string name)
    {
        foreach (var member in module.GetMemberReferences())
        {
            if (member is MethodReference candidate &&
                candidate.DeclaringType.FullName == "System.Threading.Monitor" &&
                string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                if (name == "Enter" && candidate.Parameters.Count == 2 &&
                    candidate.Parameters[0].ParameterType.FullName == "System.Object" &&
                    candidate.Parameters[1].ParameterType.FullName == "System.Boolean&")
                {
                    return candidate;
                }

                if (name == "Exit" && candidate.Parameters.Count == 1 &&
                    candidate.Parameters[0].ParameterType.FullName == "System.Object")
                {
                    return candidate;
                }
            }
        }

        var monitor = new TypeReference("System.Threading", "Monitor", module,
            module.TypeSystem.CoreLibrary);
        if (name == "Exit")
        {
            var exit = new MethodReference("Exit", module.TypeSystem.Void, monitor)
            {
                HasThis = false,
            };
            exit.Parameters.Add(new ParameterDefinition("obj", ParameterAttributes.None,
                module.TypeSystem.Object));
            return exit;
        }

        var enter = new MethodReference("Enter", module.TypeSystem.Void, monitor)
        {
            HasThis = false,
        };
        enter.Parameters.Add(new ParameterDefinition("obj", ParameterAttributes.None,
            module.TypeSystem.Object));
        var lockTaken = new ParameterDefinition("lockTaken", ParameterAttributes.Out,
            new ByReferenceType(module.TypeSystem.Boolean));
        enter.Parameters.Add(lockTaken);
        return enter;
    }

    private static TypeReference FindExceptionType(ModuleDefinition module)
    {
        foreach (var reference in module.GetTypeReferences())
        {
            if (reference.FullName == "System.Exception")
            {
                return reference;
            }
        }

        return new TypeReference("System", "Exception", module, module.TypeSystem.CoreLibrary);
    }

    private static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> roots)
    {
        foreach (var type in roots)
        {
            yield return type;
            foreach (var nested in AllTypes(type.NestedTypes))
            {
                yield return nested;
            }
        }
    }

    private static MethodDefinition NewStaticVoid(ModuleDefinition module, TypeDefinition type, string name)
    {
        var method = new MethodDefinition(name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        type.Methods.Add(method);
        return method;
    }

    private static FieldDefinition AddField(TypeDefinition type, string name, TypeReference fieldType)
    {
        var field = new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static, fieldType);
        type.Fields.Add(field);
        return field;
    }

    private static void EmitIntIncrement(ILProcessor il, FieldDefinition field)
    {
        il.Emit(OpCodes.Ldsfld, field);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, field);
    }

    private static void EmitLongIncrement(ILProcessor il, FieldDefinition field)
    {
        il.Emit(OpCodes.Ldsfld, field);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, field);
    }

    private static void EmitNullCheck(ILProcessor il, FieldDefinition field, int argumentIndex)
    {
        il.Emit(OpCodes.Ldarg, argumentIndex);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Stsfld, field);
    }
}
