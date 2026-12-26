// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßengelände, das über der Fahrbahn einer ANDEREN Straße liegt: Die Punkte des Geländes halten Abstand zu fremden Fahrbahnen,
/// aber ein Quad (bis 4 m) spannt sich auch über die Ecke am Ende einer Straße oder zwischen zwei Spalten hindurch über den Rand –
/// Gras auf dem Asphalt. Hier werden die Ecken solcher Quads so wenig wie möglich gesenkt, bis die Fahrbahn frei ist, die am eigenen
/// Fahrbahnrand nur, wenn es anders nicht geht. Vor dem Füllgelände aufrufen, es richtet sich nach dem Straßengelände.
/// Aus: OSM2ETS_NO_TERRAIN_SETTLE=1.
/// </summary>
public static class TerrainSettle
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TERRAIN_SETTLE") != "1";
    /// <summary>Höhensprünge zwischen aufeinanderfolgenden Stücken schließen, bis zu dieser Höhe (m). Aus: OSM2ETS_NO_TERRAIN_SEAMS=1.</summary>
    public static bool Seams = Environment.GetEnvironmentVariable("OSM2ETS_NO_TERRAIN_SEAMS") != "1";
    public const float SeamMax = 6f;
    /// <summary>Gelände liegt mindestens so weit (m) unter der Fahrbahn; so weit darf es ohne Eingriff heranreichen.</summary>
    public const float Under = 0.08f, Tolerance = 0.04f;
    /// <summary>Höher (m) über der Fahrbahn gehört das Gelände zu einer Straße darüber (Brückenrampe).</summary>
    public const float Above = 2.5f;
    /// <summary>Stücke derselben Straße, die entlang der Straße näher (m) liegen, sind Nachbarn.</summary>
    public const float OwnGap = 25f;
    /// <summary>Kleinster Hebel (Summe der Gewichtsquadrate) der beweglichen Ecken; darunter würden sie viel zu tief gesenkt.</summary>
    public const float LeverMin = 0.06f, OuterLever = 0.35f;
    const float Cell = 4f, Step = 1f, Inset = 0.15f;

    readonly record struct Sample(Vector3 P, int Owner, float S);
    public readonly record struct Result(int Quads, int Points, float Max, int Left, int Seams, float Step);

    public static Result Apply(List<RoadEntry> roads, Dictionary<RoadEntry, Road> first, Dictionary<RoadEntry, Road> last, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        if (!Enabled && !Seams) return default;
        var samples = new List<Sample>(); var grid = new Dictionary<(int, int), List<int>>();
        var items = new List<(Road R, int Owner, float S0, float S1)>();
        for (int o = 0; o < roads.Count; o++)
        {
            var e = roads[o];
            if (!first.TryGetValue(e, out var it) || !last.TryGetValue(e, out var end) || !styles.TryGetValue(e, out var st)) continue;
            float s = 0; int seg = 0;
            for (var r = it; r is not null; r = ReferenceEquals(r, end) ? null : r.ForwardNode.ForwardItem as Road, seg++)
            {
                float len = Vector3.Distance(r.Node.Position, r.ForwardNode.Position);
                items.Add((r, o, s, s + len));
                if (e.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) is { Tunnel: false } && len > 0.1f)
                {
                    var (l, rt) = TerrainClearance.Ground(st[Math.Min(seg, st.Length - 1)]);
                    var chord = r.ForwardNode.Position - r.Node.Position;
                    float ra = TerrainFill.Roll(r.Node.Rotation, chord), rb = TerrainFill.Roll(r.ForwardNode.Rotation, chord);
                    int n = Math.Max(1, (int)MathF.Ceiling(len / Step)), m = Math.Max(2, (int)MathF.Ceiling((l + rt - 2 * Inset) / Step));
                    for (int i = 0; i <= n; i++)
                    {
                        float t = i / (float)n; var (p, right) = AreaCheck.Hermite(r, t);
                        for (int j = 0; j <= m; j++)
                        {
                            float off = -l + Inset + (l + rt - 2 * Inset) * j / m;
                            var q = new Vector3(p.X + right.X * off, p.Y + (ra + (rb - ra) * t) * off, p.Z + right.Y * off);
                            var key = Key(q.X, q.Z);
                            (grid.TryGetValue(key, out var g) ? g : grid[key] = []).Add(samples.Count);
                            samples.Add(new(q, o, s + len * t));
                        }
                    }
                }
                s += len;
            }
        }
        int quads = 0; float max = 0; int left = 0; var moved = new HashSet<(Road, bool, int)>();
        // Endspalten benachbarter Stücke liegen aufeinander: gemeinsam senken
        var twins = new Dictionary<(int, int, bool), List<(Road R, bool Right, int Index)>>();
        foreach (var (r, _, _, _) in items)
            foreach (bool rs in new[] { false, true })
            {
                var q = (rs ? r.Right : r.Left).Terrain.QuadData;
                for (int k = 0; k < q.Offsets.Count; k++)
                    if (q.Offsets[k].Y > 0 && (q.Offsets[k].X == 0 || q.Offsets[k].X == q.Cols)) { var key = Twin(r.Node.Position + q.Offsets[k].Data, rs); (twins.TryGetValue(key, out var tl) ? tl : twins[key] = []).Add((r, rs, k)); }
            }
        // Am gemeinsamen Knoten zweier Stücke steigt das breitere Gelände flacher an als das schmalere: gleiche Stelle, andere Höhe –
        // ein Schlitz quer zur Straße. Beide nehmen die tiefere.
        int seams = 0; float step = 0;
        if (Seams)
            foreach (var l in twins.Values)
            {
                if (l.Count < 2) continue;
                TerrainQuadData Q(int n) => (l[n].Right ? l[n].R.Right : l[n].R.Left).Terrain.QuadData;
                float H(int n) => l[n].R.Node.Position.Y + Q(n).Offsets[l[n].Index].Data.Y;
                float low = Enumerable.Range(0, l.Count).Min(H), high = Enumerable.Range(0, l.Count).Max(H);
                if (high - low < 0.01f || high - low > SeamMax) continue;
                seams++; step = MathF.Max(step, high - low);
                for (int n = 0; n < l.Count; n++) { var q = Q(n); var v = q.Offsets[l[n].Index]; v.Data.Y += low - H(n); q.Offsets[l[n].Index] = v; }
            }
        for (int pass = 0; Enabled && pass < 16; pass++)
        {
            int changed = 0; left = 0;
            foreach (var (r, owner, s0, s1) in items)
                foreach (bool rs in new[] { false, true })
                {
                    var q = (rs ? r.Right : r.Left).Terrain.QuadData;
                    if (q.Offsets.Count == 0 || q.Cols == 0) continue;
                    Dictionary<(int, int), int>? at = null; var o = r.Node.Position;
                    // ohne fremde Fahrbahn in der Nähe überspringen
                    Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
                    foreach (var v in q.Offsets) { var p = new Vector2(o.X + v.Data.X, o.Z + v.Data.Z); lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p); }
                    if (!Foreign(lo, hi, owner, s0, s1)) continue;
                    at = []; for (int k = 0; k < q.Offsets.Count; k++) at[(q.Offsets[k].X, q.Offsets[k].Y)] = k;
                    for (int i = 0; i < q.Cols; i++)
                        for (int j = 0; j < q.Rows; j++)
                        {
                            if (!at.TryGetValue((i, j), out int a) || !at.TryGetValue((i + 1, j), out int b) || !at.TryGetValue((i + 1, j + 1), out int c) || !at.TryGetValue((i, j + 1), out int d)) continue;
                            bool hit = false;
                            foreach (var (x, y, z) in new[] { (a, b, c), (a, c, d), (a, b, d), (b, c, d) })
                            {
                                Vector3 px = o + q.Offsets[x].Data, py = o + q.Offsets[y].Data, pz = o + q.Offsets[z].Data;
                                float x0 = MathF.Min(px.X, MathF.Min(py.X, pz.X)), x1 = MathF.Max(px.X, MathF.Max(py.X, pz.X)), z0 = MathF.Min(px.Z, MathF.Min(py.Z, pz.Z)), z1 = MathF.Max(px.Z, MathF.Max(py.Z, pz.Z));
                                float det = (py.Z - pz.Z) * (px.X - pz.X) + (pz.X - py.X) * (px.Z - pz.Z);
                                if (MathF.Abs(det) < 1e-4f) continue;
                                float worst = Tolerance; Vector3 w = default;
                                foreach (int k in Near(x0, x1, z0, z1))
                                {
                                    var sm = samples[k];
                                    if (sm.Owner == owner && sm.S > s0 - OwnGap && sm.S < s1 + OwnGap) continue;
                                    float u = ((py.Z - pz.Z) * (sm.P.X - pz.X) + (pz.X - py.X) * (sm.P.Z - pz.Z)) / det, v = ((pz.Z - px.Z) * (sm.P.X - pz.X) + (px.X - pz.X) * (sm.P.Z - pz.Z)) / det, t = 1 - u - v;
                                    if (u < -1e-3f || v < -1e-3f || t < -1e-3f) continue;
                                    float over = u * px.Y + v * py.Y + t * pz.Y - (sm.P.Y - Under);
                                    if (over > worst && over < Above) { worst = over; w = new(u, v, t); }
                                }
                                if (worst <= Tolerance) continue;
                                // Reihe 1 liegt am eigenen Fahrbahnrand: nur, wenn die Punkte weiter außen nicht reichen
                                float wx = 0, wy = 0, wz = 0, sum = 0;
                                for (int row = 2; row >= 1 && sum < (row == 1 ? OuterLever : LeverMin); row--)
                                {
                                    wx = q.Offsets[x].Y >= row ? w.X : 0; wy = q.Offsets[y].Y >= row ? w.Y : 0; wz = q.Offsets[z].Y >= row ? w.Z : 0;
                                    sum = wx * wx + wy * wy + wz * wz;
                                }
                                if (sum < LeverMin) { left++; continue; }
                                max = MathF.Max(max, worst - Under); hit = true;
                                Lower(r, rs, q, x, worst * wx / sum); Lower(r, rs, q, y, worst * wy / sum); Lower(r, rs, q, z, worst * wz / sum);
                            }
                            if (hit) { changed++; if (pass == 0) quads++; }
                        }
                }
            if (changed == 0) break;
        }
        return new(quads, moved.Count, max, left, seams, step);

        static (int, int) Key(float x, float z) => ((int)MathF.Floor(x / Cell), (int)MathF.Floor(z / Cell));
        static (int, int, bool) Twin(Vector3 p, bool rs) => ((int)MathF.Round(p.X * 20), (int)MathF.Round(p.Z * 20), rs);
        bool Foreign(Vector2 lo, Vector2 hi, int owner, float s0, float s1)
        {
            var (i0, k0) = Key(lo.X, lo.Y); var (i1, k1) = Key(hi.X, hi.Y);
            for (int i = i0; i <= i1; i++) for (int k = k0; k <= k1; k++)
                if (grid.TryGetValue((i, k), out var g))
                    foreach (int n in g) { var sm = samples[n]; if (sm.Owner != owner || sm.S < s0 - OwnGap || sm.S > s1 + OwnGap) return true; }
            return false;
        }
        IEnumerable<int> Near(float x0, float x1, float z0, float z1)
        {
            var (i0, k0) = Key(x0, z0); var (i1, k1) = Key(x1, z1);
            for (int i = i0; i <= i1; i++) for (int k = k0; k <= k1; k++)
                if (grid.TryGetValue((i, k), out var g))
                    foreach (int n in g) { var p = samples[n].P; if (p.X >= x0 && p.X <= x1 && p.Z >= z0 && p.Z <= z1) yield return n; }
        }
        void Lower(Road r, bool rs, TerrainQuadData q, int k, float by)
        {
            if (by <= 0) return;
            var v = q.Offsets[k]; var key = Twin(r.Node.Position + v.Data, rs);
            if ((v.X == 0 || v.X == q.Cols) && twins.TryGetValue(key, out var tl))
                foreach (var (r2, _, k2) in tl)
                {
                    if (ReferenceEquals(r2, r) && k2 == k) continue;
                    var q2 = (rs ? r2.Right : r2.Left).Terrain.QuadData; var v2 = q2.Offsets[k2];
                    if (MathF.Abs(r2.Node.Position.Y + v2.Data.Y - r.Node.Position.Y - v.Data.Y) > 0.02f || v2.Y == 0) continue;
                    v2.Data.Y -= by; q2.Offsets[k2] = v2; moved.Add((r2, rs, k2));
                }
            v.Data.Y -= by; q.Offsets[k] = v; moved.Add((r, rs, k));
        }
    }
}
