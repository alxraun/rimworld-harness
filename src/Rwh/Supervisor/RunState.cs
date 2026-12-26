// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-run-history.xml
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rwh.Protocol;
using Rwh.Mods;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

record Issue(string Code,string Message,object? Details=null);
record Identity(int Pid,DateTime Created,string? Path)
{
    // Pid and start time identify the process. The executable path is best effort: after bwrap
    // enters its namespaces /proc/<pid>/exe and maps of the game are not readable from the host.
    public static Identity Capture(Process p)=>new(p.Id,p.StartTime.ToUniversalTime(),p.MainModule?.FileName);
    // ExitCode of a reattached process is not readable on Unix; the owner then records the unknown code as null.
    public static int? ExitCode(Process p)
    {
        try { return p.ExitCode; }
        catch(InvalidOperationException) { return null; }
    }
}
record Keys(string Host,string Game);
sealed class RunState
{
    const string FileName=".rwh/state/run.json";
    public int Schema {get;set;}=1;
    public long Run {get;set;}
    public string State {get;set;}="preparing";
    // Human name of the current stage; the CLI shows transitions to the waiting user.
    public string? Step {get;set;}
    public DateTime StartedAt {get;set;}=DateTime.UtcNow;
    public DateTime? Launched {get;set;}
    public DateTime? StopAt {get;set;}
    public bool Intent {get;set;}
    public bool Forced {get;set;}
    public bool Ready {get;set;}
    public int? ExitCode {get;set;}
    public string? Reason {get;set;}
    public string Group {get;set;}=Guid.NewGuid().ToString("N");
    public string GamePipe {get;set;}="";
    public int Owner {get;set;}
    public Identity? Game {get;set;}
    public Identity? Hook {get;set;}
    public string? HookGroup {get;set;}
    public int AfterIndex {get;set;}
    public List<int?> HookResults {get;set;}=[];
    public required Manifest Manifest {get;set;}
    public required Selection Selection {get;set;}
    public string[] Args {get;set;}=[];
    public string[] ExpectedMods {get;set;}=[];
    public string[]? ActualMods {get;set;}
    public List<Issue> Errors {get;set;}=[];
    public List<string> Warnings {get;set;}=[];
    [JsonIgnore] public bool Busy=>State is not ("finished" or "failed");
    [JsonIgnore] public string Folder=>$".rwh/runs/{Run:D4}";
    [JsonIgnore] public string Logs=>Folder+"/logs";
    [JsonIgnore] public string? LogPath=>File.Exists(Logs+"/Player.log")?Logs+"/Player.log":File.Exists(Logs+"/rwh.log")?Logs+"/rwh.log":null;
    [JsonIgnore] public string PipeDir=>"/tmp/rwh-"+Group;
    [JsonIgnore] public string HostPipe=>OperatingSystem.IsWindows()?"rwh-"+Group:PipeDir+"/host";
    [JsonIgnore] public string KeyPath=>Workspace.State+"/"+Group+".keys";

    public static RunState? Load()
    {
        string? text=File.Exists(FileName)?File.ReadAllText(FileName):null;
        RunState? s;
        try { s=text==null?null:JsonSerializer.Deserialize<RunState>(text,Wire.Json)??throw new JsonException(); }
        catch(JsonException e){ throw new Failure("IO_ERROR","Invalid state "+FileName+": "+e.Message); }
        if(s!=null && (!text!.Contains("\"schema\":",StringComparison.Ordinal) || !text.Contains("\"group\":",StringComparison.Ordinal) ||
            s.Schema!=1 || s.Run<1 || !Guid.TryParseExact(s.Group,"N",out _) ||
            s.State is not ("preparing" or "starting" or "running" or "stopping" or "finalizing" or "finished" or "failed")))
            throw new Failure("IO_ERROR","Unknown or invalid Run snapshot.");
        return s;
    }

    public void Save(string? phase=null)
    {
        if(phase!=null) State=phase;
        Workspace.Write(FileName,this);
    }

    public void History()
    {
        LocalSource.CheckPath(Logs);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Folder+"/screenshots");
        const string latest=".rwh/runs/latest";
        if(OperatingSystem.IsWindows()) Windows.Junction(latest,Folder);
        else
        {
            if(new DirectoryInfo(latest).LinkTarget!=null) Directory.Delete(latest);
            Directory.CreateSymbolicLink(latest,Path.GetFileName(Folder));
        }
        if(Manifest.Keep>0)
            foreach(var dir in Directory.GetDirectories(".rwh/runs"))
                if(long.TryParse(Path.GetFileName(dir),out long n) && n>0 && n<=Run-Manifest.Keep &&
                    Path.GetFileName(dir)==n.ToString("D4")) LocalSource.Remove(dir);
    }

    static readonly object logLock=new();
    public static void Append(string logs,string message)
    {
        lock(logLock)
        {
            if(LocalSource.HasLink(Path.GetRelativePath(Environment.CurrentDirectory,Path.Combine(logs,"rwh.log")))) return;
            var path=Path.Combine(logs,"rwh.log");
            File.AppendAllText(path,$"{DateTime.UtcNow:O} {message}\n");
        }
    }
    public void Log(string message)=>Append(Logs,message);
    public void Fault(string code,string message,object? details=null)
    {
        Errors.Add(new(code,message,details)); Log(code+" "+message);Save();
    }
}
