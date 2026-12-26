// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-run-state.xml
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Mods;
using Rwh.Protocol;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

sealed class Owner(RunState s,Keys keys)
{
    readonly CancellationTokenSource stop=new();
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<Issue?> watch=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<TaskCompletionSource> clients=[];

    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    static RunState Admit(Options options)
    {
        Workspace.Recover();
        var m=Configuration.Parse(File.ReadAllText(options.Config??"rwh.yaml"));
        var args=m.Game.Args.Concat(options.Args).ToArray();
        var switches=args.Select(x=>x.TrimStart('-').Split('=')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(switches.Contains("NoWindow")&&switches.Contains("Headless") ||
            switches.Overlaps(["mod","nofilelog","savedatafolder"]))
            throw new Failure("INVALID_ARGUMENT","Conflicting or reserved game argument");
        if(!m.Profiles.ContainsKey(options.Selection.Profile))
            throw new Failure("PROFILE_NOT_FOUND",$"Unknown profile '{options.Selection.Profile}'.");
        Workspace.Verify(Workspace.Install,m.Game.Version);
        ModManager.Validate(m,options.Selection,options.SteamPath);
        Processes.Check();
        var state=new RunState {Run=(RunState.Load()?.Run??0)+1,Manifest=m,Args=args,Selection=options.Selection};
        state.GamePipe=OperatingSystem.IsWindows()?Windows.Pipe(state.Group):state.PipeDir+"/game/runtime";
        state.Step="preparing mods and hooks";
        return state;
    }

    // A single startup response hands off to the authenticated watch channel.
    public static async Task<int> MainLoop(bool resume)
    {
        // An accepted Run keeps going when the CLI terminal sends Ctrl+C or closes.
        using var interrupt=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGINT,c=>c.Cancel=true);
        using var hangup=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGHUP,c=>c.Cancel=true);
        if(OperatingSystem.IsWindows()) Console.CancelKeyPress+=(_,e)=>e.Cancel=true;
        bool announced=false;
        void Announce(object result)
        {
            announced=true;
            Console.WriteLine(JsonSerializer.Serialize(result,Wire.Json));
            Console.Out.Flush();
        }
        try
        {
            var request=JsonSerializer.Deserialize<Options>((await Console.In.ReadLineAsync())!,Wire.Json)!;
            using var file=Workspace.Gate(Workspace.TryLock)??throw Workspace.Busy();
            var previous=RunState.Load();
            if(resume && previous?.Busy!=true) {Announce(new {});return 0;}
            if(!resume && previous?.Busy==true) throw Workspace.Busy();
            var state=resume?previous!:Admit(request);
            var keys=resume?Workspace.Read<Keys>(state.KeyPath)??throw new Failure("IPC_ERROR","Missing Run credentials"):
                new Keys(Secret(),Secret());
            if(!resume) Workspace.Write(state.KeyPath,keys);
            if(!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(state.PipeDir);
                File.SetUnixFileMode(state.PipeDir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                Directory.CreateDirectory(state.PipeDir+"/game",UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            }
            state.Owner=Environment.ProcessId;
            state.Save();
            state.History();
            state.Log(resume?"Recovering":"Accepted");
            var owner=new Owner(state,keys);
            Process? process=resume?await owner.Reconcile():null;
            using var lifetime=new CancellationTokenSource();
            var server=Wire.Serve(state.HostPipe,state.Run,keys.Host,owner.Handle,state.Log,lifetime.Token);
            if(server.IsFaulted) await server;
            Announce(new {state.Run});
            await owner.Run(process,resume,request);
            owner.finished.TrySetResult();
            Task[] pending;
            lock(owner.clients) pending=owner.clients.Select(c=>c.Task).ToArray();
            await Task.WhenAny(Task.WhenAll(pending),Task.Delay(1500));
            lifetime.Cancel();
            try {await server;}catch(OperationCanceledException){}
            File.Delete(state.KeyPath);
            if(!OperatingSystem.IsWindows()) LocalSource.Remove(state.PipeDir);
            return 0;
        }
        catch(Exception e)
        {
            if(!announced) Announce(Cli.Error(e));
            else RunState.Load()?.Log(e.ToString());
            return 1;
        }
    }

    async Task Handle(Wire wire,JsonObject req)
    {
        var reply=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(clients) clients.Add(reply);
        try
        {
            switch((string?)req["type"])
            {
                case "watch":
                    var issue=await watch.Task;
                    var info=Client.Describe(RunState.Load(),"run");
                    if(issue!=null) {info["code"]=issue.Code;info["message"]=issue.Message;}
                    await wire.Send(issue==null?"ready":"error",info);
                    break;
                case "stop":
                    s.StopAt??=DateTime.UtcNow;s.Save();
                    stop.Cancel();
                    await finished.Task;
                    await wire.Send("done",Client.Describe(s,"stop"));break;
                case "status":
                    await wire.Send("done",await Client.Status(RunState.Load()));break;
            }
        }
        finally {reply.TrySetResult();lock(clients)clients.Remove(reply);}
    }

    async Task<Process?> Reconcile()
    {
        if(s.StopAt!=null) stop.Cancel();
        if(s.HookGroup is {} group)
        {
            using var hook=Processes.Find(group,s.Hook);
            if(hook!=null) { Processes.Kill(group,hook.Id);await hook.WaitForExitAsync(); }
            Processes.Release(group);
            s.HookGroup=null;s.Hook=null;
            s.Fault("HOOK_OUTCOME_UNKNOWN","Interrupted hook will not be repeated.");
        }
        if(s.State=="finalizing") return null;
        if(s.Intent)
        {
            var process=Processes.Find(s.Group,s.Game);
            if(process!=null)
            {
                s.Game=Identity.Capture(process);
                s.Launched??=s.Game.Created;
                s.Save(s.State=="preparing"?"starting":s.State);
                return process;
            }
            if(s.Launched!=null)return null;
        }
        Workspace.Recover();
        s.Fault("GAME_START_FAILED","Supervisor interrupted during preparation.");
        return null;
    }

    async Task Prepare(Options request)
    {
        var ct=stop.Token;
        await ModManager.Prepare(s.Manifest,request.SteamPath,request.SteamUser,s.Log,ct);
        await Processes.Hooks(s,false,ct);
        if(s.Errors.Count!=0)return;
        ct.ThrowIfCancellationRequested();
        var dest=Path.GetFullPath(Workspace.State+"/Runtime");
        s.Step="synchronizing mods";s.Save();
        LocalSource.Remove(dest);
        using var zip=typeof(Owner).Assembly.GetManifestResourceStream("Runtime.zip")!;
        ZipFile.ExtractToDirectory(zip,dest);
        s.ExpectedMods=await ModManager.Sync(s.Manifest,s.Selection,dest,w=>{s.Warnings.Add(w);s.Log(w);},ct);
        ct.ThrowIfCancellationRequested();
        s.Intent=true;s.Save();
    }

    async Task Run(Process? game,bool resume,Options request)
    {
        if(!resume)
        {
            try
            {
                await Prepare(request);
                if(s.Intent)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    game=Processes.Start(s,keys);
                    s.Launched=DateTime.UtcNow;
                    try {s.Game=Identity.Capture(game);}catch(InvalidOperationException) when(game.HasExited){}
                    s.Step="starting game";
                    s.Save("starting");
                    s.Log($"Process {game.Id} started");
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){ s.Reason="cancelled"; }
            catch(Exception e)
            {
                s.Fault(e is Failure f?f.Code:s.Intent?"GAME_START_FAILED":"IO_ERROR",e.Message,(e as Failure)?.Details);
                if(game!=null) { s.Save("starting");watch.TrySetResult(s.Errors.Last()); }
            }
        }
        if(game!=null)
        {
            using(game)
            {
                await Observe(game);
                s.ExitCode??=Identity.ExitCode(game);
            }
        }
        if(s.State!="finalizing")
        {
            if(s.Launched!=null && !s.Ready)
                s.Fault("GAME_EXITED_BEFORE_READY","Game exited before confirming readiness");
            s.Reason??=s.Launched==null?"preparationFailed":s.StopAt!=null?"stopped":"exited";
            s.Step="finalizing";
            s.Save("finalizing");
        }
        try
        {
            if(s.Launched!=null) await Processes.Hooks(s,true,default);
            Processes.Release(s.Group);
        }
        catch(Exception e)
        {
            s.Fault("STOP_FAILED",e is Failure f?f.Message:e.Message);
        }
        s.Log($"Finalized {s.Reason} exitCode={s.ExitCode}");
        s.Save(s.Errors.Count==0?"finished":"failed");
        watch.TrySetResult(s.Errors.LastOrDefault()??new Issue("RUN_CANCELLED","Preparation cancelled."));
    }

    async Task Observe(Process game)
    {
        var exit=game.WaitForExitAsync();
        var cancellation=Task.Delay(Timeout.Infinite,stop.Token);
        var limit=s.Manifest.Timeouts.Run;
        // Published by the next Save: no extra fsync inside the readiness window.
        s.Step="waiting for readiness";
        while(!game.HasExited && !s.Ready && s.State=="starting" && s.Errors.Count==0 && !stop.IsCancellationRequested)
        {
            if(limit>0 && DateTime.UtcNow-s.Launched>=TimeSpan.FromSeconds(limit) &&
                watch.TrySetResult(new("RUN_TIMEOUT","Game startup continues in background."))) s.Log("RUN_TIMEOUT");
            try
            {
                var response=await Client.GameCall(s,"readiness",800,stop.Token);
                if((bool?)response["initialized"]==true && response["orderedMods"] is JsonArray order)
                {
                    var actual=order.Deserialize<string[]>()!;
                    if(!actual.SequenceEqual(s.ExpectedMods,StringComparer.OrdinalIgnoreCase))
                    {
                        s.ActualMods=actual;
                        s.State="running";
                        s.Fault("MOD_LIST_MISMATCH","Loaded mods differ from expected order. Session remains available.");
                        watch.TrySetResult(s.Errors.Last());break;
                    }
                    if((bool?)response["adapted"]==true &&
                       (s.Args.Contains("-Headless",StringComparer.OrdinalIgnoreCase) || (bool?)response["capabilities"]?["rendering"]==true)
                       && !LocalSource.HasLink(s.Logs+"/Player.log") && File.Exists(s.Logs+"/Player.log"))
                    {
                        using var log=File.Open(s.Logs+"/Player.log",FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        s.ActualMods=actual;s.Ready=true;s.Save("running");s.Log("Ready");watch.TrySetResult(null);break;
                    }
                }
            }
            catch(OperationCanceledException){}
            catch(ProtocolError e){s.Log(e.Message);watch.TrySetResult(new("VERSION_MISMATCH",e.Message));}
            catch(IOException){}
            await Task.WhenAny(exit,cancellation,Task.Delay(100));
        }
        await Task.WhenAny(exit,cancellation);
        if(!game.HasExited)
        {
            s.StopAt??=DateTime.UtcNow;s.Step="stopping";s.Save("stopping");
            var deadline=s.StopAt.Value.AddSeconds(s.Manifest.Timeouts.Stop);
            try {await Client.GameCall(s,"shutdown",Math.Min(1000,(int)Math.Max(1,(deadline-DateTime.UtcNow).TotalMilliseconds)),default);}
            catch(Exception e){s.Log("Graceful shutdown: "+e.Message);}
            if(deadline>DateTime.UtcNow) await Task.WhenAny(exit,Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0,(deadline-DateTime.UtcNow).TotalMilliseconds))));
            if(!game.HasExited)
            {
                s.Forced=true;s.Save();
                Processes.Kill(s.Group,game.Id);
            }
        }
        await exit;
    }
}
