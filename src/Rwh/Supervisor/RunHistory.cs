// parents: @.frostline/graph/m-run-history.xml
using Rwh.Mods;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

static class RunHistory
{
    public static void Publish(RunState s)
    {
        SafePath.CheckPath(s.Logs);
        SafePath.CheckPath(s.Folder+"/screenshots");
        Directory.CreateDirectory(s.Logs);
        // Create before exposing this Run to the game. Recovery only opens existing files.
        if (!s.Intent && !File.Exists(s.Logs+"/rwh.log"))
            File.Open(s.Logs+"/rwh.log",FileMode.CreateNew,FileAccess.Write).Dispose();
        Directory.CreateDirectory(s.Folder+"/screenshots");
        const string latest=".rwh/runs/latest";
        if(OperatingSystem.IsWindows()) Windows.Junction(latest,s.Folder);
        else
        {
            if(new DirectoryInfo(latest).LinkTarget!=null) Directory.Delete(latest);
            Directory.CreateSymbolicLink(latest,Path.GetFileName(s.Folder));
        }
        if(s.Manifest.Keep>0)
            foreach(var dir in Directory.GetDirectories(".rwh/runs"))
                if(long.TryParse(Path.GetFileName(dir),out long n) && n>0 && n<=s.Run-s.Manifest.Keep &&
                    Path.GetFileName(dir)==n.ToString("D4")) SafePath.Remove(dir);
    }
}
