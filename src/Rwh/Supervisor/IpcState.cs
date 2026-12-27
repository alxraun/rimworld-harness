// parents: @.frostline/graph/m-transport.xml, @.frostline/graph/m-run-state.xml
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh.Supervisor;

// Credentials and startup receipts live above the queues and never count
// toward the game's budget. Apply the same no-follow policy to their leaves.
static class IpcState
{
    public static T? Read<T>(string path) where T:class
    {
        using var directory=new QueueDirectory(Workspace.State);
        string name=Path.GetFileName(path);
        if(!directory.Exists(name)) return null;
        using var file=directory.Read(name);
        if(file.Length>FileChannel.MaxBytes) throw new IOException("Oversized IPC state");
        try { return JsonSerializer.Deserialize<T>(file,Wire.Json)??throw new JsonException(); }
        catch(JsonException e) { throw new IOException("Invalid IPC state",e); }
    }

    public static void Write(string path,object value)
    {
        using var directory=new QueueDirectory(Workspace.State);
        string name=Path.GetFileName(path);
        string tmp=name+"."+Guid.NewGuid().ToString("N")+".new";
        var stream=directory.Create(tmp);
        try
        {
            using(stream)
            {
                JsonSerializer.Serialize(stream,value,Wire.Json);
                stream.Flush(true);
            }
            directory.Move(tmp,name);
        }
        finally { directory.Delete(tmp); }
    }

    public static void Delete(string path)
    {
        using var directory=new QueueDirectory(Workspace.State);
        directory.Delete(Path.GetFileName(path));
    }
}
