// parents: @.frostline/graph/m-transport.xml, @.frostline/graph/m-messages.xml
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RunConnection
{
    public static async Task<Wire> Connect(RunState s,bool host,int ms,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ms);
        var keys=IpcState.Read<Keys>(s.KeyPath)??throw new Failure("RUNTIME_UNAVAILABLE","Run has ended.");
        string path=host?s.HostChannel:s.GameChannel;
        SafePath.CheckPath(path);
        return await Wire.Connect(path,s.Run,host?keys.Host:keys.Game,deadline.Token);
    }
}
