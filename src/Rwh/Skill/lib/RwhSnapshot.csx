// parents: @.frostline/graph/m-rwh-lib.xml
// RwhSnapshot: what changed on the map between two moments. Load: #load ".agents/skills/rwh/lib/RwhSnapshot.csx"

/// <summary>Take before, act, Diff after. Typed results; the agent filters in LINQ.</summary>
static class RwhSnapshot
{
    public enum ChangeKind { Added, Removed, Moved, Count, Holder, Forbidden, Job, Downed }

    /// <summary>From and To hold the field that changed. IsPawn separates the ambient noise of pawn movement from the rest.</summary>
    public record Change(int Id, string Def, ChangeKind Kind, string From, string To, bool IsPawn)
    {
        public override string ToString() => $"{(IsPawn ? "pawn " : "")}{Def} #{Id} {Kind}: {From} -> {To}";
    }

    /// <summary>Opaque: only pass it to Diff. Valid for this exec.</summary>
    public sealed class Token
    {
        internal Dictionary<int, Entry> Entries = new();
    }

    internal sealed record Entry(string Def, bool IsPawn, string Pos, int Count, int Holder, bool Forbidden, string Job, bool Downed);

    static Entry Describe(Thing t, bool spawned, int holder)
    {
        string pos = spawned ? t.Position.ToString() : IntVec3.Invalid.ToString();
        bool forbidden = t.IsForbidden(Faction.OfPlayer);
        if (t is Pawn p) return new Entry(t.def.defName, true, pos, t.stackCount, holder, forbidden, p.jobs?.curJob?.def?.defName ?? "-", p.Downed);
        return new Entry(t.def.defName, false, pos, t.stackCount, holder, forbidden, "-", false);
    }

    static Dictionary<int, Entry> Read()
    {
        var map = Current.Game.CurrentMap; var state = new Dictionary<int, Entry>();
        foreach (var t in map.listerThings.AllThings) state[t.thingIDNumber] = Describe(t, true, 0);
        foreach (var pawn in map.mapPawns.AllPawnsSpawned)
        {
            foreach (var t in pawn.inventory.innerContainer) state[t.thingIDNumber] = Describe(t, false, pawn.thingIDNumber);
            foreach (var t in pawn.carryTracker.innerContainer) state[t.thingIDNumber] = Describe(t, false, pawn.thingIDNumber);
        }
        foreach (var holder in map.listerThings.AllThings.OfType<IThingHolder>())
        {
            var owner = holder.GetDirectlyHeldThings();
            if (owner == null) continue;
            foreach (var t in owner) state[t.thingIDNumber] = Describe(t, false, ((Thing)holder).thingIDNumber);
        }
        return state;
    }

    /// <summary>Spawned things, things held by pawns and buildings, and pawns of the current map.</summary>
    public static Token Take() => new() { Entries = Read() };

    /// <summary>Only what changed, start against end, one Change per thing or pawn. Empty list: nothing changed.</summary>
    public static IReadOnlyList<Change> Diff(Token before)
    {
        var after = Read(); var changes = new List<Change>();
        foreach (var (id, was) in before.Entries)
        {
            if (!after.TryGetValue(id, out var now)) { changes.Add(new Change(id, was.Def, ChangeKind.Removed, was.Pos, null, was.IsPawn)); continue; }
            ChangeKind? kind = null; string from = null, to = null;
            // One Change per entry, by priority: Holder before Moved (a hauled stack leaves the grid the moment it changes hands),
            // the decisive fields before the ambient ones (pawn movement and job switches).
            if (was.Holder != now.Holder) { kind = ChangeKind.Holder; from = was.Holder == 0 ? "map" : "#" + was.Holder; to = now.Holder == 0 ? "map" : "#" + now.Holder; }
            else if (was.Count != now.Count) { kind = ChangeKind.Count; from = was.Count.ToString(); to = now.Count.ToString(); }
            else if (was.Forbidden != now.Forbidden) { kind = ChangeKind.Forbidden; from = was.Forbidden.ToString(); to = now.Forbidden.ToString(); }
            else if (was.Downed != now.Downed) { kind = ChangeKind.Downed; from = was.Downed.ToString(); to = now.Downed.ToString(); }
            else if (was.Job != now.Job) { kind = ChangeKind.Job; from = was.Job; to = now.Job; }
            else if (was.Pos != now.Pos) { kind = ChangeKind.Moved; from = was.Pos; to = now.Pos; }
            if (kind != null) changes.Add(new Change(id, was.Def, kind.Value, from, to, was.IsPawn));
        }
        foreach (var (id, now) in after)
            if (!before.Entries.ContainsKey(id)) changes.Add(new Change(id, now.Def, ChangeKind.Added, null, now.Pos, now.IsPawn));
        return changes;
    }
}
