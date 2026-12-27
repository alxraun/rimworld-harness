// parents: @.frostline/graph/m-fake-game.xml, @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/s-protocol.xml
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Rwh.Protocol;

// Stand-in for the game process: it speaks Rwh.Protocol v1 on the game channel, records
// what it was given and obeys explicit arguments. No game logic and no script execution:
// timing, exit, argument capture, IPC and access checks only. Starts -Headless.
//
// Arguments (after -savedatafolder=../AppData, from rwh.yaml or `rwh run -- ...`):
//   delay=MS        readiness after MS milliseconds (default 0)
//   exit=CODE       process exit code (default 0)
//   early           exit immediately with CODE, before serving the channel
//   selfexit=MS     exit by itself MS milliseconds after readiness
//   mismatch        report the mod list in reverse order
//   ignore          ignore shutdown requests
//   unresponsive    answer probe later than the client deadline
//   frames         stream synthetic protocol frames, then monitor a second client disconnect
//   badprobe        answer a probe with an incomplete error frame (no message)
//   control=PATH    file outside the stand to read and write (reported, never changed)
//   project=PATH    project root (reported: whether the game process can see it)
//   previous=PATH   directory of an earlier Run (reported: whether it is visible)

string Get(string name)=>Environment.GetEnvironmentVariable("RWH_"+name)??throw new Exception(name);
string? Option(string name)=>args.FirstOrDefault(a=>a.StartsWith(name+"=",StringComparison.Ordinal))?[(name.Length+1)..];
int Value(string name)=>int.TryParse(Option(name),out var n)?n:0;
string root=Get("DIRECTORY");
string log=Path.Combine(root,"logs","Player.log");
Directory.CreateDirectory(Path.GetDirectoryName(log)!);
File.WriteAllText(log,"Stand-in started\n");
StreamWriter? keep=null;
{   // Surface RWH_DEBUG transport diagnostics in the stand-in's Player.log.
    // One shared append handle: the supervisor holds this file for the game's
    // redirected stdout, so later writes must go through the open writer instead
    // of fresh opens that fail on Windows file sharing.
    keep=new StreamWriter(File.Open(log,FileMode.Append,FileAccess.Write,FileShare.Read)){AutoFlush=true};
    Console.SetOut(keep); Console.SetError(keep);
    Rwh.Protocol.Log.Sink=keep.WriteLine;
    AppDomain.CurrentDomain.UnhandledException+=(_,e)=>keep.WriteLine("Unhandled: "+e.ExceptionObject);
}
File.WriteAllText(Path.Combine(root,"args.json"),JsonSerializer.Serialize(new {args,pid=Environment.ProcessId,
    cwd=Environment.CurrentDirectory,temp=Path.GetTempPath(),env=Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
        .Select(e=>(string)e.Key).OrderBy(k=>k,StringComparer.Ordinal).ToArray()}));
void Probe()
{
    bool readable=false,writable=false;
    if(Option("control") is {} control)
    {
        try{File.ReadAllText(control);readable=true;}catch(IOException){}catch(UnauthorizedAccessException){}
        try{File.AppendAllText(control,"changed");writable=true;}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    string? Attempt(Action action){try{action();return null;}catch(Exception e){return e.GetType().Name;}}
    string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    File.WriteAllText(Path.Combine(root,"access.json"),JsonSerializer.Serialize(new {
        pid=Environment.ProcessId,cwd=Environment.CurrentDirectory,temp=Path.GetTempPath(),
        control=Option("control") is {} c?new {path=c,readable,writable}:null,
        projectExists=Option("project") is {} p&&Directory.Exists(p),
        stateReadable=Option("project") is {} p2&&File.Exists(Path.Combine(p2,".rwh","state","run.json")),
        previousExists=Option("previous") is {} q&&Directory.Exists(q),
        latest=File.Exists(".rwh/runs/latest/args.json"),
        latestIsOwn=string.Equals(Path.GetFullPath(".rwh/runs/latest"),Path.GetFullPath(root),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal),
        secret=Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64"),
        marker=Environment.GetEnvironmentVariable("RWH_TEST_MARKER"),
        home,homeIsolated=!File.Exists(Path.Combine(home,"..",".rwh","state","run.json")),
        tempWrite=Attempt(()=>File.WriteAllText(Path.Combine(Path.GetTempPath(),"stand-in"),"ok")),
        gameWrite=Attempt(()=>File.WriteAllText("stand-in.txt","ok")),
        modsWrite=Attempt(()=>File.WriteAllText("Mods/stand-in.txt","ok")),
        artifactsWrite=Attempt(()=>File.WriteAllText("artifact.txt","ok")),
        childWrite=Attempt(()=>{
            var start=new ProcessStartInfo(OperatingSystem.IsWindows()?"cmd.exe":"/bin/sh"){UseShellExecute=false};
            start.ArgumentList.Add(OperatingSystem.IsWindows()?"/c":"-c");
            string target=Path.Combine(Path.GetTempPath(),"child");
            // .NET escapes embedded quotes as \" on the Windows command line and cmd does not
            // unescape them, so an inner-quoted path becomes a path ending in a backslash.
            // %TEMP% has no spaces in the AppContainer profile, so no quotes are needed.
            start.ArgumentList.Add(OperatingSystem.IsWindows()?$"echo ok> %TEMP%\\child":$"echo ok > '{target}'");
            using var child=Process.Start(start)!;child.WaitForExit();
            if(!File.Exists(target))throw new FileNotFoundException(target);
        })}));
}
Probe();
if(args.Contains("early"))return Value("exit");
var mods=XDocument.Load("../AppData/Config/ModsConfig.xml").Root!.Element("activeMods")!
    .Elements().Select(x=>x.Value).ToArray();
if(args.Contains("mismatch"))Array.Reverse(mods);
int delay=Value("delay");
var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
if(delay>0)_=Task.Delay(delay).ContinueWith(_=>ready.TrySetResult());else ready.TrySetResult();
var exit=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int exchanges=0;
var serve=Wire.Serve(Get("CHANNEL"),long.Parse(Get("RUN")),Get("TOKEN"),async(wire,message)=>
{
    switch((string?)message["type"])
    {
        case "readiness":
            await wire.Send("done",new {initialized=true,adapted=true,
                orderedMods=ready.Task.IsCompleted?mods:null,capabilities=new{headless=true,rendering=false}});
            break;
        case "probe":
            if(args.Contains("badprobe"))
            {
                // Regression: a deliberately incomplete error frame is invalid IPC and must
                // be rejected by the client without crashing the supervisor or the status.
                await wire.Send("error",new {code="PROBE_FAILED"});
                break;
            }
            // A "game thread" that answers within the client's probe deadline; `unresponsive` delays past it.
            var ping=Task.Run(async()=>{if(args.Contains("unresponsive"))await Task.Delay(1500);});
            await Task.WhenAny(ping,Task.Delay(500));
            await wire.Send("done",new {responsive=ping.IsCompletedSuccessfully,execState=ping.IsCompletedSuccessfully?"idle":null});
            break;
        case "exec" when args.Contains("frames"):
            // Transport fixture only. Never interpret or execute the supplied code.
            await wire.Send("accepted",new {remainingMs=15000});
            if(Interlocked.Increment(ref exchanges)==1)
            {
                for(int i=0;i<64;i++) await wire.Send(i%2==0?"stdout":"stderr",new {text=$"рядок {i}\n"});
                await wire.Send("done");
            }
            else
            {
                File.WriteAllText(Path.Combine(root,"connected"),"");
                try { await wire.Read(); }
                catch(EndOfStreamException) { File.WriteAllText(Path.Combine(root,"disconnected"),""); }
            }
            break;
        case "shutdown":
            if(!args.Contains("ignore")){await wire.Send("done");exit.TrySetResult();}
            break;
        default:
            // The stand-in has no RWH Runtime: it cannot run scripts. Script execution is
            // verified on the real game (exec/*, game/runtime).
            await wire.Send("error",new {code="RUNTIME_UNAVAILABLE",message="The stand-in process has no RWH Runtime."});
            break;
    }
},s=>keep?.WriteLine(s),default);
if(Value("selfexit") is {} ms&&ms>0)_=Task.Run(async()=>{await ready.Task;await Task.Delay(ms);exit.TrySetResult();});
exit.Task.Wait();
keep?.WriteLine("Stand-in stopped\n");
return Value("exit");
