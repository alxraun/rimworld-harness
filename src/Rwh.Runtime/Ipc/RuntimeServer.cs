// parents: @.frostline/graph/m-runtime-server.xml
using System.Text.Json.Nodes;
using global::Rwh.Protocol;

namespace RwhRuntime;

internal sealed class RuntimeServer(ScriptExecutor scripts, GameSynchronizationContext thread)
{
    internal static void Start(string modRoot)
    {
        string token=Session.Get("TOKEN");
        Session.BindDebugSink();
        Log.Info("runtime.start",("version",Wire.Version));
        Environment.SetEnvironmentVariable("RWH_TOKEN",null);
        var executor = new ScriptExecutor(CompilerLoader.Load(modRoot), GameScheduler.Thread);
        var server = new RuntimeServer(executor, GameScheduler.Thread);
        Console.SetOut(new Router(Console.Out,"stdout"));
        Console.SetError(new Router(Console.Error,"stderr"));
        _=Task.Run(async () =>
        {
            try
            {
                Session.Log($"Starting {Wire.Version}");
                await Wire.Serve(Session.Get("CHANNEL"),Session.Run,token,server.Handle,Session.Log,default);
            }
            catch(Exception e) { Log.Error("runtime.serve.failed",e); Session.Log(e.ToString()); }
        });
    }

    async Task Handle(Wire wire,JsonObject req)
    {
        string? type=(string?)req["type"];
        Log.Debug("runtime.request",("type",type));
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
                object? snapshot=null;
                await thread.Dispatch(()=>
                {
                    snapshot=new { Game.Initialized,Game.Adapted,Game.OrderedMods,
                        capabilities=new {Game.Headless,Game.Rendering} };
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                await wire.Send("done",snapshot);
                return;
            default:
                await wire.Send("error",new {code="IPC_ERROR",message="Unexpected game request."});
                return;
        }
    }

}
