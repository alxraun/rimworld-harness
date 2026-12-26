// parents: @.frostline/graph/m-assembly-loading.xml, @.frostline/graph/m-compilation.xml, @.frostline/graph/m-script-execution.xml
using Microsoft.CodeAnalysis;
using System.Text;

namespace RwhRuntime.Scripting;

sealed record Link(string From,string Literal,string Target);
sealed record Packet(string Entry,Dictionary<string,string> Sources,Link[] Links);

sealed class ScriptSourceResolver(Packet packet) : SourceReferenceResolver
{
    public override string? NormalizePath(string path,string? baseFilePath) =>
        packet.Sources.ContainsKey(path) ? path : ResolveReference(path,baseFilePath);
    public override string? ResolveReference(string path,string? baseFilePath) =>
        packet.Links.FirstOrDefault(l=>l.From==baseFilePath && l.Literal==path)?.Target;
    public override Stream OpenRead(string resolvedPath) => new MemoryStream(Encoding.UTF8.GetBytes(packet.Sources[resolvedPath]));
    public override int GetHashCode() => packet.GetHashCode();
    public override bool Equals(object? other) => ReferenceEquals(this,other);
}
