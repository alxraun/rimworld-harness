// parents: @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/s-protocol.xml
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Scripting;
using RWH.Protocol;

// Compile-only stand-ins for the namespaces every exec imports by default
// (07.06). They let real user scripts compile in the fixture process; no
// game type exists here and scripts fail with COMPILE_ERROR when they use one.
namespace Verse { public static class NoGame { } }
namespace RimWorld { public static class NoGame { } }
namespace UnityEngine { public static class NoGame { } }

namespace RWHRuntime
{
    // The same two root primitives as the product contract, driven by the
    // fixture's 60 Hz frame loop instead of a game loop.
    public static class RWH
    {
        internal static readonly AsyncLocal<CancellationToken> Token=new();
        public static CancellationToken CancellationToken => Token.Value;
        public static Task WaitFrames(int count=1)=>Loops.Wait(false,count);
        public static Task WaitTicks(int count=1)=>Loops.Wait(true,count);
    }
}

sealed class Loops
{
    sealed class GameThread : SynchronizationContext
    {
        readonly ConcurrentQueue<Action> pending=new();
        public override void Post(SendOrPostCallback d,object? state)=>pending.Enqueue(()=>d(state));
        public Task Dispatch(Func<Task> code)
        {
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var context=ExecutionContext.Capture();
            void Run(object? _)
            {
                SetSynchronizationContext(this);
                // A cancelled script yields a Canceled task whose Exception is null; it must still
                // complete the dispatch, otherwise the exec slot stays "cancelling" forever.
                try { code().ContinueWith(t=>{ if(t.IsCompletedSuccessfully)done.TrySetResult();else done.TrySetException((Exception?)t.Exception ?? new OperationCanceledException()); },TaskScheduler.Default); }
                catch(Exception e) { done.TrySetException(e); }
            }
            pending.Enqueue(()=>ExecutionContext.Run(context!,Run,null));
            return done.Task;
        }
        public void Pump()
        {
            int count=pending.Count;
            while(count-->0&&pending.TryDequeue(out var action))action();
        }
    }

    sealed class ScriptContext : AssemblyLoadContext
    {
        public ScriptContext():base(isCollectible:true){}
    }

    sealed record Link(string From,string Literal,string Target);
    sealed record Packet(string Entry,Dictionary<string,string> Sources,Link[] Links);

    sealed class Sources(Packet packet) : SourceReferenceResolver
    {
        public override string? NormalizePath(string path,string? baseFilePath)=>
            packet.Sources.ContainsKey(path)?path:ResolveReference(path,baseFilePath);
        public override string? ResolveReference(string path,string? baseFilePath)=>
            packet.Links.FirstOrDefault(l=>l.From==baseFilePath&&l.Literal==path)?.Target;
        public override Stream OpenRead(string resolvedPath)=>new MemoryStream(Encoding.UTF8.GetBytes(packet.Sources[resolvedPath]));
        public override int GetHashCode()=>packet.GetHashCode();
        public override bool Equals(object? other)=>ReferenceEquals(this,other);
    }

    sealed class Router(TextWriter original,string channel) : TextWriter
    {
        readonly object gate=new();
        Wire? wire;
        public void Attach(Wire target){lock(gate)wire=target;}
        public void Detach(){lock(gate)wire=null;}
        public override Encoding Encoding=>original.Encoding;
        public override void Write(char value)=>Write(value.ToString());
        public override void Write(char[] buffer,int index,int count)=>Write(new string(buffer,index,count));
        public override void Write(string? value)
        {
            if(value==null)return;
            Wire? target;lock(gate)target=wire;
            if(target!=null){try{target.Send(channel,new {text=value}).GetAwaiter().GetResult();}catch(Exception e) when(e is IOException or ObjectDisposedException){}}
            else original.Write(value);
        }
    }

    static readonly GameThread thread=new();
    static readonly Router outRouter=new(Console.Out,"stdout"),errRouter=new(Console.Error,"stderr");
    static Loops(){Console.SetOut(outRouter);Console.SetError(errRouter);}
    static CancellationTokenSource? current;
    static long frames,ticks;
    static readonly List<(bool tick,long until,TaskCompletionSource signal)> waits=[];
    internal static string State=>current switch{null=>"idle",{IsCancellationRequested:true}=>"cancelling",_=>"running"};
    internal static Task Dispatch(Func<Task> code)=>thread.Dispatch(code);
    internal static Task Wait(bool tick,int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var ct=RWHRuntime.RWH.CancellationToken;ct.ThrowIfCancellationRequested();
        if(count==0)return Task.CompletedTask;
        var tcs=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(waits)waits.Add((tick,(tick?ticks:frames)+count,tcs));
        return tcs.Task.WaitAsync(ct);
    }
    internal static void Pump()
    {
        frames++;ticks++;
        lock(waits)
            for(int i=waits.Count-1;i>=0;i--)
            {
                var w=waits[i];
                if(!w.tick&&w.until<=frames||w.tick&&w.until<=ticks){waits.RemoveAt(i);w.signal.TrySetResult();}
            }
        thread.Pump();
        Thread.Sleep(16);
    }

    static async Task CancelOnLoss(Wire wire,CancellationTokenSource source,CancellationToken end)
    {
        try{if((string?)(await wire.Read(end))["type"]!="cancel")return;}
        catch(Exception) when(!end.IsCancellationRequested){}
        catch(OperationCanceledException){return;}
        if(!end.IsCancellationRequested)await source.CancelAsync();
    }

    static string? Compile(string input,CancellationToken token)
    {
        var packet=JsonSerializer.Deserialize<Packet>(input,JsonSerializerOptions.Web)!;
        var references=AppDomain.CurrentDomain.GetAssemblies().Where(a=>!a.IsDynamic&&!a.IsCollectible)
            .Select(Reference).OfType<MetadataReference>().ToArray();
        var options=ScriptOptions.Default.WithFilePath(packet.Entry).WithSourceResolver(new Sources(packet))
            .WithReferences(references)
            .WithImports("System","System.Collections.Generic","System.Linq","System.Threading","System.Threading.Tasks",
                "Verse","RimWorld","UnityEngine","RWHRuntime");
        var compilation=Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.Create(packet.Sources[packet.Entry],options).GetCompilation();
        using var image=new MemoryStream();
        var result=compilation.Emit(image,cancellationToken:token);
        if(!result.Success)return string.Join("\n",result.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error));
        token.ThrowIfCancellationRequested();
        var entry=compilation.GetEntryPoint(token)!;
        var context=new ScriptContext();
        try
        {
            image.Position=0;
            var assembly=context.LoadFromStream(image);
            var factory=assembly.GetType(entry.ContainingType.MetadataName,true)!.GetMethod(entry.MetadataName,BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
            thread.Dispatch(async()=>{token.ThrowIfCancellationRequested();await (Task)factory.Invoke(null,[new object?[2]])!;}).GetAwaiter().GetResult();
            return null;
        }
        finally{context.Unload();}
    }

    static unsafe MetadataReference? Reference(Assembly a)
    {
        if(!a.TryGetRawMetadata(out byte* ptr,out int size))return null;
        return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)ptr,size)).GetReference();
    }

    internal static async Task Script(Wire wire,JsonObject req)
    {
        if((string?)req["type"]!="exec")return;
        int timeout=(int)req["timeoutSeconds"]!;
        using var source=new CancellationTokenSource();
        if(Interlocked.CompareExchange(ref current,source,null)!=null)
        {
            await wire.Send("error",new {code="EXEC_BUSY",message="Another script is running."});
            return;
        }
        string entry=(string)req["entry"]!;
        string record=Path.Combine(Environment.GetEnvironmentVariable("RWH_DIRECTORY")!,"execs.jsonl");
        File.AppendAllText(record,JsonSerializer.Serialize(new {entry,accepted=DateTimeOffset.UtcNow})+"\n");
        using var end=new CancellationTokenSource();
        string? error=null,message=null;
        var started=DateTimeOffset.UtcNow;
        try
        {
            if(timeout>0)source.CancelAfter(TimeSpan.FromSeconds(timeout));
            await wire.Send("accepted",new {remainingMs=timeout==0?(long?)null:timeout*1000L});
            _=CancelOnLoss(wire,source,end.Token);
            RWHRuntime.RWH.Token.Value=source.Token;
            outRouter.Attach(wire);errRouter.Attach(wire);
            message=await Task.Run(()=>Compile(req.ToJsonString(),source.Token));
            if(message!=null)error="COMPILE_ERROR";
            source.Token.ThrowIfCancellationRequested();
        }
        catch(Exception e)
        {
            var ex=e.GetBaseException();
            error=source.IsCancellationRequested?"EXEC_TIMEOUT":"SCRIPT_ERROR";
            message=ex.ToString();
        }
        finally
        {
            end.Cancel();
            RWHRuntime.RWH.Token.Value=default;
            outRouter.Detach();errRouter.Detach();
            lock(waits)waits.Clear();
            Interlocked.Exchange(ref current,null);
            File.AppendAllText(record,JsonSerializer.Serialize(new {entry,finished=DateTimeOffset.UtcNow,cancelled=source.IsCancellationRequested,error})+"\n");
        }
        if(error==null)await wire.Send("done");
        else await wire.Send("error",new {code=error,message});
    }
}
