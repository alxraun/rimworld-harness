// parents: @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-output.xml
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RunConnection
{
    public static async Task<Wire> Connect(RunState s,bool host,int ms,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ms);
        var keys=AtomicFile.Read<Keys>(s.KeyPath)??throw new Failure("RUNTIME_UNAVAILABLE","Run has ended.");
        return await Wire.Connect(host?s.HostPipe:s.GamePipe,s.Run,host?keys.Host:keys.Game,deadline.Token);
    }
}
