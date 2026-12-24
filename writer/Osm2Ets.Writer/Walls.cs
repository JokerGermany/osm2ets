// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Mauer aus OSM (barrier=wall).</summary>
public sealed class WallEntry
{
    public string Osm { get; set; } = "";
    /// <summary>wall=* (noise_barrier, stone_wall, …) und material=*; null = nicht angegeben.</summary>
    public string? Wall { get; set; }
    public string? Material { get; set; }
    public double? Height { get; set; }
    public int Layer { get; set; }
    public List<double[]> Points { get; set; } = [];
}

/// <summary>Kurvenmodell einer Mauer (Zuordnung "walls").</summary>
public sealed class WallSpec
{
    /// <summary>Token aus curve_model.sii, Variante und die Teile am Anfang und Ende.</summary>
    public string Model { get; set; } = "";
    public string Variation { get; set; } = "";
    public string? Start { get; set; }
    public string? End { get; set; }
    /// <summary>Mindestabstand (m) der Mauer vom Rand einer Straße.</summary>
    public float Clearance { get; set; } = 1f;
    public ushort ViewDistance { get; set; } = 400;

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Model, $"{name}.model", errors); StyleSpec.CheckToken(Variation, $"{name}.variation", errors);
        StyleSpec.CheckToken(Start, $"{name}.start", errors); StyleSpec.CheckToken(End, $"{name}.end", errors);
        if (Clearance is < 0 or > 20) errors.Add($"{name}.clearance: 0–20 erwartet");
    }
}

/// <summary>
/// Mauern und Lärmschutzwände aus OSM als Kurven (Curve) auf dem fertigen Gelände. Die Straßen der Karte sind oft breiter als in Wirklichkeit:
/// Wo die Mauer auf der Fahrbahn stünde, rückt sie quer zu ihrer Linie an den Rand (höchstens <see cref="MaxShift"/>, allmählich); wo eine
/// Straße sie kreuzt oder kein Platz ist, bleibt sie offen. Aus: OSM2ETS_NO_WALLS=1.
/// </summary>
internal static class Walls
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_WALLS") != "1";
    /// <summary>Mauern weiter (m) von jeder Straße der Karte entfallen; Lärmschutzwände sind höher und bleiben bis <see cref="NoiseNear"/>.</summary>
    public const float Near = 60f, NoiseNear = 150f;
    /// <summary>Eine Mauer ohne wall=* ist eine Lärmschutzwand, wenn sie mindestens so lang ist (m) und zum größten Teil so nah neben einer
    /// Autobahn oder Kraftfahrstraße herläuft.</summary>
    public const float NoiseLength = 50f, NoiseBeside = 40f, NoiseShare = 0.7f;
    public const float MaxShift = 6f, Sink = 0.15f;
    /// <summary>Kürzere Reste (m) entfallen; längste Stücke; Abweichung des Bodens und der Linie von einem geraden Stück; seitliches Rücken je m.</summary>
    const float MinLength = 4f, MaxPiece = 60f, HeightTol = 0.25f, LineTol = 0.15f, Ease = 0.1f;
    /// <summary>So nah (m) neben einer Brücke und so viel tiefer als sie ist die Mauer offen; ebenso an steileren Böschungen als MaxSlope.</summary>
    const float BridgeReach = 15f, BridgeDrop = 2f, MaxSlope = 0.7f;
    const float Step = 1f, Cell = 25f;

    public sealed record Result(int Noise, int Plain, float Length, float Moved, float Open, int Far, int Bridge, List<Curve> Items);
    readonly record struct Seg(Vector2 A, Vector2 B, float Ya, float Yb, float Half, bool Major, bool Bridge);
    static Vector2 P(double[] p) => new((float)p[0], (float)p[^1]);

    public static Result Apply(Map map, List<WallEntry> walls, Dictionary<string, WallSpec> specs, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
        IEnumerable<JunctionLane> lanes, List<BuildingEntry> buildings, Ground ground)
    {
        var segs = new List<Seg>(); var grid = new Dictionary<(int, int), List<int>>();
        void Add(Seg s)
        {
            if (Vector2.DistanceSquared(s.A, s.B) < 1e-4f) return;
            segs.Add(s); Vector2 lo = Vector2.Min(s.A, s.B), hi = Vector2.Max(s.A, s.B);
            for (int x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell); x++)
                for (int z = (int)MathF.Floor(lo.Y / Cell); z <= (int)MathF.Floor(hi.Y / Cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(segs.Count - 1);
        }
        foreach (var r in roads.Where(styles.ContainsKey))
            for (int i = 0; i + 1 < r.Points.Count && i < styles[r].Length; i++)
            {
                var st = styles[r][i]; Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]), d = b - a; if (d.LengthSquared() < 1e-4f) continue;
                var side = Vector2.Normalize(new Vector2(-d.Y, d.X)) * st.ModelCenter;
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To); bool major = run?.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link";
                Add(new(a + side, b + side, (float)r.Points[i][1], (float)r.Points[i + 1][1], st.RoadType is "ger1" or "ger3" ? MathF.Max(st.Width / 2, 5.25f) : st.Width / 2, major, run?.Bridge == true));
            }
        foreach (var (r, edge, _) in lanes)
            for (int i = 0; i + 1 < r.Points.Count; i++) Add(new(P(r.Points[i]), P(r.Points[i + 1]), (float)r.Points[i][1], (float)r.Points[i + 1][1], edge, false, false));

        IEnumerable<(Seg S, Vector2 Foot, float Y, float Dist)> Around(Vector2 p, float reach)
        {
            var seen = new HashSet<int>();
            for (int x = (int)MathF.Floor((p.X - reach) / Cell); x <= (int)MathF.Floor((p.X + reach) / Cell); x++)
                for (int z = (int)MathF.Floor((p.Y - reach) / Cell); z <= (int)MathF.Floor((p.Y + reach) / Cell); z++)
                    foreach (int k in grid.GetValueOrDefault((x, z)) ?? [])
                    {
                        if (!seen.Add(k)) continue;
                        var s = segs[k]; var ab = s.B - s.A; float t = Math.Clamp(Vector2.Dot(p - s.A, ab) / ab.LengthSquared(), 0, 1); var q = s.A + ab * t;
                        if (Vector2.Distance(p, q) is var d && d <= reach) yield return (s, q, s.Ya + (s.Yb - s.Ya) * t, d);
                    }
        }
        var boxes = buildings.Select(b => { float a = (float)(b.Angle * Math.PI / 180); return (C: P(b.Center), U: new Vector2(MathF.Cos(a), MathF.Sin(a)), L: (float)b.Length / 2, W: (float)b.Width / 2); }).ToList();
        bool InHouse(Vector2 p) => boxes.Any(b => { var d = p - b.C; return MathF.Abs(Vector2.Dot(d, b.U)) < b.L && MathF.Abs(Vector2.Dot(d, new(-b.U.Y, b.U.X))) < b.W; });

        int noise = 0, plain = 0, far = 0, bridge = 0; float length = 0, moved = 0, open = 0; var items = new List<Curve>();
        foreach (var w in walls)
        {
            var line = Sample(w.Points.Select(P).ToList());
            if (line.Count < 2) continue;
            if (w.Layer > 0) { bridge++; continue; }            // auf einer Brücke: Sie hat ein eigenes Geländer, am Boden darunter wäre die Mauer falsch
            float total = (line.Count - 1) * Vector2.Distance(line[0], line[1]);
            bool isNoise = w.Wall == "noise_barrier" || w.Wall is null && total >= NoiseLength && line.Count(p => Around(p, NoiseBeside).Any(n => n.S.Major)) >= NoiseShare * line.Count;
            if (!line.Where((_, i) => i % 5 == 0).Any(p => Around(p, isNoise ? NoiseNear : Near).Any())) { far++; continue; }
            string kind = isNoise ? "noise_barrier" : w.Material is "concrete" || w.Wall is "concrete" ? "concrete" : "stone";
            if (!specs.TryGetValue(kind, out var spec)) continue;

            // Seitliches Rücken je Stelle (rechts der Linie positiv); NaN = offen
            int n = line.Count; var off = new float[n]; var side = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                var d = Vector2.Normalize(line[Math.Min(i + 1, n - 1)] - line[Math.Max(i - 1, 0)]); side[i] = new(-d.Y, d.X);
            }
            for (int i = 0; i < n; i++) off[i] = Beside(line[i]) || Steep(i) ? float.NaN : Room(line[i], side[i], 0, 0);
            // neben einer Brücke liegt der Boden tief unter der Straße, an der die Mauer steht: dort offen
            bool Beside(Vector2 p) => ground.At(p) is { } y && Around(p, BridgeReach).Any(q => q.S.Bridge && q.Y - y > BridgeDrop);
            bool Steep(int i)
            {
                int a = Math.Max(0, i - 2), b = Math.Min(n - 1, i + 2);
                return ground.At(line[a]) is { } ya && ground.At(line[b]) is { } yb && MathF.Abs(yb - ya) > MaxSlope * Vector2.Distance(line[a], line[b]);
            }
            float Room(Vector2 p0, Vector2 s, float start, int sign)
            {
                float o = start;
                for (int round = 0; round < 6; round++)
                {
                    var p = p0 + s * o; float y = ground.At(p) ?? float.NaN; float miss = 0; int to = 0;
                    foreach (var q in Around(p, 20))
                    {
                        float lack = q.S.Half + spec.Clearance - q.Dist;
                        if (lack <= 0.02f || !float.IsNaN(y) && MathF.Abs(q.Y - y) > 4) continue;
                        var dir = Vector2.Normalize(q.S.B - q.S.A);
                        if (MathF.Abs(Vector2.Dot(dir, s)) > 0.7f) return float.NaN;            // Straße kreuzt die Mauer
                        int away = MathF.Sign(Vector2.Dot(p - q.Foot, s)); if (away == 0) return float.NaN;
                        if (to != 0 && away != to || sign != 0 && away != sign) return float.NaN;         // eingeklemmt
                        to = away; miss = MathF.Max(miss, lack / MathF.Max(0.7f, MathF.Abs(Vector2.Dot(Vector2.Normalize(p - q.Foot + s * 1e-4f), s))));
                    }
                    if (miss == 0) return MathF.Abs(o) <= MaxShift && !InHouse(p) ? o : float.NaN;
                    sign = to; o += to * (miss + 0.02f);
                    if (MathF.Abs(o) > MaxShift) return float.NaN;
                }
                return float.NaN;
            }
            // allmählich zur Seite: neben einer gerückten Stelle rücken auch die Nachbarn, je m um Ease weniger
            float gap = Vector2.Distance(line[0], line[1]); var want = (float[])off.Clone();
            for (int i = 0; i < n; i++)
            {
                if (float.IsNaN(off[i])) continue;
                foreach (int dir in new[] { 1, -1 })
                    for (int j = i + dir; j >= 0 && j < n && !float.IsNaN(off[j]); j += dir)
                    {
                        float v = MathF.Abs(off[i]) - Ease * gap * Math.Abs(j - i); if (v <= 0) break;
                        if (v > MathF.Abs(want[j])) want[j] = v * MathF.Sign(off[i]);
                    }
            }
            for (int i = 0; i < n; i++)
                if (!float.IsNaN(want[i]) && MathF.Abs(want[i] - off[i]) > 0.02f) want[i] = Room(line[i], side[i], want[i], MathF.Sign(want[i]));

            int placed = 0;
            for (int i = 0; i < n;)
            {
                if (float.IsNaN(want[i])) { open += gap; i++; continue; }
                int e = i; while (e + 1 < n && !float.IsNaN(want[e + 1])) e++;
                if ((e - i) * gap >= MathF.Min(MinLength, total - gap)) placed += Place(i, e); else open += (e - i + 1) * gap;
                i = e + 1;
            }
            if (placed > 0) { if (isNoise) noise++; else plain++; }

            int Place(int from, int to)
            {
                var pts = new List<Vector3>();
                for (int i = from; i <= to; i++)
                {
                    var p = line[i] + side[i] * want[i];
                    float y = ground.At(p) ?? Around(p, NoiseNear).OrderBy(q => q.Dist).Select(q => q.Y).FirstOrDefault();
                    pts.Add(new(p.X, y - Sink, p.Y)); if (MathF.Abs(want[i]) > 0.02f) moved += gap;
                }
                // gerade Stücke, solange Boden und Linie darauf passen
                var idx = new List<int> { 0 };
                while (idx[^1] < pts.Count - 1)
                {
                    int a = idx[^1], best = a + 1;
                    for (int b = a + 2; b < pts.Count && (b - a) * gap <= MaxPiece && Fits(a, b); b++) best = b;
                    idx.Add(best);
                }
                bool Fits(int a, int b)
                {
                    for (int k = a + 1; k < b; k++)
                    {
                        var q = Vector3.Lerp(pts[a], pts[b], (k - a) / (float)(b - a));
                        if (MathF.Abs(q.Y - pts[k].Y) > HeightTol || Vector2.Distance(new(q.X, q.Z), new(pts[k].X, pts[k].Z)) > LineTol) return false;
                    }
                    return true;
                }
                // sehr kurze Stücke meiden: Sie streckten ein Wandteil von mehreren Metern zusammen
                for (int k = 1; k + 1 < idx.Count;)
                    if ((idx[k] - idx[k - 1]) * gap < MinLength || k + 2 == idx.Count && (idx[k + 1] - idx[k]) * gap < MinLength) idx.RemoveAt(k); else k++;
                var cur = Curve.Add(map, pts[idx[0]], pts[idx[1]], spec.Model); var chain = new List<Curve> { cur };
                for (int k = 2; k < idx.Count; k++) chain.Add(cur = cur.Append(pts[idx[k]], cloneSettings: true));
                for (int k = 0; k < chain.Count; k++)
                {
                    var c = chain[k]; var sc = c.Subcurves[0];
                    sc.CenterPartVariation = spec.Variation; sc.FirstPart = k == 0 ? spec.Start ?? "" : ""; sc.LastPart = k == chain.Count - 1 ? spec.End ?? "" : "";
                    sc.Stretch = 1; sc.Scale = 1; sc.Seed = (uint)(StableSeed(w.Osm) + k);
                    c.UseLinearPath = true; c.Collision = true; c.Shadows = true; c.ViewDistance = spec.ViewDistance;
                    map.AddSector(Map.GetSectorOfCoordinate((c.Node.Position + c.ForwardNode.Position) / 2f));
                }
                items.AddRange(chain); length += (to - from) * gap;
                return chain.Count;
            }
        }
        return new(noise, plain, length, moved, open, far, bridge, items);
    }

    static uint StableSeed(string s) { uint h = 2166136261; foreach (char c in s) h = (h ^ c) * 16777619; return h >> 8; }

    /// <summary>Linie in gleichen Schritten von etwa <see cref="Step"/> m; Anfang und Ende bleiben.</summary>
    static List<Vector2> Sample(List<Vector2> p)
    {
        float len = 0; for (int i = 0; i + 1 < p.Count; i++) len += Vector2.Distance(p[i], p[i + 1]);
        if (len < 0.5f) return [];
        int n = Math.Max(1, (int)MathF.Round(len / Step)); float step = len / n, acc = 0; int k = 0; var res = new List<Vector2>();
        for (int i = 0; i <= n; i++)
        {
            float s = i * step;
            while (k + 2 < p.Count && acc + Vector2.Distance(p[k], p[k + 1]) < s) { acc += Vector2.Distance(p[k], p[k + 1]); k++; }
            float l = Vector2.Distance(p[k], p[k + 1]); res.Add(Vector2.Lerp(p[k], p[k + 1], l < 1e-4f ? 0 : Math.Clamp((s - acc) / l, 0, 1)));
        }
        return res;
    }
}
