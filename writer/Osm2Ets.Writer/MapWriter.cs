// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Baut die Karte aus dem Zwischenformat: Gelände, Gewässer, Wald und Bäume, Bodenmaterial.</summary>
public static class MapWriter
{
    /// <param name="Infos">Zusammenfassungen für die Ausgabe.</param>
    public sealed record WriteResult(Vector3 StartPosition, List<string> Infos);

    public static (Map Map, WriteResult Result) Build(IntermediateFile input)
    {
        var grid = input.TerrainGrid ?? throw new InvalidDataException("Geländeraster (terrain_grid) fehlt");
        var map = new Map { NormalScale = (float)input.Projection.Scale, CityScale = (float)input.Projection.Scale };
        var infos = new List<string>();
        Kdop.Reset();
        grid.Post = null;

        // Gewässer zuerst: Spiegel aus dem unberührten Gelände, danach senken Becken und Rinnen jede Rasterhöhe ab
        var water = new Water.Index(input.Water);
        var waterways = new Waterways.Index(input.Waterways);
        water.ComputeLevels(grid.HeightAt);
        waterways.ComputeLevels(grid.HeightAt);
        grid.Post = (x, z, h) => water.Post(x, z, waterways.Post(x, z, h));
        float Water(Vector2 p) => MathF.Max(water.Distance(p), waterways.Distance(p));

        var tf = TerrainFill.Build(map, grid, [.. water.ZoneRects(), .. waterways.ZoneRects()]);
        infos.Add($"Gelände: {tf.Items} Stücke in {tf.Rows} Reihen, {tf.AreaKm2:0.0} km², offen {tf.Uncovered:P2}" +
                  (tf.Mismatch > 0 ? $", {tf.Mismatch} Seiten mit unerwartetem Raster (bleiben eben)" : ""));
        var ww = waterways.Emit(map, grid);
        waterways.PaintBeds(map);
        infos.Add($"Wasserläufe: {ww.Lines} von {input.Waterways.Count} gezeichnet, {ww.Km:0.0} km in {ww.Parts} Abschnitten ({ww.Items} Stücke)" +
                  $"{Kinds(ww.KmByKind, "0.0", " km")}; {ww.CutKm:0.0} km ausgelassen (Spiegel zu tief unter dem Gelände)");
        var wr = water.Emit(map, grid);
        water.PaintBeds(map);
        infos.Add($"Wasserflächen: {wr.Bodies} von {input.Water.Count} gesetzt ({wr.Strips} Streifen, {wr.AreaM2 / 1e4:0.0} ha)" +
                  Kinds(wr.ByKind.ToDictionary(kv => kv.Key, kv => (float)kv.Value)));
        var sk = TerrainSkirts.Apply(map, TerrainFill.Material());
        infos.Add($"Geländestufen: {sk.Items} Böschungen auf {sk.Metres:0} m, höchste Stufe {sk.Highest:0.0} m; {TerrainSkirts.Linings.Items} Unterlagen");
        var lc = Landcover.Apply(map, input.Landcover);
        infos.Add($"Bodenmaterial: {lc.Quads} Vierecke in {input.Landcover.Count} Flächen{Kinds(lc.ByKind.ToDictionary(kv => kv.Key, kv => (float)kv.Value))}");
        var fr = Forests.Apply(map, input, grid.HeightAt, Water);
        infos.Add($"Wälder: {fr.Forests} Flächen, {fr.EdgeKm:0.0} km Waldrand, {fr.Items} Kurven in {fr.Rows} Reihen; " +
                  $"{fr.TreeRows} von {input.TreeRows.Count} Baumreihen ({fr.TreeRowKm:0.0} km)");
        infos.Add($"Einzelbäume: {fr.Trees} von {input.Trees.Count} gesetzt ({fr.TreesShifted} ans Ufer geschoben); " +
                  $"Obstwiesen: {fr.Orchards} von {input.Landcover.Count(e => e.Kind == "orchard")} mit {fr.OrchardTrees} Apfelbäumen");

        // Startpunkt („Run Map“): Mitte der Karte auf dem Gelände
        float cx = (float)(grid.Origin[0] + grid.Cell * (grid.Nx - 1) / 2), cz = (float)(grid.Origin[1] + grid.Cell * (grid.Nz - 1) / 2);
        var start = new Vector3(cx, grid.HeightAt(cx, cz) + 1, cz);
        map.StartPosition = start;
        return (map, new WriteResult(start, infos));
    }

    static string Kinds(Dictionary<string, float> by, string format = "0", string unit = "") => by.Count == 0 ? "" :
        ": " + string.Join(", ", by.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value.ToString(format)}{unit}"));

    /// <summary>
    /// Legt für jeden Sektor ohne .layer-Datei eine leere an (Kopf der .base-Datei
    /// + EOF-Marker). Hintergrund: Laut SCS-Modding-Wiki braucht ein Sektor die
    /// Dateien .aux, .base, .data, .desc und .layer; TruckLib schreibt .layer nur,
    /// wenn ein Item eine Editor-Ebene hat (die map-docs nennen die Datei optional).
    /// Eine leere Datei ist in beiden Lesarten unschädlich.
    /// </summary>
    public static int EnsureLayerFiles(string sectorDirectory)
    {
        const int headerSize = 16; // u32 Formatversion, Token "euro2", u32 game_map_version
        int created = 0;
        foreach (var basePath in Directory.EnumerateFiles(sectorDirectory, "*.base"))
        {
            var layerPath = Path.ChangeExtension(basePath, ".layer");
            if (File.Exists(layerPath)) continue;
            var header = new byte[headerSize];
            using (var input = File.OpenRead(basePath))
                input.ReadExactly(header);
            using var output = File.Create(layerPath);
            output.Write(header);
            output.Write(BitConverter.GetBytes(ulong.MaxValue)); // EOF-Marker 0xFFFFFFFFFFFFFFFF
            created++;
        }
        return created;
    }
}
