// parents: @.frostline/graph/m-transport.xml, @.frostline/graph/m-messages.xml
using System.IO.Pipes;
using System.Security.Principal;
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
    readonly PipeStream pipe;
    readonly JsonLineReader reader;
    readonly SemaphoreSlim writing = new(1);
    readonly long run;
    readonly bool ownsPipe;
    string? id;

    Wire(PipeStream pipe, long run, string? id, bool ownsPipe = true)
    {
        this.pipe = pipe;
        this.run = run;
        this.id = id;
        this.ownsPipe = ownsPipe;
        reader = new(pipe);
    }

    public void Dispose()
    {
        if (ownsPipe) pipe.Dispose();
    }
    public async Task Send(string type, object? fields = null, CancellationToken ct = default)
    {
        var frame = fields == null ? new JsonObject() : JsonSerializer.SerializeToNode(fields, Json)!.AsObject();
        frame["type"] = type;
        frame["run"] = run;
        frame["v"] = 1;
        frame["id"] = id;
        byte[] bytes = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
        if (bytes.Length - 1 > JsonLineReader.MaxBytes) throw new IOException("IPC frame exceeds 16 MiB");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await writing.WaitAsync(deadline.Token).ConfigureAwait(false);
            try { await pipe.WriteAsync(bytes,deadline.Token).ConfigureAwait(false); }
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
            var obj = await reader.Read(ct).ConfigureAwait(false);
            string? received = (string?)obj["id"], type = (string?)obj["type"];
            if ((long?)obj["run"] != run || string.IsNullOrEmpty(received) || id != null && received != id ||
                string.IsNullOrEmpty(type) || (int?)obj["v"] is not int v || v != 1 && type != "hello")
                throw new IOException("Invalid IPC envelope");
            id ??= received;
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
                        string.IsNullOrEmpty((string?)obj["entry"]) || obj["links"] is not JsonArray ||
                        obj["sources"] is not JsonObject sources || sources[(string)obj["entry"]!] == null)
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
        NamedPipeClientStream stream;
        if (OperatingSystem.IsWindows())
        {
            stream = await ConnectPool(name,ct).ConfigureAwait(false);
        }
        else
        {
            stream = new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);
            await stream.ConnectAsync(ct).ConfigureAwait(false);
        }
        var wire = new Wire(stream,run,Guid.NewGuid().ToString("N"));
        try
        {
            await wire.Send("hello",new {version=Version,token},ct).ConfigureAwait(false);
            var reply = await wire.Read(ct).ConfigureAwait(false);
            if ((string?)reply["type"]!="hello" || (int?)reply["v"]!=1 || (string?)reply["version"]!=Version)
                throw new ProtocolError(Mismatch((string?)reply["version"]));
            return wire;
        }
        catch { stream.Dispose(); throw; }
    }

    // An AppContainer game process cannot create a second instance of its pipe, so the
    // Windows server spreads its parallel slots over suffixed names (base name first).
    static async Task<NamedPipeClientStream> ConnectPool(string name,CancellationToken ct)
    {
        var names = new List<string>(16){name};
        for (int i=1;i<16;i++) names.Add(name+"-"+i);
        while (true)
        {
            foreach (string candidate in names)
            {
                ct.ThrowIfCancellationRequested();
                var stream = new NamedPipeClientStream(".",candidate,PipeDirection.InOut,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Anonymous);
                using var slice = CancellationTokenSource.CreateLinkedTokenSource(ct);
                slice.CancelAfter(150);
                try { await stream.ConnectAsync(slice.Token).ConfigureAwait(false); return stream; }
                catch (OperationCanceledException) { stream.Dispose(); if (ct.IsCancellationRequested) throw; }
                catch (IOException) { stream.Dispose(); }
                catch { stream.Dispose(); throw; }
            }
        }
    }

    static JsonObject Mismatch(string? remote) => new()
    {
        ["code"]="VERSION_MISMATCH", ["message"]=$"Version mismatch: {Version} / {remote}",
        ["localVersion"]=Version, ["remoteVersion"]=remote
    };

    public static async Task Serve(string name,long run,string token,Func<Wire,JsonObject,Task> handle,
                                   Action<string> log,CancellationToken ct)
    {
        // One pipe instance serves one client at a time. All instances are created before
        // the first connection: an AppContainer game process is denied when creating an
        // additional instance of a pipe that already exists.
        const int Instances=16;
        var servers=new List<NamedPipeServerStream>();
        for(int i=0;i<Instances;i++)
        {
            // Windows AppContainer: a second instance of the same pipe is denied, so each
            // slot is its own pipe name (the base name stays available for older clients).
            string slot = OperatingSystem.IsWindows() && i>0 ? name+"-"+i : name;
            int max = OperatingSystem.IsWindows() ? 1 : Instances;
            try { servers.Add(new NamedPipeServerStream(slot,PipeDirection.InOut,max,PipeTransmissionMode.Byte,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly)); }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                if(servers.Count==0) { log("IPC serve failed: "+e.GetType().Name+": "+e.Message); throw; }
                log("IPC instances limited to "+servers.Count+": "+e.GetType().Name+": "+e.Message);
                break;
            }
        }
        await Task.WhenAll(servers.Select(Accept)).ConfigureAwait(false);

        async Task Accept(NamedPipeServerStream server)
        {
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    try { await Handle(server); }
                    finally { try { server.Disconnect(); } catch(IOException) { } }
                }
            }
            catch(OperationCanceledException) { }
            finally { server.Dispose(); }
        }

        async Task Handle(NamedPipeServerStream server)
        {
            var wire=new Wire(server,run,null,ownsPipe:false);
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var hello = await wire.Read(deadline.Token);
                if ((string?)hello["type"]!="hello" || (string?)hello["token"]!=token) return;
                if ((int?)hello["v"]!=1 || (string?)hello["version"]!=Version)
                {
                    await wire.Send("error",Mismatch((string?)hello["version"]));
                    return;
                }
                await wire.Send("hello",new {version=Version});
                var request = await wire.Read(deadline.Token);
                await handle(wire,request);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception e) { log("IPC request failed: "+e.GetType().Name); }
            finally { wire.Dispose(); }
        }
    }
}
