// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml
using System.Text.Json.Nodes;
using global::Rwh.Protocol;

namespace RwhRuntime;

internal sealed class RuntimeServer(ScriptExecutor scripts, GameSynchronizationContext thread)
{
    internal static void Start(string modRoot)
    {
        var executor = new ScriptExecutor(CompilerLoader.Load(modRoot), GameScheduler.Thread);
        var server = new RuntimeServer(executor, GameScheduler.Thread);
        Console.SetOut(new Router(Console.Out,"stdout"));
        Console.SetError(new Router(Console.Error,"stderr"));
        _=Task.Run(async () =>
        {
            try
            {
                Session.Log($"Starting {Wire.Version}");
                await Wire.Serve(Session.Get("PIPE"),Session.Run,Session.Get("TOKEN"),server.Handle,Session.Log,default);
            }
            catch(Exception e) { Session.Log(e.ToString()); }
        });
    }

    async Task Handle(Wire wire,JsonObject req)
    {
        string? type=(string?)req["type"];
        switch(type)
        {
            case "exec": await scripts.ExecuteAsync(wire,req); return;
            case "shutdown":
                await thread.Dispatch(()=>{ Game.Shutdown(); return Task.CompletedTask; });
                await wire.Send("done"); return;
            case "probe":
                var ping=thread.Dispatch(()=>Task.CompletedTask);
                await Task.WhenAny(ping,Task.Delay(500));
                await wire.Send("done",new {responsive=ping.IsCompletedSuccessfully,execState=scripts.State}); return;
            case "readiness":
                await thread.Dispatch(()=>wire.Send("done",new { Game.Initialized,Game.Adapted,Game.OrderedMods,
                    capabilities=new {Game.Rendering} }));
                return;
        }
    }

}
