// parents: @.frostline/graph/m-script-sources.xml
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RWH;

static class Sources
{
    public static async Task<object> Gather(string? file,string? code,int timeoutSeconds,string invocationDirectory,CancellationToken ct)
    {
        // Argument and stdin sources resolve #load from where the user invoked rwh, before Locate moved to the project root.
        string entry=file??Path.GetFullPath("stdin.csx",invocationDirectory);
        if (file==null && code==null)
        {
            if (!Console.IsInputRedirected) throw new Failure("INVALID_ARGUMENT","Supply CODE, --file or redirected stdin.");
            code=await Console.In.ReadToEndAsync(ct);
        }
        Dictionary<string,string> sources=new();
        List<object> links=[];
        HashSet<string> active=new();
        async Task Visit(string path,string? content,string site)
        {
            if (!active.Add(path)) throw new Failure("SOURCE_READ_FAILED",$"{site}: cyclic #load of {path}");
            try
            {
                if (sources.ContainsKey(path)) return;
                try { content ??= await File.ReadAllTextAsync(path,ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { throw new Failure("SOURCE_READ_FAILED",$"{site}: {path}: {e.Message}"); }
                sources[path]=content;
                var tree=CSharpSyntaxTree.ParseText(content,new CSharpParseOptions(kind:SourceCodeKind.Script),path,cancellationToken:ct);
                foreach(var trivia in tree.GetRoot(ct).DescendantTrivia())
                {
                    if(trivia.GetStructure() is not DirectiveTriviaSyntax {IsActive:true} directive) continue;
                    string location=directive.GetLocation().GetLineSpan().ToString();
                    if(directive is ReferenceDirectiveTriviaSyntax) throw new Failure("COMPILE_ERROR",location+": #r is unsupported.");
                    if(directive is not LoadDirectiveTriviaSyntax load) continue;
                    string literal=load.File.ValueText;
                    string target=Path.GetFullPath(literal,Path.GetDirectoryName(path)!);
                    links.Add(new {from=path,literal,target});
                    await Visit(target,null,location);
                }
            }
            finally { active.Remove(path); }
        }
        await Visit(entry,code,"exec");
        return new {entry,sources,links,timeoutSeconds};
    }
}
