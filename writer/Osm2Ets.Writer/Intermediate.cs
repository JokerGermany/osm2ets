// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;

namespace Osm2Ets.Writer;

/// <summary>Zwischenformat von osm2ets (osm2ets/intermediate, Version 5: Landschaft und Straßen).</summary>
public sealed class IntermediateFile
{
    public const string ExpectedFormat = "osm2ets/intermediate";
    public const int ExpectedVersion = 7;

    public string Format { get; set; } = "";
    public int Version { get; set; }
    public ProjectionInfo Projection { get; set; } = new();
    public TerrainGridEntry? TerrainGrid { get; set; }
    /// <summary>Straßen, noch ohne Kreuzungen.</summary>
    public List<RoadEntry> Roads { get; set; } = [];
    public List<ForestEntry> Forests { get; set; } = [];
    public List<TreeRowEntry> TreeRows { get; set; } = [];
    public List<TreeEntry> Trees { get; set; } = [];
    /// <summary>Bodenbedeckung fürs Geländematerial (Gras, Wiese, Acker, Heide, Gebüsch, offener Boden).</summary>
    public List<LandcoverEntry> Landcover { get; set; } = [];
    /// <summary>Wasserflächen (Teiche, Becken, Seen, Schwimm- und Kneippbecken, Flussflächen).</summary>
    public List<WaterEntry> Water { get; set; } = [];
    /// <summary>Wasserläufe (waterway=* als Linien).</summary>
    public List<WaterwayEntry> Waterways { get; set; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IntermediateFile Load(string path)
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<IntermediateFile>(stream, JsonOptions)
                   ?? throw new InvalidDataException($"{path}: leere Datei");
        if (file.Format != ExpectedFormat)
            throw new InvalidDataException($"{path}: unbekanntes Format '{file.Format}' (erwartet {ExpectedFormat})");
        if (file.Version != ExpectedVersion)
            throw new InvalidDataException($"{path}: Formatversion {file.Version} wird nicht unterstützt (erwartet {ExpectedVersion}) – " +
                                           "mit dem osm2ets derselben Fassung neu erzeugen (osm2ets build)");
        if (file.TerrainGrid is not { Nx: > 1, Nz: > 1, Cell: > 0 } g || g.Heights.Length != g.Nx * g.Nz)
            throw new InvalidDataException($"{path}: Geländeraster (terrain_grid) fehlt oder ist unvollständig");
        return file;
    }
}

public sealed class ProjectionInfo
{
    public string Crs { get; set; } = "";
    public double Scale { get; set; } = 1;
    public double VerticalScale { get; set; } = 1;
}

/// <summary>Geländeraster: Höhen über das ganze Kartengebiet.</summary>
public sealed class TerrainGridEntry
{
    public double[] Origin { get; set; } = [0, 0];   // x, z der ersten Rasterzelle
    public double Cell { get; set; }
    public int Nx { get; set; }
    public int Nz { get; set; }
    public float[] Heights { get; set; } = [];        // zeilenweise: z, dann x

    /// <summary>Nachbearbeitung jeder abgefragten Höhe (x, z, h) → h, z. B. Becken und
    /// Rinnen der Gewässer; nicht Teil des Zwischenformats.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<float, float, float, float>? Post { get; set; }

    /// <summary>Bilineare Höhe; außerhalb des Rasters NaN.</summary>
    public float HeightAt(float x, float z)
    {
        double fx = (x - Origin[0]) / Cell, fz = (z - Origin[1]) / Cell;
        int i = (int)Math.Floor(fx), j = (int)Math.Floor(fz);
        if (i < 0 || j < 0 || i >= Nx - 1 || j >= Nz - 1) return float.NaN;
        float tx = (float)(fx - i), tz = (float)(fz - j);
        float h00 = Heights[j * Nx + i], h10 = Heights[j * Nx + i + 1];
        float h01 = Heights[(j + 1) * Nx + i], h11 = Heights[(j + 1) * Nx + i + 1];
        float h = (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
        return Post is null || float.IsNaN(h) ? h : Post(x, z, h);
    }
}

/// <summary>Straße: Mitte der durchgehenden Spuren in Fahrtrichtung.</summary>
public sealed class RoadEntry
{
    public long[] Osm { get; set; } = [];
    public string Highway { get; set; } = "";
    public string? Ref { get; set; }
    /// <summary>Durchgehende Spuren (ohne Ein- und Ausfädelspuren).</summary>
    public int Lanes { get; set; } = 2;
    /// <summary>Richtungsfahrbahn (sonst eine Fahrbahn für beide Richtungen).</summary>
    public bool Oneway { get; set; } = true;
    /// <summary>Befestigt (Asphalt, Pflaster), sonst Schotter.</summary>
    public bool Paved { get; set; } = true;
    /// <summary>Unbefestigt auf Erde oder Gras statt Schotter.</summary>
    public bool Ground { get; set; }
    /// <summary>OSM-Punkte [x, z], nur zur Kontrolle.</summary>
    public List<double[]> Points { get; set; } = [];
    /// <summary>Glatte Mitte der durchgehenden Spuren, gleichmäßig etwa alle 5 m [x, y, z].</summary>
    public List<double[]> Line { get; set; } = [];
    /// <summary>Brücken [von, bis] in Metern entlang <see cref="Line"/>.</summary>
    public List<double[]> Bridges { get; set; } = [];
    /// <summary>Wege, Gleise und Gewässer unter den Brücken.</summary>
    public List<CrossingEntry> Crossings { get; set; } = [];
}

/// <summary>Was unter einer Brücke hindurchführt.</summary>
public sealed class CrossingEntry
{
    public string Osm { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>Halbe Breite der Sohle (m).</summary>
    public double Half { get; set; } = 4.5;
    /// <summary>Das Gelände liegt höchstens auf den Höhen von <see cref="Points"/> (Gewässer senken nichts ab).</summary>
    public bool Lowers { get; set; } = true;
    /// <summary>Punkte [x, y, z] entlang des unteren Wegs.</summary>
    public List<double[]> Points { get; set; } = [];
}

/// <summary>Wald aus OSM (landuse=forest, natural=wood, landcover=trees): Außenring und Lichtungen in
/// Spielkoordinaten [x, z].</summary>
public sealed class ForestEntry
{
    public string Osm { get; set; } = "";
    /// <summary>broadleaved, needleleaved, mixed oder leafless.</summary>
    public string Leaf { get; set; } = "mixed";
    public List<double[]> Outer { get; set; } = [];
    public List<List<double[]>> Inner { get; set; } = [];
}

/// <summary>Baumreihe aus OSM (natural=tree_row).</summary>
public sealed class TreeRowEntry
{
    public string Osm { get; set; } = "";
    public string Leaf { get; set; } = "broadleaved";
    public List<double[]> Points { get; set; } = [];
}

/// <summary>Einzelbaum aus OSM (natural=tree).</summary>
public sealed class TreeEntry
{
    public string Osm { get; set; } = "";
    public string Leaf { get; set; } = "broadleaved";
    public string? Genus { get; set; }
    public double[] Pos { get; set; } = [0, 0];
    /// <summary>Höhe in Spielmetern (height=*), sonst null.</summary>
    public double? Height { get; set; }
}

/// <summary>Wasserfläche (kind: pool, kneipp, pond, basin, reservoir, lake, lock, wastewater, river, water).</summary>
public sealed class WaterEntry
{
    public string Osm { get; set; } = "";
    public string Kind { get; set; } = "water";
    public List<double[]> Outer { get; set; } = [];
    public List<List<double[]>> Inner { get; set; } = [];
}

/// <summary>Fläche der Bodenbedeckung (kind: lawn, meadow, farmland, farmyard, orchard, vineyard, nursery,
/// greenhouse, heath, scrub, bare).</summary>
public sealed class LandcoverEntry
{
    public string Osm { get; set; } = "";
    public string Kind { get; set; } = "";
    public List<double[]> Outer { get; set; } = [];
    public List<List<double[]>> Inner { get; set; } = [];
    /// <summary>Richtung der Längsseite in Grad (x-z-Ebene) bei Flächen mit Reihen, sonst null.</summary>
    public double? Angle { get; set; }
    /// <summary>Feldfrucht aus OSM (crop=*) bei Äckern, sonst null.</summary>
    public string? Crop { get; set; }
}

/// <summary>Wasserlauf aus OSM (oberirdisch, außerhalb von Wasserflächen): Art (waterway=*), Breite (m), Punkte [x, z]
/// in Wegrichtung.</summary>
public sealed class WaterwayEntry
{
    public string Osm { get; set; } = "";
    public string Kind { get; set; } = "stream";
    public string? Name { get; set; }
    public double Width { get; set; } = 2;
    public List<double[]> Points { get; set; } = [];
}
