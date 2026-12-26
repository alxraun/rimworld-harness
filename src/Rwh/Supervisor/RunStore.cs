// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-run-history.xml
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RunStore
{
    const string FileName=".rwh/state/run.json";
    public static RunState? Load()
    {
        string? text=File.Exists(FileName)?File.ReadAllText(FileName):null;
        RunState? s;
        try { s=text==null?null:JsonSerializer.Deserialize<RunState>(text,Wire.Json)??throw new JsonException(); }
        catch(JsonException e){ throw new Failure("IO_ERROR","Invalid state "+FileName+": "+e.Message); }
        if(s!=null && (!text!.Contains("\"schema\":",StringComparison.Ordinal) || !text.Contains("\"group\":",StringComparison.Ordinal) ||
            s.Schema!=1 || s.Run<1 || !Guid.TryParseExact(s.Group,"N",out _) ||
            s.State is not ("preparing" or "starting" or "running" or "stopping" or "finalizing" or "finished" or "failed")))
            throw new Failure("IO_ERROR","Unknown or invalid Run snapshot.");
        return s;
    }

    public static void Save(RunState snapshot) => AtomicFile.Write(FileName,snapshot);
}
