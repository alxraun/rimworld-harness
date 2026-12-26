// parents: @.frostline/graph/m-project.xml, @.frostline/graph/m-game-installation.xml, @.frostline/graph/m-run-state.xml
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh;

static class AtomicFile
{
    public static T? Read<T>(string path) where T:class    {
        if(!File.Exists(path)) return null;
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        try { return JsonSerializer.Deserialize<T>(f,Wire.Json)??throw new JsonException(); }
        catch(JsonException e){ throw new Failure("IO_ERROR",$"Invalid state {path}: {e.Message}"); }
    }

    public static void Write(string path,object value)
    {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
        using(var fs=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(fs,value,Wire.Json);
            fs.Flush(true);
        }
        File.Move(tmp,path,true);
    }
}
