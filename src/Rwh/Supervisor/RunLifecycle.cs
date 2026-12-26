// parents: @.frostline/graph/m-run-state.xml, @.frostline/graph/m-run-lifecycle.xml

namespace Rwh.Supervisor;

enum RunPhase { Preparing, Starting, Running, Stopping, Finalizing, Finished, Failed }

// Only the coordinator mutates the working snapshot. IPC stop requests patch
// the last committed copy under the same lock as every coordinator checkpoint.
sealed class RunLifecycle(RunState s)
{
    readonly object gate = new();

    public bool RequestStop()
    {
        lock (gate)
        {
            if (!s.Busy || s.State == "finalizing" || s.StopAt != null) return false;
            var committed = RunStore.Load() ?? throw new Failure("IO_ERROR","Missing Run snapshot");
            committed.StopAt = DateTime.UtcNow;
            RunStore.Save(committed);
            s.StopAt = committed.StopAt;
            return true;
        }
    }

    public void BeginFinalization()
    {
        lock (gate)
        {
            if (s.State == "finalizing") return;
            if (s.Launched != null && !s.Ready)
                Fault("GAME_EXITED_BEFORE_READY","Game exited before confirming readiness");
            s.Reason ??= s.Launched == null ? "preparationFailed" : s.StopAt != null ? "stopped" : "exited";
            s.Step = "finalizing";
            Save(RunPhase.Finalizing);
        }
    }

    public void Save(RunPhase? phase = null)
    {
        lock (gate)
        {
            if (!s.Busy) throw new InvalidOperationException("Run already completed");
            if (phase is { } next)
            {
                var target = next.ToString().ToLowerInvariant();
                if (target != s.State && (s.State, next) switch
                {
                    ("preparing", RunPhase.Starting or RunPhase.Finalizing) => false,
                    ("starting", RunPhase.Running or RunPhase.Stopping or RunPhase.Finalizing) => false,
                    ("running", RunPhase.Stopping or RunPhase.Finalizing) => false,
                    ("stopping", RunPhase.Finalizing) => false,
                    ("finalizing", RunPhase.Finished or RunPhase.Failed) => false,
                    _ => true
                }) throw new InvalidOperationException($"Invalid Run transition {s.State} -> {target}");
                s.State = target;
            }
            RunStore.Save(s);
        }
    }

    public void Fault(string code,string message,object? details=null,RunPhase? phase=null)
    {
        s.Errors.Add(new(code,message,details));
        s.Log(code+" "+message);
        Save(phase);
    }
}
