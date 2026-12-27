// parents: @.frostline/graph/m-supervisor-server.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-run-lifecycle.xml
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class SupervisorClient
{
    static async Task Start(Options o,bool resume,CancellationToken ct)
    {
        var p=new ProcessStartInfo(Environment.ProcessPath!);
        p.ArgumentList.Add(resume?"__rwh_resume":"__rwh_owner");
        string request=JsonSerializer.Serialize(o,Wire.Json);
        JsonNode result;
        if(OperatingSystem.IsWindows())
        {
            // Redirected Windows stdio also needs pipe access. Hand the options only
            // to this child, and read its one-shot receipt from private stand state.
            Sandbox.Windows.ProtectState(Workspace.State);
            Sandbox.Windows.DetachStandardHandles();
            string id=Guid.NewGuid().ToString("N");
            string receipt=Workspace.State+"/"+id+".receipt";
            p.ArgumentList.Add(id);
            p.Environment["RWH_START_REQUEST"]=request;
            // Redirect and drain the owner's streams: without redirection the owner
            // inherits this process's std handles and, outliving the CLI, keeps the
            // caller's output pipes open after rwh exits.
            p.RedirectStandardInput=p.RedirectStandardOutput=p.RedirectStandardError=true;
            using var child=Process.Start(p)!;
            _=child.StandardOutput.ReadToEndAsync();
            _=child.StandardError.ReadToEndAsync();
            try
            {
                while(!File.Exists(receipt) && !child.HasExited) await Task.Delay(20,ct);
                result=IpcState.Read<JsonObject>(receipt)??throw new Failure("GAME_START_FAILED","Supervisor exited before startup.");
            }
            finally { IpcState.Delete(receipt); }
        }
        else
        {
            p.RedirectStandardInput=p.RedirectStandardOutput=p.RedirectStandardError=true;
            if(OperatingSystem.IsLinux()) {p.ArgumentList.Insert(0,p.FileName);p.FileName=Sandbox.Linux.Tool("setsid");}
            Process child;
            try { child=Process.Start(p)!; }
            catch(System.ComponentModel.Win32Exception e){throw new Failure("SANDBOX_UNAVAILABLE","Cannot start supervisor: "+e.Message);}
            using var _=child;
            await child.StandardInput.WriteLineAsync(request);
            child.StandardInput.Close();
            var line=await child.StandardOutput.ReadLineAsync(ct);
            if(line==null) throw new Failure("GAME_START_FAILED","Supervisor failed: "+await child.StandardError.ReadToEndAsync(ct));
            result=JsonNode.Parse(line)!;
        }
        if((string?)result["error"] is {} code) throw new Failure(code,(string)result["message"]!,result["details"]);
    }

    public static async Task<RunState?> Current(Options o,CancellationToken ct)
    {
        var s=RunStore.Load();
        if(s?.Busy==true)
        {
            var probe=StandLock.TryLock();
            if(probe==null) return s;
            probe.Dispose();
            try {await Start(o,true,ct);}
            catch(Failure e) when(e.Code=="STAND_BUSY"){}
            s=RunStore.Load();
        }
        return s;
    }

    public static async Task<JsonObject> Control(Options o,RunState? s,CancellationToken ct)
    {
        if(o.Command=="run")
        {
            if(s?.Busy==true) throw StandLock.Busy();
            await Start(o,false,ct);s=RunStore.Load();
        }
        if(s?.Busy!=true)
        {
            var result=RunResult.Describe(s,o.Command);
            if(o.Command=="stop")result["reason"]="alreadyIdle";
            if(o.Command=="run" && !s!.Ready)
            {
                result["error"]=s.Errors.LastOrDefault()?.Code??"RUN_CANCELLED";
                result["message"]=s.Errors.LastOrDefault()?.Message??"Preparation cancelled";
            }
            return result;
        }
        if(o.Command=="stop") PlainOutput.StepLine(o,$"Run #{s.Run} stopping…");
        try
        {
            using var wire=await RunConnection.Connect(s,true,2500,ct);
            await wire.Send(o.Command=="run"?"watch":o.Command,null,ct);
            // The host replies once, at the end. Until then the published snapshot names the stage.
            var tracker=new Tracker(o);
            tracker.Poll();
            using var poll=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var progress=Task.Run(async()=>{try{while(true){await Task.Delay(250,poll.Token);tracker.Poll();}}catch(OperationCanceledException){}});
            JsonObject response;
            try { response=await wire.Read(ct); }
            finally { poll.Cancel(); await progress; tracker.Poll(stages:false); }
            foreach(string key in new[]{"type","id","v","run"}) response.Remove(key);
            response["run"]=s.Run;
            return response;
        }
        catch(ProtocolError e)
        {
            var r=e.Response;
            r["error"]=(string?)r["code"];
            foreach(string key in new[]{"type","id","v","code"})r.Remove(key);
            return r;
        }
        catch(Exception e) when(!ct.IsCancellationRequested && e is IOException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or Failure)
        {
            var last=RunStore.Load();
            if(o.Command=="status")return await RunResult.Status(last);
            if(o.Command=="stop")
            {
                // Another stop may have completed finalization between the disconnect and this read.
                for(int i=0;last?.Run==s.Run && last.Busy && i<160;i++){ await Task.Delay(50);last=RunStore.Load(); }
                if(last?.Run==s.Run && !last.Busy)return RunResult.Describe(last,"stop");
            }
            if(last?.Run==s.Run && !last.Busy)
            {
                var result=RunResult.Describe(last,o.Command);
                if(o.Command=="run"&&!last.Ready)
                { result["error"]=last.Errors.LastOrDefault()?.Code??"RUN_CANCELLED";
                  result["message"]=last.Errors.LastOrDefault()?.Message??(last.Reason switch
                      { "stopped"=>"Run stopped before readiness.", "exited"=>"Game exited before readiness.", _=>"Preparation failed." }); }
                return result;
            }
            throw new Failure("IPC_ERROR",e.Message);
        }
    }

    // Prints stage transitions of the Run from run.json; never on stdout, so it cannot mix with the result.
    sealed class Tracker(Options o)
    {
        long run;
        string? step;
        int? hook;
        bool forced;

        public void Poll(bool stages = true)
        {
            RunState? s;
            try { s=RunStore.Load(); } catch (Failure) { return; }
            if(s?.Busy!=true) return;
            if(stages && s.Step!=null && (s.Run!=run || s.Step!=step))
            {
                run=s.Run;step=s.Step;
                PlainOutput.StepLine(o,$"Run #{s.Run} {s.Step}");
            }
            if(s.Hook is {} h && h.Pid!=hook)
            {
                hook=h.Pid;
                o.Progress($"{(s.AfterIndex>0?"afterStop":"beforeRun")} pid {h.Pid}");
            }
            if(s.Forced && !forced)
            {
                forced=true;
                PlainOutput.Warning(o,$"Run #{s.Run} did not exit in {s.Manifest.Timeouts.Stop} s, forcing…");
            }
        }
    }
}
