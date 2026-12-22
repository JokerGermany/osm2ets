// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Höhe des fertigen Geländes (Straßen- und Füllgelände) an einem Punkt: das oberste Dreieck über dem Punkt. Für Dinge, die
/// neben der Straße auf dem Boden stehen – die Höhe der Straße passt dort an Böschungen nicht.
/// Aus: OSM2ETS_NO_SIGN_GROUND=1.
/// </summary>
public sealed class Ground
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SIGN_GROUND") != "1";
    /// <summary>So weit (m) dürfen Schilder dem Boden unter bzw. über Fahrbahnhöhe folgen (tiefer stünden sie halb unter der
    /// Straße; dort bleiben sie auf Fahrbahnhöhe).</summary>
    public const float MaxBelow = 1.2f, MaxAbove = 1.5f;
    const float Cell = 32f;

    readonly List<(RoadTerrain T, Vector3 O)> sides = [];
    readonly Dictionary<(int, int), List<int>> grid = [];
    readonly Dictionary<int, Dictionary<(int, int), Vector3>> points = [];

    public Ground(Map map)
    {
        if (!Enabled) return;
        void Add(RoadTerrain t, Vector3 o)
        {
            if (t?.QuadData?.Offsets is not { Count: > 0 } off) return;
            Vector2 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var v in off) { var p = new Vector2(v.Data.X, v.Data.Z); min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            int id = sides.Count; sides.Add((t, o));
            var c = new Vector2(o.X, o.Z); min += c; max += c;
            for (int x = (int)MathF.Floor(min.X / Cell); x <= (int)MathF.Floor(max.X / Cell); x++)
                for (int z = (int)MathF.Floor(min.Y / Cell); z <= (int)MathF.Floor(max.Y / Cell); z++)
                {
                    if (!grid.TryGetValue((x, z), out var l)) grid[(x, z)] = l = [];
                    l.Add(id);
                }
        }
        foreach (var it in map.MapItems.Values)
            if (it is Road r) { Add(r.Left.Terrain, r.Node.Position); Add(r.Right.Terrain, r.Node.Position); }
            else if (it is Terrain t) { Add(t.Left.Terrain, t.Node.Position); Add(t.Right.Terrain, t.Node.Position); }
    }

    public float? At(Vector2 p)
    {
        if (!grid.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l)) return null;
        float best = float.NaN;
        foreach (int id in l)
        {
            var (t, o) = sides[id]; var q = t.QuadData;
            if (!points.TryGetValue(id, out var at))
            {
                points[id] = at = [];
                foreach (var v in q.Offsets) at[(v.X, v.Y)] = o + v.Data;
            }
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                    if (at.TryGetValue((i, j), out var a) && at.TryGetValue((i + 1, j), out var b) && at.TryGetValue((i + 1, j + 1), out var c) && at.TryGetValue((i, j + 1), out var d))
                    {
                        Tri(a, b, c); Tri(a, c, d);
                    }
        }
        return float.IsNaN(best) ? null : best;

        void Tri(Vector3 a, Vector3 b, Vector3 c)
        {
            float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(det) < 1e-6f) return;
            float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Z)) / det, v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Z)) / det, w = 1 - u - v;
            if (u < -1e-3f || v < -1e-3f || w < -1e-3f) return;
            float y = u * a.Y + v * b.Y + w * c.Y;
            if (!(y <= best)) best = y;
        }
    }

    /// <summary>Boden unter einem Schild der halben Breite half (quer zur Fahrt, side): der tiefste der Pfosten; null ohne Gelände.</summary>
    public float? Under(Vector2 p, Vector2 side, float half = 0)
    {
        if (At(p) is not { } y) return null;
        if (half > 0.6f)
            foreach (float s in new[] { -0.65f, 0.65f })
                if (At(p + side * half * s) is { } y2) y = MathF.Min(y, y2);
        return y;
    }

    /// <summary>Höhe für ein Schild: der Boden, solange er nicht zu weit unter oder über der Fahrbahn liegt.</summary>
    public static float Stand(float? ground, float road) =>
        ground is { } g && g >= road - MaxBelow && g <= road + MaxAbove ? g : road;
}
