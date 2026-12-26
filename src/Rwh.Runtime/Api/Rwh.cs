// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml

namespace RwhRuntime;

public sealed class RuntimeException(string code,string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static partial class Rwh
{
    internal static readonly AsyncLocal<CancellationToken> Token=new();
    public static CancellationToken CancellationToken => Token.Value;
    public static Task WaitFrames(int count=1) => GameScheduler.Wait(false,count);
    public static Task WaitTicks(int count=1) => GameScheduler.Wait(true,count);
}
