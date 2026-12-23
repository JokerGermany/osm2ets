// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Maße eines Schilds um seinen Knoten (m, quer zur Blickrichtung des Fahrers, rechts positiv): Tafel von Left bis Right,
/// Unterkante Lower über dem Knoten, Pfosten bei Posts.
/// </summary>
public sealed record SignShape(float Left, float Right, float Lower, params float[] Posts)
{
    /// <summary>So viel Luft (m) bleibt zwischen Boden und Tafel.</summary>
    public const float Air = 0.35f;
    /// <summary>So weit (m) vor der Tafel zählt der Boden mit: Ein Hang davor verdeckt sie.</summary>
    public const float Front = 5f;

    /// <summary>Freistehende Tafel der halben Breite half (Autobahn: Unterkante 1,45 m, Wegweiser an Kreuzungen 1 m); darunter ein
    /// Schild an einem Pfosten.</summary>
    public static SignShape Of(float half) => half > 0.6f ? new(-half, half, half > 1 ? 1.45f : 1f, -0.65f * half, 0, 0.65f * half) : new(-0.3f, 0.3f, 2f, 0f);

    /// <summary>„Ausfahrt“: Der Knoten sitzt am linken Pfosten.</summary>
    public static readonly SignShape Gore = new(-0.35f, 3.45f, 1.68f, 0, 2.42f);
}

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
    /// <summary>Platz im Hang für Tafeln schaffen; aus: OSM2ETS_NO_SIGN_NICHES=1.</summary>
    public static bool Niches = Environment.GetEnvironmentVariable("OSM2ETS_NO_SIGN_NICHES") != "1";
    /// <summary>Weiter (m) um die Tafel bleiben die Eckpunkte großer Geländevierecke stehen.</summary>
    const float NicheReach = 7f;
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

    Dictionary<(int, int), Vector3> Points(int id)
    {
        if (points.TryGetValue(id, out var at)) return at;
        var (t, o) = sides[id]; points[id] = at = [];
        foreach (var v in t.QuadData.Offsets) at[(v.X, v.Y)] = o + v.Data;
        return at;
    }

    public float? At(Vector2 p)
    {
        if (!grid.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l)) return null;
        float best = float.NaN;
        foreach (int id in l)
        {
            var q = sides[id].T.QuadData; var at = Points(id);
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

    /// <summary>Boden unter einem Schild (side: quer zur Blickrichtung, rechts): der tiefste der Pfosten; null ohne Gelände.</summary>
    public float? Under(Vector2 p, Vector2 side, SignShape shape)
    {
        if (At(p) is not { } y) return null;
        foreach (float s in shape.Posts)
            if (s != 0 && At(p + side * s) is { } y2) y = MathF.Min(y, y2);
        return y;
    }

    /// <summary>So weit (m) ragt der Boden unter und vor einer Tafel in den Raum, der unter ihr frei sein soll; 0: genug Luft.
    /// y: Höhe des Knotens, dir: Blickrichtung des Fahrers.</summary>
    public float Buried(Vector2 p, Vector2 dir, SignShape shape, float y)
    {
        var side = new Vector2(-dir.Y, dir.X); float top = y + shape.Lower - SignShape.Air, over = 0;
        foreach (float a in new[] { 0.2f, -1f, -SignShape.Front / 2, -SignShape.Front })
            for (int k = 0; k <= 4; k++)
                if (At(p + side * (shape.Left + (shape.Right - shape.Left) * k / 4) + dir * a) is { } g) over = MathF.Max(over, g - top);
        return over;
    }

    /// <summary>Platz im Hang für eine Tafel, die sonst in der Erde steckte: Die Eckpunkte aller Geländevierecke unter und vor ihr
    /// kommen auf höchstens Unterkante - Luft. Ergebnis: Anzahl der gesenkten Punkte.</summary>
    public int Niche(Vector2 p, Vector2 dir, SignShape shape, float y)
    {
        if (!Niches || Buried(p, dir, shape, y) <= 0.05f) return 0;
        var side = new Vector2(-dir.Y, dir.X); float top = y + shape.Lower - SignShape.Air; int n = 0;
        var near = new HashSet<int>(); var c = p - dir * (SignShape.Front / 2); int r = 1 + (int)(SignShape.Front / Cell);
        for (int x = -r; x <= r; x++)
            for (int z = -r; z <= r; z++)
                if (grid.TryGetValue(((int)MathF.Floor(c.X / Cell) + x, (int)MathF.Floor(c.Y / Cell) + z), out var l)) near.UnionWith(l);
        (float U, float V) Local(Vector3 v) { var d = new Vector2(v.X, v.Z) - p; return (Vector2.Dot(d, side), Vector2.Dot(d, dir)); }
        var moved = new List<Vector2>();
        foreach (int id in near)
        {
            var q = sides[id].T.QuadData; var at = Points(id); var low = new HashSet<(int, int)>();
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                {
                    (int, int)[] k = [(i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1)];
                    if (!k.All(at.ContainsKey)) continue;
                    var w = k.Select(x => Local(at[x])).ToList();
                    if (w.Max(t => t.U) < shape.Left - 0.2f || w.Min(t => t.U) > shape.Right + 0.2f || w.Max(t => t.V) < -SignShape.Front || w.Min(t => t.V) > 0.6f) continue;
                    foreach (var x in k)
                        if (at[x].Y > top && Local(at[x]) is var (u, v) && u < shape.Right + NicheReach && u > shape.Left - NicheReach && v < NicheReach && v > -SignShape.Front - NicheReach) low.Add(x);
                }
            foreach (var x in low) moved.Add(new(at[x].X, at[x].Z));
            n += Set(id, low, top);
        }
        // gleiche Punkte der Nachbarstreifen mit senken, sonst klafft die Naht
        foreach (int id in near)
            n += Set(id, Points(id).Where(kv => kv.Value.Y > top && moved.Any(m => Vector2.DistanceSquared(m, new(kv.Value.X, kv.Value.Z)) < 9e-4f)).Select(kv => kv.Key).ToHashSet(), top);
        return n;
    }

    int Set(int id, HashSet<(int, int)> low, float y)
    {
        if (low.Count == 0) return 0;
        var (t, o) = sides[id]; var off = t.QuadData.Offsets; var at = Points(id);
        for (int k = 0; k < off.Count; k++)
        {
            var v = off[k];
            if (!low.Contains((v.X, v.Y))) continue;
            off[k] = new VertexData { X = v.X, Y = v.Y, Data = v.Data with { Y = y - o.Y } };
            at[(v.X, v.Y)] = o + off[k].Data;
        }
        return low.Count;
    }

    /// <summary>Höhe für ein Schild: der Boden, solange er nicht zu weit unter oder über der Fahrbahn liegt. Bis zum Doppelten von MaxBelow
    /// steht es an dieser Grenze, sonst schwebte der Pfosten bei 1,21 m Unterschied um 1,21 m und bei 1,19 m gar nicht.</summary>
    public static float Stand(float? ground, float road) =>
        ground is { } g && g >= road - 2 * MaxBelow && g <= road + MaxAbove ? MathF.Max(g, road - MaxBelow) : road;
}
