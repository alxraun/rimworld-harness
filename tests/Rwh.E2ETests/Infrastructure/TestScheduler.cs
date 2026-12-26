// parents: @.frostline/graph/m-test-scheduling.xml
namespace Rwh.E2ETests;

static class TestScheduler
{
    public static async Task Run(Scenario[] scenarios, int jobs, Func<int, Task> execute)
    {
        if (jobs == 1)
        {
            for (int i = 0; i < scenarios.Length; i++) await execute(i);
            return;
        }

        // Acquire the game budget first so waiting games never occupy CLI slots.
        using var games = new SemaphoreSlim((jobs + 1) / 2);
        using var slots = new SemaphoreSlim(jobs);
        async Task Schedule(int i)
        {
            bool game = scenarios[i].Requires.Contains("game");
            if (game) await games.WaitAsync();
            try
            {
                await slots.WaitAsync();
                try { await execute(i); }
                finally { slots.Release(); }
            }
            finally { if (game) games.Release(); }
        }

        var indexes = Enumerable.Range(0, scenarios.Length);
        await Task.WhenAll(indexes.Where(i => !scenarios[i].Serial).Select(Schedule));
        foreach (int i in indexes.Where(i => scenarios[i].Serial)) await execute(i);
    }
}
