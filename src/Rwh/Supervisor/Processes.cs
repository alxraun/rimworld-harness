// parents: @.frostline/graph/m-game-process.xml, @.frostline/graph/m-recovery.xml
using System.Diagnostics;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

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
        SafePath.CheckPath(Workspace.Data+"/Temp");
        SafePath.CheckPath(Workspace.Install+"/.rwh/runs");
        var start=new ProcessStartInfo(GameInstallation.Executable()){WorkingDirectory=Path.GetFullPath(Workspace.Install)};
        start.Environment.Clear();
        start.Environment["RWH_CHANNEL"]=Path.GetFullPath(s.GameChannel);
        start.Environment["RWH_TOKEN"]=keys.Game;
        start.Environment["RWH_RUN"]=s.Run.ToString();
        start.Environment["RWH_DIRECTORY"]=Path.GetFullPath(s.Folder);
        // Diagnostic gate must reach the confined process; without it a swallowed
        // failure there produces no evidence at all (s-sandbox.environment allows
        // validated necessities; RWH_DEBUG is one).
        if(Environment.GetEnvironmentVariable("RWH_DEBUG") is { } debug) start.Environment["RWH_DEBUG"]=debug;
        start.ArgumentList.Add("-savedatafolder=../AppData");
        foreach(string arg in s.Args) start.ArgumentList.Add(arg);
        string logs=Path.GetFullPath(s.Logs);
        return OperatingSystem.IsWindows()?Windows.Launch(start,s.Group,logs):
            OperatingSystem.IsMacOS()?Mac.Launch(start,s.Group,logs):Linux.Launch(start,s.Group,logs,s.Graphics);
    }
}
