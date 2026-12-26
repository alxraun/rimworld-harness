using System.Reflection;
using Verse.AI;

static class RwhPawns
{
    static Map Map => Current.Game.CurrentMap;

    public static IReadOnlyList<Pawn> List() => Map.mapPawns.FreeColonistsSpawned;

    public static Pawn Get(string nameOrId)
    {
        var all = Map.mapPawns.AllPawnsSpawned;
        var hits = all.Where(p => p.LabelShort == nameOrId || p.Name?.ToStringFull == nameOrId || p.thingIDNumber.ToString() == nameOrId).ToList();
        if (hits.Count == 1) return hits[0];
        string head = hits.Count == 0 ? $"No pawn named or numbered '{nameOrId}'." : $"'{nameOrId}' matches {hits.Count} pawns.";
        throw new ArgumentException(head + " Candidates: " + string.Join(", ", (hits.Count == 0 ? all : hits).Select(p => p.LabelShort + " (#" + p.thingIDNumber + ")")));
    }

    public static string Info(Pawn pawn)
    {
        var b = new System.Text.StringBuilder();
        string downed = pawn.Downed ? " downed" : "", unspawned = pawn.Spawned ? "" : " unspawned";
        b.AppendLine($"{pawn.LabelShort} #{pawn.thingIDNumber} {pawn.def.defName} at {pawn.Position}{downed}{unspawned}");
        b.AppendLine($"job: {Describe(pawn.jobs?.curJob)}  queue: {pawn.jobs?.jobQueue.Count ?? 0}");
        b.AppendLine($"carry: {Describe(pawn.carryTracker?.CarriedThing)}  inventory: {pawn.inventory?.innerContainer.Count ?? 0} items");
        if (pawn.needs?.mood != null) b.AppendLine($"mood: {pawn.needs.mood.CurLevelPercentage:P0}");
        var hediffs = pawn.health?.hediffSet.hediffs;
        b.AppendLine("hediffs: " + (hediffs == null || hediffs.Count == 0 ? "none" : string.Join(", ", hediffs.Select(h => h.def.defName))));
        var work = pawn.workSettings;
        b.Append("work: " + (work == null ? "none" : string.Join(", ", DefDatabase<WorkTypeDef>.AllDefs.Where(w => work.GetPriority(w) > 0).Select(w => w.defName + "=" + work.GetPriority(w)))));
        return b.ToString();
    }

    public static string Info(IEnumerable<Pawn> pawns) => string.Join("\n", pawns.Select(Line));

    static string Line(Pawn p)
    {
        string downed = p.Downed ? " downed" : "";
        return $"{p.LabelShort} #{p.thingIDNumber} {p.Position}{downed} job: {Describe(p.jobs?.curJob)}";
    }

    static string Describe(Thing t) => t == null ? "none" : $"{t.LabelShort} #{t.thingIDNumber} x{t.stackCount}";

    static string Describe(Job job)
    {
        if (job == null) return "none";
        var targets = new[] { job.targetA, job.targetB, job.targetC }.Where(t => t.IsValid).Select(t => t.HasThing ? t.Thing.LabelShort : t.Cell.ToString());
        return job.def.defName + "(" + string.Join(", ", targets) + ")";
    }

    public static Pawn Spawn(PawnKindDef kind = null, IntVec3 cell = default, Faction faction = null)
    {
        kind ??= PawnKindDefOf.Colonist;
        faction ??= Faction.OfPlayer;
        if (cell == default || !cell.InBounds(Map)) cell = CellFinder.RandomClosewalkCellNear(Map.Center, Map, 12, c => c.Standable(Map));
        var pawn = PawnGenerator.GeneratePawn(kind, faction);
        GenSpawn.Spawn(pawn, cell, Map);
        return pawn;
    }

    public static void Remove(Pawn pawn) => pawn.Destroy();

    public static void Heal(Pawn pawn) { pawn.health.hediffSet.Clear(); pawn.health.Notify_HediffChanged(null); }

    public static void SetWork(Pawn pawn, WorkTypeDef work, int priority)
    {
        if (pawn.workSettings == null) throw new ArgumentException($"{pawn.LabelShort} has no work settings (not a player colonist).");
        if (priority != 0 && pawn.WorkTypeIsDisabled(work))
            throw new ArgumentException($"{pawn.LabelShort} is incapable of {work.defName}: {string.Join(", ", pawn.health.hediffSet.hediffs.Select(h => h.def.defName))}");
        var settings = Find.PlaySettings;
        if (!settings.useWorkPriorities)
        {
            settings.useWorkPriorities = true;
            foreach (var other in Map.mapPawns.AllPawnsSpawned) other.workSettings?.Notify_UseWorkPrioritiesChanged();
        }
        pawn.workSettings.SetPriority(work, priority);
    }

    public static Job NextJob<TJobGiver>(Pawn pawn) where TJobGiver : ThinkNode_JobGiver, new()
    {
        var method = typeof(ThinkNode_JobGiver).GetMethod("TryGiveJob", BindingFlags.NonPublic | BindingFlags.Instance);
        return (Job)method!.Invoke(new TJobGiver(), [pawn]);
    }

    public static void SetJob(Pawn pawn, Job job)
    {
        pawn.jobs.jobQueue.Clear(pawn, false);
        pawn.jobs.StartJob(job, JobCondition.InterruptOptional);
    }

    public static void ClearJob(Pawn pawn)
    {
        pawn.jobs.jobQueue.Clear(pawn, false);
        if (pawn.jobs.curJob != null) pawn.jobs.EndCurrentJob(JobCondition.InterruptOptional, startNewJob: false);
    }
}
