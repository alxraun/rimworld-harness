// parents: @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-runtime-server.xml
using System.Text.Json.Nodes;
using global::Rwh.Protocol;

namespace RwhRuntime;

internal sealed class ScriptExecutor(CompilerLoader.Execute compile, GameSynchronizationContext thread)
{
    CancellationTokenSource? current;
    internal string State=>current switch {null=>"idle",{IsCancellationRequested:true}=>"cancelling",_=>"running"};
    static async Task CancelOnLoss(Wire wire,CancellationTokenSource source,CancellationToken end)
    {
        try
        {
            if((string?)(await wire.Read(end))["type"]!="cancel") return;
        }
        catch(Exception) when (!end.IsCancellationRequested) { }
        catch(OperationCanceledException) { return; }
        if(!end.IsCancellationRequested) await source.CancelAsync();
    }

    internal async Task ExecuteAsync(Wire wire,JsonObject req)
    {
        int timeout=(int)req["timeoutSeconds"]!;
        using var source=new CancellationTokenSource();
        if(Interlocked.CompareExchange(ref current,source,null)!=null)
        {
            await wire.Send("error",new {code="EXEC_BUSY",message="Another script is running."});
            return;
        }
        using var end=new CancellationTokenSource();
        var sink=new Router.Sink(wire,source);
        string? error=null,message=null;
        try
        {
            if(timeout>0) source.CancelAfter(TimeSpan.FromSeconds(timeout));
            await wire.Send("accepted",new {remainingMs=timeout==0?(long?)null:timeout*1000L});
            _=CancelOnLoss(wire,source,end.Token);
            Rwh.Token.Value=source.Token;
            Router.Output.Value=sink;
            message=await compile(req.ToJsonString(),thread.Dispatch,source.Token);
            if(message!=null) error="COMPILE_ERROR";
            source.Token.ThrowIfCancellationRequested();
        }
        catch(Exception e)
        {
            var ex=e.GetBaseException();
            error=ex is RuntimeException re?re.Code:source.IsCancellationRequested?"EXEC_TIMEOUT":"SCRIPT_ERROR";
            message=ex.ToString();
        }
        finally
        {
            end.Cancel();
            Rwh.Token.Value=default;
            try { await thread.Dispatch(Game.ReleaseInput); }
            catch(Exception ex) { error="SCRIPT_ERROR";message=ex.ToString(); }
            GameScheduler.ClearWaits();
            Router.Output.Value=null;
            try { await sink.CloseAsync(); }
            catch (IOException e) { error="IPC_ERROR"; message=e.Message; }
            finally { Interlocked.Exchange(ref current,null); }
        }
        if(error==null) await wire.Send("done");
        else await wire.Send("error",new {code=error,message});
    }
}
