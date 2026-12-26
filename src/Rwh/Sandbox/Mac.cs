// parents: @.frostline/graph/m-macos-sandbox.xml, @.frostline/graph/m-hooks.xml
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Rwh.Sandbox;

[SupportedOSPlatform("macos")]
static class Mac
{
    const string Tool="/usr/bin/sandbox-exec";
    [DllImport("libc")] static extern int setpgid(int pid,int group);
    [DllImport("libc")] static extern int getpgid(int pid);
    [DllImport("libc")] static extern int kill(int pid,int sig);
    [DllImport("libc")] static extern int execv(string path,IntPtr argv);
    static string Record(string group)=>Workspace.State+"/process-"+group;

    public static int Group(string[] args)
    {
        if(!Guid.TryParseExact(args[1],"N",out _) || setpgid(0,0)!=0) return 126;
        AtomicFile.Write(Record(args[1]),new {pid=Environment.ProcessId});
        Environment.CurrentDirectory=args[2];
        var values=args.Skip(3).Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
        var argv=Marshal.AllocHGlobal(IntPtr.Size*values.Length);
        Marshal.Copy(values,0,argv,values.Length);
        execv(args[3],argv);
        return 127;
    }

    static Process Spawn(ProcessStartInfo p,string group)
    {
        p.ArgumentList.Insert(0,p.FileName);
        p.ArgumentList.Insert(0,p.WorkingDirectory);
        p.ArgumentList.Insert(0,group);
        p.ArgumentList.Insert(0,"__rwh_group");
        p.WorkingDirectory=Environment.CurrentDirectory;
        p.FileName=Environment.ProcessPath!;
        return Process.Start(p)!;
    }

    internal static (Process,StreamReader,StreamReader) Hook(ProcessStartInfo p,string group)
    {
        var proc=Spawn(p,group);
        return (proc,proc.StandardOutput,proc.StandardError);
    }
    internal static void Release(string group)=>File.Delete(Record(group));
    internal static Process? Find(string group,int? pid)
    {
        var record=AtomicFile.Read<Dictionary<string,int>>(Record(group));
        if(record==null && !pid.HasValue) return null;
        int id=record?["pid"]??pid!.Value;
        if(pid.HasValue && pid!=id) throw new Failure("STOP_FAILED","Process record mismatch");
        if(getpgid(id)<0) return null;
        if(getpgid(id)!=id) throw new Failure("STOP_FAILED","Cannot establish process group ownership");
        return Process.GetProcessById(id);
    }
    internal static void Kill(string group,int pid)
    {
        if(pid>1 && getpgid(pid)==pid) kill(-pid,9);
        else if(pid>1) kill(pid,9);
    }
    static string Profile="""
        (version 1)
        (deny default)
        (allow process-fork process-exec sysctl-read mach-lookup iokit-open)
        (allow signal (target self))
        (allow file-read* file-map-executable
            (subpath "/System") (subpath "/usr") (subpath "/Library/Fonts")
            (subpath "/private/var/db/dyld") (subpath "/private/etc") (subpath "/dev"))
        (allow file-write* (literal "/dev/null"))
        (allow file-read* file-write* file-map-executable
            (subpath (param "GAME")) (subpath (param "RUN")) (subpath (param "PIPE")))
        (allow network-outbound (remote ip "*:*"))
        (allow network* (local unix-socket (subpath (param "PIPE"))))
        """;

    [DllImport("libc", SetLastError=true)] static extern nint realpath(string path, nint result);
    [DllImport("libc")] static extern void free(nint pointer);

    // Seatbelt matches resolved paths. Preflight can name a yet-to-be-created leaf.
    static string Canonical(string path)
    {
        string absolute = Path.GetFullPath(path);
        if (!Directory.Exists(absolute) && Path.GetDirectoryName(absolute) is string parent)
            return Path.Combine(Canonical(parent), Path.GetFileName(absolute));
        nint resolved = realpath(absolute, 0);
        if (resolved == 0) throw new Failure("SANDBOX_UNAVAILABLE","macOS Seatbelt: cannot resolve " + absolute);
        try { return Marshal.PtrToStringUTF8(resolved)!; }
        finally { free(resolved); }
    }

    static void Policy(ProcessStartInfo p,string run,string pipe)
    {
        foreach(string item in new[]{"-D","GAME="+Canonical(".rwh/game"),"-D","RUN="+Canonical(run),
            "-D","PIPE="+Canonical(pipe),"-p",Profile}) p.ArgumentList.Add(item);
    }
    internal static void Check()
    {
        if(File.Exists(Tool))
        {
            var p=new ProcessStartInfo(Tool){RedirectStandardError=true};
            Policy(p,Path.GetFullPath(".rwh/runs"),"/tmp/rwh-check");
            p.ArgumentList.Add("/usr/bin/true");
            using var proc=Process.Start(p)!;
            proc.WaitForExit();
            if(proc.ExitCode==0)return;
            throw new Failure("SANDBOX_UNAVAILABLE","macOS Seatbelt: verify SBPL support. "+proc.StandardError.ReadToEnd());
        }
        throw new Failure("SANDBOX_UNAVAILABLE","macOS Seatbelt: sandbox-exec required. Check OS support.");
    }
    internal static Process Launch(ProcessStartInfo p,string group,string logs)
    {
        string home=Path.GetFullPath(Workspace.Data);
        var run=Directory.GetParent(logs)!.FullName;
        var env=p.Environment;
        env["HOME"]=env["CFFIXED_USER_HOME"]=home;
        env["TMPDIR"]=home+"/Temp/";
        env["PATH"]="/usr/bin:/bin";
        env["LANG"]="en_US.UTF-8";
        void Bind(string path,string dest)
        {
            SafePath.CheckPath(Path.GetDirectoryName(path)!);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(new DirectoryInfo(path).LinkTarget!=null) Directory.Delete(path);
            Directory.CreateSymbolicLink(path,dest);
        }
        Bind(Workspace.Install+"/.rwh/runs/latest",run);
        Bind(Workspace.Data+"/Library/Application Support/Ludeon Studios/RimWorld by Ludeon Studios/Logs",logs);
        var args=p.ArgumentList.ToArray();
        p.ArgumentList.Clear();
        Policy(p,run,Path.GetDirectoryName(env["RWH_PIPE"]!)!);
        p.ArgumentList.Add(p.FileName);
        foreach(var arg in args)p.ArgumentList.Add(arg);
        p.FileName=Tool;
        return Spawn(p,group);
    }
}
