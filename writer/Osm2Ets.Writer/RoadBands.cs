// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Fahrbahnen der Karte als Bänder (Linie, linker und rechter Modellrand) für die Platzprüfung von Schildern – auf der gebauten
/// Kurve, nicht auf der Sehne zwischen den Punkten: Die liegt bei langen Stücken bis über einen Meter daneben.
/// </summary>
internal sealed class RoadBands
{
    const float Cell = 20f, Step = 4f, Reach = 2f;
    readonly Dictionary<(int, int), List<(Vector2 A, Vector2 B, float L, float R)>> grid = [];
    static (int, int) Key(Vector2 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));

    public RoadBands(Dictionary<Road, SpeedLimits.Info> info)
    {
        foreach (var (road, i) in info)
        {
            var (l, r) = TerrainClearance.Edges(i.Style); var w = new Vector2(MathF.Max(l, r) + Reach);
            int n = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(road.Node.Position, road.ForwardNode.Position) / Step), 1, 200);
            Vector2 At(int k) { var p = road.InterpolateCurve(k / (float)n).Position; return new(p.X, p.Z); }
            var a = At(0);
            for (int k = 1; k <= n; k++)
            {
                var b = At(k);
                var (x0, z0) = Key(Vector2.Min(a, b) - w); var (x1, z1) = Key(Vector2.Max(a, b) + w);
                for (int x = x0; x <= x1; x++)
                    for (int z = z0; z <= z1; z++)
                    {
                        if (!grid.TryGetValue((x, z), out var list)) grid[(x, z)] = list = [];
                        list.Add((a, b, l, r));
                    }
                a = b;
            }
        }
    }

    /// <summary>Auf einer Fahrbahn oder näher als <paramref name="margin"/> (höchstens 2 m) an ihrem Rand.</summary>
    public bool On(Vector2 p, float margin)
    {
        if (!grid.TryGetValue(Key(p), out var list)) return false;
        foreach (var (a, b, l, r) in list)
        {
            var ab = b - a; float len = ab.Length();
            if (len < 1e-3f) continue;
            var d = ab / len; var ap = p - a; float u = Vector2.Dot(ap, d);
            if (u < -0.5f || u > len + 0.5f) continue;
            float lat = d.X * ap.Y - d.Y * ap.X;   // > 0: rechts (x Osten, z Süden)
            if (lat > -l - margin && lat < r + margin) return true;
        }
        return false;
    }
}
