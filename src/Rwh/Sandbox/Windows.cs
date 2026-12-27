// parents: @.frostline/graph/m-windows-sandbox.xml
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Rwh.Sandbox;

[SupportedOSPlatform("windows")]
internal static unsafe partial class Windows
{
    static string Profile => "RWH." + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Environment.CurrentDirectory.ToUpperInvariant())))[..32];

    // The CLI spawns the owner with inherited handles; the caller's stdout pipe
    // must not be held open by the long-lived owner (or its descendants).
    internal static void DetachStandardHandles()
    {
        foreach(int id in new[]{-10,-11,-12})
        {
            var handle=GetStdHandle(id);
            if(handle!=-1 && handle!=0) SetHandleInformation(handle,1,0);
        }
    }

    // Apply the private DACL at creation, before writing the first key. Upgrade
    // inherited permissions on existing stands without changing project ACLs.
    internal static void ProtectState(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Missing Windows user SID");
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            var current = directory.GetAccessControl(AccessControlSections.Access);
            if (current.AreAccessRulesProtected &&
                current.GetAccessRules(true,true,typeof(SecurityIdentifier)) is { Count: 1 } rules &&
                rules[0] is FileSystemAccessRule rule && user.Equals(rule.IdentityReference) &&
                rule.AccessControlType == AccessControlType.Allow && rule.FileSystemRights == FileSystemRights.FullControl &&
                rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) return;
        }
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        if (directory.Exists) directory.SetAccessControl(acl);
        else
        {
            directory.Parent!.Create();
            directory.Create(acl);
        }
    }

    static Failure Unavailable(Exception error) => new("SANDBOX_UNAVAILABLE",
        $"Windows AppContainer: {error.Message} Check Windows support and local folder permissions.");

    public static void Check()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            throw Unavailable(new PlatformNotSupportedException("Windows 10 or newer is required."));
        try
        {
            Marshal.ThrowExceptionForHR(DeriveAppContainerSidFromAppContainerName(Profile, out var sid));
            FreeSid(sid);
            new DirectoryInfo(".rwh/game").GetAccessControl();
        }
        catch (Exception e) { throw Unavailable(e); }
    }

    public static void Clean()
    {
        string profile = Profile;
        Rwh.Protocol.Log.Info("appcontainer.clean.start",("profile",profile));
        int result = DeleteAppContainerProfile(profile);
        Rwh.Protocol.Log.Debug("appcontainer.clean.result",("profile",profile),("hr",result.ToString("X8")));
        if (result != unchecked((int)0x80070002) && result != unchecked((int)0x80070490))
            Marshal.ThrowExceptionForHR(result);

        // Some Windows builds leave the per-user mapping behind even on success.
        // Derive the exact SID again so an interrupted clean can be retried.
        Marshal.ThrowExceptionForHR(DeriveAppContainerSidFromAppContainerName(profile, out var sid));
        string key;
        try { key = new SecurityIdentifier(sid).Value; }
        finally { FreeSid(sid); }

        const string mappings = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Mappings";
        string path = $@"{mappings}\{key}";
        using (var mapping = Registry.CurrentUser.OpenSubKey(path))
        {
            if (mapping == null) return;
            var moniker = mapping.GetValue("Moniker", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (!string.Equals(moniker, profile, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Cannot verify AppContainer mapping for {profile}.");
        }
        // Never recursively remove unknown children of a system-managed key.
        try { Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false); }
        catch (InvalidOperationException e) { throw new IOException($"Unexpected subkeys in AppContainer mapping for {profile}.", e); }
    }

    static string Receipt(string group) =>
        Path.Combine(".rwh", "state", "appcontainer-" + group);

    public static void Release(string group)
    {
        CloseJob(group);
        var receipt = Receipt(group);
        if (!File.Exists(receipt)) return;
        var name = File.ReadAllText(receipt);
        if (name.Length == 0 || !name.All(char.IsAsciiDigit))
            throw Uncertain(group, "Invalid Run directory in AppContainer receipt.");
        var run = Path.Combine(".rwh", "runs", name);
        Marshal.ThrowExceptionForHR(DeriveAppContainerSidFromAppContainerName(Profile, out var sid));
        try
        {
            if (Directory.Exists(run)) Grant(run, new SecurityIdentifier(sid), false);
            if (Directory.Exists(Supervisor.RunState.IpcRoot+"/"+group+"/game"))
                Grant(Supervisor.RunState.IpcRoot+"/"+group+"/game", new SecurityIdentifier(sid), false);
            File.Delete(receipt);
        }
        finally { FreeSid(sid); }
    }

    static void Grant(string path, SecurityIdentifier sid, bool grant)
    {
        var directory = new DirectoryInfo(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Unexpected link at {path}.");
        var acl = directory.GetAccessControl();
        if (grant)
        {
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        }
        else acl.PurgeAccessRules(sid);
        directory.SetAccessControl(acl);
    }

    public static Process Launch(ProcessStartInfo start, string group, string logs)
    {
        nint sid = 0;
        try
        {
            var profile = Profile;
            Rwh.Protocol.Log.Debug("appcontainer.launch",("profile",profile),("group",group));
            int result = CreateAppContainerProfile(profile, profile, profile, 0, 0, out sid);
            if (result == unchecked((int)0x800700B7))
                result = DeriveAppContainerSidFromAppContainerName(profile, out sid);
            Marshal.ThrowExceptionForHR(result);
            var account = new SecurityIdentifier(sid);
            var game = Path.GetFullPath(".rwh/game");

            Grant(game, account, true);
            var run = Directory.GetParent(logs)!;
            Directory.CreateDirectory(".rwh/state");
            File.WriteAllText(Receipt(group), run.Name);
            Grant(run.FullName, account, true);

            var home = Folder(game, "AppData");
            var temp = Folder(home, "Temp");
            // Windows rewrites TEMP for an AppContainer into its package AC directory.
            Junction(Path.Combine(Folder(home, "Packages", profile, "AC"), "Temp"), temp);
            Junction(Path.Combine(Folder(home, "AppData", "LocalLow", "Ludeon Studios",
                "RimWorld by Ludeon Studios"), "Logs"), logs);
            Junction(Path.Combine(Folder(start.WorkingDirectory, ".rwh", "runs"), "latest"), run.FullName);

            var env = start.Environment;
            Grant(Path.GetFullPath(Supervisor.RunState.IpcRoot+"/"+group+"/game"), account, true);
            env["SystemRoot"] = env["windir"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            env["PATH"] = Environment.SystemDirectory;
            env["COMSPEC"] = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            env["USERPROFILE"] = env["APPDATA"] = env["LOCALAPPDATA"] = home;
            env["TEMP"] = env["TMP"] = temp;
            return Spawn(start, group, sid);
        }
        catch (Exception e)
        {
            Release(group);
            throw Unavailable(e);
        }
        finally { if (sid != 0) FreeSid(sid); }
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CreateAppContainerProfile(string name, string display, string description, nint capabilities, uint count, out nint sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int DeleteAppContainerProfile(string name);
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern bool SetHandleInformation(nint handle,int mask,int flags);
    [DllImport("advapi32.dll")]
    static extern nint FreeSid(nint sid);
}
