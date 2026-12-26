// parents: @.frostline/graph/m-run-state.xml
using System.Security.Cryptography;
using System.Text;
using Rwh.Supervisor;
using static Rwh.Workspace;
using static Rwh.SafePath;

namespace Rwh;

static class StandLock
{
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
        if (OperatingSystem.IsWindows()) Sandbox.Windows.ProtectState(State);
        else
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(State,owner);
            File.SetUnixFileMode(State,owner);
        }
        try { return File.Open(State+"/run.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException e) when((e.HResult&65535) is 11 or 32 or 35) { return null; }
    }

    public static FileStream Acquire() => Gate(()=>
    {
        var file=TryLock()??throw Busy();
        try
        {
            if(RunStore.Load()?.Busy==true) throw Busy();
            Recover();
            return file;
        }
        catch { file.Dispose();throw; }
    });
    public static Failure Busy()=>new("STAND_BUSY","Stand is busy.");
}
