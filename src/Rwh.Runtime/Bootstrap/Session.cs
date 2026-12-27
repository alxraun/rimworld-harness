 // parents: @.frostline/graph/m-runtime-bootstrap.xml

 using global::Rwh.Protocol;

 namespace RwhRuntime;

 internal static class Session
 {
     public static string Get(string key)=>Environment.GetEnvironmentVariable("RWH_"+key)??throw new InvalidOperationException(key);
     public static string RunDirectory=>Get("DIRECTORY");
     public static long Run=>long.Parse(Get("RUN"));
     public static void Log(string text)
     {
         try
         {
             using var logs=QueueDirectory.ForLog(Path.Combine(RunDirectory,"logs"));
             using var stream=logs.Append("rwh.log");
             stream.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} Runtime {text}\n"));
         }
         catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
     }

     /// <summary>Binds the shared debug seam to rwh.log; called once from RuntimeServer.Start.</summary>
     public static void BindDebugSink() => global::Rwh.Protocol.Log.Sink = Log;
 }
