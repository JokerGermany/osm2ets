// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Zuordnung OSM-Attribute → ETS2-Straßentyp. Wird aus einer JSONC-Datei gelesen
/// (Kommentare mit // erlaubt).
/// </summary>
public sealed class MappingConfig
{
    public StyleSpec Default { get; set; } = new();
    public List<RuleSpec> Rules { get; set; } = [];
    /// <summary>Farben der Tankstellen-Marken (Dach und Mast, FuelBrand.cs).</summary>
    public List<FuelBrandSpec>? FuelBrands { get; set; }
    /// <summary>Überschreibt Werte auf Brücken (z. B. kein Gelände).</summary>
    public StyleSpec? Bridge { get; set; }
    /// <summary>Überschreibt Werte in Tunneln.</summary>
    public StyleSpec? Tunnel { get; set; }
    /// <summary>Überschreibt Werte auf Wegen ohne Kfz-Zugang (access=private|no), zusätzlich zur Regel.</summary>
    public StyleSpec? Restricted { get; set; }
    /// <summary>Seitenstreifen nach OSM shoulder=* (Schlüssel: Tag-Wert), außer für die Klassen in ShoulderSkip.</summary>
    public Dictionary<string, StyleSpec>? Shoulder { get; set; }
    public List<string>? ShoulderSkip { get; set; }
    /// <summary>Gehweg nach OSM sidewalk=* (Schlüssel: left, right, both), außer für die Klassen in ShoulderSkip;
    /// nach dem Seitenstreifen angewandt (Gehweg hat Vorrang).</summary>
    public Dictionary<string, StyleSpec>? Sidewalk { get; set; }
    /// <summary>Überschreibt Werte auf Sichtstücken (Rolle "visible": Straßen höherer Stufen, die man von der
    /// Strecke aus sieht – nur ein Stück davon, mit offenem Ende), zusätzlich zur Regel.</summary>
    public StyleSpec? Visible { get; set; }
    /// <summary>Überschreibt Werte auf Stücken mit Sperrfläche in der Mitte (vom Writer gesetzt, siehe
    /// RunEntry.Hatched), zusätzlich zur Regel.</summary>
    public StyleSpec? Hatched { get; set; }
    /// <summary>Überschreibt Werte auf schmal gebauten Sichtstücken (vom Writer gesetzt, siehe RunEntry.Narrow).</summary>
    public StyleSpec? Narrow { get; set; }
    /// <summary>Überschreibt Werte einspuriger Einbahnstraßen an den Prefabs von <see cref="TurnRules"/> (siehe RunEntry.ExitLane).</summary>
    public StyleSpec? ExitLane { get; set; }
    /// <summary>Fahrbahnmarkierung (Variante der Straßenvorlage) je Straßentyp, siehe <see cref="Osm2Ets.Writer.Markings"/>.</summary>
    public Dictionary<string, MarkingSpec>? Markings { get; set; }
    /// <summary>Brückenkörper für Paare paralleler Autobahnbrücken über Straßen (siehe BridgeBodies).</summary>
    public BridgeBodySpec? BridgeBody { get; set; }
    /// <summary>Brückenkörper je Straßentyp für alle übrigen Brücken ("*" = alle anderen Typen).</summary>
    public Dictionary<string, BridgeBodyType>? BridgeBodies { get; set; }
    /// <summary>Stützen unter allen Körpern mit <see cref="BridgeBodyType.PillarAt"/>.</summary>
    public BridgePillar? BridgePillar { get; set; }
    public MapSpec Map { get; set; } = new();
    /// <summary>Städtenamen auf der Weltkarte (siehe <see cref="Cities"/>); null = keine.</summary>
    public CitySpec? Cities { get; set; }
    /// <summary>Tempolimit-Schilder nach OSM maxspeed (siehe <see cref="SpeedLimits"/>); null = keine.</summary>
    public SpeedLimitSpec? SpeedLimits { get; set; }
    /// <summary>Schilder an Kreuzungen und Ausfahrten (siehe <see cref="Signage"/>); null = keine.</summary>
    public SignSpec? Signs { get; set; }
    /// <summary>Modelle für Bushaltestellen, Laternen, Briefkästen usw. aus OSM (siehe <see cref="Osm2Ets.Writer.StreetItems"/>); eine fehlende Art wird nicht gesetzt.</summary>
    public Dictionary<string, StreetItemSpec>? StreetItems { get; set; }
    /// <summary>Kurvenmodelle für Mauern (barrier=wall): noise_barrier, concrete, stone (siehe <see cref="Osm2Ets.Writer.Walls"/>); eine fehlende Art wird nicht gesetzt.</summary>
    public Dictionary<string, WallSpec>? Walls { get; set; }
    /// <summary>Tore und Schranken: gate, lift_gate (geschlossen), gate_open, lift_gate_open (auf befahrbaren Straßen), full-height_turnstile (im Zaun und auf Fußwegen), siehe <see cref="Osm2Ets.Writer.Gates"/>; eine fehlende Art wird nicht gesetzt.</summary>
    public Dictionary<string, GateSpec>? Gates { get; set; }
    /// <summary>Modelle für Fußballplätze (soccer) und Hubschrauberlandeplätze (helipad), je Art mehrere Größen (siehe <see cref="Osm2Ets.Writer.Pitches"/>);
    /// eine fehlende Art wird nicht gesetzt.</summary>
    public Dictionary<string, List<PitchSpec>>? Pitches { get; set; }
    /// <summary>Bahnsteige (siehe <see cref="Osm2Ets.Writer.Platforms"/>); null = keine.</summary>
    public PlatformSpec? Platforms { get; set; }
    /// <summary>Schranken an Bahnübergängen ohne eigene (siehe <see cref="Osm2Ets.Writer.CrossingGuards"/>); null = keine.</summary>
    public CrossingGuardSpec? LevelCrossings { get; set; }
    /// <summary>Richtungspfeile nach OSM turn:lanes (siehe <see cref="Osm2Ets.Writer.TurnArrows"/>); null = keine.</summary>
    public TurnArrowSpec? TurnArrows { get; set; }

    // Strenger als beim Zwischenformat: unbekannte Felder (Tippfehler) sind Fehler.
    private static readonly JsonSerializerOptions StrictOptions = new(IntermediateFile.JsonOptions)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static MappingConfig Load(string path)
    {
        var text = File.ReadAllText(path);
        MappingConfig? cfg;
        try { cfg = JsonSerializer.Deserialize<MappingConfig>(text, StrictOptions); }
        catch (JsonException ex) { throw new InvalidDataException($"{path}: {ex.Message}", ex); }
        if (cfg is null)
            throw new InvalidDataException($"{path}: leere Zuordnung");
        cfg.Validate(path);
        foreach (var (_, body) in cfg.BridgeBodies ?? [])
            foreach (var b in new[] { body, body.Sidewalk })
                if (b is { Pillar: null, PillarAt: { } at }) b.Pillar = cfg.BridgePillar?.Under(at);
        return cfg;
    }

    public void Validate(string source)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(Default.RoadType))
            errors.Add("default.road_type fehlt");
        Default.Validate("default", errors);
        for (int i = 0; i < Rules.Count; i++)
        {
            var r = Rules[i];
            var name = $"rules[{i}]" + (r.Name is null ? "" : $" ({r.Name})");
            r.Validate(name, errors);
            if (r.Match is null)
                errors.Add($"{name}: match fehlt");
            else
                r.Match.Validate(name, errors);
        }
        Bridge?.Validate("bridge", errors);
        Tunnel?.Validate("tunnel", errors);
        Restricted?.Validate("restricted", errors);
        if (Shoulder is not null) foreach (var (k, v) in Shoulder) v.Validate($"shoulder.{k}", errors);
        if (Sidewalk is not null) foreach (var (k, v) in Sidewalk) v.Validate($"sidewalk.{k}", errors);
        Visible?.Validate("visible", errors);
        Hatched?.Validate("hatched", errors);
        Narrow?.Validate("narrow", errors);
        ExitLane?.Validate("exit_lane", errors);
        foreach (var (type, m) in Markings ?? []) m.Validate($"markings.{type}", errors);
        BridgeBody?.Validate("bridge_body", errors);
        BridgePillar?.Validate("bridge_pillar", errors);
        foreach (var (type, b) in BridgeBodies ?? [])
            b.Validate($"bridge_bodies.{type}", errors);
        SpeedLimits?.Validate("speed_limits", errors);
        Signs?.Validate("signs", errors);
        foreach (var (kind, gate) in Gates ?? []) gate.Validate($"gates.{kind}", errors);
        foreach (var (kind, wall) in Walls ?? []) wall.Validate($"walls.{kind}", errors);
        foreach (var (kind, sizes) in Pitches ?? []) for (int i = 0; i < sizes.Count; i++) sizes[i].Validate($"pitches.{kind}[{i}]", errors);
        foreach (var (kind, item) in StreetItems ?? []) item.Validate($"street_items.{kind}", errors);
        Platforms?.Validate("platforms", errors);
        LevelCrossings?.Validate("level_crossings", errors);
        TurnArrows?.Validate("turn_arrows", errors);
        Cities?.Validate("cities", errors);
        if (errors.Count > 0)
            throw new InvalidDataException($"{source}:\n  " + string.Join("\n  ", errors));
    }

    public const string VisibleRole = "visible";

    /// <summary>Brückenkörper für ein Brückenstück dieses Stils (Typ, sonst "*"), oder null.</summary>
    public BridgeBodyType? BodyFor(ResolvedStyle style)
    {
        if (BridgeBodies is null) return null;
        if (!BridgeBodies.TryGetValue(style.RoadType, out var b) && !BridgeBodies.TryGetValue("*", out b)) return null;
        if (b.Railing.Length == 0) return null;
        if (b.MaxWidth is float w && style.Width > w) return null;
        if (b.Sidewalk is { Railing.Length: > 0 } sw && b.SidewalkEdges is { } se &&
            (style.Right?.LeftEdge is { } le && se.Contains(le) || style.Right?.RightEdge is { } re && se.Contains(re))) return sw;
        return b;
    }

    /// <summary>Bestimmt den Stil für ein Straßenstück mit den Attributen des Laufs (gleiche Attribute: einmal bestimmt).</summary>
    public ResolvedStyle Resolve(RunEntry run)
    {
        var key = ((run.Highway, run.Role, run.Oneway, run.Bridge, run.Tunnel, run.Lanes, run.LanesForward),
                   (run.LanesBackward, run.Width, run.Ref, run.Service, run.Surface, run.Access, run.Shoulder), (run.Sidewalk, run.Hatched, (run.Narrow, run.ExitLane), run.Informal));
        if (!resolved.TryGetValue(key, out var s)) resolved[key] = s = Find(run);
        return s;
    }
    private readonly Dictionary<((string, string, bool, bool, bool, int?, int?), (int?, double?, string?, string?, string?, string?, string?), (string?, bool, (bool, bool), bool?)), ResolvedStyle> resolved = [];

    private ResolvedStyle Find(RunEntry run)
    {
        var style = Default.ToResolved(null);
        foreach (var rule in Rules)
        {
            if (rule.Match!.Matches(run))
            {
                style = rule.ToResolved(style);
                break;
            }
        }
        if (run.Hatched && Hatched is not null)
            style = Hatched.ToResolved(style);
        if (run.Narrow && Narrow is not null)
            style = Narrow.ToResolved(style);
        if (run.ExitLane && ExitLane is not null)
            style = ExitLane.ToResolved(style);
        if (run.Bridge && Bridge is not null)
            style = Bridge.ToResolved(style);
        else if (run.Tunnel && Tunnel is not null)
            style = Tunnel.ToResolved(style);
        if (run.Access is not null && Restricted is not null)
            style = Restricted.ToResolved(style);
        if (run.Shoulder is { } sh && Shoulder is not null && Shoulder.TryGetValue(sh, out var shs)
            && !(ShoulderSkip?.Contains(run.Highway) ?? false))
            style = shs.ToResolved(style);
        if (run.Sidewalk is { } sw && Sidewalk is not null && Sidewalk.TryGetValue(sw, out var sws)
            && !(ShoulderSkip?.Contains(run.Highway) ?? false))
            style = sws.ToResolved(style);
        if (run.Role == VisibleRole && Visible is not null)
            style = Visible.ToResolved(style);
        return style;
    }
}

/// <summary>Städte der Weltkarte: Stadtflächen (CityArea) und eigene Stadt-Definitionen (def/city.&lt;karte&gt;.sii).</summary>
public sealed class CitySpec
{
    /// <summary>Land der Städte (Token aus /def/country.sii, z. B. germany).</summary>
    public string Country { get; set; } = "germany";
    /// <summary>Vorsilbe der Stadt-Token (höchstens 12 Zeichen gesamt) – kein Zusammenstoß mit SCS-Städten.</summary>
    public string Prefix { get; set; } = "o2_";
    /// <summary>Nur Orte höchstens so weit (m) von einer Straße der Karte (Navi-Netz).</summary>
    public float NearRoad { get; set; } = 400f;
    /// <summary>Größere Orte reichen weiter: Grenze mindestens so viele m je Wurzel der Einwohnerzahl (OSM population), höchstens <see cref="MaxNearRoad"/>.</summary>
    public float NearRoadPopulation { get; set; } = 10f;
    public const float MaxNearRoad = 3000f;
    public float Reach(int? population) => MathF.Max(NearRoad, MathF.Min(MaxNearRoad, NearRoadPopulation * MathF.Sqrt(Math.Max(0, population ?? 0))));
    /// <summary>Seitenlänge der Stadtfläche (m) je Ortsart; fehlende Art = kein Stadtname.</summary>
    public Dictionary<string, float> Size { get; set; } = new() { ["city"] = 2000, ["town"] = 1000, ["village"] = 400 };
    /// <summary>Einwohner ohne OSM population je Ortsart.</summary>
    public Dictionary<string, int> Population { get; set; } = new() { ["city"] = 50000, ["town"] = 10000, ["village"] = 800 };

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Country, $"{name}.country", errors);
        if (Prefix.Length > 6 || !Token.IsValidToken(Prefix)) errors.Add($"{name}.prefix: höchstens 6 Zeichen aus a–z, 0–9, _");
        if (NearRoadPopulation is < 0 or > 100) errors.Add($"{name}.near_road_population: 0–100 erwartet");
        if (NearRoad is < 0 or > 5000) errors.Add($"{name}.near_road: 0–5000 erwartet");
    }
}

/// <summary>Tempolimit-Schilder: Schildmodell (sign.sii, mit traffic_rule) je km/h, "end" = Ende der Begrenzung.</summary>
public sealed class SpeedLimitSpec
{
    public Dictionary<string, string> Signs { get; set; } = [];
    /// <summary>Schild „Durchfahrt verboten“ (Zeichen 250) am Anfang von Wegen mit access=no/private; null = keins.</summary>
    public string? NoThroughTraffic { get; set; }
    /// <summary>Abstand des Schilds vom Modellrand der Straße (m).</summary>
    public float Clearance { get; set; } = 0.8f;
    /// <summary>Abstand hinter einem Prefab bzw. Straßenanfang (m).</summary>
    public float AfterJunction { get; set; } = 15f;
    /// <summary>Nach jedem Prefab wiederholen (sonst nur an Wechseln).</summary>
    public bool RepeatAfterJunctions { get; set; } = true;
    /// <summary>Einbahn-Fahrbahnen ab so vielen Spuren: zweites Schild links.</summary>
    public int LeftMinLanes { get; set; } = 2;
    public ushort ViewDistance { get; set; } = 400;
    /// <summary>Ortstafel Anfang/Ende (traffic_rule city_start/city_end); null = keine Ortstafeln.</summary>
    public string? CityStart { get; set; }
    public string? CityEnd { get; set; }
    /// <summary>Schildvorlagen (/def/sign/templates.sii) der Ortstafeln für den Ortsnamen; null = ohne Vorlage
    /// (leere Tafel). Belegung der Textfelder wie in der SCS-Karte (Vorlage de_city_small[_exit]).</summary>
    public string? CityStartTemplate { get; set; }
    public string? CityEndTemplate { get; set; }
    /// <summary>So weit (m) darf die Ortstafel neben der Straßenlinie liegen.</summary>
    public float CitySnap { get; set; } = 25f;
    /// <summary>Gebiet „innerorts“ als Verkehrsfläche ([context][urban]) zwischen den Ortstafeln, Regel je
    /// Ortsart (OSM place): Dorf bzw. ohne Angabe, Stadt (town/city), Großstadt (ab urban_xl_population Einw.).
    /// Leer = keine Flächen.</summary>
    public string? UrbanVillage { get; set; }
    public string? UrbanCity { get; set; }
    public string? UrbanXl { get; set; }
    public int UrbanXlPopulation { get; set; } = 500000;

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(CityStart, $"{name}.city_start", errors);
        StyleSpec.CheckToken(CityEnd, $"{name}.city_end", errors);
        StyleSpec.CheckToken(UrbanVillage, $"{name}.urban_village", errors);
        if (CityStartTemplate is { } t1 && !t1.StartsWith("sign_templ.")) errors.Add($"{name}.city_start_template: sign_templ.… erwartet");
        if (CityEndTemplate is { } t2 && !t2.StartsWith("sign_templ.")) errors.Add($"{name}.city_end_template: sign_templ.… erwartet");
        StyleSpec.CheckToken(UrbanCity, $"{name}.urban_city", errors);
        StyleSpec.CheckToken(UrbanXl, $"{name}.urban_xl", errors);
        foreach (var (k, v) in Signs)
        {
            if (k != "end" && !int.TryParse(k, out _)) errors.Add($"{name}.signs: Schlüssel '{k}' (km/h oder end) erwartet");
            StyleSpec.CheckToken(v, $"{name}.signs.{k}", errors);
        }
        if (Clearance is < 0 or > 10) errors.Add($"{name}.clearance: 0–10 erwartet");
        if (AfterJunction is < 0 or > 200) errors.Add($"{name}.after_junction: 0–200 erwartet");
    }
}

/// <summary>Schilder an Kreuzungen und Ausfahrten: sign_model-Token, null = dieses Schild nicht setzen. Tafeln mit Text haben
/// feste Vorlagen (<see cref="SignBoard"/>).</summary>
public sealed class SignSpec
{
    /// <summary>„Vorfahrt achten“ (Zeichen 205), Stopp (206), „Vorfahrt“ (301), „Einfahrt verboten“ (267).</summary>
    public string? GiveWay { get; set; }
    public string? Stop { get; set; }
    public string? Priority { get; set; }
    /// <summary>„Vorfahrtstraße“ (306) für die Zufahrten mit Vorfahrt: innerorts vor, außerorts hinter der Kreuzung.</summary>
    public string? PriorityRoad { get; set; }
    public string? NoEntry { get; set; }
    /// <summary>Durchfahrtshöhe (Zeichen 265) vor Brücken mit maxheight unter <see cref="Headroom.Min"/>: Vorsilbe der eigenen Schilder
    /// (<see cref="HeightSignModel"/>), dahinter kommt die Höhe in Dezimetern.</summary>
    public string? MaxHeight { get; set; }
    /// <summary>„Autobahn“ und „Ende der Autobahn“ (Zeichen 330.1/330.2) an Anschlussstellen.</summary>
    public string? MotorwayStart { get; set; }
    public string? MotorwayEnd { get; set; }
    /// <summary>Baken vor Ausfahrten (Zeichen 450): 100, 200, 300 m.</summary>
    public List<string> Countdown { get; set; } = [];
    /// <summary>„Ausfahrt“ auf der Trenninsel (Zeichen 333).</summary>
    public string? Gore { get; set; }
    /// <summary>Vorfahrt auch nach der Straßenklasse ableiten, wo OSM weder give_way noch stop hat (Vorgabe: nur nach OSM).</summary>
    public bool Derive { get; set; }
    /// <summary>Abstand kleiner Schilder vom Modellrand der Straße (m).</summary>
    public float Clearance { get; set; } = 1f;
    public ushort ViewDistance { get; set; } = 400;
    /// <summary>Sichtweite der Tafeln an Autobahnen.</summary>
    public ushort BoardViewDistance { get; set; } = 950;

    internal void Validate(string name, List<string> errors)
    {
        foreach (var (k, v) in new[] { ("give_way", GiveWay), ("stop", Stop), ("priority", Priority), ("priority_road", PriorityRoad), ("no_entry", NoEntry), ("max_height", MaxHeight is { } mh ? mh + "38" : null), ("motorway_start", MotorwayStart), ("motorway_end", MotorwayEnd), ("gore", Gore) })
            StyleSpec.CheckToken(v, $"{name}.{k}", errors);
        for (int i = 0; i < Countdown.Count; i++) StyleSpec.CheckToken(Countdown[i], $"{name}.countdown[{i}]", errors);
        if (Clearance is < 0 or > 10) errors.Add($"{name}.clearance: 0–10 erwartet");
    }
}

/// <summary>Geländer einer Brücke (Railing-Token) und Versatz ab der Straßenlinie (m).</summary>
public sealed class BridgeRail
{
    public string Model { get; set; } = "";
    public float Offset { get; set; }
}

/// <summary>Stützen einer Brücke (Schildmodell der Kategorie „Pillar“), Maße in m.</summary>
public sealed class BridgePillar
{
    public string Model { get; set; } = "";
    /// <summary>Längeres Modell, wenn die Fahrbahn mehr als <see cref="MaxHeight"/> über dem Boden liegt.</summary>
    public string? Tall { get; set; }
    public float MaxHeight { get; set; } = 12f;
    /// <summary>Höhe des Stützenknotens über der Fahrbahn.</summary>
    public float Height { get; set; }
    /// <summary>So weit liegt der Stützenkopf (ohne Lager) unter dem Stützenknoten.</summary>
    public float Top { get; set; } = 1.6f;
    /// <summary>Ausdehnung quer zur Brücke und längs.</summary>
    public float Width { get; set; } = 5.4f;
    public float Depth { get; set; } = 1.4f;
    /// <summary>Platz bis zum Modellrand der unteren Straßen.</summary>
    public float Clear { get; set; } = 1f;
    /// <summary>Weitere Stützen, wo ein Feld länger wäre.</summary>
    public float MaxSpan { get; set; } = 40f;
    /// <summary>Wie <see cref="MaxSpan"/> für hohe Brücken (mit <see cref="Tall"/>).</summary>
    public float? TallSpan { get; set; }
    /// <summary>Kürzere Brücken bekommen keine Stützen.</summary>
    public float MinLength { get; set; }
    /// <summary>So nah am Brückenende steht keine Stütze; dort trägt der Damm.</summary>
    public float MinEnd { get; set; } = 3f;
    /// <summary>Lage der Stützen einer Achse quer zur Brücke, ab der Straßenlinie, rechts positiv.</summary>
    public List<float> At { get; set; } = [0];
    public ushort ViewDistance { get; set; } = 400;
    /// <summary>Sichtweite der Stützen hoher Brücken.</summary>
    public ushort TallViewDistance { get; set; } = 1400;

    internal BridgePillar Under(List<float> at) { var p = (BridgePillar)MemberwiseClone(); p.At = at; return p; }

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Model, $"{name}.model", errors);
        StyleSpec.CheckToken(Tall, $"{name}.tall", errors);
        if (Width <= 0 || Depth <= 0) errors.Add($"{name}: width und depth größer 0 erwartet");
        if (MaxSpan < 5 || TallSpan < 5) errors.Add($"{name}.max_span, tall_span: mindestens 5 erwartet");
        if (At.Count == 0 || At.Any(a => a is < -20 or > 20)) errors.Add($"{name}.at: eine oder mehrere Lagen in −20–20 erwartet");
    }
}

/// <summary>Brückenkörper (Railing mit Überbau, Widerlagern, Brüstung) für einen Straßentyp.</summary>
public sealed class BridgeBodyType
{
    /// <summary>Railing-Token; leer = ohne Körper.</summary>
    public string Railing { get; set; } = "";
    /// <summary>Straßenseite, an der das Railing sitzt (das Modell ist zur Außenseite hin gespiegelt).</summary>
    public string Side { get; set; } = "left";
    /// <summary>Versatz ab der Straßenlinie (m).</summary>
    public float Offset { get; set; }
    /// <summary>Nur für Straßen bis zu dieser Modellbreite (m), z. B. weil die Brüstungen sonst auf der Fahrbahn stünden.</summary>
    public float? MaxWidth { get; set; }
    /// <summary>Das Modell hat eigene Brüstungen: kein zusätzliches Geländer.</summary>
    public bool Parapet { get; set; } = true;
    /// <summary>Weiteste seitliche Ausdehnung des Modells ab der Straßenlinie (m); bestimmt, wie weit
    /// eine schräg unterquerende Straße an den Brückenkanten seitlich wandert. Fehlt sie: Modellrand
    /// der Straße + 1,5 m.</summary>
    public float? HalfWidth { get; set; }
    /// <summary>Unterkante des Körpers unter der Fahrbahn (m), für die Durchfahrtshöhe (<see cref="Headroom"/>).</summary>
    public float Depth { get; set; } = 1.58f;
    /// <summary>Straßenrand (Token), der die Lücke zwischen Fahrbahn und Brüstung schließt – nur auf der Brücke, nur an
    /// Seiten ohne eigenen Rand und nur für die Straßentypen in <see cref="EdgeTypes"/>.</summary>
    public string? Edge { get; set; }
    public List<string>? EdgeTypes { get; set; }

    /// <summary>Körper für Straßen mit Gehweg: gilt statt dieses, wenn ein Rand der Straße in
    /// <see cref="SidewalkEdges"/> steht.</summary>
    public BridgeBodyType? Sidewalk { get; set; }
    public List<string>? SidewalkEdges { get; set; }
    /// <summary>Schmale Wege (Schlüssel: Straßentyp): Auf der Brücke füllt dieser breitere Straßentyp ohne Verkehr den
    /// Körper. Liegt der Weg dicht neben einer anderen Brücke, bleibt er ohne Körper (er ragte in deren Fahrbahn).</summary>
    public Dictionary<string, BridgeSurface>? Surface { get; set; }

    /// <summary>So weit unter der Fahrbahn liegt der Körper, an einem eigenen Straßenstück ohne Verkehr (m): für Körper mit hoher
    /// Brüstung, in der <see cref="Rail"/> sonst halb verschwände. 0 = Körper an der Straße selbst.</summary>
    public float Drop { get; set; }
    /// <summary>Geländer auf der Brücke, beiderseits der Fahrbahn (nur mit <see cref="Drop"/>).</summary>
    public BridgeRail? Rail { get; set; }
    /// <summary>Stützen unter dem Körper; ohne Angabe keine, außer mit <see cref="PillarAt"/>.</summary>
    public BridgePillar? Pillar { get; set; }
    /// <summary>Stützen nach <see cref="MappingConfig.BridgePillar"/> in dieser Lage quer zur Brücke (<see cref="BridgePillar.At"/>).</summary>
    public List<float>? PillarAt { get; set; }

    /// <summary>Kurze Brücken, unter denen keine Straße kreuzt (Bach, Graben), und Brücken dicht neben einer anderen: kein Körper,
    /// der Weg läuft unverändert durch und trägt nur dieses Geländer.</summary>
    public BridgeOpen? Open { get; set; }

    /// <summary>Stil des Brückenstücks: Fahrbahn nach <see cref="Surface"/>, Rand nach <see cref="Edge"/>.</summary>
    public ResolvedStyle OnBridge(ResolvedStyle s) => WithEdge(Surface?.TryGetValue(s.RoadType, out var f) == true
        ? s with { RoadType = f.RoadType, Width = f.Width, EdgeLeftRaw = -1f, ModelCenter = 0f, Offset = 0f, AiVehicles = false,
                   Right = f.Look is null && f.Variant is null ? s.Right : new SideSpec { Look = f.Look, Variant = f.Variant } } : s);

    /// <summary>Stil des Brückenstücks mit geschlossenem Rand (siehe <see cref="Edge"/>).</summary>
    public ResolvedStyle WithEdge(ResolvedStyle s) => Edge is null || EdgeTypes?.Contains(s.RoadType) != true ? s
        : s with { Right = (s.Right ?? new SideSpec()) with { LeftEdge = s.Right?.LeftEdge ?? Edge, RightEdge = s.Right?.RightEdge ?? Edge } };

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Edge, $"{name}.edge", errors);
        Sidewalk?.Validate($"{name}.sidewalk", errors);
        foreach (var (t, f) in Surface ?? [])
        {
            StyleSpec.CheckToken(f.RoadType, $"{name}.surface.{t}.road_type", errors);
            StyleSpec.CheckToken(f.Look, $"{name}.surface.{t}.look", errors);
            StyleSpec.CheckToken(f.Variant, $"{name}.surface.{t}.variant", errors);
            if (f.Width is <= 0 or > 40) errors.Add($"{name}.surface.{t}.width: 0–40 erwartet");
        }
        if (Railing.Length > 0) StyleSpec.CheckToken(Railing, $"{name}.railing", errors);
        if (HalfWidth is < 0 or > 40) errors.Add($"{name}.half_width: 0–40 erwartet");
        if (Depth is < 0 or > 10) errors.Add($"{name}.depth: 0–10 erwartet");
        if (Drop is < 0 or > 5) errors.Add($"{name}.drop: 0–5 erwartet");
        if (Rail is { } r)
        {
            StyleSpec.CheckToken(r.Model, $"{name}.rail.model", errors);
            if (Drop <= 0) errors.Add($"{name}.rail: nur mit drop");
        }
        if (Open is { } op)
        {
            StyleSpec.CheckToken(op.Rail, $"{name}.open.rail", errors);
            if (op.MaxLength is < 0 or > 200) errors.Add($"{name}.open.max_length: 0–200 erwartet");
            if (op.Offset is < 0 or > 20) errors.Add($"{name}.open.offset: 0–20 erwartet");
        }
        Pillar?.Validate($"{name}.pillar", errors);
        if (Side is not ("left" or "right")) errors.Add($"{name}.side: left oder right erwartet");
        if (Offset is < -30 or > 30) errors.Add($"{name}.offset: −30–30 erwartet");
    }
}

/// <summary>Brücke ohne Körper: nur Geländer am Rand des Wegs (<see cref="BridgeBodyType.Open"/>).</summary>
public sealed class BridgeOpen
{
    /// <summary>Geländer (Railing-Token) und Versatz ab der Straßenlinie (m), beiderseits.</summary>
    public string Rail { get; set; } = "";
    public float Offset { get; set; }
    /// <summary>Bis zu dieser Brückenlänge (m), wenn darunter keine Straße kreuzt.</summary>
    public float MaxLength { get; set; } = 30f;

    public ResolvedStyle Apply(ResolvedStyle s) => s with { Railing = Rail, RailingOffset = Offset - s.Width / 2, RailingLeft = true, Body = null, Deck = null };
}

public sealed class BridgeSurface
{
    public string RoadType { get; set; } = "";
    /// <summary>Modellbreite (m).</summary>
    public float Width { get; set; }
    /// <summary>Aussehen und Variante der Fläche; ohne Angabe wie beim Weg.</summary>
    public string? Look { get; set; }
    public string? Variant { get; set; }
}

public sealed class BridgeBodySpec
{
    /// <summary>Railing-Token des Brückenkörpers (SCS-Karte: dlc_it_8, Italia-DLC).</summary>
    public string Railing { get; set; } = "";
    /// <summary>Versatz über den halben Abstand der Fahrbahnlinien hinaus zur Gegenfahrbahn (m).</summary>
    public float ExtraOffset { get; set; } = 2f;
    /// <summary>Abstand der Fahrbahnlinien (m), in dem zwei Brücken als Paar gelten.</summary>
    public float MinGap { get; set; } = 12f;
    public float MaxGap { get; set; } = 30f;
    /// <summary>Längere Brücken bekommen keinen Körper (m).</summary>
    public float MaxLength { get; set; } = 200f;
    /// <summary>So weit dürfen Anfang und Ende der beiden Brücken längs auseinanderliegen (m).</summary>
    public float MaxEndOffset { get; set; } = 8f;

    internal void Validate(string name, List<string> errors)
    {
        if (Railing.Length == 0) errors.Add($"{name}.railing fehlt");
        StyleSpec.CheckToken(Railing, $"{name}.railing", errors);
        if (MinGap < 0 || MaxGap < MinGap) errors.Add($"{name}: min_gap ≤ max_gap erwartet");
        if (ExtraOffset is < -20 or > 20) errors.Add($"{name}.extra_offset: −20–20 erwartet");
    }
}

public sealed class MapSpec
{
    /// <summary>Kartenmaßstab außerorts; null = Maßstab aus dem Zwischenformat.</summary>
    public float? NormalScale { get; set; }
    /// <summary>Kartenmaßstab innerorts; null = Maßstab aus dem Zwischenformat.</summary>
    public float? CityScale { get; set; }
}

public class StyleSpec
{
    public string? RoadType { get; set; }
    public float? TerrainLeft { get; set; }
    public float? TerrainRight { get; set; }
    /// <summary>Ungefähre Fahrbahnbreite in Metern (für den Geländeabstand zu Nachbarstraßen).</summary>
    public float? Width { get; set; }
    /// <summary>Seitliche Verschiebung der ETS2-Straßenlinie gegenüber der OSM-Linie (m, + = rechts in
    /// Fahrtrichtung), damit die Fahrspuren des Modells mittig auf der OSM-Linie liegen.</summary>
    public float? Offset { get; set; }
    /// <summary>Abstand des linken Modellrands von der OSM-Linie (m) – für Gegenfahrbahnen.</summary>
    public float? EdgeLeft { get; set; }
    /// <summary>Mitte des Modells rechts der ETS2-Straßenlinie (m), z. B. ger13 +1,75 (−4,5…8,0).</summary>
    public float? ModelCenter { get; set; }
    /// <summary>Unsichtbare Begrenzung am Straßenrand (ETS2 "boundary").</summary>
    public bool? Boundary { get; set; }
    /// <summary>Straßenbelag (road_material_def, z. B. "32") – nur Straßentypen ohne Vorlagenmodell (road_look.sii) nutzen ihn.</summary>
    public string? Material { get; set; }
    /// <summary>Auf der Karte/im Navi sichtbar (ETS2 "show in UI map"); false für Fuß-/Radwege usw.</summary>
    public bool? ShowInUiMap { get; set; }
    /// <summary>Navi meidet die Straße (ETS2 "GPS avoid").</summary>
    public bool? GpsAvoid { get; set; }
    /// <summary>Geheimstraße (ETS2 "secret"): erst nach dem Befahren auf der Karte.</summary>
    public bool? Secret { get; set; }
    /// <summary>KI-Verkehr auf dieser Straße.</summary>
    public bool? AiVehicles { get; set; }
    public string? Resolution { get; set; }
    public SideSpec? Left { get; set; }
    public SideSpec? Right { get; set; }
    /// <summary>Geländer an beiden Modellrändern (Railing-Token, z. B. für Brücken), "" = keins.</summary>
    public string? Railing { get; set; }
    /// <summary>Abstand des Geländers vom Modellrand nach außen (m).</summary>
    public float? RailingOffset { get; set; }
    /// <summary>Geländer auch am linken Rand (false für Richtungsfahrbahnen: links liegt der
    /// Mittelstreifen bzw. der Brückenkörper – in der SCS-Karte nur außen).</summary>
    public bool? RailingLeft { get; set; }

    internal void Validate(string name, List<string> errors)
    {
        CheckToken(RoadType, $"{name}.road_type", errors);
        CheckToken(Material, $"{name}.material", errors);
        if (Railing is { Length: > 0 }) CheckToken(Railing, $"{name}.railing", errors);
        if (RailingOffset is < -5 or > 10) errors.Add($"{name}.railing_offset: −5–10 erwartet");
        if (TerrainLeft is < 0 or > 1000) errors.Add($"{name}.terrain_left: 0–1000 erwartet");
        if (TerrainRight is < 0 or > 1000) errors.Add($"{name}.terrain_right: 0–1000 erwartet");
        if (Width is <= 0 or > 60) errors.Add($"{name}.width: 0–60 erwartet");
        if (Offset is < -20 or > 20) errors.Add($"{name}.offset: −20–20 erwartet");
        if (EdgeLeft is < 0 or > 40) errors.Add($"{name}.edge_left: 0–40 erwartet");
        if (Resolution is not null && !Enum.TryParse<RoadResolution>(Resolution, true, out _))
            errors.Add($"{name}.resolution: erlaubt sind {string.Join(", ", Enum.GetNames<RoadResolution>())}");
        Left?.Validate($"{name}.left", errors);
        Right?.Validate($"{name}.right", errors);
    }

    internal static void CheckToken(string? value, string name, List<string> errors)
    {
        if (value is not null && !Token.IsValidToken(value))
            errors.Add($"{name}: '{value}' ist kein gültiger Token (höchstens 12 Zeichen aus a–z, 0–9, _)");
    }

    internal ResolvedStyle ToResolved(ResolvedStyle? baseStyle)
    {
        return new ResolvedStyle(
            RoadType ?? baseStyle?.RoadType ?? throw new InvalidOperationException("road_type fehlt"),
            TerrainLeft ?? baseStyle?.TerrainLeft ?? 0f,
            TerrainRight ?? baseStyle?.TerrainRight ?? 0f,
            Resolution is not null ? Enum.Parse<RoadResolution>(Resolution, true)
                                   : baseStyle?.Resolution ?? RoadResolution.HighPoly,
            SideSpec.Merge(baseStyle?.Left, Left),
            SideSpec.Merge(baseStyle?.Right, Right),
            Width ?? baseStyle?.Width ?? 8f,
            Boundary ?? baseStyle?.Boundary ?? true,
            Offset ?? (RoadType is null ? baseStyle?.Offset : null) ?? 0f,
            EdgeLeft ?? (RoadType is null && Width is null ? baseStyle?.EdgeLeftRaw : null) ?? -1f,
            ModelCenter ?? (RoadType is null ? baseStyle?.ModelCenter : null) ?? 0f,
            ShowInUiMap ?? baseStyle?.ShowInUiMap,
            GpsAvoid ?? baseStyle?.GpsAvoid,
            Secret ?? baseStyle?.Secret,
            AiVehicles ?? baseStyle?.AiVehicles,
            Railing is not null ? (Railing.Length > 0 ? Railing : null) : baseStyle?.Railing,
            RailingOffset ?? baseStyle?.RailingOffset ?? 1f,
            RailingLeft: RailingLeft ?? baseStyle?.RailingLeft ?? true,
            Material: Material ?? (RoadType is null ? baseStyle?.Material : null));
    }
}

public sealed class RuleSpec : StyleSpec
{
    public string? Name { get; set; }
    public MatchSpec? Match { get; set; }
}

public sealed class MatchSpec
{
    public List<string>? Highway { get; set; }
    public List<string>? Role { get; set; }
    public bool? Oneway { get; set; }
    public bool? Bridge { get; set; }
    public bool? Tunnel { get; set; }
    public int? LanesMin { get; set; }
    public int? LanesMax { get; set; }
    /// <summary>Spuren in / gegen die Linienrichtung (lanes:forward/backward), z. B. 3+1.</summary>
    public int? LanesForwardMin { get; set; }
    public int? LanesForwardMax { get; set; }
    public int? LanesBackwardMin { get; set; }
    public int? LanesBackwardMax { get; set; }
    /// <summary>Nur einspurige Wege: lanes fehlt oder ≤ 1 und width fehlt oder ≤ dieser Breite (m).</summary>
    public double? NarrowMaxWidth { get; set; }
    /// <summary>Regulärer Ausdruck auf das OSM-ref-Tag.</summary>
    public string? Ref { get; set; }
    /// <summary>OSM service=* (z. B. parking_aisle, driveway).</summary>
    public List<string>? Service { get; set; }
    /// <summary>OSM surface=* (nur bei Feldwegen; Fuß- und Radwege auf Erde oder Gras: "ground")</summary>
    public List<string>? Surface { get; set; }
    /// <summary>Trampelpfad (OSM informal=yes ohne befestigte Oberfläche)</summary>
    public bool? Informal { get; set; }
    /// <summary>Gesperrter Kfz-Zugang (private, no); "none" = frei.</summary>
    public List<string>? Access { get; set; }

    private Regex? refRegex;

    internal void Validate(string name, List<string> errors)
    {
        if (Ref is not null)
        {
            try { refRegex = new Regex(Ref, RegexOptions.CultureInvariant); }
            catch (ArgumentException ex) { errors.Add($"{name}.match.ref: {ex.Message}"); }
        }
    }

    public bool Matches(RunEntry run)
    {
        if (Highway is not null && !Highway.Contains(run.Highway)) return false;
        if (Role is not null && !Role.Contains(run.Role)) return false;
        if (Oneway is not null && Oneway != run.Oneway) return false;
        if (Bridge is not null && Bridge != run.Bridge) return false;
        if (Tunnel is not null && Tunnel != run.Tunnel) return false;
        if (LanesMin is not null && (run.Lanes is null || run.Lanes < LanesMin)) return false;
        if (LanesMax is not null && (run.Lanes is null || run.Lanes > LanesMax)) return false;
        if (LanesForwardMin is not null && (run.LanesForward is null || run.LanesForward < LanesForwardMin)) return false;
        if (LanesForwardMax is not null && (run.LanesForward is null || run.LanesForward > LanesForwardMax)) return false;
        if (LanesBackwardMin is not null && (run.LanesBackward is null || run.LanesBackward < LanesBackwardMin)) return false;
        if (LanesBackwardMax is not null && (run.LanesBackward is null || run.LanesBackward > LanesBackwardMax)) return false;
        if (NarrowMaxWidth is not null && (run.Lanes > 1 || run.Width > NarrowMaxWidth)) return false;
        if (refRegex is not null && !refRegex.IsMatch(run.Ref ?? "")) return false;
        if (Service is not null && (run.Service is null || !Service.Contains(run.Service))) return false;
        if (Surface is not null && (run.Surface is null || !Surface.Contains(run.Surface))) return false;
        if (Informal is not null && Informal != (run.Informal ?? false)) return false;
        if (Access is not null && !Access.Contains(run.Access ?? "none")) return false;
        return true;
    }
}

public sealed record SideSpec
{
    public string? Variant { get; init; }
    public string? Look { get; init; }
    public string? TrafficRule { get; init; }
    public string? LeftEdge { get; init; }
    public string? RightEdge { get; init; }

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Variant, $"{name}.variant", errors);
        StyleSpec.CheckToken(Look, $"{name}.look", errors);
        StyleSpec.CheckToken(TrafficRule, $"{name}.traffic_rule", errors);
        StyleSpec.CheckToken(LeftEdge, $"{name}.left_edge", errors);
        StyleSpec.CheckToken(RightEdge, $"{name}.right_edge", errors);
    }

    internal static SideSpec? Merge(SideSpec? a, SideSpec? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        return new SideSpec
        {
            Variant = b.Variant ?? a.Variant,
            Look = b.Look ?? a.Look,
            TrafficRule = b.TrafficRule ?? a.TrafficRule,
            LeftEdge = b.LeftEdge ?? a.LeftEdge,
            RightEdge = b.RightEdge ?? a.RightEdge,
        };
    }

    internal void ApplyTo(RoadSide side)
    {
        if (Variant is not null) side.Variant = Variant;
        if (Look is not null) side.Look = Look;
        if (TrafficRule is not null) side.TrafficRule = TrafficRule;
        if (LeftEdge is not null) side.LeftEdge = LeftEdge;
        if (RightEdge is not null) side.RightEdge = RightEdge;
    }
}

/// <summary>Fertig aufgelöster Stil eines Straßenstücks (Wertgleichheit für Folgestücke).</summary>
public sealed record ResolvedStyle(
    string RoadType,
    float TerrainLeft,
    float TerrainRight,
    RoadResolution Resolution,
    SideSpec? Left,
    SideSpec? Right,
    float Width = 8f,
    bool Boundary = true,
    float Offset = 0f,
    float EdgeLeftRaw = -1f,
    float ModelCenter = 0f,
    bool? ShowInUiMap = null,
    bool? GpsAvoid = null,
    bool? Secret = null,
    bool? AiVehicles = null,
    string? Railing = null,
    float RailingOffset = 1f,
    string? Body = null,
    float BodyOffset = 0f,
    bool RailingLeft = true,
    bool BodyRight = false,
    bool BodyParapet = false,
    BridgeBodyType? Deck = null,
    string? Material = null)
{
    /// <summary>Linker Modellrand ab OSM-Linie; ohne Angabe halbe Breite.</summary>
    public float EdgeLeft => EdgeLeftRaw >= 0 ? EdgeLeftRaw : Width / 2;
}
