// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-game-installation.xml, @.frostline/graph/m-local-source.xml
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Rwh;

// Sources have already been resolved by their caller. Live logs have a game-writable
// parent, so open each component relative to a pinned directory, including on recovery.
static class SafeFile
{
    public static FileStream Source(string path)
    {
        if (OperatingSystem.IsWindows()) return File.OpenRead(path);
        try { return UnixFile(path, false, null); }
        catch (IOException e) { throw new Failure("SOURCE_UNAVAILABLE", $"{path}: {e.Message}"); }
    }

    public static string ReadText(string path)
    {
        using var reader = new StreamReader(Source(path));
        return reader.ReadToEnd();
    }

    public static FileStream Log(string directory, bool write)
    {
        string name = write ? "rwh.log" : "Player.log";
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, directory);
        var parts = relative.Split(Path.DirectorySeparatorChar);
        if (parts.Length != 4 || parts[0] != ".rwh" || parts[1] != "runs" ||
            !parts[2].All(char.IsAsciiDigit) || parts[3] != "logs")
            throw new IOException("Invalid Run log directory");
        if (OperatingSystem.IsWindows()) return WindowsLog(parts, name, write);
        return UnixFile(name, write, parts);
    }

    // Linux glibc x64 and Darwin (64-bit inodes). Only read st_mode and st_nlink.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Stat
    {
        [FieldOffset(4)] public ushort DarwinMode;
        [FieldOffset(6)] public ushort DarwinLinks;
        [FieldOffset(16)] public ulong LinuxLinks;
        [FieldOffset(24)] public uint LinuxMode;
    }

    [DllImport("libc", SetLastError=true)] static extern int openat(int dir, string name, int flags);
    [DllImport("libc", SetLastError=true)] static extern int fstat(SafeFileHandle file, out Stat stat);
    [DllImport("libc", EntryPoint="fstat$INODE64", SetLastError=true)]
    static extern int DarwinStat(SafeFileHandle file, out Stat stat);

    public static bool IsSingleLink(SafeFileHandle file)
    {
        bool mac=OperatingSystem.IsMacOS();
        int rc=mac && RuntimeInformation.ProcessArchitecture==Architecture.X64
            ? DarwinStat(file,out var stat) : fstat(file,out stat);
        if(rc!=0) throw Error();
        return (mac ? stat.DarwinLinks : stat.LinuxLinks)==1;
    }

    static IOException Error() => new(new Win32Exception(Marshal.GetLastPInvokeError()).Message);

    static FileStream UnixFile(string name, bool write, string[]? directories)
    {
        bool mac = OperatingSystem.IsMacOS();
        int cwd = mac ? -2 : -100;
        int directory = mac ? 0x100000 : 0x10000;
        int flags = mac ? 0x1000104 : 0xA0800; // CLOEXEC | NOFOLLOW | NONBLOCK
        int append = mac ? 0x9 : 0x401; // WRONLY | APPEND
        SafeFileHandle? parent = null;
        SafeFileHandle Open(string component, int options)
        {
            int fd = openat(parent == null ? cwd : (int)parent.DangerousGetHandle(), component, flags | options);
            if (fd < 0) throw Error();
            return new SafeFileHandle(fd, true);
        }

        try
        {
            if (directories != null)
                foreach (string part in directories)
                {
                    var next = Open(part, directory);
                    parent?.Dispose();
                    parent = next;
                }
            var file = Open(name, write ? append : 0);
            try
            {
                Stat stat;
                int rc = mac && RuntimeInformation.ProcessArchitecture == Architecture.X64
                    ? DarwinStat(file, out stat) : fstat(file, out stat);
                if (rc != 0) throw Error();
                if (((mac ? stat.DarwinMode : stat.LinuxMode) & 0xF000) != 0x8000 ||
                    (write && (mac ? stat.DarwinLinks : stat.LinuxLinks) != 1))
                    throw new IOException("Expected a regular file");
                var stream = new FileStream(file, write ? FileAccess.Write : FileAccess.Read);
                if (write) stream.Seek(0, SeekOrigin.End);
                return stream;
            }
            catch { file.Dispose(); throw; }
        }
        finally { parent?.Dispose(); }
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoByHandle info);

    [StructLayout(LayoutKind.Explicit, Size=52)]
    struct FileInfoByHandle
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(40)] public uint Links;
    }

    [SupportedOSPlatform("windows")]
    static FileStream WindowsLog(string[] parts, string name, bool write)
    {
        // No delete sharing on directories until the file is open. Never open a reparse target.
        FileStream Walk(string path, int index)
        {
            bool directory = index < parts.Length;
            path = Path.Combine(path, directory ? parts[index] : name);
            var handle = CreateFileW(path, directory ? 0x80u : write ? 0x40000000u : 0x80000000u,
                directory ? FileShare.ReadWrite : FileShare.ReadWrite | FileShare.Delete,
                0, FileMode.Open, 0x00200000u | (directory ? 0x02000000u : 0), 0);
            if (handle.IsInvalid)
            {
                var error = Error();
                handle.Dispose();
                throw error;
            }
            try
            {
                if (!GetFileInformationByHandle(handle, out var info)) throw Error();
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    directory != info.Attributes.HasFlag(FileAttributes.Directory) ||
                    (!directory && write && info.Links != 1)) throw new IOException("Unsafe Run log path");
                if (directory)
                {
                    using (handle) return Walk(path, index + 1);
                }
                var stream = new FileStream(handle, write ? FileAccess.Write : FileAccess.Read);
                if (write) stream.Seek(0, SeekOrigin.End);
                return stream;
            }
            catch { handle.Dispose(); throw; }
        }
        return Walk(Environment.CurrentDirectory, 0);
    }
}
