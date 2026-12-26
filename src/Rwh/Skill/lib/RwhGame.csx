using System.Diagnostics;
using System.IO;
using System.Reflection;
using RimWorld.Planet;
using Verse.Profile;

static class RwhGame
{
    public enum MapKind { Flat, Natural }

    const string FlatDef = "RwhFlat";
    const string BarrenBiome = "RwhBarren";

    static MapGeneratorDef EnsureFlatDef()
    {
        var def = DefDatabase<MapGeneratorDef>.GetNamedSilentFail(FlatDef);
        if (def == null) { def = new MapGeneratorDef { defName = FlatDef, genSteps = [DefDatabase<GenStepDef>.GetNamed("FindPlayerStartSpot")] }; DefDatabase<MapGeneratorDef>.Add(def); }
        return def;
    }

    static BiomeDef EnsureBarrenBiome()
    {
        var biome = DefDatabase<BiomeDef>.GetNamedSilentFail(BarrenBiome);
        if (biome != null) return biome;
        biome = (BiomeDef)typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(BiomeDefOf.TemperateForest, null);
        biome.defName = BarrenBiome; biome.label = "barren";
        biome.wildPlants = new List<BiomePlantRecord>();
        biome.animalDensity = 0f; biome.wildAnimalsCanWanderInto = false;
        foreach (var field in typeof(BiomeDef).GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Where(f => f.Name.StartsWith("cached"))) field.SetValue(biome, null);
        DefDatabase<BiomeDef>.Add(biome);
        return biome;
    }

    static Scenario BareScenario()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var vanilla = ScenarioDefOf.Crashlanded.scenario;
        var scenario = new Scenario { name = "RwhStart" };
        foreach (var name in new[] { "playerFaction", "surfaceLayer" })
            typeof(Scenario).GetField(name, flags)!.SetValue(scenario, typeof(Scenario).GetField(name, flags)!.GetValue(vanilla));
        return scenario;
    }

    static PlanetTile StartingTile()
    {
        var grid = Find.WorldGrid;
        for (int i = 0; i < grid.TilesCount; i++)
        {
            var tile = grid[new PlanetTile(i)]; var biome = tile.PrimaryBiome;
            if (biome.implemented && biome.canBuildBase && biome.extraGenSteps.Count == 0 && biome.preventGenSteps.Count == 0 && tile.Mutators.Count == 0)
                return new PlanetTile(i);
        }
        throw new InvalidOperationException("No plain surface tile on the generated world.");
    }

    static void Pause() => typeof(TickManager).GetField("curTimeSpeed", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Find.TickManager, TimeSpeed.Paused);

    static async Task<Map> UntilMapIsReady(string what, bool fixFlatBiome, Game replaced = null)
    {
        var clock = Stopwatch.StartNew(); bool settled = false; Map map = null;
        while (clock.Elapsed.TotalSeconds < 240)
        {
            if (!settled && Current.Game != null && Current.Game != replaced && Current.Game.Maps.Count > 0 && !LongEventHandler.ShouldWaitForEvent)
            {
                map = Current.Game.CurrentMap ?? Current.Game.Maps[0];
                Pause(); settled = true;
            }
            if (settled && Current.ProgramState == ProgramState.Playing && !LongEventHandler.ShouldWaitForEvent && !ScreenFader.IsFading()) break;
            await Rwh.WaitFrames(2);
        }
        if (map == null || Current.ProgramState != ProgramState.Playing || LongEventHandler.ShouldWaitForEvent || ScreenFader.IsFading())
            throw new TimeoutException($"{what} did not finish in 240 s; see Player.log.");
        await Rwh.WaitFrames(2);
        if (fixFlatBiome && map.generatorDef?.defName == FlatDef) map.TileInfo.PrimaryBiome = EnsureBarrenBiome();
        Pause();
        return map;
    }

    public static async Task<Map> Start(MapKind kind = MapKind.Flat, int? seed = null, IntVec2? size = null, bool incidents = false)
    {
        var def = kind == MapKind.Flat ? EnsureFlatDef() : MapGeneratorDefOf.Base_Player;
        var biome = kind == MapKind.Flat ? EnsureBarrenBiome() : null;
        if (Current.Game != null) { Current.Game.Dispose(); MemoryUtility.ClearAllMapsAndWorld(); }
        Game.ClearCaches();
        var scenario = BareScenario();
        var init = new GameInitData { startedFromEntry = true, mapGeneratorDef = def, mapSize = size?.x ?? 64, startingPawnCount = 0 };
        Current.ProgramState = ProgramState.Entry;
        Current.Game = new Game { InitData = init, Scenario = scenario };
        scenario.PreConfigure();
        Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
        Current.Game.World = WorldGenerator.GenerateWorld(0.05f, (seed ?? 0).ToString(),
            OverallRainfall.Normal, OverallTemperature.Normal, OverallPopulation.Normal, LandmarkDensity.Normal);
        init.startingTile = StartingTile();
        if (biome != null) Find.WorldGrid[init.startingTile].PrimaryBiome = biome;
        DebugSettings.enableStoryteller = incidents;
        PageUtility.InitGameStart();
        var map = await UntilMapIsReady("Map generation", fixFlatBiome: biome != null);
        if (kind == MapKind.Flat) foreach (var cell in map.AllCells) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
        return map;
    }

    public static Task<Map> Load(string save = null)
    {
        save ??= Saves.FirstOrDefault() ?? throw new ArgumentException("No saves in the Saves folder.");
        if (!SaveGameFilesUtility.SavedGameNamedExists(save)) throw new ArgumentException($"No save named '{save}'. Saves: " + string.Join(", ", Saves));
        EnsureFlatDef();
        return LoadAsync(save);
    }

    static async Task<Map> LoadAsync(string save)
    {
        var previous = Current.Game;
        GameDataSaveLoader.LoadGame(save);
        return await UntilMapIsReady("Loading", fixFlatBiome: true, replaced: previous);
    }

    public static void Save(string name)
    {
        Pause();
        GameDataSaveLoader.SaveGame(name);
        if (!File.Exists(GenFilePaths.FilePathForSavedGame(name))) throw new IOException($"Save '{name}' was not written; see Player.log.");
    }

    public static IReadOnlyList<string> Saves => new DirectoryInfo(GenFilePaths.SavedGamesFolderPath).GetFiles("*.rws")
        .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToList();

    public static void ExitToMenu() => GenScene.GoToMainMenu();
}
