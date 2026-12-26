// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-game-installation.xml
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
        // A Windows reader (including an indexer) can briefly deny delete sharing.
        // Retry the same atomic rename, never delete or truncate the old snapshot.
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(tmp,path,true); break; }
                catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < 5 &&
                    (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xffff) == 32))
                {
                    Thread.Sleep(10 << attempt);
                }
            }
        }
        finally { File.Delete(tmp); }
    }
}
