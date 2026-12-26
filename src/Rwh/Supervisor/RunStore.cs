// parents: @.frostline/graph/m-run-state.xml
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RunStore
{
    const string FileName=".rwh/state/run.json";
    public static RunState? Load()
    {
        if(!File.Exists(FileName)) return null;
        using var stream=new FileStream(FileName,FileMode.Open,FileAccess.Read,
            FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(stream);
        string text=reader.ReadToEnd();
        RunState? s;
        try { s=JsonSerializer.Deserialize<RunState>(text,Wire.Json)??throw new JsonException(); }
        catch(JsonException e){ throw new Failure("IO_ERROR","Invalid state "+FileName+": "+e.Message); }
        if(!text.Contains("\"schema\":",StringComparison.Ordinal) || !text.Contains("\"group\":",StringComparison.Ordinal) ||
            s.Schema!=1 || s.Run<1 || !Guid.TryParseExact(s.Group,"N",out _) ||
            s.State is not ("preparing" or "starting" or "running" or "stopping" or "finalizing" or "finished" or "failed"))
            throw new Failure("IO_ERROR","Unknown or invalid Run snapshot.");
        return s;
    }

    public static void Save(RunState snapshot) => AtomicFile.Write(FileName,snapshot);
}
