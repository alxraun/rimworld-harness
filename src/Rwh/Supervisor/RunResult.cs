// parents: @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-output.xml
using System.Text.Json;
using System.Text.Json.Nodes;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class RunResult
{
    public static JsonObject Describe(RunState? s,string command)
    {
        JsonObject result=new(){["run"]=s?.Run,["state"]=s?.State??"idle",["log"]=s?.LogPath};
        if(command!="stop") result["ready"]=s?.Ready??false;
        if(command!="run" || s?.Launched!=null && !s.Busy) result["exitCode"]=s?.ExitCode;
        if(command=="status")
        {
            result["busy"]=s?.Busy??false;
            result["startedAt"]=s?.StartedAt;
            result["responsive"]=null;result["execState"]=null;
        }
        if(command=="stop") {result["reason"]=s?.Reason??"alreadyIdle";result["forced"]=s?.Forced??false;}
        if(s is not null && s.Errors.Count>0)
        {
            result["runError"]=JsonSerializer.SerializeToNode(s.Errors.Last(),Wire.Json);
            if(s.Errors.Count>1) result["runError"]!["details"]=JsonSerializer.SerializeToNode(s.Errors,Wire.Json);
            if(s.ActualMods!=null && !s.Ready)
            {
                result["expectedMods"]=JsonSerializer.SerializeToNode(s.ExpectedMods);
                result["actualMods"]=JsonSerializer.SerializeToNode(s.ActualMods);
            }
        }
        if(s?.Warnings.Count>0)result["warnings"]=JsonSerializer.SerializeToNode(s.Warnings);
        return result;
    }

    public static async Task<JsonObject> Status(RunState? s)
    {
        var r=Describe(s,"status");
        if(s?.State is "starting" or "running" or "stopping")
        {
            r["responsive"]=false;
            try
            {
                var probe=await RuntimeClient.GameCall(s,"probe",1200,default);
                r["responsive"]=(bool?)probe["responsive"];
                r["execState"]=(string?)probe["execState"];
            }
            catch(ProtocolError e)
            {
                var warnings=r["warnings"] as JsonArray ?? new JsonArray();
                warnings.Add(e.Message);r["warnings"]=warnings;
                foreach(string k in new[]{"localVersion","remoteVersion"})
                    if(e.Response[k] is {} v)r[k]=v.DeepClone();
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or Failure){}
        }
        return r;
    }
}
