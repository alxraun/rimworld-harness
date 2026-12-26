// parents: @.frostline/graph/m-game-thread.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-script-execution.xml, @.frostline/graph/m-assembly-loading.xml

namespace RwhRuntime;

internal static class Session
{
    public static string Get(string key)=>Environment.GetEnvironmentVariable("RWH_"+key)??throw new InvalidOperationException(key);
    public static string RunDirectory=>Get("DIRECTORY");
    public static long Run=>long.Parse(Get("RUN"));
    public static void Log(string text)=>File.AppendAllText(Path.Combine(RunDirectory,"logs","rwh.log"),$"{DateTime.UtcNow:O} Runtime {text}\n");
}
