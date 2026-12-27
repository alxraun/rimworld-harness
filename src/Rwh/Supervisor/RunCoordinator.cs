// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-game-process.xml
using System.Diagnostics;
using System.IO.Compression;
using Rwh.Mods;
using Rwh.Protocol;

namespace Rwh.Supervisor;

sealed class RunCoordinator(RunState s,Keys keys)
{
    readonly CancellationTokenSource stop=new();
    readonly TaskCompletionSource<Issue?> watch=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<Issue?> Watch => watch.Task;
    public CancellationTokenSource Stop => stop;

    public void RequestStop()
    {
        if (s.Lifecycle.RequestStop()) stop.Cancel();
    }

    async Task Prepare(Options request)
    {
        var ct=stop.Token;
        Log.Debug("run.prepare");
        await ModManager.Prepare(s.Manifest,request.SteamPath,request.SteamUser,s.Log,ct);
        await HookRunner.Run(s,false,ct);
        if(s.Errors.Count!=0)return;
        ct.ThrowIfCancellationRequested();
        var dest=Path.GetFullPath(Workspace.State+"/Runtime");
        s.Step="synchronizing mods";s.Lifecycle.Save();
        SafePath.Remove(dest);
        using var zip=typeof(RunCoordinator).Assembly.GetManifestResourceStream("Runtime.zip")!;
        ZipFile.ExtractToDirectory(zip,dest);
        s.ExpectedMods=await ModSync.Sync(s.Manifest,s.Selection,dest,w=>{s.Warnings.Add(w);s.Log(w);},ct);
        ct.ThrowIfCancellationRequested();
        s.Intent=true;s.Lifecycle.Save();
    }

    public async Task Run(Process? game,bool resume,Options request)
    {
        Rwh.Protocol.Log.Sink = w => s.Log(w);
        Log.Info("run.begin",new ("resume",resume),("run",(object)s.Run));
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
                    s.Lifecycle.Save(RunPhase.Starting);
                    s.Log($"Process {game.Id} started");
                    Log.Info("run.game.started",("pid",game.Id));
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){ s.Reason="cancelled"; }
            catch(Exception e)
            {
                Log.Error("run.start.failed",e,("intent",s.Intent));
                s.Lifecycle.Fault(e is Failure f?f.Code:s.Intent?"GAME_START_FAILED":"IO_ERROR",e.Message,(e as Failure)?.Details);
                if(game!=null) { s.Lifecycle.Save(RunPhase.Starting);watch.TrySetResult(s.Errors.Last()); }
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
        s.Lifecycle.BeginFinalization();
        Log.Info("run.finalize",("reason",s.Reason));
        try
        {
            if(s.Launched!=null) await HookRunner.Run(s,true,default);
            Processes.Release(s.Group);
        }
        catch(Exception e)
        {
            s.Lifecycle.Fault("STOP_FAILED",e is Failure f?f.Message:e.Message);
        }
        s.Log($"Finalized {s.Reason} exitCode={s.ExitCode}");
        Log.Info("run.end",("reason",s.Reason),("exitCode",s.ExitCode));
        s.Lifecycle.Save(s.Errors.Count==0?RunPhase.Finished:RunPhase.Failed);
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
                var response=await RuntimeClient.GameCall(s,"readiness",800,stop.Token);
                var decision = ReadinessPolicy.Evaluate(s, response, out var actual);
                if (decision == Readiness.Waiting)
                {
                    await Task.WhenAny(exit,cancellation,Task.Delay(100));
                    continue;
                }
                s.ActualMods = actual;
                if (decision == Readiness.Mismatch)
                {
                    s.Lifecycle.Fault("MOD_LIST_MISMATCH","Loaded mods differ from expected order. Session remains available.", phase: RunPhase.Running);
                    watch.TrySetResult(s.Errors.Last());
                }
                else
                {
                    s.Ready = true;
                    s.Lifecycle.Save(RunPhase.Running);
                    s.Log("Ready");
                    watch.TrySetResult(null);
                }
                break;
            }
            catch(OperationCanceledException){}
            catch(ProtocolError e){s.Log(e.Message);watch.TrySetResult(new("VERSION_MISMATCH",e.Message));}
            catch(IOException){}
            await Task.WhenAny(exit,cancellation,Task.Delay(100));
        }
        await Task.WhenAny(exit,cancellation);
        if(!game.HasExited)
        {
            s.Step="stopping";s.Lifecycle.Save(RunPhase.Stopping);
            var deadline=s.StopAt!.Value.AddSeconds(s.Manifest.Timeouts.Stop);
            // The runtime server may not be listening yet when a stop arrives
            // during starting; retry the graceful shutdown until the deadline.
            while(!game.HasExited && deadline>DateTime.UtcNow)
            {
                try {await RuntimeClient.GameCall(s,"shutdown",Math.Min(1000,(int)Math.Max(1,(deadline-DateTime.UtcNow).TotalMilliseconds)),default);}
                catch(Exception e){s.Log("Graceful shutdown: "+e.Message);}
                if(game.HasExited) break;
                await Task.WhenAny(exit,Task.Delay(TimeSpan.FromMilliseconds(Math.Min(1000,Math.Max(1,(deadline-DateTime.UtcNow).TotalMilliseconds)))));
            }
            if(!game.HasExited)
            {
                s.Forced=true;s.Lifecycle.Save();
                Processes.Kill(s.Group,game.Id);
            }
        }
        await exit;
    }
}
