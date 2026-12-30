// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Bahnübergänge: Wo ein Gleis eine befestigte Straße ebenerdig kreuzt, kommt ein Übergangs-Prefab hin (Fahrbahn über die Schienen, Schranken
/// und Lichter bringt das Prefab je nach Land mit). Für ein und zwei Gleise, jeweils quer und schräg.
///
/// Die Pipeline unterbricht das Gleis an befahrbaren Straßen auf einigen Metern; an Sichtstücken läuft es durch. Beides wird hier an der Lage der
/// Linien erkannt. Passt kein Prefab (Feldweg, Einbahnstraße, zu spitzer Winkel, Kreuzung zu nah), bleibt alles, wie es war.
/// </summary>
public static partial class Junctions
{
    public static bool UseLevelCrossings = Environment.GetEnvironmentVariable("OSM2ETS_NO_LEVELCROSSINGS") != "1";

    // Knoten 0/2 = Straße, 1/3 = Gleis (eingleisig: hinein an 1, heraus an 3). Varianten, Teile und Ecken wie in der SCS-Karte in Deutschland;
    // Teil _cross_a = Belag zwischen den Schienen. Die schrägen zweigleisigen kommen dort nicht vor (Teil von den geraden übernommen).
    static Def Rail(string unit, string ppd, string variant) => new(new(unit, $"/prefab2/cross_temp/{ppd}.ppd", variant, "ger_1"), [0, 2], []);
    public static readonly Def RAIL1 = Rail("at_2i04h", "at/at_rail1_x_road1_narrow_01", "no_lines");
    public static readonly Def RAIL1Y = Rail("ch_2y00a", "ger/ger_rail1_x_r1_y_v01", "no_lines");
    public static readonly Def RAIL2 = Rail("ger_2i03j", "ger/ger_rail2_x_road1_narrow_01", "no_lines");
    public static readonly Def RAIL2Y = Rail("2i039", "ger/ger_rail2_x_road1_y_01", "default");
    public static readonly Def RAIL2M = Rail("ger_2i03l", "ger/ger_rail2_x_road1_y_01_mirror", "default");
    /// <summary>Schmale Straße (ger4) × ein Gleis: „un cross 1-1 minim x 0-1 rail“, am Knoten 4,80 m breit wie sie. Mehr gibt es schmal nicht: Zwei Gleise und
    /// spitzere Winkel bekommen das breite Prefab, dort setzt der Aufrufer den Übergang breit → schmal (<see cref="WideArm"/>).</summary>
    public static readonly Def RAIL1N = new(new("un_14083", "/prefab2/cross_temp/un/un_cross_1-1_minim_x_rail_0-1.ppd", "default", "asp_rough_05"), [0, 2], []);
    /// <summary>Dasselbe an Sichtstücken, wenn OSM keine Schranke nennt: „blkw r1 minim x rail 01“, 9 statt 15 m lang, ohne Haltlinien, Schranken und Lichter – der Belag passt
    /// besser zur Straße: SCS setzt 1_blkw neben ger_1.</summary>
    public static readonly Def RAIL1V = new(new("blkw_1401b", "/prefab2/cross_temp/blkw/blkw_r1_minim_x_rail_01_tmpl.ppd", "no_lines", "1_blkw"), [0, 2], []);
    static readonly Def[] Narrow1 = [RAIL1N], NarrowVisible = [RAIL1V];
    static readonly Def[] OneTrack = [RAIL1, RAIL1Y], TwoTracks = [RAIL2, RAIL2Y, RAIL2M];

    public static bool IsNarrowCrossing(Def d) => d == RAIL1N || d == RAIL1V;
    public static bool IsLevelCrossing(Def d) => IsNarrowCrossing(d) || OneTrack.Contains(d) || TwoTracks.Contains(d);
    public static bool IsLevelCrossing(string unit) => OneTrack.Concat(TwoTracks).Append(RAIL1N).Append(RAIL1V).Any(d => d.Prefab.Unit == unit);

    /// <summary>Zusatzteile und Eckmodelle (Ecken 0/2 und 1/3) eines Bahnübergangs.</summary>
    static (string[] Parts, string Even, string Odd, string Variant) RailLook(Def d) =>
        d == RAIL1N ? (["_cross_a", "_smp"], "un_42006", "un_42007", "default")      // _prk (Randlinien) nicht: schmale Straßen haben keine
        : d == RAIL1V ? (["_cross_a", "_decal"], "blkw_1402v", "blkw_1402w", "default")
        : d == RAIL1Y ? (["_cross_a", "_single", "_semaphore"], "ch_2y003", "ch_2y004", "sh")
        : d == RAIL2 ? (["_cross_a"], "2i04v", "2i04w", "default")
        : d == RAIL2Y ? (["_cross_a"], "2i04a", "2i04b", "default")
        : d == RAIL2M ? (["_cross_a"], "2i04y", "2i04x", "default")
        : (["_cross_a"], "2y04m", "at_2i04s", "default");

    /// <summary>Ecken mit Gehweg (Ecken 0/2 und 1/3; im Editor „sidewalk“, ger_1, ger_sw_a). Die schmalen Übergänge und der schräge eingleisige haben im Spiel keine.</summary>
    static (string Even, string Odd)? RailWalk(Def d) =>
        d == RAIL1 ? ("at_2i04t", "at_2i044") : d == RAIL2 ? ("at_2i043", "at_2i044") : d == RAIL2Y ? ("2i04c", "2i04d") : d == RAIL2M ? ("2i050", "2i04z") : null;

    /// <summary>Größte Lücke (m) im Gleis, über die eine Straße läuft; größter Höhenunterschied; größte Abweichung des Kreuzungswinkels vom Prefab (Grad,
    /// Gleis und Straße teilen sie sich); größter Abstand (m längs der Straße) zweier Gleise, die ein zweigleisiges Prefab bekommen.</summary>
    public const float RailGapMax = 40f, RailMaxDy = 2.5f, RailMaxDeg = 32f, RailPairMax = 9f;
    /// <summary>Gleismitte neben der Achse des zweigleisigen Prefabs (m), kürzester Bogen eines Gleises zum Prefab (m) und größte Neigung darin.</summary>
    public const float RailPairHalf = 3f, RailLead = 30f, RailGrade = 0.02f;
    /// <summary>Erstes, gerades Stück eines Gleises am Prefab (m). Das Spiel staucht die Vorlage auf die Länge des Stücks: Auf 2 m verschmierten Schwellen und Schienen.</summary>
    public const float RailFirst = 10f;
    /// <summary>Halbe Breite der Fahrbahn auf dem Übergang (m).</summary>
    public static float CrossingHalf(string unit) => unit == RAIL1N.Prefab.Unit || unit == RAIL1V.Prefab.Unit ? 2.4f : 5f;
    const long RailNode = -2_400_000_000;

    /// <summary>Gleis an einer Straße: vor (<paramref name="In"/>, bis Bogenlänge <paramref name="Arc"/>) und hinter ihr (<paramref name="Out"/>; null: läuft
    /// durch), Gleismitte auf der Straßenlinie, Fahrtrichtung, Versatz der Linie nach rechts neben die Gleismitte.</summary>
    sealed record Track(RoadEntry In, RoadEntry? Out, double Arc, Vector2 Mid, Vector2 Dir, float Offset, bool Double);

    /// <summary>Setzt die Bahnübergänge (nach den Kreuzungen, die ihre Arme in voller Länge brauchen). Rückgabe: gesetzt, Stellen ohne Prefab.</summary>
    public static (int Set, List<string> Skipped) LevelCrossings(List<RoadEntry> roads, List<Plan> plans, Func<RunEntry, float> offsetOf, Func<RunEntry, string> typeOf, Interchanges.PpdSource src,
        List<LevelCrossingEntry>? osm = null)
    {
        int set = 0; var skipped = new List<string>();
        if (!UseLevelCrossings) return (0, skipped);
        var tried = new HashSet<(int, int)>();
        while (NextCrossing(roads, offsetOf, tried) is var (road, arc, tracks))
        {
            var mid = tracks.Aggregate(Vector2.Zero, (s, t) => s + t.Mid) / tracks.Count;
            if (PlaceCrossing(roads, plans, road, arc, mid, tracks, typeOf, src, RailNode - set, CrossingGuards.BarrierAt(osm, mid)) is { } reason) skipped.Add(FormattableString.Invariant($"({mid.X:0}, {mid.Y:0}) {reason}"));
            else set++;
        }
        return (set, skipped);
    }

    /// <summary>Stellen, an denen Gleise eine Straße in ihrer Höhe kreuzen; Old: stillgelegt.</summary>
    internal static List<(RoadEntry Road, Vector2 At, bool Old)> CrossingSpots(List<RoadEntry> roads, Func<RunEntry, float> offsetOf)
    {
        var res = new List<(RoadEntry, Vector2, bool)>(); if (!UseLevelCrossings) return res; var tried = new HashSet<(int, int)>();
        while (NextCrossing(roads, offsetOf, tried) is var (road, _, tracks)) res.Add((road, tracks.Aggregate(Vector2.Zero, (s, t) => s + t.Mid) / tracks.Count, tracks.All(t => OldRails.Is(t.In))));
        return res;
    }

    static (RoadEntry Road, double Arc, List<Track> Tracks)? NextCrossing(List<RoadEntry> roads, Func<RunEntry, float> offsetOf, HashSet<(int, int)> tried)
    {
        var rails = roads.Where(r => MapWriter.IsRail(r) && r.Points.Count > 1).ToList();
        if (rails.Count == 0) return null;
        // Linien: Gleise selbst und Lücken zwischen zwei Gleisenden, die aufeinander zeigen
        var lines = new List<(RoadEntry In, RoadEntry? Out, List<double[]> Pts)>();
        foreach (var r in rails) lines.Add((r, null, r.Points));
        foreach (var a in rails.Where(r => r.End?.Kind == "cut"))
        {
            // das Gleis, das am geradesten weitergeht (daneben kann die Lücke eines zweiten Gleises liegen)
            Vector2 e = P(a.Points[^1]), u = Vector2.Normalize(e - P(a.Points[^2])); RoadEntry? next = null; float best = 1.8f;
            foreach (var b in rails.Where(r => r != a && r.Start?.Kind == "cut"))
            {
                Vector2 f = P(b.Points[0]), c = f - e; float l = c.Length();
                if (l < 2 || l > RailGapMax) continue;
                float straight = Vector2.Dot(u, c / l) + Vector2.Dot(Vector2.Normalize(P(b.Points[1]) - f), c / l);
                if (straight > best) (best, next) = (straight, b);
            }
            if (next is not null) lines.Add((a, next, [a.Points[^1], next.Points[0]]));
        }
        foreach (var r in roads)
        {
            if (r.Closed || r.Points.Count < 2 || MapWriter.IsRail(r) || r.Runs.All(Overlaps.IsFoot)) continue;
            double x0 = r.Points.Min(p => p[0]), x1 = r.Points.Max(p => p[0]), z0 = r.Points.Min(p => p[2]), z1 = r.Points.Max(p => p[2]);
            var hits = new List<(double Arc, Track T)>();
            foreach (var (tin, tout, pts) in lines)
            {
                double ta = 0;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    double[] a = pts[i], b = pts[i + 1]; double tl = Dist(a, b);
                    if (Math.Max(a[0], b[0]) >= x0 && Math.Min(a[0], b[0]) <= x1 && Math.Max(a[2], b[2]) >= z0 && Math.Min(a[2], b[2]) <= z1)
                    {
                        double ra = 0;
                        for (int j = 0; j + 1 < r.Points.Count; j++)
                        {
                            double[] c = r.Points[j], d = r.Points[j + 1]; double rl = Dist(c, d);
                            double q = (b[0] - a[0]) * (d[2] - c[2]) - (b[2] - a[2]) * (d[0] - c[0]);
                            double s = ((c[0] - a[0]) * (d[2] - c[2]) - (c[2] - a[2]) * (d[0] - c[0])) / q, t = ((c[0] - a[0]) * (b[2] - a[2]) - (c[2] - a[2]) * (b[0] - a[0])) / q;
                            if (Math.Abs(q) > 1e-6 && s is >= 0 and < 1 && t is >= 0 and < 1
                                && Math.Abs(a[1] + s * (b[1] - a[1]) - c[1] - t * (d[1] - c[1])) < RailMaxDy)
                            {
                                var run = r.Runs.FirstOrDefault(x => x.From <= j && j < x.To); var rail = tout is null ? tin.Runs.FirstOrDefault(x => x.From <= i && i < x.To) : tin.Runs[^1];
                                if (run is not null && rail is not null && !run.Bridge && !run.Tunnel && !rail.Bridge && !rail.Tunnel)
                                {
                                    var dir = Vector2.Normalize(P(b) - P(a)); var along = Vector2.Normalize(P(d) - P(c)); var left = new Vector2(dir.Y, -dir.X);
                                    float off = offsetOf(rail), side = Vector2.Dot(along, left);
                                    float move = MathF.Abs(side) > 0.25f ? off / side : 0;       // von der versetzten Linie zur Gleismitte, die Straße entlang
                                    var at = new Vector2((float)(c[0] + t * (d[0] - c[0])), (float)(c[2] + t * (d[2] - c[2])));
                                    hits.Add((ra + t * rl + move, new Track(tin, tout, tout is null ? ta + s * tl : Interchanges.ArcLengthOf(tin), at + along * move, dir, off, (rail.Lanes ?? 1) >= 2)));
                                }
                            }
                            ra += rl;
                        }
                    }
                    ta += tl;
                }
            }
            if (hits.Count == 0) continue;
            hits.Sort((a, b) => a.Arc.CompareTo(b.Arc));
            // genau an einem Punkt der Straße oder des Gleises: durch Rundung auf beiden Seiten gefunden
            for (int i = hits.Count - 1; i > 0; i--) if (hits[i].T.In == hits[i - 1].T.In && hits[i].Arc - hits[i - 1].Arc < 0.5) hits.RemoveAt(i);
            for (int i = 0; i < hits.Count;)
            {
                int n = 1;
                while (i + n < hits.Count && hits[i + n].Arc - hits[i + n - 1].Arc < RailPairMax) n++;
                var group = hits.GetRange(i, n); i += n;
                var m = group[0].T.Mid;
                if (!tried.Add(((int)MathF.Round(m.X), (int)MathF.Round(m.Y)))) continue;
                return (r, group.Average(h => h.Arc), [.. group.Select(h => h.T)]);
            }
        }
        return null;
    }

    /// <summary>Setzt ein Prefab und schließt Straße und Gleise an; null = gesetzt, sonst der Grund (dann ist nichts verändert).</summary>
    static string? PlaceCrossing(List<RoadEntry> roads, List<Plan> plans, RoadEntry road, double arc, Vector2 mid, List<Track> tracks, Func<RunEntry, string> typeOf, Interchanges.PpdSource src, long node, string? barrier)
    {
        double acc = 0; int seg = 0;
        for (; seg + 2 < road.Points.Count && acc + Dist(road.Points[seg], road.Points[seg + 1]) < arc; seg++) acc += Dist(road.Points[seg], road.Points[seg + 1]);
        var run = road.Runs.First(x => x.From <= seg && seg < x.To);
        if (Overlaps.IsFoot(run)) return "Fußweg";
        if (IsDirtTrack(run)) return "unbefestigter Weg";
        if (run.Oneway || (run.Lanes ?? 2) > 2 || run.Highway is "motorway" or "trunk") return "Einbahnstraße oder mehr als zwei Spuren";
        bool pair = tracks.Count == 2;
        if (tracks.Count > 2 || pair && (tracks.Any(t => t.Double) || MathF.Abs(Vector2.Dot(tracks[0].Dir, tracks[1].Dir)) < 0.98f)) return "mehr als zwei Gleise";
        bool two = pair || tracks[0].Double;

        // Richtung der Straße über die Breite des Übergangs
        double total = Interchanges.ArcLengthOf(road);
        var along = PointAlong(road, true, (float)Math.Min(total, arc + 12)) - PointAlong(road, true, (float)Math.Max(0, arc - 12));
        var travel = tracks[0].Dir;
        if (along.LengthSquared() < 1) return "Straße zu kurz";
        // Prefab mit dem passendsten Winkel; near = Knoten, an dem das vordere Straßenstück endet, ein = Knoten, an dem das Gleis hineinläuft
        (Def D, ushort Near, ushort In, float Rot, float Dev)? best = null;
        // schmale Straße: erst das schmale Prefab, das breite nur, wenn dessen Winkel nicht passt
        foreach (var set in new[] { !two && typeOf(run) == "ger4" ? run.Role == MappingConfig.VisibleRole && !CrossingGuards.HasBarrier(barrier) ? NarrowVisible : Narrow1 : [], two ? TwoTracks : OneTrack })
        if (best is null || MathF.Abs(best.Value.Dev) * 180 / MathF.PI > RailMaxDeg)
        foreach (var d in set)
        {
            Vector3[] local, inward;
            try { var pd = src.Get(d.Prefab.PpdPath); local = Interchanges.CalibrateNodes(pd, d.Prefab.Unit, Quaternion.Identity); inward = Interchanges.WorldDirectionsOf(pd, local); }
            catch (Exception) { continue; }
            if (local.Length < 4) continue;
            foreach (ushort near in new ushort[] { 0, 2 })
                foreach (ushort into in two ? new ushort[] { 1, 3 } : [1])
                {
                    float byRoad = Wrap(Ang(along) - Ang(P(V(local[2 - near] - local[near])))), byRail = Wrap(Ang(travel) - Ang(P(V(inward[into]))));
                    float dev = Wrap(byRoad - byRail);
                    if (best is null || MathF.Abs(dev) < MathF.Abs(best.Value.Dev) - 0.01f) best = (d, near, into, Wrap(byRail + dev / 2), dev);
                }
        }
        if (best is not var (def, n0, railIn, rot, off)) return "Prefab nicht in den Spieldaten";
        float half = MathF.Abs(off) * 90 / MathF.PI;       // Grad je Straße und Gleis
        if (2 * half > RailMaxDeg) return $"Winkel weicht {2 * half:0}° vom Prefab ab";
        // stillgelegtes Gleis: Die Straße bleibt gerade, das Gleis nimmt den ganzen Winkel und rückt notfalls in die Mitte zwischen zwei Kreuzungen
        bool old = tracks.All(t => OldRails.Is(t.In)); float roadDeg = half, railDeg = half;
        if (old) { rot = Wrap(rot + off / 2); (roadDeg, railDeg) = (0, 2 * half); }

        var ppd = src.Get(def.Prefab.PpdPath); var unit = def.Prefab.Unit; ushort n1 = (ushort)(2 - n0), railOut = (ushort)(4 - railIn);
        var level = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity); var v0 = -Interchanges.WorldDirectionsOf(ppd, level)[n0];
        float aim = Ang(new Vector2(v0.X, v0.Z)) + rot;
        var turn = Interchanges.YawTo(ppd, unit, new Vector3(v0.X, 0, v0.Z), new Vector3(MathF.Cos(aim), 0, MathF.Sin(aim)));
        var placed = Interchanges.CalibrateNodes(ppd, unit, turn); var dirs = Interchanges.WorldDirectionsOf(ppd, placed);
        float h = HeightAt(road, true, (float)arc); var center = (placed[0] + placed[2]) / 2;
        var pos = placed.Select(q => q + new Vector3(mid.X - center.X, h - center.Y, mid.Y - center.Z)).ToArray();

        // reicht der Platz? Brücken, Tunnel und die nächste Kreuzung müssen hinter dem Prefab liegen
        float reach = Vector2.Distance(P(V(pos[n0])), mid);
        if (old && road.Start?.Kind == "prefab" && road.End?.Kind == "prefab" && Math.Min(arc, total - arc) < reach + MinTail && total >= 2 * (reach + OldRails.Tail) && Math.Abs(total / 2 - arc) <= OldRails.Aside)
        {
            arc = total / 2; var at = PointAlong(road, true, (float)arc); float up = HeightAt(road, true, (float)arc) - h; h += up;
            pos = [.. pos.Select(q => q + new Vector3(at.X - mid.X, up, at.Y - mid.Y))]; mid = at;
        }
        else if (arc < reach + (road.Start?.Kind == "prefab" ? MinTail : LooseTail) || total - arc < reach + (road.End?.Kind == "prefab" ? MinTail : LooseTail)) return "zu nah an der nächsten Kreuzung oder am Straßenende";
        double s0 = 0;
        for (int j = 0; j + 1 < road.Points.Count; j++)
        {
            double s1 = s0 + Dist(road.Points[j], road.Points[j + 1]); var x = road.Runs.FirstOrDefault(x => x.From <= j && j < x.To);
            if (x is not null && (x.Bridge || x.Tunnel || x.Oneway) && s1 > arc - reach - BridgeLead && s0 < arc + reach + BridgeLead) return "Brücke, Tunnel oder Einbahnstraße zu nah";
            s0 = s1;
        }
        float side = Vector2.Distance(P(V(pos[railIn])), mid);
        foreach (var t in tracks)
            if (t.Arc < side + RailLead || (t.Out is null ? Interchanges.ArcLengthOf(t.In) - t.Arc : Interchanges.ArcLengthOf(t.Out)) < side + RailLead) return "Gleisstück zu kurz";

        var p = new Plan { OsmNode = node, Anchor = new(mid.X, h, mid.Y), Def = def, Arms = [], Rotation = turn, NodePos = pos, Position = pos[0], Inward = dirs, Origin = n0, NoLines = run.Markings == false, Barrier = old ? "no" : barrier };
        // Straße teilen: das vordere Stück endet am Ursprungsknoten
        if (SplitCrossed(roads, plans, road, arc, node) is not { } far) return "nicht teilbar";
        foreach (var (r, atStart, k) in new[] { (road, false, n0), (far, true, n1) })
        {
            Overlaps.CutEnd(r, atStart, reach);
            float left = (float)Interchanges.ArcLengthOf(r), bend = MathF.Min(BendLength(roadDeg), MathF.Max(0, left - MinTail)), lead = MathF.Min(Lead, MathF.Max(2f, left - 4f));
            KeepLine(r, atStart, pos[k], -dirs[k], lead, bend);
            if (atStart) { Interchanges.SetHead(r, pos[k], -dirs[k], lead, bend, fromNode: SmoothFromNode); r.Start = new EndInfo { Kind = "prefab" }; }
            else { Interchanges.SetTail(r, pos[k], dirs[k], lead, bend, fromNode: SmoothFromNode); r.End = new EndInfo { Kind = "prefab" }; }
            Fixed.Add(r);
        }
        var arms = new List<Arm> { new(road, AwayWithin(road, false, SmallAway)), new(far, AwayWithin(far, true, SmallAway)) }; var nodeOf = new List<ushort> { n0, n1 };
        foreach (var t in tracks)
        {
            bool same = Vector2.Dot(t.Dir, travel) > 0; ushort ki = same ? railIn : railOut, ko = same ? railOut : railIn;
            var back = t.Out ?? SplitCrossed(roads, plans, t.In, t.Arc, node)!;
            // zwei einzelne Gleise: jedes auf seine Schienen im Prefab; ein Knoten fasst nur eine Straße, darum ohne Verbindung
            float lane = 0;
            var across = new Vector2(-t.Dir.Y, t.Dir.X);         // rechts der Fahrtrichtung
            if (pair) lane = MathF.Sign(Vector2.Dot(t.Mid - mid, across)) * RailPairHalf + t.Offset;
            foreach (var (r, atStart, k) in new[] { (t.In, false, ki), (back, true, ko) })
            {
                var o = -dirs[k]; o.Y = 0; o = Vector3.Normalize(o);
                var right = atStart ? new Vector3(-o.Z, 0, o.X) : new Vector3(o.Z, 0, -o.X);
                RailEnd(r, atStart, pos[k] + right * lane, o, railDeg, old ? OldRails.Lead : RailLead);
                var end = new EndInfo { Kind = pair ? "cut" : "prefab" };
                if (atStart) r.Start = end; else r.End = end;
                if (pair) continue;
                Fixed.Add(r); arms.Add(new(r, AwayWithin(r, atStart, SmallAway))); nodeOf.Add(k);
            }
        }
        p.Arms = [.. arms]; p.NodeOf = [.. nodeOf]; p.ForceNodes = p.NodeOf; p.Bend = new float[arms.Count];
        for (int i = 0; i < arms.Count; i++) PlacedEnds[arms[i].Road] = (p, i);
        plans.Add(p);
        if (NodeDebug) Console.Error.WriteLine(FormattableString.Invariant($"RAILX {node} {unit} ({mid.X:0.0},{mid.Y:0.0}) {tracks.Count} Gleise, Abweichung {2 * half:0}° {road.Id}"));
        return null;
    }

    /// <summary>Straße oder Gleis teilen; Kreuzungen am hinteren Ende hängen danach am hinteren Teil (Rückgabe).</summary>
    internal static RoadEntry? SplitCrossed(List<RoadEntry> roads, List<Plan> plans, RoadEntry r, double arc, long node)
    {
        if (SplitAtArc(r, arc, node) is not { } far) return null;
        far.Id = r.Id + "x";
        if (Fixed.Contains(r)) Fixed.Add(far);
        if (FieldArms.Contains(r)) FieldArms.Add(far);
        foreach (var q in plans)
            for (int j = 0; j < q.Arms.Length; j++)
                if (q.Arms[j].Road == r && q.NodePos.Length > q.NodeOf[j] && Vector3.Distance(q.NodePos[q.NodeOf[j]], MapWriter.ToVector(far.Points[^1])) < 1f)
                    q.Arms[j] = q.Arms[j] with { Road = far };
        roads.Add(far);
        return far;
    }

    /// <summary>Gleis bis an den Prefab-Knoten führen: in einem flachen Bogen, der auch den Höhenunterschied ausgleicht.</summary>
    static void RailEnd(RoadEntry r, bool atStart, Vector3 node, Vector3 dirOut, float deg, float least = RailLead)
    {
        float len = (float)Interchanges.ArcLengthOf(r), dy = MathF.Abs((float)r.Points[atStart ? 0 : ^1][1] - node.Y);
        float curve = Math.Clamp(MathF.Max(MathF.Max(BendLength(deg), dy / RailGrade), least), RailLead, MathF.Max(RailLead, len - 10));
        // Endpunkt des Bogens auf der Linie; ohne ihn reichte er auf einer Geraden bis zu deren nächstem Punkt
        double gap = Vector2.Distance(P(r.Points[atStart ? 0 : ^1]), P(V(node))); bool beyond = Vector2.Dot(P(r.Points[atStart ? 0 : ^1]) - P(V(node)), new(dirOut.X, dirOut.Z)) > 0;
        double s = curve + RailFirst + (beyond ? -gap : gap);
        if (s > 2 && s < len - 2) InsertPoint(r, atStart ? s : len - s);
        if (atStart) Interchanges.SetHead(r, node, dirOut, RailFirst, curve, fromNode: SmoothFromNode);
        else Interchanges.SetTail(r, node, -dirOut, RailFirst, curve, fromNode: SmoothFromNode);
    }

    /// <summary>Belag zwischen den Schienen, Schranken und Ecken: mit Gehweg, wo ihn die Straße auf dieser Seite hat.</summary>
    static void DressCrossing(Plan p, TruckLib.ScsMap.Prefab pf)
    {
        var (parts, even, odd, variant) = RailLook(p.Def);
        foreach (var x in parts) pf.AdditionalParts.Add(x);
        CrossingGuards.Arm(pf, p.Barrier);
        if (pf.PrefabNodes is { Length: >= 4 } c)
            for (int k = 0; k < 4; k++)
                (c[k].Model, c[k].Variant, c[k].Look) = RailWalk(p.Def) is var (walkEven, walkOdd) && WalkAtCorner(p, k)
                    ? (k % 2 == 0 ? walkEven : walkOdd, "ger_sw_a", "ger_1") : (k % 2 == 0 ? even : odd, variant, p.Def.Prefab.Look);
    }
}
