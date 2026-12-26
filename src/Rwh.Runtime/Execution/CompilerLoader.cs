// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml
using System.Reflection;
using System.Runtime.Loader;

namespace RwhRuntime;

internal static class CompilerLoader
{
    sealed class CompilerContext(string path) : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName name)
        {
            string file=Path.Combine(path,name.Name+".dll");
            return File.Exists(file)?LoadFromAssemblyPath(file):null;
        }
    }
    internal delegate Task<string?> Execute(string input,Func<Func<Task>,Task> dispatch,CancellationToken ct);
    internal static Execute Load(string modRoot)
    {
        var loader=new CompilerContext(Path.GetFullPath(Path.Combine(modRoot,"Private")));
        return loader.LoadFromAssemblyName(new("RwhRuntime.Scripting")).GetType("RwhRuntime.Scripting.Compiler",true)!
            .GetMethod("Execute")!.CreateDelegate<Execute>();
    }
}
