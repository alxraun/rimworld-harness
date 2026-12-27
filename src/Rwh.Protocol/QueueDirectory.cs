// parents: @.frostline/graph/m-transport.xml
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rwh.Protocol;

// All names below the pinned directory are single components. No path-based
// check followed by a second open of the checked path.
internal sealed class QueueDirectory : IDisposable
{
    readonly string path;
    readonly List<SafeFileHandle> pins=[];
    readonly bool mac=OperatingSystem.IsMacOS();
    int Dir=>(int)pins[^1].DangerousGetHandle();
    const int Missing=2, SharingViolation=32, AccessDenied=5;
    enum Mode { Append, Read, Create, Lease, Probe, Gate }

    public QueueDirectory(string path) : this(path, tracePins: true) { }

    // The log sink uses the same safe opens. Reporting its own pins would re-enter it.
    public static QueueDirectory ForLog(string path) => new(path, tracePins: false);

    QueueDirectory(string path, bool tracePins)
    {
        string full=Path.GetFullPath(path);
        local=Path.GetFileName(full)=="host"?hostGate:gameGate;
        string root=Path.GetPathRoot(full)!;
        // The project root is trusted. Resolve aliases above it, then refuse
        // links at every component starting with .rwh.
        string project=Environment.CurrentDirectory;
        bool relative=!OperatingSystem.IsWindows() && full.StartsWith(Path.Combine(project,".rwh")+"/",StringComparison.Ordinal);
        if(relative) root=project.TrimEnd('/')+"/";
        string current=root;
        try
        {
            foreach(string part in full[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
            {
                current=Path.Combine(current,part);
                if(OperatingSystem.IsWindows())
                {
                    // Deny deletion/rename of all parents while this queue is open.
                    // A confined process may be refused attribute access to ancestors it
                    // has no rights over; those parents are out of its reach anyway, so
                    // skip the pin and keep protecting everything below the refusal.
                    try { pins.Add(WindowsOpen(current,Mode.Read,true)!); }
                    catch(Denied e) { if(tracePins) Log.Debug("queue.pin.skipped",("path",current),("error",e.Message)); }
                }
                else
                {
                    int fd=openat(pins.Count==0?(mac?-2:-100):Dir,pins.Count==0 && !relative?current:part,
                        Flags|(mac?0x100000:0x10000),0); // O_DIRECTORY
                    if(fd<0) throw Error(Marshal.GetLastPInvokeError());
                    pins.Add(new SafeFileHandle(fd,true));
                }
            }
            if(pins.Count==0) throw new IOException("Invalid IPC directory");
            this.path=OperatingSystem.IsLinux()?"/proc/self/fd/"+Dir:current;
        }
        catch(Exception e)
        {
            Dispose();
            if(tracePins) Log.Error("queue.pin.failed",e,("path",full),("parts",pins.Count));
            throw;
        }
        if(tracePins) Log.Debug("queue.pinned",("path",this.path));
    }

    public void Dispose()
    {
        for(int i=pins.Count-1;i>=0;i--) pins[i].Dispose();
    }

    static IOException Error(int code)=>new("IPC: "+new Win32Exception(code).Message);
    sealed class Denied(string message):IOException(message);
    static void Check(string name)
    {
        if(name.Length==0 || name is "." or ".." || name.IndexOfAny(['/', '\\', ':','\0'])>=0)
            throw new IOException("Invalid IPC name");
    }

    int Flags=>mac?0x1000104:0xA0800; // CLOEXEC | NOFOLLOW | NONBLOCK
    [DllImport("libc",SetLastError=true)] static extern int openat(int dir,string path,int flags,int mode);
    [DllImport("libc",SetLastError=true)] static extern int unlinkat(int dir,string name,int flags);
    [DllImport("libc",SetLastError=true)] static extern int renameat2(int src,string from,int dst,string to,uint flags);
    [DllImport("libc",SetLastError=true)] static extern int renameatx_np(int src,string from,int dst,string to,uint flags);
    [DllImport("libc",SetLastError=true)] static extern int lockf(SafeFileHandle file,int function,long length);
    [DllImport("libc",SetLastError=true)] static extern int fstat(SafeFileHandle file,out Stat stat);
    [DllImport("libc",EntryPoint="fstat$INODE64",SetLastError=true)]
    static extern int DarwinStat(SafeFileHandle file,out Stat stat);

    [DllImport("libc",SetLastError=true)]
    static extern int fstatat(int dir,string name,out Stat stat,int flags);
    [DllImport("libc",EntryPoint="fstatat$INODE64",SetLastError=true)]
    static extern int DarwinStatAt(int dir,string name,out Stat stat,int flags);

    [StructLayout(LayoutKind.Explicit,Size=256)]
    struct Stat
    {
        [FieldOffset(4)] public ushort DarwinMode;
        [FieldOffset(6)] public ushort DarwinLinks;
        [FieldOffset(16)] public ulong LinuxLinks;
        [FieldOffset(24)] public uint LinuxMode;
    }

    SafeFileHandle? UnixOpen(string name,Mode mode)
    {
        int create=mac?0x200:0x40, exclusive=mac?0x800:0x80;
        int flags=mode switch
        {
            Mode.Lease or Mode.Create=>create|exclusive|1,
            Mode.Append=>mac?0x9:0x401, // WRONLY | APPEND
            Mode.Gate=>create|2,
            _=>0
        };
        int fd=openat(Dir,name,Flags|flags,0x180); // 0600
        if(fd<0)
        {
            int code=Marshal.GetLastPInvokeError();
            if(code==Missing && mode==Mode.Probe) throw new FileNotFoundException();
            throw Error(code);
        }
        var handle=new SafeFileHandle(fd,true);
        try
        {
            int rc=mac && RuntimeInformation.ProcessArchitecture==Architecture.X64
                ? DarwinStat(handle,out var stat) : fstat(handle,out stat);
            if(rc!=0) throw Error(Marshal.GetLastPInvokeError());
            if(((mac?stat.DarwinMode:stat.LinuxMode)&0xf000)!=0x8000 ||
               (mac?stat.DarwinLinks:stat.LinuxLinks)!=1)
                throw new IOException("Expected a private regular IPC file");
            if(mode is Mode.Lease or Mode.Gate or Mode.Probe)
            {
                // POSIX record locks are process-owned. Only probe the other process.
                if(lockf(handle,mode==Mode.Probe?3:2,1)!=0)
                {
                    int code=Marshal.GetLastPInvokeError();
                    if((code is 11 or 13 or 35) && mode!=Mode.Lease)
                    {
                        handle.Dispose();
                        return null;
                    }
                    throw Error(code);
                }
            }
            return handle;
        }
        catch { handle.Dispose();throw; }
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,nint security,FileMode mode,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Info info);
    [StructLayout(LayoutKind.Explicit,Size=52)]
    struct Info
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(40)] public uint Links;
    }

    static SafeFileHandle? WindowsOpen(string path,Mode mode,bool directory=false)
    {
        var fileMode=mode switch
        {
            Mode.Create or Mode.Lease=>FileMode.CreateNew,
            Mode.Gate=>FileMode.OpenOrCreate,
            _=>FileMode.Open
        };
        uint access=directory?0x80u:mode==Mode.Append?0x84u:mode is Mode.Read or Mode.Probe?0x80000000u:0x40000000u;
        var share=directory?FileShare.ReadWrite:mode is Mode.Lease or Mode.Gate?FileShare.Delete:
            FileShare.ReadWrite|FileShare.Delete;
        var handle=CreateFileW(path,access,share,0,fileMode,0x00200000u|(directory?0x02000000u:0),0);
        if(handle.IsInvalid)
        {
            int code=Marshal.GetLastPInvokeError();
            handle.Dispose();
            if(code==SharingViolation && mode is Mode.Gate or Mode.Probe) return null;
            if(code==Missing && mode==Mode.Probe) throw new FileNotFoundException();
            if(code==AccessDenied) throw new Denied("IPC: Access is denied.");
            throw Error(code);
        }
        try
        {
            if(!GetFileInformationByHandle(handle,out var info)) throw Error(Marshal.GetLastPInvokeError());
            if(info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
               info.Attributes.HasFlag(FileAttributes.Directory)!=directory || !directory && info.Links!=1)
                throw new IOException("Unsafe IPC file");
            return handle;
        }
        catch { handle.Dispose();throw; }
    }

    SafeFileHandle? Open(string name,Mode mode)
    {
        Check(name);
        return OperatingSystem.IsWindows()?WindowsOpen(Path.Combine(path,name),mode):UnixOpen(name,mode);
    }

    public FileStream Append(string name)=>new(Open(name,Mode.Append)!,FileAccess.Write);
    public FileStream Read(string name)=>new(Open(name,Mode.Read)!,FileAccess.Read);
    public FileStream Create(string name)=>new(Open(name,Mode.Create)!,FileAccess.Write);
    public SafeFileHandle Lease(string name)=>Open(name,Mode.Lease)!;
    public bool Alive(string name)
    {
        try
        {
            using var probe=Open(name,Mode.Probe);
            return probe==null; // only contention returns null
        }
        catch(FileNotFoundException) { return false; }
    }

    public bool Exists(string name)
    {
        Check(name);
        if(OperatingSystem.IsWindows()) return File.Exists(Path.Combine(path,name));
        // Poll only. Read validates the actual opened handle.
        int rc=mac && RuntimeInformation.ProcessArchitecture==Architecture.X64
            ? DarwinStatAt(Dir,name,out _,0x20) : fstatat(Dir,name,out _,mac?0x20:0x100); // AT_SYMLINK_NOFOLLOW
        if(rc==0) return true;
        int code=Marshal.GetLastPInvokeError();
        if(code==Missing) return false;
        throw Error(code);
    }

    public void Delete(string name)
    {
        Check(name);
        if(!OperatingSystem.IsWindows()) { unlinkat(Dir,name,0);return; }
        try { File.Delete(Path.Combine(path,name)); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }

    public void Move(string from,string to)
    {
        Check(from);
        Check(to);
        if(OperatingSystem.IsWindows())
        {
            File.Move(Path.Combine(path,from),Path.Combine(path,to));
            Log.Debug("queue.moved",("from",from),("to",to));
        }
        // RENAME_EXCL on Darwin, RENAME_NOREPLACE on Linux.
                else if((mac?renameatx_np(Dir,from,Dir,to,4):renameat2(Dir,from,Dir,to,1))!=0) throw Error(Marshal.GetLastPInvokeError());
                Log.Debug("queue.moved",("from",from),("to",to));
    }

    public IEnumerable<FileInfo> Entries()=>new DirectoryInfo(path).EnumerateFiles();

    // All producers use the same gate for the size check, write and publish.
    // Serialize local contenders too, since POSIX locks are shared by a process.
    static readonly object hostGate=new(), gameGate=new();
    readonly object local;
    const int MaxFiles=512;
    const long MaxBytes=64L*1024*1024;

    public void Reserve(long bytes,Action publish)
    {
        long until=Environment.TickCount64+2000;
        do
        {
            lock(local)
            {
                using var gate=Open(".quota",Mode.Gate);
                if(gate!=null)
                {
                    int files=0;
                    long remaining=MaxBytes-bytes;
                    foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        if(++files>=MaxFiles) throw new IOException("IPC queue file limit reached");
                        try
                        {
                            if(entry is FileInfo file && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                               (remaining-=file.Length)<0) throw new IOException("IPC queue byte limit reached");
                        }
                        catch(FileNotFoundException) { } // a reader consumed a frame
                    }
                    publish();
                    return;
                }
            }
            Thread.Sleep(2);
        } while(Environment.TickCount64<until);
        throw new IOException("IPC queue busy");
    }

    // Only the server sweeps. Ignore live exchanges even when no messages
    // have been sent for a long time. Never recurse or remove unrelated files.
    public void Sweep(ISet<string> active)
    {
        lock(local)
        {
            using var gate=Open(".quota",Mode.Gate);
            if(gate==null) return;
            var dead=new HashSet<string>();
            foreach(var entry in Entries())
            {
                string name=entry.Name;
                if(name.Length<35 || name[32]!='.' || !Guid.TryParseExact(name.AsSpan(0,32),"N",out _)) continue;
                string id=name[..32];
                if(active.Contains(id)) continue;
                string suffix=name[33..];
                if(suffix.EndsWith(".new",StringComparison.Ordinal)) suffix=suffix[..^4];
                if(suffix is not ("pending" or "claimed" or "c.lock" or "s.lock") &&
                   !(suffix.Length>1 && suffix[0] is 'c' or 's' && suffix[1..].All(char.IsAsciiDigit))) continue;
                if(!dead.Contains(id))
                {
                    try { if(Alive(id+".c.lock")) continue; }
                    catch(IOException) { continue; }
                    dead.Add(id);
                }
                Delete(name);
            }
        }
    }
}
