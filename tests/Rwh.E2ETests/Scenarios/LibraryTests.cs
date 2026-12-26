// parents: @.frostline/graph/m-rwh-lib.xml, @.frostline/graph/m-script-sources.xml
using System.Text.Json.Nodes;

using Game = Rwh.E2ETests.GameFixture;

namespace Rwh.E2ETests;

// rwh-lib on the real game, -Headless: every module loads through the public CLI from the installed
// Skill, and each check compares the lib's result with vanilla state read through raw API.
// Scripts avoid string literals inside interpolation holes: the scripting compilation predates them.
public static class LibraryTests
{
    internal static bool ReuseGame, KeepGame;

    static async Task<long> StartMapSession()
    {
        if (!ReuseGame)
        {
            await Game.Mount(Manifest(600));
            return Game.Number(await Game.Run());
        }
        var status = await Cli.Call("status");
        Cli.Check((bool?)status["ready"] == true && (bool?)status["responsive"] == true &&
            (string?)status["execState"] == "idle", "shared game is ready and idle", status);
        return Game.Number(status);
    }

    static async Task EndMapSession(long n)
    {
        if (KeepGame)
        {
            var menu = await Game.Exec(Load("RwhGame") + """
                RwhGame.ExitToMenu();
                for (int i = 0; i < 300; i++)
                {
                    await Rwh.WaitFrames(10);
                    if (Current.ProgramState == ProgramState.Entry && Current.Game == null && !LongEventHandler.ShouldWaitForEvent) return;
                }
                throw new TimeoutException("Could not unload map");
                """, 120);
            Cli.Check(menu["error"] == null, "shared game returned to the menu", menu);
        }
        else
        {
            var stop = await Cli.Call("stop");
            Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        }
        Game.Audit(n);
    }

    const string Lib = ".agents/skills/rwh/lib/";
    static string Load(params string[] modules) => string.Join("\n", modules.Select(m => $"#load \"{Lib}{m}.csx\"")) + "\n";

    // Colonists may be incapable of Hauling by backstory; take the first one that can.
    const string SpawnHauler = "var pawn = RwhPawns.Spawn(); for (int i = 0; i < 6 && pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling); i++) { RwhPawns.Remove(pawn); pawn = RwhPawns.Spawn(); }";
    static string Manifest(long runSeconds = 900) => Game.Manifest().Replace("run: 180", $"run: {runSeconds}");

    // ---------------------------------------------------------------- RwhTime
    // scenario: lib/time
    // summary: RwhTime: Step is exact and paused, Play stops at until/maxTicks/a forced pause with StalledBy, Run pauses on dispose
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.step-play, m-rwh-lib.pause, m-rwh-lib.loading
    public static async Task LibTime()
    {
        await Game.Mount(Manifest(600));
        var run = await Game.Run();
        long n = Game.Number(run);
        var step = await Game.Exec(Load("RwhTime", "RwhGame") + """
            await RwhGame.Start();
            var tm = Find.TickManager; int t0 = tm.TicksGame;
            await RwhTime.Step(10);
            Console.WriteLine($"{tm.TicksGame - t0}|{tm.CurTimeSpeed}|{RwhTime.Paused}|{RwhTime.Tick == tm.TicksGame}|{RwhTime.Frame == Time.frameCount}");
            """, 300);
        Cli.Equal("10|Paused|True|True|True\n", Game.Out2(step), "Step(10) advances exactly 10 vanilla ticks and leaves the game paused");
        var play = await Game.Exec(Load("RwhTime") + """
            var tm = Find.TickManager; int t0 = tm.TicksGame;
            var r = await RwhTime.Play(600, until: () => RwhTime.Tick - t0 >= 300);
            Console.WriteLine($"{r.Reached}|{r.Ticks >= 300}|{r.Ticks <= 600}|{r.StalledBy ?? "-"}|{tm.CurTimeSpeed}|{tm.TicksGame - t0 == r.Ticks}");
            var m = await RwhTime.Play(120);
            Console.WriteLine($"{m.Reached}|{m.Ticks}|{m.StalledBy ?? "-"}|{tm.CurTimeSpeed}");
            """, 120);
        var lines = Game.Out2(play).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Cli.Equal("True|True|True|-|Paused|True", lines[0], "Play runs until the predicate, reports actual vanilla ticks and re-pauses");
        Cli.Equal("False|120|-|Paused", lines[1], "Play without until stops exactly at maxTicks and re-pauses");
        var stall = await Game.Exec(Load("RwhTime") + """
            var tm = Find.TickManager; int t0 = tm.TicksGame;
            var win = new Dialog_MessageBox("lib stall"); Find.WindowStack.Add(win);
            var r = await RwhTime.Play(500);
            Console.WriteLine($"{r.Reached}|{r.Ticks}|{r.StalledBy}|{tm.TicksGame - t0}|{tm.CurTimeSpeed}|{RwhTime.Cause()}");
            win.Close(); await Rwh.WaitFrames(2);
            var after = await RwhTime.Play(60);
            string cause = RwhTime.Cause() ?? "-";
            Console.WriteLine($"{after.Ticks}|{after.StalledBy ?? "-"}|{cause}");
            using (RwhTime.Run(TimeSpeed.Ultrafast)) { Console.WriteLine(tm.CurTimeSpeed); await Rwh.WaitTicks(30); }
            Console.WriteLine(tm.CurTimeSpeed);
            try { using (RwhTime.Run()) { throw new InvalidOperationException("x"); } } catch (InvalidOperationException) { }
            Console.WriteLine(tm.CurTimeSpeed);
            """, 120);
        Cli.Equal("False|0|Dialog_MessageBox|0|Paused|Dialog_MessageBox\n60|-|-\nUltrafast\nPaused\nPaused\n", Game.Out2(stall),
            "a force-pause window ends Play with its type name and no ticks; Run unpauses and pauses on dispose and on exception");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Game.Audit(n);
    }

    // ---------------------------------------------------------------- RwhGame
    // scenario: lib/game
    // summary: RwhGame: Start Flat is bare and deterministic, Natural is vanilla, Save/Load/Saves/ExitToMenu round-trip a Flat save
    // requires: cli sandbox game
    // timeout: 900
    // verifies: m-rwh-lib.start, m-rwh-lib.state, m-rwh-lib.pause, m-rwh-lib.errors
    public static async Task LibGame()
    {
        await Game.Mount(Manifest(900));
        var run = await Game.Run();
        long n = Game.Number(run);
        var first = await Game.Exec(Load("RwhTime", "RwhGame") + """
            var a = await RwhGame.Start(seed: 7);
            string tile = a.Tile.ToString(); string biome = a.Biome.defName; int things = a.listerThings.AllThings.Count(); string start = MapGenerator.PlayerStartSpotValid ? "valid" : "invalid";
            var r = await RwhTime.Play(3000);
            Console.WriteLine($"{a.Size}|{biome}|{things}|{a.listerThings.AllThings.Count()}/{r.Ticks}|{Find.TickManager.CurTimeSpeed}|{DebugSettings.enableStoryteller}|{Find.Storyteller != null}|{start}");
            var b = await RwhGame.Start(seed: 7);
            Console.WriteLine($"{tile == b.Tile.ToString()}|{b.terrainGrid.TerrainAt(b.Center).defName}|{b.Biome.defName}|{Current.Game.Maps.Count}|{Current.Game.CurrentMap == b}|{b.Size}");
            RwhGame.Save("rwh-lib-a"); RwhGame.Save("rwh-lib-b");
            var saves = RwhGame.Saves;
            Console.WriteLine($"{string.Join(",", saves.Take(2))}|{saves.Count >= 2}|{System.IO.File.Exists(GenFilePaths.FilePathForSavedGame("rwh-lib-a"))}");
            """, 300);
        var l = Game.Out2(first).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Cli.Equal("(64, 1, 64)|RwhBarren|0|0/3000|Paused|False|True|valid", l[0], "Flat: 64x64, barren biome, a valid start spot, nothing spawned before or after 3000 ticks, storyteller quiet, paused");
        Cli.Equal("True|Soil|RwhBarren|1|True|(64, 1, 64)", l[1], "same seed gives the same tile and soil; Start replaces the game with one new current map");
        Cli.Equal("rwh-lib-b,rwh-lib-a|True|True", l[2], "Saves is newest first and the file exists on disk");
        var natural = await Game.Exec(Load("RwhGame") + """
            var m = await RwhGame.Start(RwhGame.MapKind.Natural, size: new IntVec2(50, 50));
            Console.WriteLine($"{m.Biome.defName}|{m.Size}|{m.listerThings.AllThings.Count() > 100}|{m.mapPawns.FreeColonistsSpawned.Count}|{Find.TickManager.CurTimeSpeed}|{m.generatorDef == MapGeneratorDefOf.Base_Player}");
            """, 300);
        Cli.Equal("TemperateForest|(50, 1, 50)|True|0|Paused|True\n", Game.Out2(natural), "Natural: vanilla generator and biome, many things, no colonists, requested size, paused");
        var menu = await Game.Exec(Load("RwhGame") + """
            RwhGame.ExitToMenu();
            for (int i = 0; i < 300; i++) { await Rwh.WaitFrames(10); if (Current.ProgramState == ProgramState.Entry && Current.Game == null && !LongEventHandler.ShouldWaitForEvent) break; }
            Console.WriteLine($"{Current.ProgramState}|{Current.Game == null}|{UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}");
            """, 120);
        Cli.Equal("Entry|True|Entry\n", Game.Out2(menu), "ExitToMenu reaches the entry scene without a game");
        var loaded = await Game.Exec(Load("RwhGame", "RwhTime") + """
            var m = await RwhGame.Load("rwh-lib-a");
            string mb = m.Biome.defName, mg = m.generatorDef?.defName; int mt = m.listerThings.AllThings.Count(); string ms = Find.TickManager.CurTimeSpeed.ToString();
            var newest = await RwhGame.Load();
            int t0 = Find.TickManager.TicksGame; await Rwh.WaitFrames(120);
            Console.WriteLine($"{mb}|{mg}|{mt}|{ms}|{newest.Biome.defName}|{Find.TickManager.TicksGame == t0}");
            string msg; try { RwhGame.Load("no-such-save"); msg = "no throw"; } catch (ArgumentException e) { msg = e.Message; }
            Console.WriteLine(msg.Contains("No save named 'no-such-save'") && msg.Contains("rwh-lib-b") ? "sync-arg" : msg);
            """, 300);
        var ll = Game.Out2(loaded).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Cli.Equal("RwhBarren|RwhFlat|0|Paused|RwhBarren|True", ll[0], "Load restores a Flat save with its barren biome and no plants, paused with no tick passing afterwards; Load() takes the newest save, also Flat");
        Cli.Equal("sync-arg", ll[1], "Load of an unknown save throws synchronously and lists the saves");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Game.Audit(n);
    }

    // ---------------------------------------------------------------- RwhPawns
    // scenario: lib/pawns
    // summary: RwhPawns: Spawn/Get/Info/Heal/SetWork against vanilla state; NextJob queries without starting; SetJob and ClearJob change the vanilla job
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.queries, m-rwh-lib.naming
    public static async Task LibPawns()
    {
        long n = await StartMapSession();
        var r = await Game.Exec(Load("RwhTime", "RwhGame", "RwhPawns", "RwhThings") + """
            var map = await RwhGame.Start();
            """ + SpawnHauler + """
            bool standable = pawn.Position.Standable(map);
            var byId = RwhPawns.Get(pawn.thingIDNumber.ToString()); var byName = RwhPawns.Get(pawn.LabelShort);
            var cooking = DefDatabase<WorkTypeDef>.GetNamed("Cooking");
            pawn.health.AddHediff(RimWorld.HediffDefOf.Cut); int before = pawn.health.hediffSet.hediffs.Count;
            RwhPawns.Heal(pawn);
            RwhPawns.SetWork(pawn, WorkTypeDefOf.Hauling, 1); RwhPawns.SetWork(pawn, cooking, 0);
            Console.WriteLine($"{pawn.Spawned}|{map.mapPawns.FreeColonistsSpawned.Count}|{RwhPawns.List().Count}|{standable}|{byId == pawn}|{byName == pawn}|{before > 0}|{pawn.health.hediffSet.hediffs.Count}|{pawn.workSettings.GetPriority(WorkTypeDefOf.Hauling)}|{pawn.workSettings.GetPriority(cooking)}|{Find.PlaySettings.useWorkPriorities}");
            string info = RwhPawns.Info(pawn), line = RwhPawns.Info(RwhPawns.List());
            string idTag = " #" + pawn.thingIDNumber;
            Console.WriteLine($"{info.Contains("job:")}|{info.Contains("hediffs: none")}|{info.Contains("Hauling=1")}|{info.Contains(idTag)}|{line.Contains(pawn.LabelShort)}|{line.Contains("job:")}");
            string msg; try { RwhPawns.Get("nobody"); msg = "no throw"; } catch (ArgumentException e) { msg = e.Message; }
            Console.WriteLine(msg.Contains("No pawn named or numbered 'nobody'") && msg.Contains(pawn.LabelShort) ? "candidates" : msg);
            """, 300);
        var l = Game.Out2(r).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Cli.Equal("True|1|1|True|True|True|True|0|1|0|True", l[0], "pawn spawned on standable ground, the only listed colonist, found by id and name, healed, work priorities set in vanilla with manual priorities on");
        Cli.Equal("True|True|True|True|True|True", l[1], "Info reports job, hediffs, work and the id in both forms");
        Cli.Equal("candidates", l[2], "Get on an unknown name throws with the candidates");
        var jobs = await Game.Exec(Load("RwhPawns", "RwhThings") + """
            var map = Current.Game.CurrentMap; var pawn = RwhPawns.List().First(p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling));
            var steel = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(4, 0, 0), 50);
            var none = RwhPawns.NextJob<JobGiver_Haul>(pawn);
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = "lib" };
            map.zoneManager.RegisterZone(zone);
            foreach (var c in GenRadial.RadialCellsAround(map.Center, 4, true).Where(c => c.Standable(map))) zone.AddCell(c);
            var job = RwhPawns.NextJob<JobGiver_Haul>(pawn);
            string cur = pawn.jobs.curJob?.def?.defName ?? "none";
            Console.WriteLine($"{none == null}|{job?.def.defName}|{cur}|{steel.Spawned}");
            RwhPawns.SetJob(pawn, job);
            string set = pawn.jobs.curJob?.def?.defName ?? "none";
            Console.WriteLine($"{set}|{pawn.jobs.jobQueue.Count}|{pawn.jobs.curJob == job}");
            RwhPawns.ClearJob(pawn);
            Console.WriteLine($"{pawn.jobs.curJob == null}|{pawn.jobs.jobQueue.Count}");
            """, 120);
        Cli.Equal("True|HaulToCell|none|True\nHaulToCell|0|True\nTrue|0\n", Game.Out2(jobs),
            "NextJob is a pure query (null without a stockpile, HaulToCell with one, current job untouched); SetJob and ClearJob change the vanilla job");
        await EndMapSession(n);
    }

    // ---------------------------------------------------------------- RwhThings
    // scenario: lib/things
    // summary: RwhThings: Spawn overloads and rejections, Find/Get across exec and through a carry slot, Info keys, against vanilla lists
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.queries, m-rwh-lib.errors, m-rwh-lib.snapshot
    public static async Task LibThings()
    {
        long n = await StartMapSession();
        var r = await Game.Exec(Load("RwhTime", "RwhGame", "RwhPawns", "RwhThings") + """
            var map = await RwhGame.Start();
            """ + SpawnHauler + """
            var a = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(2, 0, 0), 75);
            var b = RwhThings.Spawn("WoodLog", pawn.Position + new IntVec3(-2, 0, 0), 10);
            var w = RwhThings.Spawn("Wall", pawn.Position + new IntVec3(6, 0, 0), 1, "Steel");
            string id = a.thingIDNumber.ToString();
            Console.WriteLine($"{w.Stuff == ThingDefOf.Steel}|{a.stackCount}|{a.def == ThingDefOf.Steel}|{b.def.defName}|{map.listerThings.ThingsOfDef(ThingDefOf.Steel).Count()}|{map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).Count()}|{RwhThings.Find("Steel").Count()}|{RwhThings.Find(def: ThingDefOf.WoodLog).Count()}|{object.ReferenceEquals(RwhThings.Get(a.thingIDNumber), a)}");
            string info = RwhThings.Info(a); string idTag = "#" + a.thingIDNumber; string posTag = "pos=" + a.Position;
            Console.WriteLine($"{info.Contains(idTag)}|{info.Contains("count=75")}|{info.Contains("spawned=True")}|{info.Contains("forbidden=False")}|{info.Contains("reserved=-")}|{info.Contains(posTag)}");
            System.IO.File.WriteAllText("thing-id.txt", id);
            """, 300);
        var l = Game.Out2(r).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Cli.Equal("True|75|True|WoodLog|1|1|1|1|True", l[0], "both Spawn overloads and stuff land in the vanilla lister; Find filters by name and def; Get returns the same instance");
        Cli.Equal("True|True|True|True|True|True", l[1], "Info prints id, count, spawned, forbidden, reserved and position");
        var rejected = await Game.Exec(Load("RwhThings") + """
            string Count() { try { RwhThings.Spawn(ThingDefOf.Steel, Current.Game.CurrentMap.Center, 76); return "no throw"; } catch (ArgumentException e) { return e.Message; } }
            string Def() { try { RwhThings.Spawn("Steeel", Current.Game.CurrentMap.Center); return "no throw"; } catch (ArgumentException e) { return e.Message; } }
            string PawnDef() { try { RwhThings.Spawn("Human", Current.Game.CurrentMap.Center); return "no throw"; } catch (ArgumentException e) { return e.Message; } }
            string Get() { try { RwhThings.Get(12345678); return "no throw"; } catch (ArgumentException e) { return e.Message; } }
            Console.WriteLine($"{Count().Contains("stack limit 75")}|{Def().Contains("Steel")}|{PawnDef().Contains("RwhPawns.Spawn")}|{Get().Contains("#12345678")}");
            """, 120);
        Cli.Equal("True|True|True|True\n", Game.Out2(rejected), "count over the stack limit, unknown def, pawn def and unknown id all throw with a pointed message");
        var found = await Game.Exec(Load("RwhTime", "RwhPawns", "RwhThings", "RwhSnapshot") + """
            var map = Current.Game.CurrentMap; int id = int.Parse(System.IO.File.ReadAllText("thing-id.txt"));
            var stack = RwhThings.Find("Steel").Single(); var pawn = map.mapPawns.FreeColonistsSpawned[0];
            RwhThings.Remove(RwhThings.Find("WoodLog").Single());   // one haulable only, so the first carry is the stack
            var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = "lib" };
            map.zoneManager.RegisterZone(zone);
            foreach (var c in GenRadial.RadialCellsAround(map.Center, 4, true).Where(c => c.Standable(map))) zone.AddCell(c);
            RwhPawns.SetWork(pawn, WorkTypeDefOf.Hauling, 1);
            var before = RwhSnapshot.Take();
            var r = await RwhTime.Play(6000, until: () => pawn.carryTracker.CarriedThing != null);
            var carried = pawn.carryTracker.CarriedThing; int cid = carried?.thingIDNumber ?? 0;
            var changes = RwhSnapshot.Diff(before).Where(c => c.Id == cid).ToList();
            var c0 = changes.Count > 0 ? changes[0] : null;
            var original = RwhSnapshot.Diff(before).Where(c => c.Id == id).ToList();
            Console.WriteLine($"get={RwhThings.Get(cid) == carried}|whole={carried == stack}|count={carried?.stackCount}|reached={r.Reached}|kind={c0?.Kind}|to={c0?.To}|ispawn={c0?.IsPawn}|held={RwhThings.Held().Contains(carried)}|holder={carried?.ParentHolder == pawn.carryTracker}|original={original.Count}:{(original.Count > 0 ? original[0].Kind.ToString() + " " + original[0].From + ">" + original[0].To : "")}|spawned={carried?.Spawned}");
            """, 120);
        // The pawn may carry the whole stack (Holder change) or a split of it (Added piece plus Count change on the remainder).
        var f = Game.Out2(found).Trim().Split('|').Select(x => x.Split('=')).ToDictionary(x => x[0], x => x[1]);
        Cli.Check(f["get"] == "True" && f["reached"] == "True" && f["spawned"] == "False" && f["held"] == "True" && f["holder"] == "True",
            "a stack found by cell and id across exec is still found by id once carried, inside Held and in the vanilla carry slot", Game.Out2(found));
        bool whole = f["whole"] == "True";
        Cli.Check(whole ? f["kind"] == "Holder" && f["to"] == "#" + new string(f["to"].Where(char.IsDigit).ToArray()) && f["original"] == "1:Holder map>#" + new string(f["to"].Where(char.IsDigit).ToArray())
                        : f["kind"] == "Added" && f["original"].StartsWith("1:Count 75>") && int.Parse(f["count"]) < 75,
            whole ? "Diff reports the carried stack as a Holder change from map to the pawn"
                  : "Diff reports a split carry as an Added piece and a Count change on the remainder", Game.Out2(found));
        await EndMapSession(n);
    }

    // ---------------------------------------------------------------- RwhSnapshot
    // scenario: lib/snapshot
    // summary: RwhSnapshot: every ChangeKind against vanilla state, one Change per thing, IsPawn filter, empty Diff without changes
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.snapshot, m-rwh-lib.queries
    public static async Task LibSnapshot()
    {
        long n = await StartMapSession();
        var r = await Game.Exec(Load("RwhTime", "RwhGame", "RwhPawns", "RwhThings", "RwhSnapshot") + "using Verse.AI;\n" + """
            var map = await RwhGame.Start(); var pawn = RwhPawns.Spawn();
            var kept = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(2, 0, 0), 50);
            var gone = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(3, 0, 0), 10);
            var flagged = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(4, 0, 0), 10);
            var relocated = RwhThings.Spawn(ThingDefOf.ComponentIndustrial, pawn.Position + new IntVec3(5, 0, 0), 5);
            var before = RwhSnapshot.Take();
            var added = RwhThings.Spawn(ThingDefOf.Silver, pawn.Position + new IntVec3(-2, 0, 0), 25);
            RwhThings.Remove(gone);
            kept.stackCount = 20;
            ForbidUtility.SetForbidden(flagged, true);
            relocated.DeSpawn(); GenSpawn.Spawn(relocated, pawn.Position + new IntVec3(-5, 0, 0), map);
            pawn.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Goto, pawn.Position + new IntVec3(8, 0, 0)), JobCondition.InterruptOptional);
            await RwhTime.Step(30);
            foreach (var c in RwhSnapshot.Diff(before).OrderBy(c => c.Id)) Console.WriteLine($"1|{c.Def}|{c.Id}|{c.Kind}|{c.From}|{c.To}|{c.IsPawn}|{c.Id == kept.thingIDNumber}");
            var before2 = RwhSnapshot.Take();
            HealthUtility.DamageUntilDowned(pawn);
            foreach (var c in RwhSnapshot.Diff(before2).OrderBy(c => c.Id)) Console.WriteLine($"2|{c.Def}|{c.Id}|{c.Kind}|{c.From}|{c.To}|{c.IsPawn}|False");
            // Downing may leave blood on the ground: count the five things this script placed, not everything that exists afterwards.
            int[] things = [added.thingIDNumber, gone.thingIDNumber, kept.thingIDNumber, flagged.thingIDNumber, relocated.thingIDNumber];
            Console.WriteLine($"empty={RwhSnapshot.Diff(RwhSnapshot.Take()).Count == 0}|nonpawn={RwhSnapshot.Diff(before).Count(c => things.Contains(c.Id))}|pawn={RwhSnapshot.Diff(before).Count(c => c.IsPawn)}|{pawn.Downed}|{flagged.IsForbidden(Faction.OfPlayer)}|{gone.Destroyed}");
            """, 300);
        var l = Game.Out2(r).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var rows = l.Take(l.Length - 1).Select(x => x.Split('|')).ToList();
        string[] Row(string phase, string kind, string def) => rows.SingleOrDefault(x => x[0] == phase && x[3] == kind && x[1] == def) ?? [];
        string All() => string.Join(" / ", l);
        Cli.Check(Row("1", "Added", "Silver")[^2] == "False", "Silver spawn is Added, not a pawn", All());
        Cli.Check(Row("1", "Removed", "Steel")[^2] == "False", "the destroyed stack is Removed, one entry, not a pawn", All());
        var count = Row("1", "Count", "Steel");
        Cli.Check(count.Length == 8 && count[4] == "50" && count[5] == "20" && count[7] == "True", "stackCount change is Count 50 -> 20 on the kept stack", All());
        var forbidden = Row("1", "Forbidden", "Steel");
        Cli.Check(forbidden.Length == 8 && forbidden[4] == "False" && forbidden[5] == "True", "SetForbidden is a Forbidden change", All());
        var moved = Row("1", "Moved", "ComponentIndustrial");
        Cli.Check(moved.Length == 8 && moved[6] == "False" && moved[4] != moved[5], "a respawned stack is Moved, not a pawn", All());
        var job = Row("1", "Job", "Human");
        Cli.Check(job.Length == 8 && job[4] == "-" && job[5] == "Goto", "job switch is a Job change", All());
        var down = Row("2", "Downed", "Human");
        Cli.Check(down.Length == 8 && down[4] == "False" && down[5] == "True", "downing is a Downed change", All());
        Cli.Equal("empty=True|nonpawn=5|pawn=1|True|True|True", l[^1], "Diff is empty without changes, counts five changes of the placed things and one pawn change, and vanilla agrees");
        await EndMapSession(n);
    }

    // ---------------------------------------------------------------- loading
    // scenario: lib/load
    // summary: each module loads by explicit #load from the project root, from a --file in a subdirectory and twice; lib errors keep file lines
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.loading, m-rwh-lib.independence, m-rwh-lib.reference
    public static async Task LibLoad()
    {
        await Game.Mount(Manifest(600));
        foreach (string m in new[] { "RwhTime", "RwhGame", "RwhPawns", "RwhThings", "RwhSnapshot", "RwhInput", "RwhScreen" }) Cli.Check(Stand.Exists(Lib + m + ".csx"), $"init installed lib/{m}.csx");
        var run = await Game.Run();
        long n = Game.Number(run);
        var all = await Game.Exec(Load("RwhTime", "RwhGame", "RwhPawns", "RwhThings", "RwhSnapshot", "RwhInput", "RwhScreen") + """
            Console.WriteLine($"{typeof(RwhTime).Name}{typeof(RwhGame).Name}{typeof(RwhPawns).Name}{typeof(RwhThings).Name}{typeof(RwhSnapshot).Name}{typeof(RwhInput).Name}{typeof(RwhScreen).Name}|{typeof(RwhSnapshot.Change).Name}|{typeof(RwhGame.MapKind).Name}|{typeof(RwhTime).Namespace == null}|{typeof(RwhTime.Result).Name}|{typeof(RwhSnapshot.Token).Name}|{typeof(RwhSnapshot.ChangeKind).Name}");
            """, 120);
        Cli.Equal("RwhTimeRwhGameRwhPawnsRwhThingsRwhSnapshotRwhInputRwhScreen|Change|MapKind|True|Result|Token|ChangeKind\n", Game.Out2(all),
            "all seven modules load from the project root; auxiliary types nest and nothing enters a namespace");
        Stand.Write("sub/loaded.csx", "#load \"../.agents/skills/rwh/lib/RwhTime.csx\"\n#load \"../.agents/skills/rwh/lib/RwhTime.csx\"\nConsole.WriteLine(typeof(RwhTime).Name);\n");
        var sub = await Cli.CallIn(Stand.At("sub"), "exec", "--file", "loaded.csx");
        Cli.Equal("RwhTime\n", Game.Out2(sub), "a --file in a subdirectory loads a module twice through ../ without a cycle or duplicate");
        Stand.Write("sub/broken.csx", "#load \"../.agents/skills/rwh/lib/RwhTime.csx\"\n\nRwhTime.NoSuchMember();\n");
        var err = await Cli.Fail("COMPILE_ERROR", "exec", "--file", Stand.At("sub/broken.csx"));
        Cli.Check(((string?)err["message"])?.Contains("broken.csx(3,9): error CS0117") == true, "the diagnostic names the script file and its own line, not a shifted one", err["message"]);
        var missing = await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \".agents/skills/rwh/lib/RwhNope.csx\"\nConsole.WriteLine(1);");
        Cli.Check(((string?)missing["message"])?.Contains("RwhNope.csx") == true, "an unknown module path is reported with the inclusion site", missing["message"]);
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Game.Audit(n);
    }

    // ---------------------------------------------------------------- headless rendering
    // scenario: lib/input
    // summary: RwhInput and RwhScreen.Shot propagate CAPABILITY_UNAVAILABLE under -Headless; Jump returns without error
    // requires: cli sandbox game
    // timeout: 600
    // verifies: m-rwh-lib.errors, m-rwh-lib.verification
    public static async Task LibInput()
    {
        await Game.Mount(Manifest(600));
        var run = await Game.Run();
        long n = Game.Number(run);
        await Game.Exec(Load("RwhGame") + "await RwhGame.Start();", 300);
        foreach (var (code, name) in new[] { ("await RwhInput.Click(Current.Game.CurrentMap.Center);", "Click"), ("await RwhInput.Drag(Current.Game.CurrentMap.Center, Current.Game.CurrentMap.Center + new IntVec3(1,0,0));", "Drag"), ("await RwhInput.Hover(Current.Game.CurrentMap.Center);", "Hover"), ("await RwhScreen.Shot(Current.Game.CurrentMap.Center);", "Shot") })
        {
            var r = await Game.ExecFail("CAPABILITY_UNAVAILABLE", Load("RwhInput", "RwhScreen") + code, 60);
            Cli.Check(r["error"] != null, $"RwhInput/RwhScreen {name} propagates the kernel code under -Headless", r["error"]);
        }
        var jump = await Game.Exec(Load("RwhScreen") + """
            var map = Current.Game.CurrentMap; RwhScreen.Jump(map.Center); await Rwh.WaitFrames(2);
            Console.WriteLine($"{Find.CameraDriver != null}|{Current.Game.CurrentMap == map}|{(int)Find.CameraDriver.CurrentZoom >= 0}");
            """, 60);
        Cli.Equal("True|True|True\n", Game.Out2(jump), "Jump returns without error and leaves the map current");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Game.Audit(n);
    }
}
