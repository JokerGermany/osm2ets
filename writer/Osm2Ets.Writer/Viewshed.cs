// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Sichtbarkeit des Geländes vom befahrbaren Netz: Augen 2,5 m über der Fahrbahn (alle <see cref="EyeStep"/> m,
/// ohne Sichtstücke), je Auge Strahlen bis <see cref="Range"/> m (Sichtweite des Füllgeländes plus Rand) über ein
/// Raster mit <see cref="Cell"/> m; eine Zelle ist sichtbar, wenn ihr Gelände (+ <see cref="Above"/>) nicht unter
/// dem bisher steilsten Blickwinkel des Strahls liegt. Nur das Gelände verdeckt (Wald und Gebäude nicht – unter
/// Bäumen sieht man den Boden). Sichtbare Zellen werden um <see cref="Margin"/> m erweitert (Kämme, Nähte);
/// der Rest – hinter Bergen oder weiter als die Sichtweite von jeder Straße – bekommt kein Füllgelände.
/// Aus: OSM2ETS_FILL_ALL=1.
/// </summary>
public static class Viewshed
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_FILL_ALL") != "1";
    public const float Cell = 20f, EyeHeight = 2.5f, EyeStep = 20f, Range = 1200f, Above = 0.5f, Margin = 60f;

    public sealed class Result
    {
        public required float X0, Z0;
        public required int W, H;
        public required bool[] Seen;
        public bool Hidden(float x, float z)
        {
            int i = (int)MathF.Floor((x - X0) / Cell), j = (int)MathF.Floor((z - Z0) / Cell);
            if (i < 0 || j < 0 || i >= W || j >= H) return false;
            return !Seen[j * W + i];
        }
        public double HiddenShare => Seen.Count(s => !s) / (double)Seen.Length;
    }

    public static Result Build(TerrainGridEntry grid, Func<float, float, float> height, List<RoadEntry> roads,
                               Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        float x0 = (float)grid.Origin[0], z0 = (float)grid.Origin[1];
        int w = (int)MathF.Ceiling((float)(grid.Cell * (grid.Nx - 1)) / Cell), h = (int)MathF.Ceiling((float)(grid.Cell * (grid.Nz - 1)) / Cell);
        var hgt = new float[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float v = height(x0 + (i + 0.5f) * Cell, z0 + (j + 0.5f) * Cell);
                hgt[j * w + i] = float.IsNaN(v) ? float.NegativeInfinity : v;
            }
        var eyes = new List<Vector3>();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st)) continue;
            float acc = EyeStep;
            for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
            {
                if (st[k].Secret == true) continue;
                var a = new Vector3((float)r.Points[k][0], (float)r.Points[k][1], (float)r.Points[k][2]);
                var b = new Vector3((float)r.Points[k + 1][0], (float)r.Points[k + 1][1], (float)r.Points[k + 1][2]);
                float d = Vector3.Distance(a, b);
                for (float t = 0; t < d; t += 1)
                {
                    if ((acc += 1) < EyeStep) continue;
                    acc = 0;
                    eyes.Add(Vector3.Lerp(a, b, t / d) + new Vector3(0, EyeHeight, 0));
                }
            }
        }
        var seen = new bool[w * h];
        int rc = (int)(Range / Cell);
        Parallel.ForEach(eyes, () => new bool[w * h], (e, _, local) =>
        {
            float ex = (e.X - x0) / Cell, ez = (e.Z - z0) / Cell;
            int rays = 8 * rc;
            for (int ray = 0; ray < rays; ray++)
            {
                float ang = ray * MathF.Tau / rays;
                float dx = MathF.Cos(ang), dz = MathF.Sin(ang);
                float maxSlope = float.NegativeInfinity;
                for (float s = 0.5f; s <= rc; s += 0.5f)
                {
                    int i = (int)MathF.Floor(ex + dx * s), j = (int)MathF.Floor(ez + dz * s);
                    if (i < 0 || j < 0 || i >= w || j >= h) break;
                    int k = j * w + i;
                    float hk = hgt[k];
                    if (float.IsNegativeInfinity(hk)) continue;
                    float dist = s * Cell;
                    float slope = (hk + Above - e.Y) / dist;
                    if (slope >= maxSlope) local[k] = true;
                    float top = (hk - e.Y) / dist;
                    if (top > maxSlope) maxSlope = top;
                }
            }
            return local;
        }, local => { lock (seen) for (int k = 0; k < local.Length; k++) seen[k] |= local[k]; });
        // erweitern
        int m = (int)MathF.Ceiling(Margin / Cell);
        var grown = new bool[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                if (!seen[j * w + i]) continue;
                for (int jj = Math.Max(0, j - m); jj <= Math.Min(h - 1, j + m); jj++)
                    for (int ii = Math.Max(0, i - m); ii <= Math.Min(w - 1, i + m); ii++)
                        grown[jj * w + ii] = true;
            }
        return new Result { X0 = x0, Z0 = z0, W = w, H = h, Seen = grown };
    }
}
