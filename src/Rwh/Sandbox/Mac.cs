// parents: @.frostline/graph/m-macos-sandbox.xml, @.frostline/graph/m-hooks.xml
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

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
    // Seatbelt profile modeled on the deny-default profiles Chromium, WebKit and Mozilla ship for their
    // graphics processes. The last matching rule wins.
    const string Profile="""
        (version 1)
        (deny default)
        ; Descendants may start and may signal or inspect only themselves.
        (allow process-fork process-exec)
        (allow signal (target self))
        (allow process-info* (target self))
        (allow sysctl-read)
        ; Locale, appearance and keyboard preferences through cfprefsd.
        (allow user-preference-read)
        ; WindowServer, Metal, CoreAudio, font, pasteboard and notification daemons, shared memory and IOKit.
        (allow mach-lookup)
        (allow ipc-posix-shm)
        (allow iokit-open)
        (if (defined? 'iokit-get-properties) (allow iokit-get-properties))
        ; Metadata everywhere so stat() and realpath() resolve every path component; contents only from
        ; system trees and the stand.
        (allow file-read-metadata (subpath "/"))
        (allow file-read* file-map-executable
            (subpath "/System") (subpath "/usr") (subpath "/private/etc") (subpath "/dev")
            (subpath "/Library/Fonts") (subpath "/Library/Application Support/Apple/Fonts")
            (subpath "/Library/ColorSync/Profiles") (subpath "/Library/Audio/Plug-Ins")
            (path "/Library/Preferences/.GlobalPreferences.plist") (path "/Library/Preferences/com.apple.HIToolbox.plist")
            (path "/Library/Managed Preferences/.GlobalPreferences.plist")
            (subpath "/private/var/db/dyld") (subpath "/private/var/db/oah") (subpath "/private/var/db/timezone")
            (subpath "/private/var/db/CVMS") (prefix "/private/tmp/cvmsCodeSignObj"))
        (allow file-write-unlink (prefix "/private/tmp/cvmsCodeSignObj"))
        (allow file-read-data file-write-data file-ioctl (literal "/dev/dtracehelper"))
        (allow file-write* (literal "/dev/null"))
        (allow file-read* file-write* file-map-executable
            (subpath (param "GAME")) (subpath (param "RUN")) (subpath (param "PIPE")))
        ; Ordinary outbound internet, the system resolver and log sockets, and this Run's game channel.
        (allow network-outbound (remote ip "*:*"))
        (allow network-outbound (literal "/private/var/run/mDNSResponder") (literal "/private/var/run/syslog")
            (literal "/private/var/run/asl_input") (literal (param "SOCKET")))
        (allow network* (local unix-socket (subpath (param "PIPE"))))
        """;
    // Appended only when confstr reports the per-user cache directory: Metal compiles shaders in a helper that
    // caches under com.apple.metal*, and the font server keeps its registry there. No other user cache is exposed.
    const string CacheProfile="""
        (define cache (param "CACHE"))
        (define (metal-prefix) (string-append "^" (regex-quote cache) #"/([^/]+/)?com\.apple\.(metal|metalfe|gpuarchiver)"))
        (allow file-read* file-write-create file-write-unlink
            (require-all (vnode-type DIRECTORY) (regex (string-append (metal-prefix) "$"))))
        (allow file-read* file-write*
            (require-all (vnode-type REGULAR-FILE) (regex (string-append (metal-prefix) "/"))))
        (allow file-read* (subpath (string-append cache "/com.apple.FontRegistry")))
        """;

    [DllImport("libc", SetLastError=true)] static extern nint realpath(string path, nint result);
    [DllImport("libc")] static extern void free(nint pointer);
    [DllImport("libc")] static extern nint confstr(int name, byte[]? buffer, nint length);
    const int DarwinUserCacheDir=65538; // _CS_DARWIN_USER_CACHE_DIR

    // confstr names the per-user cache directory, e.g. /var/folders/ab/.../C/. Null disables the cache rules.
    static string? Cache()
    {
        nint size=confstr(DarwinUserCacheDir,null,0);
        if(size<=1||size>4096) return null;
        var buffer=new byte[(int)size];
        if(confstr(DarwinUserCacheDir,buffer,size)!=size) return null;
        string path=Encoding.UTF8.GetString(buffer,0,(int)size-1);
        return Directory.Exists(path)?Canonical(path):null;
    }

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

    static void Policy(ProcessStartInfo p,string run,string pipe,string socket)
    {
        string? cache=Cache();
        foreach(string item in new[]{"-D","GAME="+Canonical(".rwh/game"),"-D","RUN="+Canonical(run),
            "-D","PIPE="+Canonical(pipe),"-D","SOCKET="+Canonical(socket),"-D","CACHE="+(cache??""),"-p",
            cache==null?Profile:Profile+CacheProfile}) p.ArgumentList.Add(item);
    }
    internal static void Check()
    {
        if(File.Exists(Tool))
        {
            var p=new ProcessStartInfo(Tool){RedirectStandardError=true};
            Policy(p,Path.GetFullPath(".rwh/runs"),"/tmp/rwh-check","/tmp/rwh-check/game/runtime");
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
        // Unity keeps Player.log under ~/Library/Logs/<Company>/<Product>/ on macOS, and RimWorld 1.7 moved it
        // into a Logs folder there, as on Linux.
        Bind(Workspace.Data+"/Library/Logs/Ludeon Studios/RimWorld by Ludeon Studios/Logs",logs);
        var args=p.ArgumentList.ToArray();
        p.ArgumentList.Clear();
        Policy(p,run,Path.GetDirectoryName(env["RWH_PIPE"]!)!,env["RWH_PIPE"]!);
        p.ArgumentList.Add(p.FileName);
        foreach(var arg in args)p.ArgumentList.Add(arg);
        p.FileName=Tool;
        return Spawn(p,group);
    }
}
