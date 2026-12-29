// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;

namespace Osm2Ets.Writer;

/// <summary>Zwischenformat von osm2ets (osm2ets/intermediate, Version 1).</summary>
public sealed class IntermediateFile
{
    public const string ExpectedFormat = "osm2ets/intermediate";
    public const int ExpectedVersion = 1;

    public string Format { get; set; } = "";
    public int Version { get; set; }
    public string? Generator { get; set; }
    public string? Profile { get; set; }
    public LodInfo? Lod { get; set; }
    public ProjectionInfo Projection { get; set; } = new();
    public List<RoadEntry> Roads { get; set; } = [];
    public List<JunctionEntry> Junctions { get; set; } = [];
    /// <summary>Optional: Geländeraster (nur mit Geländemodell erzeugt).</summary>
    public TerrainGridEntry? TerrainGrid { get; set; }
    /// <summary>Optional: Fahrbahnflächen aus OSM (area:highway), nur zur Lageprüfung.</summary>
    public List<AreaEntry> Areas { get; set; } = [];
    /// <summary>Optional: Gebäude nahe der Strecke (Rechteck, Art, Höhe) – der Writer setzt SCS-Modelle.</summary>
    public List<BuildingEntry> Buildings { get; set; } = [];
    public List<ForestEntry> Forests { get; set; } = [];
    public List<TreeRowEntry> TreeRows { get; set; } = [];
    public List<TreeEntry> Trees { get; set; } = [];
    /// <summary>Bodenbedeckung fürs Geländematerial (Gras, Wiese, Acker, Heide, Gebüsch, offener Boden).</summary>
    public List<LandcoverEntry> Landcover { get; set; } = [];
    /// <summary>Wasserflächen (Teiche, Becken, Seen, Schwimm- und Kneippbecken, Flussflächen).</summary>
    public List<WaterEntry> Water { get; set; } = [];
    /// <summary>Wasserläufe (waterway=* als Linien, Fließrichtung = Punktfolge).</summary>
    public List<WaterwayEntry> Waterways { get; set; } = [];
    /// <summary>Ortstafeln (traffic_sign=city_limit) als Punkte.</summary>
    public List<CityLimitEntry> CityLimits { get; set; } = [];
    /// <summary>Orte (place=city/town/village mit Namen) für die Städtenamen der Weltkarte.</summary>
    public List<PlaceEntry> Places { get; set; } = [];
    /// <summary>Waldwände nur so weit (Spielmeter) neben den Straßen der Karte (Profil: forests.near_m).</summary>
    public double ForestNearM { get; set; } = 300;
    /// <summary>Angebundene Firmenflächen (Gewerbe/Industrie/Handel mit Gebäude): der Writer setzt dort ein Depot.</summary>
    public List<CompanyEntry> Companies { get; set; } = [];
    /// <summary>Ebenerdige Parkplätze auf angebundenen Firmenflächen (Untergrund und Stellplätze: <see cref="CarParks"/>).</summary>
    public List<CarParkEntry> CarParks { get; set; } = [];
    /// <summary>Rastplätze (highway=rest_area) mit ihren Parkplätzen, Tischen und Bänken.</summary>
    public List<RestAreaEntry> RestAreas { get; set; } = [];
    /// <summary>Beschilderung: Vorfahrt achten/Stopp, Ausfahrten, Wegweiser (<see cref="Signage"/>).</summary>
    public SignsEntry Signs { get; set; } = new();
    /// <summary>Bushaltestellen, Laternen, Briefkästen, Wertstoffcontainer, Hydranten, Notrufsäulen (<see cref="Osm2Ets.Writer.StreetItems"/>).</summary>
    public List<StreetItemEntry> StreetItems { get; set; } = [];
    /// <summary>Fußwege an Kreisverkehren, die nicht selbst in der Karte liegen (<see cref="Osm2Ets.Writer.WalksBeside"/>).</summary>
    public List<RoundPathEntry> RoundPaths { get; set; } = [];
    /// <summary>Abbiege-Relationen (type=restriction, <see cref="Osm2Ets.Writer.TurnRules"/>).</summary>
    public List<TurnRestrictionEntry> TurnRestrictions { get; set; } = [];
    /// <summary>Mauern und Lärmschutzwände (<see cref="Osm2Ets.Writer.Walls"/>).</summary>
    public List<WallEntry> Walls { get; set; } = [];
    /// <summary>Tore und Schranken (<see cref="Osm2Ets.Writer.Gates"/>).</summary>
    public List<GateEntry> Gates { get; set; } = [];
    /// <summary>Fußball- und Hubschrauberlandeplätze, Laderampen (<see cref="Osm2Ets.Writer.Pitches"/>).</summary>
    public List<PitchEntry> Pitches { get; set; } = [];
    /// <summary>Bahnsteige neben den Gleisen der Karte (<see cref="Osm2Ets.Writer.Platforms"/>).</summary>
    public List<PlatformEntry> Platforms { get; set; } = [];
    /// <summary>Bahnübergänge mit Schranken, Licht und Andreaskreuz (<see cref="Osm2Ets.Writer.CrossingGuards"/>).</summary>
    public List<LevelCrossingEntry> LevelCrossings { get; set; } = [];
    public List<FuelRoofEntry> FuelRoofs { get; set; } = [];
    public List<LoadingDockEntry> LoadingDocks { get; set; } = [];
    /// <summary>Abbiegepfeile der Fahrstreifen (<see cref="Osm2Ets.Writer.TurnArrows"/>).</summary>
    public List<TurnEntry> TurnArrows { get; set; } = [];
    /// <summary>Grundstückszufahrten nahe der Strecke (gebaut wird, was man sieht: <see cref="Osm2Ets.Writer.Driveways"/>).</summary>
    public List<DrivewayEntry> Driveways { get; set; } = [];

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
            throw new InvalidDataException($"{path}: Formatversion {file.Version} wird nicht unterstützt (erwartet {ExpectedVersion})");
        return file;
    }
}

public sealed class LodInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class ProjectionInfo
{
    public string Crs { get; set; } = "";
    public double Scale { get; set; } = 1;
    public double VerticalScale { get; set; } = 1;
}

/// <summary>Ortstafel aus OSM: Punkt [x, z], Ortsname, OSM direction (forward/backward, meist null).</summary>
public sealed class CityLimitEntry
{
    public long Osm { get; set; }
    public string? Name { get; set; }
    public double[] Position { get; set; } = [0, 0];
    public string? Direction { get; set; }
    /// <summary>Art des Orts gleichen Namens (OSM place=city/town/village/…), sonst null.</summary>
    public string? Place { get; set; }
    public int? Population { get; set; }
    /// <summary>Lage dieses Orts [x, z] (place-Knoten), sonst null.</summary>
    public double[]? PlacePosition { get; set; }
    /// <summary>Außenringe von landuse=residential bis 300 m um die Tafel ([x, z]-Punkte).</summary>
    public List<List<double[]>> Residential { get; set; } = [];
    /// <summary>OSM-Wege (highway), auf denen der Tafel-Knoten liegt; leer = Knoten neben der Straße.</summary>
    public List<long> Ways { get; set; } = [];
    /// <summary>Außenringe bebauter Flächen (landuse=residential/commercial/retail/industrial), in denen die Tafel steht.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("built_up")] public List<List<double[]>> BuiltUp { get; set; } = [];
    /// <summary>Nur bei Tafeln ohne Namen: die nächsten Orte (bis 3 km).</summary>
    public List<NearPlace> NearPlaces { get; set; } = [];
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

/// <summary>Ort aus OSM (place=city/town/village) mit Namen, Punkt [x, z].</summary>
public sealed class PlaceEntry
{
    public long Osm { get; set; }
    public string Name { get; set; } = "";
    public string? Place { get; set; }
    public int? Population { get; set; }
    public double[] Position { get; set; } = [0, 0];
}

/// <summary>Ort (OSM place=*) in der Nähe einer Ortstafel.</summary>
public sealed class NearPlace
{
    public string Name { get; set; } = "";
    public string? Place { get; set; }
    public int? Population { get; set; }
    public double[] Position { get; set; } = [0, 0];
}

public sealed class EndInfo
{
    public string Kind { get; set; } = "";
    public long? OsmNode { get; set; }
    /// <summary>Straße geht in OSM auf befahrbaren Wegen weiter, die nicht in der Karte sind (oder Kartenrand).</summary>
    public bool Open { get; set; }
}

/// <summary>Gebäude (building=*) als kleinstes umschließendes Rechteck in Spielkoordinaten.</summary>
public sealed class BuildingEntry
{
    /// <summary>OSM-Objekt, z. B. "w123" (Weg) oder "r45" (Multipolygon).</summary>
    public string Osm { get; set; } = "";
    public string? Building { get; set; }
    /// <summary>Art: house, apartments, garage, shed, industrial, commercial, retail, farm, church, silo.</summary>
    public string Kind { get; set; } = "house";
    public string? Landuse { get; set; }
    /// <summary>Mitte [x, z].</summary>
    public double[] Center { get; set; } = [0, 0];
    /// <summary>Längere und kürzere Seite (Spielmeter).</summary>
    public double Length { get; set; }
    public double Width { get; set; }
    /// <summary>Richtung der Längsseite in Grad (x-z-Ebene, 0 = +x, 90 = +z).</summary>
    public double Angle { get; set; }
    public double Area { get; set; }
    /// <summary>Grundfläche / Rechteckfläche (1 = Rechteck).</summary>
    public double Fill { get; set; }
    /// <summary>Höhe (Spielmeter) aus height, sonst null.</summary>
    public double? Height { get; set; }
    /// <summary>Stockwerke aus building:levels, sonst null.</summary>
    public double? Levels { get; set; }
    /// <summary>Einheitsvektor [x, z] von der Mitte zur nächsten OSM-Straße (auch außerhalb der Karte),
    /// null, wenn keine nahe ist – dann zählt die nächste Fahrbahn der Karte.</summary>
    public double[]? Street { get; set; }
    /// <summary>Supermarkt: Das Rechteck ist sein Hauptkörper, passend zu den SCS-Supermärkten; mit der Lage [x, z] des Haupteingangs aus OSM.</summary>
    public bool Market { get; set; }
    public double[]? Entrance { get; set; }
    /// <summary>Autohaus: Das Rechteck ist sein Hauptkörper, passend zu den Autohaus-Modellen.</summary>
    public bool Dealer { get; set; }
    /// <summary>Shop einer Tankstelle.</summary>
    public bool FuelShop { get; set; }
    /// <summary>Supermarkt: Marke, sonst Name, für den Mast davor (nur am ersten Teil).</summary>
    public string? Brand { get; set; }
    /// <summary>Supermarkt: sein Grundstück (landuse) bis 20 m um das Gebäude, Ring [x, z]. Autohaus: der Hof bis zu seinen Parkplätzen.</summary>
    public List<double[]>? Site { get; set; }
}

/// <summary>Firmenfläche (landuse=commercial|industrial|retail mit Firmengebäude) in Spielkoordinaten [x, z]:
/// Namen/Marken (erst die Fläche, dann Gebäude und Punkte darin), Kategorie-Tags (Werte ";"-getrennt),
/// Firmengebäude [x, z, Fläche m², building], Weglänge der Zufahrt von der Strecke.</summary>
/// <summary>Parkplatz (amenity=parking, ebenerdig) auf einer Firmenfläche: Umriss [x, z], OSM-surface/access, Firmenfläche.</summary>
public sealed class DrivewayEntry
{
    public long OsmWay { get; set; }
    /// <summary>Linie [x, z].</summary>
    public List<double[]> Points { get; set; } = [];
    public string? Surface { get; set; }
    /// <summary>Weiter als visible_driveway_m von der Strecke entfernt: zählt bis zu dieser größeren Entfernung als sichtbar.</summary>
    public bool Far { get; set; }
}

public sealed class CarParkEntry
{
    public long OsmWay { get; set; }
    public long Company { get; set; }
    public List<double[]> Points { get; set; } = [];
    public string? Surface { get; set; }
    public string? Access { get; set; }
    /// <summary>Parkbucht an einer Straße: OSM parking=street_side, on_kerb, half_on_kerb oder layby; sonst null.</summary>
    public string? Parking { get; set; }
    /// <summary>Fahrgassen (OSM service=parking_aisle) auf der Fläche, je Linie [x, z].</summary>
    public List<List<double[]>> Aisles { get; set; } = [];
}

public sealed class RestAreaEntry
{
    public long OsmWay { get; set; }
    public string? Name { get; set; }
    public List<double[]> Points { get; set; } = [];
    public List<RestLotEntry> Parking { get; set; } = [];
    public List<RestItemEntry> Furniture { get; set; } = [];
}

/// <summary>Angaben zur Beschilderung aus OSM (pipeline: signs.py).</summary>
public sealed class SignsEntry
{
    public List<RightOfWayEntry> RightOfWay { get; set; } = [];
    /// <summary>„Vorfahrt“ (traffic_sign=DE:301); ohne Wege: Knoten neben der Straße.</summary>
    public List<RightOfWayEntry> Priority { get; set; } = [];
    public List<MotorwayExitEntry> MotorwayExits { get; set; } = [];
    public List<DestinationEntry> Destinations { get; set; } = [];
    public List<DistanceSignEntry> DistanceSigns { get; set; } = [];
    /// <summary>Standorte von Wegweisern (traffic_sign=destination auf der Straße) [x, z].</summary>
    public List<double[]> SignPosts { get; set; } = [];
}

/// <summary>highway=give_way/stop: Punkt auf der Straße, Fahrtrichtung [dx, dz] (null = unbekannt), OSM-Wege.</summary>
public sealed class RightOfWayEntry
{
    public long Osm { get; set; }
    public string Kind { get; set; } = "give_way";
    public double[] Position { get; set; } = [0, 0];
    public double[]? Heading { get; set; }
    public List<long> Ways { get; set; } = [];
}

/// <summary>Knoten, an dem eine Rampe von der Autobahn oder einer anderen Rampe abzweigt; Nummern und Namen aus
/// highway=motorway_junction (mehrere, wenn eine Abfahrt zu mehreren Ausfahrten führt), OSM-Wege, die ankommen und weiterführen.</summary>
public sealed class MotorwayExitEntry
{
    public long Osm { get; set; }
    public List<string> Ref { get; set; } = [];
    public List<string> Name { get; set; } = [];
    public double[] Position { get; set; } = [0, 0];
    public List<long> Arriving { get; set; } = [];
    public List<long> Leaving { get; set; } = [];
}

/// <summary>Wegweisung eines OSM-Wegs je Fahrtrichtung; Leaving: für die Fahrt von der Kreuzung weg, gleich in welcher Richtung.</summary>
public sealed class DestinationEntry
{
    public long Way { get; set; }
    public double[] Start { get; set; } = [0, 0];
    public double[] End { get; set; } = [0, 0];
    public List<string> Ref { get; set; } = [];
    public List<string> IntRef { get; set; } = [];
    public DestinationSide? Forward { get; set; }
    public DestinationSide? Backward { get; set; }
    public DestinationSide? Leaving { get; set; }
}

public sealed class DestinationSide
{
    public List<string> To { get; set; } = [];
    public List<string> Ref { get; set; } = [];
    public List<string> Colour { get; set; } = [];
    public List<string> Symbol { get; set; } = [];
    /// <summary>Je Fahrstreifen von links nach rechts.</summary>
    public List<DestinationLane> Lanes { get; set; } = [];
}

public sealed class DestinationLane
{
    /// <summary>Ziele in Gruppen (OSM trennt die Felder einer Tafel mit Unterstrichen).</summary>
    public List<List<string>> To { get; set; } = [];
    public List<string> Ref { get; set; } = [];
    public List<string> Colour { get; set; } = [];
    public List<string> Symbol { get; set; } = [];
}

/// <summary>Entfernungstafel (Relationen destination_sign mit distance).</summary>
public sealed class DistanceSignEntry
{
    public double[] Position { get; set; } = [0, 0];
    public double[]? Heading { get; set; }
    public long Way { get; set; }
    public List<string> Ref { get; set; } = [];
    public List<string> IntRef { get; set; } = [];
    public List<DistanceTarget> Targets { get; set; } = [];
}

public sealed class DistanceTarget
{
    public string Name { get; set; } = "";
    public double Km { get; set; }
}

/// <summary>Parkplatz auf einem Rastplatz; hgv, capacity, surface wie in OSM.</summary>
public sealed class RestLotEntry
{
    public long OsmWay { get; set; }
    public List<double[]> Points { get; set; } = [];
    public string? Hgv { get; set; }
    public string? Capacity { get; set; }
    public string? CapacityHgv { get; set; }
    public string? Surface { get; set; }
}

/// <summary>Tisch oder Bank (picnic_table, bench).</summary>
public sealed class RestItemEntry
{
    public long OsmNode { get; set; }
    public string Kind { get; set; } = "";
    public double[] Position { get; set; } = [0, 0];
}

public sealed class CompanyEntry
{
    public long OsmWay { get; set; }
    public string Landuse { get; set; } = "";
    public List<double[]> Points { get; set; } = [];
    public List<string> Names { get; set; } = [];
    /// <summary>Dieselben Namen je OSM-Objekt mit dessen Kategorie-Tags (Fläche, Gebäude nach Größe, Punkte).</summary>
    public List<NamedFeature> Named { get; set; } = [];
    public Dictionary<string, string> Tags { get; set; } = [];
    public double ReachM { get; set; }
    public List<CompanyBuilding> Buildings { get; set; } = [];
    /// <summary>Firmenfläche, in die eine Straße führt: man erreicht die Gebäude nur über sie – Depot und Hof nur
    /// an Straßen mindestens <see cref="Junctions.GateDepth"/> m auf der Fläche, keine neue Einmündung außen.</summary>
    public bool Gated { get; set; }
    /// <summary>OSM-Wege, die von draußen angebunden in die Fläche führen (nur Firmenflächen, zur Info).</summary>
    public List<long> Entrances { get; set; } = [];
}

/// <summary>Benanntes OSM-Objekt einer Firmenfläche: Marke, Betreiber, Name, Kategorie-Tags und Herkunft
/// ("area" = die Fläche selbst, "building", "poi").</summary>
public sealed class NamedFeature
{
    public string? Brand { get; set; }
    public string? Operator { get; set; }
    public string? Name { get; set; }
    public string Source { get; set; } = "";
    public Dictionary<string, string> Tags { get; set; } = [];
}

public sealed class CompanyBuilding
{
    public double[] Center { get; set; } = [0, 0];
    public double Area { get; set; }
    public string Building { get; set; } = "yes";
}

/// <summary>Fahrbahnfläche (area:highway=…) als Umriss in Spielkoordinaten [x, z].</summary>
public sealed class AreaEntry
{
    public long OsmWay { get; set; }
    public string Kind { get; set; } = "";
    public List<double[]> Points { get; set; } = [];
}

public sealed class RoadEntry
{
    public string Id { get; set; } = "";
    public int Chain { get; set; }
    public int Piece { get; set; }
    public string Role { get; set; } = "";
    public bool Closed { get; set; }
    public EndInfo? Start { get; set; }
    public EndInfo? End { get; set; }
    public double LengthM { get; set; }
    public List<double[]> Points { get; set; } = [];
    public List<RunEntry> Runs { get; set; } = [];
}

public sealed class RunEntry
{
    public int From { get; set; }
    public int To { get; set; }
    public string Highway { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Oneway { get; set; }
    public int? Lanes { get; set; }
    /// <summary>Spurzahl laut OSM beim Einlesen (Lanes kann der Writer später ändern).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int? OsmLanes { get; set; }
    /// <summary>Vom Writer gesetzt: Stück mit Sperrfläche in der Mitte (Arm gegenüber der Abbiegespur einer
    /// Einmündung). Die Zuordnung "hatched" ersetzt dann den Straßentyp; Rolle und übrige Regeln bleiben.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Hatched { get; set; }
    /// <summary>Vom Writer gesetzt: schmal gebautes Sichtstück (Zuordnung "narrow") – Wohn- und Nebenstraßen ohne Markierung
    /// (<see cref="Driveways.NarrowMinor"/>) und Straßen an Kreuzungen, an denen nur eine kleine passt.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Narrow { get; set; }
    /// <summary>Einspurige Einbahnstraße an einem Prefab-Arm mit der Spur links der Knotenlinie (vom Writer gesetzt, siehe TurnRules).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool ExitLane { get; set; }
    /// <summary>Hilfsverweis beim Aufteilen (nicht gespeichert).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public object? Tag { get; set; }
    public bool Bridge { get; set; }
    public bool Tunnel { get; set; }
    public int Layer { get; set; }
    public string? Ref { get; set; }
    public string? Maxspeed { get; set; }
    /// <summary>OSM service=* (parking_aisle, driveway, …), sonst null.</summary>
    public string? Service { get; set; }
    /// <summary>OSM surface=* (nur bei highway=track; Fuß- und Radwege auf Erde oder Gras: "ground"), sonst null.</summary>
    public string? Surface { get; set; }
    /// <summary>Trampelpfad (OSM informal=yes, ohne befestigte Oberfläche; nur bei Fuß- und Radwegen).</summary>
    public bool? Informal { get; set; }
    /// <summary>Durchfahrtshöhe laut OSM maxheight=* (m), sonst null.</summary>
    public double? Maxheight { get; set; }
    /// <summary>Fahrbahnmarkierungen nach OSM lane_markings=*, sonst nach lanes und Klasse; null = unbekannt oder keine Straße.</summary>
    public bool? Markings { get; set; }
    /// <summary>OSM overtaking=no: "no", sonst null.</summary>
    public string? Overtaking { get; set; }
    /// <summary>Teil eines Kreisverkehrs (OSM junction=roundabout/circular), sonst null.</summary>
    public bool? Roundabout { get; set; }
    /// <summary>Kfz-Zugang gesperrt: "private" oder "no" (nur in L5 enthalten), sonst null.</summary>
    public string? Access { get; set; }
    /// <summary>OSM shoulder=* (yes, both, left, right, no), sonst null.</summary>
    public string? Shoulder { get; set; }
    /// <summary>Gehweg nach OSM sidewalk=* (left, right, both – in Richtung der Straßenlinie), sonst null.</summary>
    public string? Sidewalk { get; set; }
    /// <summary>OSM width=* in Metern, sonst null.</summary>
    public double? Width { get; set; }
    /// <summary>OSM lanes:forward (in Richtung der Straßenlinie).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("lanes_forward")] public int? LanesForward { get; set; }
    /// <summary>OSM lanes:backward (gegen die Richtung der Straßenlinie).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("lanes_backward")] public int? LanesBackward { get; set; }
    /// <summary>Tempolimit in Richtung der Straßenlinie (km/h) nach OSM maxspeed / maxspeed:forward|backward;
    /// 0 = keine ausgeschilderte Begrenzung (none, Regelgeschwindigkeit außerorts/Autobahn), null = unbekannt.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("speed_forward")] public int? SpeedForward { get; set; }
    /// <summary>Tempolimit gegen die Richtung der Straßenlinie (wie <see cref="SpeedForward"/>).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("speed_backward")] public int? SpeedBackward { get; set; }
    public List<long> OsmWays { get; set; } = [];
    /// <summary>Feldweg, der als Seitenarm einer Feldweg-Einmündung angeschlossen wird (Writer, nicht aus der Pipeline).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool FieldArm { get; set; }

    /// <summary>Kopie mit anderen Grenzen (gleiche Attribute).</summary>
    public RunEntry Span(int from, int to)
    {
        var c = (RunEntry)MemberwiseClone();
        c.From = from; c.To = to;
        return c;
    }

    /// <summary>Richtungsabhängige Angaben tauschen (Straßenlinie umgedreht): Spuren und Tempolimit je Richtung.</summary>
    public void SwapDirections()
    {
        (LanesForward, LanesBackward) = (LanesBackward, LanesForward);
        (SpeedForward, SpeedBackward) = (SpeedBackward, SpeedForward);
    }
}

public sealed class JunctionEntry
{
    public int Id { get; set; }
    public long OsmNode { get; set; }
    public string Kind { get; set; } = "";
    public int Degree { get; set; }
    public double[] Position { get; set; } = [];
}

public sealed class TerrainGridEntry
{
    public double[] Origin { get; set; } = [0, 0];   // x, z der ersten Rasterzelle
    public double Cell { get; set; }
    public int Nx { get; set; }
    public int Nz { get; set; }
    public float[] Heights { get; set; } = [];        // zeilenweise: z, dann x

    /// <summary>Nachbearbeitung jeder abgefragten Höhe (x, z, h) → h, z. B. Obergrenze unter
    /// Brücken (<see cref="Underpasses"/>); nicht Teil des Zwischenformats.</summary>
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
