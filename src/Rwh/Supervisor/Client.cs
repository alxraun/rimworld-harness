// parents: @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-output.xml
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class Client
{
    static async Task Start(Options o,bool resume,CancellationToken ct)
    {
        var p=new ProcessStartInfo(Environment.ProcessPath!)
        {RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        if(OperatingSystem.IsLinux()) {p.ArgumentList.Add(p.FileName);p.FileName="setsid";}
        if(OperatingSystem.IsWindows()) Rwh.Sandbox.Windows.DetachStandardHandles();
        p.ArgumentList.Add(resume?"__rwh_resume":"__rwh_owner");
        Process child;
        try { child=Process.Start(p)!; }
        catch(System.ComponentModel.Win32Exception e){throw new Failure("SANDBOX_UNAVAILABLE","Linux Bubblewrap: "+e.Message+". Install util-linux (setsid) or fix PATH.");}
        using var _=child;
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(o,Wire.Json));
        child.StandardInput.Close();
        var line=await child.StandardOutput.ReadLineAsync(ct);
        if(line==null) throw new Failure("GAME_START_FAILED","Supervisor failed: "+await child.StandardError.ReadToEndAsync(ct));
        var result=JsonNode.Parse(line)!;
        if((string?)result["error"] is {} code) throw new Failure(code,(string)result["message"]!,result["details"]);
    }

    public static async Task<RunState?> Current(Options o,CancellationToken ct)
    {
        var s=RunState.Load();
        if(s?.Busy==true && Workspace.Gate(()=>{using var file=Workspace.TryLock();return file!=null;}))
        {
            try {await Start(o,true,ct);}
            catch(Failure e) when(e.Code=="STAND_BUSY"){}
            s=RunState.Load();
        }
        return s;
    }

    static async Task<Wire> Connect(RunState s,bool host,int ms,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ms);
        var keys=Workspace.Read<Keys>(s.KeyPath)??throw new Failure("RUNTIME_UNAVAILABLE","Run has ended.");
        return await Wire.Connect(host?s.HostPipe:s.GamePipe,s.Run,host?keys.Host:keys.Game,deadline.Token);
    }
    public static async Task<JsonObject> GameCall(RunState s,string type,int ms,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ms);
        using var wire=await Connect(s,false,ms,deadline.Token);
        await wire.Send(type,null,deadline.Token);
        return await wire.Read(deadline.Token);
    }

    public static JsonObject Describe(RunState? s,string command)
    {
        JsonObject result=new(){["run"]=s?.Run,["state"]=s?.State??"idle",["log"]=s?.LogPath};
        if(command!="stop") result["ready"]=s?.Ready??false;
        if(command!="run" || s?.Launched!=null && !s.Busy) result["exitCode"]=s?.ExitCode;
        if(command=="status")
        {
            result["busy"]=s?.Busy??false;
            result["startedAt"]=s?.StartedAt;
            result["responsive"]=null;result["execState"]=null;
        }
        if(command=="stop") {result["reason"]=s?.Reason??"alreadyIdle";result["forced"]=s?.Forced??false;}
        if(s is not null && s.Errors.Count>0)
        {
            result["runError"]=JsonSerializer.SerializeToNode(s.Errors.Last(),Wire.Json);
            if(s.Errors.Count>1) result["runError"]!["details"]=JsonSerializer.SerializeToNode(s.Errors,Wire.Json);
            if(s.ActualMods!=null && !s.Ready)
            {
                result["expectedMods"]=JsonSerializer.SerializeToNode(s.ExpectedMods);
                result["actualMods"]=JsonSerializer.SerializeToNode(s.ActualMods);
            }
        }
        if(s?.Warnings.Count>0)result["warnings"]=JsonSerializer.SerializeToNode(s.Warnings);
        return result;
    }

    public static async Task<JsonObject> Status(RunState? s)
    {
        var r=Describe(s,"status");
        if(s?.State is "starting" or "running" or "stopping")
        {
            r["responsive"]=false;
            try
            {
                var probe=await GameCall(s,"probe",1200,default);
                r["responsive"]=(bool?)probe["responsive"];
                r["execState"]=(string?)probe["execState"];
            }
            catch(ProtocolError e)
            {
                var warnings=r["warnings"] as JsonArray ?? new JsonArray();
                warnings.Add(e.Message);r["warnings"]=warnings;
                foreach(string k in new[]{"localVersion","remoteVersion"})
                    if(e.Response[k] is {} v)r[k]=v.DeepClone();
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or Failure){}
        }
        return r;
    }

    public static async Task<JsonObject> Control(Options o,RunState? s,CancellationToken ct)
    {
        if(o.Command=="run")
        {
            if(s?.Busy==true) throw Workspace.Busy();
            await Start(o,false,ct);s=RunState.Load();
        }
        if(s?.Busy!=true)
        {
            var result=Describe(s,o.Command);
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
            using var wire=await Connect(s,true,2500,ct);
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
            var last=RunState.Load();
            if(o.Command=="status")return await Status(last);
            if(o.Command=="stop")
            {
                // Another stop may have completed finalization between the disconnect and this read.
                for(int i=0;last?.Run==s.Run && last.Busy && i<160;i++){ await Task.Delay(50);last=RunState.Load(); }
                if(last?.Run==s.Run && !last.Busy)return Describe(last,"stop");
            }
            if(last?.Run==s.Run && !last.Busy)
            {
                var result=Describe(last,o.Command);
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
            try { s=RunState.Load(); } catch (Failure) { return; }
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
            using var wire=await Connect(s,false,1500,ct);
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
