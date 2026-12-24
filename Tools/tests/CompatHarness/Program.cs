using System.Reflection;
using ModFramework.Runtime;

namespace CompatHarness;

/// <summary>
/// Loads a consumer compiled against the frozen 1.1.0 contract and supplies the proposed 1.2.0
/// contract (same assembly name + AssemblyVersion) at runtime. PASS means the existing OnTick
/// member still dispatches; it does not prove the new OnSaveLoaded member's semantics, which
/// remains DECISION PENDING.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0]))
        {
            Console.WriteLine("usage: CompatHarness <CompatConsumer.dll>");
            return 2;
        }

        var consumerAssembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        var consumer = consumerAssembly.GetType("CompatConsumer.Consumer", true)
                       ?? throw new InvalidOperationException("consumer type missing");
        var run = consumer.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
                  ?? throw new InvalidOperationException("consumer Run missing");

        var events = new FakeEvents();
        var context = new FakeContext(events);
        var result = (int)run.Invoke(null, new object[] { context })!;
        var ticksField = consumer.GetField("Ticks", BindingFlags.Public | BindingFlags.Static)
                         ?? throw new InvalidOperationException("consumer Ticks missing");
        var consumerTicks = (int)ticksField.GetValue(null)!;

        Console.WriteLine("consumer_assembly = " + consumerAssembly.GetName().FullName);
        Console.WriteLine("contract_assembly = " + typeof(IModContext).Assembly.GetName().FullName);
        Console.WriteLine("tick_calls        = " + events.TickCalls);
        Console.WriteLine("consumer_ticks    = " + consumerTicks);
        Console.WriteLine("result            = " + result);

        if (events.TickCalls != 1 || result != 1 || consumerTicks != 1)
        {
            Console.WriteLine("RESULT: FAILED (1.1.0 consumer did not dispatch OnTick against 1.2.0)");
            return 1;
        }

        Console.WriteLine("RESULT: PASS (1.1.0 consumer binds the appended 1.2.0 member)");
        return 0;
    }
}

internal sealed class FakeContext : IModContext
{
    public FakeContext(IModEvents events)
    {
        Events = events;
    }

    public string ModId
    {
        get { return "CompatHarness"; }
    }

    public IModEvents Events { get; }
}

internal sealed class FakeEvents : IModEvents
{
    public int TickCalls { get; private set; }

    public IDisposable OnGameLaunched(Action<GameLaunchedEventArgs> handler)
    {
        return new Token();
    }

    public IDisposable OnTick(Action<TickEventArgs> handler)
    {
        TickCalls++;
        handler(new TickEventArgs(1, 1));
        return new Token();
    }

    public IDisposable OnSaveLoaded(Action<SaveLoadedEventArgs> handler)
    {
        return new Token();
    }

    private sealed class Token : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
