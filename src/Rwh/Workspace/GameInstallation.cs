// parents: @.frostline/graph/m-game-installation.xml
using System.Text.RegularExpressions;
using static Rwh.Workspace;
using static Rwh.SafePath;

namespace Rwh;

static class GameInstallation
{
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
        CheckPath(exe);
        CheckPath(about);
        CheckPath(versionFile);
        if(!File.Exists(exe)||!File.Exists(about)||!File.Exists(versionFile)||
           !(OperatingSystem.IsMacOS()?Directory.EnumerateFiles(path,"Assembly-CSharp.dll",SearchOption.AllDirectories).Any():File.Exists(path+"/Assembly-CSharp.dll")) ||
           (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(exe)&(UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0))
            throw new Failure("GAME_NOT_FOUND","Incomplete RimWorld installation in "+path);
        string version=Regex.Match(SafeFile.ReadText(versionFile),@"\d+\.\d+(?:\.\d+)*").Value;
        if(!Version.TryParse(version,out var v)||v<new Version(1,7)||expected!=null && version!=expected && !version.StartsWith(expected+".",StringComparison.Ordinal))
            throw new Failure("GAME_VERSION_MISMATCH",$"Found {version}, require {expected??"1.7+"}.");
        return version;
    }

    public static void Copy(string src,string dest,bool root,Action<string> log,CancellationToken ct)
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
            using(var input=SafeFile.Source(item.Attributes.HasFlag(FileAttributes.ReparsePoint) ? item.ResolveLinkTarget(true)!.FullName : item.FullName))
            using(var output=File.Create(target))
                input.CopyTo(output,1<<20);
            if(!OperatingSystem.IsWindows()) File.SetUnixFileMode(target,File.GetUnixFileMode(item.FullName));
            File.SetLastWriteTimeUtc(target,item.LastWriteTimeUtc);
        }
    }
}
