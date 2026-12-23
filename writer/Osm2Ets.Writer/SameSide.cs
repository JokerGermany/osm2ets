// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

public static partial class Junctions
{
    /// <summary>Zufahrten dicht nebeneinander auf derselben Straßenseite zusammenlegen (aus: OSM2ETS_NO_SAMESIDE=1).</summary>
    public static bool UseSameSide = Environment.GetEnvironmentVariable("OSM2ETS_NO_SAMESIDE") != "1";
    /// <summary>So dicht (m, Linie zu Linie) nebeneinander sind zwei Zufahrten im Spiel eine.</summary>
    public const float SameWay = 8f;
    /// <summary>So weit (m) hinter der Einmündung darf die zweite Zufahrt frühestens abzweigen; kürzere Reste und Stichwege (m) entfallen.</summary>
    public const float SameFork = 20f, StubMin = 8f, RestMin = 12f;

    /// <summary>
    /// Vier Straßen an einem Knoten, zwei davon schmale Zufahrten auf derselben Seite: dafür gibt es kein Prefab. Meist sind es Ein- und Ausfahrt
    /// desselben Grundstücks, 5 bis 8 m auseinander (ihr Verbindungsstück ist kürzer als <see cref="CollapseMax"/>). So weit beide nebeneinander
    /// herlaufen, werden sie eine Zufahrt; wo sie auseinandergehen, zweigt die zweite ab. Laufen sie gleich auseinander, hängt die zweite hinter der
    /// Einmündung an der ersten (<see cref="MoveBranch"/>). Laufen beide auf ganzer Länge nebeneinander her, ohne eine Zufahrt zu sein, bekommt die
    /// längere die Einmündung, die andere endet daneben am Fahrbahnrand (<see cref="Loosen"/>). Auch Stichwege unter <see cref="StubMin"/> m, kürzer
    /// als der Arm jedes Prefabs, entfallen.
    /// Nach <see cref="CollapseShortLinks"/>, vor <see cref="Find"/>.
    /// </summary>
    public static int MergeSameSide(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        static bool Way((RoadEntry R, bool AtStart) e) => RunAt(e.R, e.AtStart) is { Oneway: false, Bridge: false, Tunnel: false } x && (x.Highway == "service" || x.Narrow) && !IsDirtTrack(x) && !e.R.Closed;
        bool Free((RoadEntry R, bool AtStart) e, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends) =>
            (e.AtStart ? e.R.End : e.R.Start) is not { Kind: "node", OsmNode: long id } || ends.GetValueOrDefault(id, []).Count < 2;
        var log = new List<string>();
        var nodes = EndsOf(roads).Keys.ToList();
        foreach (var node in nodes)
        {
            var ends = EndsOf(roads); var l = ends.GetValueOrDefault(node, []);
            if (l.Count is not (3 or 4) || l.Select(e => e.R).Distinct().Count() != l.Count) continue;
            foreach (var e in l.Where(e => Way(e) && RunAt(e.R, e.AtStart).Highway == "service" && Free(e, ends) && Interchanges.ArcLengthOf(e.R) < StubMin).ToList())
            { roads.Remove(e.R); l = [.. l.Where(x => x.R != e.R)]; log.Add($"{e.R.Id} ({Interchanges.ArcLengthOf(e.R):0} m) entfallen"); }
            if (l.Count != 4) continue;
            var side = l.Where(Way).ToList(); var main = l.Where(e => !Way(e)).ToList();
            if (side.Count != 2 || main.Count != 2 || main.Any(e => RunAt(e.R, e.AtStart).Oneway)) continue;
            Vector2 a = AwayWithin(main[0].R, main[0].AtStart, 20), b = AwayWithin(main[1].R, main[1].AtStart, 20);
            if (Vector2.Dot(a, b) > -0.7f) continue;
            var u = Vector2.Normalize(a - b); float S((RoadEntry R, bool AtStart) e) { var d = AwayWithin(e.R, e.AtStart, 20); return u.X * d.Y - u.Y * d.X; }
            if (S(side[0]) * S(side[1]) <= 0) continue;                       // auf verschiedenen Seiten: Kreuzung
            float l0 = (float)Interchanges.ArcLengthOf(side[0].R), l1 = (float)Interchanges.ArcLengthOf(side[1].R);
            var (keep, other) = l0 >= l1 ? (side[0], side[1]) : (side[1], side[0]); float len = MathF.Min(l0, l1), whole = MathF.Max(l0, l1);
            var line = Line(keep.R, keep.AtStart); float same = 0;
            for (float s = 2; s <= len; s = s < len && s + 2 > len ? len : s + 2) { if (DistLine(line, PointAlong(other.R, other.AtStart, s)) > SameWay) break; same = s; if (s >= len) break; }
            if (len - same < RestMin && Free(other, ends)) { roads.Remove(other.R); log.Add($"{other.R.Id} mit {keep.R.Id} eine Zufahrt"); continue; }
            // biegt sie dort steil genug ab, sitzt die Gabelung genau an der Stelle
            float past = MathF.Min(len, same + 12); Vector2 on = PointAlong(other.R, other.AtStart, past) - PointAlong(other.R, other.AtStart, same), along = PointAt(line, ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)) + 8) - PointAt(line, ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)));
            bool steep = on.LengthSquared() > 1 && along.LengthSquared() > 1 && MathF.Abs(Vector2.Dot(Vector2.Normalize(on), Vector2.Normalize(along))) < 0.75f;
            if (same >= SameFork - 2 && len - same > 4 && steep)
            {
                float at = MathF.Max(ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)), SameFork); long id = synthField--;
                if (at < whole - 6)
                {
                    if (!keep.AtStart) Connector.Reverse(keep.R);
                    if (SplitAtArc(keep.R, at, id) is { } rest)
                    {
                        rest.Id = keep.R.Id + "b"; roads.Add(rest);
                        Overlaps.CutEnd(other.R, other.AtStart, same); var info = new EndInfo { Kind = "node", OsmNode = id };
                        double[] q = [.. rest.Points[0]]; q[1] = rest.Points[0][1];
                        if (other.AtStart) { other.R.Points[0] = q; other.R.Start = info; } else { other.R.Points[^1] = q; other.R.End = info; }
                        other.R.LengthM = Interchanges.ArcLengthOf(other.R);
                        log.Add($"{other.R.Id} zweigt nach {at:0} m von {keep.R.Id} ab"); continue;
                    }
                }
            }
            if (MoveBranch(roads, keep, other, PavedArm, SameFork, BranchMax, PavedArm + MinTail, PavedArm + MinTail, out long tee, beside: true, radius: PavedRadius)) { EaseNodes.Add(tee); log.Add($"{other.R.Id} hinter der Einmündung an {keep.R.Id}"); }
            else if (Loosen(other, [keep.R, main[0].R, main[1].R], node, halfWidth)) log.Add($"{other.R.Id} endet neben {keep.R.Id} am Fahrbahnrand");
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} Zufahrten neben einer anderen auf derselben Straßenseite oder zu kurz für eine Einmündung: {string.Join("; ", log)}");
        return log.Count;
    }

    /// <summary>Kürzer als <see cref="StubShort"/> m wird ein abgeschnittener Straßenrest an einer Kreuzung auf <see cref="StubLong"/> m verlängert.</summary>
    public const float StubShort = 15f, StubLong = 18f;

    /// <summary>
    /// Straße, die nur in Sichtweite liegt und wenige Meter hinter einer Kreuzung abgeschnitten ist: Ihr Rest ist kürzer als der Arm eines Prefabs,
    /// und die ganze Kreuzung bekäme keins. Er wird geradeaus verlängert, wenn dort kein Haus steht und kein Weg weiterführt.
    /// </summary>
    public static int ExtendStubs(List<RoadEntry> roads, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        var log = new List<string>();
        foreach (var (node, l) in EndsOf(roads))
        {
            if (l.Count is not (3 or 4) || l.Any(e => IsMinorWay(RunAt(e.R, e.AtStart)))) continue;
            foreach (var (r, st) in l)
            {
                float len = (float)Interchanges.ArcLengthOf(r); var x = RunAt(r, st); var far = st ? r.End : r.Start;
                if (r.Role != MappingConfig.VisibleRole || len is < 4 or >= StubShort || r.Runs.Any(q => q.Oneway || q.Bridge || q.Tunnel)) continue;
                Vector2 end = P(r.Points[st ? ^1 : 0]), d = end - P(r.Points[st ? ^2 : 1]); if (d.LengthSquared() < 0.01f) continue;
                d = Vector2.Normalize(d); var to = end + d * (StubLong - len);
                if (far is { Kind: "node", OsmNode: long id } && roads.SelectMany(o => new[] { (R: o, S: true), (R: o, S: false) }).Where(o => o.R != r && (o.S ? o.R.Start : o.R.End) is { Kind: "node" } e && e.OsmNode == id)
                        .Any(o => !IsMinorWay(RunAt(o.R, o.S)) || Vector2.Dot(AwayWithin(o.R, o.S, 15), d) > 0.6f)) continue;
                if (Driveways.HousesHit([[end.X, 0, end.Y], [to.X, 0, to.Y]], true, StubLong) > 0) continue;
                double y = r.Points[st ? ^1 : 0][1]; if (st) { r.Points.Add([to.X, y, to.Y]); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
                else { r.Points.Insert(0, [to.X, y, to.Y]); r.Runs = [.. r.Runs.Select((q, k) => q.Span(k == 0 ? 0 : q.From + 1, q.To + 1))]; }
                if (st) r.End = new EndInfo { Kind = "cut", Open = true }; else r.Start = new EndInfo { Kind = "cut", Open = true };
                r.LengthM = Interchanges.ArcLengthOf(r); log.Add($"{r.Id} an {node} ({len:0} m)");
            }
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} abgeschnittene Straßenreste an Kreuzungen auf {StubLong:0} m verlängert (Platz für den Arm des Prefabs): {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>
    /// Freier Rechtsabbieger, der spitz in eine Kreuzung mit drei anderen Straßen läuft (nur in Sichtweite): Für vier Arme in diesem Winkel gibt es kein
    /// Prefab. Er endet am Fahrbahnrand, die übrigen drei bekommen ihre Einmündung.
    /// </summary>
    public static int FreeSlips(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        var log = new List<string>();
        foreach (var (node, l) in EndsOf(roads))
        {
            if (l.Count != 4 || l.Any(e => e.R.Role != MappingConfig.VisibleRole || e.R.Closed)) continue;
            var slip = l.Where(e => RunAt(e.R, e.AtStart) is { Oneway: true } x && x.Highway.EndsWith("_link")).ToList(); var rest = l.Except(slip).ToList();
            if (slip.Count != 1 || rest.Any(e => RunAt(e.R, e.AtStart).Oneway)) continue;
            var (r, st) = slip[0]; var d = AwayWithin(r, st, 15);
            if (rest.Max(e => Vector2.Dot(d, AwayWithin(e.R, e.AtStart, 15))) < 0.55f) continue;       // steiler als 57° zu jeder: ein richtiger Arm
            float need = rest.Max(e => Overlaps.TrimNeeded(r, st, e.R, halfWidth)); if (need > Overlaps.MaxTrim || Interchanges.ArcLengthOf(r) < need + 5) continue;
            if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, st, need);
            var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (st) r.Start = cut; else r.End = cut;
            r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add((r, st)); log.Add($"{r.Id} an {node}");
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} freie Rechtsabbieger vor einer Kreuzung am Fahrbahnrand beendet: {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>Freie Rechtsabbieger neben einer Kreuzung mit Abbiegespuren enden an der Straße, wo sie abzweigen; deren Arm ist am Prefab breiter und
    /// reicht über dieses Ende. Bis an seinen Rand kürzen. Nach dem Kürzen der Abzweige.</summary>
    public static int ClearSlipEnds(List<RoadEntry> roads, List<Plan> plans)
    {
        const float Edge = 8.5f; int n = 0;
        foreach (var p in plans.Where(p => p.Def == XTURN2))
        {
            var ends = p.Def.Through.Select(k => new Vector2(p.NodePos[k].X, p.NodePos[k].Z)).ToArray();
            foreach (var r in roads.Where(r => r.Role == MappingConfig.VisibleRole && !r.Closed && r.Runs.All(x => x.Oneway && x.Highway.EndsWith("_link"))))
                foreach (bool st in new[] { true, false })
                {
                    if ((st ? r.Start : r.End)?.Kind != "trimmed") continue;
                    float len = (float)Interchanges.ArcLengthOf(r), s = 0; while (s < len - 6 && SegDist(PointAlong(r, st, s), ends[0], ends[1]) < Edge) s += 0.5f;
                    if (s > 0 && s < len - 6) { Overlaps.CutEnd(r, st, s); r.LengthM = Interchanges.ArcLengthOf(r); n++; }
                }
        }
        return n;
    }

    /// <summary>
    /// Kurze Straße, die an einem Ende spitz (unter 35°) in eine andere läuft und am anderen in einer Einmündung endet: Für den Bogen bis zu einem
    /// rechtwinkligen Arm ist sie zu kurz. Sie führt stattdessen vom anderen Ende auf dem kürzesten Weg quer zu dieser Straße.
    /// </summary>
    static bool Straighten(List<RoadEntry> roads, long node, List<(RoadEntry R, bool AtStart)> l, int trunk, int branch)
    {
        var (m, ms) = l[trunk]; var (t, ts) = l[branch];
        if ((ts ? t.End : t.Start) is not { Kind: "node", OsmNode: long far } || far == node || t.Role != MappingConfig.VisibleRole || Interchanges.ArcLengthOf(t) > 60) return false;
        Vector2 to = P(t.Points[ts ? ^1 : 0]); float ml = (float)Interchanges.ArcLengthOf(m), at = 0, best = float.MaxValue;
        for (float x = 15; x <= MathF.Min(BranchMax, ml - 2 * PavedArm - MinTail); x += 0.5f)
        {
            Vector2 v = PointAlong(m, ms, x), w = Vector2.Normalize(to - v), side = new Vector2(-w.Y, w.X) * 3;
            // mit Platz bis zu den Häusern daneben, notfalls ein paar Meter weiter
            float q = Vector2.Distance(v, to) + (new[] { -side, side }.Any(o => Driveways.HousesHit([[v.X + o.X, 0, v.Y + o.Y], [to.X + o.X, 0, to.Y + o.Y]], true, 40) > 0) ? 4 : 0);
            if (q < best) (at, best) = (x, q);
        }
        best = Vector2.Distance(PointAlong(m, ms, at), to);
        // Platz für beide Prefab-Arme, und wirklich quer (nicht am Rand des Suchbereichs)
        if (best is < 2 * PavedArm - 1.5f or > 32) return false;
        var p = PointAlong(m, ms, at); var u = Vector2.Normalize(PointAlong(m, ms, at + 4) - PointAlong(m, ms, at - 4)); if (MathF.Abs(Vector2.Dot(u, Vector2.Normalize(to - p))) > 0.45f) return false;
        if (Driveways.HousesHit([[p.X, 0, p.Y], [to.X, 0, to.Y]], true, best) > 0) return false;
        if (roads.Any(o => o != m && o != t && Enumerable.Range(1, o.Points.Count - 1).Any(k => LinesMeet(p, Vector2.Lerp(p, to, 0.9f), P(o.Points[k - 1]), P(o.Points[k]), out _, out _)))) return false;
        long id = synthField--; if (!ms) Connector.Reverse(m);
        if (SplitAtArc(m, at, id) is not { } rest) return false;
        rest.Id = m.Id + "b"; roads.Add(rest);
        if (!ts) Connector.Reverse(t);
        var run = t.Runs[0].Span(0, 1); t.Points = [[.. rest.Points[0]], t.Points[^1]]; t.Runs = [run]; t.Start = new EndInfo { Kind = "node", OsmNode = id }; t.LengthM = Interchanges.ArcLengthOf(t);
        EaseNodes.Add(id); JoinAt(roads, node); return true;
    }

    /// <summary>Zufahrt vom Knoten lösen: gerade weiter bis zur Straße (ihr Ende war auf den gemeinsamen Knoten gezogen), dann am Rand gekürzt.</summary>
    static bool Loosen((RoadEntry R, bool AtStart) e, List<RoadEntry> others, long node, Func<RunEntry, float> halfWidth)
    {
        const float Bent = 6; var r = e.R; float len = (float)Interchanges.ArcLengthOf(r); if (len < 30) return false;
        Vector2 a = PointAlong(r, e.AtStart, Bent), u = Vector2.Normalize(a - PointAlong(r, e.AtStart, Bent + 8)); Vector2? hit = null; float best = 25;
        foreach (var o in others.Skip(1))
            for (int i = 0; i + 1 < o.Points.Count; i++)
            {
                Vector2 p = P(o.Points[i]), d = P(o.Points[i + 1]) - p; float x = u.X * d.Y - u.Y * d.X; if (MathF.Abs(x) < 1e-4f) continue;
                float t = ((p.X - a.X) * d.Y - (p.Y - a.Y) * d.X) / x, w = ((p.X - a.X) * u.Y - (p.Y - a.Y) * u.X) / x;
                if (t > 0 && t < best && w is >= -0.01f and <= 1.01f) { best = t; hit = a + u * t; }
            }
        if (hit is not { } q) return false;
        double y = (e.AtStart ? r.Points[0] : r.Points[^1])[1]; Overlaps.CutEnd(r, e.AtStart, Bent);
        double[] at = [q.X, y, q.Y]; if (e.AtStart) { r.Points.Insert(0, at); r.Runs = [.. r.Runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + 1, x.To + 1))]; } else { r.Points.Add(at); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
        float need = others.Max(o => Overlaps.TrimNeeded(r, e.AtStart, o, halfWidth)); if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, e.AtStart, need);
        var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (e.AtStart) r.Start = cut; else r.End = cut;
        r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add(e); return true;
    }
}
