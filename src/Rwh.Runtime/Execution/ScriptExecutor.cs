// parents: @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-runtime-server.xml
using System.Text.Json.Nodes;
using global::Rwh.Protocol;

namespace RwhRuntime;

internal sealed class ScriptExecutor(CompilerLoader.Execute compile, GameSynchronizationContext thread)
{
    CancellationTokenSource? current;
    internal string State=>current switch {null=>"idle",{IsCancellationRequested:true}=>"cancelling",_=>"running"};
    static async Task<bool> CancelOnLoss(Wire wire,CancellationTokenSource source,CancellationToken end)
    {
        bool connected;
        try { connected=(string?)(await wire.Read(end))["type"]=="cancel"; }
        catch(OperationCanceledException) when(end.IsCancellationRequested) { return true; }
        catch(IOException) { connected=false; }
        if(!end.IsCancellationRequested)
        {
            try { await source.CancelAsync(); }
            catch(AggregateException e) { Session.Log("Cancellation callback failed: "+e.GetType().Name); }
        }
        return connected;
    }

    internal async Task ExecuteAsync(Wire wire,JsonObject req)
    {
        int timeout=(int)req["timeoutSeconds"]!;
        using var source=new CancellationTokenSource();
        if(Interlocked.CompareExchange(ref current,source,null)!=null)
        {
            { Log.Warning("exec.busy"); await wire.Send("error",new {code="EXEC_BUSY",message="Another script is running."}); }
            return;
        }
        using var end=new CancellationTokenSource();
        var sink=new Router.Sink(wire,source);
        Task<bool>? monitor=null;
        bool connected=false;
        string? error=null,message=null;
        try
        {
            if(timeout>0) source.CancelAfter(TimeSpan.FromSeconds(timeout));
            await wire.Send("accepted",new {remainingMs=timeout==0?(long?)null:timeout*1000L});
            monitor=CancelOnLoss(wire,source,end.Token);
            Rwh.Token.Value=source.Token;
            Router.Output.Value=sink;
            message=await compile(req.ToJsonString(),thread.Dispatch,source.Token);
            if(message!=null) error="COMPILE_ERROR";
            else source.Token.ThrowIfCancellationRequested();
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
            catch(Exception ex) { if(error==null) { error="SCRIPT_ERROR";message=ex.ToString(); } }
            GameScheduler.ClearWaits();
            Router.Output.Value=null;
            try
            {
                connected=monitor!=null && await monitor;
                if(!await sink.CloseAsync() && error is null or "EXEC_TIMEOUT")
                {
                    error="IPC_ERROR";
                    message="Script output exceeded the pending output limit.";
                }
            }
            catch(IOException) { connected=false; }
            finally { Interlocked.Exchange(ref current,null); }
        }
        if(!connected) return;
        if(error==null) { await wire.Send("done"); Log.Info("exec.done"); }
        else { await wire.Send("error",new {code=error,message}); Log.Warning("exec.error",("code",error)); }
    }
}
