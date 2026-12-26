// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml

namespace RwhRuntime;

internal static class GameScheduler
{
    internal static readonly GameSynchronizationContext Thread = new();
    static long frames,ticks;
    static readonly List<(bool tick,long until,TaskCompletionSource signal)> waits=[];
    internal static void Frame() { frames++; Wake(false); Thread.Pump(); }
    internal static void Tick() { ticks++; Wake(true); }

    internal static Task Wait(bool tick,int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var ct=Rwh.CancellationToken;
        ct.ThrowIfCancellationRequested();
        if(count==0) return Task.CompletedTask;
        var tcs=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(waits) waits.Add((tick,(tick?ticks:frames)+count,tcs));
        return tcs.Task.WaitAsync(ct);
    }

    static void Wake(bool tick)
    {
        lock(waits)
            for(int i=waits.Count-1;i>=0;i--)
            {
                var w=waits[i];
                if(w.tick!=tick || w.until>(tick?ticks:frames)) continue;
                waits.RemoveAt(i);
                w.signal.TrySetResult();
            }
    }

    internal static void ClearWaits() { lock(waits) waits.Clear(); }
}
