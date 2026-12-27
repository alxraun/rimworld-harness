// parents: @.frostline/graph/m-commands.xml, @.frostline/graph/m-output.xml, @.frostline/graph/m-project.xml
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Mods;
using Rwh.Protocol;
using Rwh.Sandbox;
using Rwh.Supervisor;

namespace Rwh;

sealed class Options
{
    public string Cwd {get;set;}=Environment.CurrentDirectory;
    public string Command {get;set;}="";
    public bool Json,Verbose,Quiet,Help,Yes,Check,Steam,Version;
    public string? Config {get;set;}
    public string? SteamPath {get;set;}
    public string? SteamUser {get;set;}
    public string? GamePath,File,Topic;
    public int? Timeout;
    public Selection Selection {get;set;}=new("default",[],[]);
    public string[] Args {get;set;}=[];
    public List<string> Operands {get;set;}=[];
    // Per-item detail: only with -v, on stderr, never on stdout.
    public void Progress(string text){if(Verbose) Console.Error.WriteLine(PlainOutput.Safe(text));}
    // A key stage of the command, printed to stderr after a short delay unless --json or --quiet.
    public IDisposable Step(string text,bool verboseOnly=false)=>PlainOutput.Step(this,text,verboseOnly);
    public void Announce(string text)=>PlainOutput.StepLine(this,text);

    public static Options Parse(string[] args)
    {
        var o=new Options();
        List<string> add=[],remove=[];
        string profile="default";
        HashSet<string> used=[];
        Failure Bad(string text)=>new("INVALID_ARGUMENT",text);
        for(int i=0;i<args.Length;i++)
        {
            string arg=args[i];
            string Value()
            {
                if(++i>=args.Length||args[i].Length==0||args[i].StartsWith("--"))throw Bad("Missing value for "+arg);
                return args[i];
            }
            if(arg.StartsWith('-') && arg is not ("--with" or "--without") && !used.Add(arg))
                throw Bad("Repeated "+arg);
            switch(arg)
            {
                case "--help":o.Help=true;break;
                case "--version":o.Version=true;break;
                case "--json":o.Json=true;break;
                case "-v":case "--verbose":o.Verbose=true;break;
                case "-q":case "--quiet":o.Quiet=true;break;
                case "--config":o.Config=Path.GetFullPath(Value());break;
                case "--game-path" when o.Command=="init":o.GamePath=Path.GetFullPath(Value());break;
                case "--source" when o.Command=="init":if(Value()!="steamcmd")throw Bad("Expected steamcmd");o.Steam=true;break;
                case "--steamcmd-path" when o.Command is "init" or "run" or "update-mods":o.SteamPath=Path.GetFullPath(Value());break;
                case "--steam-username" when o.Command is "init" or "run" or "update-mods":
                    o.SteamUser=Value();
                    if(!System.Text.RegularExpressions.Regex.IsMatch(o.SteamUser,@"\A[A-Za-z0-9_.-]+\z"))throw Bad("Expected a Steam account name (letters, digits, '_', '.', '-')");
                    break;
                case "--profile" when o.Command=="run":profile=Value();break;
                case "--with" when o.Command=="run":add.Add(Value());break;
                case "--without" when o.Command=="run":remove.Add(Value());break;
                case "--" when o.Command=="run":o.Args=args[(i+1)..];i=args.Length;break;
                case "--check" when o.Command=="update-mods":o.Check=true;break;
                case "--yes" when o.Command is "clean" or "reset":o.Yes=true;break;
                case "--timeout" when o.Command=="exec":
                    o.Timeout=int.TryParse(Value(),out int sec)&&sec>=0?sec:throw Bad("Expected non-negative timeout");break;
                case "--file" when o.Command=="exec":o.File=Path.GetFullPath(Value());break;
                default:
                    if(arg.StartsWith('-'))throw Bad("Unknown option "+arg);
                    if(o.Command.Length==0&&o.Help)
                    {
                        // rwh --help cli|configuration|cs-scripting or rwh --help COMMAND.
                        if(o.Topic!=null) throw Bad("Unexpected argument "+arg);
                        if(global::Rwh.Help.Topics.Contains(arg)) o.Topic=arg;
                        else if(global::Rwh.Help.Commands.Contains(arg)) o.Command=arg;
                        else throw Bad($"Unknown help topic {arg}. Available topics: {string.Join(", ", global::Rwh.Help.Topics)}; commands: {string.Join(", ", global::Rwh.Help.Commands)}.");
                    }
                    else if(o.Command.Length==0) o.Command=arg is "init" or "run" or "stop" or "status" or "exec" or "update-mods" or "reset" or "clean"?arg:throw Bad("Unknown command "+arg);
                    else if(o.Command is "exec" or "update-mods")o.Operands.Add(arg);
                    else throw Bad("Unexpected argument "+arg);
                    break;
            }
        }
        if(o.Quiet&&o.Verbose)throw Bad("--quiet and --verbose are mutually exclusive");
        o.Selection=new(profile,add.ToArray(),remove.ToArray());
        if(o.Version&&(o.Help||o.Command.Length>0||o.Config!=null))throw Bad("--version takes no command, --help or --config");
        if(o.Command==""&&!o.Help&&!o.Version || o.Steam&&o.GamePath!=null ||
           o.Command=="exec"&&o.Operands.Count+(o.File==null?0:1)>1)throw Bad("Missing command or incompatible arguments");
        return o;
    }
}

static class Cli
{
    internal static JsonObject Error(Exception e)
    {
        string code=e switch { Failure f=>f.Code, OperationCanceledException=>"INTERRUPTED",IOException or UnauthorizedAccessException=>"IO_ERROR",_=>"INTERNAL_ERROR"};
        // An unexpected fault is for diagnosing: the full trace names the failing component.
        string message=e is Failure ? e.Message : e.ToString();
        JsonObject obj=new(){["error"]=code,["message"]=message};
        if(e is Failure {Details:{} details})obj["details"]=JsonSerializer.SerializeToNode(details,Wire.Json);
        if(code=="STAND_BUSY")
        {
            // The accepted owner publishes run.json moments after taking the lock.
            RunState? active=RunStore.Load();
            for(int i=0;active?.Busy!=true && i<100;i++){Thread.Sleep(50);active=RunStore.Load();}
            obj["activeRun"]=active?.Busy==true?active.Run:null;
        }
        return obj;
    }

    static object Maintain(Options o)
    {
        bool clean=o.Command=="clean";
        string[] targets=clean?[".rwh/",".agents/skills/rwh/"]:[Workspace.Data+"/",GameInstallation.Content(Workspace.Install)+"/Mods/"];
        using var file=o.Yes || Directory.Exists(Workspace.State) ? StandLock.TryLock()??throw StandLock.Busy() : null;
        if(RunStore.Load()?.Busy==true)throw StandLock.Busy();
        string warning=o.Command+" deletes saved games.";
        if(!o.Yes)return new {error="CONFIRMATION_REQUIRED",message=warning+" Pass --yes to confirm.",targets};
        SafePath.CheckPath(".agents/skills");
        if(clean)
        {
            if(OperatingSystem.IsWindows())Windows.Clean();
            SafePath.Remove(".agents/skills/rwh");
            StandLock.Clean(file!);
            return new {removed=targets,warnings=new[]{warning}};
        }
        Workspace.Recover();
        GameInstallation.Verify(Workspace.Install,null);
        ModStorage.Reset();
        foreach(var target in targets){SafePath.Remove(target.TrimEnd('/'));Directory.CreateDirectory(target);}
        Directory.CreateDirectory(Workspace.Data+"/Temp");
        Workspace.SeedPrefs();
        return new {reset=targets,warnings=new[]{warning}};
    }

    static async Task<object> Dispatch(Options o,CancellationToken ct)
    {
        Rwh.Protocol.Log.Debug("cli.dispatch",("command",o.Command));
        if(o.Version)return new {version=Build.Product,commit=Build.Commit,@interface=Build.Interface};
        if(o.Help)return new {help=o.Topic==null?Help.Text(o.Command):Help.Topic(o.Topic)};
        if(o.Command=="exec"&&o.File==null&&o.Operands.Count==0&&!Console.IsInputRedirected)
            throw new Failure("INVALID_ARGUMENT","Supply CODE, --file or redirected stdin.");
        Workspace.Locate(o.Command,o.Config);
        o.Progress(o.Command+" in "+Environment.CurrentDirectory);
        var state=await SupervisorClient.Current(o,ct);
        switch(o.Command)
        {
            case "run":case "stop":case "status":return await SupervisorClient.Control(o,state,ct);
            case "exec":return await RuntimeClient.Exec(o,state,ct);
            case "clean":case "reset":return Maintain(o);
            case "init":
                using(var file=StandLock.Acquire())return await Workspace.Init(o,ct);
            default:
                using(var file=o.Check?null:StandLock.Acquire())
                {
                    var m=Configuration.Parse(File.ReadAllText(o.Config??"rwh.yaml"));
                    var results=await ModManager.Update(m,o.Operands.ToArray(),o.Check,o.SteamPath,o.SteamUser,o.Progress,o.Announce,ct);
                    var array=JsonSerializer.SerializeToNode(results,Wire.Json)!.AsArray();
                    if(array.Any(x=>(string?)x?["status"]=="failed"))
                        return new {results,error="UPDATE_FAILED",message="One or more updates failed."};
                    return new {results};
                }
        }
    }

    public static async Task<int> Main(string[] args)
    {
        if(OperatingSystem.IsWindows() && args is ["__rwh_owner" or "__rwh_resume",var id] && Guid.TryParseExact(id,"N",out _))
            return await SupervisorHost.MainLoop(args[0]=="__rwh_resume",Workspace.State+"/"+id+".receipt");
        if(args is ["__rwh_owner"] or ["__rwh_resume"])return await SupervisorHost.MainLoop(args[0]=="__rwh_resume");
        if(OperatingSystem.IsMacOS()&&args.FirstOrDefault()=="__rwh_group")return Mac.Group(args);
        using var cancel=new CancellationTokenSource();
        Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        // The CLI is an entry point: under RWH_DEBUG bind its own log file. Never
        // stderr (the stderr contract) and never stdout (the JSON contract).
        StreamWriter? cliLog=null;
        if(Rwh.Protocol.Log.IsEnabled)
        {
            var dir=Path.Combine(Path.GetTempPath(),"rwh");
            Directory.CreateDirectory(dir);
            // Concurrent rwh processes append to the same log; share everything.
            cliLog=new StreamWriter(File.Open(Path.Combine(dir,"cli.log"),FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)){AutoFlush=true};
            Rwh.Protocol.Log.Sink=cliLog.WriteLine;
        }
        JsonObject response;
        Options? options = null;
        try
        {
            options = Options.Parse(args);
            response = JsonSerializer.SerializeToNode(await Dispatch(options, cancel.Token), Wire.Json)!.AsObject();
        }
        catch(Exception e){response=Error(e);}
        string? code=(string?)response["error"];
        if(args.TakeWhile(x=>x!="--").Contains("--json")) Console.WriteLine(response.ToJsonString());
        else if(response["help"]!=null) Console.Write(response["help"]?.ToString());
        else if(options?.Version==true&&response["version"]!=null) Console.WriteLine(response["version"]);
        else PlainOutput.Write(options, response);
        return code switch {null=>0,"INVALID_ARGUMENT"=>2,"INTERRUPTED"=>130,_=>1};
    }
}
