// parents: @.frostline/graph/m-run-admission.xml, @.frostline/graph/m-supervisor-server.xml, @.frostline/graph/m-recovery.xml
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Rwh.Protocol;

namespace Rwh.Supervisor;

static class SupervisorHost
{
    static void CreatePrivate(string directory)
    {
        if(OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
    }

    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // A single startup response hands off to the authenticated watch channel.
    public static async Task<int> MainLoop(bool resume,string? receipt=null)
    {
        Log.Info("supervisor.start",("resume",resume),("pid",Environment.ProcessId));
        // An accepted Run keeps going when the CLI terminal sends Ctrl+C or closes.
        using var interrupt=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGINT,c=>c.Cancel=true);
        using var hangup=OperatingSystem.IsWindows()?null:PosixSignalRegistration.Create(PosixSignal.SIGHUP,c=>c.Cancel=true);
        if(OperatingSystem.IsWindows()) Console.CancelKeyPress+=(_,e)=>e.Cancel=true;
        bool announced=false;
        void Announce(object result)
        {
            announced=true;
            if(receipt!=null) { IpcState.Write(receipt,result);return; }
            Console.WriteLine(JsonSerializer.Serialize(result,Wire.Json));
            Console.Out.Flush();
        }
        try
        {
            string? input;
            if(receipt!=null)
            {
                input=Environment.GetEnvironmentVariable("RWH_START_REQUEST");
                Environment.SetEnvironmentVariable("RWH_START_REQUEST",null);
                SafePath.CheckPath(Workspace.State);
            }
            else input=await Console.In.ReadLineAsync();
            var request=JsonSerializer.Deserialize<Options>(input!,Wire.Json)!;
            using var file=StandLock.TryLock()??throw StandLock.Busy();
            var previous=RunStore.Load();
            if(resume && previous?.Busy!=true) {Announce(new {});return 0;}
            if(!resume && previous?.Busy==true) throw StandLock.Busy();
            var state=resume?previous!:RunAdmission.Admit(request);
            var keys=resume?IpcState.Read<Keys>(state.KeyPath)??throw new Failure("IPC_ERROR","Missing Run credentials"):
                new Keys(Secret(),Secret());
            SafePath.CheckPath(state.ChannelRoot);
            if(!resume)
            {
                SafePath.Remove(RunState.IpcRoot);
                CreatePrivate(state.GameChannel);
                IpcState.Write(state.KeyPath,keys);
            }
            // Replace only the dead owner's queue. Live Runtime clients survive recovery.
            SafePath.Remove(state.HostChannel);
            CreatePrivate(state.HostChannel);
            state.Owner=Environment.ProcessId;
            state.Lifecycle.Save();
            RunHistory.Publish(state);
            state.Log(resume?"Recovering":"Accepted");
            var owner=new RunCoordinator(state,keys);
            Process? process=resume?await RunRecovery.Reconcile(state,owner.Stop):null;
            using var lifetime=new CancellationTokenSource();
            var control=new SupervisorServer(state,owner);
            var server=Wire.Serve(state.HostChannel,state.Run,keys.Host,control.Handle,state.Log,lifetime.Token);
            if(server.IsFaulted) await server;
            Announce(new {state.Run});
            await owner.Run(process,resume,request);
            await control.Finish();
            lifetime.Cancel();
            try {await server;}catch(OperationCanceledException){}
            IpcState.Delete(state.KeyPath);
            SafePath.Remove(state.ChannelRoot);
            return 0;
        }
        catch(Exception e)
        {
            Log.Error("supervisor.failed",e);
            if(!announced) Announce(Cli.Error(e));
            else RunStore.Load()?.Log(e.ToString());
            return 1;
        }
    }
}
