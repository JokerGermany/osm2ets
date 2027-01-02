// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Baut die Karte aus dem Zwischenformat: Straßen, Kreuzungen und Tunnel, Gelände, Gewässer, Wald und Bäume, Bodenmaterial.</summary>
public static class MapWriter
{
    /// <param name="Infos">Zusammenfassungen für die Ausgabe.</param>
    /// <param name="Junctions">Kreuzungen, deren Dateien in den Mod gehören.</param>
    /// <param name="Tunnels">Tunnel, ebenso.</param>
    public sealed record WriteResult(Vector3 StartPosition, List<string> Infos, IReadOnlyList<Junctions.Site> Junctions, IReadOnlyList<Tunnels.Site> Tunnels, IReadOnlyList<Tunnels.Site> Decks);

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
        // Die Fahrbahnen geben das Gelände neben sich vor; Wasserläufe unterqueren sie im Durchlass
        var ground = new Landcover.Index(input.Landcover);
        var roads = new Roads.Index(input.Roads, input.RoadTypes, input.Junctions, ground);
        var sites = input.Junctions.Select(j => new Junctions.Site(j)).ToList();
        waterways.ComputeLevels(grid.HeightAt, roads.Covers);
        roads.Wet = (x, z, h) => water.Post(x, z, waterways.Post(x, z, h));
        // Bäume: 3 m Abstand zum Fahrbahnrand, 2 m zum Ufer und zu den Stirnwänden der Tunnel
        float Closed(Vector2 p) => MathF.Max(MathF.Max(water.Distance(p), waterways.Distance(p)), MathF.Max(1 - roads.Distance(p), -roads.Tunnels.Distance(p)));

        var ro = Roads.Emit(map, roads, grid.HeightAt, sites);
        infos.Add($"Straßen: {input.Roads.Count(r => !r.Ghost)} in {ro.Items} Stücken, {ro.Bridges} Brücken mit {ro.Pillars} Stützen{Kinds(ro.Km, "0.0", " km")}" +
                  (ro.Items > 0 ? $"; höchstens {ro.Aside:0.00} m neben den OSM-Punkten, engster Radius {ro.Radius:0} m" : ""));
        infos.Add($"Kreuzungen: {sites.Count} eigene Prefabs mit {sites.Sum(s => s.Entry.Nodes.Count)} Mündungen und {sites.Sum(s => s.Entry.Curves.Count)} Fahrlinien" +
                  Kinds(sites.GroupBy(s => s.Entry.Nodes.Count).ToDictionary(g => $"{g.Key} Arme", g => (float)g.Count())));
        if (input.Works.Count > 0)
        {
            var (barriers, objects) = Works.Emit(map, input.Works);
            infos.Add($"Baustellen: {barriers} Absperrungen, {objects} Maschinen und Materialstapel");
        }
        float Visible(float x, float z) => roads.Ground(x, z, grid.RawAt(x, z));
        roads.Tunnels.Measure(Visible);
        grid.Post = (x, z, h) => roads.Fill(x, z, h) - roads.Tunnels.Under(new(x, z));
        var tf = TerrainFill.Build(map, grid, [.. water.ZoneRects(), .. waterways.ZoneRects(), .. roads.ZoneRects()], ground.EdgeIn);
        grid.Post = roads.Ground;
        infos.Add($"Gelände: {tf.Items} Stücke in {tf.Rows} Reihen, {tf.AreaKm2:0.0} km², offen {tf.Uncovered:P2}" +
                  (tf.Mismatch > 0 ? $", {tf.Mismatch} Seiten mit unerwartetem Raster (bleiben eben)" : ""));
        var ww = waterways.Emit(map, grid);
        waterways.PaintBeds(map);
        infos.Add($"Wasserläufe: {ww.Lines} von {input.Waterways.Count} gezeichnet, {ww.Km:0.0} km in {ww.Parts} Abschnitten ({ww.Items} Stücke)" +
                  $"{Kinds(ww.KmByKind, "0.0", " km")}; {ww.CutKm:0.0} km ausgelassen (Spiegel zu tief unter dem Gelände), {waterways.CoveredKm:0.0} km unter Straßen");
        var wr = water.Emit(map, grid);
        water.PaintBeds(map);
        infos.Add($"Wasserflächen: {wr.Bodies} von {input.Water.Count} gesetzt ({wr.Strips} Streifen, {wr.AreaM2 / 1e4:0.0} ha)" +
                  Kinds(wr.ByKind.ToDictionary(kv => kv.Key, kv => (float)kv.Value)));
        var sk = TerrainSkirts.Apply(map, TerrainFill.Material(), roads.Tunnels.AtWall);
        infos.Add($"Geländestufen: {sk.Items} Böschungen auf {sk.Metres:0} m, höchste Stufe {sk.Highest:0.0} m; {TerrainSkirts.Linings.Items} Unterlagen");
        var tu = Tunnels.Emit(map, roads, (x, z) => roads.Fill(x, z, grid.RawAt(x, z)), Visible);
        if (tu.Sites.Count > 0)
            infos.Add($"Tunnel: {tu.Sites.Count} auf {tu.Metres:0} m, Stirnwände bis {tu.Highest:0.0} m hoch; {tu.Erased} Geländefelder an ihnen gelöscht");
        var de = Decks.Emit(map, roads, Visible);
        if (de.Sites.Count > 0) infos.Add($"Überbau: {de.Bridges} Brücken aus eigenen Prefabs auf {de.Metres:0} m, {de.Sites.Count} Modelle");
        var lc = Landcover.Apply(map, ground);
        infos.Add($"Bodenmaterial: {lc.Quads} Vierecke in {input.Landcover.Count} Flächen{Kinds(lc.ByKind.ToDictionary(kv => kv.Key, kv => (float)kv.Value))}");
        var fr = Forests.Apply(map, input, grid.HeightAt, Closed);
        infos.Add($"Wälder: {fr.Forests} Flächen, {fr.EdgeKm:0.0} km Waldrand, {fr.Items} Kurven in {fr.Rows} Reihen; " +
                  $"{fr.TreeRows} von {input.TreeRows.Count} Baumreihen ({fr.TreeRowKm:0.0} km)");
        infos.Add($"Einzelbäume: {fr.Trees} von {input.Trees.Count} gesetzt ({fr.TreesShifted} ans Ufer geschoben); " +
                  $"Obstwiesen: {fr.Orchards} von {input.Landcover.Count(e => e.Kind == "orchard")} mit {fr.OrchardTrees} Apfelbäumen");

        // Startpunkt („Run Map“): auf der ersten Straße, sonst Mitte der Karte auf dem Gelände
        if (map.MapItems.Values.OfType<Road>().FirstOrDefault() is { } first)
        {
            map.StartPosition = first.ForwardNode.Position;
            map.StartRotation = first.ForwardNode.Rotation;
            return (map, new WriteResult(map.StartPosition, infos, sites, tu.Sites, de.Sites));
        }
        float cx = (float)(grid.Origin[0] + grid.Cell * (grid.Nx - 1) / 2), cz = (float)(grid.Origin[1] + grid.Cell * (grid.Nz - 1) / 2);
        var start = new Vector3(cx, grid.HeightAt(cx, cz) + 1, cz);
        map.StartPosition = start;
        return (map, new WriteResult(start, infos, sites, tu.Sites, de.Sites));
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
