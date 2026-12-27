// parents: @.frostline/graph/m-windows-sandbox.xml, @.frostline/graph/m-hooks.xml
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Rwh.Sandbox;

[SupportedOSPlatform("windows")]
internal static unsafe partial class Windows
{
    // Every process is a member of its named job at creation, even if RWHS exits
    // before it can persist the PID. Do not use KILL_ON_JOB_CLOSE for the game.
    static readonly ConcurrentDictionary<string, SafeWaitHandle> Jobs = new();

    static string Job(string group) => @"Global\RWH." + group;

    public static (Process, StreamReader, StreamReader) Hook(ProcessStartInfo start, string group)
    {
        var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        try
        {
            var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            try
            {
                foreach(string secret in Mods.SteamCmd.Secrets) start.Environment.Remove(secret);
                var process = Spawn(start, group, 0, output.ClientSafePipeHandle.DangerousGetHandle(),
                    error.ClientSafePipeHandle.DangerousGetHandle());
                output.DisposeLocalCopyOfClientHandle();
                error.DisposeLocalCopyOfClientHandle();
                return (process, new(output), new(error));
            }
            catch { error.Dispose(); throw; }
        }
        catch { output.Dispose(); throw; }
    }

    static Process Spawn(ProcessStartInfo start, string group, nint sid, nint output = 0, nint error = 0)
    {
        var job = CreateJobObjectW(0, Job(group));
        var status = Marshal.GetLastPInvokeError();
        if (job.IsInvalid || status == 183 || !Jobs.TryAdd(group, job))
        {
            job.Dispose();
            throw new Win32Exception(status);
        }
        try { return Start(job, start, sid, output, error); }
        catch { CloseJob(group); throw; }
    }

    static void CloseJob(string group)
    {
        if (!Jobs.TryRemove(group, out var job)) return;
        using (job)
            if (Members(job).Length != 0) Terminate(job);
    }

    static Process Start(SafeWaitHandle job, ProcessStartInfo start, nint sid, nint output, nint error)
    {
        // Closing the last handle must terminate abandoned descendants. Retain
        // a synchronize-only handle in the game so it outlives a failed RWHS.
        var limits = new JobLimits { Flags = 0x2000 };
        CheckWin32(SetInformationJobObject(job, 9, &limits, sizeof(JobLimits)));
        CheckWin32(DuplicateHandle(-1, job, -1, out var keepAlive, 0x100000, true, 0));
        using var lifetime = keepAlive;
        var hook = sid == 0;
        var executable = hook ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : start.FileName;
        var args = hook ? $"/d /s /c \"{start.ArgumentList.Last()}\"" :
            string.Join(' ', start.ArgumentList.Select(Quote));
        var command = new StringBuilder($"\"{executable}\" {args}");
        var environment = string.Join('\0', start.Environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .Where(e => e.Value != null).Select(e => $"{e.Key}={e.Value}")) + "\0\0";
        nuint size = 0;
        int count = hook ? 2 : 3;
        InitializeProcThreadAttributeList(null, count, 0, &size);
        var list = stackalloc byte[checked((int)size)];
        CheckWin32(InitializeProcThreadAttributeList(list, count, 0, &size));
        SafeFileHandle? nul = null;
        try
        {
            nint jobHandle = job.DangerousGetHandle();
            Attribute(list, ProcThreadJobList, &jobHandle, sizeof(nint));
            StartupInfo info = new() { Size = sizeof(StartupInfo), Attributes = list };
            var handles = stackalloc nint[] { output, error };
            // WinCapabilityInternetClientSid: S-1-15-3-1
            byte* capability = stackalloc byte[] { 1, 2, 0, 0, 0, 0, 0, 15, 3, 0, 0, 0, 1, 0, 0, 0 };
            var internet = new SidAndAttributes { Sid = capability, Attributes = 4 }; // SE_GROUP_ENABLED
            var security = new Capabilities { Sid = sid, CapabilitiesList = &internet, Count = 1 };
            if (hook)
            {
                info.Flags = 0x100; // STARTF_USESTDHANDLES
                info.Output = output;
                info.Error = error;
                Attribute(list, ProcThreadHandleList, handles, sizeof(nint) * 2);
            }
            else
            {
                // Without STARTF_USESTDHANDLES and a handle list the game inherits every
                // inheritable handle of its ancestors, including the standard output pipe
                // of the process that started RWHS; a game surviving its Run would then
                // keep that pipe open past the end of a test scenario. Point stdio at the
                // NUL device and inherit only the keep-alive job handle and NUL itself.
                nul = OpenNulDevice();
                nint std = nul.DangerousGetHandle();
                info.Flags = 0x100; // STARTF_USESTDHANDLES
                info.Input = std;
                info.Output = std;
                info.Error = std;
                var inherited = stackalloc nint[] { lifetime.DangerousGetHandle(), std };
                Attribute(list, ProcThreadHandleList, inherited, sizeof(nint) * 2);
                Attribute(list, ProcThreadSecurityCapabilities, &security, sizeof(Capabilities));
            }
            // Create suspended so even a short-lived process has a pinned process
            // handle and a retrievable exit code before it starts running.
            const uint flags = 0x80000 | 0x400 | 4 | 0x200; // extended startup, Unicode environment, suspended, new process group (no console Ctrl+C)
            CheckWin32(CreateProcessW(executable, command, 0, 0, true, flags | (hook ? 0x08000000u : 0),
                environment, start.WorkingDirectory, &info, out var created));
            using var processHandle = new SafeProcessHandle(created.Process, true);
            using var threadHandle = new SafeWaitHandle(created.Thread, true);
            try
            {
                var process = Process.GetProcessById(created.Id);
                _ = process.Handle;
                CheckWin32(ResumeThread(threadHandle) != uint.MaxValue);
                return process;
            }
            catch { TerminateJobObject(job, 1); throw; }
        }
        finally
        {
            DeleteProcThreadAttributeList(list);
            nul?.Dispose();
            GC.KeepAlive(job);
        }
    }

    static string Quote(string arg)
    {
        if (arg.Contains('\0')) throw new ArgumentException("NUL in process argument.");
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\') { slashes++; continue; }
            result.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    static SafeWaitHandle OpenJob(string group)
    {
        var handle = OpenJobObjectW(0x4 | 0x8, false, Job(group)); // query + terminate
        var error = Marshal.GetLastPInvokeError();
        if (handle.IsInvalid && error != 2) throw Uncertain(group, new Win32Exception(error).Message);
        return handle;
    }

    static int[] Members(SafeWaitHandle job)
    {
        for (int capacity = 16; ; capacity = checked(capacity * 2))
        {
            var data = new nint[capacity + 1];
            fixed (nint* p = data)
            {
                if (QueryInformationJobObject(job, 3, p, data.Length * sizeof(nint), out _))
                    return data.AsSpan(1, ((int*)p)[1]).ToArray().Select(pid => (int)pid).ToArray();
                if (Marshal.GetLastPInvokeError() != 234) throw new Win32Exception();
            }
        }
    }

    static Failure Uncertain(string group, string reason) =>
        new("STOP_FAILED", $"Cannot verify Windows job {group}: {reason}");

    public static Process? Find(string group, int? pid)
    {
        using var job = OpenJob(group);
        if (job.IsInvalid) return null;
        while (true)
        {
            var members = Members(job);
            if (members.Length == 0) return null;
            if (pid != null && !members.Contains(pid.Value))
            {
                // The named job still owns descendants of the exited process.
                Terminate(job);
                return null;
            }
            try
            {
                var process = Process.GetProcessById(pid ?? members[0]);
                CheckWin32(IsProcessInJob(process.SafeHandle, job, out bool belongs));
                if (belongs) return process;
                process.Dispose();
                throw Uncertain(group, "PID now belongs to a different job.");
            }
            catch (ArgumentException) { } // process terminated after the query
        }
    }

    public static void Kill(string group, int pid)
    {
        using var job = OpenJob(group);
        if (!job.IsInvalid) Terminate(job);
    }

    static void Terminate(SafeWaitHandle job)
    {
        CheckWin32(TerminateJobObject(job, 1));
        var elapsed = Stopwatch.StartNew();
        while (Members(job).Length != 0)
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(15))
                throw new Failure("STOP_FAILED", "Windows job still contains running processes.");
            Thread.Sleep(10);
        }
    }

    static void CheckWin32(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    static void Attribute(void* list, nuint key, void* value, int size) =>
        CheckWin32(UpdateProcThreadAttribute(list, 0, key, value, (nuint)size, 0, 0));

    const nuint ProcThreadHandleList = 0x20002, ProcThreadSecurityCapabilities = 0x20009, ProcThreadJobList = 0x2000D;

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint Reserved2, Input, Output, Error;
        public void* Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public nint Process, Thread; public int Id, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    struct Capabilities { public nint Sid; public SidAndAttributes* CapabilitiesList; public int Count, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct SidAndAttributes { public void* Sid; public int Attributes; }

    [StructLayout(LayoutKind.Explicit, Size = 144)] // JOBOBJECT_EXTENDED_LIMIT_INFORMATION x64
    struct JobLimits { [FieldOffset(16)] public uint Flags; }
    [DllImport(Kernel, SetLastError = true)]
    static extern bool SetInformationJobObject(SafeWaitHandle job, int type, void* info, int size);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool DuplicateHandle(nint process, SafeWaitHandle handle, nint target,
        out SafeWaitHandle copy, uint rights, bool inherit, int options);

    const string Kernel = "kernel32.dll";
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeWaitHandle CreateJobObjectW(nint security, string name);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeWaitHandle OpenJobObjectW(uint rights, bool inherit, string name);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool QueryInformationJobObject(SafeWaitHandle job, int type, void* info, int bytes, out uint size);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool TerminateJobObject(SafeWaitHandle job, uint exitCode);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool IsProcessInJob(SafeProcessHandle process, SafeWaitHandle job, out bool belongs);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(void* list, int count, int flags, nuint* size);
    [DllImport(Kernel, SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(void* list, uint flags, nuint attr, void* data, nuint bytes, nint prev, nint result);
    [DllImport(Kernel)]
    static extern void DeleteProcThreadAttributeList(void* list);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string path, StringBuilder args, nint procSecurity, nint threadSecurity,
        bool inherit, uint flags, string environment, string directory, StartupInfo* startup, out ProcessInfo created);
    [DllImport(Kernel, SetLastError = true)]
    static extern uint ResumeThread(SafeWaitHandle thread);

    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes
    {
        public int Length;
        public nint Descriptor;
        public bool Inherit;
    }
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
        SecurityAttributes* security, uint disposition, uint flags, nint template);

    // A stdio sink that holds no ancestor handles: the game writes its own logs.
    static SafeFileHandle OpenNulDevice()
    {
        var security = new SecurityAttributes { Length = sizeof(SecurityAttributes), Inherit = true };
        SafeFileHandle handle = CreateFileW(@"\\.\NUL", 0xC0000000u, 3, &security, 3, 0, 0); // read|write, share all, open existing
        CheckWin32(!handle.IsInvalid);
        return handle;
    }
}
