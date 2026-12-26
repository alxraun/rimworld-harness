// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-run-state.xml
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class SupervisorHost
{
    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // A single startup response hands off to the authenticated watch channel.
    public static async Task<int> MainLoop(bool resume)
    {
        // An accepted Run keeps going when the CLI terminal sends Ctrl+C or closes.
        using var interrupt=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGINT,c=>c.Cancel=true);
        using var hangup=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGHUP,c=>c.Cancel=true);
        if(OperatingSystem.IsWindows()) Console.CancelKeyPress+=(_,e)=>e.Cancel=true;
        bool announced=false;
        void Announce(object result)
        {
            announced=true;
            Console.WriteLine(JsonSerializer.Serialize(result,Wire.Json));
            Console.Out.Flush();
        }
        try
        {
            var request=JsonSerializer.Deserialize<Options>((await Console.In.ReadLineAsync())!,Wire.Json)!;
            using var file=StandLock.Gate(StandLock.TryLock)??throw StandLock.Busy();
            var previous=RunStore.Load();
            if(resume && previous?.Busy!=true) {Announce(new {});return 0;}
            if(!resume && previous?.Busy==true) throw StandLock.Busy();
            var state=resume?previous!:RunAdmission.Admit(request);
            var keys=resume?AtomicFile.Read<Keys>(state.KeyPath)??throw new Failure("IPC_ERROR","Missing Run credentials"):
                new Keys(Secret(),Secret());
            if(!resume) AtomicFile.Write(state.KeyPath,keys);
            if(!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(state.PipeDir);
                File.SetUnixFileMode(state.PipeDir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                Directory.CreateDirectory(state.PipeDir+"/game",UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            }
            state.Owner=Environment.ProcessId;
            state.Lifecycle.Save();
            RunHistory.Publish(state);
            state.Log(resume?"Recovering":"Accepted");
            var owner=new RunCoordinator(state,keys);
            Process? process=resume?await RunRecovery.Reconcile(state,owner.Stop):null;
            using var lifetime=new CancellationTokenSource();
            var control=new SupervisorServer(state,owner);
            var server=Wire.Serve(state.HostPipe,state.Run,keys.Host,control.Handle,state.Log,lifetime.Token);
            if(server.IsFaulted) await server;
            Announce(new {state.Run});
            await owner.Run(process,resume,request);
            await control.Finish();
            lifetime.Cancel();
            try {await server;}catch(OperationCanceledException){}
            File.Delete(state.KeyPath);
            if(!OperatingSystem.IsWindows()) SafePath.Remove(state.PipeDir);
            return 0;
        }
        catch(Exception e)
        {
            if(!announced) Announce(Cli.Error(e));
            else RunStore.Load()?.Log(e.ToString());
            return 1;
        }
    }
}
