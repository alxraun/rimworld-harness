static class RwhSnapshot
{
    public enum ChangeKind { Added, Removed, Moved, Count, Holder, Forbidden, Job, Downed }

    public record Change(int Id, string Def, ChangeKind Kind, string From, string To, bool IsPawn)
    {
        public override string ToString() => $"{(IsPawn ? "pawn " : "")}{Def} #{Id} {Kind}: {From} -> {To}";
    }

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

    public static Token Take() => new() { Entries = Read() };

    public static IReadOnlyList<Change> Diff(Token before)
    {
        var after = Read(); var changes = new List<Change>();
        foreach (var (id, was) in before.Entries)
        {
            if (!after.TryGetValue(id, out var now)) { changes.Add(new Change(id, was.Def, ChangeKind.Removed, was.Pos, null, was.IsPawn)); continue; }
            ChangeKind? kind = null; string from = null, to = null;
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
