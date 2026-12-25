// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Schließt Stufen im Gelände: Endet ein Geländestreifen in der Luft (Straßengelände am Brückenende oder an einem Prefab,
/// Füllreihen mit verschiedenen Höhen), sieht man von der Seite unter ihn, denn Gelände ist nur von oben sichtbar. Jede
/// solche Kante, die mehr als <see cref="Limit"/> über der nächsten Fläche liegt, bekommt eine Böschung 1:1 bis auf den
/// Boden darunter; vor einer Fahrbahn wird sie so steil wie nötig. Sie besteht aus eigenen Geländestücken, deren Eckpunkte
/// wie beim Füllgelände als feste Lagen gespeichert sind. Aus: OSM2ETS_NO_SKIRTS=1.
/// </summary>
public static class TerrainSkirts
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SKIRTS") is null;
    /// <summary>Kleinere Stufen bleiben (m).</summary>
    public const float Limit = 0.3f;
    /// <summary>Kanten, deren Stufe nirgends höher ist (m), bleiben offen: Man sieht dort meist nur den Boden darunter, eine kurze steile Böschung
    /// fiele als dunkler Keil im Gras auf. Spalten ganz ohne Gelände werden immer geschlossen.</summary>
    public static float Low = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_SKIRT_LOW"), System.Globalization.CultureInfo.InvariantCulture, out var low) ? low : 2f;
    /// <summary>Größte waagrechte Ausdehnung einer Böschung (m).</summary>
    const float Reach = 12f;
    /// <summary>Platz zwischen Böschungsfuß und Fahrbahn (m).</summary>
    const float RoadGap = 0.25f;
    /// <summary>Spalten ohne jedes Gelände zwischen zwei Rändern werden bis zu dieser Breite (m) überbrückt.</summary>
    const float Slit = 1.5f;
    /// <summary>Flächen so weit (m) über einer Kante sind Brücken.</summary>
    const float Headroom = 3f;
    const float Spacing = 1.5f, Cell = 8f;
    /// <summary>Winkel zwischen zwei Richtungen eines Fächers an einer Ecke (rad).</summary>
    const float FanStep = 0.6f;
    const int MaxCols = 30;

    public sealed record Result(int Items, float Metres, float Highest);

    /// <summary>Kleinste Stufe (m), die eine Unterlage bekommt, und deren Tiefe unter die obere Fläche: Stufe × Faktor in Grenzen (m).</summary>
    static readonly float LiningMin = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_LMIN"), System.Globalization.CultureInfo.InvariantCulture, out var lm) ? lm : 0.05f; const float LiningDeep = 7f, LiningLeast = 0.6f, LiningMost = 6f;
    /// <summary>Unterlagen beim letzten Lauf: Stücke und Länge (m).</summary>
    public static (int Items, float Metres) Linings { get; private set; }
    public static bool Lining = Environment.GetEnvironmentVariable("OSM2ETS_NO_LININGS") is null;

    readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, bool Road);

    /// <summary>Alle Flächen von oben: Gelände, Fahrbahnen, Prefabs; gesucht wird die oberste an einem Punkt.</summary>
    sealed class Surfaces
    {
        readonly List<Tri> tris = [];
        int[] start = [], index = []; int nx, nz; float x0, z0;

        public void Add(Vector3 a, Vector3 b, Vector3 c, bool road) => tris.Add(new(a, b, c, road));

        (int I0, int I1, int J0, int J1) Cells(in Tri t) => (
            (int)((MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)) - x0) / Cell), (int)((MathF.Max(t.A.X, MathF.Max(t.B.X, t.C.X)) - x0) / Cell),
            (int)((MathF.Min(t.A.Z, MathF.Min(t.B.Z, t.C.Z)) - z0) / Cell), (int)((MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)) - z0) / Cell));

        public void Build()
        {
            float x1 = float.MinValue, z1 = float.MinValue; x0 = z0 = float.MaxValue;
            foreach (var t in tris)
                foreach (var p in new[] { t.A, t.B, t.C }) { x0 = MathF.Min(x0, p.X); x1 = MathF.Max(x1, p.X); z0 = MathF.Min(z0, p.Z); z1 = MathF.Max(z1, p.Z); }
            if (tris.Count == 0) return;
            nx = (int)((x1 - x0) / Cell) + 1; nz = (int)((z1 - z0) / Cell) + 1;
            start = new int[nx * nz + 1];
            foreach (var t in tris) { var (a, b, c, d) = Cells(t); for (int j = c; j <= d; j++) for (int i = a; i <= b; i++) start[j * nx + i + 1]++; }
            for (int k = 0; k < nx * nz; k++) start[k + 1] += start[k];
            index = new int[start[^1]]; var next = start.ToArray();
            for (int n = 0; n < tris.Count; n++) { var (a, b, c, d) = Cells(tris[n]); for (int j = c; j <= d; j++) for (int i = a; i <= b; i++) index[next[j * nx + i]++] = n; }
        }

        /// <summary>Liegt mehr als 1 cm unter y noch eine Fläche (höchstens <paramref name="deep"/> tiefer)?</summary>
        public bool Below(float x, float z, float y, float deep)
        {
            int i = (int)((x - x0) / Cell), j = (int)((z - z0) / Cell);
            if (x < x0 || z < z0 || i >= nx || j >= nz) return false;
            for (int k = start[j * nx + i]; k < start[j * nx + i + 1]; k++)
            {
                var (a, b, c, _) = tris[index[k]];
                float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(det) < 1e-7f) continue;
                float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det, v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det, w = 1 - u - v;
                if (u < -1e-4f || v < -1e-4f || w < -1e-4f) continue;
                float h = u * a.Y + v * b.Y + w * c.Y;
                if (h < y - 0.01f && h > y - deep) return true;
            }
            return false;
        }

        /// <summary>Höhe der obersten Fläche höchstens <see cref="Headroom"/> über y (NaN: keine) und ob sie eine Fahrbahn ist: Eine
        /// Brücke darüber verdeckt nichts.</summary>
        public (float Y, bool Road) Top(float x, float z, float y)
        {
            float best = float.NaN, most = y + Headroom; bool road = false;
            int i = (int)((x - x0) / Cell), j = (int)((z - z0) / Cell);
            if (x < x0 || z < z0 || i >= nx || j >= nz) return (best, false);
            for (int k = start[j * nx + i]; k < start[j * nx + i + 1]; k++)
            {
                var (a, b, c, r) = tris[index[k]];
                float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(det) < 1e-7f) continue;
                float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det, v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det, w = 1 - u - v;
                if (u < -1e-4f || v < -1e-4f || w < -1e-4f) continue;
                float h = u * a.Y + v * b.Y + w * c.Y;
                if (!(h <= best) && h <= most) { best = h; road = r; }
            }
            return (best, road);
        }
    }

    /// <summary>Freie Kante eines Geländestreifens: Punkte und die Seite, auf der der Streifen liegt.</summary>
    sealed record Edge(List<Vector3> P, List<Vector3> Inner);

    public static Result Apply(Map map, IReadOnlyDictionary<Road, ResolvedStyle> styles, Token material)
    {
        var s = new Surfaces(); var edges = new List<Edge>();
        foreach (var it in map.MapItems.Values)
        {
            if (it is Road r)
            {
                var line = Line(r); var (el, er) = styles.TryGetValue(r, out var st) ? TerrainClearance.Paved(st) : (TerrainClearance.PavedHalf, TerrainClearance.PavedHalf);
                Strip(line, el, er, s);
                Grid(s, edges, r.Left?.Terrain, r.Node.Position, line, -el);
                Grid(s, edges, r.Right?.Terrain, r.Node.Position, line, er);
            }
            else if (it is Terrain t)
            {
                Grid(s, edges, t.Left?.Terrain, t.Node.Position, null, 0, t.Right?.Terrain.Size > 0);
                Grid(s, edges, t.Right?.Terrain, t.Node.Position, null, 0, t.Left?.Terrain.Size > 0);
            }
            else if (it is Prefab pf && PrefabFootprint.Outline(pf) is { Count: > 2 } o)
            {
                var (h0, g, c0) = PrefabFootprint.Plane(pf); Vector3 H(Vector2 p) => new(p.X, h0 + Vector2.Dot(g, p - c0), p.Y);
                var c = o.Aggregate(Vector2.Zero, (a, b) => a + b) / o.Count;
                for (int k = 0; k < o.Count; k++) s.Add(H(c), H(o[k]), H(o[(k + 1) % o.Count]), true);
            }
        }
        s.Build();
        int items = 0; float metres = 0, highest = 0;
        Linings = default;
        if (Lining)
            foreach (var e in edges)
                foreach (var run in LiningRuns(s, e)) { var (n, m, _) = Place(map, run, material, grass: false); Linings = (Linings.Items + n, Linings.Metres + m); }
        foreach (var e in edges)
            foreach (var run in Runs(s, e))
            {
                var (n, m, h) = Place(map, run, material);
                items += n; metres += m; highest = MathF.Max(highest, h);
            }
        return new(items, metres, highest);
    }

    static (Vector3 P, Vector2 R)[] Line(Road r)
    {
        int n = Math.Max(4, (int)MathF.Ceiling(Vector3.Distance(r.Node.Position, r.ForwardNode.Position) / 1.5f));
        return Enumerable.Range(0, n + 1).Select(k => AreaCheck.Hermite(r, k / (float)n)).ToArray();
    }

    static Vector3 At((Vector3 P, Vector2 R) q, float w) => q.P + new Vector3(q.R.X, 0, q.R.Y) * w;

    static void Strip((Vector3 P, Vector2 R)[] line, float left, float right, Surfaces s)
    {
        for (int k = 0; k + 1 < line.Length; k++)
        {
            Vector3 a = At(line[k], -left), b = At(line[k + 1], -left), c = At(line[k + 1], right), d = At(line[k], right);
            s.Add(a, b, c, true); s.Add(a, c, d, true);
        }
    }

    /// <summary>Flächen und Ränder einer Geländeseite. Straßen (<paramref name="line"/>): Reihe 0 fehlt in den Daten, das Spiel
    /// setzt sie an den Fahrbahnrand bei <paramref name="edge"/>.</summary>
    static void Grid(Surfaces s, List<Edge> edges, RoadTerrain? t, Vector3 origin, (Vector3 P, Vector2 R)[]? line, float edge, bool other = true)
    {
        if (t?.QuadData?.Offsets is not { Count: > 0 } off) return;
        int cols = t.QuadData.Cols, rows = t.QuadData.Rows;
        var v = new Vector3[(cols + 1) * (rows + 1)]; var has = new bool[v.Length];
        foreach (var o in off)
            if (o.X <= cols && o.Y <= rows) { int k = o.Y * (cols + 1) + o.X; v[k] = origin + o.Data; has[k] = true; }
        if (line is not null)
            for (int i = 0; i <= cols; i++)
                if (!has[i] && rows >= 1 && has[cols + 1 + i])
                {
                    var p = v[cols + 1 + i]; float best = float.MaxValue;
                    foreach (var q in line)
                    {
                        float d = MathF.Abs((p.X - q.P.X) * q.R.Y - (p.Z - q.P.Z) * q.R.X);
                        if (d < best) { best = d; v[i] = At(q, edge); }
                    }
                    has[i] = true;
                }
        bool Q(int i, int j) => has[j * (cols + 1) + i];
        Vector3 V(int i, int j) => v[j * (cols + 1) + i];
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
                if (Q(i, j) && Q(i + 1, j) && Q(i + 1, j + 1) && Q(i, j + 1))
                {
                    s.Add(V(i, j), V(i + 1, j), V(i + 1, j + 1), false); s.Add(V(i, j), V(i + 1, j + 1), V(i, j + 1), false);
                }
        void Side(IEnumerable<(int I, int J, int K, int L)> pts)
        {
            var e = new Edge([], []);
            foreach (var (i, j, k, l) in pts)
            {
                if (!Q(i, j) || !Q(k, l)) { if (e.P.Count > 1) edges.Add(e); e = new([], []); continue; }
                e.P.Add(V(i, j)); e.Inner.Add(V(k, l));
            }
            if (e.P.Count > 1) edges.Add(e);
        }
        if (rows < 1 || cols < 1) return;
        // ein Zug um die drei freien Seiten: so laufen die Böschungen um die Ecken herum
        Side(Enumerable.Range(0, rows + 1).Select(j => (0, j, 1, j))
             .Concat(Enumerable.Range(0, cols + 1).Select(i => (i, rows, i, rows - 1)))
             .Concat(Enumerable.Range(0, rows + 1).Select(j => (cols, rows - j, cols - 1, rows - j))));
        if (line is null && !other) Side(Enumerable.Range(0, cols + 1).Select(i => (i, 0, i, 1)));
    }

    readonly record struct Foot(Vector3 Top, Vector3 Bottom, float Gap);

    /// <summary>Niedrige Stufen, an denen der untere Boden endet: Sie bekommen keine Böschung (<see cref="Low"/>), aber flach gesehen wäre unter der
    /// oberen Kante ein schwarzer Spalt. Der untere Boden läuft deshalb ein Stück unter der oberen Fläche weiter – waagrecht, so ist er so hell wie
    /// das Gras davor und fällt nicht auf.</summary>
    static IEnumerable<List<Foot>> LiningRuns(Surfaces s, Edge e)
    {
        var (p, o) = Dense(e, fans: false);
        if (p.Count < 2) yield break;
        var low = new float[p.Count]; var need = new bool[p.Count];
        for (int i = 0; i < p.Count; i++)
        {
            low[i] = float.NaN;
            if (s.Top(p[i].X - o[i].X * 0.04f, p[i].Z - o[i].Y * 0.04f, p[i].Y).Y > p[i].Y + 0.06f) continue;   // unter einer anderen Fläche
            var (y, road) = s.Top(p[i].X + o[i].X * 0.08f, p[i].Z + o[i].Y * 0.08f, p[i].Y);
            if (float.IsNaN(y) || road) continue;
            low[i] = y; float gap = p[i].Y - y;
            need[i] = gap > LiningMin && gap <= Low && !s.Below(p[i].X - o[i].X * 0.15f, p[i].Z - o[i].Y * 0.15f, p[i].Y - 0.005f, gap + 1);
        }
        Foot F(int i)
        {
            float gap = float.IsNaN(low[i]) ? 0 : MathF.Max(0, p[i].Y - low[i]), deep = Math.Clamp(gap * LiningDeep, LiningLeast, LiningMost), y = p[i].Y - gap - 0.015f, to = y;
            // unter der oberen Fläche bleiben, auch wenn sie nach innen fällt
            for (float w = 0.25f; w <= 1; w += 0.25f)
                if (s.Top(p[i].X - o[i].X * deep * w, p[i].Z - o[i].Y * deep * w, p[i].Y).Y is var h && !float.IsNaN(h)) to = MathF.Min(to, y + (h - 0.04f - y) / w);
            return new(new(p[i].X + o[i].X * 0.06f, y, p[i].Z + o[i].Y * 0.06f), new(p[i].X - o[i].X * deep, to, p[i].Z - o[i].Y * deep), gap);
        }
        for (int i = 0; i < p.Count; i++)
        {
            if (!need[i]) continue;
            int b = i; while (b + 1 < p.Count && (need[b + 1] || b + 2 < p.Count && need[b + 2])) b++;
            // bis dahin, wo sie ausläuft, und einen Punkt weiter
            int a = i, c = b; bool More(int k) => !float.IsNaN(low[k]) && p[k].Y - low[k] is > 0.005f and <= 2f;
            while (a > 0 && More(a - 1)) a--;
            while (c + 1 < p.Count && More(c + 1)) c++;
            a = Math.Max(0, a - 1); b = c; c = Math.Min(p.Count - 1, c + 1);
            yield return Enumerable.Range(a, c - a + 1).Select(F).ToList();
            i = b;
        }
    }

    /// <summary>Kante verdichtet, mit der Richtung nach außen je Punkt; mit <paramref name="fans"/> an ausspringenden Ecken mehrere.</summary>
    static (List<Vector3> P, List<Vector2> O) Dense(Edge e, bool fans)
    {
        var p = new List<Vector3>(); var o = new List<Vector2>();
        for (int k = 0; k + 1 < e.P.Count; k++)
        {
            Vector3 a = e.P[k], b = e.P[k + 1]; var d = new Vector2(b.X - a.X, b.Z - a.Z); float len = d.Length();
            if (len < 0.02f) continue;
            var n = new Vector2(-d.Y, d.X) / len; var inner = (e.Inner[k] + e.Inner[k + 1] - a - b) / 2;
            if (n.X * inner.X + n.Y * inner.Z > 0) n = -n;
            // ausspringende Ecke: Fächer aus mehreren Richtungen am selben Punkt
            if (fans && p.Count > 0 && Vector2.Dot(d, o[^1]) < 0)
            {
                var from = o[^1]; float turn = MathF.Acos(Math.Clamp(Vector2.Dot(from, n), -1, 1));
                int f = (int)MathF.Ceiling(turn / FanStep);
                for (int i = 1; i < f + 1 && f > 1; i++)
                {
                    float w = turn * i / f, sin = MathF.Sin(turn);
                    if (sin < 1e-3f) break;
                    p.Add(a); o.Add(from * (MathF.Sin(turn - w) / sin) + n * (MathF.Sin(w) / sin));
                }
            }
            int m = Math.Max(1, (int)MathF.Ceiling(len / Spacing));
            for (int i = p.Count == 0 ? 0 : 1; i <= m; i++) { p.Add(Vector3.Lerp(a, b, i / (float)m)); o.Add(n); }
        }
        return (p, o);
    }

    /// <summary>Zusammenhängende Stücke einer Kante, unter denen eine Stufe offen ist, mit dem Fuß der Böschung.</summary>
    static IEnumerable<List<Foot>> Runs(Surfaces s, Edge e)
    {
        var (p, o) = Dense(e, fans: true);
        if (p.Count < 2) yield break;
        // gap: Stufe nach außen; slit: Breite eines Spalts, in dem gar kein Gelände liegt
        var gap = new float[p.Count]; var slit = new float[p.Count]; bool any = false;
        for (int i = 0; i < p.Count; i++)
        {
            if (s.Top(p[i].X - o[i].X * 0.04f, p[i].Z - o[i].Y * 0.04f, p[i].Y).Y > p[i].Y + 0.06f) continue;   // unter einer anderen Fläche
            float Y(float d) => s.Top(p[i].X + o[i].X * d, p[i].Z + o[i].Y * d, p[i].Y).Y;
            float y = Y(0.08f);
            if (!float.IsNaN(y)) gap[i] = p[i].Y - y;
            else
                for (float d = 0.2f; slit[i] == 0 && d <= Slit; d += 0.12f)
                    if (Y(d) is var over && !float.IsNaN(over)) { if (MathF.Abs(p[i].Y - over) > Reach) break; slit[i] = d; gap[i] = p[i].Y - over; }
            any |= Open(i);
        }
        if (!any) yield break;
        bool Open(int i) => gap[i] > Limit || slit[i] > 0;
        // zusammenhängende Stufen, von denen keine hoch ist: offen lassen
        for (int i = 0; i < p.Count; i++)
        {
            if (!Open(i)) continue;
            int b = i; while (b + 1 < p.Count && Open(b + 1)) b++;
            if (gap[i..(b + 1)].Max() <= Low) for (int k = i; k <= b; k++) if (slit[k] == 0) gap[k] = 0;
            i = b;
        }
        for (int i = 0; i < p.Count; i++)
        {
            if (!Open(i)) continue;
            int a = Math.Max(0, i - 1), b = i;
            while (b + 1 < p.Count && (Open(b + 1) || b + 2 < p.Count && Open(b + 2))) b++;
            i = b; b = Math.Min(p.Count - 1, b + 1);
            yield return Feet(s, p, o, gap, slit, a, b);
        }
    }

    static List<Foot> Feet(Surfaces s, List<Vector3> p, List<Vector2> o, float[] gap, float[] slit, int a, int b)
    {
        int n = b - a + 1; var t = new float[n];
        for (int k = 0; k < n; k++)
        {
            int i = a + k; t[k] = 0.05f;
            if (slit[i] > 0) t[k] = slit[i] + 0.1f;
            if (gap[i] <= Limit) continue;
            float max = MathF.Min(Reach, gap[i] * 1.3f + 0.5f);
            for (float d = 0.15f + slit[i]; d <= max; d += 0.15f)
            {
                var (y, road) = s.Top(p[i].X + o[i].X * d, p[i].Z + o[i].Y * d, p[i].Y);
                if (float.IsNaN(y)) break;
                if (road) { t[k] = MathF.Max(t[k], d - 0.15f - RoadGap); break; }
                t[k] = d;
                if (y >= p[i].Y - d) break;
            }
        }
        // Nachbarn nicht zu verschieden, sonst verdreht sich die Böschung
        for (int k = 1; k < n; k++) t[k] = MathF.Min(t[k], t[k - 1] + Vector3.Distance(p[a + k], p[a + k - 1]) + 0.3f);
        for (int k = n - 2; k >= 0; k--) t[k] = MathF.Min(t[k], t[k + 1] + Vector3.Distance(p[a + k], p[a + k + 1]) + 0.3f);
        var res = new List<Foot>(n);
        for (int k = 0; k < n; k++)
        {
            int i = a + k; float x = p[i].X + o[i].X * t[k], z = p[i].Z + o[i].Y * t[k]; float y = s.Top(x, z, p[i].Y).Y;
            if (float.IsNaN(y)) y = p[i].Y - MathF.Max(gap[i], 0);
            // über einen Spalt hinweg auch hinauf, knapp unter die Fläche gegenüber
            if (gap[i] > Limit || slit[i] == 0) y = MathF.Min(y, p[i].Y) - 0.12f; else y -= 0.04f;
            res.Add(new(p[i] - new Vector3(o[i].X * 0.02f, 0.01f, o[i].Y * 0.02f), new(x, y, z), gap[i]));
        }
        return res;
    }

    static (int Items, float Metres, float Highest) Place(Map map, List<Foot> f, Token material, bool grass = true)
    {
        // rechts der Laufrichtung liegt außen (auch um Ecken herum: je Teilstück bestimmt)
        float turn = 0;
        for (int k = 0; k + 1 < f.Count; k++)
        {
            var d = f[k + 1].Top - f[k].Top; var w = f[k].Bottom - f[k].Top + f[k + 1].Bottom - f[k + 1].Top;
            turn += -d.Z * w.X + d.X * w.Z;
        }
        if (turn < 0) f.Reverse();
        int items = 0; float metres = 0, highest = 0;
        for (int a = 0; a < f.Count - 1;)
        {
            // mindestens zwei Spalten: kürzere Geländestücke zeichnet das Spiel nicht
            int left = f.Count - 1 - a, cols = left <= MaxCols ? left : left - MaxCols < 2 ? MaxCols - 2 : MaxCols;
            var q = f.GetRange(a, cols + 1); a += cols;
            if (cols == 1) { q.Insert(1, new(Vector3.Lerp(q[0].Top, q[1].Top, .5f), Vector3.Lerp(q[0].Bottom, q[1].Bottom, .5f), q[0].Gap)); cols = 2; }
            var pa = q[0].Top; var far = q.MaxBy(x => Vector3.DistanceSquared(x.Top, pa)).Top; var u = new Vector3(far.X - pa.X, 0, far.Z - pa.Z);
            if (u.LengthSquared() < 1e-4f) continue;
            var t = Terrain.Add(map, pa, pa + Vector3.Normalize(u) * (2 * cols - 0.5f), material, 0, 2);
            t.Boundary = false; t.IgnoreCutPlanes = true; t.ViewDistance = 1000;
            t.Left.Terrain.Noise = TerrainNoise.Percent0; t.Right.Terrain.Noise = TerrainNoise.Percent0;
            t.StepSize = StepSize.Meters2; t.Recalculate();
            var g = t.Right.Terrain.QuadData; g.Offsets.Clear();
            if (!grass) { t.Left.DetailVegetation = t.Right.DetailVegetation = false; }      // Halme stießen durch die Fläche darüber
            for (int j = 0; j <= 2; j++)
                for (int i = 0; i <= cols; i++)
                    g.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = Vector3.Lerp(q[i].Top, q[i].Bottom, j / 2f) - pa });
            map.AddSector(Map.GetSectorOfCoordinate(pa + u / 2));
            for (int i = 0; i < cols; i++) metres += Vector3.Distance(q[i].Top, q[i + 1].Top);
            items++; highest = MathF.Max(highest, q.Max(x => x.Gap));
        }
        return (items, metres, highest);
    }
}
