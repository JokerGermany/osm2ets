// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

public static partial class Junctions
{
    /// <summary>Kreuzungen dicht hinter einer schon gesetzten nach dem kurzen Stück dazwischen einpassen (aus: OSM2ETS_NO_PAIRFIT=1).</summary>
    public static bool UsePairFit = Environment.GetEnvironmentVariable("OSM2ETS_NO_PAIRFIT") != "1";
    /// <summary>So lang (m, Luftlinie) ist das Stück zwischen beiden Prefabs höchstens.</summary>
    public const float PairReach = 32f;
    /// <summary>Radius (m), den der Bogen dazwischen haben soll: schmale Straße, zweispurige Straße.</summary>
    public const float PairNarrow = 9f, PairWide = 15f;
    /// <summary>Eingepasste Kreuzungen: Knoten, Radius vorher und nachher.</summary>
    public static readonly List<(long Node, float Was, float Now)> PairFitted = [];

    /// <summary>
    /// Zwei Kreuzungen liegen so dicht hintereinander, dass zwischen ihren Prefabs nur ein paar Meter Straße bleiben. Jede richtet sich nach ihren
    /// eigenen Armen; zeigen die beiden Knoten dann aneinander vorbei, muss das kurze Stück in einem engen S hinüber (gemessen: Radius 3 bis 6 m).
    /// Hier dreht und schiebt sich die später gesetzte Kreuzung ein wenig, bis der Bogen zum Nachbarn weit genug ist: vor allem längs ihrer
    /// durchgehenden Straße (das kostet nichts), quer und in der Drehung nur so weit, wie es die anderen Arme erlauben. Klassifizierte Straßen
    /// drehen höchstens 5° mit.
    /// </summary>
    static (float Rot, Vector2 Move) PairFit(Plan p, Vector3[] local, Func<int, Vector2> outOf, float rot0)
    {
        if (!UsePairFit || p.SnapArm >= 0 || !Fittable(p.Def)) return (rot0, default);
        var c = PlanCenter(p, local, Quaternion.Identity); int n = p.Arms.Length; var a0 = new Vector2(p.Anchor.X, p.Anchor.Z);
        static Vector2 Turn(Vector2 v, float a) { float x = MathF.Cos(a), y = MathF.Sin(a); return new(v.X * x - v.Y * y, v.X * y + v.Y * x); }
        var at = p.NodeOf.Select(k => new Vector2(local[k].X - c.X, local[k].Z - c.Z)).ToArray(); var dir = p.NodeOf.Select(k => outOf(k)).ToArray();
        var link = new (Vector2 At, Vector2 Dir, float Goal)?[n]; var heavy = new bool[n]; bool any = false;
        for (int i = 0; i < n; i++)
        {
            var r = p.Arms[i].Road; var run = StartsAt(r, p.Anchor) ? r.Runs[0] : r.Runs[^1];
            heavy[i] = run.Highway is "primary" or "secondary" or "tertiary";
            if (!PlacedEnds.TryGetValue(r, out var q) || q.Plan == p || q.Plan.NodePos.Length == 0) continue;
            int k = q.Plan.NodeOf[q.Arm]; var np = P(V(q.Plan.NodePos[k])); var o = -Vector2.Normalize(new Vector2(q.Plan.Inward[k].X, q.Plan.Inward[k].Z));
            if (Vector2.Distance(a0 + Turn(at[i], rot0), np) > PairReach || r.Runs.Any(x => x.Bridge || x.Tunnel)) continue;
            link[i] = (np, o, Driveways.Is(r) || run.Highway is "service" or "track" || p.Def == TMM || p.Def == XMM ? PairNarrow : PairWide); any = true;
        }
        if (!any) return (rot0, default);
        var axis = Vector2.Normalize(at[1] - at[0]);
        float Radius(int i, float rot, Vector2 t) => link[i] is { } l ? 1 / MathF.Max(Relax.Tightest(a0 + t + Turn(at[i], rot), Turn(dir[i], rot), l.At, -l.Dir), 1e-4f) : 1e4f;
        float Dev(int i, float rot) => ArmDev(p.Arms[i], dir[i], rot, p.Anchor);
        float Cost(float rot, float s, float q)
        {
            var u = Turn(axis, rot); var t = u * s + new Vector2(-u.Y, u.X) * q; float cost = s * s / 9 + q * q / 4 + MathF.Pow((rot - rot0) * 18 / MathF.PI, 2);
            for (int i = 0; i < n; i++)
            {
                if (link[i] is { } l) { float rad = Radius(i, rot, t); if (rad < l.Goal) cost += 6 * (l.Goal / rad - 1) * (l.Goal / rad - 1) + 2; continue; }
                float d = Dev(i, rot); if (d > MaxArmDeg && d > Dev(i, rot0) + 0.1f) return float.MaxValue;
                cost += (heavy[i] ? 3 : 1) * d * d / 150;
            }
            return cost;
        }
        float was = Enumerable.Range(0, n).Min(i => link[i] is { } l ? Radius(i, rot0, default) / l.Goal : 1e4f);
        if (was >= 1) return (rot0, default);
        bool firm = heavy.Any(x => x); float dr = (firm ? 1.25f : 2.5f) * MathF.PI / 180, dq = firm ? 0.5f : 1; int mr = firm ? 4 : 6, mq = firm ? 2 : 3;
        float basis = Cost(rot0, 0, 0); var best = (Cost: basis, Rot: rot0, S: 0f, Q: 0f);
        for (int ir = -mr; ir <= mr; ir++)
            for (int s = -8; s <= 8; s++)
                for (int iq = -mq; iq <= mq; iq++)
                    if (Cost(rot0 + ir * dr, s, iq * dq) is var k && k < best.Cost) best = (k, rot0 + ir * dr, s, iq * dq);
        var ub = Turn(axis, best.Rot); var move = ub * best.S + new Vector2(-ub.Y, ub.X) * best.Q;
        float now = Enumerable.Range(0, n).Min(i => link[i] is { } l ? Radius(i, best.Rot, move) / l.Goal : 1e4f);
        if (NodeDebug) Console.Error.WriteLine(FormattableString.Invariant($"PAIR {p.OsmNode} {p.Def.Prefab.Unit} ({a0.X:0},{a0.Y:0}) Radius {was:0.00} → {now:0.00} des Ziels, gedreht {(best.Rot - rot0) * 180 / MathF.PI:0.0}°, längs {best.S:0.0}, quer {best.Q:0.0}, Kosten {basis:0.0} → {best.Cost:0.0}"));
        if (best.Cost > basis - 0.5f || now < was * 1.15f) return (rot0, default);
        PairFitted.Add((p.OsmNode, was, now));
        return (best.Rot, move);
    }

    /// <summary>Fehlen zwischen dem dritten Arm eines kleinen Kreisverkehrs und dieser Kreuzung ein paar Meter für den Übergang zur schmalen Straße
    /// (<see cref="SmallRounds.TransRoom"/>), rückt sie längs ihrer durchgehenden Straße so weit weg.</summary>
    static Vector2 RoundRoom(Plan p, Vector3[] local, Func<int, Vector2> outOf, float rot, Vector2 move)
    {
        if (p.Def != TMM || p.SnapArm >= 0) return default;
        var c = PlanCenter(p, local, Quaternion.Identity); var a0 = new Vector2(p.Anchor.X, p.Anchor.Z) + move; float x = MathF.Cos(rot), y = MathF.Sin(rot);
        Vector2 Turn(Vector2 v) => new(v.X * x - v.Y * y, v.X * y + v.Y * x);
        for (int i = 0; i < 2; i++)
        {
            var r = p.Arms[i].Road; if (!PlacedEnds.TryGetValue(r, out var q) || q.Plan == p || q.Plan.Def != SmallRounds.Tee || q.Arm != 2 || r.Runs.Any(u => u.Bridge || u.Tunnel)) continue;
            int k = p.NodeOf[i]; var at = a0 + Turn(new(local[k].X - c.X, local[k].Z - c.Z)); var np = P(V(q.Plan.NodePos[q.Plan.NodeOf[2]]));
            float need = SmallRounds.TransRoom - Vector2.Distance(at, np);
            // die Straße auf der anderen Seite muss lang genug bleiben
            if (need is <= 0 or > SmallRounds.TransMove || Interchanges.ArcLengthOf(p.Arms[1 - i].Road) < 25 + need) return default;
            if (NodeDebug) Console.Error.WriteLine(FormattableString.Invariant($"ROOM {p.OsmNode} {need:0.0} m"));
            return -Turn(outOf(k)) * need;
        }
        return default;
    }

    static bool Fittable(Def d) => d == TR1 || d == TMINIM || d == TENTER || d == TMM || d == XMM || d == XMINIM || d == XR1 || d == FieldT;

    /// <summary>
    /// Kreuzungen, zwischen denen kein Platz für eine Straße bleibt, hängen direkt aneinander, und die später gesetzte übernimmt die Drehung der
    /// ersten. Darum zuerst die mit der wichtigeren durchgehenden Straße: Sonst richtete sich eine Kreuzung zweier Straßen nach der Zufahrt
    /// daneben, und die Hauptstraße knickte 19° ab. Die übrige Reihenfolge bleibt.
    /// </summary>
    public static List<Plan> OrderPairs(List<Plan> plans, Interchanges.PpdSource src)
    {
        ShortLinks.Clear();
        if (!UsePairFit) return plans;
        var at = new Dictionary<RoadEntry, List<int>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < plans.Count; i++)
            if (Fittable(plans[i].Def)) foreach (var a in plans[i].Arms) (at.TryGetValue(a.Road, out var l) ? l : at[a.Road] = []).Add(i);
        float Arm(Plan p)
        {
            var v = LocalNodes(p.Def, src); return Vector2.Distance(P(V(v[p.Def.Through[0]])), P(V(v[p.Def.Through[1]]))) / 2;
        }
        int Rank(Plan p) => p.Arms.Take(2).Min(a => RunRank(RunAt(a.Road, StartsAt(a.Road, p.Anchor))));
        var root = Enumerable.Range(0, plans.Count).ToArray();
        int Root(int i) { while (root[i] != i) i = root[i]; return i; }
        foreach (var (r, l) in at)
            if (l.Count == 2 && l[0] != l[1] && Interchanges.ArcLengthOf(r) < Arm(plans[l[0]]) + Arm(plans[l[1]]) + MinTail) { root[Root(l[0])] = Root(l[1]); ShortLinks.Add(r); }
        var res = plans.ToList();
        foreach (var g in Enumerable.Range(0, plans.Count).GroupBy(Root).Where(g => g.Count() > 1))
        {
            var slots = g.OrderBy(i => i).ToList(); var by = slots.OrderByDescending(i => Rank(plans[i])).ToList();
            for (int k = 0; k < slots.Count; k++) res[slots[k]] = plans[by[k]];
        }
        return res;
    }

    /// <summary>Verbindungen, an denen zwei Prefabs direkt aneinander hängen werden.</summary>
    static readonly HashSet<RoadEntry> ShortLinks = new(ReferenceEqualityComparer.Instance);
    /// <summary>So weit (Grad) dreht sich eine Kreuzung mit gerader durchgehender Straße höchstens nach solchen Seitenarmen.</summary>
    public const float LeanDeg = 6f;

    /// <summary>Hängt an einem Seitenarm gleich die nächste Kreuzung, übernimmt sie diese Drehung und mit ihr die ganze Abweichung der Seitenstraße.
    /// Dann der durchgehenden Straße einen kleinen Teil davon geben (halbe Abweichung, höchstens <see cref="LeanDeg"/>).</summary>
    static float Lean(Plan p, IReadOnlyList<ushort> nodes, Func<int, Vector2> outOf, float rot)
    {
        if (!UsePairFit || !Fittable(p.Def)) return 0;
        var off = Enumerable.Range(2, Math.Max(0, nodes.Count - 2)).Where(i => ShortLinks.Contains(p.Arms[i].Road)).Select(i => Wrap(Ang(p.Arms[i].Away) - Ang(outOf(nodes[i])) - rot)).ToList();
        float lim = LeanDeg * MathF.PI / 180;
        return off.Count == 0 ? 0 : Math.Clamp(off.Average() / 2, -lim, lim);
    }

    static readonly bool NodeDebug = Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null;
}
