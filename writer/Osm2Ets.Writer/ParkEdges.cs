// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Gerade Ränder für Parkplatzflächen: Gelände wird je Quad bemalt, ein schräg durch das Raster laufender Rand gäbe
/// Zacken. Deshalb werden die Rasterpunkte neben dem Rand waagrecht auf ihn gezogen; danach liegt (fast) jedes Quad
/// ganz innen oder ganz außen. Randpunkte eines Geländestücks wandern nur entlang des Stückrands (keine Löcher zum
/// Nachbarstück). Aus: OSM2ETS_PARK_SNAP=0.
/// </summary>
public static class ParkEdges
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_PARK_SNAP") != "0";
    /// <summary>Umrisse der Parkplätze (ohne Wiederholung des ersten Punkts), aus <see cref="CarParks.Plan"/>.</summary>
    public static readonly List<Vector2[]> Shapes = [];
    public static int Moved;
    /// <summary>So weit (m) darf eine Kante nach außen rücken, damit die Stellplätze an ihr auf der Fläche stehen.</summary>
    public const float MaxGrow = 2.2f;
    /// <summary>So weit (m) reicht der Asphalt unter den Rand einer Zufahrt vor der Kante.</summary>
    public const float RoadLap = 0.3f;
    const float Eps = 0.01f;
    /// <summary>So weit (m) rückt ein übriggebliebener Punkt höchstens auf den Rand; an der Naht zweier Stücke bis <see cref="Seam"/> vor den Nachbarn, höchstens <see cref="SeamStep"/>.</summary>
    const float Tip = 2.5f, Seam = 0.15f, SeamStep = 4.5f;

    /// <summary>Punkte am Rand eines Geländestücks, die entlang des Rands zu ihrem Nachbarn rücken sollen.</summary>
    internal static readonly List<(Vector3 From, Vector3 Next)> Pending = [];

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>Vorgemerkte Randpunkte verschieben: nur, wenn jedes Geländestück mit diesem Punkt auch den Nachbarn hat und kein Quad umklappt – sonst
    /// klaffte zwischen den Stücken ein Spalt.</summary>
    public static int Finish(IEnumerable<(RoadTerrain Side, Vector3 Origin)> sides)
    {
        if (Pending.Count == 0) return 0;
        static (int, int) Key(Vector3 v) => ((int)MathF.Round(v.X * 20), (int)MathF.Round(v.Z * 20));
        static bool Same(Vector3 a, Vector3 b) => MathF.Abs(a.X - b.X) < 0.01f && MathF.Abs(a.Z - b.Z) < 0.01f && MathF.Abs(a.Y - b.Y) < 0.05f;
        var wanted = new HashSet<(int, int)>();
        foreach (var (from, _) in Pending) { var (x, z) = Key(from); for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) wanted.Add((x + a, z + b)); }
        var held = new List<(RoadTerrain Side, Vector3 Origin, int K, Vector3 P)>();
        foreach (var (side, origin) in sides)
            for (int k = 0; k < side.QuadData.Offsets.Count; k++)
                if (origin + side.QuadData.Offsets[k].Data is var v && wanted.Contains(Key(v))) held.Add((side, origin, k, v));
        int moved = 0; var done = new List<Vector3>();
        foreach (var (from, next) in Pending)
        {
            if (done.Any(d => Same(d, from) || Same(d, next))) continue;
            float t = 1 - Seam / Vector2.Distance(new(from.X, from.Z), new(next.X, next.Z)); var to = Vector3.Lerp(from, next, t);
            var all = held.Where(h => Same(h.P, from)).ToList();
            bool Fits((RoadTerrain Side, Vector3 Origin, int K, Vector3 P) h)
            {
                var q = h.Side.QuadData; var o = q.Offsets[h.K]; var at = q.Offsets.Where(x => Math.Abs(x.X - o.X) <= 1 && Math.Abs(x.Y - o.Y) <= 1).ToDictionary(x => (x.X - o.X, x.Y - o.Y), x => h.Origin + x.Data);
                if (!new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Any(d => at.TryGetValue(d, out var v) && Same(v, next))) return false;
                foreach (int a in new[] { -1, 0 })
                    foreach (int b in new[] { -1, 0 })
                    {
                        if (!at.TryGetValue((a, b), out var p0) || !at.TryGetValue((a + 1, b), out var p1) || !at.TryGetValue((a + 1, b + 1), out var p2) || !at.TryGetValue((a, b + 1), out var p3)) continue;
                        var c = new[] { p0, p1, p2, p3 }.Select(v => new Vector2(v.X, v.Z)).ToArray(); float s = MathF.Sign(Cross(c[2] - c[0], c[3] - c[1]));
                        c[a == 0 ? b == 0 ? 0 : 3 : b == 0 ? 1 : 2] = new(to.X, to.Z);
                        for (int k = 0; k < 4; k++) if (s * Cross(c[(k + 1) % 4] - c[k], c[(k + 2) % 4] - c[(k + 1) % 4]) < -0.05f) return false;
                    }
                return true;
            }
            if (!all.All(Fits)) continue;
            foreach (var h in all) { var o = h.Side.QuadData.Offsets[h.K]; h.Side.QuadData.Offsets[h.K] = new VertexData { X = o.X, Y = o.Y, Data = to - h.Origin }; }
            done.Add(from); done.Add(next); moved++;
        }
        Moved += moved; Pending.Clear();
        return moved;
    }

    static bool Inside(Vector2[] r, Vector2 p)
    {
        bool ins = false;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) ins = !ins;
        return ins;
    }

    /// <summary>Umriss, dessen Kanten als Ganzes so weit nach außen gerückt sind, dass die Reihen an ihnen darauf
    /// stehen: die Form bleibt die aus OSM (gleiche Kantenrichtungen), ohne einzelne Ausbuchtungen je Reihe.</summary>
    /// <param name="roads">Schmale Zufahrten (Mittellinie, halbe Breite): läuft eine dicht vor einer Kante entlang, reicht die
    /// Fläche bis an die Fahrbahn (sonst bliebe dazwischen ein Grasstreifen).</param>
    public static Vector2[] Grow(IReadOnlyList<Vector2> ring, IEnumerable<Vector2[]> rows, IEnumerable<(Vector2 A, Vector2 B, float Half)>? roads = null, float most = MaxGrow)
    {
        int n = ring.Count;
        float area = 0;
        for (int i = 0; i < n; i++) area += Cross(ring[i], ring[(i + 1) % n]);
        float sg = area > 0 ? 1 : -1;
        var pts = rows.ToList();
        var d = new float[n];
        for (int i = 0; i < n; i++)
        {
            var a = ring[i]; var e = ring[(i + 1) % n] - a; float l = e.Length();
            if (l < 0.5f) continue;
            var u = e / l; var o = new Vector2(u.Y, -u.X) * sg;      // nach außen
            foreach (var row in pts)
            {
                // nur Reihen, deren Mitte innen liegt
                var c = row.Aggregate(Vector2.Zero, (s, q) => s + q) / row.Length - a;
                if (Vector2.Dot(c, o) > 0) continue;
                // Ecken der Reihe, die vor dieser Kante herausragen (auch an einer abgeschrägten Ecke)
                float g = row.Where(q => Vector2.Dot(q - a, u) is var t && t > -0.3f && t < l + 0.3f).Select(q => Vector2.Dot(q - a, o)).DefaultIfEmpty(0).Max();
                if (Vector2.Dot(c, u) >= 0 && Vector2.Dot(c, u) <= l) g = MathF.Max(g, row.Max(q => Vector2.Dot(q - a, o)));
                if (g > Eps && g <= most) d[i] = MathF.Max(d[i], g);
            }
        }
        var near = roads?.ToList() ?? [];
        for (int i = 0; i < n; i++)
        {
            var a = ring[i]; var e = ring[(i + 1) % n] - a; float l = e.Length();
            if (l < 0.5f) continue;
            var u = e / l; var o = new Vector2(u.Y, -u.X) * sg;
            foreach (var (ra, rb, half) in near)
            {
                float ta = Vector2.Dot(ra - a, u), tb = Vector2.Dot(rb - a, u), len = Vector2.Distance(ra, rb);
                if (len < Eps || MathF.Abs(tb - ta) < 0.9f * len) continue;                      // nicht längs (über 25°)
                float t0 = MathF.Max(0, MathF.Min(ta, tb)), t1 = MathF.Min(l, MathF.Max(ta, tb));
                if (t1 - t0 < 1) continue;
                float Out(float t) { float f = (t - ta) / (tb - ta); return Vector2.Dot(ra + (rb - ra) * f - a, o); }
                float lo = MathF.Min(Out(t0), Out(t1)) - half, g = MathF.Max(Out(t0), Out(t1)) - half + RoadLap;
                if (lo > -half && g > d[i] && g <= MaxGrow) d[i] = g;                            // Mittellinie draußen
            }
        }
        var res = new List<Vector2>();
        for (int i = 0; i < n; i++)
        {
            int h = (i + n - 1) % n;
            var p = ring[i];
            var u0 = Vector2.Normalize(p - ring[h]); var u1 = Vector2.Normalize(ring[(i + 1) % n] - p);
            var o0 = new Vector2(u0.Y, -u0.X) * sg; var o1 = new Vector2(u1.Y, -u1.X) * sg;
            var a = p + o0 * d[h]; var b = p + o1 * d[i];
            float x = Cross(u0, u1);
            if (MathF.Abs(x) < 0.2f) { res.Add(a); if (Vector2.Distance(a, b) > Eps) res.Add(b); }
            else res.Add(a + u0 * (Cross(b - a, u1) / x));
        }
        return [.. res];
    }

    /// <summary>So weit (m) neben einer angesetzten Reihe trifft der Rand schräg wieder auf die alte Kante (keine einspringende Ecke, an der das Gelände ausfranst).</summary>
    public const float Blend = 6f;

    /// <summary>Umriss samt einer Reihe, die mit der Rückseite darüber hinausragt: Rückseite angesetzt, seitlich schräg an die alte Kante.</summary>
    /// <param name="row">Rechteck der Reihe; Ecken der Reihe nach.</param>
    public static Vector2[] Attach(Vector2[] ring, Vector2[] row)
    {
        int n = ring.Length; var s = new float[n + 1];
        for (int i = 0; i < n; i++) s[i + 1] = s[i] + Vector2.Distance(ring[i], ring[(i + 1) % n]);
        float all = s[n];
        Vector2 At(float t) { t = (t % all + all) % all; int i = 0; while (i < n - 1 && s[i + 1] < t) i++; return Vector2.Lerp(ring[i], ring[(i + 1) % n], (t - s[i]) / MathF.Max(Eps, s[i + 1] - s[i])); }
        // Schnitt der Strecke von innen (a) nach außen (b) mit dem Umriss, als Länge entlang
        float? Cut(Vector2 a, Vector2 b)
        {
            (float T, float S)? best = null;
            for (int i = 0; i < n; i++)
            {
                var rd = ring[(i + 1) % n] - ring[i]; float den = Cross(b - a, rd); if (MathF.Abs(den) < 1e-7f) continue;
                float t = Cross(ring[i] - a, rd) / den, q = Cross(ring[i] - a, b - a) / den;
                if (t is >= 0 and <= 1 && q is >= 0 and <= 1 && (best is null || t > best.Value.T)) best = (t, s[i] + q * (s[i + 1] - s[i]));
            }
            return best?.S;
        }
        // Rückseite: die Seite, deren Mitte am weitesten draußen liegt
        float Off(Vector2 q) => Inside(ring, q) ? 0 : Enumerable.Range(0, n).Min(i => { var d = ring[(i + 1) % n] - ring[i]; return Vector2.Distance(q, ring[i] + d * Math.Clamp(Vector2.Dot(q - ring[i], d) / MathF.Max(1e-9f, d.LengthSquared()), 0, 1)); });
        int k = Enumerable.Range(0, 4).MaxBy(i => Off((row[i] + row[(i + 1) % 4]) / 2));
        Vector2 b0 = row[k], b1 = row[(k + 1) % 4], f0 = row[(k + 3) % 4], f1 = row[(k + 2) % 4];
        float o0 = Off(b0), o1 = Off(b1); if (MathF.Max(o0, o1) < Eps) return ring;
        // eine Ecke innen: dort beginnt das neue Stück, wo die Rückseite den Umriss verlässt
        float? c0 = o0 > 0 ? Cut(f0, b0) : Cut(b0, b1), c1 = o1 > 0 ? Cut(f1, b1) : Cut(b1, b0);
        if (c0 is not { } a0 || c1 is not { } a1) return ring;
        float ahead = ((a1 - a0) % all + all) % all;
        if (ahead > all / 2) { (a0, a1, b0, b1, o0, o1) = (a1, a0, b1, b0, o1, o0); ahead = all - ahead; }
        // je weiter die Ecke draußen liegt, desto weiter weg setzt der Rand an
        float from = a0 - MathF.Min(Blend, 3 * o0), len = ahead + a0 - from + MathF.Min(Blend, 3 * o1);
        var res = new List<Vector2>();
        void Add(Vector2 q) { if (res.Count == 0 || Vector2.Distance(res[^1], q) > 0.1f && Vector2.Distance(res[0], q) > 0.1f) res.Add(q); }
        Add(At(from)); if (o0 > 0) Add(b0); if (o1 > 0) Add(b1); Add(At(from + len));
        foreach (var i in Enumerable.Range(0, n).Select(i => (P: ring[i], D: ((s[i] - from) % all + all) % all)).Where(q => q.D > len).OrderBy(q => q.D)) Add(i.P);
        return [.. res];
    }

    /// <summary>Rasterpunkte eines Geländestücks auf die Umrisse ziehen; Anzahl verschobener Punkte.</summary>
    public static int Snap(Vector3[,] p, IReadOnlyList<Vector2[]> shapes)
    {
        int ni = p.GetLength(0) - 1, nj = p.GetLength(1) - 1, moved = 0;
        if (ni < 1 || nj < 1) return 0;
        var on = new bool[ni + 1, nj + 1];
        Vector2 V(int i, int j) => new(p[i, j].X, p[i, j].Z);
        bool AlongI(int i) => i > 0 && i < ni;
        bool AlongJ(int j) => j > 0 && j < nj;
        bool FreeAt(int i, int j) => i > 0 && i < ni && j > 0 && j < nj;
        // Quads um den Punkt dürfen nicht umklappen
        bool Move(int i, int j, Vector2 q, float y)
        {
            float Bad(Vector2 v)
            {
                float worst = 0;
                for (int a = i - 1; a <= i; a++)
                    for (int b = j - 1; b <= j; b++)
                    {
                        if (a < 0 || b < 0 || a >= ni || b >= nj) continue;
                        Vector2 W(int x, int z) => x == i && z == j ? v : V(x, z);
                        var c = new[] { W(a, b), W(a + 1, b), W(a + 1, b + 1), W(a, b + 1) };
                        float whole = Cross(c[2] - c[0], c[3] - c[1]);
                        float s = MathF.Sign(whole);
                        for (int k = 0; k < 4; k++)
                            worst = MathF.Max(worst, -s * Cross(c[(k + 1) % 4] - c[k], c[(k + 2) % 4] - c[(k + 1) % 4]));
                    }
                return worst;
            }
            if (Bad(q) > MathF.Max(0.05f, Bad(V(i, j)))) return false;
            p[i, j] = new Vector3(q.X, y, q.Y);
            on[i, j] = true; moved++;
            return true;
        }
        foreach (var ring in shapes)
        {
            float x0 = ring.Min(q => q.X), x1 = ring.Max(q => q.X), z0 = ring.Min(q => q.Y), z1 = ring.Max(q => q.Y);
            float gx0 = float.MaxValue, gx1 = float.MinValue, gz0 = float.MaxValue, gz1 = float.MinValue;
            foreach (var v in p) { gx0 = MathF.Min(gx0, v.X); gx1 = MathF.Max(gx1, v.X); gz0 = MathF.Min(gz0, v.Z); gz1 = MathF.Max(gz1, v.Z); }
            if (gx1 < x0 || gx0 > x1 || gz1 < z0 || gz0 > z1) continue;
            float Dist(Vector2 q, out Vector2 near)
            {
                float best = float.MaxValue; near = q;
                for (int k = 0; k < ring.Length; k++)
                {
                    var a = ring[k]; var d = ring[(k + 1) % ring.Length] - a;
                    var c = a + d * Math.Clamp(Vector2.Dot(q - a, d) / MathF.Max(1e-9f, d.LengthSquared()), 0, 1);
                    if (Vector2.Distance(q, c) < best) { best = Vector2.Distance(q, c); near = c; }
                }
                return best;
            }
            if (SnapStrip(p, on, ring, ref moved)) continue;
            // 1. Ecken des Umrisses: nächster Punkt des Quads, in dem sie liegen
            foreach (var c in ring)
                for (int i = 0; i < ni; i++)
                    for (int j = 0; j < nj; j++)
                    {
                        if (!Inside([V(i, j), V(i + 1, j), V(i + 1, j + 1), V(i, j + 1)], c)) continue;
                        var opts = new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1) }.OrderBy(t => Vector2.Distance(V(t.Item1, t.Item2), c)).ToList();
                        float y = opts.Average(t => p[t.Item1, t.Item2].Y);
                        foreach (var (a, b) in opts)
                            if (!on[a, b] && FreeAt(a, b) && Move(a, b, c, y)) goto next;
                        next:
                        i = ni; break;
                    }
            // 2. Rasterlinien, die der Umriss schneidet: der nähere Punkt rückt auf den Schnittpunkt, kleinster Weg zuerst
            var dead = new HashSet<(int, int, int, int)>();
            for (int guard = 0; guard < 4000; guard++)
            {
                float best = float.MaxValue; (int I, int J, Vector2 Q, float Y, (int, int, int, int) Key) pick = default;
                for (int i = 0; i <= ni; i++)
                    for (int j = 0; j <= nj; j++)
                        for (int dir = 0; dir < 2; dir++)
                        {
                            int i2 = i + (dir == 0 ? 1 : 0), j2 = j + dir;
                            if (i2 > ni || j2 > nj) continue;
                            var a = V(i, j); var b = V(i2, j2); var ab = b - a; float len = ab.Length();
                            if (len < Eps) continue;
                            for (int k = 0; k < ring.Length; k++)
                            {
                                var r0 = ring[k]; var rd = ring[(k + 1) % ring.Length] - r0;
                                float den = Cross(ab, rd);
                                if (MathF.Abs(den) < 1e-7f) continue;
                                float t = Cross(r0 - a, rd) / den, s = Cross(r0 - a, ab) / den;
                                if (t < 0 || t > 1 || s < 0 || s > 1) continue;
                                if (on[i, j] && t * len < 5 * Eps || on[i2, j2] && (1 - t) * len < 5 * Eps) continue;
                                var q = a + ab * t; float y = p[i, j].Y + (p[i2, j2].Y - p[i, j].Y) * t;
                                bool ok0 = !on[i, j] && (dir == 0 ? AlongI(i) : AlongJ(j)), ok1 = !on[i2, j2] && (dir == 0 ? AlongI(i2) : AlongJ(j2));
                                if (ok0 && t * len < best && !dead.Contains((i, j, i2, j2))) { best = t * len; pick = (i, j, q, y, (i, j, i2, j2)); }
                                if (ok1 && (1 - t) * len < best && !dead.Contains((i2, j2, i, j))) { best = (1 - t) * len; pick = (i2, j2, q, y, (i2, j2, i, j)); }
                            }
                        }
                if (best == float.MaxValue) break;
                if (!Move(pick.I, pick.J, pick.Q, pick.Y)) dead.Add(pick.Key);
            }
            // 3. Rand läuft schräg durch ein Quad (von Ecke zu Ecke): eine der beiden anderen Ecken auf die Linie, das Quad
            //    liegt dann ganz auf einer Seite
            for (int guard = 0; guard < 20; guard++)
            {
                bool any = false;
                for (int i = 0; i < ni; i++)
                    for (int j = 0; j < nj; j++)
                    {
                        var c = new[] { (I: i, J: j), (I: i + 1, J: j), (I: i + 1, J: j + 1), (I: i, J: j + 1) };
                        for (int k = 0; k < 2; k++)
                        {
                            var a = c[k]; var b = c[k + 2]; var m = c[k + 1]; var o = c[(k + 3) % 4];
                            if (Dist(V(a.I, a.J), out _) > 5 * Eps || Dist(V(b.I, b.J), out _) > 5 * Eps) continue;
                            if (Dist(V(m.I, m.J), out _) < 5 * Eps || Dist(V(o.I, o.J), out _) < 5 * Eps) continue;
                            if (Inside(ring, V(m.I, m.J)) == Inside(ring, V(o.I, o.J))) continue;
                            var mid = (V(a.I, a.J) + V(b.I, b.J)) / 2;
                            if (Dist(mid, out var q) > 0.3f) continue;
                            float y = (p[a.I, a.J].Y + p[b.I, b.J].Y) / 2;
                            foreach (var v in new[] { m, o }.OrderBy(v => Vector2.Distance(V(v.I, v.J), q)))
                                if (!on[v.I, v.J] && FreeAt(v.I, v.J) && Move(v.I, v.J, q, y)) { any = true; break; }
                        }
                    }
                if (!any) break;
            }
            // 4. Rest: ein Quad reicht noch von innen nach außen, weil ein Punkt nicht rücken durfte, solange seine Nachbarn anders lagen. Der
            //    nähere der freien Punkte auf den Rand, sonst bliebe ein Zipfel
            for (int i = 0; i < ni; i++)
                for (int j = 0; j < nj; j++)
                {
                    var far = new[] { (I: i, J: j), (I: i + 1, J: j), (I: i + 1, J: j + 1), (I: i, J: j + 1) }
                        .Select(c => (c.I, c.J, D: Dist(V(c.I, c.J), out var q), Q: q, In: Inside(ring, V(c.I, c.J)))).Where(c => c.D > 0.1f).OrderBy(c => c.D).ToList();
                    if (far.All(c => c.In) || !far.Any(c => c.In)) continue;
                    foreach (var c in far)
                    {
                        if (c.D > Tip || on[c.I, c.J]) continue;
                        if (FreeAt(c.I, c.J)) { if (Move(c.I, c.J, c.Q, p[c.I, c.J].Y)) break; continue; }
                        // Punkt am Stückrand: nur entlang, bis dicht vor den Nachbarn, der schon auf dem Umriss liegt – mit allen Stücken zugleich (Finish)
                        if (c.In) continue;
                        bool hit = false;
                        foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                        {
                            int x = c.I + di, z = c.J + dj; if (di != 0 ? !AlongI(c.I) : !AlongJ(c.J)) continue;
                            if (!on[x, z]) continue;
                            var to = V(x, z) - V(c.I, c.J); float len = to.Length(); if (len is < 2 * Seam or > SeamStep) continue;
                            Pending.Add((p[c.I, c.J], p[x, z])); hit = true; break;
                        }
                        if (hit) break;
                    }
                }
        }
        return moved;
    }

    /// <summary>Ab so viel m² auf der falschen Seite rückt an einem Geländeviereck noch ein Punkt, und so viel muss es bringen.</summary>
    const float Stain = 0.12f, StainGain = 0.06f;

    /// <summary>Fläche (m²), die Umriss und Dreieck gemeinsam haben: der Umriss an den Seiten des Dreiecks beschnitten.</summary>
    static float Common(Vector2[] ring, Vector2 a, Vector2 b, Vector2 c, List<Vector2> poly, List<Vector2> cut)
    {
        // ab der ersten Ecke gerechnet: Weltkoordinaten sind für float zu groß
        var e = b - a; var f = c - a; float turn = MathF.Sign(Cross(e, f)); if (turn == 0) return 0;
        poly.Clear(); foreach (var q in ring) poly.Add(q - a);
        for (int k = 0; k < 3 && poly.Count > 0; k++)
        {
            var from = k == 0 ? default : k == 1 ? e : f; var d = (k == 0 ? e : k == 1 ? f : default) - from; cut.Clear();
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count]; float sp = turn * Cross(d, p - from), sq = turn * Cross(d, q - from);
                if (sp >= 0) cut.Add(p);
                if (sp >= 0 != sq >= 0) cut.Add(p + (q - p) * (sp / (sp - sq)));
            }
            (poly, cut) = (cut, poly);
        }
        float sum = 0; for (int i = 1; i + 1 < poly.Count; i++) sum += Cross(poly[i] - poly[0], poly[i + 1] - poly[0]);
        return MathF.Abs(sum) / 2;
    }

    /// <summary>Letzter Schliff nach dem Ziehen: Ein Viereck wird ganz oder gar nicht bemalt. Liegt eines noch spürbar auf beiden Seiten, bleibt ein grüner Keil im
    /// Asphalt oder ein Zipfel im Gras; dann rückt der freie Punkt, mit dem am wenigsten falsch bemalt ist, auf der Oberfläche dorthin.</summary>
    /// <param name="covered">Steht eine Stellplatzreihe auf dem Viereck (dann ist es Asphalt, auch wenn seine Mitte daneben liegt)?</param>
    internal static int Polish(Vector3[,] p, IReadOnlyList<Vector2[]> shapes, Func<Vector2[], bool> covered)
    {
        int ni = p.GetLength(0) - 1, nj = p.GetLength(1) - 1, moved = 0; if (ni < 2 || nj < 2) return 0;
        float gx0 = float.MaxValue, gx1 = float.MinValue, gz0 = float.MaxValue, gz1 = float.MinValue;
        foreach (var v in p) { gx0 = MathF.Min(gx0, v.X); gx1 = MathF.Max(gx1, v.X); gz0 = MathF.Min(gz0, v.Z); gz1 = MathF.Max(gz1, v.Z); }
        var near = shapes.Where(r => r.Max(q => q.X) > gx0 && r.Min(q => q.X) < gx1 && r.Max(q => q.Y) > gz0 && r.Min(q => q.Y) < gz1).ToList(); if (near.Count == 0) return 0;
        List<Vector2> one = [], two = [];
        Vector2 V(int i, int j) => new(p[i, j].X, p[i, j].Z);
        // falsch bemalte Fläche eines Vierecks, Punkt (vi, vj) an der Stelle v
        float Wrong(int i, int j, int vi, int vj, Vector2 v)
        {
            Vector2 W(int x, int z) => x == vi && z == vj ? v : V(x, z);
            var (a, b, c, d) = (W(i, j), W(i + 1, j), W(i + 1, j + 1), W(i, j + 1)); var mid = (a + b + c + d) / 4; float sum = 0; bool? row = null;
            // Läuft der Umriss überhaupt durch den Umkreis des Vierecks?
            float reach = MathF.Max(MathF.Max(Vector2.DistanceSquared(a, mid), Vector2.DistanceSquared(b, mid)), MathF.Max(Vector2.DistanceSquared(c, mid), Vector2.DistanceSquared(d, mid)));
            bool Meets(Vector2[] r)
            {
                for (int k = 0, m = r.Length - 1; k < r.Length; m = k++)
                {
                    var e = r[k] - r[m]; float t = Math.Clamp(Vector2.Dot(mid - r[m], e) / MathF.Max(1e-9f, e.LengthSquared()), 0, 1);
                    if (Vector2.DistanceSquared(mid, r[m] + e * t) < reach) return true;
                }
                return false;
            }
            foreach (var r in near)
            {
                if (!Meets(r)) continue;
                float whole = (MathF.Abs(Cross(b - a, c - a)) + MathF.Abs(Cross(c - a, d - a))) / 2, inside = Common(r, a, b, c, one, two) + Common(r, a, c, d, one, two);
                if (inside < 0.02f || whole - inside < 0.02f) continue;
                sum += Inside(r, mid) || (row ??= covered([a, b, c, d])) ? whole - inside : inside;
            }
            return sum;
        }
        float Bad(int i, int j, Vector2 v)
        {
            float worst = 0;
            for (int a = i - 1; a <= i; a++)
                for (int b = j - 1; b <= j; b++)
                {
                    Vector2 W(int x, int z) => x == i && z == j ? v : V(x, z);
                    Vector2 c0 = W(a, b), c1 = W(a + 1, b), c2 = W(a + 1, b + 1), c3 = W(a, b + 1); float s = MathF.Sign(Cross(c2 - c0, c3 - c1));
                    worst = MathF.Max(worst, MathF.Max(MathF.Max(-s * Cross(c1 - c0, c2 - c1), -s * Cross(c2 - c1, c3 - c2)), MathF.Max(-s * Cross(c3 - c2, c0 - c3), -s * Cross(c0 - c3, c1 - c0))));
                }
            return worst;
        }
        // Höhe der bisherigen Oberfläche an der neuen Stelle
        float Height(int i, int j, Vector2 q)
        {
            for (int a = i - 1; a <= i; a++)
                for (int b = j - 1; b <= j; b++)
                    foreach (var (u, v, w) in new[] { (p[a, b], p[a + 1, b], p[a + 1, b + 1]), (p[a, b], p[a + 1, b + 1], p[a, b + 1]) })
                    {
                        Vector2 o = new(u.X, u.Z), e = new Vector2(v.X, v.Z) - o, f = new Vector2(w.X, w.Z) - o; float d = Cross(e, f); if (MathF.Abs(d) < 1e-4f) continue;
                        float s = Cross(q - o, f) / d, t = Cross(e, q - o) / d; if (s < -0.01f || t < -0.01f || s + t > 1.01f) continue;
                        return u.Y + s * (v.Y - u.Y) + t * (w.Y - u.Y);
                    }
            return float.NaN;
        }
        for (int round = 0; round < 3; round++)
        {
            var bad = new List<(int I, int J, float W)>();
            for (int i = 0; i < ni; i++) for (int j = 0; j < nj; j++) if (Wrong(i, j, -1, -1, default) is var w && w > Stain) bad.Add((i, j, w));
            bool any = false;
            foreach (var (i, j, _) in bad.OrderByDescending(b => b.W))
            {
                if (Wrong(i, j, -1, -1, default) <= Stain) continue;
                (float Gain, int I, int J, Vector2 To) best = (StainGain, 0, 0, default);
                foreach (var (vi, vj) in new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1) })
                {
                    if (vi <= 0 || vj <= 0 || vi >= ni || vj >= nj) continue;
                    float Cost(Vector2 v) => Wrong(vi - 1, vj - 1, vi, vj, v) + Wrong(vi, vj - 1, vi, vj, v) + Wrong(vi - 1, vj, vi, vj, v) + Wrong(vi, vj, vi, vj, v) + 0.01f * Vector2.Distance(v, V(vi, vj));
                    var at = V(vi, vj); float now = Cost(at), fold = MathF.Max(0.02f, Bad(vi, vj, at)); var to = at; float least = now;
                    // erst grob, dann um die beste Stelle fein
                    foreach (var (reach, step) in new[] { (Tip, 0.5f), (0.4f, 0.1f) })
                    {
                        var mid = to;
                        for (float x = -reach; x <= reach + 1e-3f; x += step)
                            for (float z = -reach; z <= reach + 1e-3f; z += step)
                            {
                                var q = mid + new Vector2(x, z); if (Bad(vi, vj, q) > fold) continue;
                                float c = Cost(q); if (c < least - 1e-4f) (least, to) = (c, q);
                            }
                    }
                    if (now - least > best.Gain && !float.IsNaN(Height(vi, vj, to))) best = (now - least, vi, vj, to);
                }
                if (best.Gain <= StainGain) continue;
                p[best.I, best.J] = new Vector3(best.To.X, Height(best.I, best.J, best.To), best.To.Y); moved++; any = true;
            }
            if (!any) break;
        }
        return moved;
    }

    /// <summary>Streifen bis zu dieser mittleren Breite (m) belegen in jedem Geländestück eine Reihe.</summary>
    public const float StripWidth = 6f;
    const float StripGap = 0.3f, StripCross = 30f;      // schräg gequert ist er länger als breit

    /// <summary>Schmaler Streifen (Längsparker am Straßenrand): Punkt für Punkt gezogen läge er in einer Spalte zwischen anderen Reihen als in
    /// der nächsten, und das Quad dazwischen bliebe grün. Deshalb nehmen alle Spalten, die er nacheinander quert, dieselben zwei Punkte; die
    /// übrigen rücken entlang ihrer Spalte aus dem Weg. Wahr, wenn alle Spalten, die er berührt, versorgt sind.</summary>
    static bool SnapStrip(Vector3[,] p, bool[,] on, Vector2[] ring, ref int moved)
    {
        int ni = p.GetLength(0) - 1, nj = p.GetLength(1) - 1;
        float area = 0, around = 0;
        for (int k = 0; k < ring.Length; k++) { var a = ring[k]; var b = ring[(k + 1) % ring.Length]; area += Cross(a, b) / 2; around += Vector2.Distance(a, b); }
        if (nj < 3 || around < 1 || 2 * MathF.Abs(area) / around > StripWidth) return false;
        // je Spalte: Bogenlängen der Punkte und die beiden Schnitte mit dem Rand
        var at = new float[ni + 1][]; var cut = new (float A, float B)?[ni + 1]; bool all = true;
        for (int i = 0; i <= ni; i++)
        {
            at[i] = new float[nj + 1]; var hits = new List<float>();
            for (int j = 0; j < nj; j++)
            {
                var a = new Vector2(p[i, j].X, p[i, j].Z); var ab = new Vector2(p[i, j + 1].X, p[i, j + 1].Z) - a; float len = ab.Length(); at[i][j + 1] = at[i][j] + len;
                for (int k = 0; k < ring.Length && len > Eps; k++)
                {
                    var r0 = ring[k]; var rd = ring[(k + 1) % ring.Length] - r0; float den = Cross(ab, rd); if (MathF.Abs(den) < 1e-7f) continue;
                    float t = Cross(r0 - a, rd) / den, s = Cross(r0 - a, ab) / den;
                    if (t >= 0 && t < 1 && s >= 0 && s < 1) hits.Add(at[i][j] + t * len);
                }
            }
            if (hits.Count == 0) continue;
            hits.Sort();
            if (hits.Count == 2 && hits[1] - hits[0] is > StripGap and < StripCross && hits[0] > StripGap && hits[1] < at[i][nj] - StripGap) cut[i] = (hits[0], hits[1]); else all = false;
        }
        // Punkte eines anderen Streifens in derselben Spalte bleiben liegen, dieser braucht Reihen davor oder dahinter
        bool Fits(int c, int row, float a, float b)
        {
            if (on[c, row] || on[c, row + 1]) return false;
            for (int m = 0; m <= nj; m++)
                if ((on[c, m] || m == 0 || m == nj) && (m < row ? at[c][m] > a - (row - m) * StripGap : m > row + 1 && at[c][m] < b + (m - row - 1) * StripGap)) return false;
            return true;
        }
        for (int i = 0, e; i <= ni; i = e + 1)
        {
            for (e = i; e <= ni && cut[e] is not null; e++) { }
            if (e == i) continue;
            int row = -1; float best = float.MaxValue;
            for (int j = 1; j + 1 < nj; j++)
            {
                float cost = 0;
                for (int c = i; c < e && cost < best; c++)
                {
                    var (a, b) = cut[c]!.Value; cost += MathF.Abs(at[c][j] - a) + MathF.Abs(at[c][j + 1] - b);
                    if (!Fits(c, j, a, b)) cost = float.MaxValue;
                }
                if (cost < best) { best = cost; row = j; }
            }
            if (row < 0) { all = false; continue; }
            for (int c = i; c < e; c++)
            {
                var (a, b) = cut[c]!.Value; var old = Enumerable.Range(0, nj + 1).Select(j => p[c, j]).ToArray();
                int lo = row, hi = row + 1; while (lo > 0 && !on[c, lo]) lo--; while (hi < nj && !on[c, hi]) hi++;
                for (int j = lo + 1; j < hi; j++)
                {
                    float s = j <= row ? j == row ? a : MathF.Max(MathF.Min(at[c][j], a - (row - j) * StripGap), at[c][lo]) : j == row + 1 ? b : MathF.Min(MathF.Max(at[c][j], b + (j - row - 1) * StripGap), at[c][hi]);
                    if (MathF.Abs(s - at[c][j]) > 1e-4f)
                    {
                        int m = 0; while (m + 1 < nj && at[c][m + 1] < s) m++;
                        p[c, j] = Vector3.Lerp(old[m], old[m + 1], (s - at[c][m]) / MathF.Max(1e-6f, at[c][m + 1] - at[c][m])); moved++;
                    }
                    if (j == row || j == row + 1) on[c, j] = true;
                }
            }
        }
        return all;
    }

    /// <summary>Eine Geländeseite anpassen (Offsets = Lage zum Anfangsknoten, Weltachsen). Straßengelände hat keine
    /// Punkte für Reihe 0 (Fahrbahnrand); dort beginnt das Raster mit Reihe 1.</summary>
    public static void Apply(RoadTerrain side, Vector3 origin) => Grid(side, origin, g => Snap(g, Shapes));

    /// <summary>Letzter Schliff an einer Geländeseite, nach <see cref="Apply"/> und <see cref="Finish"/>.</summary>
    internal static void Polish(RoadTerrain side, Vector3 origin, Landcover.RowFloors floors) => Grid(side, origin, g => Polish(g, Shapes, q => floors.Under(q) is not null));

    static void Grid(RoadTerrain side, Vector3 origin, Func<Vector3[,], int> change)
    {
        var q = side.QuadData;
        if (!Enabled || Shapes.Count == 0 || side.Size <= 0 || q.Offsets.Count == 0) return;
        int j0 = q.Offsets.Min(o => o.Y);
        if (j0 > 1 || q.Offsets.Count != (q.Cols + 1) * (q.Rows + 1 - j0)) return;      // nur vollständige Raster
        var g = new Vector3[q.Cols + 1, q.Rows + 1 - j0];
        foreach (var o in q.Offsets) { if (o.X > q.Cols || o.Y > q.Rows) return; g[o.X, o.Y - j0] = origin + o.Data; }
        int n = change(g);
        if (n == 0) return;
        Moved += n;
        for (int k = 0; k < q.Offsets.Count; k++)
        {
            var o = q.Offsets[k];
            q.Offsets[k] = new VertexData { X = o.X, Y = o.Y, Data = g[o.X, o.Y - j0] - origin };
        }
    }
}
