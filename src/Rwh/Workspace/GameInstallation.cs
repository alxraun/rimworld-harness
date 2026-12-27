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
            string mac=Path.Combine(Content(path),"Contents","MacOS");
            if(Directory.Exists(mac))
            {
                // RimWorld.dll and RimWorld.deps.json sit beside the entry point; never pick those.
                var files=Directory.GetFiles(mac,"RimWorld*");
                if(files.Length==0) throw new Failure("GAME_NOT_FOUND","Missing game bundle");
                return files.FirstOrDefault(f=>Path.GetFileName(f)=="RimWorld")
                    ??files.FirstOrDefault(f=>!Path.HasExtension(f)&&!OperatingSystem.IsWindows()&&(File.GetUnixFileMode(f)&UnixFileMode.UserExecute)!=0)
                    ??files[0];
            }
            // Experimental/stand-in layout: a flat directory like on Linux. The real Steam
            // installation always ships a .app bundle, so a missing flat fallback is an error.
            string flat=Path.GetFullPath(Path.Combine(path,exe));
            if(!File.Exists(flat)) throw new Failure("GAME_NOT_FOUND","Missing game bundle");
            return flat;
        }
        if(OperatingSystem.IsWindows()&&!File.Exists(Path.Combine(path,exe))) exe="RimWorld.exe";
        return Path.GetFullPath(Path.Combine(path,exe));
    }

    // Data, Mods and Version.txt sit at the installation root, except on macOS where they are the .app bundle
    // root (RimWorld.app since 1.7, RimWorldMac.app before); Contents holds only the executable and resources.
    // A flat directory and a missing one name no bundle.
    public static string Content(string path)
    {
        if(!OperatingSystem.IsMacOS()||!Directory.Exists(path)||File.Exists(Path.Combine(path,"Data/Core/About/About.xml")))
            return path;
        return Directory.GetDirectories(path,"*.app").FirstOrDefault()??path;
    }

    public static string Verify(string path,string? expected)
    {
        CheckPath(path);
        var exe=Executable(path);
        string content=Content(path);
        string about=Path.Combine(content,"Data/Core/About/About.xml"), versionFile=Path.Combine(content,"Version.txt");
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
        =>Copy(src,dest,root,root?Path.GetFullPath(Path.Combine(Content(src),"Mods")):null,log,ct);

    // The stand manages its own Mods; the original's Mods directory (the bundle's on macOS) is never copied.
    static void Copy(string src,string dest,bool root,string? excluded,Action<string> log,CancellationToken ct)
    {
        Directory.CreateDirectory(dest);
        // Enumerate with attributes resolved once per entry: per-file FileInfo, LinkTarget and
        // GetAttributes probes cost minutes on the 70k-file game tree, most of all on Windows.
        var entries=new DirectoryInfo(src).EnumerateFileSystemInfos().ToArray();
        foreach(var item in entries)
        {
            ct.ThrowIfCancellationRequested();
            string name=item.Name;
            if(root && name.Equals("steamapps",StringComparison.OrdinalIgnoreCase) && item is DirectoryInfo) continue;
            if(name.Equals("Mods",StringComparison.OrdinalIgnoreCase) &&
                (root || Path.GetFullPath(item.FullName)==excluded)) continue;
            if(Path.GetFullPath(item.FullName)==Path.GetFullPath(".rwh")) throw new Failure("SOURCE_UNAVAILABLE","Recursive game copy");
            string target=Path.Combine(dest,name);
            if(item is DirectoryInfo)
            {
                if(item.LinkTarget!=null || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new Failure("SOURCE_UNAVAILABLE","Linked directory "+item);
                Copy(item.FullName,target,false,excluded,log,ct);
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
