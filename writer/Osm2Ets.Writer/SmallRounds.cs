// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Kleine Kreisverkehre mit drei Straßen. Mit einem Radius von 7 bis 13 m passt kein Prefab auf die einzelnen Einmündungen des Rings
/// (jede braucht mehr Platz, als bis zur nächsten bleibt): Der Ring lag als enge Schleife ohne Anschluss da, die Straßen endeten davor.
/// Dafür gibt es bei SCS einen fertigen Kreisverkehr mit 22 m Durchmesser. Der Ring wird durch einen Knoten in seiner Mitte ersetzt, an dem
/// die Straßen zusammenlaufen; dort sitzt das Prefab. Feld- und Fußwege und Zufahrten enden am Rand.
/// Ebenso ein Kreisverkehr mit vier Straßen und einem Radius bis 17 m: Dort sitzt der mit 40 m Durchmesser.
/// Größere Kreisverkehre behalten ihren Ring (<see cref="OneWayForks"/>). Aus: OSM2ETS_NO_SMALL_ROUNDS=1.
/// </summary>
public static class SmallRounds
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SMALL_ROUNDS") != "1";
    /// <summary>Drei Arme (0 und 2 gegenüber, 1 quer), je 18,6 m ab der Mitte.</summary>
    public static readonly Junctions.Def Tee = new(new("un_14099", "/prefab2/round_temp/un/un_round_1-1_t_1-1_22m.ppd", "default", "asp_rough_05"), [0, 2], [1]);
    /// <summary>Vier Arme (0 und 2, 1 und 3 gegenüber), je 36 m ab der Mitte.</summary>
    public static readonly Junctions.Def Cross = new(new("un_14001", "/prefab2/round_temp/un/un_round_1-1_x_1-1_40m.ppd", "default", "asp_rough_05"), [0, 2], [1, 3]);
    public static bool Is(Junctions.Def d) => d == Tee || d == Cross;
    /// <summary>Radius (m) der Mittellinie eines solchen Rings; so weit reichen die Arme des Prefabs; so viel Straße bleibt dahinter mindestens (die
    /// halbe nächste Kreuzung und etwas davor); Außenrand und wie weit die übrigen Wege darunter reichen.</summary>
    public const float CrossMin = 10.5f, CrossMax = 17, CrossReach = 36, CrossRoom = 14, CrossRim = 20.5f, CrossUnder = 18.3f;
    /// <summary>Radius (m) der Mittellinie des Rings, größte Abweichung (m) von einem Kreis.</summary>
    public const float MinRadius = 7, MaxRadius = 13, Round = 1.5f;
    /// <summary>Größte Abweichung (Grad) eines Arms von seiner Richtung im Prefab.</summary>
    public const float MaxDeg = 35;
    /// <summary>Außenrand (m ab der Mitte) des Prefabs: bis dorthin reichen die übrigen Wege.</summary>
    public const float Rim = 11.5f;

    /// <summary>Ist der dritte Arm kürzer als so viel (m, ab der Mitte), dreht sich das Prefab bis zu so viel Grad nach ihm.</summary>
    public const float SideShort = 80, SideTurn = 8;
    /// <summary>Übergang des dritten Arms zur schmalen Straße in zwei Stücken zu 15 m (je Seite 4,8 → 3,7 → 2,4 m, wie der Arm und wie ger4); Knoten 0 =
    /// breites Ende. Der deutsche Übergang <see cref="Junctions.MinimTrans"/> ist am breiten Ende je Seite 0,5 m breiter als der Arm.</summary>
    public static readonly Interchanges.PrefabDef TransWide = new("un_1403j", "/prefab2/fork_temp/un/un_fork_1-1_trans_1-1_narrow_15m.ppd", "default", "asp_rough_05"),
        TransSlim = new("un_1403k", "/prefab2/fork_temp/un/un_fork_1-1_narrow_trans_1-1_minim_15m.ppd", "default", "asp_rough_05");
    /// <summary>Länge (m) beider Stücke; so viel Straße bleibt dahinter mindestens; so weit rückt die nächste Kreuzung dafür höchstens weg.</summary>
    public const float TransLength = 30, TransRest = 1.4f, TransRoom = 32, TransMove = 7;
    public static bool WideFirst(Interchanges.PrefabDef t) => t.Unit == TransWide.Unit || t.Unit == TransSlim.Unit;
    /// <summary>Knoten der gebauten Kreisverkehre.</summary>
    public static readonly HashSet<long> Nodes = [];
    /// <summary>Wege, die am Rand enden (Ende am früheren Ring).</summary>
    public static readonly List<(RoadEntry R, bool AtStart)> Rest = [];

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
    static float Between(Vector2 a, Vector2 b) => MathF.Acos(Math.Clamp(Vector2.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    /// <summary>Ringe ersetzen; vor dem Lösen der Feldwege und vor <see cref="Junctions.Find"/>.</summary>
    public static int Prepare(List<RoadEntry> roads)
    {
        Nodes.Clear(); Rest.Clear();
        if (!Enabled) return 0;
        var ring = roads.Where(r => r.Points.Count >= 2 && r.Runs.All(x => x.Roundabout == true)).ToList();
        int n = 0;
        while (ring.Count > 0)
        {
            // zusammenhängende Stücke eines Rings
            var part = new List<RoadEntry> { ring[0] }; ring.RemoveAt(0);
            var ids = new HashSet<long>();
            void Ids(RoadEntry r) { foreach (var e in new[] { r.Start, r.End }) if (e is { Kind: "node", OsmNode: long id }) ids.Add(id); }
            Ids(part[0]);
            for (bool more = true; more;)
            {
                more = false;
                foreach (var r in ring.Where(r => r.Start?.OsmNode is long a && ids.Contains(a) || r.End?.OsmNode is long b && ids.Contains(b)).ToList()) { part.Add(r); ring.Remove(r); Ids(r); more = true; }
            }
            // Kreis durch die Punkte: Mittel über gleich lange Schritte
            var pts = new List<(Vector2 P, float W)>(); double y = 0;
            foreach (var r in part)
                for (int i = 1; i < r.Points.Count; i++) { var a = P(r.Points[i - 1]); var b = P(r.Points[i]); pts.Add(((a + b) / 2, Vector2.Distance(a, b))); y += r.Points[i][1] * Vector2.Distance(a, b); }
            float len = pts.Sum(q => q.W); if (len < 1) continue;
            var c = pts.Aggregate(Vector2.Zero, (s, q) => s + q.P * q.W) / len; y /= len;
            var all = part.SelectMany(r => r.Points).Select(P).ToList();
            float rad = all.Average(q => Vector2.Distance(q, c));
            if (rad is < MinRadius or > CrossMax || all.Any(q => MathF.Abs(Vector2.Distance(q, c) - rad) > Round) || len < 1.7f * MathF.PI * rad) continue;
            // Straßen daran: drei in beide Richtungen, zwei davon gegenüber
            var ends = roads.Where(r => !part.Contains(r) && r.Points.Count >= 2).SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) })
                .Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: long id } && ids.Contains(id)).ToList();
            bool Street((RoadEntry R, bool AtStart) e) => !Run(e).Oneway && !e.R.Closed && !Junctions.IsMinorWay(Run(e)) && Run(e).Highway != "service" && Interchanges.ArcLengthOf(e.R) > 20;
            var arms = ends.Where(Street).ToList();
            if (arms.Select(a => a.R).Distinct().Count() != arms.Count) continue;
            if (arms.Count == 4 ? !Four(arms, c, rad) : arms.Count != 3 || rad > MaxRadius) continue;
            bool cross = arms.Count == 4; float rim = cross ? CrossRim : Rim;
            var dir = arms.Select(e => Vector2.Normalize(P(e.R.Points[e.AtStart ? 0 : ^1]) - c)).ToArray();
            int side = cross ? 0 : Enumerable.Range(0, 3).MaxBy(i => Between(dir[(i + 1) % 3], dir[(i + 2) % 3]));
            var main = dir[(side + 1) % 3] - dir[(side + 2) % 3];
            if (!cross && (main.LengthSquared() < 1 || Between(dir[(side + 1) % 3], dir[(side + 2) % 3]) < 180 - 2 * MaxDeg || MathF.Abs(90 - Between(dir[side], Vector2.Normalize(main))) > MaxDeg)) continue;
            long node = arms[side].AtStart ? arms[side].R.Start!.OsmNode!.Value : arms[side].R.End!.OsmNode!.Value;
            foreach (var e in arms)
            {
                var q = new[] { c.X, y, c.Y }; var info = new EndInfo { Kind = "node", OsmNode = node };
                if (e.AtStart) { e.R.Points.Insert(0, q); foreach (var (x, i) in e.R.Runs.Select((x, i) => (x, i))) { if (i > 0) x.From++; x.To++; } e.R.Start = info; }
                else { e.R.Points.Add(q); e.R.Runs[^1].To++; e.R.End = info; }
                e.R.LengthM = Interchanges.ArcLengthOf(e.R);
            }
            foreach (var e in ends.Where(e => !arms.Contains(e)))
            {
                float need = rim - Vector2.Distance(P(e.R.Points[e.AtStart ? 0 : ^1]), c);
                if (need > 0.2f && Interchanges.ArcLengthOf(e.R) > need + 2) Overlaps.CutEnd(e.R, e.AtStart, need);
                var info = new EndInfo { Kind = "trimmed", OsmNode = node };
                if (e.AtStart) e.R.Start = info; else e.R.End = info;
                Rest.Add(e);
            }
            foreach (var r in part) roads.Remove(r);
            Nodes.Add(node); n++;
        }
        return n;
    }

    /// <summary>Vier Straßen ungefähr im rechten Winkel, alle lang genug für die Arme von <see cref="Cross"/>?</summary>
    static bool Four(List<(RoadEntry R, bool AtStart)> arms, Vector2 c, float rad)
    {
        if (rad < CrossMin || arms.Any(e => Interchanges.ArcLengthOf(e.R) + rad < CrossReach + CrossRoom)) return false;
        var a = arms.Select(e => P(e.R.Points[e.AtStart ? 0 : ^1]) - c).Select(v => MathF.Atan2(v.Y, v.X) * 180 / MathF.PI).Order().ToArray();
        return Enumerable.Range(0, 4).All(i => MathF.Abs((i == 3 ? a[0] + 360 : a[i + 1]) - a[i] - 90) <= MaxDeg);
    }

    /// <summary>So weit (m) von der Mitte enden die übrigen Wege unter der Fahrbahn (ihr Rand liegt bei 10,7 m, auch die Ecken eines 4,5 m breiten Wegs
    /// sind damit bedeckt), so viel (m) tiefer als sie.</summary>
    public const float Under = 9.3f, UnderDrop = 0.08f;

    /// <summary>Die übrigen Wege am Kreisverkehr (das Prefab hat für sie keinen Arm) bis unter seinen Rand führen, wenn es steht.</summary>
    public static int ReachUnder(List<RoadEntry> roads, List<Junctions.Plan> plans)
    {
        int n = 0;
        foreach (var p in plans.Where(p => Is(p.Def) && p.NodePos is { Length: >= 3 }))
        {
            float under = p.Def == Cross ? CrossUnder : Under, rim = p.Def == Cross ? CrossRim : Rim;
            // die Mitte liegt zwischen den beiden Knoten, die am weitesten auseinander sind
            var np = p.NodePos; var (a, b) = new[] { (np[0], np[1]), (np[1], np[2]), (np[0], np[2]) }.MaxBy(x => Vector3.Distance(x.Item1, x.Item2)); var mid = (a + b) / 2; Vector2 c = new(mid.X, mid.Z);
            // nach dem Knoten am Ende (nicht nach Rest: ein Weg kann inzwischen an einer anderen Kreuzung geteilt sein)
            foreach (var (r, atStart) in roads.Where(r => r.Points.Count >= 2).SelectMany(r => new[] { (r, true), (r, false) }).ToList())
            {
                if ((atStart ? r.Start : r.End) is not { Kind: "trimmed" } info || info.OsmNode != p.OsmNode) continue;
                var end = P(atStart ? r.Points[0] : r.Points[^1]); if (Vector2.Distance(end, c) is var off && (off < under || off > rim + 8)) continue;
                // zur Mitte hin, damit beide Ecken unter ihr liegen
                var q = c + Vector2.Normalize(end - c) * under; double y = mid.Y - UnderDrop;
                if (atStart) r.Points[0] = [q.X, y, q.Y]; else r.Points[^1] = [q.X, y, q.Y];
                r.LengthM = Interchanges.ArcLengthOf(r); n++;
            }
        }
        return n;
    }

    /// <summary>Vier Arme: Die beiden wichtigeren Straßen gegenüber laufen durch.</summary>
    static Junctions.Plan CrossAt(long node, List<(RoadEntry R, bool AtStart)> list)
    {
        var v = list.Select(e => Junctions.AwayWithin(e.R, e.AtStart, CrossReach)).ToArray(); int[] by = [.. Enumerable.Range(0, 4).OrderBy(i => MathF.Atan2(v[i].Y, v[i].X))];
        int Rank(int k) => Junctions.RunRank(Run(list[by[k]])) + Junctions.RunRank(Run(list[by[k + 2]]));
        int first = Rank(0) >= Rank(1) ? 0 : 1; Junctions.Arm A(int k) => new(list[by[(first + k) % 4]].R, v[by[(first + k) % 4]]);
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]), Def = Cross, Arms = [A(0), A(2), A(1), A(3)] };
    }

    /// <summary>Kreisverkehr-Prefab an einem solchen Knoten, sonst null.</summary>
    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list)
    {
        if (!Nodes.Contains(node) || list.Count is not (3 or 4)) return null;
        if (list.Count == 4) return CrossAt(node, list);
        var v = list.Select(e => Junctions.AwayWithin(e.R, e.AtStart, 20)).ToArray();
        int side = Enumerable.Range(0, 3).MaxBy(i => Between(v[(i + 1) % 3], v[(i + 2) % 3]));
        Junctions.Arm A(int i) => new(list[i].R, v[i]);
        var p = list[side].AtStart ? list[side].R.Points[0] : list[side].R.Points[^1];
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(p), Def = Tee, Arms = [A((side + 1) % 3), A((side + 2) % 3), A(side)] };
    }
}
