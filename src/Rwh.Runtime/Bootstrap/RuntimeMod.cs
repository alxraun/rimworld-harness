// parents: @.frostline/graph/m-runtime-bootstrap.xml, @.frostline/graph/m-game-thread.xml
using Verse;
using Waylith;

namespace RwhRuntime;

public sealed class RuntimeMod : Mod
{
    public RuntimeMod(ModContentPack content) : base(content)
    {
        // Mod construction can run on a loader thread. Hook the host on the main thread.
        LongEventHandler.ExecuteWhenFinished(() =>
        {
            RuntimeServer.Start(content.RootDir);
            var app = EngineApplication.Instance;
            app.Runtime.App.BootCompleted += Game.OnBoot;
            app.OnUpdate = VirtualInput.BeforeUpdate + app.OnUpdate + Game.AfterUpdate;
            app.MainThreadWorkDone += VirtualInput.AfterFrame;
        });
    }
}

public sealed class RuntimeTicks : GameComponent
{
    public RuntimeTicks(Verse.Game game) { }

    public override void GameComponentTick() => GameScheduler.Tick();
}
