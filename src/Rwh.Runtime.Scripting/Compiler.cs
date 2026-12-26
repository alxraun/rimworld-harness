// parents: @.frostline/graph/m-assembly-loading.xml, @.frostline/graph/m-compilation.xml, @.frostline/graph/m-script-execution.xml
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System.Reflection;
using System.Text.Json;

namespace RwhRuntime.Scripting;

public static class Compiler
{
    // Only BCL types cross the compiler's private load context.
    public static async Task<string?> Execute(string input,Func<Func<Task>,Task> dispatch,CancellationToken token)
    {
        var packet = JsonSerializer.Deserialize<Packet>(input,JsonSerializerOptions.Web)!;
        var live = AssemblyReferences.Live();
        var options = ScriptOptions.Default.WithFilePath(packet.Entry).WithSourceResolver(new ScriptSourceResolver(packet))
            .WithReferences(live.Values.Select(AssemblyReferences.Reference).OfType<PortableExecutableReference>())
            .WithImports("System","System.Collections.Generic","System.Linq","System.Threading","System.Threading.Tasks",
                         "Verse","RimWorld","UnityEngine","RwhRuntime");
        var compilation = CSharpScript.Create(packet.Sources[packet.Entry],options).GetCompilation();
        using var image = new MemoryStream();
        var result = compilation.Emit(image,cancellationToken:token);
        if (!result.Success)
            return string.Join("\n",result.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error));
        token.ThrowIfCancellationRequested();
        var entry = compilation.GetEntryPoint(token)!;
        var context = new ScriptLoadContext(live);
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
