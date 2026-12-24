// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using global::Rwh.Protocol;

namespace RwhRuntime;

public sealed class RuntimeException(string code,string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static partial class Rwh
{
    internal static readonly AsyncLocal<CancellationToken> Token=new();
    public static CancellationToken CancellationToken => Token.Value;
    public static Task WaitFrames(int count=1) => Engine.Wait(false,count);
    public static Task WaitTicks(int count=1) => Engine.Wait(true,count);
}

internal static class Session
{
    public static string Get(string key)=>Environment.GetEnvironmentVariable("RWH_"+key)??throw new InvalidOperationException(key);
    public static string RunDirectory=>Get("DIRECTORY");
    public static long Run=>long.Parse(Get("RUN"));
    public static void Log(string text)=>File.AppendAllText(Path.Combine(RunDirectory,"logs","rwh.log"),$"{DateTime.UtcNow:O} Runtime {text}\n");
}

internal sealed class GameContext : SynchronizationContext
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

internal static class Engine
{
    sealed class CompilerContext(string path) : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName name)
        {
            string file=Path.Combine(path,name.Name+".dll");
            return File.Exists(file)?LoadFromAssemblyPath(file):null;
        }
    }
    delegate Task<string?> Execute(string input,Func<Func<Task>,Task> dispatch,CancellationToken ct);
    static Execute compile=null!;
    static readonly GameContext thread=new();
    static CancellationTokenSource? current;
    static string State=>current switch {null=>"idle",{IsCancellationRequested:true}=>"cancelling",_=>"running"};
    static long frames,ticks;
    static readonly List<(bool tick,long until,TaskCompletionSource signal)> waits=[];
    internal static void Frame() { frames++; Wake(false); thread.Pump(); }
    internal static void Tick() { ticks++; Wake(true); }

    internal static Task Wait(bool tick,int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var ct=Rwh.CancellationToken;
        ct.ThrowIfCancellationRequested();
        if(count==0) return Task.CompletedTask;
        var tcs=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(waits) waits.Add((tick,(tick?ticks:frames)+count,tcs));
        return tcs.Task.WaitAsync(ct);
    }

    static void Wake(bool tick)
    {
        lock(waits)
            for(int i=waits.Count-1;i>=0;i--)
            {
                var w=waits[i];
                if(w.tick!=tick || w.until>(tick?ticks:frames)) continue;
                waits.RemoveAt(i);
                w.signal.TrySetResult();
            }
    }

    internal static void Start(string modRoot)
    {
        var loader=new CompilerContext(Path.GetFullPath(Path.Combine(modRoot,"Private")));
        compile=loader.LoadFromAssemblyName(new("RwhRuntime.Scripting")).GetType("RwhRuntime.Scripting.Compiler",true)!
            .GetMethod("Execute")!.CreateDelegate<Execute>();
        Console.SetOut(new Router(Console.Out,"stdout"));
        Console.SetError(new Router(Console.Error,"stderr"));
        _=Task.Run(async () =>
        {
            try
            {
                Session.Log($"Starting {Wire.Version}");
                await Wire.Serve(Session.Get("PIPE"),Session.Run,Session.Get("TOKEN"),Handle,Session.Log,default);
            }
            catch(Exception e) { Session.Log(e.ToString()); }
        });
    }

    static async Task Handle(Wire wire,JsonObject req)
    {
        string? type=(string?)req["type"];
        switch(type)
        {
            case "exec": await Script(wire,req); return;
            case "shutdown":
                await thread.Dispatch(()=>{ Game.Shutdown(); return Task.CompletedTask; });
                await wire.Send("done"); return;
            case "probe":
                var ping=thread.Dispatch(()=>Task.CompletedTask);
                await Task.WhenAny(ping,Task.Delay(500));
                await wire.Send("done",new {responsive=ping.IsCompletedSuccessfully,execState=State}); return;
            case "readiness":
                await thread.Dispatch(()=>wire.Send("done",new { Game.Initialized,Game.Adapted,Game.OrderedMods,
                    capabilities=new {Game.Rendering} }));
                return;
        }
    }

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

    static async Task Script(Wire wire,JsonObject req)
    {
        int timeout=(int)req["timeoutSeconds"]!;
        using var source=new CancellationTokenSource();
        if(Interlocked.CompareExchange(ref current,source,null)!=null)
        {
            await wire.Send("error",new {code="EXEC_BUSY",message="Another script is running."});
            return;
        }
        using var end=new CancellationTokenSource();
        var sink=new Router.Sink(wire);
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
            lock(waits) waits.Clear();
            sink.Close();
            Interlocked.Exchange(ref current,null);
        }
        if(error==null) await wire.Send("done");
        else await wire.Send("error",new {code=error,message});
    }
}
