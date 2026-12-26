// parents: @.frostline/graph/m-project.xml, @.frostline/graph/m-game-installation.xml, @.frostline/graph/m-run-state.xml
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Rwh.Mods;
using Rwh.Protocol;
using Rwh.Supervisor;
using static Rwh.Mods.LocalSource;

namespace Rwh;

static class Workspace
{
    public const string State=".rwh/state", Install=".rwh/game/RimWorld", Data=".rwh/game/AppData";
    const string Stage=".rwh/game/Incoming", Old=".rwh/game/Previous", Journal=State+"/install.json", Choice=State+"/source.json";
    record Source(string Kind,string? Path);
    record Swap(bool HadGame,Source Source,bool Committed);

    // The agent needs Dev Mode, background running and a windowed game in the isolated
    // copy. RimWorld creates Prefs.xml only after the first settings save, but reads it
    // when present; seeding happens only when init or reset recreates AppData, so the
    // user's later preference changes persist.
    public static void SeedPrefs()
    {
        string dir = Data+"/Config";
        CheckPath(dir);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "Prefs.xml");
        var root = new XElement("PrefsData",
            new XElement("devMode", true), new XElement("runInBackground", true),
            new XElement("fullscreen", false));
        string temp = path+".tmp";
        LocalSource.Remove(temp);
        using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) root.Save(file);
        File.Move(temp,path,true);
    }

    public static T? Read<T>(string path) where T:class    {
        if(!File.Exists(path)) return null;
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        try { return JsonSerializer.Deserialize<T>(f,Wire.Json)??throw new JsonException(); }
        catch(JsonException e){ throw new Failure("IO_ERROR",$"Invalid state {path}: {e.Message}"); }
    }

    public static void Write(string path,object value)
    {
        // A unique sibling per write: the owner loop and a request handler may save at once.
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
        using(var fs=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(fs,value,Wire.Json);
            fs.Flush(true);
        }
        File.Move(tmp,path,true);
    }

    public static void Locate(string command,string? config)
    {
        var cwd=new DirectoryInfo(Environment.CurrentDirectory);
        for(var dir=cwd;dir!=null;dir=dir.Parent)
        {
            if(File.Exists(Path.Combine(dir.FullName,"rwh.yaml"))||
               (command is "stop" or "status" && Directory.Exists(Path.Combine(dir.FullName,State))))
            {
                Environment.CurrentDirectory=dir.FullName;
                CheckPath(State);
                return;
            }
        }
        if(command!="init"||config!=null) throw new Failure("PROJECT_NOT_FOUND","No rwh.yaml found. Run rwh init.");
        CheckPath(State);
    }

    // The short gate also serializes entry against deletion of run.lock itself.
    public static T Gate<T>(Func<T> enter)
    {
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.CurrentDirectory.ToUpperInvariant())));
        using var gate=new Mutex(false,"rwh-"+key);
        try { if(!gate.WaitOne(3000)) throw new Failure("STAND_BUSY","Project operation in progress."); }
        catch(AbandonedMutexException) { }
        try {return enter();} finally {gate.ReleaseMutex();}
    }

    public static FileStream? TryLock()
    {
        CheckPath(State+"/run.lock");
        Directory.CreateDirectory(State);
        if(!OperatingSystem.IsWindows()) File.SetUnixFileMode(State,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        try { return File.Open(State+"/run.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException e) when((e.HResult&65535) is 11 or 32 or 35) { return null; }
    }

    public static FileStream Acquire() => Gate(()=>
    {
        var file=TryLock()??throw Busy();
        try
        {
            if(RunState.Load()?.Busy==true) throw Busy();
            Recover();
            return file;
        }
        catch { file.Dispose();throw; }
    });
    public static Failure Busy()=>new("STAND_BUSY","Stand is busy.");

    public static void Recover()
    {
        CheckPath(".rwh/game");
        foreach(string name in new[]{"Incoming","Previous"})
            if(LocalSource.HasLink(".rwh/game/"+name)) throw new Failure("SOURCE_UNAVAILABLE","Refusing a linked staging directory: .rwh/game/"+name);
        if(Read<Swap>(Journal) is {} swap)
        {
            if(swap.Committed)
            {
                Write(Choice,swap.Source);
                Remove(Old);
            }
            else if(Directory.Exists(Old))
            {
                if(!Directory.Exists(Old+"/Mods"))
                {
                    var from=(Directory.Exists(Stage)?Stage:Install)+"/Mods";
                    if(Directory.Exists(from)) Directory.Move(from,Old+"/Mods");
                }
                Remove(Install);
                Directory.Move(Old,Install);
            }
            else if(!swap.HadGame) Remove(Install);
            File.Delete(Journal);
        }
        Remove(Stage);
        ModManager.Recover();
    }

    static Source Choose(Options o)
    {
        if(o.GamePath!=null) return new("local",o.GamePath);
        if(o.Steam) return new("steamcmd",null);
        if(Read<Source>(Choice) is {} last) return last;
        if(Environment.GetEnvironmentVariable("RWH_GAME_PATH") is {} path)
            return new("local",Path.GetFullPath(path,o.Cwd));
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string steam=OperatingSystem.IsWindows()?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"):
            Path.Combine(home,OperatingSystem.IsMacOS()?"Library/Application Support/Steam":".local/share/Steam");
        var libraries=new List<string>{steam,Path.Combine(home,".steam/steam")};
        string vdf=Path.Combine(steam,"steamapps/libraryfolders.vdf");
        if(File.Exists(vdf))
            foreach(Match m in Regex.Matches(File.ReadAllText(vdf),"\"path\"\\s+\"([^\"]+)\""))
                libraries.Add(m.Groups[1].Value.Replace(@"\\",@"\"));
        return new("local",libraries.Select(x=>Path.Combine(x,"steamapps/common/RimWorld")).FirstOrDefault(Directory.Exists)
            ??throw new Failure("GAME_NOT_FOUND","Specify --game-path DIR or explicitly choose --source steamcmd."));
    }

    public static string Executable(string path=Install)
    {
        string exe=OperatingSystem.IsWindows()?"RimWorldWin64.exe":"RimWorld";
        if(OperatingSystem.IsMacOS())
        {
            if(Directory.GetDirectories(path,"*.app").FirstOrDefault() is { } bundle)
                return Directory.GetFiles(Path.Combine(bundle,"Contents/MacOS"),"RimWorld*").First();
            // Experimental/stand-in layout: a flat directory like on Linux. The real Steam
            // installation always ships a .app bundle, so a missing flat fallback is an error.
            string flat=Path.GetFullPath(Path.Combine(path,exe));
            if(!File.Exists(flat)) throw new Failure("GAME_NOT_FOUND","Missing game bundle");
            return flat;
        }
        if(OperatingSystem.IsWindows()&&!File.Exists(Path.Combine(path,exe))) exe="RimWorld.exe";
        return Path.GetFullPath(Path.Combine(path,exe));
    }

    // macOS keeps game content inside the .app bundle; flat (Linux-like) layouts keep it at the root.
    static string MacContent(string path,string rel)
    {
        string p=path;
        if(OperatingSystem.IsMacOS()&&Directory.GetDirectories(path,"*.app").FirstOrDefault() is { } bundle)
            p=Path.Combine(bundle,"Contents","Resources");
        return Path.Combine(p,rel);
    }

    public static string Verify(string path,string? expected)
    {
        CheckPath(path);
        var exe=Executable(path);
        string about=MacContent(path,"Data/Core/About/About.xml"), versionFile=MacContent(path,"Version.txt");
        if(!File.Exists(exe)||!File.Exists(about)||!File.Exists(versionFile)||
           !(OperatingSystem.IsMacOS()?Directory.EnumerateFiles(path,"Assembly-CSharp.dll",SearchOption.AllDirectories).Any():File.Exists(path+"/Assembly-CSharp.dll")) ||
           (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(exe)&(UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0))
            throw new Failure("GAME_NOT_FOUND","Incomplete RimWorld installation in "+path);
        string version=Regex.Match(File.ReadAllText(versionFile),@"\d+\.\d+(?:\.\d+)*").Value;
        if(!Version.TryParse(version,out var v)||v<new Version(1,7)||expected!=null && version!=expected && !version.StartsWith(expected+".",StringComparison.Ordinal))
            throw new Failure("GAME_VERSION_MISMATCH",$"Found {version}, require {expected??"1.7+"}.");
        return version;
    }

    static void Copy(string src,string dest,bool root,Action<string> log,CancellationToken ct)
    {
        Directory.CreateDirectory(dest);
        // Enumerate with attributes resolved once per entry: per-file FileInfo, LinkTarget and
        // GetAttributes probes cost minutes on the 70k-file game tree, most of all on Windows.
        var entries=new DirectoryInfo(src).EnumerateFileSystemInfos().ToArray();
        foreach(var item in entries)
        {
            ct.ThrowIfCancellationRequested();
            string name=item.Name;
            if(root && name.Equals("Mods",StringComparison.OrdinalIgnoreCase)) continue;
            if(Path.GetFullPath(item.FullName)==Path.GetFullPath(".rwh")) throw new Failure("SOURCE_UNAVAILABLE","Recursive game copy");
            string target=Path.Combine(dest,name);
            if(item is DirectoryInfo)
            {
                if(item.LinkTarget!=null || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new Failure("SOURCE_UNAVAILABLE","Linked directory "+item);
                Copy(item.FullName,target,false,log,ct);
                continue;
            }
            if(item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.ResolveLinkTarget(true)?.Exists!=true)
            {
                log($"Skipping dangling link {item.Name}");continue;
            }
            log(target);
            using(var input=File.OpenRead(item.FullName))
            using(var output=File.Create(target))
                input.CopyTo(output,1<<20);
            if(!OperatingSystem.IsWindows()) File.SetUnixFileMode(target,File.GetUnixFileMode(item.FullName));
            File.SetLastWriteTimeUtc(target,item.LastWriteTimeUtc);
        }
    }

    public static async Task<object> Init(Options o,CancellationToken ct)
    {
        bool create=!File.Exists("rwh.yaml");
        string yaml;
        if(create)
        {
            string? id=File.Exists("About/About.xml")?XDocument.Load("About/About.xml").Root?.Element("packageId")?.Value.Trim():null;
            yaml=id==null?"mods: {}\nprofiles:\n  default: []\n":$"mods:\n  {id}: {{path: .}}\nprofiles:\n  default: [{id}]\n";
        }
        else yaml=File.ReadAllText(o.Config??"rwh.yaml");
        Manifest m=Configuration.Parse(yaml);
        Source src=Choose(o);
        if(src.Path!=null)
        {
            string full=Path.GetFullPath(src.Path),stand=Path.GetFullPath(".rwh");
            if(!Directory.Exists(src.Path)) throw new Failure("GAME_NOT_FOUND","Unavailable game source: "+src.Path);
            if(full==stand||full.StartsWith(stand+Path.DirectorySeparatorChar)||stand.StartsWith(full+Path.DirectorySeparatorChar))
                throw new Failure("SOURCE_UNAVAILABLE","Game source overlaps the stand: "+src.Path);
        }
        ModManager.Validate(m,null,o.SteamPath);
        CheckPath(Install+"/Mods");CheckPath(Data+"/Temp");CheckPath(".agents/skills/rwh/references");
        List<string> changed=[];
        string version;
        try
        {
            using(o.Step(src.Path!=null?"Copying game from "+src.Path:"Downloading game with SteamCMD"))
            {
                if(src.Path!=null) Copy(src.Path,Stage,true,o.Progress,ct);
                else await ModManager.InstallGame(Path.GetFullPath(Stage),m.Game.Branch,o.SteamPath,o.SteamUser,o.Progress,ct);
                version=Verify(Stage,m.Game.Version);
            }
            bool had=Directory.Exists(Install);
            if(!had||!File.Exists(Install+"/Version.txt")||File.ReadAllText(Install+"/Version.txt")!=File.ReadAllText(Stage+"/Version.txt")||Read<Source>(Choice)!=src)
                changed.Add("game");
            using(o.Step("Preparing dependencies"))
                await ModManager.Prepare(m,o.SteamPath,o.SteamUser,o.Progress,ct);
            Remove(Stage+"/Mods");
            Directory.CreateDirectory(Data+"/Temp");
            SeedPrefs();
            if(create){ File.WriteAllText("rwh.yaml",yaml);changed.Add("rwh.yaml"); }
            var warnings=new List<string>();
            GitIgnore(changed,warnings);
            bool skill;
            using(o.Step("Installing Skill")) skill=Help.Install(o.Progress);
            if(skill) changed.Add("skill");
            var swap=new Swap(had,src,false);
            Write(Journal,swap);
            if(had) Directory.Move(Install,Old);
            if(Directory.Exists(Old+"/Mods")) Directory.Move(Old+"/Mods",Stage+"/Mods");
            else Directory.CreateDirectory(Stage+"/Mods");
            Directory.Move(Stage,Install);
            Write(Journal,swap with {Committed=true});
            var result=new Dictionary<string,object>{{"source",src.Kind},{"version",version},{"game",Install+"/"},{"mods",Install+"/Mods/"},{"dependencies",".rwh/mods/"},{"skill",".agents/skills/rwh/SKILL.md"},{"changed",changed}};
            if(warnings.Count>0) result["warnings"]=warnings;
            return result;
        }
        finally { Recover(); }
    }

    // s-workspace.storage: .rwh/ holds the full game copy, saves, logs and Run tokens and must
    // never reach Git history. Touch the user's .gitignore only inside a repository (a .git
    // entry, file for worktrees and submodules included, found upwards) and only when .rwh is
    // not ignored yet; warn when it is already tracked. RWH reads Git, never the index:
    // removing tracked files stays with the user.
    static void GitIgnore(List<string> changed,List<string> warnings)
    {
        bool repo=false;
        for(var dir=Environment.CurrentDirectory;dir!=null;dir=Path.GetDirectoryName(dir))
            if(Path.Exists(Path.Combine(dir,".git"))){repo=true;break;}
        if(!repo) return;
        bool ignored=false,tracked=false;
        try
        {
            ignored=Git("check-ignore","-q","--",".rwh").Code==0;
            tracked=Git("ls-files","--",".rwh").Stdout.Trim().Length>0;
        }
        catch { return; /* no git in PATH: consent cannot be checked, leave .gitignore alone */ }
        if(!ignored&&(!File.Exists(".gitignore")||!File.ReadLines(".gitignore").Any(l=>l.Trim() is ".rwh/" or "/.rwh/" or ".rwh" or "/.rwh")))
        {
            CheckPath(".gitignore");
            File.AppendAllText(".gitignore","\n.rwh/\n");
            changed.Add(".gitignore");
        }
        if(tracked) warnings.Add(".rwh/ is tracked by git. Remove it from the index: git rm -r --cached .rwh");
    }

    static (int Code,string Stdout) Git(params string[] args)
    {
        var start=new ProcessStartInfo("git"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in args) start.ArgumentList.Add(a);
        using var git=Process.Start(start)!;
        string output=git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return (git.ExitCode,output);
    }
}
