// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-run-history.xml
using System.Diagnostics;
using System.Text.Json.Serialization;
using Rwh.Mods;

namespace Rwh.Supervisor;

record Issue(string Code,string Message,object? Details=null);
record Identity(int Pid,DateTime Created,string? Path)
{
    // Pid and start time identify the process. The executable path is best effort: after bwrap
    // enters its namespaces /proc/<pid>/exe and maps of the game are not readable from the host.
    public static Identity Capture(Process p)
    {
        var created = p.StartTime.ToUniversalTime();
        string? path;
        try { path = p.MainModule?.FileName; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException) { path = null; }
        return new(p.Id,created,path);
    }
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

    public int Owner {get;set;}
    public Identity? Game {get;set;}
    public Identity? Hook {get;set;}
    public string? HookGroup {get;set;}
    public int AfterIndex {get;set;}
    public List<int?> HookResults {get;set;}=[];
    public required Manifest Manifest {get;set;}
    public required Selection Selection {get;set;}
    // Only used during launch. Recovery never relaunches a game.
    internal GraphicsMode Graphics { get; init; }
    public string[] Args {get;set;}=[];
    public string[] ExpectedMods {get;set;}=[];
    public string[]? ActualMods {get;set;}
    public List<Issue> Errors {get;set;}=[];
    public List<string> Warnings {get;set;}=[];
    [JsonIgnore] public bool Busy=>State is not ("finished" or "failed");
    [JsonIgnore] public string Folder=>$".rwh/runs/{Run:D4}";
    [JsonIgnore] public string Logs=>Folder+"/logs";
    [JsonIgnore] public string? LogPath=>File.Exists(Logs+"/Player.log")?Logs+"/Player.log":File.Exists(Logs+"/rwh.log")?Logs+"/rwh.log":null;
    public const string IpcRoot=Workspace.State+"/ipc";
    [JsonIgnore] public string ChannelRoot=>IpcRoot+"/"+Group;
    [JsonIgnore] public string HostChannel=>ChannelRoot+"/host";
    [JsonIgnore] public string GameChannel=>ChannelRoot+"/game";
    [JsonIgnore] public string KeyPath=>Workspace.State+"/"+Group+".keys";

    public RunState() => Lifecycle = new(this);
    [JsonIgnore] public RunLifecycle Lifecycle { get; }

    static readonly object logLock=new();
    public static void Append(string logs,string message)
    {
        lock(logLock)
        {
            try
            {
                using var file = SafeFile.Log(logs, write:true);
                using var output = new StreamWriter(file);
                output.WriteLine($"{DateTime.UtcNow:O} {message}");
            }
            catch (IOException) { /* A damaged log must not prevent stop or recovery. */ }
        }
    }
    public void Log(string message)=>Append(Logs,message);
}
