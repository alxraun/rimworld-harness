// parents: @.frostline/graph/m-assembly-loading.xml, @.frostline/graph/m-compilation.xml, @.frostline/graph/m-script-execution.xml
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;
using System.Reflection;
using System.Runtime.Loader;

namespace RwhRuntime.Scripting;

internal static class AssemblyReferences
{
    internal static unsafe PortableExecutableReference? Reference(Assembly a)
    {
        if (!a.TryGetRawMetadata(out byte* ptr,out int size)) return null;
        return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)ptr,size)).GetReference();
    }

    internal static Dictionary<string,Assembly> Live()
    {
        var privateContext = AssemblyLoadContext.GetLoadContext(typeof(Compiler).Assembly);
        return AppDomain.CurrentDomain.GetAssemblies()
            .Where(a=>!a.IsDynamic && !a.IsCollectible && AssemblyLoadContext.GetLoadContext(a)!=privateContext &&
                a.GetName().Name!="Rwh.Protocol" && !a.GetName().Name!.EndsWith(".resources"))
            .DistinctBy(a=>a.FullName).ToDictionary(a=>a.FullName!);
    }
}
