// parents: @.frostline/graph/m-transport.xml, @.frostline/graph/m-messages.xml
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rwh.Protocol;

public sealed class ProtocolError(JsonObject response) : IOException((string?)response["message"] ?? "IPC error")
{
    public JsonObject Response { get; } = response;
}

public sealed class Wire : IDisposable
{
    public static string Version => typeof(Wire).Assembly.GetName().Version!.ToString(3);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly FileChannel channel;
    readonly SemaphoreSlim writing = new(1);
    readonly long run;
    readonly string id;
    string? challenge;

    Wire(FileChannel channel,long run,string id)
    {
        this.channel=channel;
        this.run=run;
        this.id=id;
    }

    public void Dispose()=>channel.Dispose();

    public async Task Send(string type, object? fields = null, CancellationToken ct = default)
    {
        var frame = fields == null ? new JsonObject() : JsonSerializer.SerializeToNode(fields, Json)!.AsObject();
        frame["type"] = type;
        frame["run"] = run;
        frame["v"] = 1;
        frame["id"] = id;
        if(challenge!=null) frame["challenge"]=challenge;
        byte[] bytes = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
        if (bytes.Length - 1 > FileChannel.MaxBytes) throw new IOException("IPC frame exceeds 16 MiB");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await writing.WaitAsync(deadline.Token).ConfigureAwait(false);
            try { await channel.Write(bytes,deadline.Token).ConfigureAwait(false); }
            finally { writing.Release(); }
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new IOException("IPC write timed out", e);
        }
    }

    public async Task<JsonObject> Read(CancellationToken ct = default)
    {
        try
        {
            var data=await channel.Read(ct).ConfigureAwait(false);
            var obj=JsonNode.Parse(data) as JsonObject??throw new IOException("Expected IPC object");
            string? received = (string?)obj["id"], type = (string?)obj["type"];
            if ((long?)obj["run"] != run || string.IsNullOrEmpty(received) || received != id ||
                string.IsNullOrEmpty(type) || (int?)obj["v"] is not int v || v != 1 && type != "hello")
                throw new IOException("Invalid IPC envelope");
            if(challenge!=null && (string?)obj["challenge"]!=challenge)
                throw new IOException("Stale IPC frame");
            if(type=="hello" && challenge==null) challenge=(string?)obj["challenge"];
            obj.Remove("challenge");
            switch (type)
            {
                case "hello":
                    if (string.IsNullOrEmpty((string?)obj["version"])) throw new IOException("Invalid IPC hello");
                    break;
                case "error":
                    if (string.IsNullOrEmpty((string?)obj["code"]) || (string?)obj["message"] == null)
                        throw new IOException("Invalid IPC error");
                    throw new ProtocolError(obj);
                case "stdout" or "stderr":
                    if ((string?)obj["text"] == null) throw new IOException("Invalid IPC output");
                    break;
                case "accepted":
                    if ((long?)obj["remainingMs"] is < 0 or >= uint.MaxValue)
                        throw new IOException("Invalid IPC deadline");
                    break;
                case "exec":
                    if ((int?)obj["timeoutSeconds"] is not (>= 0 and <= 4294967) ||
                        string.IsNullOrEmpty((string?)obj["entry"]) || obj["links"] is not JsonArray links ||
                        obj["sources"] is not JsonObject sources || !sources.ContainsKey((string)obj["entry"]!) ||
                        sources.Any(pair=>pair.Value is not JsonValue value || !value.TryGetValue<string>(out _)) ||
                        links.Any(item=>item is not JsonObject link ||
                            (string?)link["literal"] is null ||
                            (string?)link["from"] is not string from || !sources.ContainsKey(from) ||
                            (string?)link["target"] is not string target || !sources.ContainsKey(target)))
                        throw new IOException("Invalid IPC script request");
                    break;
            }
            return obj;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or
                                  ArgumentException or InvalidCastException or OverflowException)
        {
            throw new IOException("Malformed IPC frame", e);
        }
    }

    public static async Task<Wire> Connect(string name,long run,string token,CancellationToken ct)
    {
        string id=Guid.NewGuid().ToString("N");
        var wire=new Wire(new FileChannel(name,id,token),run,id);
        try
        {
            await wire.Send("hello",new {version=Version},ct).ConfigureAwait(false);
            var reply=await wire.Read(ct).ConfigureAwait(false);
            Log.Debug("connect.hello",("id",id),("reply",reply["type"]?.ToString()),("version",reply["version"]?.ToString()));
            if((string?)reply["type"]!="hello" || (string?)reply["version"]!=Version)
                throw new ProtocolError(Mismatch((string?)reply["version"]));
            if(string.IsNullOrEmpty(wire.challenge)) throw new IOException("Missing IPC challenge");
            return wire;
        }
        catch { wire.Dispose();throw; }
    }

    static JsonObject Mismatch(string? remote) => new()
    {
        ["code"]="VERSION_MISMATCH", ["message"]=$"Version mismatch: {Version} / {remote}",
        ["localVersion"]=Version, ["remoteVersion"]=remote
    };

    public static async Task Serve(string name,long run,string token,Func<Wire,JsonObject,Task> handle,
                                   Action<string> log,CancellationToken ct)
    {
        QueueDirectory queue;
        try { queue=new QueueDirectory(name); }
        catch(Exception e) { Log.Error("serve.queue.failed",e,("name",name)); throw; }
        var active=new Dictionary<string,Task>();
        long nextSweep=long.MinValue;
        bool warned=false;
        int delay=4;
        try
        {
            while(!ct.IsCancellationRequested)
            {
                foreach(var item in active.Where(p=>p.Value.IsCompleted).ToArray()) active.Remove(item.Key);
                if(Environment.TickCount64>=nextSweep)
                {
                    try
                    {
                        queue.Sweep(active.Keys.ToHashSet());
                        warned=false;
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                    {
                        if(!warned) log("IPC cleanup failed: "+e.Message);
                        warned=true;
                    }
                    nextSweep=Environment.TickCount64+1000;
                }
                foreach(var entry in queue.Entries())
                {
                    if(active.Count>=16 || ct.IsCancellationRequested) break;
                    if(!entry.Name.EndsWith(".pending",StringComparison.Ordinal)) continue;
                    string id=Path.GetFileNameWithoutExtension(entry.Name);
                    if(!Guid.TryParseExact(id,"N",out _) || active.ContainsKey(id)) continue;
                    try { queue.Move(entry.Name,id+".claimed"); }
                    catch(Exception e) { Log.Warning("serve.claim.failed",("id",id),("error",e)); continue; }
                    active.Add(id,Handle(id));
                    delay=4;
                    Log.Debug("serve.claimed",("id",id),("active",active.Count));
                }
                await Task.Delay(delay,ct).ConfigureAwait(false);
                delay=Math.Min(delay*2,50);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        finally { await Task.WhenAll(active.Values); }

        async Task Handle(string id)
        {
            try
            {
                using var channel=new FileChannel(name,id,token,queue);
                var wire=new Wire(channel,run,id);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                var hello=await wire.Read(deadline.Token);
                if ((string?)hello["type"]!="hello") return;
                wire.challenge=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                if ((int?)hello["v"]!=1 || (string?)hello["version"]!=Version)
                {
                    await wire.Send("error",Mismatch((string?)hello["version"]));
                    return;
                }
                await wire.Send("hello",new {version=Version});
                var request = await wire.Read(deadline.Token);
                await handle(wire,request);
                await channel.Drain();
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception e) { log("IPC request failed: "+e.GetType().Name); }
        }
    }
}
