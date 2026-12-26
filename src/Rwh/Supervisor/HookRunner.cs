// parents: @.frostline/graph/m-game-process.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-hooks.xml
using System.Diagnostics;
using Rwh.Sandbox;
using Rwh.Mods;

namespace Rwh.Supervisor;

static class HookRunner
{
    public static async Task Run(RunState s,bool after,CancellationToken ct)
    {
        string[] commands=after?s.Manifest.Hooks.AfterStop:s.Manifest.Hooks.BeforeRun;
        for(int i=after?s.AfterIndex:0;i<commands.Length;i++)
        {
            ct.ThrowIfCancellationRequested();
            string label=$"{(after?"afterStop":"beforeRun")}[{i}]";
            bool win=OperatingSystem.IsWindows();
            var p=new ProcessStartInfo(win?Path.Combine(Environment.SystemDirectory,"cmd.exe"):"/bin/sh")
            {RedirectStandardError=true,RedirectStandardOutput=true,WorkingDirectory=Environment.CurrentDirectory};
            foreach(string secret in Mods.SteamCmd.Secrets) p.Environment.Remove(secret);
            if(win){p.ArgumentList.Add("/d");p.ArgumentList.Add("/s");p.ArgumentList.Add("/c");p.ArgumentList.Add(commands[i]);}
            else {p.ArgumentList.Add("-c");p.ArgumentList.Add(commands[i]);}
            string group=s.HookGroup=Guid.NewGuid().ToString("N");
            if(after) s.AfterIndex=i+1;
            s.Log(label+" started");s.Lifecycle.Save();
            int? result=null;
            try
            {
                using var time=CancellationTokenSource.CreateLinkedTokenSource(ct);
                if(s.Manifest.Timeouts.Hook>0) time.CancelAfter(TimeSpan.FromSeconds(s.Manifest.Timeouts.Hook));
                var (process,stdout,stderr)=OperatingSystem.IsWindows()?Windows.Hook(p,group):
                    OperatingSystem.IsMacOS()?Mac.Hook(p,group):Linux.Hook(p,group);
                using(process) using(stdout) using(stderr)
                {
                    try { s.Hook=Identity.Capture(process);s.Lifecycle.Save(); } catch(InvalidOperationException) when(process.HasExited) { }
                    async Task Drain(StreamReader reader,string channel)
                    {
                        while(await reader.ReadLineAsync() is {} line) s.Log(label+" "+channel+" "+line);
                    }
                    var done=Task.WhenAll(process.WaitForExitAsync(),Drain(stdout,"stdout"),Drain(stderr,"stderr"));
                    try {await done.WaitAsync(time.Token);}
                    catch(OperationCanceledException)
                    {
                        Processes.Kill(group,process.Id);await done;
                        ct.ThrowIfCancellationRequested();
                        throw new Failure("HOOK_TIMEOUT",label+" timed out");
                    }
                    result=process.ExitCode;
                    if(result!=0) throw new Failure("HOOK_FAILED",$"{label} exited with code {result}");
                }
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                s.Lifecycle.Fault(e is Failure f?f.Code:"HOOK_FAILED",e.Message);
                if(!after) return;
            }
            finally
            {
                Processes.Release(group);
                s.Log($"{label} exit={result?.ToString()??"unknown"}");
                s.HookResults.Add(result);s.Hook=null;s.HookGroup=null;s.Lifecycle.Save();
            }
        }
    }
}
