using System.Diagnostics;
using System.Reflection;

static class RwhTime
{
    public record Result(bool Reached, int Ticks, string StalledBy = null);

    static readonly FieldInfo SpeedField = typeof(TickManager).GetField("curTimeSpeed", BindingFlags.NonPublic | BindingFlags.Instance)!;
    static TickManager TM => Find.TickManager;

    public static void Pause() => SpeedField.SetValue(TM, TimeSpeed.Paused);

    public static async Task Step(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        Pause();
        for (int i = 0; i < ticks; i++) { TM.DoSingleTick(); await Rwh.WaitFrames(1); }
    }

    public static async Task<Result> Play(int maxTicks, Func<bool> until = null, TimeSpeed speed = TimeSpeed.Normal, int checkEvery = 50)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxTicks);
        var tm = TM; int start = tm.TicksGame, lastCheck = start; string stalled = null; bool reached = false;
        var clock = Stopwatch.StartNew();
        try
        {
            SpeedField.SetValue(tm, speed);
            while (true)
            {
                if (until != null && tm.TicksGame - lastCheck >= checkEvery) { lastCheck = tm.TicksGame; if (until()) { reached = true; break; } }
                if (tm.TicksGame - start >= maxTicks) break;
                if (tm.Paused) { stalled = Cause(); break; }
                if (clock.Elapsed.TotalSeconds > 5) { stalled = Cause() ?? "NoTickProgress"; break; }
                if (tm.TicksGame != start) clock.Restart();
                await Rwh.WaitFrames(1);
            }
        }
        finally { SpeedField.SetValue(tm, TimeSpeed.Paused); }
        return new Result(reached, tm.TicksGame - start, stalled);
    }

    public static IDisposable Run(TimeSpeed speed = TimeSpeed.Normal)
    {
        SpeedField.SetValue(TM, speed);
        return new RunScope();
    }

    sealed class RunScope : IDisposable
    {
        bool done;
        public void Dispose() { if (done) return; done = true; Pause(); }
    }

    public static string Cause()
    {
        var window = Find.WindowStack?.Windows.FirstOrDefault(w => w.forcePause);
        if (window != null) return window.GetType().Name;
        if (LongEventHandler.ForcePause) return "LongEvent";
        if (Find.TilePicker?.Active == true) return "TilePicker";
        return null;
    }

    public static int Tick => Find.TickManager.TicksGame;
    public static int Frame => Time.frameCount;
    public static TimeSpeed Speed => Find.TickManager.CurTimeSpeed;
    public static bool Paused => Find.TickManager.Paused;
}
