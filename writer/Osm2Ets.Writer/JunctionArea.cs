// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>Fläche einer Kreuzung samt Bankett, wie das Gelände sie braucht: Abstand zum Rand und Höhe der Oberfläche.</summary>
internal sealed class JunctionArea
{
    const float Cell = 4f;
    readonly Vector3[] rim, points;
    /// <summary>Dreiecke der Oberfläche nach Zellen (Nummer ihres ersten Punkts).</summary>
    readonly Dictionary<(int, int), List<int>> cells = [];
    public readonly Vector2 Min, Max;
    /// <summary>Formt sie das Gelände? Auf Brücken und in Tunneln nicht.</summary>
    public readonly bool Shapes;

    /// <summary>Freie Enden der Straße: Lage und Richtung in die Fläche hinein.</summary>
    readonly (Vector2 P, Vector2 In)[] open;

    public JunctionArea(JunctionEntry e)
    {
        open = [.. e.Nodes.Where(n => n.Free).Select(n => (new Vector2((float)(e.Centre[0] + n.Position[0]), (float)(e.Centre[2] + n.Position[2])), Vector2.Normalize(new((float)n.Direction[0], (float)n.Direction[2]))))];
        Shapes = e.Span is null;
        rim = [.. e.Rim.Select(p => new Vector3((float)p[0], (float)p[1], (float)p[2]))];
        Min = new(rim.Min(p => p.X), rim.Min(p => p.Z)); Max = new(rim.Max(p => p.X), rim.Max(p => p.Z));
        var l = new List<Vector3>();
        foreach (string name in Junctions.Surfaces)
            if (e.Meshes.TryGetValue(name, out var m))
                foreach (int i in m.Triangles)
                    l.Add(new((float)(e.Centre[0] + m.Vertices[i * m.Stride]), (float)(e.Centre[1] + m.Vertices[i * m.Stride + 1]), (float)(e.Centre[2] + m.Vertices[i * m.Stride + 2])));
        points = [.. l];
        for (int k = 0; k < points.Length; k += 3)
        {
            Vector3 a = Vector3.Min(Vector3.Min(points[k], points[k + 1]), points[k + 2]), b = Vector3.Max(Vector3.Max(points[k], points[k + 1]), points[k + 2]);
            for (int i = (int)MathF.Floor(a.X / Cell); i <= (int)MathF.Floor(b.X / Cell); i++)
                for (int j = (int)MathF.Floor(a.Z / Cell); j <= (int)MathF.Floor(b.Z / Cell); j++)
                {
                    if (!cells.TryGetValue((i, j), out var c)) cells[(i, j)] = c = [];
                    c.Add(k);
                }
        }
    }

    /// <summary>Abstand zum Rand (innen negativ) mit der Höhe der nächsten Stelle bzw. der Oberfläche und dieser Stelle; null: weiter als <paramref name="reach"/>.</summary>
    public (float Edge, float Y, Vector2 Q)? At(Vector2 p, float reach)
    {
        if (p.X < Min.X - reach || p.Y < Min.Y - reach || p.X > Max.X + reach || p.Y > Max.Y + reach) return null;
        float best = float.MaxValue, y = 0; bool inside = false; var q = p;
        for (int i = 0, j = rim.Length - 1; i < rim.Length; j = i++)
        {
            Vector3 a = rim[j], b = rim[i];
            if ((a.Z > p.Y) != (b.Z > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Z) / (b.Z - a.Z) + a.X) inside = !inside;
            float dx = b.X - a.X, dz = b.Z - a.Z, l = dx * dx + dz * dz;
            float u = l < 1e-9f ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Z) * dz) / l, 0, 1);
            float ex = a.X + dx * u - p.X, ez = a.Z + dz * u - p.Y, d = ex * ex + ez * ez;
            if (d < best) { best = d; y = a.Y + (b.Y - a.Y) * u; q = new(p.X + ex, p.Y + ez); }
        }
        float edge = MathF.Sqrt(best);
        if (inside) return (-edge, Surface(p) ?? y, p);
        return edge < reach ? (edge, y, q) : null;
    }

    /// <summary>Abstand eines Punkts zum nächsten freien Ende der Straße.</summary>
    public float End(Vector2 p)
    {
        float d = float.PositiveInfinity;
        foreach (var (q, n) in open) if (MathF.Abs((p - q).X * n.Y - (p - q).Y * n.X) < 40) d = MathF.Min(d, MathF.Abs(Vector2.Dot(p - q, n)));
        return d;
    }

    /// <summary>Höhe der Fahrbahn, des Banketts oder der Insel an einem Punkt.</summary>
    float? Surface(Vector2 p)
    {
        if (!cells.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l)) return null;
        foreach (int k in l)
        {
            Vector3 a = points[k], b = points[k + 1] - a, c = points[k + 2] - a;
            float det = b.X * c.Z - b.Z * c.X;
            if (MathF.Abs(det) < 1e-6f) continue;
            float x = p.X - a.X, z = p.Y - a.Z, u = (x * c.Z - z * c.X) / det, v = (b.X * z - b.Z * x) / det;
            if (u >= -1e-3f && v >= -1e-3f && u + v <= 1.001f) return a.Y + b.Y * u + c.Y * v;
        }
        return null;
    }
}
