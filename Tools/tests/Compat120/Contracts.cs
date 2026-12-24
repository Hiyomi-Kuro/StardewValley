namespace ModFramework.Runtime;

// Proposed 1.2.0 shape. The new member is appended; existing member order/signatures
// stay unchanged. This assembly is a test fixture, not the shipped runtime.
public interface IModEvents
{
    IDisposable OnGameLaunched(Action<GameLaunchedEventArgs> handler);
    IDisposable OnTick(Action<TickEventArgs> handler);
    IDisposable OnSaveLoaded(Action<SaveLoadedEventArgs> handler);
}

public interface IModContext
{
    string ModId { get; }
    IModEvents Events { get; }
}

public readonly struct GameLaunchedEventArgs
{
    public GameLaunchedEventArgs(string gameVersion, string frameworkVersion, int threadId)
    {
        GameVersion = gameVersion;
        FrameworkVersion = frameworkVersion;
        ThreadId = threadId;
    }

    public string GameVersion { get; }
    public string FrameworkVersion { get; }
    public int ThreadId { get; }
}

public readonly struct TickEventArgs
{
    public TickEventArgs(long tickCount, int threadId)
    {
        TickCount = tickCount;
        ThreadId = threadId;
    }

    public long TickCount { get; }
    public int ThreadId { get; }
}

public readonly struct SaveLoadedEventArgs
{
    public SaveLoadedEventArgs(int threadId)
    {
        ThreadId = threadId;
    }

    public int ThreadId { get; }
}
