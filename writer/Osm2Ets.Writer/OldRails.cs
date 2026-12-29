// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Stillgelegte Gleise (OSM railway=disused, im Zwischenformat service=disused): Sie liegen noch, aber niemand braucht sie. Straßen, Wege und Kreuzungen
/// werden deshalb ohne sie geplant (<see cref="Hold"/>) und erst danach kommen sie dazu (<see cref="Place"/>): Vor jeder Fahrbahn hört das Gleis auf und geht dahinter
/// weiter – überasphaltiert. Ein Bahnübergang mit Schranken und Lichtern wäre dort falsch.
/// </summary>
public static class OldRails
{
    /// <summary>Halbe Breite (m) des Schotterbetts, Abstand (m) zum Fahrbahnrand (Straßen mit Platz für den Gehweg), kürzestes Stück, halbe Breite der Spuren im Prefab.</summary>
    const float Bed = 1.7f, StreetGap = 3.2f, WayGap = 0.3f, Least = 8f, Lane = 7f, Step = 0.5f;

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

    /// <summary>Setzt sie ein, unterbrochen an Straßen, Wegen und Kreuzungen (<paramref name="lanes"/>: deren Spuren). Rückgabe: Stücke, Unterbrechungen.</summary>
    public static (int Pieces, int Gaps) Place(List<RoadEntry> roads, List<RoadEntry> held, List<List<Vector2>> lanes, Func<RunEntry, float> halfWidth, Func<RunEntry, float> offset)
    {
        static Vector2 P(double[] q) => new((float)q[0], (float)q[2]);
        var lines = new List<(Vector2 A, Vector2 B, float Free, bool Bridge)>();
        foreach (var r in roads.Where(r => r.Points.Count > 1 && !MapWriter.IsRail(r)))
            foreach (var x in r.Runs)
                for (int i = x.From; i < x.To && i + 1 < r.Points.Count; i++)
                    lines.Add((P(r.Points[i]), P(r.Points[i + 1]), Bed + halfWidth(x) + (x.Highway is "service" or "track" || Overlaps.IsFoot(x) ? WayGap : StreetGap), x.Bridge || x.Tunnel));
        foreach (var l in lanes) for (int i = 1; i < l.Count; i++) lines.Add((l[i - 1], l[i], Lane, false));
        int pieces = 0, gaps = 0;
        foreach (var r in held)
        {
            float len = (float)Interchanges.ArcLengthOf(r); int n = Math.Max(1, (int)(len / Step));
            var box = (Min: new Vector2((float)r.Points.Min(q => q[0]), (float)r.Points.Min(q => q[2])) - new Vector2(20), Max: new Vector2((float)r.Points.Max(q => q[0]), (float)r.Points.Max(q => q[2])) + new Vector2(20));
            // höhenfreie Kreuzungen bleiben: Dort liegt eine von beiden auf einer Brücke
            bool own = r.Runs.Any(x => x.Bridge || x.Tunnel);
            var near = own ? [] : lines.Where(l => !l.Bridge && Vector2.Max(l.A, l.B) is var hi && Vector2.Min(l.A, l.B) is var lo && hi.X > box.Min.X && hi.Y > box.Min.Y && lo.X < box.Max.X && lo.Y < box.Max.Y).ToList();
            float from = -1; var free = new List<(float A, float B)>();
            for (int k = 0; k <= n; k++)
            {
                float s = len * k / n; var p = Junctions.PointAlong(r, true, s); bool ok = near.All(l => Dist(p, l.A, l.B) >= l.Free);
                if (ok && from < 0) from = s;
                if (from >= 0 && (!ok || k == n)) { float to = ok ? s : len * (k - 1) / n; if (to - from >= Least) free.Add((from, to)); from = -1; }
            }
            gaps += Math.Max(free.Count - 1, 0);
            for (int k = 0; k < free.Count; k++)
            {
                var x = new RoadEntry
                {
                    Id = k == 0 ? r.Id : $"{r.Id}g{k}", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Start = r.Start, End = r.End,
                    Points = [.. r.Points.Select(q => (double[])q.Clone())], Runs = [.. r.Runs.Select(q => q.Span(q.From, q.To))],
                };
                if (len - free[k].B > 0.1f) { Overlaps.CutEnd(x, false, len - free[k].B); x.End = new EndInfo { Kind = "cut" }; }
                if (free[k].A > 0.1f) { Overlaps.CutEnd(x, true, free[k].A); x.Start = new EndInfo { Kind = "cut" }; }
                Shift(x, offset(x.Runs[0])); x.LengthM = Interchanges.ArcLengthOf(x); roads.Add(x); pieces++;
            }
        }
        return (pieces, gaps);
    }

    static float Dist(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a; float q = d.LengthSquared(); return Vector2.Distance(p, q < 1e-6f ? a : a + d * Math.Clamp(Vector2.Dot(p - a, d) / q, 0, 1));
    }
}
