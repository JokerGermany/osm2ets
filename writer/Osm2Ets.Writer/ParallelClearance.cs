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

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
}
