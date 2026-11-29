// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;
using DColor = System.Drawing.Color;

namespace Osm2Ets.Writer;

/// <summary>
/// Wasserläufe aus OSM (Zwischenformat: waterways – Flüsse, Kanäle, Bäche, Gräben als Linien).
/// <list type="bullet">
/// <item>Wasserspiegel entlang der Linie (<see cref="Line"/>): Gelände alle ≤ 2 m, über ±5 m das Minimum, je Art
/// <see cref="Style.Below"/> darunter; dann die monotone Hülle max(laufendes Minimum vorwärts, rückwärts). Die
/// OSM-Wegrichtung zählt nicht: in den Testdaten waren ganze Bäche gegen das Gefälle gezeichnet, ein laufendes
/// Minimum in Wegrichtung grub dort bis 78 m tiefe Schluchten. Die Hülle fällt in mindestens einer Richtung.</item>
/// <item>Ausgeblendet: wo der Spiegel mehr als <see cref="Style.MaxCut"/> unter dem Gelände läge (Dämme, Brückenrampen,
/// Kuppen im Geländemodell), unter Straßen ohne Brücke und Prefabs (<see cref="Index.HideNear"/>), Reste unter
/// <see cref="MinPart"/> m. Was bleibt, sind <see cref="Part"/>s; Wasser-Items laufen bergab.</item>
/// <item>Gelände (<see cref="Index.Post"/>): bis zur halben Rinnenbreite (mindestens <see cref="MinHalf"/>, damit das
/// 2-m-Raster sie trifft) auf Grund abgesenkt, daneben eine Böschung (<see cref="Bank"/> m) mindestens
/// <see cref="Water.ShoreAbove"/> über dem Spiegel, darüber geneigt (<see cref="BankSlope"/>), am Rand der
/// Zone (<see cref="RimFade"/>) zurück aufs Gelände.</item>
/// <item>Wasser: Terrain-Items entlang der Abschnitte (Material „… stream“), auf Spiegelhöhe, so breit wie die Rinne
/// plus <see cref="UnderBank"/> je Seite unter die Böschung; feine Füllreihen entlang der Linie (<see cref="TerrainFill.ExtraZoneRects"/>),
/// Straßengelände endet davor (<see cref="Index.ClampRoadTerrain"/>), Grund mit eigenem Material (<see cref="Index.PaintBeds"/>).</item>
/// </list>
/// Annahmen (im Spiel ungeprüft): Fließrichtung des Materials folgt der Item-Richtung; Farbwerte; Tiefen.
/// Aus: OSM2ETS_NO_WATERWAYS=1.
/// </summary>
public static class Waterways
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_WATERWAYS") != "1";

    /// <summary>Wassermaterial (fließend), Farbe wie terrain_color.water.sii (Rot = Palette, Grün = Sichttiefe,
    /// Blau = Schaum), Material des Grunds, Spiegel unter dem Gelände (m), Grund unter dem Spiegel (m), größte
    /// Tiefe des Spiegels unter dem Gelände (m; tiefer: ausgeblendet).</summary>
    public sealed record Style(string Material, DColor Color, string Bed, float Below, float Depth, float MaxCut);

    static DColor C(int r, int g, int b) => DColor.FromArgb(0, r, g, b);

    /// <summary>Darstellung je Art (terrain_material.water.sii: wtr_tran_03 „transparent water small waves 01 stream“,
    /// wtr_tran_02 „calm 01 stream“; Grund: share_263 Flussbett, 29 Kiesel, 20 Schlamm).</summary>
    public static Style StyleOf(string kind) => kind switch
    {
        "river" => new("wtr_tran_03", C(25, 2, 0), "share_263", 1.0f, 1.2f, 4f),
        "canal" => new("wtr_tran_02", C(24, 3, 0), "20", 1.0f, 1.5f, 4f),
        "stream" or "tidal_channel" => new("wtr_tran_02", C(25, 1, 0), "29", 0.45f, 0.35f, 2.5f),
        _ => new("wtr_tran_02", C(16, 1, 0), "20", 0.4f, 0.3f, 2.5f),      // ditch, drain
    };

    /// <summary>Kleinste halbe Rinnenbreite (m): das 2-m-Füllraster hat dann in jeder Zelle einen Punkt in der Rinne.</summary>
    public const float MinHalf = 1.5f;
    /// <summary>Rinnen schmaler als das (m): feine Füllreihen mit 2-m-Raster, sonst 4 m.</summary>
    public const float FineBelow = 6f;
    /// <summary>Wasser reicht so weit (m) je Seite unter die Böschung: Zwischen dem letzten Rasterpunkt im Grund und dem
    /// ersten auf der Böschung (bis 2 m) steigt das Gelände linear; mit 0,5 m lag der Rand des Wassers an 7,6 % der
    /// Länge noch über dem Gelände (offene Kante), mit 1,5 m an 1,2 % (Testkarte).</summary>
    public const float UnderBank = 1.5f;
    /// <summary>Böschung neben der Rinne (m), Neigung darüber hinaus (Höhe je m).</summary>
    public const float Bank = 2f, BankSlope = 0.6f;
    /// <summary>Danach klingen Anhebung und Deckel so weit (m) aus (= <see cref="Water.ZoneReach"/>).</summary>
    public const float RimFade = 3f;
    /// <summary>Abtastung (m), Fenster für das Minimum (±m), Länge der Wasser-Items (m), Länge der feinen Zonen (m).</summary>
    public const float SampleStep = 2f, Window = 5f, ItemLength = 25f, ZoneLength = 25f;
    /// <summary>Kürzester gezeichneter Abschnitt (m); Abstand zu Straßen und Prefabs (m, über deren Rand und die Rinne hinaus).</summary>
    public const float MinPart = 20f, RoadGap = 1f;
    /// <summary>Zweite Berechnung (mit Prefab-Böschungen): bis so viel (m) über <see cref="Style.MaxCut"/> bleibt sichtbar,
    /// was die erste zeigte (das Straßengelände ist schon danach gekürzt).</summary>
    public const float Recheck = 1f;
    /// <summary>Vereinfachung der Abschnitte: Lage (m), Spiegel zählt zehnfach.</summary>
    public const float Simplify = 0.3f;
    const float Bucket = 32f;
    /// <summary>Sichtprüfung: größte Entfernung zur Straße (m, = Sichtweite des Füllgeländes), Augenhöhe über der
    /// Fahrbahn (m, Lkw), Abstand der Augenpunkte (m), Schrittweite entlang der Sichtlinie (m), geprüft jeder
    /// n-te Abtastpunkt.</summary>
    public const float SightRange = 1000f, EyeHeight = 2.5f, EyeStep = 20f, RayStep = 5f, EyeBucket = 100f;
    public const int CheckEvery = 5;
    /// <summary>Sichthindernisse: Raster (m), Waldhöhe (m, Annahme), frei bleiben die ersten Meter vor dem Auge
    /// (Straßenrand) und vor dem Ziel (Ufergehölz am Bach selbst verdeckt nicht).</summary>
    public const float OccCell = 5f, ForestHeight = 15f, OccSkipEye = 10f, OccSkipTarget = 5f;
    /// <summary>Ziel der Sichtlinie so hoch (m) über dem Gelände an der Linie.</summary>
    public const float TargetAbove = 0.5f;

    /// <summary>Wasserlauf aus OSM mit Abtastpunkten (≤ <see cref="SampleStep"/>, samt Knoten der Linie).</summary>
    public sealed class Line
    {
        public string Osm = "", Kind = "";
        public float Half;              // halbe Rinnenbreite (mindestens MinHalf)
        public Style Style = StyleOf("stream");
        public Vector2[] S = [];        // Abtastpunkte
        public float[] Arc = [];        // Bogenlänge je Punkt
        public float[] Lv = [];         // Wasserspiegel je Punkt
        public bool[] Vis = [];         // gezeichnet
    }

    /// <summary>Gezeichneter Abschnitt einer Linie: Punkte und Spiegel, bergab.</summary>
    public sealed class Part
    {
        public required Line Line;
        public Vector2[] P = [];
        public float[] L = [];
    }

    public sealed record Result(int Lines, int Parts, int Items, float Km, Dictionary<string, float> KmByKind, float CutKm, float RoadKm, float UnseenKm);

    public sealed class Index
    {
        public readonly List<Line> Lines = [];
        public readonly List<Part> Parts = [];
        readonly Dictionary<(int, int), List<(Part Pt, int I)>> cells = [];
        /// <summary>Ausgeblendet (km): zu tief unter dem Gelände bzw. unter Straßen/Prefabs.</summary>
        public float CutKm, RoadKm;
        int passes;

        public Index(IEnumerable<WaterwayEntry> entries)
        {
            foreach (var e in entries)
            {
                var pts = e.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
                for (int i = pts.Count - 1; i > 0; i--)
                    if (Vector2.DistanceSquared(pts[i], pts[i - 1]) < 1e-4f) pts.RemoveAt(i);
                if (pts.Count < 2) continue;
                var s = new List<Vector2> { pts[0] };
                for (int i = 1; i < pts.Count; i++)
                {
                    int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(pts[i - 1], pts[i]) / SampleStep));
                    for (int k = 1; k <= n; k++) s.Add(Vector2.Lerp(pts[i - 1], pts[i], k / (float)n));
                }
                var arc = new float[s.Count];
                for (int i = 1; i < s.Count; i++) arc[i] = arc[i - 1] + Vector2.Distance(s[i - 1], s[i]);
                Lines.Add(new Line
                {
                    Osm = e.Osm, Kind = e.Kind, Half = MathF.Max((float)e.Width / 2, MinHalf), Style = StyleOf(e.Kind),
                    S = [.. s], Arc = arc, Lv = new float[s.Count], Vis = Enumerable.Repeat(true, s.Count).ToArray(),
                });
            }
        }

        static int Key(float v) => (int)MathF.Floor(v / Bucket);

        /// <summary>Wasserspiegel aller Linien aus der Höhenfunktion, Abschnitte neu; danach sind Abfragen möglich.
        /// Ab dem zweiten Aufruf wird nur noch ausgeblendet (mit <see cref="Recheck"/> Spielraum).</summary>
        public void ComputeLevels(Func<float, float, float> height)
        {
            float cut = 0;
            foreach (var l in Lines)
            {
                int n = l.S.Length;
                var g = new float[n];
                for (int k = 0; k < n; k++) g[k] = height(l.S[k].X, l.S[k].Y);
                if (g.All(float.IsNaN)) { Array.Fill(l.Vis, false); continue; }
                float last = g.First(v => !float.IsNaN(v));
                for (int k = 0; k < n; k++) if (float.IsNaN(g[k])) g[k] = last; else last = g[k];
                // Minimum über ±Window (Bogenlänge), dann die monotone Hülle
                var lv = new float[n];
                for (int k = 0, a = 0, b = 0; k < n; k++)
                {
                    while (l.Arc[a] < l.Arc[k] - Window) a++;
                    while (b + 1 < n && l.Arc[b + 1] <= l.Arc[k] + Window) b++;
                    float m = float.PositiveInfinity;
                    for (int j = a; j <= b; j++) m = MathF.Min(m, g[j]);
                    lv[k] = m - l.Style.Below;
                }
                var fwd = new float[n]; var bwd = new float[n];
                for (int k = 0; k < n; k++) fwd[k] = k == 0 ? lv[0] : MathF.Min(fwd[k - 1], lv[k]);
                for (int k = n - 1; k >= 0; k--) bwd[k] = k == n - 1 ? lv[k] : MathF.Min(bwd[k + 1], lv[k]);
                float limit = l.Style.MaxCut + (passes > 0 ? Recheck : 0);
                for (int k = 0; k < n; k++)
                {
                    l.Lv[k] = MathF.Max(fwd[k], bwd[k]);
                    if (l.Vis[k] && g[k] - l.Lv[k] > limit)
                    {
                        l.Vis[k] = false;
                        cut += Seg(l, k);
                    }
                }
            }
            passes++;
            CutKm += cut / 1000;
            if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null)
                Console.Error.WriteLine($"WWCUT pass {passes}: {cut / 1000:0.00} km zu tief");
            Rebuild();
        }

        /// <summary>Länge, für die Abtastpunkt k steht (halbe Abstände zu den Nachbarn).</summary>
        static float Seg(Line l, int k) =>
            ((k + 1 < l.S.Length ? l.Arc[k + 1] : l.Arc[k]) - (k > 0 ? l.Arc[k - 1] : l.Arc[k])) / 2;

        /// <summary>Unter Straßen (ohne Brücken und Tunnel) und Prefabs ausblenden: bis zur halben Fahrbahnbreite plus
        /// <see cref="RoadGap"/> plus halbe Rinne von der Mittellinie (Durchlass), Prefabs mit Strecken Knoten → Mitte.</summary>
        public void HideNear(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                             List<(Vector3[] Nodes, float HalfWidth)> prefabs)
        {
            var segs = new List<(Vector2 A, Vector2 B, float R)>();
            foreach (var r in roads)
            {
                if (!styles.TryGetValue(r, out var st)) continue;
                for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
                {
                    if (r.Runs.Any(x => (x.Bridge || x.Tunnel) && k >= x.From && k < x.To)) continue;
                    segs.Add((new Vector2((float)r.Points[k][0], (float)r.Points[k][2]),
                              new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]), st[k].Width / 2 + RoadGap));
                }
            }
            foreach (var (nodes, hw) in prefabs)
            {
                if (nodes.Length == 0) continue;
                var c3 = nodes.Aggregate(Vector3.Zero, (s, n) => s + n) / nodes.Length;
                var c = new Vector2(c3.X, c3.Z);
                foreach (var n in nodes) segs.Add((new Vector2(n.X, n.Z), c, hw + RoadGap));
            }
            var idx = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b, r) = segs[i];
                float reach = r + 8;      // + halbe Rinne (höchstens ein paar Meter)
                for (int x = Key(MathF.Min(a.X, b.X) - reach); x <= Key(MathF.Max(a.X, b.X) + reach); x++)
                    for (int z = Key(MathF.Min(a.Y, b.Y) - reach); z <= Key(MathF.Max(a.Y, b.Y) + reach); z++)
                    {
                        if (!idx.TryGetValue((x, z), out var li)) idx[(x, z)] = li = [];
                        li.Add(i);
                    }
            }
            float hid = 0;
            foreach (var l in Lines)
                for (int k = 0; k < l.S.Length; k++)
                {
                    if (!l.Vis[k] || !idx.TryGetValue((Key(l.S[k].X), Key(l.S[k].Y)), out var li)) continue;
                    foreach (int i in li)
                    {
                        var (a, b, r) = segs[i];
                        if (DistSeg(l.S[k], a, b) <= r + MathF.Min(l.Half, 8)) { l.Vis[k] = false; hid += Seg(l, k); break; }
                    }
                }
            RoadKm += hid / 1000;
            Rebuild();
        }

        /// <summary>Ausgeblendet (km): von keiner befahrbaren Straße aus sichtbar.</summary>
        public float UnseenKm;

        /// <summary>Nur zeigen, was man vom befahrbaren Netz aus sieht: Auge <see cref="EyeHeight"/> über jedem
        /// Fahrbahnpunkt (alle <see cref="EyeStep"/> m, ohne Sichtstücke), Ziel <see cref="TargetAbove"/> über dem
        /// Gelände an der Linie (ohne Rinne); sichtbar, wenn ein Auge höchstens <see cref="SightRange"/> m entfernt
        /// ist und weder Geländeraster noch Wald und Gebäude (<see cref="Occluders"/>) die Linie überragen.
        /// Geprüft alle ~10 m; ein sichtbarer Prüfpunkt gilt für ±10 m.</summary>
        public void HideUnseen(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, Func<float, float, float> height,
                               Func<float, float, float>? occluder = null)
        {
            var eyes = new Dictionary<(int, int), List<Vector3>>();
            foreach (var r in roads)
            {
                if (!styles.TryGetValue(r, out var st)) continue;
                float acc = EyeStep;
                for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
                {
                    if (st[k].Secret == true) { acc = EyeStep; continue; }
                    var a = new Vector3((float)r.Points[k][0], (float)r.Points[k][1], (float)r.Points[k][2]);
                    var b = new Vector3((float)r.Points[k + 1][0], (float)r.Points[k + 1][1], (float)r.Points[k + 1][2]);
                    float d = Vector3.Distance(a, b);
                    for (float t = 0; t < d; t += 1)
                    {
                        acc += 1;
                        if (acc < EyeStep) continue;
                        acc = 0;
                        var e = Vector3.Lerp(a, b, t / d) + new Vector3(0, EyeHeight, 0);
                        var key = ((int)MathF.Floor(e.X / EyeBucket), (int)MathF.Floor(e.Z / EyeBucket));
                        if (!eyes.TryGetValue(key, out var li)) eyes[key] = li = [];
                        li.Add(e);
                    }
                }
            }
            bool Sees(Vector3 e, Vector3 w, float skip)
            {
                var d2 = new Vector2(w.X - e.X, w.Z - e.Z);
                float len = d2.Length();
                for (float s = 2; s < len - skip; s += RayStep)
                {
                    float u = s / len;
                    float x = e.X + d2.X * u, z = e.Z + d2.Y * u;
                    float g = height(x, z);
                    if (occluder is not null && s > OccSkipEye && s < len - OccSkipTarget) g += occluder(x, z);
                    if (!float.IsNaN(g) && g > e.Y + (w.Y - e.Y) * u + 0.05f) return false;
                }
                return true;
            }
            float hid = 0;
            int br = (int)MathF.Ceiling(SightRange / EyeBucket);
            foreach (var l in Lines)
            {
                int n = l.S.Length;
                var seen = new bool[n];
                float skip = 2;
                for (int k = 0; k < n; k++)
                {
                    if (!l.Vis[k] || (k % CheckEvery != 0 && k != n - 1)) continue;
                    // Ziel: die Rinne an ihrem Rand (Gelände ohne Rinne + 0,5 m) – in die Rinne selbst sieht man
                    // aus der Ferne nur flach hinein, das Spiel zeigt sie ebenso
                    float gk = height(l.S[k].X, l.S[k].Y);
                    var w = new Vector3(l.S[k].X, (float.IsNaN(gk) ? l.Lv[k] : MathF.Max(gk, l.Lv[k])) + TargetAbove, l.S[k].Y);
                    int bx = (int)MathF.Floor(w.X / EyeBucket), bz = (int)MathF.Floor(w.Z / EyeBucket);
                    var cand = new List<(float D, Vector3 E)>();
                    for (int i = bx - br; i <= bx + br; i++)
                        for (int j = bz - br; j <= bz + br; j++)
                            if (eyes.TryGetValue((i, j), out var li))
                                foreach (var e in li)
                                {
                                    float dd = Vector2.Distance(new Vector2(e.X, e.Z), l.S[k]);
                                    if (dd <= SightRange) cand.Add((dd, e));
                                }
                    cand.Sort((p, q) => p.D.CompareTo(q.D));
                    if (!cand.Any(c => Sees(c.E, w, skip))) continue;
                    for (int j = Math.Max(0, k - CheckEvery); j <= Math.Min(n - 1, k + CheckEvery); j++) seen[j] = true;
                }
                for (int k = 0; k < n; k++)
                    if (l.Vis[k] && !seen[k]) { l.Vis[k] = false; hid += Seg(l, k); }
            }
            UnseenKm += hid / 1000;
            Rebuild();
        }

        /// <summary>Sichthindernisse als Höhe über dem Gelände (m) im 5-m-Raster: Wald (OSM-Waldflächen)
        /// <see cref="ForestHeight"/>, Gebäude mit ihrer Höhe (sonst Geschosse × 3 m + 2 m, sonst 8 m).</summary>
        public static Func<float, float, float> Occluders(IEnumerable<ForestEntry> forests, IEnumerable<BuildingEntry> buildings)
        {
            var occ = new Dictionary<(int, int), float>();
            static int K(float v) => (int)MathF.Floor(v / OccCell);
            void Put(int i, int j, float h) { if (h > occ.GetValueOrDefault((i, j))) occ[(i, j)] = h; }
            static bool InRing(List<double[]> r, float x, float z)
            {
                bool inside = false;
                for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
                {
                    double xi = r[i][0], zi = r[i][1], xj = r[j][0], zj = r[j][1];
                    if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) inside = !inside;
                }
                return inside;
            }
            foreach (var f in forests)
            {
                if (f.Outer.Count < 3) continue;
                int x0 = K((float)f.Outer.Min(p => p[0])), x1 = K((float)f.Outer.Max(p => p[0]));
                int z0 = K((float)f.Outer.Min(p => p[1])), z1 = K((float)f.Outer.Max(p => p[1]));
                for (int i = x0; i <= x1; i++)
                    for (int j = z0; j <= z1; j++)
                    {
                        float cx = (i + 0.5f) * OccCell, cz = (j + 0.5f) * OccCell;
                        if (InRing(f.Outer, cx, cz) && !f.Inner.Any(r => r.Count >= 3 && InRing(r, cx, cz))) Put(i, j, ForestHeight);
                    }
            }
            foreach (var b in buildings)
            {
                float h = (float)(b.Height ?? (b.Levels is double lv ? lv * 3 + 2 : 8));
                float a = (float)(b.Angle * Math.PI / 180);
                var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var v = new Vector2(-u.Y, u.X);
                var c = new Vector2((float)b.Center[0], (float)b.Center[1]);
                float hl = (float)b.Length / 2, hw = (float)b.Width / 2, rr = hl + hw;
                for (int i = K(c.X - rr); i <= K(c.X + rr); i++)
                    for (int j = K(c.Y - rr); j <= K(c.Y + rr); j++)
                    {
                        var d = new Vector2((i + 0.5f) * OccCell, (j + 0.5f) * OccCell) - c;
                        if (MathF.Abs(Vector2.Dot(d, u)) <= hl + OccCell / 2 && MathF.Abs(Vector2.Dot(d, v)) <= hw + OccCell / 2) Put(i, j, h);
                    }
            }
            return (x, z) => occ.GetValueOrDefault((K(x), K(z)));
        }

        static float DistSeg(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a; float l2 = ab.LengthSquared();
            float t = l2 > 1e-9f ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>Abschnitte aus den sichtbaren Punkten (kürzere als <see cref="MinPart"/> entfallen), vereinfacht,
        /// bergab gerichtet; Raumindex neu.</summary>
        void Rebuild()
        {
            Parts.Clear();
            cells.Clear();
            foreach (var l in Lines)
            {
                int n = l.S.Length;
                for (int a = 0; a < n;)
                {
                    if (!l.Vis[a]) { a++; continue; }
                    int b = a;
                    while (b + 1 < n && l.Vis[b + 1]) b++;
                    if (l.Arc[b] - l.Arc[a] < MinPart) { for (int k = a; k <= b; k++) l.Vis[k] = false; a = b + 1; continue; }
                    var keep = new List<int> { a };
                    Reduce(l, a, b, keep);
                    keep.Add(b);
                    var part = new Part { Line = l, P = keep.Select(k => l.S[k]).ToArray(), L = keep.Select(k => l.Lv[k]).ToArray() };
                    if (part.L[^1] > part.L[0] + 0.01f) { Array.Reverse(part.P); Array.Reverse(part.L); }
                    Parts.Add(part);
                    a = b + 1;
                }
            }
            foreach (var pt in Parts)
            {
                float r = pt.Line.Half + Bank + RimFade;
                for (int i = 0; i + 1 < pt.P.Length; i++)
                {
                    var a = pt.P[i]; var b = pt.P[i + 1];
                    for (int x = Key(MathF.Min(a.X, b.X) - r); x <= Key(MathF.Max(a.X, b.X) + r); x++)
                        for (int z = Key(MathF.Min(a.Y, b.Y) - r); z <= Key(MathF.Max(a.Y, b.Y) + r); z++)
                        {
                            if (!cells.TryGetValue((x, z), out var c)) cells[(x, z)] = c = [];
                            c.Add((pt, i));
                        }
                }
            }
        }

        /// <summary>Douglas-Peucker zwischen a und b (ohne die Enden): Lage und Spiegel (×10) gegen die Sehne.</summary>
        static void Reduce(Line l, int a, int b, List<int> keep)
        {
            if (b - a < 2) return;
            var pa = l.S[a]; var pb = l.S[b];
            float best = Simplify; int at = -1;
            for (int k = a + 1; k < b; k++)
            {
                float t = (l.Arc[k] - l.Arc[a]) / MathF.Max(l.Arc[b] - l.Arc[a], 1e-6f);
                float e = MathF.Max(DistSeg(l.S[k], pa, pb), 10 * MathF.Abs(l.Lv[k] - (l.Lv[a] + (l.Lv[b] - l.Lv[a]) * t)));
                if (e > best) { best = e; at = k; }
            }
            if (at < 0) return;
            Reduce(l, a, at, keep);
            keep.Add(at);
            Reduce(l, at, b, keep);
        }

        /// <summary>Abschnitte in der Nähe: (Abschnitt, Abstand zur Mittellinie, Spiegel dort).</summary>
        IEnumerable<(Part Pt, float D, float Level)> Near(float x, float z)
        {
            if (!cells.TryGetValue((Key(x), Key(z)), out var c)) yield break;
            var p = new Vector2(x, z);
            foreach (var (pt, i) in c)
            {
                var a = pt.P[i]; var b = pt.P[i + 1];
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 > 1e-9f ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
                float d = Vector2.Distance(p, a + ab * t);
                if (d > pt.Line.Half + Bank + RimFade) continue;
                yield return (pt, d, pt.L[i] + (pt.L[i + 1] - pt.L[i]) * t);
            }
        }

        /// <summary>Abstand zum Wasser (innen positiv: halbe Rinnenbreite − Abstand zur Mittellinie), für Bäume und
        /// Straßengelände; −∞ ohne Abschnitt in der Nähe.</summary>
        public float Distance(Vector2 p)
        {
            float best = float.NegativeInfinity;
            foreach (var (pt, d, _) in Near(p.X, p.Y)) best = MathF.Max(best, pt.Line.Half - d);
            return best;
        }

        /// <summary>Rasterhöhe h an (x, z) nach den Wasserläufen: Rinne abgesenkt, Böschung mindestens über dem
        /// Spiegel, darüber geneigt; nach der Böschung klingen Deckel und Anhebung bis zum Zonenrand aus (sonst
        /// stünde dort am Hang eine Stufe).</summary>
        public float Post(float x, float z, float h)
        {
            float bed = float.PositiveInfinity, cap = float.PositiveInfinity, floor = float.NegativeInfinity;
            bool any = false;
            foreach (var (pt, d, lv) in Near(x, z))
            {
                any = true;
                float half = pt.Line.Half;
                if (d <= half) { bed = MathF.Min(bed, lv - pt.Line.Style.Depth); continue; }
                float e = d - half, shore = lv + Water.ShoreAbove;
                float fade = e <= Bank ? 0 : MathF.Min(1, (e - Bank) / RimFade);
                float c = shore + BankSlope * e;
                cap = MathF.Min(cap, c + MathF.Max(0, h - c) * fade);
                if (fade < 1) floor = MathF.Max(floor, h + (1 - fade) * (shore - h));
            }
            if (!any) return h;
            if (!float.IsPositiveInfinity(bed)) return MathF.Min(h, bed);
            float h1 = MathF.Min(h, cap);
            return float.IsNegativeInfinity(floor) ? h1 : MathF.Max(h1, MathF.Min(floor, cap));
        }

        /// <summary>Rechtecke entlang der Abschnitte (Stücke ≤ <see cref="ZoneLength"/>) für die feinen Füllreihen
        /// (2-m-Raster unter <see cref="FineBelow"/> m Rinnenbreite, sonst 4 m).</summary>
        public List<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects()
        {
            var res = new List<(Vector2, Vector2, bool)>();
            foreach (var pt in Parts)
            {
                float r = pt.Line.Half + Bank + Water.ZoneReach;
                bool fine = 2 * pt.Line.Half < FineBelow;
                var cur = new List<Vector2> { pt.P[0] };
                float acc = 0;
                for (int i = 1; i < pt.P.Length; i++)
                {
                    var a = pt.P[i - 1]; var b = pt.P[i];
                    float d = Vector2.Distance(a, b);
                    int n = Math.Max(1, (int)MathF.Ceiling(d / ZoneLength));
                    for (int k = 1; k <= n; k++)
                    {
                        var q = Vector2.Lerp(a, b, k / (float)n);
                        cur.Add(q); acc += d / n;
                        if (acc >= ZoneLength || (i == pt.P.Length - 1 && k == n))
                        {
                            var mn = new Vector2(cur.Min(v => v.X), cur.Min(v => v.Y)) - new Vector2(r);
                            var mx = new Vector2(cur.Max(v => v.X), cur.Max(v => v.Y)) + new Vector2(r);
                            res.Add((mn, mx, fine));
                            cur = [q]; acc = 0;
                        }
                    }
                }
            }
            return res;
        }

        /// <summary>Straßengelände endet <see cref="Water.RoadKeep"/> vor der Rinne (nicht schmaler als
        /// <see cref="Water.RoadMin"/>); seine Spalten sind zu grob für eine Rinne. Rückgabe: gekürzte Seiten.</summary>
        public int ClampRoadTerrain(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
        {
            int n = 0;
            foreach (var r in roads)
            {
                if (!styles.TryGetValue(r, out var st)) continue;
                for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
                {
                    var s = st[k];
                    if (s.TerrainLeft <= Water.RoadMin && s.TerrainRight <= Water.RoadMin) continue;
                    var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]);
                    var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                    if (Vector2.DistanceSquared(a, b) < 1e-4f) continue;
                    var dir = Vector2.Normalize(b - a);
                    var right = new Vector2(-dir.Y, dir.X);
                    var (el, er) = TerrainClearance.Edges(s);
                    float left = s.TerrainLeft, rgt = s.TerrainRight;
                    foreach (var t in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
                    {
                        var p = Vector2.Lerp(a, b, t);
                        if (rgt > Water.RoadMin) rgt = MathF.Min(rgt, Free(p, right, er, rgt));
                        if (left > Water.RoadMin) left = MathF.Min(left, Free(p, -right, el, left));
                    }
                    left = left < s.TerrainLeft ? MathF.Max(left, Water.RoadMin) : left;
                    rgt = rgt < s.TerrainRight ? MathF.Max(rgt, Water.RoadMin) : rgt;
                    if (left < s.TerrainLeft) n++;
                    if (rgt < s.TerrainRight) n++;
                    if (left < s.TerrainLeft || rgt < s.TerrainRight) st[k] = s with { TerrainLeft = left, TerrainRight = rgt };
                }
            }
            return n;
        }

        float Free(Vector2 p, Vector2 n, float edge, float size)
        {
            for (float s = 0; s <= size; s += 1)
            {
                var q = p + n * (edge + s);
                if (Distance(q) > -(Bank + Water.RoadKeep)) return MathF.Max(0, s - 1);
            }
            return size;
        }

        /// <summary>Wasser-Items entlang der Abschnitte (nach dem Füllgelände), nur wo das Geländeraster reicht.</summary>
        public Result Emit(Map map, TerrainGridEntry grid)
        {
            float gx0 = (float)grid.Origin[0] + 10, gz0 = (float)grid.Origin[1] + 10;
            float gx1 = (float)(grid.Origin[0] + grid.Cell * (grid.Nx - 1)) - 10, gz1 = (float)(grid.Origin[1] + grid.Cell * (grid.Nz - 1)) - 10;
            bool In(Vector2 p) => p.X >= gx0 && p.X <= gx1 && p.Y >= gz0 && p.Y <= gz1;
            int items = 0, parts = 0; float km = 0;
            var lines = new HashSet<Line>();
            var made = new List<(Terrain T, DColor C)>();
            var byKind = new Dictionary<string, float>();
            foreach (var pt in Parts)
            {
                var l = pt.Line;
                // Punkte: Abschnitt, Stücke ≤ ItemLength, nur im Raster
                var pts = new List<(Vector2 P, float L)>();
                for (int i = 0; i + 1 < pt.P.Length; i++)
                {
                    float d = Vector2.Distance(pt.P[i], pt.P[i + 1]);
                    int n = Math.Max(1, (int)MathF.Ceiling(d / ItemLength));
                    for (int k = 0; k < n; k++)
                        pts.Add((Vector2.Lerp(pt.P[i], pt.P[i + 1], k / (float)n), pt.L[i] + (pt.L[i + 1] - pt.L[i]) * k / n));
                }
                pts.Add((pt.P[^1], pt.L[^1]));
                var mat = new Token(l.Style.Material);
                float hw = l.Half + UnderBank;
                Terrain? t = null;
                int before = items;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    if (!In(pts[i].P) || !In(pts[i + 1].P)) { t = null; continue; }
                    var pb = new Vector3(pts[i + 1].P.X, pts[i + 1].L, pts[i + 1].P.Y);
                    if (t is null)
                        t = Terrain.Add(map, new Vector3(pts[i].P.X, pts[i].L, pts[i].P.Y), pb, mat, hw, hw);
                    else
                        t = t.Append(pb, mat, hw, hw);
                    t.Boundary = false;
                    t.IgnoreCutPlanes = true;
                    t.Collision = false;
                    t.ViewDistance = 600;
                    t.StepSize = StepSize.Meters4;
                    foreach (var side in new[] { t.Left, t.Right })
                    {
                        side.DetailVegetation = false;
                        side.Terrain.Noise = TerrainNoise.Percent0;
                    }
                    map.AddSector(Map.GetSectorOfCoordinate(pb));
                    made.Add((t, l.Style.Color));
                    items++;
                    float len = Vector2.Distance(pts[i].P, pts[i + 1].P) / 1000f;
                    km += len;
                    byKind[l.Kind] = byKind.GetValueOrDefault(l.Kind) + len;
                }
                if (items > before) { parts++; lines.Add(l); }
            }
            // Farbe erst nach dem Neuberechnen aller Items (Append ändert die Nachbarn)
            foreach (var (t, c) in made)
            {
                t.Recalculate();
                foreach (var side in new[] { t.Left, t.Right })
                    side.Terrain.QuadData.BrushColors[0] = c;
            }
            return new Result(lines.Count, parts, items, km, byKind, CutKm, RoadKm, UnseenKm);
        }

        /// <summary>Grund bemalen wie <see cref="Water.Index.PaintBeds"/>: Quads der Straßen- und Füllgelände mit der
        /// Mitte in der Rinne bekommen das Material des Grunds, bis 1,5 m daneben keine Detailvegetation.</summary>
        public (int Bed, int NoGrass) PaintBeds(Map map)
        {
            int bed = 0, noGrass = 0;
            foreach (var it in map.MapItems.Values)
            {
                switch (it)
                {
                    case Road r:
                        Paint(r.Left.Terrain, r.Node.Position, ref bed, ref noGrass);
                        Paint(r.Right.Terrain, r.Node.Position, ref bed, ref noGrass);
                        break;
                    case Terrain t:
                        Paint(t.Left.Terrain, t.Node.Position, ref bed, ref noGrass);
                        Paint(t.Right.Terrain, t.Node.Position, ref bed, ref noGrass);
                        break;
                }
            }
            return (bed, noGrass);
        }

        void Paint(RoadTerrain side, Vector3 origin, ref int bed, ref int noGrass)
        {
            var q = side.QuadData;
            if (side.Size <= 0 || q.Offsets.Count == 0 || q.Quads.Count != q.Cols * q.Rows) return;
            bool any = false;
            foreach (var o in q.Offsets)
            {
                var p = origin + o.Data;
                if (cells.ContainsKey((Key(p.X), Key(p.Z)))) { any = true; break; }
            }
            if (!any) return;
            var at = new Dictionary<(int, int), Vector3>(q.Offsets.Count);
            foreach (var o in q.Offsets) at[(o.X, o.Y)] = origin + o.Data;
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                {
                    if (!at.TryGetValue((i, j), out var p00) || !at.TryGetValue((i + 1, j), out var p10) ||
                        !at.TryGetValue((i, j + 1), out var p01) || !at.TryGetValue((i + 1, j + 1), out var p11)) continue;
                    var c = (p00 + p10 + p01 + p11) / 4;
                    Part? best = null; float bd = float.NegativeInfinity;
                    foreach (var (pt, d, _) in Near(c.X, c.Z))
                        if (pt.Line.Half - d > bd) { bd = pt.Line.Half - d; best = pt; }
                    if (best is null || bd < -1.5f) continue;
                    int k = i * q.Rows + j;
                    var quad = q.Quads[k];
                    if (!quad.NoDetailVegetation) { quad.NoDetailVegetation = true; noGrass++; }
                    if (bd > 0 && quad.MainMaterial == 0)
                    {
                        var tok = new Token(best.Line.Style.Bed);
                        int idx = q.BrushMaterials.FindIndex(m => m.Name == tok);
                        if (idx < 0 && q.BrushMaterials.Count < 16) { q.BrushMaterials.Add(new Material(tok)); idx = q.BrushMaterials.Count - 1; }
                        if (idx > 0) { quad.MainMaterial = (Nibble)idx; bed++; }
                    }
                    q.Quads[k] = quad;
                }
        }
    }
}
