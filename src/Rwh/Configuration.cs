// parents: @.frostline/graph/m-configuration.xml
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Rwh;

public record Manifest(GameConfig Game, Dictionary<string, ModSpec> Mods, Dictionary<string,string[]> Profiles, Hooks Hooks, Timeouts Timeouts, int Keep);
public record GameConfig(string? Version,string Branch,string[] Dlc,string[] Args);
public record ModSpec(string? Path,long? Workshop,string? Github,string? Version,string? Asset,string? Sha256,
    string[]? Include,string[] Exclude);
public record Selection(string Profile,string[] With,string[] Without);
public record Hooks(string[] BeforeRun,string[] AfterStop);
public record Timeouts(int Run,int Exec,int Stop,int Hook);
public class Failure(string code,string message,object? details=null):Exception(message)
{
    public string Code=>code;
    public object? Details=>details;
}

static class Configuration
{
    public static Manifest Parse(string yaml)
    {
        List<object> errors=[];
        void Error(string field,string message,string code="INVALID_CONFIG")=>errors.Add(new {field,message,code});
        YamlStream stream=new();
        try { stream.Load(new StringReader(yaml)); }
        catch(YamlException e) { throw new Failure("INVALID_CONFIG",e.Message); }
        if(stream.Documents.Count!=1) throw new Failure("INVALID_CONFIG","Expected one YAML document.");
        YamlMappingNode Map(YamlNode? n,string field,params string[] keys)
        {
            if(n==null) return new();
            if(n is not YamlMappingNode m) { Error(field,"Expected mapping"); return new(); }
            foreach(var key in m.Children.Keys)
                if(key is not YamlScalarNode || keys.Length>0 && !keys.Contains(key.ToString()))
                    Error(field+"."+key,"Unknown key");
            return m;
        }
        YamlNode? Get(YamlMappingNode map,string key)=>map.Children.TryGetValue(new YamlScalarNode(key),out var node)?node:null;
        string? Str(YamlNode? n,string path)
        {
            if(n==null) return null;
            if(n is YamlScalarNode {Value:{} s} scalar && !string.IsNullOrWhiteSpace(s) &&
                (scalar.Style!=ScalarStyle.Plain || !ManifestValidation.NeedsQuotes(s)))
                return s;
            Error(path,"Expected a nonempty string"); return null;
        }
        int Number(YamlMappingNode m,string field,string key,int fallback,int min=0)
        {
            var n=Get(m,key);
            if(n==null) return fallback;
            if(n is YamlScalarNode {Style:ScalarStyle.Plain} && int.TryParse(n.ToString(),out int v) && v>=min) return v;
            Error(field+"."+key,$"Expected an integer >= {min}","OUT_OF_RANGE"); return fallback;
        }
        string[] List(YamlNode? n,string field)
        {
            if(n==null) return [];
            if(n is YamlSequenceNode seq) return seq.Select((item,i)=>Str(item,$"{field}[{i}]")??"").ToArray();
            Error(field,"Expected a list");return [];
        }
        var root=Map(stream.Documents[0].RootNode,"root","game","mods","profiles","hooks","timeouts","runs");
        var game=Map(Get(root,"game"),"game","version","branch","dlc","args");
        var version=Str(Get(game,"version"),"game.version");
        if(version!=null && !Regex.IsMatch(version,@"^\d+(\.\d+)*$")) Error("game.version","Expected numeric version components");
        var dlc=Get(game,"dlc");
        if(dlc is not YamlScalarNode && List(dlc,"game.dlc").Contains("all"))
            Error("game.dlc","Use all alone or a packageId list");
        string[] dlcList=dlc is YamlScalarNode {Value:"all"}?["all"]:List(dlc,"game.dlc");
        string branch=Str(Get(game,"branch"),"game.branch")??"public";
        if(!ManifestValidation.Branch(branch)) Error("game.branch","Invalid Steam branch");
        var settings=new GameConfig(version,branch,
            dlcList,List(Get(game,"args"),"game.args"));
        var mods=new Dictionary<string,ModSpec>(StringComparer.OrdinalIgnoreCase);
        foreach(var (key,value) in Map(Get(root,"mods"),"mods"))
        {
            string id=key.ToString(), field="mods."+id;
            string? idProblem=ManifestValidation.PackageIdError(id);
            if(idProblem!=null) Error(field,"Invalid or reserved packageId: "+idProblem);
            else if(mods.ContainsKey(id)) Error(field,"Duplicate packageId");
            var m=Map(value,field,"path","workshop","github","version","asset","sha256","include","exclude");
            string? Read(string k)=>Str(Get(m,k),field+"."+k);
            string? path=Read("path"),github=Read("github"),tag=Read("version"),asset=Read("asset"),sum=Read("sha256");
            long? workshop=null;
            if(Get(m,"workshop") is {} item)
            {
                if(item is YamlScalarNode {Style:ScalarStyle.Plain} && long.TryParse(item.ToString(),out long v) && v>0) workshop=v;
                else Error(field+".workshop","Expected a positive integer");
            }
            if(new[]{"path","workshop","github"}.Count(k=>Get(m,k)!=null)!=1) Error(field,"Specify exactly one source");
            if(github!=null && (!ManifestValidation.OwnerRepo(github)||tag==null)) Error(field,"Expected owner/repo and version");
            if(github!=null && tag!=null && !ManifestValidation.Tag(tag)) Error(field+".version","Expected a GitHub tag without control characters or lone dots");
            if(github==null && (tag??asset??sum)!=null) Error(field,"version, asset and sha256 require github");
            if(asset?.IndexOfAny(['/','\\'])>=0) Error(field+".asset","Expected a release filename");
            if(sum!=null && !Regex.IsMatch(sum,"^[a-fA-F0-9]{64}$")) Error(field+".sha256","Expected 64 hexadecimal digits");
            var include=Get(m,"include");
            var exclude=Get(m,"exclude");
            if(include!=null && path==null) Error(field+".include","Only local paths support include");
            if(exclude!=null && path==null) Error(field+".exclude","Only local paths support exclude");
            if(include is YamlSequenceNode { Children.Count: 0 }) Error(field+".include","Expected a nonempty list");
            mods[id]=new(path==null?null:Path.GetFullPath(path),workshop,github,tag,asset,sum,
                include==null?null:List(include,field+".include"),List(exclude,field+".exclude"));
        }
        Dictionary<string,string[]> profiles=new();
        foreach(var (key,value) in Map(Get(root,"profiles"),"profiles"))
        {
            string name=key.ToString(),field="profiles."+name;
            var ids=List(value,field);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string id in ids)
                if(!mods.ContainsKey(id)||!seen.Add(id)) Error(field,"Undefined or duplicate mod: "+id);
            profiles[name]=ids;
        }
        if(!profiles.ContainsKey("default")) Error("profiles.default","Required");
        var hooks=Map(Get(root,"hooks"),"hooks","beforeRun","afterStop");
        var h=new Hooks(List(Get(hooks,"beforeRun"),"hooks.beforeRun"),List(Get(hooks,"afterStop"),"hooks.afterStop"));
        var t=Map(Get(root,"timeouts"),"timeouts","run","exec","stop","hook");
        var limits=new Timeouts(Number(t,"timeouts","run",300),Number(t,"timeouts","exec",60),
            Number(t,"timeouts","stop",30,1),Number(t,"timeouts","hook",120));
        int keep=Number(Map(Get(root,"runs"),"runs","keep"),"runs","keep",5);
        if(errors.Count!=0) throw new Failure("INVALID_CONFIG","Invalid manifest",errors);
        return new(settings,mods,profiles,h,limits,keep);
    }
}

internal static class ManifestValidation
{
    public static bool NeedsQuotes(string value) =>
        Regex.IsMatch(value,@"\A(true|false|null|~|[+-]?[0-9]+(\.[0-9]+)?)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    static readonly Regex SimpleId=new(@"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]*[a-zA-Z0-9_-]\z",RegexOptions.CultureInvariant);

    public static string? PackageIdError(string id)
    {
        if(!SimpleId.IsMatch(id) || id.Contains(".."))
            return "expected ASCII letters, digits, '_', '-' and '.', at least two characters, no empty dot segments and no leading or trailing dot";
        if(Regex.IsMatch(id,@"(?i)^(rwhruntime$|(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$))",RegexOptions.CultureInvariant) ||
           id.ToLowerInvariant() is "rwh.runtime" or "ludeon.rimworld")
            return "the packageId is reserved";
        return null;
    }

    // GitHub owner/repo: ASCII, exactly one slash, neither part is "." or "..".
    public static bool OwnerRepo(string github)
    {
        string[] parts=github.Split('/');
        return parts.Length==2 && parts[0] is {Length:>0} owner &&
            Regex.IsMatch(owner,@"\A[a-zA-Z0-9]([a-zA-Z0-9-]{0,37}[a-zA-Z0-9])?\z",RegexOptions.CultureInvariant) &&
            parts[1] is {Length:>0} repo && repo is not ("." or "..") &&
            Regex.IsMatch(repo,@"\A[a-zA-Z0-9_.-]+\z",RegexOptions.CultureInvariant);
    }

    // GitHub tag: no control characters, whitespace or git-ref hazards, yet arbitrary real
    // tags like v1.0.0, release-2024.01 or release/1.0 stay valid.
    public static bool Tag(string tag)=>tag.Length>0 && tag.All(c=>!char.IsControl(c) && !char.IsWhiteSpace(c)) &&
        tag is not ("." or "..") && !tag.StartsWith('.') && !tag.EndsWith('.') && !tag.Contains("..") &&
        !tag.Contains("@{") && !tag.EndsWith(".lock");

    // Steam branch: no control characters or whitespace, no leading '-' or '+' that a
    // SteamCMD argument line would parse as a flag.
    public static bool Branch(string branch)=>branch.Length>0 &&
        branch[0] is not ('-' or '+') && branch.All(c=>!char.IsControl(c) && !char.IsWhiteSpace(c));
}
