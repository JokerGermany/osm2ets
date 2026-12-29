// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>Abbiege-Relation aus OSM (type=restriction) mit einem Knoten als via.</summary>
public sealed class TurnRestrictionEntry
{
    public string Osm { get; set; } = "";
    /// <summary>restriction=*: only_right_turn, no_left_turn, …</summary>
    public string Kind { get; set; } = "";
    public long Node { get; set; }
    public List<long> From { get; set; } = [];
    public List<long> To { get; set; } = [];
}

/// <summary>
/// Einmündungen, an denen OSM das Abbiegen beschränkt. Welche Wege durch eine Kreuzung führen, steht in ETS2 fest im Prefab, abschalten lässt
/// sich dort keiner. Fertige Prefabs gibt es für den häufigsten Fall: Eine einspurige Einbahnstraße mündet quer in eine Landstraße
/// (<see cref="In"/>) oder zweigt quer von ihr ab (<see cref="Out"/>). Sie sitzen dort, wo eine Abbiege-Relation diese Einbahnstraße nennt. Der
/// Seitenarm hat nur die eine Spur, und niemand kann falsch herum einfahren; bei In bleibt aus dem Arm aber auch das Linksabbiegen möglich.
/// Flach einmündende Rechtsabbieger haben ihr eigenes Prefab (<see cref="Junctions.ATMRG"/>, <see cref="Junctions.ATDIV"/>).
/// Aus: OSM2ETS_NO_TURNRULES=1.
/// </summary>
public static class TurnRules
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TURNRULES") != "1";
    /// <summary>„ger r1 narrow x oneway in“/„… out“: 0 und 1 durchgehend (14,6 und 16,1 m), 2 der einspurige Arm (18 m). Seine Spur liegt 2,2 m links
    /// der Knotenlinie, wie bei ger2a (<see cref="RunEntry.ExitLane"/>).</summary>
    public static readonly Junctions.Def In = new(new("ch_4201m", "/prefab2/cross_temp/ger/ger_r1_narrow_x_oneway_in.ppd", "default", "ger_1"), [0, 1], [2]),
        Out = new(new("ch_4201n", "/prefab2/cross_temp/ger/ger_r1_narrow_x_oneway_out.ppd", "default", "ger_1"), [0, 1], [2]);
    public static bool Is(Junctions.Def d) => d == In || d == Out;
    /// <summary>So lang (m) sind die Arme; so viel Straße bleibt dahinter für die nächste Kreuzung, am Ende mit dem großen Kreisverkehr so viel.</summary>
    public const float ArmThrough = 16.2f, ArmSide = 18, Beyond = 20, BeyondRound = SmallRounds.CrossReach + 2;
    /// <summary>So weit (m) reicht die flache Einmündung hinter den Knoten; so lang ist ihr Arm mit etwas Straße für den Bogen dahin.</summary>
    public const float SlipReach = 36, SlipSide = 25;
    /// <summary>Winkel (Grad) zwischen Einbahn- und Landstraße mindestens; Knick der Landstraße höchstens.</summary>
    public const float MinDeg = 60, MaxBend = 30;
    /// <summary>Knoten mit einem dieser Prefabs.</summary>
    public static readonly Dictionary<long, Junctions.Def> Nodes = [];

    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
    static float Between(Vector2 a, Vector2 b) => MathF.Acos(Math.Clamp(Vector2.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    /// <summary>Knoten suchen und die Einbahnstraßen dort auf den passenden Straßentyp setzen; vor <see cref="LaneCentering"/>.</summary>
    public static int Prepare(List<RoadEntry> roads, List<TurnRestrictionEntry> rules, Func<RunEntry, ResolvedStyle> resolve)
    {
        Nodes.Clear();
        if (!Enabled || rules.Count == 0) return 0;
        foreach (var at in rules.GroupBy(r => r.Node))
        {
            var ends = new List<(RoadEntry R, bool AtStart)>();
            foreach (var r in roads)
                foreach (bool st in new[] { true, false })
                    if (!r.Closed && r.Points.Count >= 2 && (st ? r.Start : r.End) is { Kind: "node" } e && e.OsmNode == at.Key) ends.Add((r, st));
            if (ends.Count != 3 || ends.Count(e => Run(e).Oneway) != 1) continue;
            var side = ends.Single(e => Run(e).Oneway); var x = Run(side);
            // kommt die Einbahnstraße an, betrifft sie eine Regel „von ihr“, geht sie ab, eine „in sie“
            if (x.Lanes is > 1 || x.Bridge || x.Tunnel || !at.Any(r => !r.Kind.EndsWith("u_turn") && (side.AtStart ? r.To : r.From).Any(x.OsmWays.Contains))) continue;
            var main = ends.Where(e => e != side).ToList();
            if (main.Any(e => resolve(Run(e)).RoadType != "ger1")) continue;
            Vector2 Away((RoadEntry R, bool AtStart) e) => Junctions.AwayWithin(e.R, e.AtStart, 20);
            var (a, b, s) = (Away(main[0]), Away(main[1]), Away(side));
            if (Between(a, b) < 180 - MaxBend) continue;
            float Room((RoadEntry R, bool AtStart) e) => (float)Interchanges.ArcLengthOf(e.R)
                - ((e.AtStart ? e.R.End : e.R.Start) is { Kind: "node", OsmNode: long o } ? SmallRounds.Nodes.Contains(o) ? BeyondRound : Beyond : 2);
            // spitz von rechts: einfädeln bzw. abzweigen ohne Gegenverkehr zu kreuzen, das andere Abbiegen gibt es dort nicht
            Junctions.Def? def = null;
            if (Junctions.UseSlipJoints && at.Any(r => r.Kind is "only_right_turn" or "no_left_turn")
                && Junctions.SlipPlan(roads, side.R, at.Key, side.AtStart, true) is { } slip
                && Room(ends.Single(e => e.R == slip.Arms[side.AtStart ? 0 : 1].Road)) >= SlipReach && Room(side) >= SlipSide) def = slip.Def;
            if (def is null && Between(a, s) >= MinDeg && Between(b, s) >= MinDeg && main.All(e => Room(e) >= ArmThrough) && Room(side) >= ArmSide) def = side.AtStart ? Out : In;
            if (def is null) continue;
            foreach (var o in side.AtStart ? side.R.Runs : Enumerable.Reverse(side.R.Runs)) if (o.Oneway) o.ExitLane = true; else break;
            Nodes[at.Key] = def;
        }
        return Nodes.Count;
    }

    /// <summary>So lang (m) bleibt das Stück vom Typ ger2a am Prefab; auf so vielen Metern davor rückt die Straße zu ihrer Spur; Abstand der Spur von der Linie.</summary>
    public const float ExitMin = 10, ExitMax = 20, EaseBack = 30, LaneSide = 2.2f;
    /// <summary>Beginnt die Einbahnstraße höchstens so weit (m) vor dem Prefab, liegt die Trennstelle an ihrem Anfang.</summary>
    public const float WholeMax = 60;
    /// <summary>Die geteilten Straßen: Stück mit ger2a, Stück davor, gemeinsame Richtung (in Punktfolge) an der Trennstelle.</summary>
    public static readonly List<(RoadEntry Exit, RoadEntry Before, Vector2 Dir, bool BeforeFirst)> Splits = [];
    /// <summary>Erste Nummer der Knoten zwischen beiden Stücken.</summary>
    public const long SplitNode = -88_000_000;

    /// <summary>
    /// ger2a nur auf der Einbahnstraße selbst (ist sie lang, auf dem letzten Stück vor dem Prefab), davor die Straße wie bisher. Teilten sich beide einen Knoten, spränge die Fahrbahn dort um
    /// 2,2 m zur Seite, denn bei ger2a liegt die Spur links der Linie, bei den anderen auf ihr. Darum sind es zwei Straßen, deren Spuren aneinander
    /// anschließen. Nur an Straßen in Sichtweite: Auf befahrbaren hinge das Navi an dem Knoten. Vor dem Auflösen der Stile aufrufen.
    /// </summary>
    public static int Split(List<RoadEntry> roads, List<(RoadEntry, RoadEntry)> pairs, List<Junctions.Plan> plans)
    {
        int made = 0; Splits.Clear();
        foreach (var r in roads.ToList())
        {
            if (r.Role != MappingConfig.VisibleRole || r.Points.Count < 3) continue;
            bool end = r.Runs[^1].ExitLane && r.End?.Kind == "prefab", start = r.Runs[0].ExitLane && r.Start?.Kind == "prefab";
            if (end == start) continue;
            // Trennstelle: im geradesten Punkt 10 bis 20 m vor dem Prefab
            int n = r.Points.Count, best = -1; float arc = 0, least = float.MaxValue, total = (float)Interchanges.ArcLengthOf(r);
            Vector2 At(int i) => V(r.Points[end ? n - 1 - i : i]);
            for (int i = 1; i < n - 1; i++)
            {
                arc += Vector2.Distance(At(i - 1), At(i));
                if (arc > ExitMax || total - arc < ExitMin) break;
                float bend = Between(Vector2.Normalize(At(i) - At(i - 1)), Vector2.Normalize(At(i + 1) - At(i)));
                if (arc >= ExitMin && bend < least - 0.01f) (best, least) = (i, bend);
            }
            if (best < 0) continue;
            int k = end ? n - 1 - best : best;
            // eine kurze Einbahnstraße bleibt ganz: An ihrem Anfang, meist auf dem Hof, wechselt die Breite ohnehin
            int first = end ? r.Runs.FindLastIndex(x => !x.ExitLane) is >= 0 and var u ? r.Runs[u].To : 0 : r.Runs.FindIndex(x => !x.ExitLane) is >= 0 and var w ? r.Runs[w].From : n - 1;
            float Arc(int i, int j) { float s = 0; for (int q = i; q < j; q++) s += Vector2.Distance(V(r.Points[q]), V(r.Points[q + 1])); return s; }
            if (first > 0 && first < n - 1 && (end ? Arc(first, n - 1) : Arc(0, first)) is >= ExitMin and <= WholeMax) k = first;
            if (r.Runs.Any(x => (x.Bridge || x.Tunnel) && x.From <= k && k <= x.To)) continue;
            List<RunEntry> Part(int from, int to) => [.. r.Runs.Where(x => x.To > from && x.From < to).Select(x => x.Span(Math.Max(x.From, from) - from, Math.Min(x.To, to) - from))];
            var node = new EndInfo { Kind = "node", OsmNode = SplitNode - made };
            var (a, b) = end ? (0, k) : (k, n - 1);
            var rest = new RoadEntry { Id = r.Id + "x", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Start = end ? r.Start : node, End = end ? node : r.End,
                Points = [.. r.Points.Skip(a).Take(b - a + 1).Select(p => (double[])p.Clone())], Runs = Part(a, b) };
            foreach (var x in rest.Runs) x.ExitLane = false;
            var dir = Vector2.Normalize(V(r.Points[k + 1]) - V(r.Points[k - 1]));
            // so weit liegt die Linie an der Trennstelle schon rechts der Spur; den Rest rückt das Stück mit ger2a nach rechts
            float off = LaneCentering.OsmLine.TryGetValue(r, out var osm) ? Math.Clamp(RightOf(osm, V(r.Points[k]), dir), 0, LaneSide) : LaneSide;
            // nach links zur Spur, in Fahrtrichtung (Einbahnstraßen laufen in Punktfolge)
            var line = rest.Points.Select(V).ToList(); float back = 0, ease = MathF.Min(EaseBack, (float)Interchanges.ArcLengthOf(rest) * 0.8f);
            for (int s = 0; s < line.Count; s++)
            {
                int i = end ? line.Count - 1 - s : s;
                if (s > 0) back += Vector2.Distance(line[i], line[end ? i + 1 : i - 1]);
                float t = Math.Clamp(1 - back / ease, 0, 1), m = off * t * t * (3 - 2 * t);
                if (m < 1e-3f) break;
                // an der Trennstelle die Richtung über beide Stücke
                var d = Vector2.Normalize(V(r.Points[Math.Min(n - 1, a + i + 1)]) - V(r.Points[Math.Max(0, a + i - 1)]));
                rest.Points[i][0] += d.Y * m; rest.Points[i][2] -= d.X * m;
            }
            if (LaneSide - off > 0.01f)
            {
                var way = r.Points.Select(V).ToArray(); float gone = 0, over = MathF.Min(EaseBack, (end ? Arc(k, n - 1) : Arc(0, k)) * 0.8f);
                for (int i = k; end ? i < n - 1 : i > 0; i += end ? 1 : -1)
                {
                    if (i != k) gone += Vector2.Distance(way[i], way[end ? i - 1 : i + 1]);
                    float t = Math.Clamp(1 - gone / over, 0, 1), m = (LaneSide - off) * t * t * (3 - 2 * t); if (m < 1e-3f) break;
                    var d = Vector2.Normalize(way[i + 1] - way[i - 1]);
                    r.Points[i] = [r.Points[i][0] - d.Y * m, r.Points[i][1], r.Points[i][2] + d.X * m];
                }
            }
            rest.LengthM = Interchanges.ArcLengthOf(rest);
            var (c, e) = end ? (k, n - 1) : (0, k); var kept = Part(c, e);
            r.Points = r.Points.GetRange(c, e - c + 1); r.Runs = kept; r.LengthM = Interchanges.ArcLengthOf(r);
            if (end) r.Start = node; else r.End = node;
            // was am anderen Ende hing, hängt jetzt am neuen Stück
            foreach (var p in plans.Where(p => Nodes.GetValueOrDefault(p.OsmNode) != p.Def || !Nodes.ContainsKey(p.OsmNode)))
                for (int i = 0; i < p.Arms.Length; i++) if (p.Arms[i].Road == r) p.Arms[i] = p.Arms[i] with { Road = rest };
            for (int i = 0; i < pairs.Count; i++)
                if (end && pairs[i].Item2 == r) pairs[i] = (pairs[i].Item1, rest); else if (!end && pairs[i].Item1 == r) pairs[i] = (rest, pairs[i].Item2);
            if (Junctions.Fixed.Contains(r)) Junctions.Fixed.Add(rest);
            roads.Insert(roads.IndexOf(r) + 1, rest); Splits.Add((r, rest, dir, end)); made++;
        }
        return made;
    }
    /// <summary>So weit (m) sucht <see cref="BareOnYard"/> das Ende des Hofs; so lang bleibt ein Stück mindestens; Variante ohne Linien.</summary>
    public const float YardMost = 40, YardPiece = 2;
    public const string Bare = "default";

    /// <summary>
    /// Beginnt das Stück mit ger2a auf einem befestigten Hof (<paramref name="yards"/>), hat es dort weder Randlinien noch Grasrand; beides fängt am Rand
    /// des Hofs an. Dafür rückt der nächste Knoten genau dorthin. Nach dem Befestigen der Höfe, vor dem Gelände.
    /// </summary>
    public static int BareOnYard(List<Vector2[]> yards, IReadOnlyDictionary<RoadEntry, TruckLib.ScsMap.Road> first, IReadOnlyDictionary<RoadEntry, TruckLib.ScsMap.Road> last, Func<RunEntry, ResolvedStyle> resolve)
    {
        int n = 0;
        foreach (var (exit, _, _, ahead) in Splits)
        {
            if (!first.TryGetValue(exit, out var f) || !last.TryGetValue(exit, out var l)) continue;
            var items = new List<TruckLib.ScsMap.Road>();
            for (var x = ahead ? f : l; x is not null; x = (ahead ? x.ForwardItem : x.BackwardItem) as TruckLib.ScsMap.Road) { items.Add(x); if (x == (ahead ? l : f)) break; }
            var st = resolve(exit.Runs[0]); float left = st.Width / 2 - st.ModelCenter, right = st.Width / 2 + st.ModelCenter;
            // so weit liegt eine der beiden Fahrbahnkanten noch auf dem Hof
            float arc = 0, end = 0; bool off = false; TruckLib.OrientedPoint? at = null;
            foreach (var x in items)
            {
                int steps = Math.Max(1, (int)(x.Length / 0.25f));
                for (int k = 0; k <= steps && !off; k++)
                {
                    var o = x.InterpolateCurve(ahead ? (float)k / steps : 1 - (float)k / steps); var d = Vector3.Transform(-Vector3.UnitZ, o.Rotation);
                    var p = new Vector2(o.Position.X, o.Position.Z); var side = Vector2.Normalize(new Vector2(-d.Z, d.X));
                    if (new[] { p - side * left, p, p + side * right }.Any(q => yards.Any(g => Pitches.InRing(g, q)))) (end, at) = (arc + x.Length * k / steps, o);
                    else off = true;
                }
                arc += x.Length; if (off || arc > YardMost) break;
            }
            if (at is not { } edge || end < YardPiece / 2) continue;
            // Knoten zwischen zwei Stücken, der dem Rand am nächsten liegt
            var cum = new List<float> { 0 }; foreach (var x in items) cum.Add(cum[^1] + x.Length);
            int i = Enumerable.Range(1, items.Count).MinBy(j => MathF.Abs(cum[j] - end));
            if (i < items.Count && end - cum[i - 1] >= YardPiece && cum[i + 1] - end >= YardPiece)
            {
                var node = ahead ? items[i - 1].ForwardNode : items[i - 1].Node; var was = new Vector2(node.Position.X, node.Position.Z);
                node.Move(edge.Position); items[i - 1].Recalculate(); items[i].Recalculate();
                if (exit.Points.MinBy(q => Vector2.Distance(V(q), was)) is { } own && Vector2.Distance(V(own), was) < 0.1f) (own[0], own[1], own[2]) = (edge.Position.X, edge.Position.Y, edge.Position.Z);
            }
            foreach (var x in items.Take(i)) { x.Right.Variant = Bare; x.Right.LeftEdge = x.Right.RightEdge = ""; }
            n++;
        }
        return n;
    }

    /// <summary>Abstand (m) des Punkts p rechts der Linie, die in Richtung dir läuft.</summary>
    static float RightOf(List<Vector2> line, Vector2 p, Vector2 dir)
    {
        var q = line[0]; float best = float.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var ab = line[i + 1] - line[i]; var f = line[i] + ab * Math.Clamp(Vector2.Dot(p - line[i], ab) / MathF.Max(ab.LengthSquared(), 1e-6f), 0, 1);
            if (Vector2.Distance(f, p) is var d && d < best) (best, q) = (d, f);
        }
        return Vector2.Dot(p - q, new(-dir.Y, dir.X));
    }
    static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);

    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list, List<RoadEntry> roads)
    {
        if (!Nodes.TryGetValue(node, out var def) || list.Count != 3 || list.Count(e => Run(e).Oneway) != 1) return null;
        if (!Is(def)) return list.Single(e => Run(e).Oneway) is var z ? Junctions.SlipPlan(roads, z.R, node, z.AtStart, true) : null;
        Junctions.Arm A((RoadEntry R, bool AtStart) e) => new(e.R, Junctions.AwayWithin(e.R, e.AtStart, 20));
        var main = list.Where(e => !Run(e).Oneway).ToList(); var side = list.Single(e => Run(e).Oneway);
        var p = main[0].AtStart ? main[0].R.Points[0] : main[0].R.Points[^1];
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(p), Def = def, Arms = [A(main[0]), A(main[1]), A(side)] };
    }
}
