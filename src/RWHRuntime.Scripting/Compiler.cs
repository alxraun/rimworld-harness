// parents: @.frostline/graph/m-assembly-loading.xml, @.frostline/graph/m-compilation.xml, @.frostline/graph/m-script-execution.xml
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;

namespace RWHRuntime.Scripting;

public static class Compiler
{
    sealed record Link(string From,string Literal,string Target);
    sealed record Packet(string Entry,Dictionary<string,string> Sources,Link[] Links);

    sealed class Sources(Packet packet) : SourceReferenceResolver
    {
        public override string? NormalizePath(string path,string? baseFilePath) =>
            packet.Sources.ContainsKey(path) ? path : ResolveReference(path,baseFilePath);
        public override string? ResolveReference(string path,string? baseFilePath) =>
            packet.Links.FirstOrDefault(l=>l.From==baseFilePath && l.Literal==path)?.Target;
        public override Stream OpenRead(string resolvedPath) => new MemoryStream(Encoding.UTF8.GetBytes(packet.Sources[resolvedPath]));
        public override int GetHashCode() => packet.GetHashCode();
        public override bool Equals(object? other) => ReferenceEquals(this,other);
    }

    sealed class ScriptContext(Dictionary<string,Assembly> live) : AssemblyLoadContext(isCollectible:true)
    {
        protected override Assembly? Load(AssemblyName name) => live.GetValueOrDefault(name.FullName);
    }

    static unsafe PortableExecutableReference? Reference(Assembly a)
    {
        if (!a.TryGetRawMetadata(out byte* ptr,out int size)) return null;
        return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)ptr,size)).GetReference();
    }

    // Only BCL types cross the compiler's private load context.
    public static async Task<string?> Execute(string input,Func<Func<Task>,Task> dispatch,CancellationToken token)
    {
        var packet = JsonSerializer.Deserialize<Packet>(input,JsonSerializerOptions.Web)!;
        var privateContext = AssemblyLoadContext.GetLoadContext(typeof(Compiler).Assembly);
        var live = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a=>!a.IsDynamic && !a.IsCollectible && AssemblyLoadContext.GetLoadContext(a)!=privateContext &&
                a.GetName().Name!="RWH.Protocol" && !a.GetName().Name!.EndsWith(".resources"))
            .DistinctBy(a=>a.FullName).ToDictionary(a=>a.FullName!);
        var options = ScriptOptions.Default.WithFilePath(packet.Entry).WithSourceResolver(new Sources(packet))
            .WithReferences(live.Values.Select(Reference).OfType<PortableExecutableReference>())
            .WithImports("System","System.Collections.Generic","System.Linq","System.Threading","System.Threading.Tasks",
                         "Verse","RimWorld","UnityEngine","RWHRuntime");
        var compilation = CSharpScript.Create(packet.Sources[packet.Entry],options).GetCompilation();
        using var image = new MemoryStream();
        var result = compilation.Emit(image,cancellationToken:token);
        if (!result.Success)
            return string.Join("\n",result.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error));
        token.ThrowIfCancellationRequested();
        var entry = compilation.GetEntryPoint(token)!;
        var context = new ScriptContext(live);
        try
        {
            image.Position=0;
            var assembly=context.LoadFromStream(image);
            var factory=assembly.GetType(entry.ContainingType.MetadataName,true)!
                .GetMethod(entry.MetadataName,BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
            await dispatch(async () =>
            {
                token.ThrowIfCancellationRequested();
                await (Task)factory.Invoke(null,[new object?[2]])!;
            });
            return null;
        }
        finally { context.Unload(); }
    }
}
