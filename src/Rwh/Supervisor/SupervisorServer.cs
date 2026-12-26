// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-run-state.xml
using System.Text.Json.Nodes;
using Rwh.Protocol;

namespace Rwh.Supervisor;

sealed class SupervisorServer(RunState s, RunCoordinator owner)
{
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<TaskCompletionSource> clients=[];

    public async Task Finish()
    {
        finished.TrySetResult();
        Task[] pending;
        lock(clients) pending=clients.Select(c=>c.Task).ToArray();
        await Task.WhenAny(Task.WhenAll(pending),Task.Delay(1500));
    }

    public async Task Handle(Wire wire,JsonObject req)
    {
        var reply=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(clients) clients.Add(reply);
        try
        {
            switch((string?)req["type"])
            {
                case "watch":
                    var issue=await owner.Watch;
                    var info=RunResult.Describe(RunStore.Load(),"run");
                    if(issue!=null) {info["code"]=issue.Code;info["message"]=issue.Message;}
                    await wire.Send(issue==null?"ready":"error",info);
                    break;
                case "stop":
                    owner.RequestStop();
                    await finished.Task;
                    await wire.Send("done",RunResult.Describe(s,"stop"));break;
                case "status":
                    await wire.Send("done",await RunResult.Status(RunStore.Load()));break;
            }
        }
        finally {reply.TrySetResult();lock(clients)clients.Remove(reply);}
    }

}
