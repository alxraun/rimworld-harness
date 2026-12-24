// parents: @.frostline/graph/m-windows-sandbox.xml, @.frostline/graph/m-run-history.xml
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rwh.Sandbox;

internal static unsafe partial class Windows
{
    // Directory junctions, unlike directory symlinks, work without Developer Mode.
    public static void Junction(string link, string target)
    {
        target = Path.GetFullPath(target);
        if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\"))
            throw new IOException("A Windows junction requires a local target.");
        var directory = new DirectoryInfo(link);
        if (directory.LinkTarget != null) directory.Delete();
        else if (directory.Exists || File.Exists(link))
            throw new IOException($"Refusing to replace a regular path: {link}");

        string substitute = @"\??\" + target;
        byte[] names = Encoding.Unicode.GetBytes(substitute + '\0' + target + '\0');
        // REPARSE_DATA_BUFFER for IO_REPARSE_TAG_MOUNT_POINT, offsets in bytes.
        var data = new byte[names.Length + 16];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xA0000003);
        void Set(int offset, int value) =>
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), checked((ushort)value));
        Set(4, data.Length - 8);
        Set(10, substitute.Length * 2);
        Set(12, (substitute.Length + 1) * 2);
        Set(14, target.Length * 2);
        names.CopyTo(data, 16);
        directory.Create();
        try
        {
            using var handle = CreateFileW(directory.FullName, 0x40000000, 0, 0, 3, 0x02200000, 0);
            CheckWin32(!handle.IsInvalid);
            CheckWin32(DeviceIoControl(handle, 0x900A4, data, data.Length, 0, 0, out _, 0));
        }
        catch { directory.Delete(); throw; }
    }

    // A game can leave links in writable directories. Never follow those links
    // while preparing the next session from the host.
    static string Folder(string root, params string[] parts)
    {
        foreach (var component in parts)
        {
            root = Path.Combine(root, component);
            var info = new DirectoryInfo(root);
            if (info.LinkTarget != null) throw new IOException($"Unexpected directory link: {root}");
            info.Create();
        }
        return root;
    }

    [DllImport(Kernel, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint attributes,
        uint creation, uint flags, nint template);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] data, int length,
        nint output, int capacity, out int written, nint overlapped);
}
