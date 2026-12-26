static class RwhThings
{
    static Map Map => Current.Game.CurrentMap;

    public static Thing Spawn(ThingDef def, IntVec3 cell, int count = 1, ThingDef stuff = null, Rot4? rotation = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (count > def.stackLimit) throw new ArgumentException($"{count} exceeds the stack limit {def.stackLimit} of {def.defName}; spawn several stacks.");
        var thing = ThingMaker.MakeThing(def, stuff);
        thing.stackCount = count;
        return GenSpawn.Spawn(thing, cell, Map, rotation ?? Rot4.North);
    }

    public static Thing Spawn(string defName, IntVec3 cell, int count = 1, string stuff = null, Rot4? rotation = null)
    {
        var def = Resolve(defName);
        return Spawn(def, cell, count, stuff == null ? null : DefDatabase<ThingDef>.GetNamed(stuff), rotation);
    }

    static ThingDef Resolve(string defName)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        if (def == null)
        {
            var close = DefDatabase<ThingDef>.AllDefs.Select(d => d.defName)
                .OrderBy(n => Distance(n, defName)).ThenBy(n => n).Take(5);
            throw new ArgumentException($"No ThingDef '{defName}'. Close: {string.Join(", ", close)}");
        }
        if (def.race != null) throw new ArgumentException($"'{defName}' is a pawn def; use RwhPawns.Spawn.");
        return def;
    }

    static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = row[0]; row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cur = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = cur;
            }
        }
        return row[b.Length];
    }

    public static void Remove(Thing thing) => thing.Destroy();

    public static IEnumerable<Thing> Find(string defName = null, IntVec3? cell = null, ThingDef def = null) =>
        Map.listerThings.AllThings.Where(t => (def == null || t.def == def) && (defName == null || t.def.defName == defName) && (cell == null || t.Position == cell));

    public static Thing Get(int thingId)
    {
        var hit = Map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == thingId);
        if (hit != null) return hit;
        foreach (var thing in Held()) if (thing.thingIDNumber == thingId) return thing;
        throw new ArgumentException($"No thing #{thingId} on the current map or in a container.");
    }

    public static IEnumerable<Thing> Held()
    {
        foreach (var pawn in Map.mapPawns.AllPawnsSpawned)
        {
            foreach (var t in pawn.inventory.innerContainer) yield return t;
            foreach (var t in pawn.carryTracker.innerContainer) yield return t;
        }
        foreach (var holder in Map.listerThings.AllThings.OfType<IThingHolder>())
        {
            var owner = holder.GetDirectlyHeldThings();
            if (owner == null) continue;
            foreach (var t in owner) yield return t;
        }
    }

    public static string Info(Thing thing)
    {
        string holder = "-";
        if (!thing.Spawned)
        {
            IThingHolder h = thing.ParentHolder;
            while (h != null && h is not Thing) h = h.ParentHolder;
            holder = h is Thing t ? t.LabelShort + " #" + t.thingIDNumber : thing.ParentHolder?.ToString() ?? "-";
        }
        var reservers = new HashSet<Pawn>();
        if (thing.Spawned) Map.reservationManager.ReserversOf(thing, reservers);
        string reserved = reservers.Count == 0 ? "-" : string.Join(",", reservers.Select(p => p.LabelShort));
        string stuff = thing.Stuff?.defName ?? "-";
        return $"{thing.def.defName} #{thing.thingIDNumber} stuff={stuff} count={thing.stackCount} pos={thing.PositionHeld} rot={thing.Rotation} spawned={thing.Spawned} holder={holder} forbidden={thing.IsForbidden(Faction.OfPlayer)} reserved={reserved}";
    }
}
