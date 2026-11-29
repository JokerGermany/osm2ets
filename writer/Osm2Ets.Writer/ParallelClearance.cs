// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Nebenstraßen, die dicht neben einer anderen Straße herlaufen (in OSM oft nur wenige Meter Abstand, im Spiel
/// sind die Modelle breiter), seitlich wegrücken, bis zwischen den Fahrbahnrändern (Breite laut Zuordnung) <see cref="Gap"/> m frei
/// sind – mit 1 m berührten sich im Spiel noch die Ränder (Bankette).
/// Verschoben wird die Straße der niedrigeren Klasse (bei gleicher Klasse keine), nur wo beide fast parallel laufen
/// (≤ <see cref="MaxAngleDeg"/>°) und auf gleicher Höhe liegen (≤ <see cref="MaxDy"/> m); Brücken und Tunnel bleiben.
/// Zu den Enden der Straße hin klingt die Verschiebung über <see cref="Fade"/> m aus – dort hängen Kreuzungen und
/// Prefabs. Höchstens <see cref="MaxShift"/> m. Aus: OSM2ETS_NO_PARALLEL=1.
/// </summary>
public static class ParallelClearance
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARALLEL") != "1";
    public const float Gap = 3f, MaxAngleDeg = 30f, MaxDy = 3f, Fade = 20f, MaxShift = 8f;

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

    public static int Apply(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        if (!Enabled) return 0;
        var segs = new List<(RoadEntry R, int K, Vector2 A, Vector2 B, float Y, float Half, int Rank)>();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st)) continue;
            for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
            {
                var run = r.Runs.FirstOrDefault(x => k >= x.From && k < x.To) ?? r.Runs[0];
                if (run.Bridge || run.Tunnel) continue;
                segs.Add((r, k, P(r.Points[k]), P(r.Points[k + 1]), (float)r.Points[k][1], st[k].Width / 2, Rank(run.Highway)));
            }
        }
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            for (int x = (int)MathF.Floor((MathF.Min(s.A.X, s.B.X) - 20) / cell); x <= (int)MathF.Floor((MathF.Max(s.A.X, s.B.X) + 20) / cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(s.A.Y, s.B.Y) - 20) / cell); z <= (int)MathF.Floor((MathF.Max(s.A.Y, s.B.Y) + 20) / cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(i);
        }
        int moved = 0;
        float cosMax = MathF.Cos(MaxAngleDeg * MathF.PI / 180);
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st) || r.Points.Count < 3) continue;
            int n = r.Points.Count;
            var arc = new float[n];
            for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
            var shift = new Vector2[n];
            for (int i = 1; i < n - 1; i++)
            {
                int k = Math.Min(i, st.Length - 1);
                var run = r.Runs.FirstOrDefault(x => i >= x.From && i <= x.To) ?? r.Runs[0];
                if (run.Bridge || run.Tunnel) continue;
                float fade = MathF.Min(1, MathF.Min(arc[i], arc[^1] - arc[i]) / Fade);
                if (fade <= 0) continue;
                var p = P(r.Points[i]);
                var dir = Vector2.Normalize(P(r.Points[i + 1]) - P(r.Points[i - 1]));
                float y = (float)r.Points[i][1], half = st[k].Width / 2;
                int rank = Rank(run.Highway);
                if (!grid.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell)), out var cand)) continue;
                Vector2 push = Vector2.Zero;
                foreach (int j in cand)
                {
                    var o = segs[j];
                    if (o.R == r || o.Rank <= rank || MathF.Abs(o.Y - y) > MaxDy) continue;
                    var ab = o.B - o.A; float l2 = ab.LengthSquared();
                    if (l2 < 1e-4f) continue;
                    if (MathF.Abs(Vector2.Dot(Vector2.Normalize(ab), dir)) < cosMax) continue;
                    float t = Math.Clamp(Vector2.Dot(p - o.A, ab) / l2, 0, 1);
                    var q = o.A + ab * t;
                    float d = Vector2.Distance(p, q);
                    float need = half + o.Half + Gap - d;
                    if (need <= 0 || d < 0.1f) continue;
                    var away = (p - q) / d;
                    if (Vector2.Dot(away, push) < need) push += away * (need - MathF.Max(0, Vector2.Dot(away, push)));
                }
                if (push == Vector2.Zero) continue;
                if (push.Length() > MaxShift) push = Vector2.Normalize(push) * MaxShift;
                shift[i] = push * fade;
            }
            bool any = false;
            for (int i = 1; i < n - 1; i++)
                if (shift[i] != Vector2.Zero)
                {
                    r.Points[i][0] += shift[i].X; r.Points[i][2] += shift[i].Y;
                    any = true;
                }
            if (any) moved++;
        }
        return moved;
    }

    /// <summary>Sichtstücke (Rolle 'visible', nur zur Ansicht) dort weglassen, wo sie fast parallel und auf gleicher
    /// Höhe so dicht neben einer anderen Straße laufen, dass zwischen den Fahrbahnrändern weniger als
    /// <see cref="Gap"/> m frei bleiben (z. B. ein Wirtschaftsweg innen an einer Autobahnschleife) – Verschieben gab
    /// dort Knicke und Kreuzungen. Die verdächtigen Stellen werden um <see cref="DropPad"/> m erweitert; übrig
    /// bleibende Stücke unter <see cref="DropMin"/> m entfallen. Läuft vor der Kreuzungsplanung; neue Enden sind
    /// "cut". Rückgabe: weggelassene Meter.</summary>
    public static double DropVisibleBeside(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        if (!Enabled) return 0;
        var segs = new List<(RoadEntry R, Vector2 A, Vector2 B, float Y, float Half)>();
        foreach (var r in roads)
            foreach (var run in r.Runs)
            {
                if (run.Bridge || run.Tunnel) continue;
                for (int k = run.From; k < run.To; k++)
                    segs.Add((r, P(r.Points[k]), P(r.Points[k + 1]), (float)r.Points[k][1], halfWidth(run)));
            }
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < segs.Count; i++)
        {
            var sg = segs[i];
            for (int x = (int)MathF.Floor((MathF.Min(sg.A.X, sg.B.X) - 20) / cell); x <= (int)MathF.Floor((MathF.Max(sg.A.X, sg.B.X) + 20) / cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(sg.A.Y, sg.B.Y) - 20) / cell); z <= (int)MathF.Floor((MathF.Max(sg.A.Y, sg.B.Y) + 20) / cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(i);
        }
        float cosMax = MathF.Cos(MaxAngleDeg * MathF.PI / 180);
        double dropped = 0;
        var result = new List<RoadEntry>();
        foreach (var r in roads)
        {
            if (r.Role != "visible" || r.Runs.Any(x => x.Bridge || x.Tunnel) || r.Points.Count < 2) { result.Add(r); continue; }
            // dicht abtasten (≤ 2 m), je Abtastpunkt prüfen
            var dense = new List<(Vector2 P, int Seg, float T)>();
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var a = P(r.Points[k]); var b = P(r.Points[k + 1]);
                int m = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 2));
                for (int j = 0; j < m; j++) dense.Add((Vector2.Lerp(a, b, j / (float)m), k, j / (float)m));
            }
            dense.Add((P(r.Points[^1]), r.Points.Count - 1, 0));
            var arc = new float[dense.Count];
            for (int i = 1; i < dense.Count; i++) arc[i] = arc[i - 1] + Vector2.Distance(dense[i - 1].P, dense[i].P);
            var bad = new bool[dense.Count];
            for (int i = 0; i < dense.Count; i++)
            {
                var p = dense[i].P;
                int k = Math.Min(dense[i].Seg, r.Points.Count - 2);
                var dir = P(r.Points[k + 1]) - P(r.Points[k]);
                if (dir.LengthSquared() < 1e-6f) continue;
                dir = Vector2.Normalize(dir);
                var run = r.Runs.FirstOrDefault(x => k >= x.From && k < x.To) ?? r.Runs[0];
                float half = halfWidth(run), y = (float)r.Points[k][1];
                if (!grid.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell)), out var cand)) continue;
                foreach (int j in cand)
                {
                    var o = segs[j];
                    if (o.R == r || o.R.Role == "visible" || MathF.Abs(o.Y - y) > MaxDy) continue;
                    var ab = o.B - o.A; float l2 = ab.LengthSquared();
                    if (l2 < 1e-4f || MathF.Abs(Vector2.Dot(Vector2.Normalize(ab), dir)) < cosMax) continue;
                    float t = Math.Clamp(Vector2.Dot(p - o.A, ab) / l2, 0, 1);
                    if (Vector2.Distance(p, o.A + ab * t) < half + o.Half + Gap) { bad[i] = true; break; }
                }
            }
            if (!bad.Any(b => b)) { result.Add(r); continue; }
            var drop = new bool[dense.Count];
            for (int i = 0; i < dense.Count; i++)
                if (bad[i])
                    for (int j = 0; j < dense.Count; j++)
                        if (MathF.Abs(arc[j] - arc[i]) <= DropPad) drop[j] = true;
            int piece = 0;
            for (int a = 0; a < dense.Count;)
            {
                if (drop[a]) { a++; continue; }
                int b = a;
                while (b + 1 < dense.Count && !drop[b + 1]) b++;
                if (arc[b] - arc[a] >= DropMin)
                {
                    // Punkte: Abtastpunkt a, alle Originalknoten dazwischen, Abtastpunkt b
                    var pts = new List<double[]>();
                    var idx = new List<int>();          // Original-Segment je Punkt
                    double[] At(int i)
                    {
                        int k = Math.Min(dense[i].Seg, r.Points.Count - 1);
                        if (k >= r.Points.Count - 1) return (double[])r.Points[^1].Clone();
                        var p0 = r.Points[k]; var p1 = r.Points[k + 1]; double t = dense[i].T;
                        return [p0[0] + (p1[0] - p0[0]) * t, p0[1] + (p1[1] - p0[1]) * t, p0[2] + (p1[2] - p0[2]) * t];
                    }
                    pts.Add(At(a)); idx.Add(Math.Min(dense[a].Seg, r.Points.Count - 2));
                    for (int k = dense[a].Seg + 1; k <= Math.Min(dense[b].Seg, r.Points.Count - 1); k++)
                    {
                        if (k == dense[b].Seg && dense[b].T == 0 && b == dense.Count - 1) break;
                        pts.Add((double[])r.Points[k].Clone()); idx.Add(Math.Min(k, r.Points.Count - 2));
                    }
                    var last = At(b);
                    if (Math.Abs(last[0] - pts[^1][0]) + Math.Abs(last[2] - pts[^1][2]) > 0.05) { pts.Add(last); idx.Add(Math.Min(dense[b].Seg, r.Points.Count - 2)); }
                    if (pts.Count >= 2)
                    {
                        var runs = new List<RunEntry>();
                        for (int q = 0; q + 1 < pts.Count; q++)
                        {
                            var src = r.Runs.FirstOrDefault(x => idx[q] >= x.From && idx[q] < x.To) ?? r.Runs[^1];
                            if (runs.Count > 0 && ReferenceEquals(runs[^1].Tag, src)) runs[^1].To = q + 1;
                            else { var c = src.Span(q, q + 1); c.Tag = src; runs.Add(c); }
                        }
                        result.Add(new RoadEntry
                        {
                            Id = $"{r.Id}b{piece++}", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Closed = false,
                            Start = a == 0 ? r.Start : new EndInfo { Kind = "cut" },
                            End = b == dense.Count - 1 ? r.End : new EndInfo { Kind = "cut" },
                            LengthM = arc[b] - arc[a], Points = pts, Runs = runs,
                        });
                    }
                }
                a = b + 1;
            }
            dropped += r.LengthM - result.Where(x => x.Id.StartsWith(r.Id + "b")).Sum(x => x.LengthM);
        }
        roads.Clear();
        roads.AddRange(result);
        return dropped;
    }

    public const float DropPad = 5f, DropMin = 30f;

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
}
