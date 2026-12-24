using ModFramework.Runtime;

namespace CompatConsumer;

/// <summary>
/// A consumer compiled against the frozen 1.1.0 contract. It only knows the two members that
/// existed then. The harness loads it against the proposed 1.2.0 contract and checks that the
/// existing OnTick call still dispatches.
/// </summary>
public static class Consumer
{
    public static int Ticks;

    public static int Run(IModContext context)
    {
        context.Events.OnTick(args => { Ticks++; });
        return 1;
    }
}
