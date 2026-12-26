// parents: @.frostline/graph/m-runtime-client.xml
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
        var response = await wire.Read(deadline.Token);
        if ((string?)response["type"] != "done") throw new IOException("Unexpected game response");
        try
        {
            if (type == "probe")
            {
                _ = (bool?)response["responsive"] ?? throw new IOException("Missing probe result");
                _ = (string?)response["execState"];
            }
            if (type == "readiness")
            {
                _ = (bool?)response["initialized"];
                _ = (bool?)response["adapted"];
                _ = (bool?)response["capabilities"]?["headless"];
                _ = (bool?)response["capabilities"]?["rendering"];
                if (response["orderedMods"] is { } mods)
                    foreach (var mod in mods.AsArray())
                        if (string.IsNullOrEmpty((string?)mod)) throw new IOException("Invalid mod list");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidCastException or JsonException)
        {
            throw new IOException("Malformed game response",e);
        }
        return response;
    }

    public static async Task<JsonObject> Exec(Options o,RunState? s,CancellationToken ct)
    {
        if(s?.Busy!=true || s.Launched==null) throw new Failure("RUNTIME_UNAVAILABLE","No live game");
        var packet=await Sources.Gather(o.File,o.Operands.SingleOrDefault(),o.Timeout??s.Manifest.Timeouts.Exec,o.Cwd,ct);
        const int MaxJsonOutput = 64 * 1024 * 1024;
        int remaining = MaxJsonOutput;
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
                if (o.Json)
                {
                    remaining -= Encoding.UTF8.GetByteCount(text);
                    if (remaining < 0) throw new IOException("Combined JSON output exceeds 64 MiB. Use plain streaming output.");
                    (type=="stdout"?stdout:stderr).Append(text);
                }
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
