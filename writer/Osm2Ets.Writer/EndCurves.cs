// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßenenden an Kreuzungs-Prefabs ohne S-Knick. Nach dem Setzen der Prefabs rücken Straßen zur Seite (Abstand zur Autobahn,
/// zu Rampen und Nachbarprefabs), ihr Ende am Prefab bleibt aber; der Versatz lag dann auf dem letzten Stück (gemessen: 4 m
/// Versatz auf 5 m, 55° schräg). Hier ein Bogen vom Prefab-Knoten in dessen Richtung bis auf die Straße, so lang, dass er
/// höchstens MaxTurn schräg liegt – oder so weit Platz ist. Nur wo das erste Stück quer zu beiden Nachbarn liegt; Kurven aus OSM
/// bleiben. Aus: OSM2ETS_NO_ENDCURVES=1.
/// </summary>
internal static class EndCurves
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_ENDCURVES") != "1";
    /// <summary>Ab dieser Schräge (Grad) gegen Prefab und nächstes Stück ist es ein Knick.</summary>
    public const float Kink = 14f;
    /// <summary>Erstes Stück höchstens so lang (m), der Bogen höchstens MaxReach m.</summary>
    public const float MaxPiece = 15f, MaxReach = 45f, MaxTurn = 11f;

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
    static float Turn(Vector2 a, Vector2 b) => MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)) * 180 / MathF.PI;

    /// <param name="nodes">Prefab-Knoten mit Richtung aus dem Prefab heraus.</param>
    /// <param name="half">Halbe Breite der Fahrbahn.</param>
    public static int Apply(IReadOnlyList<RoadEntry> roads, IReadOnlyList<(Vector2 P, Vector2 Out)> nodes, Func<RunEntry, float> half, List<string>? log = null)
    {
        if (!Enabled) return 0;
        var at = nodes.ToLookup(n => ((int)MathF.Floor(n.P.X / 4), (int)MathF.Floor(n.P.Y / 4)));
        (Vector2 P, Vector2 Out)? Node(Vector2 p)
        {
            var (x, y) = ((int)MathF.Floor(p.X / 4), (int)MathF.Floor(p.Y / 4));
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
                foreach (var n in at[(x + dx, y + dy)]) if (Vector2.Distance(n.P, p) < 0.1f) return n;
            return null;
        }
        // Mittellinien aller Straßen für die Abstandsprüfung
        const float Cell = 32f;
        var grid = new Dictionary<(int, int), List<(RoadEntry R, Vector2 A, Vector2 B, float Half)>>();
        foreach (var r in roads)
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                if (r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) is not { } run) continue;
                Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]);
                for (int x = (int)MathF.Floor((MathF.Min(a.X, b.X) - 20) / Cell); x <= (int)MathF.Floor((MathF.Max(a.X, b.X) + 20) / Cell); x++)
                    for (int y = (int)MathF.Floor((MathF.Min(a.Y, b.Y) - 20) / Cell); y <= (int)MathF.Floor((MathF.Max(a.Y, b.Y) + 20) / Cell); y++)
                        (grid.TryGetValue((x, y), out var l) ? l : grid[(x, y)] = []).Add((r, a, b, half(run)));
            }
        float Room(RoadEntry r, Vector2 p, float h)
        {
            float best = 20;
            if (grid.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l))
                foreach (var (o, a, b, oh) in l)
                {
                    if (ReferenceEquals(o, r)) continue;
                    var d = b - a; float t = d.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1) : 0;
                    best = MathF.Min(best, Vector2.Distance(a + d * t, p) - oh - h);
                }
            return best;
        }

        int n = 0;
        foreach (var r in roads)
            foreach (bool start in new[] { true, false })
            {
                if (r.Points.Count < 3 || (start ? r.Start : r.End)?.Kind != "prefab") continue;
                var pts = start ? r.Points.ToList() : Enumerable.Reverse(r.Points).ToList();
                if (Node(P(pts[0])) is not { } from) continue;
                var c1 = P(pts[1]) - from.P; var c2 = P(pts[2]) - P(pts[1]);
                if (Environment.GetEnvironmentVariable("OSM2ETS_CURVEDBG") is not null && MathF.Abs(Turn(from.Out, c1)) > Kink)
                    Console.Error.WriteLine(FormattableString.Invariant($"CURVE {r.Id} ({from.P.X:0},{from.P.Y:0}) {c1.Length():0.0} m {Turn(from.Out, c1):0} {Turn(c1, c2):0}"));
                if (c1.Length() is < 0.3f or > MaxPiece || c2.LengthSquared() < 0.01f) continue;
                float t1 = Turn(from.Out, c1), t2 = Turn(c1, c2);
                if (t1 * t2 >= 0 || MathF.Min(MathF.Abs(t1), MathF.Abs(t2)) < Kink) continue;
                RunEntry RunOf(int seg) { int i = start ? seg : r.Points.Count - 2 - seg; return r.Runs.First(x => x.From <= i && i < x.To); }
                // bis hierher darf der Bogen reichen: vor Brücken und Tunneln, höchstens bis zum anderen Ende (dort nur an ein Prefab)
                var arc = new float[pts.Count]; int last = 0;
                for (int i = 1; i < pts.Count; i++)
                {
                    var run = RunOf(i - 1);
                    if (run.Bridge || run.Tunnel || arc[i - 1] > MaxReach) break;
                    arc[i] = arc[i - 1] + Vector2.Distance(P(pts[i - 1]), P(pts[i])); last = i;
                }
                (Vector2 Q, Vector2 D)? To(int i)
                {
                    if (i < pts.Count - 1) return (P(pts[i]), Vector2.Normalize(P(pts[i + 1]) - P(pts[i])));
                    return Node(P(pts[i])) is { } e ? (e.P, -e.Out) : null;
                }
                List<Vector2>? best = null; int bk = 0; float bt = MathF.Min(MathF.Abs(t1), MathF.Abs(t2)) - 5;
                float h = half(RunOf(0));
                float before = Enumerable.Range(0, last + 1).Min(i => arc[i] < 4 ? 20 : Room(r, P(pts[i]), h));
                for (int k = 2; k <= last; k++)
                {
                    if (To(k) is not { } to) continue;
                    float len = Vector2.Distance(from.P, to.Q); if (len < 6) continue;
                    int m = Math.Max(3, (int)MathF.Ceiling(len / 5));
                    var line = new List<Vector2>();
                    for (int j = 0; j <= m; j++)
                    {
                        float t = j / (float)m, u = t * t, w = u * t;
                        line.Add((2 * w - 3 * u + 1) * from.P + (w - 2 * u + t) * len * from.Out + (3 * u - 2 * w) * to.Q + (w - u) * len * to.D);
                    }
                    // größte Schräge: die Stücke gegen Prefab-Richtung und Straße, abzüglich der Kurve dazwischen
                    float bend = Turn(from.Out, to.D), worst = 0;
                    for (int j = 0; j < m; j++)
                    {
                        float a = Turn(from.Out, line[j + 1] - line[j]);
                        worst = MathF.Max(worst, MathF.Max(MathF.Min(0, bend) - a, a - MathF.Max(0, bend)));
                    }
                    if (worst >= bt - 0.5f) continue;
                    if (Enumerable.Range(1, m - 1).Any(j => Vector2.Distance(line[j], from.P) > 4 && Room(r, line[j], h) is var q && q < 0.5f && q < before - 0.2f)) continue;
                    best = line; bk = k; bt = worst;
                    if (worst <= MaxTurn) break;
                }
                if (best is null) continue;
                // neue Punkte mit Höhe und Lauf nach der Länge auf der alten Linie
                float all = arc[bk]; int cnt = best.Count - 1;
                int Seg(float s) { int i = 0; while (i + 1 < bk && arc[i + 1] < s) i++; return i; }
                double Y(float s) { int i = Seg(s); float d = arc[i + 1] - arc[i]; double f = d > 1e-3f ? (s - arc[i]) / d : 0; return pts[i][1] + (pts[i + 1][1] - pts[i][1]) * f; }
                var np = new List<double[]>(); var nr = new List<RunEntry>();
                for (int j = 0; j < cnt; j++)
                {
                    np.Add(j == 0 ? pts[0] : [best[j].X, Y(all * j / cnt), best[j].Y]);
                    nr.Add(RunOf(Seg(all * (j + 0.5f) / cnt)));
                }
                for (int i = bk; i < pts.Count; i++) { np.Add(pts[i]); if (i + 1 < pts.Count) nr.Add(RunOf(i)); }
                if (!start) { np.Reverse(); nr.Reverse(); }
                var runs = new List<RunEntry>(); RunEntry? src = null;
                for (int j = 0; j < nr.Count; j++)
                {
                    if (ReferenceEquals(nr[j], src)) runs[^1] = runs[^1].Span(runs[^1].From, j + 1);
                    else runs.Add(nr[j].Span(j, j + 1));
                    src = nr[j];
                }
                log?.Add(FormattableString.Invariant($"{r.Id} ({from.P.X:0},{from.P.Y:0}): {MathF.Min(MathF.Abs(t1), MathF.Abs(t2)):0}° auf {c1.Length():0.0} m → {bt:0}° auf {all:0} m"));
                r.Points = np; r.Runs = runs; r.LengthM = Interchanges.ArcLengthOf(r);
                n++;
            }
        return n;
    }
}
