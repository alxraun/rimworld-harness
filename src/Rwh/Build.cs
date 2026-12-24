// parents: @.frostline/graph/m-distribution.xml
using System.Reflection;
using Rwh.Protocol;

namespace Rwh;

// Identity of the distributed executable. Product is the SemVer passed to the build
// (-p:Version, prerelease included) with the commit the SDK appended after '+';
// Interface is the CLI<->Runtime protocol version the loaded Runtime must match.
static class Build
{
    static string? Informational => typeof(Build).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    public static string Product => Informational ?? Wire.Version;

    public static string? Commit
    {
        get
        {
            string? value = Informational;
            int plus = value?.IndexOf('+') ?? -1;
            return plus < 0 || plus == value!.Length - 1 ? null : value[(plus + 1)..];
        }
    }

    public static string Interface => Wire.Version;
}
