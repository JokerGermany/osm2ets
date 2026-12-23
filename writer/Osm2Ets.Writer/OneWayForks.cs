// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Gabelungen und Einmündungen, an denen drei Einbahnstraßen zusammentreffen: die Zu- und Ausfahrten eines großen Kreisverkehrs, die
/// Fahrspuren daran vorbei (Bypass), Auf- und Abfahrten an einer getrennten Richtungsfahrbahn, zwei Rampen, die eine werden.
/// Ohne Prefab endete der Ast auf der anderen Fahrbahn – Navi und KI-Verkehr kommen dort nicht weiter.
/// Die Prefabs stammen aus derselben Familie (ger9 „ger road 2 narrow one way“, einspurige Äste ger2/ger2a mit der Spurmitte 2,25 m
/// links der Knotenlinie) und unterscheiden sich im Winkel; es gilt das, das am besten zu den OSM-Linien passt:
///   Y        beide Äste 30° neben dem Stamm, 16 m lang (Kreisverkehr: der Ring biegt links ab)
///   rund     Ring 25°, Zu- oder Ausfahrt 50° neben dem Stamm, 15 m lang, für kleinere Kreisverkehre gebaut
///   quer     durchgehend gerade, Ast 45°, 21 m
///   flach    durchgehend gerade, Ast 15°, 44 m; an einspurigen Rampen 24°, 46 m
/// Lage und Drehung bestimmt <see cref="RestAreas.Fit"/>. Aus: OSM2ETS_NO_ONEWAY_FORKS=1.
/// </summary>
public static class OneWayForks
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_ONEWAY_FORKS") != "1";

    /// <param name="Def">Through = Stamm und durchgehender Ast, Side = Seitenast.</param>
    /// <param name="Split">Teilung (der Stamm führt hinein) oder Einmündung (er führt heraus).</param>
    /// <param name="Lanes">Fahrstreifen des Stamms.</param>
    /// <param name="Main">Fahrstreifen des durchgehenden Asts, <paramref name="Side"/> die des Seitenasts.</param>
    /// <param name="MainDeg">Winkel der Äste gegen die Verlängerung des Stamms, von oben gesehen im Uhrzeigersinn.</param>
    /// <param name="Stem">Abstand (m) Stammknoten ↔ Schnittpunkt der Arme.</param>
    /// <param name="Length">Länge des durchgehenden Asts ab dort (m).</param>
    /// <param name="Parts">Markierungsteile, die SCS an diesem Modell einschaltet.</param>
    public sealed record Kind(Junctions.Def Def, bool Split, int Lanes, int Main, int Side, float MainDeg, float SideDeg, float Stem, float Length, params string[] Parts);

    /// <summary>So weit (m) darf ein langes Prefab längs vom OSM-Knoten abrücken – dorthin, wo beide Äste so weit auseinander liegen wie in ihm.</summary>
    public const float LongAlong = 40f;
    /// <summary>Bis zu dieser Länge (m) zählt an einem Stück bis zum schon gesetzten Nachbar-Prefab auch, wie eng der Bogen zwischen beiden wird:
    /// ein Radius von 30 m so viel wie LinkWeight m² Versatz, 15 m das Vierfache.</summary>
    public const float LinkMax = 60f, LinkWeight = 0.5f;
    /// <summary>Faktor für die Drehung gegen den Stamm: er ist die durchgehende Straße, neben ihm liegt meist die Gegenrichtung.</summary>
    public const float StemTurn = 1.7f;
    /// <summary>Linker und rechter Modellrand neben der Straßenlinie (m).</summary>
    public static Func<RunEntry, (float Left, float Right)> Edges = _ => (4, 4);
    /// <summary>Gewicht der Zu- oder Ausfahrt an einem Kreisverkehr: der Ring soll rund bleiben, sie folgt mit einem Bogen.</summary>
    public const float RingSide = 0.3f;

    static Junctions.Def D(string unit, string file, string variant, ushort stem, ushort main, ushort side) =>
        new(new(unit, $"/prefab2/fork_temp/{file}.ppd", variant, "ger_1"), [stem, main], [side]);

    public static readonly Kind[] Kinds =
    [
        // Teilungen
        new(D("ch_4202z", "ger/ger_2lane_road_joint_short_tmpl_v02", "no_lines", 0, 1, 2), true, 2, 2, 2, -30, 30, 7.2f, 10.2f, "_exit_a"),
        new(D("14bvd", "ger/ger_2lane_road_divide_short_tmpl_v03", "default", 0, 1, 2), true, 2, 2, 2, -25, 50, 8f, 7.7f),
        new(D("ch_4202n", "ger/ger_1lane_road_joint_short_tmpl_v02", "default", 0, 1, 2), true, 2, 2, 1, -30, 30, 7.2f, 10.2f),
        new(D("ch_42024", "ger/ger_2lane_1lane_road_joint_short_straight_right_tmpl", "no_lines", 0, 1, 2), true, 2, 2, 1, 0, 45, 7.2f, 14f, "_broken", "_exit"),
        new(D("ger_2i03g", "ger/ger_r2_r1_joint_mirrored", "ger_lines", 0, 1, 2), true, 2, 2, 1, 0, 15, 0, 43.7f),
        new(D("ch_42036", "ger/ger_r2_one_way_joint_straight_mirrored", "default", 0, 1, 2), true, 2, 1, 1, 0, 15, 6.5f, 38.2f),
        new(D("mod_ger_6", "ger/ger_exit_road_joint_mirrored_tmpl", "sh_ger", 0, 1, 2), true, 1, 1, 1, 0, 24, 22.1f, 23.9f),
        new(Junctions.FSPLIT with { Through = [0, 1], Side = [2] }, true, 1, 1, 1, -30, 30, 5.1f, 7.2f),
        // Einmündungen, Winkel gegen die Fahrt gesehen
        new(D("ch_42030", "ger/ger_2lane_road_joint_short_tmpl_v02_mirrored", "no_lines", 0, 2, 1), false, 2, 2, 2, 30, -30, 7.2f, 10.2f, "_exit_b"),
        new(D("14bvc", "ger/ger_2lane_road_joint_short_tmpl_v03_mirrored", "default", 1, 0, 2), false, 2, 2, 2, 25, -50, 8f, 7.7f),
        new(D("ch_4202o", "ger/ger_1lane_road_joint_short_mirrored_tmpl_v02", "default", 0, 2, 1), false, 2, 2, 1, 30, -30, 7.2f, 10.2f),
        new(D("4203r", "ger/ger_2lane_road_joint_short_straight_tmpl_mirrored", "no_lines", 1, 0, 2), false, 2, 2, 2, 0, -45, 7.3f, 13.9f),
        new(D("ch_42028", "ger/ger_2lane_1lane_road_joint_short_straight_tmpl_mirrored", "no_lines", 1, 0, 2), false, 2, 2, 1, 0, -45, 7.2f, 14f, "_broken"),
        new(D("at_2i02o", "at/at_r2_r1_joint", "no_lines", 1, 0, 2), false, 2, 2, 1, 0, -15, 0, 43.7f, "_exit_ger", "_broken_ger", "_parking_ger"),
        new(D("ch_42035", "ger/ger_r2_one_way_joint_straight", "default", 1, 0, 2), false, 2, 1, 1, 0, -15, 6.5f, 38.2f),
        new(D("mod_ger_7", "ger/ger_exit_road_joint_tmpl", "sh_ger", 1, 0, 2), false, 1, 1, 1, 0, -24, 22.2f, 23.8f),
        new(Junctions.FJOIN with { Through = [2, 1], Side = [0] }, false, 1, 1, 1, 30, -30, 5.1f, 7.2f),
        new(D("ch_4201s", "ger/ger_2lane_1lane_road_joint_short_straight_left_tmpl", "no_lines", 0, 1, 2), false, 2, 2, 1, 0, 45, 7.2f, 14f),
    ];

    static readonly Dictionary<Junctions.Def, Kind> ByDef = Kinds.ToDictionary(k => k.Def);
    public static Kind? KindOf(Junctions.Def d) => ByDef.GetValueOrDefault(d);
    public static bool Is(Junctions.Def d) => ByDef.ContainsKey(d);

    /// <summary>Knoten, an denen ein solches Prefab vorgesehen ist: dort behält jede Straße ihren eigenen Versatz (<see cref="LaneCentering"/>) und
    /// weicht der anderen nicht aus (<see cref="ParallelClearance"/>).</summary>
    public static readonly HashSet<long> Nodes = [];
    /// <summary>So weit (m) vom Knoten gehören zwei Straßen zu derselben Gabel.</summary>
    public const float Apart = 60f;
    /// <summary>Größte Abweichung eines Asts von der Richtung im Prefab (Grad).</summary>
    public const float MaxDeg = 40f;

    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
    static int Lanes(RunEntry x) => Math.Clamp(x.Lanes ?? 1, 1, 2);
    static int Stem(RunEntry x) => Link(x) ? 1 : Lanes(x);
    static bool Link(RunEntry x) => x.Highway is "motorway_link" or "trunk_link";
    static bool Classified(RunEntry x) => x.Highway is "primary" or "secondary" or "tertiary" or "primary_link" or "secondary_link" or "tertiary_link";

    /// <summary>Knoten bestimmen, vor <see cref="LaneCentering"/>. Fehlt an einem Abschnitt die Spurzahl, gilt die des Abschnitts daneben.</summary>
    public static int Prepare(List<RoadEntry> roads)
    {
        Nodes.Clear();
        if (!Enabled) return 0;
        foreach (var r in roads.Where(r => r.Runs.Count > 1 && r.Runs.All(x => x.Oneway && Classified(x))))
        {
            for (int i = 1; i < r.Runs.Count; i++) r.Runs[i].Lanes ??= r.Runs[i - 1].Lanes;
            for (int i = r.Runs.Count - 2; i >= 0; i--) r.Runs[i].Lanes ??= r.Runs[i + 1].Lanes;
        }
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads.Where(r => r.Points.Count >= 2))
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id }) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        foreach (var (node, all) in ends)
        {
            var l = all.Where(e => !Junctions.IsMinorWay(Run(e))).ToList();
            if (l.Count != 3 || l.Any(e => e.R.Closed || !Run(e).Oneway || !(Classified(Run(e)) || Link(Run(e))))) continue;
            int into = l.Count(e => !e.AtStart);
            if (into is not (1 or 2)) continue;
            var stem = l.Single(e => into == 1 ? !e.AtStart : e.AtStart);
            if (Link(Run(stem)) && l.Any(e => Lanes(Run(e)) > 1) || Stem(Run(stem)) == 1 && l.Any(e => Lanes(Run(e)) > 1)) continue;
            Nodes.Add(node);
        }
        return Nodes.Count;
    }

    /// <summary>Hängen beide Straßen an derselben Gabel, höchstens <see cref="Apart"/> m von <paramref name="p"/>?</summary>
    public static bool Together(RoadEntry a, RoadEntry b, Vector2 p)
    {
        foreach (var (ea, st) in new[] { (a.Start, true), (a.End, false) })
            if (ea is { Kind: "node", OsmNode: long id } && Nodes.Contains(id) && (b.Start is { Kind: "node" } s && s.OsmNode == id || b.End is { Kind: "node" } e && e.OsmNode == id))
            {
                var q = st ? a.Points[0] : a.Points[^1];
                if (Vector2.Distance(p, new((float)q[0], (float)q[2])) < Apart) return true;
            }
        return false;
    }

    /// <summary>So weit (m) um den Knoten zählen andere Einbahnstraßen beim Einpassen als Hindernis.</summary>
    public const float BesideReach = 80f;
    /// <summary>Fahrbahnrand neben der Spurmitte im Prefab, Abstand daneben und Strecke, auf der eine ausweichende Straße ausläuft (m).</summary>
    public const float LaneEdge = 3f, ClearGap = 0.5f, ClearFade = 15f;

    /// <summary>Straßen, die dicht an einem solchen Prefab vorbeiführen (die Gegenrichtung, ein zweiter Bypass), rücken von dessen Fahrbahn ab.
    /// Ihre Enden bleiben liegen.</summary>
    /// <param name="lanes">Spurmitten eines Prefabs.</param>
    /// <param name="edges">Linker und rechter Modellrand neben der Straßenlinie.</param>
    public static int Clear(List<RoadEntry> roads, List<Junctions.Plan> plans, Func<Junctions.Plan, List<List<Vector2>>> lanes, Func<RunEntry, (float Left, float Right)> edges)
    {
        var forks = plans.Where(p => Is(p.Def) && p.NodePos.Length >= 3).ToList();
        var lines = forks.Select(p => (Arms: p.Arms.Select(a => a.Road).ToHashSet(), Lanes: lanes(p))).Where(q => q.Lanes.Count > 0).ToList();
        if (lines.Count == 0) return 0;
        int moved = 0;
        static Vector2 P(double[] q) => new((float)q[0], (float)q[2]);
        // die beiden Äste einer Gabel liefen in OSM noch dicht nebeneinander her: der Seitenast rückt neben den durchgehenden
        foreach (var p in forks) if (Beside(p.Arms[2].Road, p.Arms[1].Road, edges)) moved++;
        foreach (var r in roads.Where(r => r.Points.Count >= 2 && r.Runs.All(x => x.Oneway && x.Roundabout != true && (Classified(x) || Link(x)) && !x.Bridge && !x.Tunnel)))
        {
            var near = lines.Where(q => !q.Arms.Contains(r)).SelectMany(q => q.Lanes).Where(l => r.Points.Any(p => l.Any(v => Vector2.Distance(v, P(p)) < 60))).ToList();
            if (near.Count == 0) continue;
            bool any = false;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 0) Junctions.Densify(r, 4);
                int n = r.Points.Count; var arc = new float[n];
                for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
                var push = new Vector2[n];
                for (int i = 0; i < n; i++)
                {
                    var p = P(r.Points[i]); var u = Vector2.Normalize(P(r.Points[Math.Min(i + 1, n - 1)]) - P(r.Points[Math.Max(i - 1, 0)]));
                    var (left, right) = edges(r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1]);
                    foreach (var l in near)
                        for (int k = 1; k < l.Count; k++)
                        {
                            var ab = l[k] - l[k - 1]; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                            float t = Vector2.Dot(p - l[k - 1], ab) / l2; if (t < 0 || t > 1) continue;
                            var q = l[k - 1] + ab * t; float d = Vector2.Distance(p, q);
                            // seitlich von der Straße aus: rechts oder links liegt das Prefab
                            float need = LaneEdge + ClearGap + (u.X * (q - p).Y - u.Y * (q - p).X > 0 ? right : left) - d;
                            if (d > 0.05f && need > push[i].Length()) push[i] = (p - q) / d * need;
                        }
                }
                if (push.All(v => v == default)) break;
                any = true; Fade(r, push, arc);
            }
            if (any) moved++;
        }
        return moved;
    }

    static bool Beside(RoadEntry r, RoadEntry o, Func<RunEntry, (float Left, float Right)> edges)
    {
        if (r.Points.Count < 2 || o.Points.Count < 2 || r.Runs.Any(x => x.Bridge || x.Tunnel) || Interchanges.ArcLengthOf(r) < 2 * ClearFade) return false;
        static Vector2 P(double[] q) => new((float)q[0], (float)q[2]);
        Junctions.Densify(r, 4);
        int n = r.Points.Count; var arc = new float[n]; var l = o.Points.Select(P).ToList();
        for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
        var push = new Vector2[n];
        for (int i = 1; i < n - 1; i++)
        {
            var p = P(r.Points[i]); var u = Vector2.Normalize(P(r.Points[i + 1]) - P(r.Points[i - 1]));
            for (int k = 1; k < l.Count; k++)
            {
                var ab = l[k] - l[k - 1]; float l2 = ab.LengthSquared(); if (l2 < 1e-6f || Vector2.Dot(Vector2.Normalize(ab), u) < 0.8f) continue;
                float t = Vector2.Dot(p - l[k - 1], ab) / l2; if (t < 0 || t > 1) continue;
                var q = l[k - 1] + ab * t; float d = Vector2.Distance(p, q);
                var (rl, rr) = edges(r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1]); var (ol, or) = edges(o.Runs.FirstOrDefault(x => x.From < k && k <= x.To) ?? o.Runs[^1]);
                bool right = ab.X * (p - q).Y - ab.Y * (p - q).X > 0;
                float need = (right ? or + rl : ol + rr) + ClearGap - d;
                if (d > 0.05f && need > push[i].Length()) push[i] = (p - q) / d * need;
            }
        }
        if (push.All(v => v == default)) return false;
        Fade(r, push, arc);
        return true;
    }

    /// <summary>Verschiebung der engen Stellen, linear auslaufend; die Enden der Straße bleiben liegen.</summary>
    static void Fade(RoadEntry r, Vector2[] push, float[] arc)
    {
        int n = push.Length; var add = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                var v = push[j] * MathF.Max(0, 1 - MathF.Abs(arc[i] - arc[j]) / ClearFade);
                if (v.LengthSquared() > add[i].LengthSquared()) add[i] = v;
            }
            add[i] *= MathF.Min(1, MathF.Min(arc[i], arc[^1] - arc[i]) / ClearFade);
        }
        for (int i = 0; i < n; i++) { var q = (double[])r.Points[i].Clone(); q[0] += add[i].X; q[2] += add[i].Y; r.Points[i] = q; }
        r.LengthM = Interchanges.ArcLengthOf(r);
    }

    /// <summary>Prefab an einem Knoten mit drei Einbahnstraßen, sonst null.</summary>
    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list)
    {
        if (!Nodes.Contains(node) || list.Count != 3) return null;
        int into = list.Count(e => !e.AtStart);
        if (into is not (1 or 2)) return null;
        bool split = into == 1;
        int stem = list.FindIndex(e => split ? !e.AtStart : e.AtStart);
        var br = Enumerable.Range(0, 3).Where(i => i != stem).ToArray();
        float Reach(Kind k) => k.Length > 20 ? 40 : RestAreas.DirReach;
        // Winkel eines Asts gegen die Verlängerung des Stamms, von oben gesehen im Uhrzeigersinn
        float Dev(int i, float reach)
        {
            var f = -Junctions.AwayWithin(list[stem].R, list[stem].AtStart, reach); var v = Junctions.AwayWithin(list[i].R, list[i].AtStart, reach);
            return MathF.Atan2(f.X * v.Y - f.Y * v.X, Vector2.Dot(f, v)) * 180 / MathF.PI;
        }
        // fehlende Länge (m): der Ast und, wenn am anderen Ende auch eine Gabel sitzt, deren Arm
        float Lack(int i, float need) => MathF.Max(0, need + RestAreas.MinLink + (Far(i) is long f && Nodes.Contains(f) ? 10 : 0) - (float)Interchanges.ArcLengthOf(list[i].R));
        long? Far(int i) => (list[i].AtStart ? list[i].R.End : list[i].R.Start) is { Kind: "node" } e ? e.OsmNode : null;
        (Kind K, int Main, int Side)? best = null; float bestCost = float.MaxValue;
        foreach (var k in Kinds.Where(k => k.Split == split))
            foreach (var (m, s) in new[] { (br[0], br[1]), (br[1], br[0]) })
            {
                if (Stem(Run(list[stem])) != k.Lanes || Lanes(Run(list[m])) != k.Main || Lanes(Run(list[s])) != k.Side) continue;
                float a = Dev(m, Reach(k)) - k.MainDeg, b = Dev(s, Reach(k)) - k.SideDeg, turn = (a + b) / 3;
                if (MathF.Max(MathF.Abs(turn), MathF.Max(MathF.Abs(a - turn), MathF.Abs(b - turn))) > MaxDeg) continue;
                float cost = turn * turn + (a - turn) * (a - turn) + (b - turn) * (b - turn);
                foreach (var lack in new[] { Lack(stem, k.Stem), Lack(m, k.Length), Lack(s, k.Length) }) cost += 40 * lack * lack;
                // reicht es nur knapp, bliebe für den Bogen bis zum Nachbarn kein Platz: dann lieber das kürzere
                foreach (var lack in new[] { Lack(m, k.Length + 8), Lack(s, k.Length + 8) }) cost += 2 * lack * lack;
                if (cost < bestCost) { bestCost = cost; best = (k, m, s); }
            }
        if (Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null)
            Console.Error.WriteLine($"OWFORK {node} {(split ? "Teilung" : "Einmündung")} Winkel {Dev(br[0], 15):0}°/{Dev(br[1], 15):0}° (40 m: {Dev(br[0], 40):0}°/{Dev(br[1], 40):0}°) → {best?.K.Def.Prefab.Unit ?? "-"} Kosten {bestCost:0}");
        if (best is not { } x) return null;
        Junctions.Arm A(int i) => new(list[i].R, Junctions.AwayWithin(list[i].R, list[i].AtStart, RestAreas.DirReach));
        var arms = new[] { A(stem), A(x.Main), A(x.Side) };
        if (arms.Any(a => a.Away.LengthSquared() < 0.5f)) return null;
        var d = x.K.Def; var p = list[stem].AtStart ? list[stem].R.Points[0] : list[stem].R.Points[^1];
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(p), Def = d, Arms = arms, ForceNodes = [d.Through[0], d.Through[1], d.Side[0]] };
    }
}
