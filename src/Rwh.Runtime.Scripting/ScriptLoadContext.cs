// parents: @.frostline/graph/m-assembly-loading.xml, @.frostline/graph/m-compilation.xml, @.frostline/graph/m-script-execution.xml
using System.Reflection;
using System.Runtime.Loader;

namespace RwhRuntime.Scripting;

sealed class ScriptLoadContext(Dictionary<string,Assembly> live) : AssemblyLoadContext(isCollectible:true)
{
    protected override Assembly? Load(AssemblyName name) => live.GetValueOrDefault(name.FullName);
}
