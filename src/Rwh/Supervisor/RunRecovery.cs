// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-run-state.xml
using System.Diagnostics;

namespace Rwh.Supervisor;

static class RunRecovery
{
    public static async Task<Process?> Reconcile(RunState s,CancellationTokenSource stop)
    {
        if(s.StopAt!=null) stop.Cancel();
        if(s.HookGroup is {} group)
        {
            using var hook=Processes.Find(group,s.Hook);
            if(hook!=null) { Processes.Kill(group,hook.Id);await hook.WaitForExitAsync(); }
            Processes.Release(group);
            s.HookGroup=null;s.Hook=null;
            s.Lifecycle.Fault("HOOK_OUTCOME_UNKNOWN","Interrupted hook will not be repeated.");
        }
        if(s.State=="finalizing") return null;
        if(s.Intent)
        {
            var process=Processes.Find(s.Group,s.Game);
            if(process!=null)
            {
                s.Game=Identity.Capture(process);
                s.Launched??=s.Game.Created;
                s.Lifecycle.Save(s.State=="preparing"?RunPhase.Starting:null);
                return process;
            }
            if(s.Launched!=null)return null;
        }
        Workspace.Recover();
        s.Lifecycle.Fault("GAME_START_FAILED","Supervisor interrupted during preparation.");
        return null;
    }
}
