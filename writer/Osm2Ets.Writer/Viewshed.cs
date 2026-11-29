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
/// Objekte (<see cref="Prune"/>) entfallen, wo ihre angenommene Höhe dafür nicht reicht. Aus: OSM2ETS_FILL_ALL=1.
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
        /// <summary>Je Zelle: so hoch (m) über dem Gelände muss etwas reichen, um von einer Straße gesehen zu werden
        /// (Minimum über <see cref="Margin"/> m Umkreis; +∞ außer Reichweite).</summary>
        public required float[] Need;
        public float NeedAt(float x, float z)
        {
            int i = (int)MathF.Floor((x - X0) / Cell), j = (int)MathF.Floor((z - Z0) / Cell);
            if (i < 0 || j < 0 || i >= W || j >= H) return 0;
            return Need[j * W + i];
        }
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
        var need = new float[w * h];
        Array.Fill(need, float.PositiveInfinity);
        Parallel.ForEach(eyes, () => { var a = new float[w * h]; Array.Fill(a, float.PositiveInfinity); return a; }, (e, _, local) =>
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
                    float req = float.IsNegativeInfinity(maxSlope) ? 0 : MathF.Max(0, e.Y + maxSlope * dist - hk);
                    if (req < local[k]) local[k] = req;
                    float top = (hk - e.Y) / dist;
                    if (top > maxSlope) maxSlope = top;
                }
            }
            return local;
        }, local => { lock (need) for (int k = 0; k < local.Length; k++) if (local[k] < need[k]) need[k] = local[k]; });
        for (int k = 0; k < need.Length; k++) seen[k] = need[k] <= Above;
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
        // Bedarf über den Rand minimieren (separabel)
        var tmp = new float[w * h]; var grownNeed = new float[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float v = float.PositiveInfinity;
                for (int ii = Math.Max(0, i - m); ii <= Math.Min(w - 1, i + m); ii++) v = MathF.Min(v, need[j * w + ii]);
                tmp[j * w + i] = v;
            }
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float v = float.PositiveInfinity;
                for (int jj = Math.Max(0, j - m); jj <= Math.Min(h - 1, j + m); jj++) v = MathF.Min(v, tmp[jj * w + i]);
                grownNeed[j * w + i] = v;
            }
        return new Result { X0 = x0, Z0 = z0, W = w, H = h, Seen = grown, Need = grownNeed };
    }

    /// <summary>Angenommene Höhe (m) von Modellen, Gebäuden und Kurven (Bäume, Hecken, Zäune) für die Sichtprüfung.</summary>
    public const float ObjectHeight = 25f;

    /// <summary>Objekte löschen, die von keiner Straße aus zu sehen sind: Modelle, Gebäude und Kurven (an Anfang,
    /// Mitte und Ende) mit <see cref="ObjectHeight"/>, einzelne Wasserstreifen der Becken wie Gelände. Straßen,
    /// Prefabs, Schilder, Stadt- und Verkehrsflächen bleiben. Rückgabe: Anzahl je Art.</summary>
    public static Dictionary<string, int> Prune(TruckLib.ScsMap.Map map, Result r)
    {
        var del = new List<TruckLib.ScsMap.MapItem>();
        bool Unseen(Vector3 p, float hgt) => r.NeedAt(p.X, p.Z) > hgt;
        foreach (var it in map.MapItems.Values)
        {
            switch (it)
            {
                case TruckLib.ScsMap.Model m when Unseen(m.Node.Position, ObjectHeight):
                case TruckLib.ScsMap.Buildings b when Unseen(b.Node.Position, ObjectHeight) && Unseen(b.ForwardNode.Position, ObjectHeight)
                                                      && Unseen((b.Node.Position + b.ForwardNode.Position) / 2, ObjectHeight):
                case TruckLib.ScsMap.Curve c when Unseen(c.Node.Position, ObjectHeight) && Unseen(c.ForwardNode.Position, ObjectHeight)
                                                  && Unseen((c.Node.Position + c.ForwardNode.Position) / 2, ObjectHeight):
                    del.Add((TruckLib.ScsMap.MapItem)it);
                    break;
                case TruckLib.ScsMap.Terrain t when t.ViewDistance == 1000 && t.ForwardItem is null && t.BackwardItem is null
                        && t.Left.Terrain.QuadData.BrushMaterials.Count > 0 && t.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString().StartsWith("wtr")
                        && Unseen(t.Node.Position, Above) && Unseen(t.ForwardNode.Position, Above):
                    del.Add(t);
                    break;
            }
        }
        var n = new Dictionary<string, int>();
        foreach (var it in del)
        {
            map.Delete(it);
            n[it.GetType().Name] = n.GetValueOrDefault(it.GetType().Name) + 1;
        }
        return n;
    }
}
