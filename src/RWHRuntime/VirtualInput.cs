// parents: @.frostline/graph/m-mouse.xml, @.frostline/graph/m-keyboard.xml
using System.Reflection;
using UnityEngine.InputSystem.Controls;
using Waylith;

namespace RWHRuntime;

// Waylith dispatches Unity input once per update. Each edge gets its own pass.
internal static class VirtualInput
{
    private sealed class Sequence(Action[] steps, CancellationToken token)
    {
        internal readonly Action[] Steps = steps;
        internal readonly CancellationToken Token = token;
        internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Next;
    }

    private static readonly Queue<Sequence> pending = new();
    private static readonly Dictionary<ButtonControl, Action<bool>> held = new();
    private static readonly HashSet<ButtonControl> physical = new();
    private static Sequence? active;

    // Silent overlays avoid both a repeated KeyDown and a lost physical press while held.
    private static readonly Action<AxisControl, float> setValue = typeof(AxisControl)
        .GetMethod("SetValue", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(float)])!
        .CreateDelegate<Action<AxisControl, float>>();

    internal static Task Send(params Action[] steps)
    {
        if (!Game.Rendering)
            throw new RuntimeException("CAPABILITY_UNAVAILABLE", "Game window input is unavailable.");
        Rwh.CancellationToken.ThrowIfCancellationRequested();
        return Queue(steps, Rwh.CancellationToken);
    }

    private static Task Queue(Action[] steps, CancellationToken token)
    {
        if (steps.Length == 0) return Task.CompletedTask;
        var sequence = new Sequence(steps, token);
        pending.Enqueue(sequence);
        return sequence.Done.Task;
    }

    internal static void Change(ButtonControl button, Action<bool> send, bool down)
    {
        if (down)
        {
            if (!held.TryAdd(button, send)) return;
            if (button.isPressed) physical.Add(button);
            else send(true);
        }
        else if (held.Remove(button) && !physical.Remove(button))
        {
            send(false);
        }
    }

    internal static void BeforeUpdate()
    {
        foreach (var button in held.Keys)
        {
            if (button.isPressed) physical.Add(button);
            else setValue(button, 1);
        }

        while (pending.TryPeek(out var sequence))
        {
            if (sequence.Token.IsCancellationRequested)
            {
                pending.Dequeue().Done.TrySetCanceled(sequence.Token);
                continue;
            }
            try
            {
                sequence.Steps[sequence.Next++]();
                if (sequence.Next == sequence.Steps.Length)
                    active = pending.Dequeue();
            }
            catch (Exception ex) { pending.Dequeue().Done.TrySetException(ex); }
            break;
        }
    }

    internal static void AfterUpdate()
    {
        active?.Done.TrySetResult();
        active = null;
    }

    internal static void AfterFrame(EngineApplication app)
    {
        // Restore device state before the OS delivers the next batch of physical events.
        foreach (var button in held.Keys)
            if (!physical.Contains(button)) setValue(button, 0);
        physical.Clear();
    }

    internal static Task Release()
    {
        while (pending.TryDequeue(out var sequence)) sequence.Done.TrySetCanceled();
        return Queue(held.Reverse().Select(pair => (Action)(() =>
            Change(pair.Key, pair.Value, false))).ToArray(), CancellationToken.None);
    }
}
