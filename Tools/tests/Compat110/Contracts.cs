namespace ModFramework.Runtime;

// Frozen Phase 2.0.1 / API 1.1.0 shape. No SaveLoaded/WorldReady member.
public interface IModEvents
{
    IDisposable OnGameLaunched(Action<GameLaunchedEventArgs> handler);
    IDisposable OnTick(Action<TickEventArgs> handler);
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
