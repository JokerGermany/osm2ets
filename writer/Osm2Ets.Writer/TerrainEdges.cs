// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Freier Rand des Straßengeländes, der über dem Boden daneben schwebt: Endet die Böschung einer Straße, bevor sie den Boden (das
/// Füllgelände oder das Gelände einer tieferen Straße) erreicht, oder wird sie von einem Straßenstück zum nächsten schmaler, bleibt
/// dort eine Stufe, unter der man durch die Karte sieht. Die Randpunkte werden auf die Fläche darunter gesenkt, die Böschung davor
/// also steiler. Nach dem Füllgelände aufrufen. Aus: OSM2ETS_NO_TERRAIN_EDGES=1.
/// </summary>
public static class TerrainEdges
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TERRAIN_EDGES") != "1";
    /// <summary>Stufen von Low bis High m werden geschlossen (höhere gehören zu Bauwerken); der Rand taucht so weit (m) unter die Fläche.</summary>
    public const float Low = 0.3f, High = 4.5f, Dip = 0.04f;
    /// <summary>So steil (Höhe je m) wird das Quad davor dadurch höchstens, bis MinDrop m auch steiler.</summary>
    public const float MaxSlope = 2.5f, MinDrop = 2f;
    /// <summary>So nah (m) an der Fahrbahn bleiben Endspalten neben einer Brücke bzw. am freien Straßenende, wie sie sind.</summary>
    public const float NearBridge = 8f, NearEnd = 2.5f;
    /// <summary>So nah (m) an einer anderen Fahrbahn gilt das Gelände als daran angeschlossen.</summary>
    public const float NearRoad = 1.2f;
    /// <summary>So nah (m) nebeneinander gelten zwei Geländeränder als geschlossen.</summary>
    public const float Touch = 0.3f;
    const float Cell = 8f;

    public readonly record struct Result(int Points, float Max);

    public static Result Close(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, Road> first, Dictionary<RoadEntry, Road> last, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        if (!Enabled) return default;
        // Straßenstücke in Reihenfolge je Straße: Nachbarstücke derselben Seite zählen nicht als Fläche daneben
        var seq = new List<(Road R, int Owner, int Index)>();
        for (int o = 0; o < roads.Count; o++)
            if (first.TryGetValue(roads[o], out var it) && last.TryGetValue(roads[o], out var end))
            {
                int i = 0;
                for (var r = it; r is not null; r = ReferenceEquals(r, end) ? null : r.ForwardNode.ForwardItem as Road) seq.Add((r, o, i++));
            }
        // Vierecke je Stück und Seite, für die Frage, ob das Nachbarstück eine Endspalte fortsetzt
        var sheets = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 D)>[seq.Count * 2];
        for (int n = 0; n < seq.Count; n++) { sheets[2 * n] = Quads(seq[n].R.Left.Terrain.QuadData, seq[n].R.Node.Position); sheets[2 * n + 1] = Quads(seq[n].R.Right.Terrain.QuadData, seq[n].R.Node.Position); }
        // freie Randpunkte und die Zellen, in denen sie liegen: äußerste Reihe, dazu die Endspalten, wo das Nachbarstück schmaler ist
        var pts = new List<(int Item, bool Right, Vector3 P, float Run, Vector3 Far)>(); var cells = new HashSet<(int, int)>();
        for (int n = 0; n < seq.Count; n++)
            foreach (bool rs in new[] { false, true })
            {
                var r = seq[n].R; var t = (rs ? r.Right : r.Left).Terrain; var q = t.QuadData;
                if (t.Size <= 0 || q.Rows < 3 || q.Cols < 1 || q.Offsets.Count == 0) continue;
                var o = r.Node.Position; var at = new Dictionary<(int, int), Vector3>();
                foreach (var v in q.Offsets) at[(v.X, v.Y)] = v.Data;
                // Setzt das Nachbarstück das Gelände an der Endspalte fort? Neben einer Brücke (kein Gelände) und am freien Straßenende
                // bleiben die ersten Meter, dort stehen Widerlager bzw. Fahrbahnende
                bool Free(int col, Vector3 v)
                {
                    int m = col == 0 ? n - 1 : n + 1; bool next = m >= 0 && m < seq.Count && seq[m].Owner == seq[n].Owner;
                    var sheet = next ? sheets[2 * m + (rs ? 1 : 0)] : null;
                    if (!at.TryGetValue((col, 1), out var edge)) return false;           // Reihe 0 (Fahrbahnrand) steht nicht in den Daten
                    if (sheet is not { Count: > 0 }) return Flat(v, edge) > (next ? NearBridge : NearEnd);
                    // 5 cm hinter der Spalte
                    var a = at.GetValueOrDefault((col == 0 ? 1 : q.Cols - 1, 1)); var u = new Vector2(edge.X - a.X, edge.Z - a.Z);
                    if (u.LengthSquared() < 1e-4f) return false;
                    u = Vector2.Normalize(u) * 0.05f; float x = o.X + v.X + u.X, z = o.Z + v.Z + u.Y;
                    return !sheet.Any(f => Inside(x, z, f.A, f.B, f.C) || Inside(x, z, f.A, f.C, f.D));
                }
                for (int k = 0; k < q.Offsets.Count; k++)
                {
                    var v = q.Offsets[k];
                    if (v.Y < 2 || !at.TryGetValue((v.X, v.Y - 1), out var inner)) continue;
                    if (v.X == 0 && r.Node.BackwardItem is Prefab || v.X == q.Cols && r.ForwardNode.ForwardItem is Prefab) continue;
                    // äußerste Reihe, auch die davor, wenn sie fast auf ihr liegt (abgeschnittenes Gelände wiederholt den letzten Punkt)
                    int far = v.Y; while (at.ContainsKey((v.X, far + 1))) far++;
                    bool column = (v.X == 0 || v.X == q.Cols) && Free(v.X, v.Data);
                    if (!column && Flat(at[(v.X, far)], v.Data) > 0.5f) continue;
                    var p = o + v.Data; var end = column ? p : o + at[(v.X, far)]; pts.Add((n, rs, p, Flat(v.Data, inner), end));
                    foreach (float dx in new[] { -Touch, Touch }) foreach (float dz in new[] { -Touch, Touch }) cells.Add(Key(end.X + dx, end.Z + dz));
                }
            }
        var grid = new Dictionary<(int, int), List<(Vector3 A, Vector3 B, Vector3 C, int Item, bool Right)>>();
        void Add(List<(Vector3 A, Vector3 B, Vector3 C, Vector3 D)> sheet, int item, bool rs) { foreach (var (a, b, c, d) in sheet) { Tri(a, b, c, item, rs); Tri(a, c, d, item, rs); } }
        void Tri(Vector3 a, Vector3 b, Vector3 c, int item, bool rs)
        {
            var (i0, j0) = Key(MathF.Min(a.X, MathF.Min(b.X, c.X)), MathF.Min(a.Z, MathF.Min(b.Z, c.Z))); var (i1, j1) = Key(MathF.Max(a.X, MathF.Max(b.X, c.X)), MathF.Max(a.Z, MathF.Max(b.Z, c.Z)));
            for (int i = i0; i <= i1; i++) for (int j = j0; j <= j1; j++)
                if (cells.Contains((i, j))) (grid.TryGetValue((i, j), out var l) ? l : grid[(i, j)] = []).Add((a, b, c, item, rs));
        }
        for (int n = 0; n < seq.Count; n++) { Add(sheets[2 * n], n, false); Add(sheets[2 * n + 1], n, true); }
        foreach (var t in map.MapItems.Values.OfType<Terrain>()) { Add(Quads(t.Left.Terrain.QuadData, t.Node.Position), -1, false); Add(Quads(t.Right.Terrain.QuadData, t.Node.Position), -1, true); }
        // Fahrbahnränder: Wo das Gelände bis an eine andere Fahrbahn reicht, schließt es an deren Rand an und bleibt so hoch wie sie
        var edges = new Dictionary<(int, int), List<(Vector3 P, int Item)>>();
        for (int n = 0; n < seq.Count; n++)
        {
            var r = seq[n].R;
            if (!styles.TryGetValue(roads[seq[n].Owner], out var st) || st.Length == 0) continue;
            var (l, rt) = TerrainClearance.Ground(st[Math.Min(seq[n].Index, st.Length - 1)]);
            var chord = r.ForwardNode.Position - r.Node.Position; float len = Flat(r.ForwardNode.Position, r.Node.Position);
            if (len < 0.1f) continue;
            float ra = TerrainFill.Roll(r.Node.Rotation, chord), rb = TerrainFill.Roll(r.ForwardNode.Rotation, chord);
            int m = Math.Max(1, (int)MathF.Ceiling(len));
            for (int i = 0; i <= m; i++)
            {
                float t = i / (float)m; var (p, right) = AreaCheck.Hermite(r, t);
                foreach (float off in new[] { -l, rt })
                {
                    var q = new Vector3(p.X + right.X * off, p.Y + (ra + (rb - ra) * t) * off, p.Z + right.Y * off); var key = ((int)MathF.Floor(q.X / 2), (int)MathF.Floor(q.Z / 2));
                    (edges.TryGetValue(key, out var e) ? e : edges[key] = []).Add((q, n));
                }
            }
        }
        float Floor(Vector3 p, int item)
        {
            float y = float.MinValue; int i = (int)MathF.Floor(p.X / 2), j = (int)MathF.Floor(p.Z / 2);
            for (int x = i - 1; x <= i + 1; x++) for (int z = j - 1; z <= j + 1; z++)
                foreach (var (q, n) in edges.GetValueOrDefault((x, z)) ?? [])
                    if ((seq[n].Owner != seq[item].Owner || Math.Abs(seq[n].Index - seq[item].Index) > 5) && Flat(q, p) < NearRoad && MathF.Abs(q.Y - p.Y) < 2) y = MathF.Max(y, q.Y - 0.08f);
            return y;
        }
        // oberste Fläche an der Stelle, ohne das eigene Stück und seine Nachbarn
        float Top(Vector3 p, int item, bool rs)
        {
            float top = float.NegativeInfinity;
            // Gelände der Straße gegenüber stößt oft genau am Rand an: ein Stück daneben mitprüfen
            for (int s = 0; s < 9; s++)
            {
                float x = p.X + (s == 0 ? 0 : Touch * MathF.Cos(s * MathF.PI / 4)), z = p.Z + (s == 0 ? 0 : Touch * MathF.Sin(s * MathF.PI / 4));
                foreach (var (a, b, c, i2, s2) in grid.GetValueOrDefault(Key(x, z)) ?? [])
                {
                    if (s > 0 && i2 < 0 || i2 >= 0 && s2 == rs && seq[i2].Owner == seq[item].Owner && Math.Abs(seq[i2].Index - seq[item].Index) <= 1) continue;
                    float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                    if (MathF.Abs(det) < 1e-6f) continue;
                    float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det, v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det, w = 1 - u - v;
                    if (u < -1e-3f || v < -1e-3f || w < -1e-3f) continue;
                    top = MathF.Max(top, u * a.Y + v * b.Y + w * c.Y);
                }
            }
            return top;
        }
        var drop = new float[pts.Count];
        for (int n = 0; n < pts.Count; n++)
        {
            var (item, rs, p, run, end) = pts[n]; float gap = end.Y - Top(end, item, rs);       // liegt der äußerste Punkt an, bleiben auch die dicht davor
            if (gap <= Low || gap >= High) continue;
            drop[n] = MathF.Max(0, MathF.Min(MathF.Min(p.Y - end.Y + gap + Dip, MathF.Max(MinDrop, MaxSlope * run)), p.Y - Floor(p, item)));
        }
        // der gemeinsame Punkt zweier Stücke bleibt einer, auch wenn er nur bei einem frei liegt
        var same = new Dictionary<(int, int, bool), List<(Vector3 P, float Low)>>();
        for (int n = 0; n < pts.Count; n++)
            if (drop[n] > 0)
            {
                var key = Same(pts[n].P, pts[n].Right);
                (same.TryGetValue(key, out var l) ? l : same[key] = []).Add((pts[n].P, pts[n].P.Y - drop[n]));
            }
        float Lowest(Vector3 p, bool rs)
        {
            float low = float.MaxValue; var (i, j, _) = Same(p, rs);
            for (int x = i - 1; x <= i + 1; x++) for (int z = j - 1; z <= j + 1; z++)
                if (same.TryGetValue((x, z, rs), out var l))
                    foreach (var e in l) if (Flat(e.P, p) < 0.05f && MathF.Abs(e.P.Y - p.Y) < 0.3f) low = MathF.Min(low, e.Low);
            return low;
        }
        int count = 0; float max = 0;
        for (int n = 0; n < seq.Count; n++)
            foreach (bool rs in new[] { false, true })
            {
                var r = seq[n].R; var q = (rs ? r.Right : r.Left).Terrain.QuadData; float oy = r.Node.Position.Y;
                for (int k = 0; k < q.Offsets.Count; k++)
                {
                    var v = q.Offsets[k];
                    if (v.Y < 2) continue;
                    float low = Lowest(r.Node.Position + v.Data, rs);
                    if (oy + v.Data.Y <= low) continue;
                    max = MathF.Max(max, oy + v.Data.Y - low); count++;
                    v.Data.Y = low - oy; q.Offsets[k] = v;
                }
            }
        return new(count, max);

        static bool Inside(float x, float z, Vector3 a, Vector3 b, Vector3 c)
        {
            float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(det) < 1e-6f) return false;
            float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det, v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det;
            return u > -2e-3f && v > -2e-3f && u + v < 1.002f;
        }
        static List<(Vector3, Vector3, Vector3, Vector3)> Quads(TerrainQuadData q, Vector3 o)
        {
            var l = new List<(Vector3, Vector3, Vector3, Vector3)>(); var at = new Dictionary<(int, int), Vector3>(q.Offsets.Count);
            foreach (var v in q.Offsets) at[(v.X, v.Y)] = o + v.Data;
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                    if (at.TryGetValue((i, j), out var a) && at.TryGetValue((i + 1, j), out var b) && at.TryGetValue((i + 1, j + 1), out var c) && at.TryGetValue((i, j + 1), out var d)) l.Add((a, b, c, d));
            return l;
        }

        static (int, int, bool) Same(Vector3 p, bool rs) => ((int)MathF.Floor(p.X * 4), (int)MathF.Floor(p.Z * 4), rs);
        static (int, int) Key(float x, float z) => ((int)MathF.Floor(x / Cell), (int)MathF.Floor(z / Cell));
        static float Flat(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
    }
}
