// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Stillgelegte Gleise (OSM railway=disused, im Zwischenformat service=disused): Sie liegen noch, aber niemand braucht sie. Straßen, Wege und Kreuzungen
/// werden deshalb ohne sie geplant (<see cref="Hold"/>) und erst danach kommen sie dazu (<see cref="Enter"/>). Wo Platz ist, entsteht ein Bahnübergang ohne Schranken;
/// zwischen zwei Einmündungen macht <see cref="MakeRoom"/> welchen. Vor jeder anderen Fahrbahn hört das Gleis auf und geht dahinter weiter (<see cref="Cut"/>).
/// </summary>
public static class OldRails
{
    /// <summary>Halbe Breite (m) des Schotterbetts, Abstand (m) zum Fahrbahnrand (Straßen mit Platz für den Gehweg), kürzestes Stück, halbe Breite der Spuren im Prefab.</summary>
    const float Bed = 1.7f, StreetGap = 3.2f, WayGap = 0.3f, Least = 8f, Lane = 7f, Step = 0.5f, AtCrossing = 12f;

    public static bool Is(RoadEntry r) => r.Runs.Count > 0 && r.Runs.All(x => x.Highway == MapWriter.RailClass && x.Service == "disused");

    /// <summary>Nimmt sie heraus. An Weichen und Weggrenzen wird das geradeste Paar ein Gleis, sonst stießen dort zwei Enden aneinander.</summary>
    public static List<RoadEntry> Hold(List<RoadEntry> roads)
    {
        var held = roads.Where(Is).ToList(); roads.RemoveAll(held.Contains);
        foreach (long node in held.SelectMany(r => new[] { r.Start, r.End }).Where(e => e is { Kind: "node", OsmNode: not null }).Select(e => e!.OsmNode!.Value).Distinct().ToList())
        {
            var at = held.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node" } x && x.OsmNode == node).ToList();
            var pairs = at.SelectMany((a, i) => at.Skip(i + 1).Where(b => b.R != a.R).Select(b => (A: a, B: b, Dot: Vector2.Dot(Junctions.AwayWithin(a.R, a.AtStart, 15), Junctions.AwayWithin(b.R, b.AtStart, 15))))).ToList();
            if (pairs.Count > 0 && pairs.MinBy(p => p.Dot) is var best && best.Dot < -0.9f) Junctions.JoinPair(held, best.A, best.B);
        }
        return held;
    }

    /// <summary>Die Linie um <paramref name="right"/> m nach rechts: Das Gleis liegt im Modell links von ihr. LaneCentering, das die übrigen Straßen verschiebt, ist
    /// da schon vorbei. Ohne das lag jedes Gleis je nach Zeichenrichtung auf einer anderen Seite.</summary>
    static void Shift(RoadEntry r, float right)
    {
        var p = r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList(); int n = p.Count; if (n < 2 || right == 0) return;
        Vector2 Dir(int i) => Vector2.Normalize(p[Math.Min(i + 1, n - 1)] - p[Math.Min(i, n - 2)]);
        for (int i = 0; i < n; i++)
        {
            var a = Dir(Math.Max(i - 1, 0)); var b = Dir(i); var d = Vector2.Normalize(a + b); float m = right / MathF.Max(Vector2.Dot(d, b), 0.5f);
            r.Points[i] = [p[i].X - d.Y * m, r.Points[i][1], p[i].Y + d.X * m];
        }
    }

    /// <summary>Straße (m) zwischen dem Bahnübergang und den Kreuzungen beiderseits; so weit (m) rückt das Gleis dafür höchstens zur Seite, so lang ist sein Bogen
    /// dorthin; zuletzt, so weit jede Kreuzung.</summary>
    public const float Tail = 2.5f, Aside = 8f, Lead = 60f; const float ApartMax = 6f;
    /// <summary>So lang (m) muss die Straße zwischen zwei Kreuzungsknoten sein: beide Einmündungen (je 8 m), der Übergang (15 m) und die Stücke dazwischen.</summary>
    const float Between = 37f;

    /// <summary>Quert ein stillgelegtes Gleis ein kurzes Straßenstück zwischen zwei Einmündungen, rücken sie auf der durchgehenden Straße so weit auseinander, dass ein
    /// Bahnübergang dazwischen passt. Vor der Planung der Kreuzungen. Rückgabe: solche Stücke.</summary>
    public static int MakeRoom(List<RoadEntry> roads, List<RoadEntry> held)
    {
        static Vector2 Pt(RoadEntry r, int i) => new((float)r.Points[i][0], (float)r.Points[i][2]);
        int n = 0;
        foreach (var link in roads.ToList())
        {
            float len = (float)Interchanges.ArcLengthOf(link), gap = Between - len;
            if (gap is <= 0 or > 2 * ApartMax || link.Closed || link.Start is not { Kind: "node", OsmNode: long a } || link.End is not { Kind: "node", OsmNode: long b } || a == b) continue;
            if (link.Runs.Any(x => x.Oneway || x.Bridge || x.Tunnel || (x.Lanes ?? 2) > 2 || x.Highway == "service" || Junctions.IsMinorWay(x))) continue;
            if (!held.Any(h => Enumerable.Range(1, h.Points.Count - 1).Any(i => Enumerable.Range(1, link.Points.Count - 1).Any(k => Cross(Pt(h, i - 1), Pt(h, i), Pt(link, k - 1), Pt(link, k))
                && Math.Abs(h.Points[i][1] - link.Points[k][1]) < 3)))) continue;
            // an beiden Enden eine Einmündung, durch die die Straße geradeaus weitergeht
            var moves = new List<(List<(RoadEntry R, bool St)> Arms, Vector2 To)>();
            foreach (var (node, st) in new[] { (a, true), (b, false) })
            {
                var arms = roads.SelectMany(r => new[] { (R: r, St: true), (R: r, St: false) }).Where(e => (e.St ? e.R.Start : e.R.End) is { Kind: "node" } x && x.OsmNode == node).ToList();
                if (arms.Count != 3 || arms.Any(e => e.R.Closed) || arms.Select(e => e.R).Distinct().Count() != 3) break;
                var away = Junctions.AwayWithin(link, st, 10); var on = arms.Where(e => e.R != link).MinBy(e => Vector2.Dot(away, Junctions.AwayWithin(e.R, e.St, 10)));
                if (Vector2.Dot(away, Junctions.AwayWithin(on.R, on.St, 10)) > -0.9f || Interchanges.ArcLengthOf(on.R) < gap / 2 + 30 || on.R.Runs.Any(x => x.Bridge || x.Tunnel)) break;
                moves.Add((arms, Junctions.PointAlong(on.R, on.St, gap / 2)));
                if (arms.First(e => e.R != link && e.R != on.R) is var side && Interchanges.ArcLengthOf(side.R) < 15) { moves.Clear(); break; }
            }
            if (moves.Count != 2) continue;
            foreach (var (arms, to) in moves)
                foreach (var (r, st) in arms)
                {
                    int k = st ? 0 : r.Points.Count - 1;
                    // Punkte der durchgehenden Straße vor der neuen Stelle entfallen
                    if (r != link) while (r.Points.Count > 2 && Vector2.Distance(Pt(r, st ? 1 : r.Points.Count - 2), Pt(r, st ? 0 : r.Points.Count - 1)) < gap / 2 + 2 && r.Runs[st ? 0 : ^1] is var x && x.To - x.From > 1)
                    {
                        r.Points.RemoveAt(st ? 1 : r.Points.Count - 2);
                        if (st) foreach (var q in r.Runs) { if (q.From > 0) q.From--; q.To--; } else r.Runs[^1].To--;
                    }
                    k = st ? 0 : r.Points.Count - 1; r.Points[k] = [to.X, r.Points[k][1], to.Y]; r.LengthM = Interchanges.ArcLengthOf(r);
                }
            n++;
        }
        return n;
    }

    static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        static float S(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        return S(a, b, c) * S(a, b, d) < 0 && S(c, d, a) * S(c, d, b) < 0;
    }

    /// <summary>Setzt sie auf ihrer Linie ein, noch ohne Unterbrechung: Wo Platz ist, baut <see cref="Junctions.LevelCrossings"/> danach einen Bahnübergang.</summary>
    public static void Enter(List<RoadEntry> roads, List<RoadEntry> held, Func<RunEntry, float> offset)
    {
        foreach (var r in held) { Shift(r, offset(r.Runs[0])); r.LengthM = Interchanges.ArcLengthOf(r); roads.Add(r); }
    }

    /// <summary>Unterbricht sie an den übrigen Straßen, Wegen und Kreuzungen (<paramref name="lanes"/>: deren Spuren). Rückgabe: Stücke, Unterbrechungen.</summary>
    public static (int Pieces, int Gaps) Cut(List<RoadEntry> roads, List<Junctions.Plan> plans, List<List<Vector2>> lanes, Func<RunEntry, float> halfWidth, Func<RunEntry, float> offset)
    {
        static Vector2 P(double[] q) => new((float)q[0], (float)q[2]);
        var lines = new List<(Vector2 A, Vector2 B, float Free, bool Bridge)>();
        foreach (var r in roads.Where(r => r.Points.Count > 1 && !MapWriter.IsRail(r)))
            foreach (var x in r.Runs)
                for (int i = x.From; i < x.To && i + 1 < r.Points.Count; i++)
                    lines.Add((P(r.Points[i]), P(r.Points[i + 1]), Bed + halfWidth(x) + (x.Highway is "service" or "track" || Overlaps.IsFoot(x) ? WayGap : StreetGap), x.Bridge || x.Tunnel));
        foreach (var l in lanes) for (int i = 1; i < l.Count; i++) lines.Add((l[i - 1], l[i], Lane, false));
        int pieces = 0, gaps = 0;
        foreach (var r in roads.Where(Is).ToList())
        {
            float len = (float)Interchanges.ArcLengthOf(r); int n = Math.Max(1, (int)(len / Step));
            var box = (Min: new Vector2((float)r.Points.Min(q => q[0]), (float)r.Points.Min(q => q[2])) - new Vector2(20), Max: new Vector2((float)r.Points.Max(q => q[0]), (float)r.Points.Max(q => q[2])) + new Vector2(20));
            // höhenfreie Kreuzungen bleiben: Dort liegt eine von beiden auf einer Brücke
            bool own = r.Runs.Any(x => x.Bridge || x.Tunnel);
            var near = own ? [] : lines.Where(l => !l.Bridge && Vector2.Max(l.A, l.B) is var hi && Vector2.Min(l.A, l.B) is var lo && hi.X > box.Min.X && hi.Y > box.Min.Y && lo.X < box.Max.X && lo.Y < box.Max.Y).ToList();
            // hinter einem Bahnübergang zählt dessen eigene Straße nicht
            float skip0 = r.Start?.Kind == "prefab" ? AtCrossing : 0, skip1 = r.End?.Kind == "prefab" ? AtCrossing : 0, from = -1, right = offset(r.Runs[0]); var free = new List<(float A, float B)>();
            for (int k = 0; k <= n; k++)
            {
                float s = len * k / n; var p = Junctions.PointAlong(r, true, s); var d = Junctions.PointAlong(r, true, MathF.Min(s + 1, len)) - Junctions.PointAlong(r, true, MathF.Max(s - 1, 0));
                if (d.LengthSquared() > 1e-6f) { d = Vector2.Normalize(d); p -= new Vector2(-d.Y, d.X) * right; }        // Gleismitte
                bool ok = s < skip0 || len - s < skip1 || near.All(l => Dist(p, l.A, l.B) >= l.Free);
                if (ok && from < 0) from = s;
                if (from >= 0 && (!ok || k == n)) { float to = ok ? s : len * (k - 1) / n; if (to - from >= Least) free.Add((from, to)); from = -1; }
            }
            if (free.Count == 0) { roads.Remove(r); continue; }
            pieces += free.Count; gaps += free.Count - 1; string id = r.Id;
            if (len - free[^1].B > 0.1f) { Overlaps.CutEnd(r, false, len - free[^1].B); r.End = new EndInfo { Kind = "cut" }; }
            for (int k = free.Count - 1; k > 0; k--)
            {
                float mid = (free[k - 1].B + free[k].A) / 2, rest = free[k].B - free[k].A;
                if (Junctions.SplitCrossed(roads, plans, r, mid, 0) is not { } far) continue;
                far.Id = $"{id}g{k}"; Overlaps.CutEnd(far, true, (float)Interchanges.ArcLengthOf(far) - rest); far.Start = new EndInfo { Kind = "cut" };
                Overlaps.CutEnd(r, false, (float)Interchanges.ArcLengthOf(r) - free[k - 1].B); r.End = new EndInfo { Kind = "cut" };
                far.LengthM = Interchanges.ArcLengthOf(far);
            }
            if (free[0].A > 0.1f) { Overlaps.CutEnd(r, true, free[0].A); r.Start = new EndInfo { Kind = "cut" }; }
            r.LengthM = Interchanges.ArcLengthOf(r);
        }
        return (pieces, gaps);
    }

    static float Dist(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a; float q = d.LengthSquared(); return Vector2.Distance(p, q < 1e-6f ? a : a + d * Math.Clamp(Vector2.Dot(p - a, d) / q, 0, 1));
    }
}
