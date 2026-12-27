// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Zufahrten, die man nur sieht, dicht neben einer anderen Straße: In OSM liegen die Linien 4 m auseinander, die Modelle sind breiter, und beide Fahrbahnen
/// lagen halb übereinander. Die unwichtigere rückt zur Seite, bis <see cref="Gap"/> m Grün dazwischen frei sind; Straßen verschiedener Klasse hält schon
/// <see cref="ParallelClearance"/> auseinander. Aus: OSM2ETS_NO_LANEGAPS=1.
/// </summary>
public static class LaneGaps
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_LANEGAPS") != "1";
    /// <summary>Abstand (m) der Fahrbahnränder; so weit rückt eine Zufahrt höchstens; auf so vielen m klingt der Versatz aus.</summary>
    public const float Gap = 0.8f, MaxMove = 3f, Fade = 18f;
    /// <summary>Nur nebeneinander (höchstens rund 25°) und auf gleicher Höhe (m); liegen die Linien dichter (m) beisammen, laufen sie ineinander.</summary>
    public const float MinParallel = 0.9f, MaxDy = 1.5f, Merged = 1.5f;

    /// <param name="edges">Abstand des linken und rechten Fahrbahnrands von der Straßenlinie (m).</param>
    /// <returns>Je verschobene Straße Name und größter Versatz.</returns>
    public static List<(string Id, float M)> Apply(List<RoadEntry> roads, Func<RunEntry, (float Left, float Right)> edges)
    {
        var res = new List<(string, float)>(); if (!Enabled) return res;
        static Vector2 P(double[] q) => new((float)q[0], (float)q[2]);
        static RunEntry RunOf(RoadEntry r, int seg) => r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? r.Runs[^1];
        static bool Sight(RoadEntry r) => r.Runs.All(x => x is { Highway: "service", Role: MappingConfig.VisibleRole, Bridge: false, Tunnel: false });
        var ways = roads.Where(r => r.Points.Count > 1 && !MapWriter.IsRail(r) && !r.Runs.All(Junctions.IsMinorWay)).ToList();
        // Wer weicht: von zwei Zufahrten die kürzere
        var order = ways.Select((r, i) => (R: r, Key: (Sight(r) ? 0 : 1, Interchanges.ArcLengthOf(r), i))).ToDictionary(x => x.R, x => x.Key);
        const float cell = 30; var grid = new Dictionary<(int, int), List<(RoadEntry R, int Seg)>>();
        static (int, int) Cell(Vector2 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell));
        foreach (var r in ways)
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]); var (x0, z0) = Cell(Vector2.Min(a, b) - new Vector2(12)); var (x1, z1) = Cell(Vector2.Max(a, b) + new Vector2(12));
                for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add((r, i));
            }
        // zweiter Durchgang: An ihren Enden liegt die unwichtigere fest, dort weicht die andere
        foreach (bool first in new[] { true, false })
        foreach (var r in ways.Where(Sight).OrderBy(r => order[r]))
        {
            int n = r.Points.Count; var arc = new float[n]; for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
            var push = new Vector2[n]; bool any = false;
            for (int i = 1; i < n - 1; i++)
            {
                Vector2 p = P(r.Points[i]), u = P(r.Points[i + 1]) - P(r.Points[i - 1]); if (u.LengthSquared() < 1e-4f || !grid.TryGetValue(Cell(p), out var near)) continue;
                u = Vector2.Normalize(u); var side = new Vector2(-u.Y, u.X); var (left, right) = edges(RunOf(r, i));   // side: rechts in Fahrtrichtung
                // fehlender Platz und Luft auf beiden Seiten
                float needR = 0, needL = 0, freeR = float.MaxValue, freeL = float.MaxValue; bool merged = false;
                foreach (var (o, seg) in near)
                {
                    if (o == r) continue;
                    Vector2 a = P(o.Points[seg]), d = P(o.Points[seg + 1]) - a; float len = d.Length(); if (len < 0.1f) continue;
                    d /= len; float t = Vector2.Dot(p - a, d), dot = Vector2.Dot(d, u); if (t < 0 || t > len || MathF.Abs(dot) < MinParallel) continue;
                    if (Math.Abs(o.Points[seg][1] + (o.Points[seg + 1][1] - o.Points[seg][1]) * t / len - r.Points[i][1]) > MaxDy) continue;
                    float off = Vector2.Dot(a + d * t - p, side), dist = MathF.Abs(off); if (dist < Merged) { merged = true; break; }
                    var (ol, or) = edges(RunOf(o, seg)); bool onRight = off > 0;
                    // ihr Rand auf dieser Seite: Läuft sie in derselben Richtung, ist es der linke, wenn sie rechts liegt
                    float room = dist - (onRight ? right : left) - (onRight == dot > 0 ? ol : or) - Gap;
                    if (first ? room < 0 && order[o].CompareTo(order[r]) > 0 : room < -0.2f && order[o].CompareTo(order[r]) < 0) { if (onRight) needR = MathF.Max(needR, -room); else needL = MathF.Max(needL, -room); }
                    if (onRight) freeR = MathF.Min(freeR, room); else freeL = MathF.Min(freeL, room);
                }
                if (merged || needR == 0 && needL == 0 || needR > 0 && needL > 0) continue;
                float need = MathF.Max(needR, needL); if (need > MaxMove) continue;
                push[i] = needR > 0 ? -side * MathF.Min(need, MathF.Max(0, freeL)) : side * MathF.Min(need, MathF.Max(0, freeR)); any |= push[i] != Vector2.Zero;
            }
            if (!any) continue;
            var move = new Vector2[n]; float most = 0;
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                    if (push[j] != Vector2.Zero && 1 - MathF.Abs(arc[i] - arc[j]) / Fade is > 0 and var f && push[j].Length() * f > move[i].Length()) move[i] = push[j] * f;
                move[i] *= Math.Clamp(MathF.Min(arc[i], arc[^1] - arc[i]) / Fade, 0, 1); most = MathF.Max(most, move[i].Length());
            }
            if (most < 0.1f) continue;
            for (int i = 0; i < n; i++) { r.Points[i][0] += move[i].X; r.Points[i][2] += move[i].Y; }
            r.LengthM = Interchanges.ArcLengthOf(r); res.Add((r.Id, most));
        }
        return res;
    }
}
