// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Nebenstraßen, die dicht neben einer anderen Straße herlaufen (in OSM oft nur wenige Meter Abstand, im Spiel
/// sind die Modelle breiter), in größerem Bogen führen (<see cref="Bend"/>), bis zwischen den Fahrbahnrändern
/// (Reichweite des Modells, <see cref="Reach"/>) <see cref="Gap"/> m frei sind – mit 1 m berührten sich im Spiel noch die Ränder.
/// Gilt für alle Rollen (auch Sichtstücke): auf höheren Stufen werden sie befahrbar.
/// Verschoben wird die Straße der niedrigeren Klasse (bei gleicher Klasse keine), nur wo beide fast parallel laufen
/// (≤ <see cref="MaxAngleDeg"/>°) und auf gleicher Höhe liegen (≤ <see cref="MaxDy"/> m); Brücken und Tunnel bleiben.
/// Zu den Enden der Straße hin klingt die Verschiebung über <see cref="Fade"/> m aus – dort hängen Kreuzungen und
/// Prefabs. Höchstens <see cref="MaxShift"/> m. Aus: OSM2ETS_NO_PARALLEL=1.
/// </summary>
public static class ParallelClearance
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARALLEL") != "1";
    public const float Gap = 5f, MaxAngleDeg = 30f, MaxDy = 3f, Fade = 20f, MaxShift = 15f;

    static int Rank(string hw) => hw switch
    {
        "motorway" or "trunk" => 9,
        "motorway_link" or "trunk_link" => 8,
        "primary" or "primary_link" => 7,
        "secondary" or "secondary_link" => 6,
        "tertiary" or "tertiary_link" => 5,
        "unclassified" or "residential" or "living_street" or "road" => 4,
        "service" => 3,
        "track" => 2,
        _ => 1,
    };

    /// <summary>Verschieben vor der Kreuzungsplanung (Breiten aus der Zuordnung). Je Straße: Linie auf ≤
    /// <see cref="Step"/> m verdichten; jeder Punkt, der einer fast parallelen Straße höherer Klasse auf gleicher
    /// Höhe zu nahe ist, bekommt als Ziel ihren nächsten Punkt plus Normalenabstand (beide halben Breiten +
    /// <see cref="Gap"/>) auf seiner Seite – so entsteht eine Parallelkurve, also ein größerer Bogen. Außerhalb der
    /// engen Stelle klingt die Verschiebung über <see cref="Fade"/> m Bogenlänge linear aus, ebenso zu den
    /// Straßenenden hin (Kreuzungen, Prefabs). Liegen auf beiden Seiten zu nahe Straßen, bleibt der Punkt.
    /// Rückgabe: (verschobene Straßen, eingeklemmte Meter).</summary>
    public static (int Moved, double Squeezed) Bend(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        if (!Enabled) return (0, 0);
        var segs = new List<(RoadEntry R, Vector2 A, Vector2 B, float Y, float Half, int Rank)>();
        foreach (var r in roads)
            foreach (var run in r.Runs)
            {
                if (run.Bridge || run.Tunnel) continue;
                for (int k = run.From; k < run.To; k++)
                    segs.Add((r, P(r.Points[k]), P(r.Points[k + 1]), (float)r.Points[k][1], halfWidth(run), Rank(run.Highway)));
            }
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < segs.Count; i++)
        {
            var sg = segs[i];
            for (int x = (int)MathF.Floor((MathF.Min(sg.A.X, sg.B.X) - 25) / cell); x <= (int)MathF.Floor((MathF.Max(sg.A.X, sg.B.X) + 25) / cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(sg.A.Y, sg.B.Y) - 25) / cell); z <= (int)MathF.Floor((MathF.Max(sg.A.Y, sg.B.Y) + 25) / cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(i);
        }
        float cosMax = MathF.Cos(MaxAngleDeg * MathF.PI / 180);
        int moved = 0; double squeezed = 0;
        // Ziel für Punkt p (Richtung dir, Hälfte half, Klasse rank, Höhe y); null = frei, NaN = eingeklemmt
        Vector2? Target(RoadEntry r, Vector2 p, Vector2 dir, float half, int rank, float y)
        {
            if (!grid.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell)), out var cand)) return null;
            Vector2? best = null; float bestNeed = 0; Vector2 side = Vector2.Zero; bool both = false;
            foreach (int j in cand)
            {
                var o = segs[j];
                if (o.R == r || o.Rank <= rank || MathF.Abs(o.Y - y) > MaxDy) continue;
                var ab = o.B - o.A; float l2 = ab.LengthSquared();
                if (l2 < 1e-4f || MathF.Abs(Vector2.Dot(Vector2.Normalize(ab), dir)) < cosMax) continue;
                float t = Math.Clamp(Vector2.Dot(p - o.A, ab) / l2, 0, 1);
                var q = o.A + ab * t;
                float d = Vector2.Distance(p, q), want = half + o.Half + Gap;
                if (d >= want || d < 0.05f) continue;
                var away = (p - q) / d;
                if (side != Vector2.Zero && Vector2.Dot(side, away) < 0) both = true;
                side = away;
                if (want - d > bestNeed) { bestNeed = want - d; best = q + away * want; }
            }
            return both ? new Vector2(float.NaN) : best;
        }
        foreach (var r in roads)
        {
            if (r.Points.Count < 2 || r.Runs.Any(x => x.Bridge || x.Tunnel)) continue;
            // verdichten
            var pts = new List<double[]> { r.Points[0] };
            var map = new int[r.Points.Count];
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var a = r.Points[k]; var b = r.Points[k + 1];
                int m = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(P(a), P(b)) / Step));
                for (int j = 1; j < m; j++)
                {
                    double t = j / (double)m;
                    pts.Add([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]);
                }
                map[k + 1] = pts.Count;
                pts.Add(b);
            }
            int n = pts.Count;
            var arc = new float[n];
            for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(pts[i - 1]), P(pts[i]));
            int[] oldOf = new int[n];
            for (int k = 0, i = 0; i < n; i++) { while (k + 1 < map.Length && map[k + 1] <= i) k++; oldOf[i] = Math.Min(k, r.Points.Count - 2); }
            var raw = new Vector2?[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                var run = r.Runs.FirstOrDefault(x => oldOf[i] >= x.From && oldOf[i] < x.To) ?? r.Runs[^1];
                var d0 = P(pts[Math.Min(i + 1, n - 1)]) - P(pts[Math.Max(i - 1, 0)]);
                if (d0.LengthSquared() < 1e-6f) continue;
                var tg = Target(r, P(pts[i]), Vector2.Normalize(d0), halfWidth(run), Rank(run.Highway), (float)pts[i][1]);
                if (tg is { } v && float.IsNaN(v.X)) { squeezed += i > 0 ? arc[i] - arc[i - 1] : 0; continue; }
                if (tg is { } w) { raw[i] = w - P(pts[i]); any = true; }
            }
            if (!any) continue;
            // ausklingen: je Punkt die größte über Fade linear abgeschwächte Verschiebung eines engen Punkts
            var shift = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 best = Vector2.Zero;
                for (int j = 0; j < n; j++)
                {
                    if (raw[j] is not { } v) continue;
                    float f = 1 - MathF.Abs(arc[i] - arc[j]) / Fade;
                    if (f > 0 && (v * f).LengthSquared() > best.LengthSquared()) best = v * f;
                }
                float endFade = MathF.Min(1, MathF.Min(arc[i], arc[^1] - arc[i]) / Fade);
                shift[i] = best * endFade;
                if (shift[i].Length() > MaxShift) shift[i] = Vector2.Normalize(shift[i]) * MaxShift;
            }
            for (int i = 0; i < n; i++)
            {
                pts[i] = (double[])pts[i].Clone();
                pts[i][0] += shift[i].X; pts[i][2] += shift[i].Y;
            }
            // Abschnitte auf die neuen Indizes
            foreach (var run in r.Runs) { run.From = map[run.From]; run.To = map[run.To]; }
            r.Points = pts;
            moved++;
        }
        return (moved, squeezed);
    }

    public const float Step = 4f;

    /// <summary>Wie weit das Modell höchstens seitlich von der OSM-Linie reicht (beide Seiten gleich angenommen):
    /// breitere Seite ab Linie plus Versatz und Modellmitte. Mit der halben Breite allein lag z. B. die
    /// Autobahnrampe (ger2: Versatz 2,2 m, Modellmitte −1,5 m) noch am Wirtschaftsweg an.</summary>
    public static float Reach(ResolvedStyle st) =>
        MathF.Max(st.EdgeLeft, st.Width - st.EdgeLeft) + MathF.Abs(st.Offset) + MathF.Abs(st.ModelCenter);

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
}
