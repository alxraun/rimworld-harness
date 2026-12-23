// parents: @.frostline/graph/m-game-process.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-hooks.xml
using System.Diagnostics;
using RWH.Sandbox;
using RWH.Mods;

namespace RWH.Supervisor;

static class Processes
{
    public static void Check()
    {
        if(OperatingSystem.IsWindows()) Windows.Check();
        else if(OperatingSystem.IsMacOS()) Mac.Check();
        else Linux.Check();
    }

    public static void Release(string group)
    {
        if(OperatingSystem.IsWindows()) Windows.Release(group);
        else if(OperatingSystem.IsMacOS()) Mac.Release(group);
    }
    public static Process? Find(string group,Identity? identity)
    {
        var process=OperatingSystem.IsWindows()?Windows.Find(group,identity?.Pid):
            OperatingSystem.IsMacOS()?Mac.Find(group,identity?.Pid):Linux.Find(group,identity?.Pid);
        if(process!=null && identity!=null)
        {
            var actual=Identity.Capture(process);
            // The executable path is not compared: a shell hook may exec its command, replacing the image.
            if(actual.Pid!=identity.Pid || (actual.Created-identity.Created).Duration()>TimeSpan.FromMilliseconds(100))
                throw new Failure("STOP_FAILED","Cannot confirm process ownership. Stand remains occupied.");
        }
        return process;
    }
    public static void Kill(string group,int pid)
    {
        if(OperatingSystem.IsWindows()) Windows.Kill(group,pid);
        else if(OperatingSystem.IsMacOS()) Mac.Kill(group,pid);
        else Linux.Kill(group,pid);
    }

    public static Process Start(RunState s,Keys keys)
    {
        LocalSource.CheckPath(Workspace.Data+"/Temp");
        LocalSource.CheckPath(Workspace.Install+"/.rwh/runs");
        var start=new ProcessStartInfo(Workspace.Executable()){WorkingDirectory=Path.GetFullPath(Workspace.Install)};
        start.Environment.Clear();
        start.Environment["RWH_PIPE"]=s.GamePipe;
        start.Environment["RWH_TOKEN"]=keys.Game;
        start.Environment["RWH_RUN"]=s.Run.ToString();
        start.Environment["RWH_DIRECTORY"]=Path.GetFullPath(s.Folder);
        start.ArgumentList.Add("-savedatafolder=../AppData");
        foreach(string arg in s.Args) start.ArgumentList.Add(arg);
        string logs=Path.GetFullPath(s.Logs);
        return OperatingSystem.IsWindows()?Windows.Launch(start,s.Group,logs):
            OperatingSystem.IsMacOS()?Mac.Launch(start,s.Group,logs):Linux.Launch(start,s.Group,logs);
    }

    public static async Task Hooks(RunState s,bool after,CancellationToken ct)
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
            s.Log(label+" started");s.Save();
            int? result=null;
            try
            {
                using var time=CancellationTokenSource.CreateLinkedTokenSource(ct);
                if(s.Manifest.Timeouts.Hook>0) time.CancelAfter(TimeSpan.FromSeconds(s.Manifest.Timeouts.Hook));
                var (process,stdout,stderr)=OperatingSystem.IsWindows()?Windows.Hook(p,group):
                    OperatingSystem.IsMacOS()?Mac.Hook(p,group):Linux.Hook(p,group);
                using(process) using(stdout) using(stderr)
                {
                    try { s.Hook=Identity.Capture(process);s.Save(); } catch(InvalidOperationException) when(process.HasExited) { }
                    async Task Drain(StreamReader reader,string channel)
                    {
                        while(await reader.ReadLineAsync() is {} line) s.Log(label+" "+channel+" "+line);
                    }
                    var done=Task.WhenAll(process.WaitForExitAsync(),Drain(stdout,"stdout"),Drain(stderr,"stderr"));
                    try {await done.WaitAsync(time.Token);}
                    catch(OperationCanceledException)
                    {
                        Kill(group,process.Id);await done;
                        ct.ThrowIfCancellationRequested();
                        throw new Failure("HOOK_TIMEOUT",label+" timed out");
                    }
                    result=process.ExitCode;
                    if(result!=0) throw new Failure("HOOK_FAILED",$"{label} exited with code {result}");
                }
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                s.Fault(e is Failure f?f.Code:"HOOK_FAILED",e.Message);
                if(!after) return;
            }
            finally
            {
                Release(group);
                s.Log($"{label} exit={result?.ToString()??"unknown"}");
                s.HookResults.Add(result);s.Hook=null;s.HookGroup=null;s.Save();
            }
        }
    }
}
