// parents: @.frostline/graph/m-run-state.xml
using Rwh.Supervisor;
using static Rwh.Workspace;
using static Rwh.SafePath;

namespace Rwh;

static class StandLock
{
    const string LockPath=State+"/run.lock";

    public static FileStream? TryLock()
    {
        // A concurrent clean may remove empty parents before the open.
        try { return OpenLock(); }
        catch(DirectoryNotFoundException) { return OpenLock(); }
        catch(UnauthorizedAccessException) when(OperatingSystem.IsWindows())
        {
            // A concurrent clean may still hold a delete-pending handle.
            Rwh.Protocol.Log.Warning("standlock.retry");
            Thread.Sleep(10);
            return OpenLock();
        }
    }

    static FileStream? OpenLock()
    {
        CheckPath(LockPath);
        if (OperatingSystem.IsWindows()) Sandbox.Windows.ProtectState(State);
        else
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(State,owner);
            File.SetUnixFileMode(State,owner);
        }
        FileStream file;
        try
        {
            // Windows must allow the owner to unlink the open file during clean.
            file=File.Open(LockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,
                OperatingSystem.IsWindows()?FileShare.Delete:FileShare.None);
        }
        catch(IOException e) when((e.HResult&65535) is 11 or 32 or 35) { return null; }
        try
        {
            // On Unix clean could unlink the inode between open and lock acquisition.
            if(OperatingSystem.IsWindows() || SafeFile.IsSingleLink(file.SafeFileHandle)) return file;
            file.Dispose();
            return null;
        }
        catch { file.Dispose();throw; }
    }

    public static void Clean(FileStream file)
    {
        // Keep the lock until all recursive deletions and external cleanup are done.
        var comparison=OperatingSystem.IsLinux()?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase;
        foreach(string path in Directory.EnumerateFileSystemEntries(".rwh"))
            if(!Path.GetFileName(path).Equals("state",comparison)) Remove(path);
        foreach(string path in Directory.EnumerateFileSystemEntries(State))
            if(!Path.GetFileName(path).Equals("run.lock",comparison)) Remove(path);
        File.Delete(LockPath);
        file.Dispose();
        // A new owner may already be creating its stand. Never recurse again.
        foreach(string path in new[]{State,".rwh"})
        {
            try { Directory.Delete(path); }
            catch(DirectoryNotFoundException) { }
            catch(IOException) when(Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()) { break; }
        }
    }

    public static FileStream Acquire()
    {
        var file=TryLock()??throw Busy();
        try
        {
            if(RunStore.Load()?.Busy==true) throw Busy();
            Recover();
            return file;
        }
        catch { file.Dispose();throw; }
    }
    public static Failure Busy()=>new("STAND_BUSY","Stand is busy.");
}
