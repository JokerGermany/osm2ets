// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;

namespace Osm2Ets.Writer;

/// <summary>Zwischenformat von osm2ets (osm2ets/intermediate): Landschaft, Straßen und Kreuzungen.</summary>
public sealed class IntermediateFile
{
    public const string ExpectedFormat = "osm2ets/intermediate";
    public const int ExpectedVersion = 12;

    public string Format { get; set; } = "";
    public int Version { get; set; }
    public ProjectionInfo Projection { get; set; } = new();
    public TerrainGridEntry? TerrainGrid { get; set; }
    /// <summary>Straßentypen nach ihrem Namen (<see cref="RoadEntry.Type"/>).</summary>
    public Dictionary<string, RoadTypeEntry> RoadTypes { get; set; } = [];
    public List<RoadEntry> Roads { get; set; } = [];
    /// <summary>Kreuzungen als eigene Prefabs.</summary>
    public List<JunctionEntry> Junctions { get; set; } = [];
    public List<ForestEntry> Forests { get; set; } = [];
    public List<TreeRowEntry> TreeRows { get; set; } = [];
    public List<TreeEntry> Trees { get; set; } = [];
    /// <summary>Absperrungen und Ausstattung der Baustellen.</summary>
    public List<WorksEntry> Works { get; set; } = [];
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

    /// <summary>Höhe samt <see cref="Post"/>; außerhalb des Rasters NaN.</summary>
    public float HeightAt(float x, float z)
    {
        float h = RawAt(x, z);
        return Post is null || float.IsNaN(h) ? h : Post(x, z, h);
    }

    /// <summary>Bilineare Höhe des unberührten Geländes; außerhalb des Rasters NaN.</summary>
    public float RawAt(float x, float z)
    {
        double fx = (x - Origin[0]) / Cell, fz = (z - Origin[1]) / Cell;
        int i = (int)Math.Floor(fx), j = (int)Math.Floor(fz);
        if (i < 0 || j < 0 || i >= Nx - 1 || j >= Nz - 1) return float.NaN;
        float tx = (float)(fx - i), tz = (float)(fz - j);
        float h00 = Heights[j * Nx + i], h10 = Heights[j * Nx + i + 1];
        float h01 = Heights[(j + 1) * Nx + i], h11 = Heights[(j + 1) * Nx + i + 1];
        return (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
    }
}

/// <summary>Straßentyp: Vorlage des Spiels (road_look) mit ihrem Querschnitt, gemessen ab der Vorlagenlinie (m).</summary>
public sealed class RoadTypeEntry
{
    public string Template { get; set; } = "";
    /// <summary>Lage der Mitte der durchgehenden Spuren, nach rechts positiv.</summary>
    public double Centre { get; set; }
    /// <summary>Ränder der Fahrbahn links und rechts (beide positiv).</summary>
    public double Left { get; set; }
    public double Right { get; set; }
    /// <summary>Aussehen, Variante (Markierung) und Bankett der Vorlage.</summary>
    public string Surface { get; set; } = "";
    public string Variant { get; set; } = "";
    public string Shoulder { get; set; } = "";
    /// <summary>Breite des Banketts (m).</summary>
    public double Rim { get; set; } = 1;
    /// <summary>Belag einer Vorlage alter Bauart (road_material.sii).</summary>
    public string Material { get; set; } = "";
    /// <summary>Straßentyp auf Brücken, wenn die Vorlage keinen Überbau hat.</summary>
    public string Deck { get; set; } = "";
}

/// <summary>Woran eine Straße anschließt: Knoten einer Kreuzung oder eine Straße, in die sie ohne Kreuzung übergeht.</summary>
public sealed class RoadEndEntry
{
    public int? Junction { get; set; }
    public int Node { get; set; }
    public int? Road { get; set; }
    /// <summary>Fahrtrichtung dort [x, y, z].</summary>
    public double[]? Direction { get; set; }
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
    /// <summary>Straßentyp, Name in <see cref="IntermediateFile.RoadTypes"/>.</summary>
    public string Type { get; set; } = "";
    /// <summary>Anschlüsse am Anfang und am Ende (null: freies Ende).</summary>
    public RoadEndEntry? Start { get; set; }
    public RoadEndEntry? End { get; set; }
    /// <summary>OSM-Punkte [x, z], nur zur Kontrolle.</summary>
    public List<double[]> Points { get; set; } = [];
    /// <summary>Glatte Mitte der durchgehenden Spuren, gleichmäßig etwa alle 5 m [x, y, z].</summary>
    public List<double[]> Line { get; set; } = [];
    /// <summary>Brücken [von, bis] in Metern entlang <see cref="Line"/>.</summary>
    public List<double[]> Bridges { get; set; } = [];
    /// <summary>Wege, Gleise und Gewässer unter den Brücken.</summary>
    public List<CrossingEntry> Crossings { get; set; } = [];
    /// <summary>Unterführungen dieser Straße unter einer anderen.</summary>
    public List<TunnelEntry> Tunnels { get; set; } = [];
    /// <summary>In OSM für Kraftfahrzeuge gesperrt: kein KI-Verkehr, das Navi meidet sie.</summary>
    public bool Closed { get; set; }
    /// <summary>Hilfslinie einer Brücke oder eines Tunnels, deren Fahrbahn aus Prefabs besteht (osm2ets/spans.py): kommt nicht als Straße in die Karte.</summary>
    public bool Ghost { get; set; }
    /// <summary>So viel breiter als die Fahrbahn sind Überbau und Röhre einer Hilfslinie links und rechts (m), für Gehwege.</summary>
    public double[]? Beside { get; set; }
}

/// <summary>Teil einer Baustelle (osm2ets/works.py): Absperrung quer über die Straße oder Maschine, Material.</summary>
public sealed class WorksEntry
{
    public long Osm { get; set; }
    /// <summary>„barrier“ oder ein Eintrag aus <see cref="Osm2Ets.Writer.Works.Models"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Absperrung: linkes und rechtes Ende [x, y, z].</summary>
    public double[][] Line { get; set; } = [];
    public double[] Position { get; set; } = [];
    public double[] Direction { get; set; } = [];
}

/// <summary>Tunnel von <see cref="From"/> bis <see cref="To"/> (Meter entlang <see cref="RoadEntry.Line"/>, dort stehen die Portale).</summary>
public sealed class TunnelEntry
{
    public long Osm { get; set; }
    public double From { get; set; }
    public double To { get; set; }
    /// <summary>Lichte Höhe und mindestens vorhandene Überdeckung samt Decke (m).</summary>
    public double Clear { get; set; }
    public double Cover { get; set; }
}

/// <summary>Kreuzung als eigenes Prefab. Alle Punkte außer <see cref="Rim"/> gelten ab <see cref="Centre"/>, die Achsen sind die der Karte.</summary>
public sealed class JunctionEntry
{
    /// <summary>Kennung, auch der Name der Dateien.</summary>
    public string Name { get; set; } = "";
    public long[] Osm { get; set; } = [];
    /// <summary>Alle Straßen hier sind gesperrt.</summary>
    public bool Closed { get; set; }
    /// <summary>„bridge“ oder „tunnel“, wenn sie ganz darauf bzw. darin liegt: Dort formt sie kein Gelände.</summary>
    public string? Span { get; set; }
    public double[] Centre { get; set; } = [0, 0, 0];
    /// <summary>Knoten, nach dem das Spiel das Prefab ausrichtet; dort endet eine Straße oder schließt eine andere Kreuzung an.</summary>
    public int Origin { get; set; }
    /// <summary>Knoten an den Mündungen, im Uhrzeigersinn.</summary>
    public List<JunctionNodeEntry> Nodes { get; set; } = [];
    /// <summary>Außenkante des Banketts um die ganze Kreuzung [x, y, z] in Spielkoordinaten, im Uhrzeigersinn.</summary>
    public List<double[]> Rim { get; set; } = [];
    /// <summary>Netze: asphalt, gravel, earth, verge und earth_verge (Bankett), edge und gravel_edge (ausgefranster Rand), line (Linien), arrow (Abbiegepfeile, Haltlinien), walk, kerb und gutter (Gehweg, Bordstein, Rinne), crumble (Bruchkante des Asphalts), tracks (Schmutzspuren).</summary>
    public Dictionary<string, MeshEntry> Meshes { get; set; } = [];
    public List<JunctionCurveEntry> Curves { get; set; } = [];
    public List<LightEntry> Lights { get; set; } = [];
    /// <summary>Je Knoten die Kurven der Spuren hinein und hinaus, von links nach rechts.</summary>
    public List<JunctionLanesEntry> Lanes { get; set; } = [];
    public List<NavNodeEntry> NavNodes { get; set; } = [];
    /// <summary>Stellen, an denen sich Wege teilen, vereinen oder kreuzen: Kurve, Weg darauf, Radius, Merkmale.</summary>
    public List<double[]> Conflicts { get; set; } = [];
    public List<MapPointEntry> MapPoints { get; set; } = [];
}

/// <summary>Mündung: Knoten auf der Vorlagenlinie der Straße dahinter.</summary>
public sealed class JunctionNodeEntry
{
    public double[] Position { get; set; } = [0, 0, 0];
    /// <summary>Richtung in die Kreuzung hinein, Länge 1.</summary>
    public double[] Direction { get; set; } = [0, 0, 1];
    /// <summary>Straße, die hier beginnt oder endet.</summary>
    public int? Road { get; set; }
    /// <summary>Kreuzung und Knoten, die hier direkt anschließen.</summary>
    public int[]? Direct { get; set; }
    /// <summary>Freies Ende einer Straße aus Prefabs: Hier schließt nichts an.</summary>
    public bool Free { get; set; }
    /// <summary>Außenkante des Banketts von der rechten Seite dieses Knotens (hineinwärts gesehen) bis zum nächsten.</summary>
    public List<double[]> Terrain { get; set; } = [];
    /// <summary>Arme ohne Knoten, an denen das Gelände unterbrochen ist.</summary>
    public List<TerrainGapEntry> Gaps { get; set; } = [];
}

/// <summary>Lücke in der Geländekante: Nach dem Punkt <see cref="At"/> folgen zwei dicht hinter den Ecken der Mündung, dann geht die Kante weiter.</summary>
public sealed class TerrainGapEntry
{
    public int At { get; set; }
    /// <summary>Straße, die dort an die Fläche grenzt.</summary>
    public int? Road { get; set; }
}

/// <summary>Netz: je Punkt <see cref="Stride"/> Zahlen – x, y, z, u, v, beim Bankett dazu u und v des Streifens am Fahrbahnrand und seine Deckung (0…255), bei Schmutzspuren nur die Deckung, bei der Bruchkante und bei Erde und Schotter davor die Helligkeit.</summary>
public sealed class MeshEntry
{
    public float[] Vertices { get; set; } = [];
    public int Stride { get; set; } = 5;
    public int[] Triangles { get; set; } = [];

    /// <summary>Beim Bankett: je Dreieck der Knoten, zu dessen Gelände es gehört.</summary>
    public int[]? Nodes { get; set; }
}

/// <summary>Mast einer Ampel: Nummer (Signals.cs), Ort und Richtung der Fahrt dort.</summary>
public sealed class LightEntry
{
    public int Id { get; set; }
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [0, 0, 1];
}

/// <summary>Fahrlinie: Hermite-Kurve mit Tangenten von der Länge der Kurve.</summary>
public sealed class JunctionCurveEntry
{
    public double[] P0 { get; set; } = [0, 0, 0];
    public double[] D0 { get; set; } = [0, 0, 1];
    public double[] P1 { get; set; } = [0, 0, 0];
    public double[] D1 { get; set; } = [0, 0, 1];
    public double Length { get; set; }
    public int[] Next { get; set; } = [];
    public int[] Previous { get; set; } = [];
    /// <summary>Bitfelder: Knoten und Spuren am Ziel, Knoten und Spuren am Anfang.</summary>
    public int[] Leads { get; set; } = [0, 0, 0, 0];
    public int NavNode { get; set; }
    public int Blinker { get; set; }
    public int Priority { get; set; }
    /// <summary>Nummer der Ampel, an deren Haltlinie sie beginnt.</summary>
    public int? Light { get; set; }
}

public sealed class JunctionLanesEntry
{
    public int[] In { get; set; } = [];
    public int[] Out { get; set; } = [];
}

/// <summary>Knoten im Netz fürs Navi: physical (Knoten des Prefabs) oder lane (Spur hinein, Nummer der Kurve).</summary>
public sealed class NavNodeEntry
{
    public string Type { get; set; } = "physical";
    public int Index { get; set; }
    public List<NavConnectionEntry> Connections { get; set; } = [];
}

public sealed class NavConnectionEntry
{
    public int To { get; set; }
    public double Length { get; set; }
    public int[] Curves { get; set; } = [];
}

/// <summary>Punkt der Übersichtskarte.</summary>
public sealed class MapPointEntry
{
    public double[] Position { get; set; } = [0, 0, 0];
    /// <summary>Knoten, an dem der Punkt liegt.</summary>
    public int? Node { get; set; }
    /// <summary>Gehört zur Linie der Route.</summary>
    public bool Route { get; set; }
    public bool Oneway { get; set; }
    public int Bend { get; set; }
    public int[] Next { get; set; } = [];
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
