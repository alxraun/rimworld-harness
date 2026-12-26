// parents: @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-output.xml
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RuntimeClient
{
    public static async Task<JsonObject> GameCall(RunState s,string type,int ms,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ms);
        using var wire=await RunConnection.Connect(s,false,ms,deadline.Token);
        await wire.Send(type,null,deadline.Token);
        return await wire.Read(deadline.Token);
    }

    public static async Task<JsonObject> Exec(Options o,RunState? s,CancellationToken ct)
    {
        if(s?.Busy!=true || s.Launched==null) throw new Failure("RUNTIME_UNAVAILABLE","No live game");
        var packet=await Sources.Gather(o.File,o.Operands.SingleOrDefault(),o.Timeout??s.Manifest.Timeouts.Exec,o.Cwd,ct);
        var stdout=new StringBuilder();var stderr=new StringBuilder();
        JsonObject result=new();
        bool accepted=false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            // Compilation takes seconds; only a verbose caller wants to know that is where the time goes.
            using var compiling=o.Step("compiling",verboseOnly:true);
            using var wire=await RunConnection.Connect(s,false,1500,ct);
            using var handshake=CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            await wire.Send("exec",packet,handshake.Token);
            var ack=await wire.Read(handshake.Token);
            compiling.Dispose();
            if((string?)ack["type"]!="accepted")throw new InvalidDataException("Expected accepted");
            accepted=true;
            o.Progress($"accepted, remainingMs {ack["remainingMs"]?.ToString() ?? "unlimited"}");
            if((long?)ack["remainingMs"] is long ms) limit.CancelAfter(TimeSpan.FromMilliseconds(ms));
            while(true)
            {
                var frame=await wire.Read(limit.Token);
                string type=(string)frame["type"]!;
                if(type=="done") break;
                if(type is not ("stdout" or "stderr"))throw new InvalidDataException("Invalid script frame.");
                string text=(string)frame["text"]!;
                if(o.Json)(type=="stdout"?stdout:stderr).Append(text);
                else (type=="stdout"?Console.Out:Console.Error).Write(text);
            }
        }
        catch(ProtocolError e)
        {
            result["error"]=(string?)e.Response["code"];result["message"]=e.Message;
            foreach(string k in new[]{"details","localVersion","remoteVersion"})
                if(e.Response.ContainsKey(k))result[k]=e.Response[k]?.DeepClone();
        }
        catch(OperationCanceledException)
        {
            // Closing this connection is itself a cancellation request.
            result["error"]=ct.IsCancellationRequested?"INTERRUPTED":accepted?"EXEC_TIMEOUT":"RUNTIME_UNAVAILABLE";
            result["message"]=ct.IsCancellationRequested?"Execution interrupted":accepted?"Execution timed out. Cancellation requested.":"Runtime unavailable";
        }
        catch(Exception e) when(e is IOException or InvalidDataException or System.Text.Json.JsonException){result["error"]="IPC_ERROR";result["message"]=e.Message;}
        if(accepted && o.Json){result["stdout"]=stdout.ToString();result["stderr"]=stderr.ToString();}
        return result;
    }
}
