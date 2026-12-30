// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen dicht hinter einer Kreuzung und zwischen zwei Kreuzungen ohne enge S-Bögen. Ein Prefab gibt Lage und Richtung seiner Arme vor;
/// liegt die Straße ein paar Meter daneben oder kommt sie schräg an, holte sie das auf wenigen Metern auf, zwischen zwei Prefabs gleich
/// zweimal (gemessen: 64 Verbindungen mit einem Radius unter 16 m). Hier gibt die Linie wie ein biegsames Band nach: Anfang und Ende behalten
/// Lage und Richtung, dazwischen wird die Summe aus Krümmung und Abstand zur bisherigen Linie am kleinsten – so steif wie nötig, damit der
/// engste Bogen den Zielradius erreicht, und höchstens so weit daneben, wie der Straßentyp erlaubt. Kurven aus OSM, die den Zielradius haben,
/// bleiben unberührt; Brücken und Tunnel liegen fest. Aus: OSM2ETS_NO_RELAX=1.
/// </summary>
internal static class Relax
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_RELAX") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_RELAXDBG") == "1";
    /// <summary>So weit (m) hinter einem Prefab wird die Straße betrachtet; liegt vorher das nächste Prefab, bis dorthin.</summary>
    public const float Reach = 70f;
    /// <summary>Abstand (m) der neuen Straßenpunkte; gerechnet wird mit dem halben.</summary>
    public const float Piece = 4f;
    /// <summary>So weit (m) hinter dem Prefab zählen seine anderen Arme nicht als Hindernis.</summary>
    public const float Fork = 20f;
    /// <summary>Unter diesem Abstand (m) zweier Prefabs zählt auch ein einfacher Bogen zwischen ihnen.</summary>
    public const float ShortLink = 30f;
    /// <summary>Um diesen Faktor müssen die engen Bögen mindestens weiter werden (<see cref="Tightness"/>).</summary>
    public const float Gain = 1.25f;
    /// <summary>Ein Haken: engerer Bogen (m) als so; um diesen Faktor weiter darf die Straße dafür neben ihrer Linie liegen.</summary>
    public const float Hook = 2f, HookShift = 1.5f;
    /// <summary>Steifigkeiten: Länge (m), auf der das Band einem Versatz folgt.</summary>
    static readonly float[] Stiff = [3, 4, 5, 6.5f, 8, 10, 13, 17, 22, 30, 45];

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);

    /// <summary>Zielradius (m) und größter Versatz (m) je Straße; null = liegen lassen.</summary>
    public static (float Radius, float Shift)? Goal(RunEntry x)
    {
        if (Overlaps.IsFoot(x) || x.Service is "sidewalk" or "driveway" || Junctions.IsDirtTrack(x)) return null;
        return x.Highway switch
        {
            "motorway" or "trunk" => null,
            "motorway_link" or "trunk_link" or "primary" or "secondary" or "primary_link" or "secondary_link" => (30, 5),
            "tertiary" or "tertiary_link" => (25, 4),
            "unclassified" or "residential" => (16, 4),
            _ => (12, 4),
        };
    }

    sealed record Link(RoadEntry R, bool Forward, float From, float To);

    /// <summary>Kleinster Radius eines Linienzugs, mit den Richtungen an beiden Enden.</summary>
    public static float Radius(IReadOnlyList<Vector2> l, Vector2? d0, Vector2? d1)
    {
        float worst = 0; foreach (var (k, _) in Bends(l, d0, d1)) worst = MathF.Max(worst, k);
        return worst < 1e-5f ? 1e5f : 1 / worst;
    }

    /// <summary>Enge eines Linienzugs: Krümmung über der des Zielradius, im Quadrat über die Länge summiert. Zwei enge Stellen zählen beide – nach dem
    /// engsten Bogen allein bliebe die zweite, wie sie ist, wenn sich an der ersten nichts ändern lässt.</summary>
    public static float Tightness(IReadOnlyList<Vector2> l, Vector2? d0, Vector2? d1, float goal)
    {
        float sum = 0; foreach (var (k, s) in Bends(l, d0, d1)) { float o = k - 1 / goal; if (o > 0) sum += o * o * s; }
        return sum;
    }

    /// <summary>Krümmung (1/m) an jedem Punkt und die Länge, für die sie steht.</summary>
    static IEnumerable<(float K, float S)> Bends(IReadOnlyList<Vector2> l, Vector2? d0, Vector2? d1)
    {
        for (int i = 0; i < l.Count; i++)
        {
            Vector2 a, b; float s;
            if (i == 0) { if (d0 is not { } d) continue; a = d; b = l[1] - l[0]; s = b.Length() / 2; }
            else if (i == l.Count - 1) { if (d1 is not { } d) continue; a = l[i] - l[i - 1]; b = d; s = a.Length() / 2; }
            else { a = l[i] - l[i - 1]; b = l[i + 1] - l[i]; s = (a.Length() + b.Length()) / 2; }
            if (s < 0.05f || a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) continue;
            yield return (MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) / s, s);
        }
    }

    /// <summary>Die Fahrbahn, wie sie im Spiel durch diese Punkte läuft: Knotenrichtung parallel zur Sehne der Nachbarn, dazwischen Hermite-Bögen,
    /// alle rund 1,5 m abgetastet.</summary>
    public static List<Vector2> Curve(IReadOnlyList<Vector2> l, Vector2? d0, Vector2? d1)
    {
        var r = new List<Vector2> { l[0] };
        Vector2 T(int i) => Vector2.Normalize(i == 0 ? d0 ?? l[1] - l[0] : i == l.Count - 1 ? d1 ?? l[^1] - l[^2] : l[i + 1] - l[i - 1]);
        for (int i = 0; i + 1 < l.Count; i++)
        {
            float len = Vector2.Distance(l[i], l[i + 1]); if (len < 0.05f) continue;
            Vector2 a = T(i) * len, b = T(i + 1) * len; int m = Math.Max(1, (int)MathF.Round(len / 1.5f));
            for (int j = 1; j <= m; j++)
            {
                float t = j / (float)m, u = t * t, w = u * t;
                r.Add((2 * w - 3 * u + 1) * l[i] + (w - 2 * u + t) * a + (3 * u - 2 * w) * l[i + 1] + (w - u) * b);
            }
        }
        return r;
    }

    /// <summary>Band durch die Punkte <paramref name="o"/> (gleiche Abstände <paramref name="h"/>): Enden fest in ihrer Richtung, dazwischen
    /// kleinste Summe aus zweiten Differenzen und (h/<paramref name="stiff"/>)⁴ × Abstand².</summary>
    public static Vector2[] Band(IReadOnlyList<Vector2> o, Vector2 d0, Vector2 d1, float h, float stiff) => Band(o, d0, d1, h, [.. Enumerable.Repeat(stiff, o.Count)]);

    /// <summary>Ebenso mit einer Steifigkeit je Punkt.</summary>
    static Vector2[] Band(IReadOnlyList<Vector2> o, Vector2 d0, Vector2 d1, float h, float[] stiff)
    {
        int n = o.Count; var x = o.ToArray();
        x[1] = o[0] + d0 * h; x[^2] = o[^1] - d1 * h;
        int m = n - 4; if (m <= 0) return x;
        var A = new double[m, 5]; var B = new double[m, 2];          // Spalte 2 = Diagonale
        for (int i = 0; i < m; i++) { double mu = Math.Pow(h / stiff[i + 2], 4); A[i, 2] = mu; B[i, 0] = mu * o[i + 2].X; B[i, 1] = mu * o[i + 2].Y; }
        // je Innenpunkt k: (x[k-1] - 2 x[k] + x[k+1])²
        for (int k = 1; k < n - 1; k++)
        {
            var id = new[] { k - 1, k, k + 1 }; var w = new[] { 1.0, -2.0, 1.0 };
            for (int a = 0; a < 3; a++)
            {
                int i = id[a] - 2; if (i < 0 || i >= m) continue;
                for (int b = 0; b < 3; b++)
                {
                    int j = id[b] - 2;
                    if (j >= 0 && j < m) A[i, j - i + 2] += w[a] * w[b];
                    else { var f = x[id[b]]; B[i, 0] -= w[a] * w[b] * f.X; B[i, 1] -= w[a] * w[b] * f.Y; }
                }
            }
        }
        for (int i = 0; i < m; i++)
            for (int r = 1; r <= 2 && i + r < m; r++)
            {
                double f = A[i + r, 2 - r] / A[i, 2]; if (f == 0) continue;
                for (int c = 0; c <= 2; c++) if (2 - r + c <= 4) A[i + r, 2 - r + c] -= f * A[i, 2 + c];
                B[i + r, 0] -= f * B[i, 0]; B[i + r, 1] -= f * B[i, 1];
            }
        for (int i = m - 1; i >= 0; i--)
            for (int q = 0; q < 2; q++)
            {
                double v = B[i, q];
                for (int c = 1; c <= 2 && i + c < m; c++) v -= A[i, 2 + c] * B[i + c, q];
                B[i, q] = v / A[i, 2];
            }
        for (int i = 0; i < m; i++) x[i + 2] = new((float)B[i, 0], (float)B[i, 1]);
        return x;
    }

    /// <summary>Stärkste Krümmung (1/m) des besten Bogens von <paramref name="a"/> (Richtung <paramref name="da"/>) nach <paramref name="b"/>
    /// (Ankunft in Richtung <paramref name="db"/>); kubisch mit verschieden langen Griffen.</summary>
    public static float Tightest(Vector2 a, Vector2 da, Vector2 b, Vector2 db)
    {
        float len = Vector2.Distance(a, b), best = float.MaxValue; if (len < 0.3f) return 10;
        const int N = 14;
        for (float g = 0.25f; g <= 0.71f; g += 0.15f)
            for (float h = 0.25f; h <= 0.71f; h += 0.15f)
            {
                Vector2 c1 = a + da * (len * g), c2 = b - db * (len * h); float worst = 0;
                for (int i = 0; i <= N && worst < best; i++)
                {
                    float t = i / (float)N, u = 1 - t;
                    var v = 3 * u * u * (c1 - a) + 6 * u * t * (c2 - c1) + 3 * t * t * (b - c2); var w = 6 * u * (c2 - 2 * c1 + a) + 6 * t * (b - 2 * c2 + c1);
                    float s = v.LengthSquared(); if (s > 1e-6f) worst = MathF.Max(worst, MathF.Abs(v.X * w.Y - v.Y * w.X) / (s * MathF.Sqrt(s)));
                }
                best = MathF.Min(best, worst);
            }
        return best;
    }

    /// <summary>Lücke (m) zwischen einer Straße am Punkt <paramref name="p"/> (Richtung <paramref name="u"/>) und dem Stück a–b einer anderen, jeweils
    /// ab dem Modellrand, der der anderen zugewandt ist.</summary>
    public static float Gap(Vector2 p, Vector2 u, (float Left, float Right) e, Vector2 a, Vector2 b, (float Left, float Right) oe)
    {
        var d = b - a; float l = d.LengthSquared(); var q = l < 1e-6f ? a : a + d * Math.Clamp(Vector2.Dot(p - a, d) / l, 0, 1); var v = q - p;
        return v.Length() - (u.X * v.Y - u.Y * v.X > 0 ? e.Right : e.Left) - (d.X * -v.Y + d.Y * v.X > 0 ? oe.Right : oe.Left);
    }

    /// <summary>Kubische Bögen zwischen zwei Prefabs mit verschieden langen Griffen, je <paramref name="n"/> + 1 Punkte in gleichen Abständen.</summary>
    static IEnumerable<Vector2[]> Arcs(Vector2 a, Vector2 da, Vector2 b, Vector2 db, int n)
    {
        float len = Vector2.Distance(a, b);
        for (float g = 0.2f; g <= 0.71f; g += 0.1f)
            for (float h = 0.2f; h <= 0.71f; h += 0.1f)
            {
                Vector2 c1 = a + da * (len * g), c2 = b - db * (len * h);
                var fine = Enumerable.Range(0, 61).Select(i => { float t = i / 60f, u = 1 - t; return u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * b; }).ToArray();
                var s = new float[61]; for (int i = 1; i <= 60; i++) s[i] = s[i - 1] + Vector2.Distance(fine[i - 1], fine[i]);
                var x = new Vector2[n + 1]; int k = 1;
                for (int i = 0; i <= n; i++) { float w = s[60] * i / n; while (k < 60 && s[k] < w) k++; x[i] = Vector2.Lerp(fine[k - 1], fine[k], Math.Clamp((w - s[k - 1]) / MathF.Max(s[k] - s[k - 1], 1e-5f), 0, 1)); }
                yield return x;
            }
    }

    /// <summary>Der Linienzug mit Kreisbögen vom Radius <paramref name="r"/> an seinen Ecken, wo die Strecken daneben kürzer sind, enger; <paramref name="n"/> + 1
    /// Punkte in gleichen Abständen. An einer Ecke zwischen Geraden liegt ein Kreisbogen näher an ihr als ein Band mit demselben engsten Radius.</summary>
    /// <param name="shift">So weit (m) darf ein Bogen seine Ecke abschneiden.</param>
    static Vector2[] Fillet(IReadOnlyList<Vector2> line, float r, float shift, int n)
    {
        // abgeschrägte Ecke (kurzes Stück zwischen zwei Biegungen nach derselben Seite): eine Ecke
        var l = line.ToList();
        for (int i = 1; i + 2 < l.Count; i++)
        {
            Vector2 a = l[i] - l[i - 1], b = l[i + 1] - l[i], c = l[i + 2] - l[i + 1]; float ab = a.X * b.Y - a.Y * b.X, bc = b.X * c.Y - b.Y * c.X, ac = a.X * c.Y - a.Y * c.X;
            if (b.Length() > 9 || ab * bc <= 0 || ab * ac <= 0 || MathF.Abs(ac) < 0.17f * a.Length() * c.Length()) continue;
            float u = (b.X * c.Y - b.Y * c.X) / ac; var q = l[i] + a * u; if (u < 0 || Vector2.Distance(q, l[i]) > 9 || Vector2.Distance(q, l[i + 1]) > 9) continue;
            l[i] = q; l.RemoveAt(i + 1); i--;
        }
        int m = l.Count; var t = new float[m]; var half = new float[m];
        for (int i = 1; i < m - 1; i++)
        {
            Vector2 a = l[i] - l[i - 1], b = l[i + 1] - l[i]; if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) continue;
            half[i] = MathF.Min(MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) / 2, 1.4f); t[i] = MathF.Min(r, shift / MathF.Max(1 / MathF.Cos(half[i]) - 1, 1e-4f)) * MathF.Tan(half[i]);
        }
        var cut = (float[])t.Clone();
        for (int i = 0; i + 1 < m; i++)
        {
            float len = Vector2.Distance(l[i], l[i + 1]), sum = t[i] + t[i + 1]; if (sum <= len) continue;
            cut[i] = MathF.Min(cut[i], t[i] * len / sum); cut[i + 1] = MathF.Min(cut[i + 1], t[i + 1] * len / sum);
        }
        var fine = new List<Vector2> { l[0] };
        for (int i = 1; i < m - 1; i++)
        {
            if (cut[i] < 0.05f || half[i] < 0.01f) { fine.Add(l[i]); continue; }
            Vector2 p = l[i] + Vector2.Normalize(l[i - 1] - l[i]) * cut[i], q = l[i] + Vector2.Normalize(l[i + 1] - l[i]) * cut[i], mid = Vector2.Normalize(p + q - 2 * l[i]);
            float rad = cut[i] / MathF.Tan(half[i]); var c = l[i] + mid * MathF.Sqrt(rad * rad + cut[i] * cut[i]); int k = Math.Max(2, (int)MathF.Ceiling(half[i] * 2 * rad / 0.8f));
            float w0 = MathF.Atan2(p.Y - c.Y, p.X - c.X), dw = MathF.Atan2(q.Y - c.Y, q.X - c.X) - w0; if (dw > MathF.PI) dw -= 2 * MathF.PI; if (dw < -MathF.PI) dw += 2 * MathF.PI;
            for (int j = 0; j <= k; j++) fine.Add(c + new Vector2(MathF.Cos(w0 + dw * j / k), MathF.Sin(w0 + dw * j / k)) * rad);
        }
        fine.Add(l[^1]);
        var s = new float[fine.Count]; for (int i = 1; i < s.Length; i++) s[i] = s[i - 1] + Vector2.Distance(fine[i - 1], fine[i]);
        var x = new Vector2[n + 1]; int g = 1;
        for (int i = 0; i <= n; i++) { float w = s[^1] * i / n; while (g < s.Length - 1 && s[g] < w) g++; x[i] = Vector2.Lerp(fine[g - 1], fine[g], Math.Clamp((w - s[g - 1]) / MathF.Max(s[g] - s[g - 1], 1e-5f), 0, 1)); }
        return x;
    }

    /// <summary>Bänder, die nur um die engen Stellen herum steifer werden, jede, bis sie weit genug ist oder so weit neben der alten Linie liegt, wie sie darf:
    /// Zwei Ecken hintereinander zögen einander sonst weit von der Linie, und an der ersten wäre für beide Schluss.</summary>
    /// <param name="off">Abstand (m) eines Punkts zur alten Linie.</param>
    static IEnumerable<Vector2[]> Local(Vector2[] o, Vector2 d0, Vector2 d1, float h, float goal, Func<Vector2, float> off, float limit)
    {
        int n = o.Length; var w = Enumerable.Repeat(Stiff[0], n).ToArray(); var before = w; var stay = new bool[n];
        for (int round = 0; round < 40; round++)
        {
            var x = Band(o, d0, d1, h, w); var far = x.Select(q => off(q) > limit).ToArray();
            if (far.Any(q => q))
            {
                // dort zurück auf den Stand davor und dabei bleiben
                w = (float[])w.Clone();
                for (int i = 0; i < n; i++) if (Enumerable.Range(0, n).Any(j => far[j] && MathF.Abs(i - j) * h < 2 * w[j] + 4)) { w[i] = before[i]; stay[i] = true; }
                x = Band(o, d0, d1, h, w); if (x.Any(q => off(q) > limit)) yield break;
            }
            yield return x;
            var tight = new bool[n];
            for (int i = 0; i < n; i += 2)
            {
                Vector2 a = i == 0 ? d0 : x[i] - x[i - 2], b = i == n - 1 ? d1 : x[Math.Min(i + 2, n - 1)] - x[i]; if (stay[i] || a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) continue;
                tight[i] = MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) / (i == 0 || i == n - 1 ? h : 2 * h) > 1 / (goal * 1.05f);
            }
            if (!tight.Any(q => q)) yield break;
            // im Umkreis der doppelten Steifigkeit, nach außen schwächer
            var next = (float[])w.Clone();
            for (int i = 0; i < n; i++)
            {
                if (stay[i]) continue;
                float most = 0; for (int j = 0; j < n; j++) if (tight[j]) most = MathF.Max(most, 1 - MathF.Abs(i - j) * h / (2 * w[j] + 4));
                next[i] = MathF.Min(w[i] * (1 + 0.25f * most), 45);
            }
            before = w; w = next;
        }
    }

    static float Dist(Vector2 p, Vector2 a, Vector2 b) { var d = b - a; float l = d.LengthSquared(); return Vector2.Distance(p, l < 1e-6f ? a : a + d * Math.Clamp(Vector2.Dot(p - a, d) / l, 0, 1)); }

    /// <param name="nodes">Prefab-Knoten mit Richtung aus dem Prefab heraus und der Nummer ihres Prefabs.</param>
    /// <param name="edges">Linker und rechter Modellrand neben der Straßenlinie (m).</param>
    public static int Apply(IReadOnlyList<RoadEntry> roads, IReadOnlyList<(Vector2 P, Vector2 Out, int Prefab)> nodes, Func<RunEntry, (float Left, float Right)> edges, List<string>? log = null)
    {
        if (!Enabled) return 0;
        var at = nodes.ToLookup(n => ((int)MathF.Floor(n.P.X / 4), (int)MathF.Floor(n.P.Y / 4)));
        (Vector2 P, Vector2 Out, int Prefab)? NodeAt(Vector2 p)
        {
            var (x, y) = ((int)MathF.Floor(p.X / 4), (int)MathF.Floor(p.Y / 4));
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++)
                foreach (var n in at[(x + dx, y + dy)]) if (Vector2.Distance(n.P, p) < 0.1f) return n;
            return null;
        }
        Vector2? OutAt(Vector2 p) => NodeAt(p)?.Out;
        // Straßen je Prefab: die anderen Arme derselben Kreuzung laufen auf den ersten Metern zwangsläufig nebeneinander her
        var arms = new Dictionary<int, HashSet<RoadEntry>>();
        foreach (var r in roads.Where(r => r.Points.Count >= 2))
            foreach (bool st in new[] { true, false })
                if ((st ? r.Start : r.End)?.Kind == "prefab" && NodeAt(P(r.Points[st ? 0 : ^1])) is { } n) (arms.TryGetValue(n.Prefab, out var l) ? l : arms[n.Prefab] = []).Add(r);
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads.Where(r => r.Points.Count >= 2))
            foreach (bool st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id }) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        // Mittellinien aller Straßen für die Abstandsprüfung (Fußwege weichen selbst aus)
        const float Cell = 32f;
        var grid = new Dictionary<(int, int), List<(RoadEntry R, Vector2 A, Vector2 B, (float Left, float Right) E)>>();
        foreach (var r in roads)
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                if (r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) is not { } run || Overlaps.IsFoot(run)) continue;
                Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]);
                for (int x = (int)MathF.Floor((MathF.Min(a.X, b.X) - 20) / Cell); x <= (int)MathF.Floor((MathF.Max(a.X, b.X) + 20) / Cell); x++)
                    for (int y = (int)MathF.Floor((MathF.Min(a.Y, b.Y) - 20) / Cell); y <= (int)MathF.Floor((MathF.Max(a.Y, b.Y) + 20) / Cell); y++)
                        (grid.TryGetValue((x, y), out var l) ? l : grid[(x, y)] = []).Add((r, a, b, edges(run)));
            }
        // freier Platz neben der Straße am Punkt p (Fahrtrichtung u): Abstand der Linien weniger die Modellränder, die einander zugewandt sind
        float Room(HashSet<RoadEntry> own, HashSet<RoadEntry>? sisters, Vector2 p, Vector2 u, (float Left, float Right) e)
        {
            float best = 20;
            if (grid.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l))
                foreach (var (o, a, b, oe) in l)
                    if (!own.Contains(o) && sisters?.Contains(o) != true) best = MathF.Min(best, Gap(p, u, e, a, b, oe));
            return best;
        }

        int changed = 0; HashSet<(RoadEntry, bool)> done = [], tried = [];
        foreach (var r0 in roads)
            foreach (bool start in new[] { true, false })
            {
                if (r0.Closed || r0.Points.Count < 2 || (start ? r0.Start : r0.End)?.Kind != "prefab" || done.Contains((r0, start))) continue;
                if (Goal(start ? r0.Runs[0] : r0.Runs[^1]) is not { } goal || MapWriter.IsRail(r0)) continue;
                var p0 = P(r0.Points[start ? 0 : ^1]);
                if (OutAt(p0) is not { } d0) continue;
                // Kette bis zum nächsten Prefab, höchstens 2 × Reach: über Knoten, an denen nur zwei Straßen hängen
                var chain = new List<Link>(); float len = 0; var (r, st) = (r0, start); bool prefab = false;
                while (true)
                {
                    float l = (float)Interchanges.ArcLengthOf(r);
                    chain.Add(new(r, st, len, len + l)); len += l;
                    var far = st ? r.End : r.Start;
                    if (far?.Kind == "prefab") { prefab = OutAt(P(r.Points[st ? ^1 : 0])) is not null; break; }
                    if (len >= Reach || far is not { Kind: "node", OsmNode: long id } || ends[id] is not { Count: 2 } two) break;
                    var next = two[0].R == r && two[0].AtStart != st ? two[1] : two[0];
                    if (next.R == r || next.R.Closed || chain.Any(c => c.R == next.R) || Goal(next.AtStart ? next.R.Runs[0] : next.R.Runs[^1]) is null || MapWriter.IsRail(next.R)) break;
                    (r, st) = next;
                }
                if (prefab && len > 2 * Reach) prefab = false;
                // Punkte und Abschnitte der Kette
                var pts = new List<double[]>(); var seg = new List<RunEntry>(); var arc = new List<float>();
                foreach (var c in chain)
                {
                    int n = c.R.Points.Count;
                    for (int i = 0; i < n; i++)
                    {
                        var q = c.R.Points[c.Forward ? i : n - 1 - i];
                        if (i == 0 && pts.Count > 0) continue;
                        if (pts.Count > 0) { int s = c.Forward ? i - 1 : n - 1 - i; seg.Add(c.R.Runs.FirstOrDefault(x => x.From <= s && s < x.To) ?? c.R.Runs[^1]); arc.Add(arc[^1] + Vector2.Distance(P(pts[^1]), P(q))); }
                        else arc.Add(0);
                        pts.Add(q);
                    }
                }
                // ein Stück zwischen zwei Prefabs im Ganzen; geht das nicht (am anderen Ende ein Haus im Weg), jede Hälfte für sich
                bool whole = prefab; for (int half = tried.Contains((r0, start)) ? 1 : 0; half < (whole ? 2 : 1); half++)
                {
                    prefab = whole && half == 0; float stop = prefab ? arc[^1] : MathF.Min(half == 0 ? arc[^1] : arc[^1] / 2, Reach);
                    for (int i = 0; i < seg.Count; i++) if (seg[i].Bridge || seg[i].Tunnel) { if (arc[i] < stop) { stop = arc[i]; prefab = false; } break; }
                    if (stop < 8) continue;
                    int Seg(float s) { int i = 0; while (i + 2 < arc.Count && arc[i + 1] < s) i++; return i; }
                    Vector2 At(float s) { int i = Seg(s); float d = arc[i + 1] - arc[i]; return Vector2.Lerp(P(pts[i]), P(pts[i + 1]), d < 1e-4f ? 0 : Math.Clamp((s - arc[i]) / d, 0, 1)); }
                    double Y(float s) { int i = Seg(s); float d = arc[i + 1] - arc[i]; return pts[i][1] + (pts[i + 1][1] - pts[i][1]) * (d < 1e-4f ? 0 : Math.Clamp((s - arc[i]) / d, 0, 1)); }
                    var end = At(stop);
                    Vector2 d1 = prefab && OutAt(end) is { } o1 ? -o1 : At(MathF.Min(arc[^1], stop + 2)) - At(MathF.Max(0, stop - 2));
                    if (d1.LengthSquared() < 1e-6f) continue;
                    d1 = Vector2.Normalize(d1); d0 = Vector2.Normalize(d0);
                    if (prefab) tried.Add((chain[^1].R, !chain[^1].Forward));
                    // jetziger Verlauf: Punkte im Fenster
                    var old = new List<Vector2> { p0 };
                    for (int i = 1; i < pts.Count && arc[i] < stop - 0.3f; i++) if (arc[i] - 0.3f > 0) old.Add(P(pts[i]));
                    old.Add(end);
                    float now = Radius(Curve(old, d0, d1), d0, d1);
                    if (now >= goal.Radius) break;
                    // ein Haken, den kein Lkw fährt: dafür darf die Straße weiter neben ihrer Linie liegen
                    // und bis an eine Hauswand reichen (Gebäude machen der Fahrbahn danach Platz)
                    float most = goal.Shift * (now < Hook ? HookShift : 1), wall = now < Hook ? 0.5f : 3;
                    int cnt = Math.Max(3, (int)MathF.Round(stop / Piece)) * 2; float h = stop / cnt;
                    var o = Enumerable.Range(0, cnt + 1).Select(i => At(i * h)).ToArray();
                    var own = chain.Select(c => c.R).ToHashSet();
                    // Modellränder in Richtung der Kette (eine Straße kann darin rückwärts laufen)
                    (float Left, float Right) Edges(int i)
                    {
                        float s = Math.Clamp(i * h, 0.1f, stop - 0.1f); var (l, rr) = edges(seg[Seg(s)]);
                        return chain.First(c => s <= c.To || c == chain[^1]).Forward ? (l, rr) : (rr, l);
                    }
                    float RoomAt(Vector2[] x, int i) => Room(own, Sisters(i), x[i], Vector2.Normalize(x[Math.Min(i + 1, cnt)] - x[Math.Max(i - 1, 0)]), Edges(i));
                    HashSet<RoadEntry>? s0 = arms.GetValueOrDefault(NodeAt(p0)!.Value.Prefab), s1 = prefab && NodeAt(end) is { } ne ? arms.GetValueOrDefault(ne.Prefab) : null;
                    HashSet<RoadEntry>? Sisters(int i) => i * h < Fork ? s0 : prefab && stop - i * h < Fork ? s1 : null;
                    var roomWas = o.Select((_, i) => RoomAt(o, i)).ToArray();
                    int hitWas = Driveways.HousesHit([.. o.Select(q => new double[] { q.X, 0, q.Y })], true, 1e4f, wall);
                    (float R, float Off, Vector2[] X, float Cost)? best = null; string why = ""; float was = Tightness(Curve(old, d0, d1), d0, d1, goal.Radius);
                    float OffOf(Vector2 v) { float q = float.MaxValue; for (int k = 1; k < old.Count; k++) q = MathF.Min(q, Dist(v, old[k - 1], old[k])); return q; }
                    // kurzes Stück zwischen zwei Prefabs: auch ein einfacher Bogen (die alte Linie kann über das Ziel hinausschießen und zurückkommen)
                    var tries = Stiff.Select(s => (Stiff: s, X: Band(o, d0, d1, h, s)));
                    tries = tries.Concat(Local(o, d0, d1, h, goal.Radius, OffOf, most).Select(x => (-1f, x)));
                    tries = tries.Concat(new[] { 1.15f, 1, 0.85f, 0.7f, 0.5f }.Select(f => Fillet(old, goal.Radius * f, most * 0.95f, cnt)).SelectMany(x => new[] { (-2f, x), (-2f, Band(x, d0, d1, h, 2)), (-2f, Band(x, d0, d1, h, 3)), (-2f, Band(x, d0, d1, h, 5)) }));
                    if (prefab && Vector2.Distance(p0, end) < ShortLink) tries = tries.Concat(Arcs(p0, d0, end, d1, cnt).Select(x => (0f, x)));
                    foreach (var (stiff, x) in tries)
                    {
                        var c = Curve([.. x.Where((_, i) => i % 2 == 0)], d0, d1); float rad = Radius(c, d0, d1), cost = Tightness(c, d0, d1, goal.Radius);
                        // enger als vorher wird nichts; von zwei fast gleich weiten Verläufen der, der näher an der Linie liegt
                        if (rad < now * 0.98f || best is { } b && cost > 0.9f * b.Cost - 1e-6f) continue;
                        float off = x.Max(OffOf);
                        if (off > most) { why += $" {stiff:0.#}:R{rad:0.#}/{off:0.#}m"; continue; }
                        if (Enumerable.Range(0, x.Length).Any(i => i * h > 4 && (!prefab || stop - i * h > 4) && RoomAt(x, i) is var q && q < 0.5f && q < roomWas[i] - 0.2f)) { why += $" {stiff:0.#}:R{rad:0.#}/Straße"; continue; }
                        if (Driveways.HousesHit([.. x.Select(q => new double[] { q.X, 0, q.Y })], true, 1e4f, wall) > hitWas) { why += $" {stiff:0.#}:R{rad:0.#}/Haus"; continue; }
                        best = (rad, off, x, cost);
                    }
                    if (Debug) Console.Error.WriteLine(FormattableString.Invariant($"RELAX {string.Join("+", chain.Select(c => c.R.Id))} ({p0.X:0},{p0.Y:0}) {stop:0} m{(prefab ? " Prefab" : "")}: R {now:0.0} → {best?.R ?? 0:0.0}, {best?.Off ?? 0:0.0} m daneben, Enge {was:0.0000} → {best?.Cost ?? was:0.0000}{why}"));
                    if (best is not { } z || z.Cost > was / (Gain * Gain)) continue;
                    Vector2 New(float s) { float u = Math.Clamp(s / h, 0, cnt); int i = Math.Min((int)u, cnt - 1); return Vector2.Lerp(z.X[i], z.X[i + 1], u - i); }
                    foreach (var c in chain.Where(c => c.From < stop - 0.01f))
                    {
                        float to = MathF.Min(c.To, stop);
                        // Grenzen der Abschnitte bleiben, dazwischen Stücke von rund Piece m
                        var cuts = new List<float> { c.From };
                        for (int i = 0; i + 1 < seg.Count; i++) if (!ReferenceEquals(seg[i], seg[i + 1]) && arc[i + 1] > c.From + 1 && arc[i + 1] < to - 1 && arc[i + 1] > cuts[^1] + 1) cuts.Add(arc[i + 1]);
                        cuts.Add(to);
                        var np = new List<double[]>(); var nr = new List<RunEntry>();
                        for (int k = 1; k < cuts.Count; k++)
                        {
                            int m = Math.Max(1, (int)MathF.Round((cuts[k] - cuts[k - 1]) / Piece));
                            for (int j = 0; j < m; j++)
                            {
                                float s = cuts[k - 1] + (cuts[k] - cuts[k - 1]) * j / m; var q = New(s);
                                np.Add([q.X, Y(s), q.Y]); nr.Add(seg[Seg(s + (cuts[k] - cuts[k - 1]) / m / 2)]);
                            }
                        }
                        var last = New(to); np.Add([last.X, Y(to), last.Y]);
                        for (int i = 0; i < arc.Count; i++)
                            if (arc[i] > to + 0.05f && arc[i] <= c.To + 0.05f) { nr.Add(seg[i - 1]); np.Add(pts[i]); }
                        // Enden an Prefabs und Knoten genau wie vorher in der Höhe
                        if (!c.Forward) { np.Reverse(); nr.Reverse(); }
                        var runs = new List<RunEntry>(); RunEntry? src = null;
                        for (int j = 0; j < nr.Count; j++)
                        {
                            if (ReferenceEquals(nr[j], src)) runs[^1] = runs[^1].Span(runs[^1].From, j + 1);
                            else runs.Add(nr[j].Span(j, j + 1));
                            src = nr[j];
                        }
                        c.R.Points = np; c.R.Runs = runs; c.R.LengthM = Interchanges.ArcLengthOf(c.R);
                    }
                    log?.Add(FormattableString.Invariant($"{r0.Id} ({p0.X:0},{p0.Y:0}) {now:0} → {MathF.Min(z.R, 999):0} m"));
                    changed++;
                    if (prefab) done.Add((chain[^1].R, !chain[^1].Forward));
                    break;
                }
            }
        return changed;
    }
}
