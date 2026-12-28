// parents: @.frostline/graph/m-project.xml, @.frostline/graph/m-game-installation.xml
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Rwh.Mods;
using static Rwh.AtomicFile;
using static Rwh.GameInstallation;
using static Rwh.SafePath;

namespace Rwh;

static class Workspace
{
    public const string State=".rwh/state", Install=".rwh/game/RimWorld", Data=".rwh/game/AppData";
    const string Stage=".rwh/game/Incoming", Old=".rwh/game/Previous", Journal=State+"/install.json", Choice=State+"/source.json";
    // download_depot writes state_*.patch beside its destination. Keep those
    // files inside Incoming so recovery discards them even after interruption.
    record Source(string Kind,string? Path)
    {
        public string StagingPath() => Path == null ? Stage+"/depots" : Stage;
    }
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
            // Without both dimensions PrefsData.Apply falls back to native resolution.
            new XElement("screenWidth", 1280), new XElement("screenHeight", 720),
            new XElement("windowedSizeLogical", true), new XElement("fullscreen", false));
        string temp = path+".tmp";
        SafePath.Remove(temp);
        using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) root.Save(file);
        File.Move(temp,path,true);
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

    public static void Recover()
    {
        CheckPath(".rwh/game");
        foreach(string name in new[]{"Incoming","Previous"})
            if(SafePath.HasLink(".rwh/game/"+name)) throw new Failure("SOURCE_UNAVAILABLE","Refusing a linked staging directory: .rwh/game/"+name);
        if(Read<Swap>(Journal) is {} swap)
        {
            if(swap.Committed)
            {
                Write(Choice,swap.Source);
                Remove(Old);
            }
            else if(Directory.Exists(Old))
            {
                if(!Directory.Exists(Content(Old)+"/Mods"))
                {
                    string staged=swap.Source.StagingPath();
                    CheckPath(staged);
                    // Older SteamCMD installations staged Mods directly under Incoming.
                    var from=Content(Directory.Exists(staged)?staged:Install)+"/Mods";
                    if(staged!=Stage && !Directory.Exists(from)) from=Content(Stage)+"/Mods";
                    if(Directory.Exists(from)) Directory.Move(from,Content(Old)+"/Mods");
                }
                Remove(Install);
                Directory.Move(Old,Install);
            }
            else if(!swap.HadGame) Remove(Install);
            File.Delete(Journal);
        }
        Remove(Stage);
        ModStorage.Recover();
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

    public static async Task<object> Init(Options o,CancellationToken ct)
    {
        bool create=!File.Exists("rwh.yaml");
        string yaml=create ? "mods: {}\nprofiles:\n  default: []\n" : File.ReadAllText(o.Config??"rwh.yaml");
        Manifest m=Configuration.Parse(yaml);
        Source src=Choose(o);
        string staged=src.StagingPath();
        if(src.Path!=null)
        {
            string full=Path.GetFullPath(src.Path),stand=Path.GetFullPath(".rwh");
            if(!Directory.Exists(src.Path)) throw new Failure("GAME_NOT_FOUND","Unavailable game source: "+src.Path);
            if(full==stand||full.StartsWith(stand+Path.DirectorySeparatorChar)||stand.StartsWith(full+Path.DirectorySeparatorChar))
                throw new Failure("SOURCE_UNAVAILABLE","Game source overlaps the stand: "+src.Path);
        }
        ModManager.Validate(m,null,o.SteamPath);
        CheckPath(Content(Install)+"/Mods");CheckPath(Data+"/Temp");CheckPath(".agents/skills/rwh/references");
        List<string> changed=[];
        string version;
        try
        {
            using(o.Step(src.Path!=null?"Copying game from "+src.Path:"Downloading game with SteamCMD"))
            {
                if(src.Path!=null) Copy(src.Path,staged,true,o.Progress,ct);
                else
                {
                    await ModManager.InstallGame(Path.GetFullPath(staged),m.Game.Branch,o.SteamPath,o.SteamUser,o.Progress,ct);
                    // SteamCMD may place subscribed Workshop items inside its installation directory.
                    CheckPath(staged);
                    Remove(Path.Combine(staged,"steamapps"));
                }
                version=Verify(staged,m.Game.Version);
            }
            bool had=Directory.Exists(Install);
            if(!had||!SameVersionFile(staged)||Read<Source>(Choice)!=src)
                changed.Add("game");
            using(o.Step("Preparing dependencies"))
                await ModManager.Prepare(m,o.SteamPath,o.SteamUser,o.Progress,ct);
            Remove(Content(staged)+"/Mods");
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
            if(Directory.Exists(Content(Old)+"/Mods")) Directory.Move(Content(Old)+"/Mods",Content(staged)+"/Mods");
            else Directory.CreateDirectory(Content(staged)+"/Mods");
            Directory.Move(staged,Install);
            Write(Journal,swap with {Committed=true});
            var result=new Dictionary<string,object>{{"source",src.Kind},{"version",version},{"game",Install+"/"},{"mods",Content(Install)+"/Mods/"},{"dependencies",".rwh/mods/"},{"skill",".agents/skills/rwh/SKILL.md"},{"changed",changed}};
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

    static bool SameVersionFile(string staged)
    {
        string previous=Content(Install)+"/Version.txt";
        if (!File.Exists(previous) || HasLink(previous)) return false;
        try { return SafeFile.ReadText(previous)==SafeFile.ReadText(Content(staged)+"/Version.txt"); }
        catch (Failure) { return false; } // init restores a damaged copy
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
