// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml
using System.Collections.Concurrent;

namespace RwhRuntime;

internal sealed class GameSynchronizationContext : SynchronizationContext
{
    readonly ConcurrentQueue<Action> pending=new();
    public override void Post(SendOrPostCallback d,object? state)=>pending.Enqueue(()=>d(state));
    public Task Dispatch(Func<Task> code)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context=ExecutionContext.Capture();
        async void Run(object? _)
        {
            SetSynchronizationContext(this);
            try { await code(); done.TrySetResult(); }
            catch(Exception e) { done.TrySetException(e); }
        }
        pending.Enqueue(()=>ExecutionContext.Run(context!,Run,null));
        return done.Task;
    }

    public void Pump()
    {
        int count=pending.Count;
        while(count-->0 && pending.TryDequeue(out var action))
        {
            var previous=Current;
            try { SetSynchronizationContext(this); action(); }
            finally { SetSynchronizationContext(previous); }
        }
    }
}
