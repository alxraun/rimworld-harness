// parents: @.frostline/graph/m-linux-sandbox.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-hooks.xml
using System.Diagnostics;
using Rwh.Supervisor;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Rwh.Sandbox;

static class Linux
{
    [DllImport("libc",EntryPoint="kill")] static extern int Signal(int pid,int signal);
    [DllImport("libc",EntryPoint="getpgid")] static extern int Group(int pid);

    internal static string Tool(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            var path = Path.Combine(dir, name);
            if (File.Exists(path) && access(path, 1) == 0) return path;
        }
        throw Unavailable(name+" not found in PATH");
    }
    [DllImport("libc")] static extern int access(string path, int mode);

    static ProcessStartInfo Base()
    {
        var start=new ProcessStartInfo(Tool("setsid"));
        start.Environment.Clear();
        start.Environment["PATH"]="/usr/bin:/bin";
        string bwrap=Tool("bwrap");
        foreach(string arg in new[]{bwrap,"--unshare-user","--unshare-pid","--unshare-ipc","--unshare-uts",
            "--ro-bind","/usr","/usr","--proc","/proc","--dev","/dev","--tmpfs","/tmp","--tmpfs","/dev/shm"})
            start.ArgumentList.Add(arg);
        foreach(string dir in new[]{"bin","lib","lib64","sbin"})
        {
            string path="/"+dir;
            if(!Directory.Exists(path)) continue;
            if(new DirectoryInfo(path).LinkTarget is {} target) Add(start,"--symlink",target,path);
            else Add(start,"--ro-bind",path,path);
        }
        return start;
    }
    static void Add(ProcessStartInfo p,params string[] args)
    {
        foreach(string arg in args) p.ArgumentList.Add(arg);
    }
    static Failure Unavailable(string reason)=>new("SANDBOX_UNAVAILABLE",
        "Linux Bubblewrap: "+reason+". Check system bwrap, setsid and user namespaces.");
    internal static void Check()
    {
        try
        {
            var p=Base();
            p.RedirectStandardError=true;
            Add(p,"--","/usr/bin/true");
            using var process=Process.Start(p)!;
            string err=process.StandardError.ReadToEnd();
            process.WaitForExit();
            if(process.ExitCode!=0) throw Unavailable(err.Trim());
        }
        catch(System.ComponentModel.Win32Exception e){throw Unavailable(e.Message);}
    }

    public static Process Launch(ProcessStartInfo game,string group,string logs,GraphicsMode graphics)
    {
        var p=Base();
        var env=p.Environment;
        foreach(var pair in game.Environment) env[pair.Key]=pair.Value;
        env["RWH_GROUP"]=group;
        string home="/game/AppData";
        env["HOME"]=home;
        env["XDG_CONFIG_HOME"]=home+"/.config";
        env["XDG_RUNTIME_DIR"]="/run/rwh";
        env["TMPDIR"]=home+"/Temp";
        env["RWH_DIRECTORY"]="/artifacts";
        bool rendered = graphics != GraphicsMode.Headless;
        string[] keys = rendered ? ["LANG","LC_ALL","DISPLAY","WAYLAND_DISPLAY","__GLX_VENDOR_LIBRARY_NAME","__NV_PRIME_RENDER_OFFLOAD","DRI_PRIME","XDG_SESSION_TYPE"] : ["LANG","LC_ALL"];
        foreach(string key in keys)
            if(Environment.GetEnvironmentVariable(key) is {} value && value is not ("." or "..") && Regex.IsMatch(value,@"\A[\w:.\-]+\z")) env[key]=value;
        string? runtime=Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!Path.IsPathFullyQualified(runtime ?? "")) runtime=null;
        // A hidden Wayland window has no configured surface. XWayland can
        // present to an unmapped window without displaying it.
        if (graphics == GraphicsMode.NoWindow && env.ContainsKey("DISPLAY"))
        {
            env.Remove("WAYLAND_DISPLAY");
            env["XDG_SESSION_TYPE"]="x11";
        }
        // A rendered game needs a working display. Report a missing or unsupported one
        // before launch instead of letting the game die with an unexplained early exit.
        // -Headless and the fixture (which opens no window) need no display.
        if (rendered)
        {
            bool waylandLive=env.TryGetValue("WAYLAND_DISPLAY",out string? wayland) && wayland!.Length>0 && runtime!=null && File.Exists(Path.Combine(runtime,wayland));
            if (!waylandLive)
            {
                if (!env.TryGetValue("DISPLAY",out string? candidate))
                {
                    if (env.TryGetValue("WAYLAND_DISPLAY",out string? dead) && dead!.Length>0)
                        throw Unavailable("Wayland socket "+Path.Combine(runtime??"",dead)+" is missing. Check WAYLAND_DISPLAY and XDG_RUNTIME_DIR.");
                    throw Unavailable("No DISPLAY or WAYLAND_DISPLAY for the rendered game. Use -Headless or start a display.");
                }
                if (Regex.Match(candidate!,@"\A(?:unix)?:([0-9]+)(?:\.[0-9]+)?\z") is not { Success:true } found)
                    throw Unavailable("display "+candidate+" is not a local X server. Use DISPLAY=:N or Wayland.");
                string socket="/tmp/.X11-unix/X"+found.Groups[1].Value;
                if (!File.Exists(socket)) throw Unavailable("X socket "+socket+" is missing. Check DISPLAY and the running X server.");
            }
        }
        void Mount(string from,string? to=null,string mode="--ro-bind")
        {
            if(Path.Exists(from)) Add(p,mode,from,to??from);
        }
        foreach(var path in new[]{"/etc/ld.so.cache","/etc/fonts","/etc/localtime","/etc/hosts","/etc/resolv.conf",
            "/etc/nsswitch.conf","/etc/ssl/certs","/etc/vulkan","/etc/alsa","/etc/pulse","/etc/machine-id",
            "/var/cache/fontconfig","/sys/devices","/sys/class/drm","/sys/dev","/sys/bus/pci","/proc/driver/nvidia"}) Mount(path);
        if (rendered) foreach(var path in new[]{"/dev/dri","/dev/nvidiactl","/dev/nvidia0","/dev/nvidia1","/dev/nvidia-modeset","/dev/nvidia-uvm"})
            Mount(path,null,"--dev-bind");
        Add(p,"--dir","/run/rwh");
        if(rendered && runtime != null)
        {
            foreach(string socket in new[]{"pipewire-0","pulse/native",env.TryGetValue("WAYLAND_DISPLAY",out var wl)?wl!:""})
                if(socket.Length>0 && File.Exists(Path.Combine(runtime,socket))) Mount(Path.Combine(runtime,socket),"/run/rwh/"+socket);
            env["PULSE_SERVER"]="unix:/run/rwh/pulse/native";
        }
        if(env.TryGetValue("DISPLAY",out string? display) && Regex.Match(display!,@"\A(?:unix)?:([0-9]+)(?:\.[0-9]+)?\z") is { Success:true } match)
        {
            Mount("/tmp/.X11-unix/X"+match.Groups[1].Value);
            string? auth=Environment.GetEnvironmentVariable("XAUTHORITY")
                ??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".Xauthority");
            if(Path.IsPathFullyQualified(auth) && File.Exists(auth)) { Mount(auth,"/run/rwh/Xauthority");env["XAUTHORITY"]="/run/rwh/Xauthority"; }
        }
        string ipcDir=env["RWH_CHANNEL"]!;
        env["RWH_CHANNEL"]="/run/rwh/ipc";
        Add(p,"--bind",ipcDir,"/run/rwh/ipc","--bind",Path.GetFullPath(".rwh/game"),"/game",
            "--bind",Directory.GetParent(logs)!.FullName,"/artifacts",
            "--bind",logs,home+"/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/Logs",
            "--bind",Directory.GetParent(logs)!.FullName,"/game/RimWorld/.rwh/runs/latest",
            "--chdir","/game/RimWorld","--","/game/RimWorld/"+Path.GetFileName(game.FileName));
        Add(p,game.ArgumentList.ToArray());
        p.RedirectStandardError=p.RedirectStandardOutput=true;
        var child=Process.Start(p)!;
        void Log(object sender,DataReceivedEventArgs e)
        {
            if(e.Data!=null) Supervisor.RunState.Append(logs,e.Data);
        }
        child.ErrorDataReceived+=Log;child.OutputDataReceived+=Log;
        child.BeginErrorReadLine();child.BeginOutputReadLine();
        return child;
    }

    internal static (Process,StreamReader,StreamReader) Hook(ProcessStartInfo p,string group)
    {
        p.ArgumentList.Insert(0,p.FileName);
        p.FileName=Tool("setsid");
        p.Environment["RWH_GROUP"]=group;
        var child=Process.Start(p)!;
        return (child,child.StandardOutput,child.StandardError);
    }

    internal static Process? Find(string group,int? pid)
    {
        int? candidate = null;
        foreach(string dir in Directory.EnumerateDirectories("/proc"))
        {
            if(!int.TryParse(Path.GetFileName(dir),out int id)) continue;
            try
            {
                if (!File.ReadAllText(dir+"/environ").Split('\0').Contains("RWH_GROUP="+group)) continue;
                int pgid = Group(id);
                if (pgid <= 1) continue;
                if (pid == pgid) return Process.GetProcessById(pgid);
                // A descendant may have created another session. Never guess which group to stop.
                if (candidate == null) candidate = pgid;
                else if (candidate != pgid) candidate = -1;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        if (candidate != null)
        {
            if (pid.HasValue || candidate < 0) throw new Failure("STOP_FAILED","Ambiguous process group");
            return Process.GetProcessById(candidate.Value);
        }
        if(pid.HasValue && File.Exists($"/proc/{pid}/exe")) throw new Failure("STOP_FAILED","Process identity uncertain");
        return null;
    }

    internal static void Kill(string group,int pid)
    {
        if(pid>1 && Group(pid)==pid) Signal(-pid,9);
        else if(pid>1 && File.Exists($"/proc/{pid}/exe")) Process.GetProcessById(pid).Kill(true);
    }
}
