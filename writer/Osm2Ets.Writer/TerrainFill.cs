// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Flächiges Gelände: Terrain-Items (Geländestreifen ohne Fahrbahn) in West-Ost-Reihen auf den Höhen des
/// Geländerasters. Außerhalb der Wasserzonen breite Reihen mit 16-m-Raster, um Wasserflächen und Wasserläufe
/// (<see cref="Water.Index.ZoneRects"/>, <see cref="Waterways.Index.ZoneRects"/>) schmale Reihen mit feinem Raster,
/// damit das Ufer dem Umriss folgt; was dazwischen offen bleibt, füllen 1 m breite Restreihen.
/// </summary>
public static class TerrainFill
{
    public const float RowSpacing = 40f;    // Abstand der Reihen (m)
    public const float FineSpacing = 1f;    // Abstand der Restreihen (m)
    public const float Overlap = 2f;        // jede Seite reicht so weit über die Nachbarreihe (keine Lücken)
    public const float Sample = 2.5f;       // Abtastung entlang der Reihe (m)
    public const float MaxPiece = 200f;     // längstes Terrain-Stück (m)
    /// <summary>So weit (m) weicht das Gelände zwischen zwei Knoten höchstens von der Geraden ab.</summary>
    public const float MaxBend = 0.4f;
    /// <summary>Rand des Rasters, der ohne Gelände bleibt (m).</summary>
    public const float Border = 10f;
    /// <summary>Reihen in den Wasserzonen: Abstand, halbe Breite (Punkte bei 0, 1, 2, 3, 5 m quer), Überstand über die Zone.</summary>
    public const float ZoneSpacing = 9.5f, ZoneHalf = 5f, ZoneMargin = 3f;
    private const float MaskCell = 2f, FineCell = 0.5f, ZoneCell = 8f;

    /// <param name="Mismatch">Seiten, deren Raster nicht zur Annahme passt (bleiben eben).</param>
    /// <param name="Uncovered">Anteil der Fläche ohne Gelände.</param>
    public sealed record Result(int Items, int Rows, double AreaKm2, int Mismatch, double Uncovered);

    /// <param name="zones">Rechtecke mit feinen Reihen; Fine: 2-m- statt 4-m-Raster längs.</param>
    /// <param name="edgeIn">Läuft durch das Rechteck x0, x1, z0, z1 eine Grenze des Bodenmaterials? Dann 4-m- statt 16-m-Raster längs.</param>
    public static Result Build(Map map, TerrainGridEntry grid, IReadOnlyList<(Vector2 Min, Vector2 Max, bool Fine)> zones,
                               Func<float, float, float, float, bool>? edgeIn = null)
    {
        float x0 = (float)grid.Origin[0], z0 = (float)grid.Origin[1];
        float x1 = x0 + (float)grid.Cell * (grid.Nx - 1), z1 = z0 + (float)grid.Cell * (grid.Nz - 1);
        int mw = (int)((x1 - x0) / MaskCell) + 1, mh = (int)((z1 - z0) / MaskCell) + 1;
        bool Cell(float x, float z, out int k)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            k = j * mw + i;
            return i >= 0 && j >= 0 && i < mw && j < mh;
        }
        bool Free(float x, float z) => Cell(x, z, out _);
        // grobe Reihen enden vor der Zone, die Zonen-Reihen reichen ZoneMargin darüber hinaus (sonst Lücken zwischen beiden)
        var zone = new bool[mw * mh];
        var zoneFill = new bool[mw * mh];
        var fineCells = new HashSet<(int, int)>();
        foreach (var (lo, hi, fine2) in zones)
        {
            if (fine2)
                for (int i = (int)MathF.Floor((lo.X - ZoneMargin) / ZoneCell); i <= (int)MathF.Floor((hi.X + ZoneMargin) / ZoneCell); i++)
                    for (int j = (int)MathF.Floor((lo.Y - ZoneMargin) / ZoneCell); j <= (int)MathF.Floor((hi.Y + ZoneMargin) / ZoneCell); j++)
                        fineCells.Add((i, j));
            int i0 = Math.Max(0, (int)MathF.Floor((lo.X - ZoneMargin - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)MathF.Ceiling((hi.X + ZoneMargin - x0) / MaskCell));
            int j0 = Math.Max(0, (int)MathF.Floor((lo.Y - ZoneMargin - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)MathF.Ceiling((hi.Y + ZoneMargin - z0) / MaskCell));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    zoneFill[j * mw + i] = true;
                    float x = x0 + i * MaskCell, z = z0 + j * MaskCell;
                    if (x >= lo.X && x <= hi.X && z >= lo.Y && z <= hi.Y) zone[j * mw + i] = true;
                }
        }
        bool Has(bool[] a, float x, float z, bool outside) => Cell(x, z, out int k) ? a[k] : outside;
        bool coarse = true;
        float half = RowSpacing / 2 + Overlap, spacing = RowSpacing;
        // freie Breite nach Norden (−z, links bei Fahrt nach Osten) bzw. Süden (+z, rechts)
        float Extent(float x, float z, float sign)
        {
            float e = 0;
            for (float d = 1; d <= half; d += 1) { if (!Free(x, z + sign * d) || coarse && Has(zone, x, z + sign * d, false)) break; e = d; }
            return e;
        }
        var material = Material();
        int items = 0, rows = 0, mismatch = 0; double area = 0;
        var covered = new bool[mw * mh];
        var full = new bool[mw * mh];           // tatsächlich bedeckt (ohne Rücknahme), für die Restreihen
        void Mark2(bool[] arr, float xa, float xb, float zn, float zs)
        {
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)MathF.Floor((xb - x0) / MaskCell));
            int j0 = Math.Max(0, (int)MathF.Ceiling((zn - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)MathF.Floor((zs - z0) / MaskCell));
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) arr[j * mw + i] = true;
        }
        // feines Bedeckungsraster (FineCell, an Abtastung und Restreihen ausgerichtet): eine Zelle gilt
        // nur als bedeckt, wenn sie ganz in einem gesetzten Stück liegt
        float fx0 = x0 + 10, fz0 = z0 + RowSpacing / 2 + 10 - FineSpacing / 2;
        int fw = Math.Max(1, (int)((x1 - fx0) / FineCell) + 1), fh = Math.Max(1, (int)((z1 - fz0) / FineCell) + 1);
        int fwords = (fw + 63) >> 6;
        var fine = new ulong[(long)fwords * fh];
        void MarkFine(float xa, float xb, float zn, float zs)
        {
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - fx0) / FineCell - 1e-3f)), i1 = Math.Min(fw, (int)MathF.Floor((xb - fx0) / FineCell + 1e-3f));
            int j0 = Math.Max(0, (int)MathF.Ceiling((zn - fz0) / FineCell - 1e-3f)), j1 = Math.Min(fh, (int)MathF.Floor((zs - fz0) / FineCell + 1e-3f));
            for (int j = j0; j < j1; j++)
            {
                long b = (long)j * fwords;
                for (int i = i0; i < i1;)
                {
                    int w = i >> 6, s = i & 63, e = Math.Min(64, s + (i1 - i));
                    ulong m = e == 64 ? ~0UL << s : ((1UL << e) - 1) & (~0UL << s);
                    fine[b + w] |= m;
                    i += e - s;
                }
            }
        }
        bool FineCovered(int i, int j) => i < 0 || j < 0 || i >= fw || j >= fh || (fine[(long)j * fwords + (i >> 6)] & (1UL << (i & 63))) != 0;
        void Cover(float xa, float xb, float zn, float zs)
        {
            // nur Zellen, deren Mitte im Stück liegt
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)((xb - x0) / MaskCell));
            int j0 = Math.Max(0, (int)((zn - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)((zs - z0) / MaskCell));
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) covered[j * mw + i] = true;
        }
        // Reihen alle RowSpacing m, dann versetzte für das noch nicht Bedeckte, dann die Wasserzonen, zuletzt Restreihen
        foreach (var (offset, pass) in new[] { (0f, 0), (RowSpacing / 2, 1), (RowSpacing / 4, 1), (3 * RowSpacing / 4, 1), (0f, 2), (0f, 3) })
        {
            bool zonePass = pass == 2, rest = pass == 3;
            if (zonePass && zones.Count == 0) continue;
            coarse = pass < 2;
            if (zonePass) spacing = ZoneSpacing;
            if (rest) { spacing = FineSpacing; half = FineSpacing / 2 + 1; }
            for (float z = z0 + RowSpacing / 2 + Border + offset; z < z1 - RowSpacing / 2 - Border; z += spacing)
            {
                var run = new List<(float X, float L, float R)>();
                bool any = false;
                void Flush()
                {
                    if (run.Count >= 2)
                    {
                        // Stückenden verlängern: Ein Stück endet an einer Abtaststelle, das der Nachbarreihe beginnt erst an der
                        // nächsten – dazwischen blieben Lücken bis 2,5 m (schwarze Streifen im Editor)
                        float pad = zonePass ? Sample : Sample / 2;
                        var (fx, fl, fr) = run[0]; var (lx, ll, lr) = run[^1];
                        if (Free(fx - pad, z)) run.Insert(0, (fx - pad, fl, fr));
                        if (Free(lx + pad, z)) run.Add((lx + pad, ll, lr));
                        items += Emit(map, grid, run, z, material, zonePass, fineCells, edgeIn, ref area, ref mismatch, (xa, xb, l, r) =>
                        {
                            Cover(xa, xb, z - l + 2, z + r - 2);
                            Mark2(full, xa, xb, z - l, z + r);
                            MarkFine(xa, xb, z - l, z + r);
                        });
                        any = true;
                    }
                    run.Clear();
                }
                if (rest)
                {
                    // Abschnitt zwischen zwei Abtaststellen setzen, wenn darin eine Zelle der beiden Zellreihen dieser Reihe
                    // (±FineSpacing/2) noch nicht bedeckt ist und beide Abtaststellen ein Stück tragen (je Seite ≥ 1 m)
                    var xs = new List<(float X, bool Ok, float L, float R)>();
                    for (float x = x0 + Border; x < x1 - Border; x += Sample)
                    {
                        float l = Extent(x, z, -1), r = Extent(x, z, +1);
                        xs.Add((x, l >= 1 && r >= 1 && !float.IsNaN(grid.HeightAt(x, z)), l, r));
                    }
                    int jr = 2 * (int)MathF.Round((z - fz0 - FineSpacing / 2) / FineSpacing), per = (int)MathF.Round(Sample / FineCell);
                    for (int k = 0; k + 1 < xs.Count; k++)
                    {
                        bool need = false;
                        if (xs[k].Ok && xs[k + 1].Ok)
                        {
                            int ib = (int)MathF.Round((xs[k].X - fx0) / FineCell);
                            for (int j = jr; j <= jr + 1 && !need; j++)
                                for (int i = ib; i < ib + per && !need; i++) need = !FineCovered(i, j);
                        }
                        if (!need) { Flush(); continue; }
                        if (run.Count == 0) run.Add((xs[k].X, xs[k].L, xs[k].R));
                        run.Add((xs[k + 1].X, xs[k + 1].L, xs[k + 1].R));
                    }
                }
                else
                    for (float x = x0 + Border; x < x1 - Border; x += Sample)
                    {
                        bool ok = zonePass ? Has(zoneFill, x, z, false) : (pass == 0 || !Has(covered, x, z, true)) && !Has(zone, x, z, false);
                        float l = !ok ? 0 : zonePass ? ZoneHalf : Extent(x, z, -1), r = !ok ? 0 : zonePass ? ZoneHalf : Extent(x, z, +1);
                        if (l < 1 || r < 1 || float.IsNaN(grid.HeightAt(x, z))) { Flush(); continue; }
                        run.Add((x, l, r));
                    }
                Flush();
                if (any) rows++;
            }
        }
        int inner = 0, open = 0, rim = (int)((Border + RowSpacing / 2) / MaskCell) + 1;
        for (int j = rim; j < mh - rim; j++) for (int i = rim; i < mw - rim; i++) { inner++; if (!full[j * mw + i]) open++; }
        return new Result(items, rows, area / 1e6, mismatch, inner > 0 ? open / (double)inner : 0);
    }

    /// <summary>Reihe in Stücke teilen und setzen. Knoten gierig so weit wie möglich: Höhe linear (±<see cref="MaxBend"/>), Breiten fast
    /// gleich, höchstens <see cref="MaxPiece"/> m. In Wasserzonen ohne Höhenprüfung: ihre Form geben die Höhenpunkte aller Zeilen vor.</summary>
    private static int Emit(Map map, TerrainGridEntry grid, List<(float X, float L, float R)> run, float z, Token material, bool zonePiece,
                            HashSet<(int, int)> fineCells, Func<float, float, float, float, bool>? edgeIn, ref double area, ref int mismatch, Action<float, float, float, float> placed)
    {
        var h = run.Select(p => grid.HeightAt(p.X, z)).ToArray();
        // an den verlängerten Enden kann das Raster fehlen
        if (float.IsNaN(h[0])) h[0] = h[1];
        if (float.IsNaN(h[^1])) h[^1] = h[^2];
        var idx = new List<int> { 0 };
        for (int start = 0; start < run.Count - 1; start = idx[^1])
        {
            int best = start + 1;
            for (int end = start + 2; end < run.Count && run[end].X - run[start].X <= MaxPiece; end++)
            {
                bool ok = true;
                float lmin = float.MaxValue, lmax = 0, rmin = float.MaxValue, rmax = 0;
                for (int i = start; i <= end && ok; i++)
                {
                    float u = (run[i].X - run[start].X) / (run[end].X - run[start].X);
                    if (!zonePiece && MathF.Abs(h[start] + (h[end] - h[start]) * u - h[i]) > MaxBend) ok = false;
                    lmin = MathF.Min(lmin, run[i].L); lmax = MathF.Max(lmax, run[i].L);
                    rmin = MathF.Min(rmin, run[i].R); rmax = MathF.Max(rmax, run[i].R);
                }
                if (!ok || lmax - lmin > 4 || rmax - rmin > 4) break;
                best = end;
            }
            idx.Add(best);
        }
        if (run[idx[^1]].X - run[idx[0]].X < 2) return 0;
        int n = 0;
        for (int k = 0; k < idx.Count - 1; k++)
        {
            int a = idx[k], b = idx[k + 1];
            float l = float.MaxValue, r = float.MaxValue;
            for (int i = a; i <= b; i++) { l = MathF.Min(l, run[i].L); r = MathF.Min(r, run[i].R); }
            placed(run[a].X, run[b].X, l, r);
            var pa = new Vector3(run[a].X, h[a], z);
            var pb = new Vector3(run[b].X, h[b], z);
            // Jedes Stück eigenständig (nicht per Append verkettet): TruckLib mittelt an einem gemeinsamen Knoten die Richtung
            // beider Nachbarstücke; wechselt die Steigung dort stark, wölbt sich die Mittellinie als Hermite-Kurve meterhoch auf
            var t = Terrain.Add(map, pa, pb, material, l, r);
            t.Boundary = false;
            t.IgnoreCutPlanes = true;   // Prefabs schneiden sonst Gelände in ihrer Umgebung weg
            t.ViewDistance = 1000;
            t.Left.Terrain.Noise = TerrainNoise.Percent0;
            t.Right.Terrain.Noise = TerrainNoise.Percent0;
            // flaches Feld braucht keine feinen Quads; ein Stück kürzer als die Schrittweite zeichnet das Spiel als schwarze
            // Fläche („Terrain item is too short“)
            float len = pb.X - pa.X;
            float step = !zonePiece ? edgeIn?.Invoke(pa.X, pb.X, z - l, z + r) == true ? 4 : 16 : InCells(fineCells, pa.X, pb.X, z - l, z + r) ? 2 : 4;
            if (len < step) step = len < 4 ? 2 : 4;
            t.StepSize = step == 2 ? StepSize.Meters2 : step == 4 ? StepSize.Meters4 : StepSize.Meters16;
            t.Recalculate();
            if (!ShapeSide(t.Left.Terrain, grid, pa, pb, l, -1)) mismatch++;
            if (!ShapeSide(t.Right.Terrain, grid, pa, pb, r, +1)) mismatch++;
            map.AddSector(Map.GetSectorOfCoordinate((pa + pb) / 2));
            area += len * (l + r);
            n++;
        }
        return n;
    }

    private static bool InCells(HashSet<(int, int)> cells, float xa, float xb, float za, float zb)
    {
        for (int i = (int)MathF.Floor(xa / ZoneCell); i <= (int)MathF.Floor(xb / ZoneCell); i++)
            for (int j = (int)MathF.Floor(za / ZoneCell); j <= (int)MathF.Floor(zb / ZoneCell); j++)
                if (cells.Contains((i, j))) return true;
        return false;
    }

    /// <summary>Geländematerial (Gras), bevor <see cref="Landcover"/> die Flächen bemalt.</summary>
    internal static Token Material() => new(Landcover.Default);

    /// <summary>Feste Reihenbreiten des Spiels quer zur Streifenrichtung (map-docs, „Quad Info Struct“).</summary>
    private static readonly float[] RowSizes = [1, 1, 1, 2, 6, 6, 10, 10, 10, 20, 40, 50, 50, 50, 100];

    /// <summary>Abstände der Rasterzeilen von der Mittellinie für eine Geländebreite.</summary>
    internal static List<float> RowDistances(float size)
    {
        var d = new List<float> { 0 };
        float acc = 0;
        foreach (var r in RowSizes)
        {
            if (acc >= size - 1e-3f) break;
            acc = MathF.Min(acc + r, size);
            d.Add(acc);
        }
        return d;
    }

    /// <summary>
    /// Höhenpunkte eines Streifens auf das Geländeraster legen. Laut map-docs speichert ein Offset die ABSOLUTE Lage des
    /// Rasterpunkts relativ zum Anfangsknoten. Zeilenabstände nach RowSizes; Spalten gleichmäßig über die Länge. Die Streifen
    /// laufen genau nach Osten (+x); links = Norden (−z), rechts = Süden (+z). QuadData.Cols/Rows zählen Quads, die Eckpunkte
    /// laufen 0..Cols bzw. 0..Rows (so auch in der SCS-Originalkarte). Rückgabe: Raster wie angenommen.
    /// </summary>
    internal static bool ShapeSide(RoadTerrain side, TerrainGridEntry grid, Vector3 pa, Vector3 pb, float size, float zSign)
    {
        var q = side.QuadData;
        q.Offsets.Clear();
        var rowsD = RowDistances(size);
        int rows = q.Rows, cols = q.Cols;
        if (rows < 1 || cols < 1 || size <= 0) return true;
        if (rowsD.Count != rows + 1 && rowsD.Count != rows) return false;
        for (int j = 0; j < rowsD.Count; j++)
            for (int i = 0; i <= cols; i++)
            {
                float x = (pb.X - pa.X) * i / cols, z = zSign * rowsD[j], h = grid.HeightAt(pa.X + x, pa.Z + z);
                if (!float.IsNaN(h)) q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(x, h - pa.Y, z) });
            }
        return true;
    }
}
