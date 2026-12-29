// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using TruckLib;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Firmen (Aufträge abholen und abliefern) auf OSM-Gewerbe-, Industrie- und Handelsflächen mit Gebäude
/// (<see cref="IntermediateFile.Companies"/>): ein Depot-Prefab des Grundspiels mit Einmündung und kurzer
/// Zufahrt an einer Straße vor der Fläche – wie die Tankstelle <see cref="GASB"/>. Die Firma richtet sich
/// nach OSM: zuerst die Originalfirma, wenn Name, Marke oder Betreiber zu einer SCS-Firma passt (Krone,
/// Feldbinder, Posped, DAF, Volvo, Scania), sonst die Kategorie (Handel, Bau, Chemie, Lager/Logistik).
/// Das Depot muss großteils auf der Fläche liegen, frei von Straßen und Tank-/Rastanlagen, auf ebenem
/// Gelände; unter den passenden Stellen gewinnt die, deren Mitte dem größten Firmengebäude am nächsten
/// ist (dort sitzt die Firma in OSM). Das Firmen-Item (Company) legt TruckLib mit dem Prefab an (Punkt
/// CompanyPoint der .ppd); Firma, Stadt und Prefab-Variante (Firmenschilder) setzt
/// <see cref="AssignCompanies"/>, sobald die Städte stehen – je Stadt jede Firma und jedes Depot-Prefab
/// nur einmal (SCS: company_def je Firma und Stadt, ein Prefab je Stadt).
/// </summary>
public static partial class Junctions
{
    /// <summary>Firma eines Depots: Token, Prefab-Variante mit ihren Schildern; <c>Generic</c> = auch ohne
    /// Namen in OSM wählbar (sonst nur als Originalfirma).</summary>
    public sealed record DepotCompany(string Token, string Variant, bool Generic = true)
    {
        /// <summary>Heißt die Firma wie in OSM, bekommt sie Fracht und Anhänger dieser SCS-Firma (sonst die von <see cref="Token"/>).</summary>
        public string? Cargo { get; init; }
    }

    /// <summary>Depot-Prefab: Eingangsknoten (an ihm hängt die Zufahrt), Art, Firmen; <c>Dlc</c>: die Firma
    /// ist nur mit diesem DLC definiert.</summary>
    public sealed record DepotDef(string Name, Interchanges.PrefabDef Prefab, ushort Entrance, string Kind,
                                  DepotCompany[] Companies, string? Dlc = null, ushort? Second = null)
    {
        /// <summary><see cref="Second"/>: zweites Tor am Rand (Firmenfläche mit zwei Straßen hinein: beide angeschlossen).</summary>
        public Def JDef { get; } = new(Prefab, [Entrance], Second is ushort s2 ? [s2] : []);
        /// <summary>Das Haus im Prefab (lokal, m). Damit ersetzt das Depot das größte Gebäude der Firma und steht an dessen Stelle, statt daneben
        /// Platz zu suchen; das Gebäude hat mindestens <see cref="Least"/> m² Grundfläche.</summary>
        public (float X0, float Z0, float X1, float Z1)? Body { get; init; }
        public float Least { get; init; }
        /// <summary>Ladenfront des Hauses (lokal, nach außen): Sie kommt auf die Seite, auf der das echte seinen Parkplatz oder die Straße hat.
        /// null: Das Haus sieht von allen Seiten ähnlich aus.</summary>
        public Vector2? Front { get; init; }
        /// <summary>Zusatzteile des Prefabs.</summary>
        public string[] Parts { get; init; } = [];
        /// <summary>Boden des Hofs gegen die Höhe der Tore (lokal, m; an den Modellen gemessen), wo er tiefer liegt: vor Laderampen bis 1,5 m. Dort
        /// liegt auch das Gelände darunter tiefer (<see cref="PrefabFootprint.Pocket"/>). null: eben.</summary>
        public Func<Vector2, float>? Ground { get; init; }
    }

    /// <summary>Dasselbe Depot-Prefab über verschiedene Tore (Eingangsknoten).</summary>
    private static IEnumerable<DepotDef> ThroughGates(DepotDef d, params ushort[] gates) =>
        gates.Select(g => new DepotDef(d.Name, d.Prefab, g, d.Kind, d.Companies, d.Dlc) { Body = d.Body, Least = d.Least, Front = d.Front, Parts = d.Parts, Ground = d.Ground });
    private static float Ramp(float v, float from, float to) => Math.Clamp((v - from) / (to - from), 0, 1);

    /// <summary>
    /// Depots des Grundspiels (ETS2 1.5x, .ppd/.pmd vermessen): Umriss = größtes Kartenpolygon der .ppd,
    /// Eingang = Knoten am Rand neben dem CompanyPoint, Varianten aus der .pmd (deutsche Schilder, wo es
    /// sie gibt). Supermarkt und Baumaschinen-Service gibt es mit zwei Prefab-Namen (Eingang auf einer
    /// anderen Seite) – so passen zwei davon in eine Stadt.
    /// </summary>
    public static readonly DepotDef[] DepotCatalog =
    [
        // Großhandelslager 60 × 80 m, Einfahrt an der Schmalseite
        new("Großhandelslager", new("at_0j005", "/prefab2/depot/grocery_warehouse/grocery_warehouse_01_at.ppd", "default", "default"), 1, "warehouse",
            [new("stokes", "at_stokes"), new("eurogoodies", "at_goodies"), new("posped", "at_posped", false)]),
        // Lager mit zwei Toren 68 × 100 m (generic_warehouse_01_at): Eingang Süd (Knoten 1, am Firmenpunkt), Tor Nord (0)
        new("Lager mit zwei Toren", new("at_0j004", "/prefab2/depot/generic_warehouse/generic_warehouse_01_at.ppd", "default", "default"), 1, "warehouse",
            [new("stokes", "de_stokes"), new("transinet", "de_trans")], Second: 0)
            { Ground = p => p.X > -51 && p.Y is > -21 and < 18.5f ? -1.02f * Ramp(p.Y, -23, -8) : 0 },
        // Logistikhalle 77 × 81 m (logistic_01_at): zwei Tore an derselben Längsseite, 48 m auseinander – Eingang am Firmenpunkt (3), Tor 2
        new("Logistikhalle", new("at_0j009", "/prefab2/depot/logistic/logistic_01_at.ppd", "default", "default"), 3, "warehouse",
            [new("lkwlog", "de_lkwlog"), new("tradeaux", "at_tradeaux")], Second: 2)
            { Ground = p => p.X is > -67 and < -34 && p.Y is > -20 and < 45 ? -1.05f * Ramp(p.X, -33, -64) : 0 },
        // nicht: logistic_01_blkw (blkw_1a003) – nur der Hof; die Halle stellt SCS als eigenes Teil (Kurve blkw_1m001) an
        // Knoten 2, eine Gebäudereihe an Knoten 1 (Export Eindhoven/LKW Log) – keine Tore, allein mit Löchern im Boden
        // kleiner Supermarkt 60 × 67 m
        new("Supermarkt", new("at_0j00a", "/prefab2/depot/supermarket/supermarket_small_01_at.ppd", "default", "default"), 0, "retail",
            [new("kaarfor", "de_kaarfor_1"), new("sellplan", "de_sellpl_1"), new("eurogoodies", "at_goodies_1")]),
        new("Supermarkt", new("at_0j00a1", "/prefab2/depot/supermarket/supermarket_small_01_at_b.ppd", "default", "default"), 2, "retail",
            [new("kaarfor", "de_kaarfor_2"), new("sellplan", "de_sellpl_2"), new("eurogoodies", "at_goodies_2")]),
        // Baumaschinen-Service 76 × 129 m (Sanbuilders)
        new("Baumaschinen-Service", new("at_0j00c", "/prefab2/depot/heavy_machinery_service/heavy_machinery_service_01_at.ppd", "default", "default"), 1, "construction",
            [new("sanbuild_hms", "at_sanbuild")]),
        new("Baumaschinen-Service", new("at_0j00c1", "/prefab2/depot/heavy_machinery_service/heavy_machinery_service_01_at_1.ppd", "default", "default"), 0, "construction",
            [new("sanbuild_hms", "at_sanbuild")]),
        // Baustelle mit Baugrube 86 × 90 m
        new("Baustelle", new("d_con_1a001", "/prefab2/depot/construction_site/construction_site_basement_01_de.ppd", "default", "default"), 0, "construction",
            [new("sanbuild_bas", "de_san")]),
        // Chemiewerk 105 × 94 m
        new("Chemiewerk", new("d_che_plant3", "/prefab2/depot/chemical_plant/chemical_plant_de.ppd", "default", "default"), 0, "chemical",
            [new("wgcc", "de_wgcc"), new("nbfc", "de_nbfc")]),
        // Möbelhaus (IKA) 68 × 120 m: vorn der Laden (33 m tief, Front nach Osten), dahinter der Ladehof mit Toren im Westen (2), Norden (1) und Süden (0);
        // er liegt 1 m tiefer als die Tore
        .. ThroughGates(new("Möbelhaus", new("at_0j00e", "/prefab2/depot/supermarket/ika_01_de.ppd", "default", "default"), 2, "furniture",
            [new("ika_bohag", "de_ika")]) { Body = (-83.9f, -90.5f, -51f, 29.5f), Least = 4000f, Front = new(1, 0),
            // auch unter dem Haus (Durchfahrt an den Rampen), aber nicht vor der Ladenfront
            Ground = p => p.X > -54 || p.Y > 16 && p.X > -90 ? 0 : p.Y < -36 ? -1.02f * Ramp(p.Y, -66, -37) : p.Y < 16 || p.X > -97.5f ? -1.02f : -1.02f * Ramp(p.Y, 29.5f, 18) }, 2, 1, 0),
        // Stahlwerk 98 × 125 m (steel_works_factory_01_at): Halle 75 × 99 m, davor im Norden und Osten der Hof mit Toren im Norden (0), Osten (1),
        // Süden (2) und Westen (3); Knoten 4 ist ein Gleis. Ohne das Teil _walls ist die Halle im Süden offen
        .. ThroughGates(new("Stahlwerk", new("at_0j006", "/prefab2/depot/steel_works/steel_works_factory_01_at.ppd", "default", "default"), 0, "steel",
            [new("itcc", "at_itcc")]) { Body = (20.4f, 12.9f, 95.6f, 112.2f), Least = 3000f, Parts = ["_walls"] }, 0, 1, 2, 3),
        // Fabrik 95 × 91 m (light_factory_01_at): Hallen 42 × 76 m im Westen, der Hof davor mit Toren im Osten (2, 3), Süden (0) und Norden (1)
        .. ThroughGates(new("Fabrik", new("at_0j008", "/prefab2/depot/light_factory/light_factory_01_at.ppd", "default", "default"), 2, "steel",
            [new("kathode", "de_kathode") { Cargo = "itcc" }]) { Body = (-107.2f, -26.6f, -65.7f, 49.3f), Least = 3000f,
            Ground = p => p.X is > -67 and < -25 && p.Y is > -13 and < 7 ? -1.5f * Ramp(p.X, -26, -66) : 0 }, 2, 3, 0, 1),
        // Originalfirmen (nur nach OSM-Name/-Marke)
        new("Krone-Werk", new("07005", "/prefab2/depot/krone_factory/krone_factory_01_de.ppd", "default", "default"), 0, "krone",
            [new("krone_t", "default", false)], "dlc_krone"),
        new("Feldbinder-Werk", new("de_2x003", "/prefab2/depot/feldbinder_factory/feldbinder_factory_01_de.ppd", "default", "default"), 0, "feldbinder",
            [new("feldbinder", "default", false)], "dlc_feldbinder"),
        new("Feldbinder-Werk", new("de_2x004", "/prefab2/depot/feldbinder_factory/feldbinder_factory_02_de.ppd", "default", "default"), 0, "feldbinder",
            [new("feldbinder_t", "de_feld", false)], "dlc_feldbinder"),
        new("DAF-Händler", new("dealer3", "/prefab2/truck_dealer/daf/daf_truck_dealer_mid.ppd", "var1", "default"), 1, "daf",
            [new("daf_dlr", "var1", false)]),
        new("Volvo-Händler", new("dealer27", "/prefab2/truck_dealer/volvo/volvo_truck_dealer_big_02_company.ppd", "var1", "default"), 0, "volvo",
            [new("volvo_dlr", "var1", false)]),
        new("Scania-Händler", new("dealer29", "/prefab2/truck_dealer/scania/scania_truck_dealer_big_02_company.ppd", "var1", "default"), 0, "scania",
            [new("scania_dlr", "var1", false)]),
        // Garage des Spielers (Firmensitz, kaufbare Garage) 75 × 101 m, Einfahrt Knoten 1 am Ostrand; einziges
        // Garagen-Prefab ohne „DO_NOT_USE“ im Namen (die kleine und große Variante zeigt das Spiel vermutlich je
        // nach Ausbaustufe selbst). Keine Firmen – die Stadt setzt AssignGarages.
        new("Garage", new("43001", "/prefab/garage_player/garage_medium_01.ppd", "default", "default"), 1, "garage", []),
    ];

    /// <summary>Das Garagen-Prefab aus <see cref="DepotCatalog"/>.</summary>
    public static DepotDef GarageDef => DepotCatalog.First(d => d.Kind == "garage");

    private static HashSet<Def>? depotJDefs;
    private static HashSet<Def> DepotJDefs => depotJDefs ??= DepotCatalog.Select(d => d.JDef).ToHashSet();
    public static bool IsDepot(Def d) => DepotJDefs.Contains(d);
    /// <summary>Strafe (m) für ein Depot auf der anderen Seite einer Straße als das größte Gebäude der Fläche.</summary>
    public const float OtherSidePenalty = 150f;
    /// <summary>Eine Halle ab so viel m² Grundfläche ist viel größer als das Haus im Depot-Prefab; kleinere Firmengebäude ersetzt das Depot. Es
    /// soll daneben stehen: Der überdeckte Anteil der Halle zählt wie so viel m Abstand, mehr als <see cref="HallShare"/> nur, wenn sonst
    /// keins passt. Den Rest der Halle lässt <see cref="OsmBuildings.CutByDepots"/> stehen.</summary>
    public const float HallKeep = 2500f, HallPenalty = 300f, HallRim = 1.5f, HallShare = 0.4f;

    /// <summary>Große Hallen aus OSM bei der Fläche (alle Teile eines zerlegten Gebäudes): Rechteck und Punkte darin (Raster 8 m, außen
    /// <see cref="HallRim"/> m vor der Wand).</summary>
    private static List<(Yards.Box Box, Vector2[] Points)> HallsNear(float x0, float x1, float z0, float z1)
    {
        var res = new List<(Yards.Box, Vector2[])>();
        var near = GarageBuildings.Where(b => b.Center[0] >= x0 && b.Center[0] <= x1 && b.Center[1] >= z0 && b.Center[1] <= z1);
        foreach (var b in near.GroupBy(b => b.Osm.Split('/')[0]).Where(g => g.Sum(b => b.Area) >= HallKeep).SelectMany(g => g))
        {
            float a = (float)(b.Angle * Math.PI / 180);
            var box = new Yards.Box(new((float)b.Center[0], (float)b.Center[1]), new(MathF.Cos(a), MathF.Sin(a)), (float)b.Length / 2, (float)b.Width / 2);
            var pts = new List<Vector2>();
            int nl = Math.Max(1, (int)(b.Length / 8)), nw = Math.Max(1, (int)(b.Width / 8));
            for (int i = 0; i <= nl; i++)
                for (int k = 0; k <= nw; k++)
                    pts.Add(box.C + box.U * ((box.HL - HallRim) * (2f * i / nl - 1)) + box.V * ((box.HW - HallRim) * (2f * k / nw - 1)));
            res.Add((box, [.. pts]));
        }
        return res;
    }

    /// <summary>Größter Anteil einer Halle, auf dem das Depot liegt (0 = frei); 1, wenn der Weg dorthin durch eine führt.</summary>
    private static float OnHall(List<(Yards.Box Box, Vector2[] Points)> halls, Vector2[] zone, IEnumerable<(Vector2 A, Vector2 B)> way)
    {
        if (halls.Count == 0) return 0;
        var c = Centroid(zone); float r = zone.Max(v => Vector2.Distance(v, c)), most = 0; var ring = zone.ToList();
        foreach (var (box, pts) in halls)
        {
            if (Vector2.Distance(box.C, c) < r + box.HL + box.HW) most = MathF.Max(most, pts.Count(q => Inside(q, ring)) / (float)pts.Length);
            foreach (var (a, b) in way) if (box.Hits(a, b, 2f)) return 1;
        }
        return most;
    }

    /// <summary>Parkplätze aus OSM. Ein Depot soll sie frei lassen: Der überdeckte Anteil zählt wie <see cref="LotPenalty"/> m Abstand, von einem ab
    /// <see cref="LotKeep"/> m² überdeckt es höchstens <see cref="LotShare"/> oder lässt <see cref="LotRest"/> m² übrig.</summary>
    public static List<CarParkEntry> CarParkAreas = [];
    public const float LotKeep = 1000f, LotShare = 0.35f, LotRest = 2000f, LotPenalty = 60f;

    /// <summary>Parkplätze bei der Fläche: Größe (m²) und Punkte darauf (Raster 4 m).</summary>
    private static List<(float Area, Vector2[] Points)> LotsNear(float x0, float x1, float z0, float z1)
    {
        const float Grid = 4; var res = new List<(float, Vector2[])>();
        foreach (var p in CarParkAreas)
        {
            var ring = p.Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToList(); if (ring.Count < 3) continue;
            float a0 = ring.Min(q => q.X), a1 = ring.Max(q => q.X), b0 = ring.Min(q => q.Y), b1 = ring.Max(q => q.Y);
            if (a1 < x0 || a0 > x1 || b1 < z0 || b0 > z1) continue;
            var pts = new List<Vector2>();
            for (float x = a0 + Grid / 2; x < a1; x += Grid) for (float z = b0 + Grid / 2; z < b1; z += Grid) if (Inside(new(x, z), ring)) pts.Add(new(x, z));
            if (pts.Count > 0) res.Add((pts.Count * Grid * Grid, [.. pts]));
        }
        return res;
    }

    /// <summary>Abstand (m) der Depot-Einmündung (kleines T, Arm 10 m) zu einer Kreuzung mit Prefab (Arm 18 m) am Ende der Straße.</summary>
    public const float DepotNeedPrefab = 29f;
    /// <summary>So viel (m) mehr Geländespanne darf ein Depot auf der Seite des größten Gebäudes haben (halb so viel mehr Abstand zur Zufahrtshöhe).</summary>
    public static float MainSideRelief = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_MAINSIDE_RELIEF"), System.Globalization.CultureInfo.InvariantCulture, out var msr) ? msr : 3f;
    private static DepotDef? DepotOf(Def d) => DepotCatalog.FirstOrDefault(x => x.JDef == d);

    public static bool UseDepots = Environment.GetEnvironmentVariable("OSM2ETS_NO_DEPOTS") is null;
    /// <summary>Achse der Straße → Eingangsknoten des Depots (m; wie <see cref="GasAccess"/>).</summary>
    public const float DepotAccess = 20f;
    /// <summary>Zufahrtslängen (m), die für ein Depot an einer Einmündung probiert werden; längere schieben es nach hinten.</summary>
    public static readonly float[] AccessLengths = [20f, 30f, 40f, 50f];
    /// <summary>Wertungsbonus je Meter längerer Zufahrt: Depot lieber weiter hinten auf der Fläche (Parkplatz davor bleibt).</summary>
    public const float DepthBonus = 0.5f;
    /// <summary>Straßenachsen bleiben so weit (m) außerhalb des Depotumrisses.</summary>
    public const float DepotRoadClear = 6f;
    /// <summary>Gekürzte Zufahrten (keine Feldwege), die danach frei enden und kürzer sind (m), entfallen ganz.</summary>
    public const float DepotStub = 60f;
    /// <summary>Feld-, Fuß- und Radwege (schmal) bleiben so weit (m) außerhalb.</summary>
    public const float DepotPathClear = 2f;
    /// <summary>So viel des Depotumrisses muss auf der OSM-Fläche liegen.</summary>
    public const float DepotInside = 0.75f;
    /// <summary>Auf der Seite des größten Gebäudes genügt so viel des Depots auf der Fläche (Fläche dort schmal, v367 ALDI Unterbrücklein).</summary>
    public const float MainSideInside = 0.6f;
    /// <summary>Firmenfläche mit Straße hinein (<see cref="CompanyEntry.Gated"/>): Einmündung bzw. Straßenende des
    /// Depots und Anschluss des Hofs mindestens so tief (m) auf der Fläche – wie GATE_DEPTH_M in osm2ets/industry.py.</summary>
    public const float GateDepth = 5f;
    /// <summary>Abstand zum Umriss, innen positiv, außen negativ.</summary>
    public static float PolyDepth(Vector2 p, List<Vector2> poly) => Inside(p, poly) ? DistToPoly(p, poly) : -DistToPoly(p, poly);
    /// <summary>Geländeunterschied unter dem Depot höchstens (m), Abstand der Geländemitte zur Zufahrtshöhe höchstens (m).
    /// Über <see cref="DepotGoodRelief"/> m kostet jeder Meter <see cref="ReliefPenalty"/> m Wertung (ebenere Stellen
    /// gewinnen); das Gelände schließt mit Böschungen an den ebenen Hof an.</summary>
    public const float DepotMaxRelief = 8f, DepotMaxOffset = 3f, DepotGoodRelief = 5f, ReliefPenalty = 10f;
    private static long synthDepot = -1_700_000;

    /// <summary>Firmenflächen aus dem Zwischenformat (setzt MapWriter).</summary>
    public static List<CompanyEntry> CompanySites = [];

    public sealed class DepotPlan
    {
        public required CompanyEntry Site;
        public required DepotDef Def;
        public string? Brand;                // Originalfirma (Token) nach OSM-Name/-Marke
        public string Why = "";              // Begründung der Wahl (Info)
        public string Flavor = "";           // "food", "logistics" – Vorrang unter den Firmen des Depots
        public string Kind = "";             // Art der Fläche (KindOf)
        public long Node;                    // Ende der Zufahrt = Eingangsknoten
        public RoadEntry? Access;
        public RoadEntry? Access2;           // zweites Tor (DepotDef.Second)
        public bool Tee;                     // Zufahrt mit neuer Einmündung (sonst Ende einer OSM-Straße)
        public Vector2[] Zone = [];          // Umriss in der Welt (geplant, nach dem Setzen aus dem Prefab)
        public float Y;
        public Vector2 Side;                 // geplante Richtung vom Eingang ins Depot
        public Plan? Plan;
        public Prefab? Placed;
        public string? Company, City;
        /// <summary>Garage statt Firmen-Depot; <see cref="PlaceName"/>: Ort, für den sie gesucht wurde.</summary>
        public bool IsGarage => Def.Kind == "garage";
        public string? PlaceName;
        /// <summary>Teile des Gebäudes, an dessen Stelle das Depot steht (<see cref="DepotDef.Body"/>): aus der Karte genommen.</summary>
        public List<BuildingEntry> Replaced = [];
    }

    public static readonly List<DepotPlan> DepotPlans = [];
    /// <summary>Umrisse der gesetzten Depots in der Welt (Gebäude, Bäume, Parkplätze halten Abstand).</summary>
    public static readonly List<List<Vector2>> DepotZones = [];
    /// <summary>Stellplatz-Reihen unter den DepotZones: nur Markierung und Autos, Gebäude dürfen bis
    /// <see cref="ParkRowGap"/> heran.</summary>
    public static readonly HashSet<List<Vector2>> ParkRowZones = new(ReferenceEqualityComparer.Instance);
    /// <summary>Kartenobjekte (Markierung, Autos) je Stellplatz-Reihe, damit ein Gebäude sie verdrängen kann.</summary>
    public static readonly Dictionary<List<Vector2>, List<TruckLib.ScsMap.MapItem>> ParkRowItems = new(ReferenceEqualityComparer.Instance);
    public static int ParkRowsRemoved;
    /// <summary>Stellplatz-Reihen entfernen, die in das Rechteck (Mitte, Achsen, halbe Seiten) ragen; Anzahl.</summary>
    public static int RemoveParkRows(TruckLib.ScsMap.Map map, Vector2 c, Vector2 u, Vector2 v, float hl, float hw)
    {
        var rect = new List<Vector2> { c + u * hl + v * hw, c - u * hl + v * hw, c - u * hl - v * hw, c + u * hl - v * hw };
        int n = 0;
        foreach (var z in ParkRowZones.ToList())
        {
            bool hit = z.Any(q => Inside(q, rect) || DistToPoly(q, rect) < ParkRowGap) || rect.Any(q => Inside(q, z) || DistToPoly(q, z) < ParkRowGap);
            if (!hit) continue;
            if (ParkRowItems.TryGetValue(z, out var items)) foreach (var it in items) map.Delete(it);
            ParkRowItems.Remove(z); ParkRowZones.Remove(z); DepotZones.Remove(z);
            n++; ParkRowsRemoved++;
        }
        return n;
    }
    public const float ParkRowGap = 0.3f;
    /// <summary>company_def-Einträge für def/company/&lt;firma&gt;/editor/&lt;stadt&gt;.sii.</summary>
    public static readonly List<(string Company, string City, string Prefab)> CompanyDefs = [];

    /// <summary>Depotform aus der .ppd: Umriss (größtes Kartenpolygon), Eingang, Richtung aus dem Depot heraus.</summary>
    public sealed record DepotShape(Vector2[] Outline, Vector2 Entrance, Vector2 Out, Vector2 Center)
    {
        /// <summary>Zweites Tor (lokal) und Richtung aus dem Depot heraus.</summary>
        public Vector2? Entrance2 { get; init; }
        public Vector2 Out2 { get; init; }
    }

    public static DepotShape? ShapeOf(PrefabDescriptor ppd, ushort entrance, ushort? second = null)
    {
        if (entrance >= ppd.Nodes.Count) return null;
        var mp = ppd.MapPoints;
        bool Poly(int i) => mp[i].RoadSize == RoadSize.Polygon;
        var seen = new HashSet<int>();
        Vector2[]? best = null; float bestA = 0;
        for (int i = 0; i < mp.Count; i++)
        {
            if (!Poly(i) || seen.Contains(i)) continue;
            var loop = new List<int> { i }; seen.Add(i);
            int prev = -1, cur = i;
            while (true)
            {
                int nxt = -1;
                foreach (int k in mp[cur].Neighbors)
                    if (k >= 0 && k < mp.Count && k != prev && Poly(k)) { nxt = k; break; }
                if (nxt < 0 || nxt == i || seen.Contains(nxt)) break;
                loop.Add(nxt); seen.Add(nxt); prev = cur; cur = nxt;
            }
            if (loop.Count < 3) continue;
            var pts = loop.Select(k => new Vector2(mp[k].Position.X, mp[k].Position.Z)).ToArray();
            float a = MathF.Abs(SignedArea(pts));
            if (a > bestA) { bestA = a; best = pts; }
        }
        if (best is null) return null;
        var nd = ppd.Nodes[entrance];
        var e = new Vector2(nd.Position.X, nd.Position.Z);
        var c = best.Aggregate(Vector2.Zero, (s, v) => s + v) / best.Length;
        var dir = new Vector2(nd.Direction.X, nd.Direction.Z);
        if (dir.LengthSquared() < 1e-6f) return null;
        dir = Vector2.Normalize(dir);
        // .ppd-Richtung zeigt ins Depot (wie bei den Kreuzungen) – sonst passt die Knotenlogik nicht
        if (Vector2.Dot(c - e, dir) <= 0) return null;
        Vector2? e2 = null; Vector2 out2 = default;
        if (second is ushort sn && sn < ppd.Nodes.Count)
        {
            var n2 = ppd.Nodes[sn];
            var d2 = new Vector2(n2.Direction.X, n2.Direction.Z);
            if (d2.LengthSquared() > 1e-6f) { e2 = new Vector2(n2.Position.X, n2.Position.Z); out2 = -Vector2.Normalize(d2); }
        }
        return new DepotShape(best, e, -dir, c) { Entrance2 = e2, Out2 = out2 };
    }

    private static float SignedArea(IReadOnlyList<Vector2> p)
    {
        float a = 0;
        for (int i = 0; i < p.Count; i++) { var u = p[i]; var v = p[(i + 1) % p.Count]; a += u.X * v.Y - v.X * u.Y; }
        return a / 2;
    }

    private static Vector2 Rot(float ang, Vector2 v) =>
        new(v.X * MathF.Cos(ang) - v.Y * MathF.Sin(ang), v.X * MathF.Sin(ang) + v.Y * MathF.Cos(ang));

    // ------------------------------------------------------------------ Wahl der Firma

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Originalfirmen: OSM-Name/-Marke/-Betreiber → Art des Depots (<see cref="DepotDef.Kind"/>) und Firma.</summary>
    private static readonly (Regex Re, string Kind, string Company)[] Brands =
    [
        (R(@"\bbernard krone\b|\bkrone\b.{0,40}\b(nutzfahrzeug\w*|trailer|fahrzeugwerk|fahrzeugbau)\b|\b(nutzfahrzeug\w*|trailer|fahrzeugwerk)\b.{0,40}\bkrone\b"), "krone", "krone_t"),
        (R(@"\bfeldbinder\b"), "feldbinder", "feldbinder"),
        (R(@"\bposped\b"), "warehouse", "posped"),
        (R(@"\bdaf\b"), "daf", "daf_dlr"),
        (R(@"\bscania\b"), "scania", "scania_dlr"),
        (R(@"\bvolvo\b.{0,40}\b(trucks?|lkw|nutzfahrzeug\w*|group)\b|\b(trucks?|lkw|nutzfahrzeug\w*)\b.{0,40}\bvolvo\b"), "volvo", "volvo_dlr"),
    ];
    private static readonly Regex ChemRe = R(@"chemi|chemical|basell|\bbasf\b|evonik|wacker|lanxess|covestro|\blinde\b|air liquide|raffinerie|refinery|mineral[öo]l|tanklager");
    private static readonly Regex SteelRe = R(@"\bguss\b|guss(werk|st(ä|ae)hl|teile)|gie(ß|ss)erei|(stahl|walz|h(ü|ue)tten|hammer|metall|eisen|aluminium)werk|schmelzerei|foundry|(steel|iron)\s?works|steel mill");
    private static readonly HashSet<string> SteelIndustry = ["steel", "steelmaking", "steel_mill", "foundry", "metal", "metal_processing", "metallurgy", "smelter", "ironworks", "rolling_mill"];
    private static readonly Regex WorkshopRe = R(@"(fahrzeug|karosserie|aufbauten|anh(ä|ae)nger)bau|\b(lkw|nutzfahrzeug\w*|truck)[- ]?(werkstatt|service|center)");
    private static readonly Regex BauRe = R(@"(hoch|tief|stra(ß|ss)en|ingenieur|gleis|br(ü|ue)cken|kanal|erd|holz|stahl|metall|garten|landschafts)?bau(unternehm\w*|gesellschaft|firma|betrieb|hof|stoff\w*|zentrum|\s*gmbh|\s*ag\b|\b)|\bstrabag\b|z(ü|ue)blin|hochtief|\bb(ö|oe)gl\b|\bporr\b|bilfinger|leonhard weiss|kieswerk|betonwerk|asphalt|schotterwerk");
    private static readonly Regex MarketRe = R(@"\b(aldi|lidl|rewe|edeka|e ?center|kaufland|netto|penny|norma|globus|marktkauf|tegut|famila|nahkauf|v-markt|hit|real|metro|selgros|denn'?s|alnatura)\b");
    private static readonly Regex FoodRe = R(@"k(ä|ae)serei|molkerei|brauerei|lebensmittel|b(ä|ae)ckerei|fleisch|getr(ä|ae)nke|food|frischdienst|obst|gem(ü|ue)se|milch|nahrung|s(ü|ue)(ß|ss)waren|m(ü|ue)hle|tiefk(ü|ue)hl|kaufland|edeka|rewe|lidl|aldi");
    private static readonly Regex LogRe = R(@"logisti|spedition|transport|lager|distribution|fracht|cargo|paket|\bpost\b|\bdhl\b|\bups\b|\bdpd\b|hermes|\bgls\b|amazon|umschlag|warehouse|depot|verteilzentrum");
    /// <summary>Lager und Großhandel einer Handelskette („Transgourmet Rewe Logistikzentrum“): ein Großhandelslager, kein Laden.</summary>
    private static readonly Regex HubRe = R(@"logisti|gro(ß|ss)handel|gro(ß|ss)markt|(zentral|auslieferungs|frische)lager|(verteil|waren|frische)zentrum|distribution");
    private static readonly HashSet<string> RetailShops = ["supermarket", "convenience", "department_store", "general", "doityourself", "hardware", "mall", "beverages", "chemist", "discount", "furniture", "garden_centre", "wholesale"];

    /// <summary>Art des Depots nach OSM: Originalfirma, sonst Kategorie, sonst Flächenart; dazu die Vorliebe
    /// unter den Firmen (Lebensmittel/Logistik) und eine Begründung.</summary>
    public static (string Kind, string? Brand, string Flavor, string Why) KindOf(CompanyEntry c)
    {
        var text = string.Join(" | ", c.Names);
        string Tag(string k) => c.Tags.TryGetValue(k, out var v) ? v : "";
        var all = text + " | " + string.Join(" | ", c.Tags.Values);
        string flavor = FoodRe.IsMatch(all) ? "food" : LogRe.IsMatch(all) ? "logistics" : "";
        foreach (var (re, kind, co) in Brands)
            if (c.Names.FirstOrDefault(re.IsMatch) is { } hit) return (kind, co, flavor, $"„{hit}“ = SCS-Firma {co}");
        // Spedition/Transportfirma (company=transport): Platz für die Garage des Spielers
        if (Tag("company").Split(';').Any(v => v.Trim() == "transport"))
            return ("garage", null, "logistics", "Spedition (company=transport)");
        var ind = Tag("industrial"); var shop = Tag("shop"); var craft = Tag("craft");
        if (ChemRe.IsMatch(text) || ind.Contains("chemical") || ind.Contains("oil") || ind.Contains("refinery"))
            return ("chemical", null, flavor, "Chemie" + Hint(text, ChemRe));
        if (SteelRe.IsMatch(text) || ind.Split(';').Any(SteelIndustry.Contains)) return ("steel", null, flavor, "Gießerei/Stahl" + Hint(text, SteelRe));
        // Fahrzeugbau, Lkw-Werkstatt: Baumaschinen-Service, keine Baustelle
        if (WorkshopRe.IsMatch(text) || shop.Split(';').Any(t => t is "truck_repair" or "truck"))
            return ("construction", null, "workshop", "Fahrzeugbau/Werkstatt" + Hint(text, WorkshopRe));
        if (BauRe.IsMatch(text) || ind.Contains("construction") || ind.Contains("building_materials") || craft.Contains("builder") || craft.Contains("construction"))
            return ("construction", null, flavor, "Bau" + Hint(text, BauRe));
        bool store = c.Landuse == "retail" || shop.Split(';').Any(RetailShops.Contains), retail = store || MarketRe.IsMatch(text) && !HubRe.IsMatch(text);
        // Supermärkte (Aldi, Lidl, Rewe, Edeka …) bekommen EuroGoodies, übriger Handel Kaarfor/Sellplan
        bool grocery = MarketRe.IsMatch(text) || shop.Split(';').Any(t => t is "supermarket" or "convenience" or "grocery");
        // das größte Haus mit Namen ist ein Möbelhaus
        if (retail && !grocery && c.Named.FirstOrDefault(n => n.Source == "building") is { } big && big.Tags.GetValueOrDefault("shop", "").Split(';').Contains("furniture"))
            return ("furniture", null, "", $"Möbelhaus („{big.Brand ?? big.Name ?? big.Operator}“)");
        if (retail) return ("retail", null, grocery ? "grocery" : "", (c.Landuse == "retail" ? "landuse=retail" : "Handel" + (shop != "" ? $" (shop={shop})" : Hint(text, MarketRe))) + (grocery ? ", Supermarkt" : ""));
        return ("warehouse", null, flavor, $"landuse={c.Landuse}" + (flavor != "" ? $", {(flavor == "food" ? "Lebensmittel" : "Logistik")}" : ""));

        static string Hint(string t, Regex re) => re.Match(t) is { Success: true } m ? $" („{m.Value}“)" : "";
    }

    /// <summary>Depots in der Reihenfolge, in der sie für eine Art versucht werden.</summary>
    private static IEnumerable<DepotDef> OptionsFor(string kind, string? brand, string flavor = "")
    {
        if (brand is not null)
            foreach (var d in DepotCatalog.Where(d => d.Kind == kind && d.Companies.Any(c => c.Token == brand))) yield return d;
        string[] kinds = kind switch
        {
            "retail" => ["retail", "warehouse"],
            "construction" => ["construction", "warehouse"],
            "chemical" => ["chemical", "warehouse"],
            "steel" => ["steel", "warehouse", "retail"],
            "furniture" => ["furniture", "retail", "warehouse"],
            // Spedition: Garage (eine je Stadt), sonst Lager (Logistik → Stokes)
            "garage" => ["garage", "warehouse", "retail"],
            // Lager passt nicht: kleinerer Supermarkt (EuroGoodies) – Eingang an anderer Stelle
            _ => ["warehouse", "retail"],
        };
        foreach (var k in kinds)
            foreach (var d in DepotCatalog.Where(d => d.Kind == k && !(flavor == "workshop" && d.Prefab.Unit.StartsWith("d_con")))) yield return d;
    }

    // ------------------------------------------------------------------ Lage

    /// <summary>
    /// Wählt für jede Firmenfläche Depot und Stelle, teilt die Straße davor für die Einmündung und legt
    /// die Zufahrt an (Plan entsteht in <see cref="Find"/> wie bei <see cref="GASB"/>).
    /// </summary>
    public static int PrepareDepots(List<RoadEntry> roads, Func<string, PrefabDescriptor> ppdOf, TerrainGridEntry? dem, List<string> warnings)
    {
        DepotPlans.Clear(); DepotZones.Clear(); ParkRowZones.Clear(); ParkRowItems.Clear(); ParkRowsRemoved = 0; CompanyDefs.Clear(); JoinedGates.Clear();
        if (!UseDepots || CompanySites.Count == 0 && GaragePlaces.Count == 0) return 0;
        var shapes = new Dictionary<DepotDef, DepotShape>();
        foreach (var d in DepotCatalog)
        {
            if (d.Kind == "garage" && GaragePlaces.Count == 0 || d.Kind != "garage" && CompanySites.Count == 0) continue;
            try
            {
                if (ShapeOf(ppdOf(d.Prefab.PpdPath), d.Entrance, d.Second) is { } s) shapes[d] = s;
                else warnings.Add($"Info: Depot {d.Prefab.Unit} ({d.Name}): kein Umriss/Eingang in der .ppd – nicht verwendet");
            }
            catch (FileNotFoundException) { warnings.Add($"Info: Depot {d.Prefab.Unit} ({d.Name}): .ppd fehlt ({d.Prefab.PpdPath}) – nicht verwendet"); }
        }
        // Straßenachsen dicht abgetastet (Raster 50 m) samt Umrissen der schon gewählten Depots
        var grid = BuildGrid(roads);
        var stations = Stations.Select(a => a.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList()).Where(q => q.Count >= 3).ToList();
        int placed = 0;
        var cityPlaces = CityPlaces(roads);
        var garageAt = new HashSet<long>();      // Orte (OSM-Id), die schon eine Garage haben
        foreach (var site in CompanySites.OrderBy(s => s.ReachM))
        {
            var poly = site.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
            if (poly.Count < 3) continue;
            var (kind, brand, flavor, why) = KindOf(site);
            // Garage nur, wenn die nächste künftige Stadt (bis 3 km) noch keine hat
            PlaceEntry? gcity = null;
            if (kind == "garage")
            {
                var cen = Centroid(poly);
                var near = cityPlaces.Where(t => Vector2.Distance(t.At, cen) < 3000f).OrderBy(t => Vector2.Distance(t.At, cen)).Select(t => t.P).FirstOrDefault();
                if (near is null) why += " – keine Stadt der Karte bis 3 km, daher keine Garage";
                else if (garageAt.Contains(near.Osm)) why += $" – {near.Name} hat schon eine Garage";
                else gcity = near;
            }
            string name = $"Firmenfläche w{site.OsmWay}";
            // größtes Firmengebäude (nicht auf Tank-/Rastanlagen), sonst die Mitte der Fläche
            var main = site.Buildings.OrderByDescending(b => b.Area).Select(b => new Vector2((float)b.Center[0], (float)b.Center[1]))
                .Where(c => !stations.Any(st => Inside(c, st))).DefaultIfEmpty(Centroid(poly)).First();
            DepotPlan? plan = null;
            var tried = new List<string>();
            var rings = Snapshot(roads);
            if (site.Gated && OpenRings(roads, poly) > 0) grid = BuildGrid(roads); else rings = null;
            // Depot an der gefundenen Stelle: Zufahrt, Tore und Wege; false: geht nicht, alles wie vorher
            bool Place(DepotDef def, Spot spot, string lead, bool isGarage, List<BuildingEntry>? replaced = null)
            {
                long node = synthDepot--;
                var before = Snapshot(roads);
                if (MakeAccess(roads, spot, node, $"depot{site.OsmWay}", out var how) is not { } access) return false;
                how = lead + how;
                RoadEntry? access2 = null;
                if (spot.Host2 is { } h2 && spot.Link2 is { } l2 && roads.Contains(h2))
                {
                    access2 = RouteLink(roads, h2, spot.S2, spot.AtStart2, l2, synthDepot--, spot.Y, out var how2);
                    if (access2 is not null) how += $"; zweites Tor {how2}";
                }
                plan = new DepotPlan { Site = site, Def = def, Brand = def.Companies.Any(c => c.Token == brand) ? brand : null, Why = why, Flavor = flavor,
                                       Kind = isGarage ? "garage" : kind == "garage" ? "warehouse" : kind, PlaceName = isGarage ? gcity!.Name : null,
                                       Node = node, Access = access, Access2 = access2, Tee = !spot.End, Zone = spot.Zone, Y = spot.Y, Side = spot.Side };
                DepotPlans.Add(plan);
                if (isGarage) garageAt.Add(gcity!.Osm);
                // Wege auf der Fläche, die dem Depot weichen, kürzen; Raster neu (nächste Depots halten Abstand)
                bool out0 = LeadsOut(roads, access, poly, site.Gated); int notes = warnings.Count;
                int trimmed = TrimAround(roads, spot, poly, access, warnings, site.Gated, access2);
                if (out0 && !LeadsOut(roads, access, poly, site.Gated))
                {
                    // die gekürzten Wege waren der einzige Anschluss
                    if (DepotDebug) Console.Error.WriteLine($"DEPOTSPOT {name} {def.Prefab.Unit}: ohne Anschluss, zurück");
                    DepotPlans.Remove(plan); if (isGarage) garageAt.Remove(gcity!.Osm);
                    warnings.RemoveRange(notes, warnings.Count - notes); Restore(roads, before); grid = BuildGrid(roads); plan = null;
                    return false;
                }
                grid = BuildGrid(roads);
                if (replaced is not null)
                {
                    plan.Replaced = replaced; GarageBuildings.RemoveAll(replaced.Contains);
                    how = $"an der Stelle des Gebäudes {replaced[0].Osm.Split('/')[0]} {how}";
                }
                if (trimmed > 0) how += $", {trimmed} Wege auf der Fläche gekürzt";
                if (site.Gated) how += $" (Firmenfläche mit Straße hinein: nur an Straßen mind. {GateDepth:0} m auf der Fläche)";
                warnings.Add($"Info: {name} ({why}): {(isGarage ? $"Garage für {gcity!.Name}," : "Depot")} {def.Prefab.Unit} „{def.Name}“ {how}" +
                             $" (Mitte {Vector2.Distance(Centroid(spot.Zone), main):0} m vom größten Gebäude, {spot.Inside:P0} auf der Fläche)" +
                             (brand is not null && plan.Brand is null ? $" – Originalfirma {brand} passt nicht auf die Fläche" : "") +
                             (def.Dlc is { } dlc ? $" – Firma setzt {dlc} voraus" : ""));
                placed++;
                return true;
            }
            // Möbelhaus, Gießerei: Depot mit eigenem Haus an der Stelle des Gebäudes
            if (HouseSpot(roads, poly, [.. OptionsFor(kind, brand, flavor).Where(d => d.Body is not null)], shapes, grid, stations, dem, site.Gated, name) is { } house
                && Place(house.Def, house.Spot, "", false, house.Of.Parts)) continue;
            // zwei Straßen hinein: zuerst beide auf dem Grundstück zu einer Straße verbinden und das Depot daran hängen
            // (Kreuzungen draußen wie in OSM); passt dort keins, alles zurück und wie bisher
            for (int attempt = 0; attempt < 2 && plan is null; attempt++)
            {
                bool joinedNow = false;
                RoadsSnap? snap = null;
                string joinHow = "";
                if (attempt == 0)
                {
                    if (!GateJoin || !site.Gated || GateRoads(roads, poly).Count < 2) continue;
                    snap = Snapshot(roads);
                    if (JoinGates(roads, poly, out joinHow) is null) { Restore(roads, snap); continue; }
                    joinedNow = true;
                    grid = BuildGrid(roads);
                }
                // zwei Straßen hinein: Depots mit zweitem Tor zuerst (beide Einfahrten wie in echt)
                bool twoGates = site.Gated && GateRoads(roads, poly).Count >= 2;
                // Depot mit zwei Toren zuerst nur, wenn beide Tore angeschlossen werden; sonst die übrigen wie bisher (zweiter Durchgang:
                // alles, falls sonst keins passt)
                var opts = OptionsFor(kind, brand, flavor).Where(d => d.Body is null).Distinct().OrderBy(d => d.Second is null ? 1 : twoGates ? 0 : 2).ToList();
                // zuerst jedes Depot, das weder große Hallen noch längere Wege des Geländes überdeckt, dann erst eins darauf
                var runs = opts.Select(d => (Def: d, Pass: 0)).Concat(opts.Where(d => d.Second is not null && twoGates).Select(d => (Def: d, Pass: 1))).ToList();
                bool halls = site.Gated || HallsNear(poly.Min(v => v.X), poly.Max(v => v.X), poly.Min(v => v.Y), poly.Max(v => v.Y)).Count > 0;
                foreach (var (first, pass, keep) in (halls ? runs.Select(x => (x.Def, x.Pass, true)) : []).Concat(runs.Select(x => (x.Def, x.Pass, false))))
                {
                    if (plan is not null) break;
                    var def = first;
                    if (!shapes.TryGetValue(def, out var shape)) continue;
                    bool isGarage = def.Kind == "garage";
                    if (isGarage && gcity is null) continue;
                    tried.Add(def.Prefab.Unit);
                    if (BestDepotSpot(roads, poly, shape, main, grid, stations, dem, yardService: true, label: $"{name} {def.Prefab.Unit}",
                                      maxRelief: isGarage ? GarageMaxRelief : DepotMaxRelief, maxOffset: isGarage ? GarageMaxOffset : DepotMaxOffset,
                                      gated: site.Gated, keepHalls: keep) is not { } spot) continue;
                    if (pass == 0 && twoGates && def.Second is not null && spot.Link2 is null) continue;
                    // überdeckt es viel vom Gelände, passt vielleicht ein anderes Depot daneben
                    if (spot.Cover > MuchCovered && !isGarage)
                        foreach (var other in opts.Where(o => o != first && o.Kind != "garage" && !(o.Second is not null && twoGates) && shapes.ContainsKey(o)))
                            if (BestDepotSpot(roads, poly, shapes[other], main, grid, stations, dem, bound: spot.Score, yardService: true, label: $"{name} {other.Prefab.Unit}", gated: site.Gated, keepHalls: keep)
                                is { } beside && beside.Cover < spot.Cover / 2) { spot = beside; def = other; break; }
                    if (DepotDebug) Console.Error.WriteLine(FormattableString.Invariant($"DEPOTSPOT {name} {def.Prefab.Unit} {spot.Host.Id} s={spot.S:0} Ende={spot.End} ext={spot.Ext:0} Tor=({spot.EntranceAt.X:0},{spot.EntranceAt.Y:0}) Umriss=({string.Join(" ", spot.Zone.Select(v => FormattableString.Invariant($"{v.X:0}/{v.Y:0}")))}) umgelegt={spot.Link?.Length ?? 0} Wertung={spot.Score:0} überdeckt={spot.Cover:0} sparsam={keep}"));
                    if (!Place(def, spot, joinedNow ? joinHow + "; " : "", isGarage)) continue;
                    break;
                }
                if (joinedNow && plan is null) { Restore(roads, snap!); JoinedGates.Clear(); grid = BuildGrid(roads); }
            }
            if (plan is null && rings is not null) { Restore(roads, rings); grid = BuildGrid(roads); }
            if (plan is null)
                warnings.Add($"Info: {name} ({why}): kein Depot – {(tried.Count == 0 ? "keine Depot-.ppd" : $"kein Platz für {string.Join("/", tried.Distinct())} " +
                    (site.Gated ? $"an einer Straße mind. {GateDepth:0} m auf der Fläche (Firmenfläche mit Straße hinein: keine Einfahrt von außen)"
                                : "an einer Straße 1+1 vor der Fläche, an einer Hofstraße oder am Ende einer Zufahrt") +
                    $" (mind. {DepotInside:P0} auf der Fläche, frei von Straßen, Gelände eben)")}");
        }
        // Garagen gehören an Speditionen (company=transport). Gibt es dort keine, zum Testen Garagen auf Äckern an den
        // größten Städten – ohne Garage bietet das Spiel vermutlich keine Startstadt an (OSM2ETS_GARAGE_FALLBACK=0: aus)
        if (DepotPlans.Any(d => d.IsGarage))
            warnings.Add($"Info: Garagen an {DepotPlans.Count(d => d.IsGarage)} Speditionen (company=transport); keine Ersatz-Garagen auf Äckern");
        else if (GarageFallback)
            placed += PlaceGarages(roads, shapes, ref grid, stations, dem, warnings);
        else if (GaragePlaces.Count > 0)
            warnings.Add("Info: keine Spedition (company=transport) mit Platz für eine Garage; Ersatz-Garagen abgeschaltet (OSM2ETS_GARAGE_FALLBACK=0)");
        return placed;
    }

    /// <summary>Zufahrt zur gewählten Stelle: am freien Straßenende (ggf. verlängert) oder mit neuer Einmündung
    /// (Straße geteilt) und <see cref="DepotAccess"/> m Zufahrt. <c>null</c>, wenn die Straße nicht zu teilen ist.</summary>
    private static RoadEntry? MakeAccess(List<RoadEntry> roads, Spot spot, long node, string id, out string how)
    {
        RoadEntry access;
        if (spot.Link is { } link)
        {
            how = "";
            if (RouteLink(roads, spot.Host, spot.S, spot.AtStart, link, node, spot.Y, out var note) is not { } lh) return null;
            how = note;
            return lh;
        }
        if (spot.End)
        {
            // am freien Ende einer Straße (Zufahrt aus OSM), ggf. geradeaus verlängert
            access = spot.Host;
            if (spot.Ext < -0.5f)
            {
                // gekürzt: die letzten Meter lägen im Depot
                if (!spot.AtStart) Connector.Reverse(access);
                bool ok = Interchanges.TrimStartExact(access, -spot.Ext);
                if (!spot.AtStart) Connector.Reverse(access);
                if (!ok) { how = $"{access.Id} nicht zu kürzen"; return null; }
                access.LengthM = Interchanges.ArcLengthOf(access);
            }
            if (access.Role == MappingConfig.VisibleRole)
            {
                // Service-Weg der Fläche wird Zufahrt: befahrbar und im Navi
                access.Role = "connector";
                foreach (var x in access.Runs) x.Role = "connector";
            }
            var pts = access.Points;
            var endPt = spot.AtStart ? pts[0] : pts[^1];
            if (spot.Ext > 0.5f)
            {
                double[] ext = [endPt[0] + spot.Side.X * spot.Ext, endPt[1], endPt[2] + spot.Side.Y * spot.Ext];
                if (spot.AtStart)
                {
                    pts.Insert(0, ext);
                    foreach (var x in access.Runs) { if (x.From > 0) x.From++; x.To++; }
                }
                else
                {
                    pts.Add(ext);
                    access.Runs[^1].To = pts.Count - 1;
                }
                access.LengthM = Interchanges.ArcLengthOf(access);
            }
            var info = new EndInfo { Kind = "node", OsmNode = node };
            if (spot.AtStart) access.Start = info; else access.End = info;
            how = $"am Ende von {access.Id}" + (spot.Ext > 0.5f ? $" ({spot.Ext:0} m verlängert)" : spot.Ext < -0.5f ? $" ({-spot.Ext:0} m gekürzt)" : "");
            return access;
        }
        var host = spot.Host;
        long at = synthDepot--;
        FuelTees.Add(at);
        var p = PointAlong(host, true, (float)spot.S);
        var hostRun = RunAtArc(host, spot.S);
        var far = SplitAtArc(host, spot.S, at);
        how = "";
        if (far is null) return null;
        far.Id = host.Id + "d"; roads.Add(far);
        var run = hostRun.Span(0, 2);
        run.Oneway = false; run.Bridge = false; run.Tunnel = false; run.Layer = 0; run.Ref = null;
        run.Lanes = null; run.LanesForward = null; run.LanesBackward = null; run.OsmLanes = null;
        run.Sidewalk = null; run.Shoulder = null; run.Access = null; run.Service = null; run.Width = null;
        run.OsmWays = [];
        float y = spot.Y; var side = spot.Side; float accLen = spot.Ext > 0 ? spot.Ext : DepotAccess;
        access = new RoadEntry
        {
            Id = id, Chain = host.Chain, Piece = 0, Role = host.Role,
            Start = new EndInfo { Kind = "node", OsmNode = at }, End = new EndInfo { Kind = "node", OsmNode = node },
            Points = [[p.X, y, p.Y], [p.X + side.X * accLen / 2, y, p.Y + side.Y * accLen / 2], [p.X + side.X * accLen, y, p.Y + side.Y * accLen]],
            Runs = [run],
        };
        if (spot.Path is { } path)
        {
            access.Points = [[p.X, y, p.Y], .. path.Select(q => new double[] { q.X, y, q.Y })];
            run.To = path.Length; accLen = (float)Interchanges.ArcLengthOf(access);
        }
        access.LengthM = accLen;
        roads.Add(access);
        how = $"mit Einmündung an {host.Id} und {accLen:0} m Zufahrt";
        return access;
    }

    /// <summary>Die Wege aus <paramref name="loose"/>, über die die Zufahrt zum übrigen Straßennetz führt (kürzeste Verbindung); keine, wenn sie
    /// selbst dort anschließt: Beginnt sie an einem Hofweg, muss dessen Stück bis zur Straße bleiben. <paramref name="other"/>: Zufahrt zum
    /// zweiten Tor; sie führt auch nur zum Depot.</summary>
    private static List<RoadEntry> WayOut(List<RoadEntry> roads, RoadEntry access, HashSet<RoadEntry> loose, RoadEntry? other = null)
    {
        var ends = EndsOf(roads); var start = new[] { access.Start, access.End }.Where(e => e is { Kind: "node", OsmNode: >= 0 }).Select(e => e!.OsmNode!.Value).ToList();
        bool Out(long id) => ends.GetValueOrDefault(id, []).Any(e => e.R != access && e.R != other && !loose.Contains(e.R) && e.R.Role != MappingConfig.VisibleRole && !e.R.Runs.All(DepotMinor));
        if (start.Count == 0 || start.Any(Out)) return [];
        var best = start.Distinct().ToDictionary(n => n, _ => 0.0); var from = new Dictionary<long, RoadEntry>(); var open = new PriorityQueue<long, double>();
        foreach (var n in best.Keys) open.Enqueue(n, 0);
        while (open.TryDequeue(out var n, out var d))
        {
            if (d > best[n]) continue;
            if (Out(n))
            {
                var path = new List<RoadEntry>();
                while (from.TryGetValue(n, out var r)) { path.Add(r); n = r.Start?.OsmNode == n ? r.End!.OsmNode!.Value : r.Start!.OsmNode!.Value; }
                return path;
            }
            foreach (var (r, st) in ends.GetValueOrDefault(n, []))
                if (loose.Contains(r) && (st ? r.End : r.Start) is { Kind: "node", OsmNode: long m } && d + Interchanges.ArcLengthOf(r) is var q && q < best.GetValueOrDefault(m, double.MaxValue))
                { best[m] = q; from[m] = r; open.Enqueue(m, q); }
        }
        return [];
    }

    private static bool Touch(RoadEntry a, RoadEntry b) =>
        new[] { a.Start, a.End }.Any(e => e is { Kind: "node", OsmNode: long id } && (b.Start?.OsmNode == id || b.End?.OsmNode == id));

    /// <summary>Kommt man von der Zufahrt auf eine Straße, die dem Depot nicht weicht?</summary>
    private static bool LeadsOut(List<RoadEntry> roads, RoadEntry access, List<Vector2> poly, bool gated)
    {
        var ends = EndsOf(roads); var seen = new HashSet<RoadEntry> { access }; var open = new Stack<RoadEntry>([access]);
        while (open.TryPop(out var r))
            foreach (var e in new[] { r.Start, r.End })
                foreach (var (x, _) in e is { Kind: "node", OsmNode: long id } ? ends.GetValueOrDefault(id, []) : [])
                {
                    if (x.Role is MappingConfig.VisibleRole or "rail" || x.Runs.All(DepotMinor) || !seen.Add(x)) continue;
                    if (!Yields(x, poly, roads, gated)) return true;
                    open.Push(x);
                }
        return false;
    }

    /// <summary>Wege auf der Fläche, die dem Depot weichen, sowie Feld-/Fußwege über Einmündung und Zufahrt kürzen.</summary>
    private static int TrimAround(List<RoadEntry> roads, Spot spot, List<Vector2> poly, RoadEntry access, List<string> warnings, bool gated = false,
                                  RoadEntry? access2 = null)
    {
        int trimmed = TrimForDepot(roads, spot.Zone.ToList(), r => Yields(r, poly, roads, gated), warnings);
        if (spot.Link is { } link)
        {
            // die übrigen Service-Wege des Grundstücks entfallen: sie führten zu dem, was jetzt das Depot ist, und ihre
            // Anschlüsse lägen oft zu dicht an anderen Kreuzungen. Die Einfahrt eines Parkplatzes neben dem Depot bleibt
            var loose = roads.Where(o => o != access && o != access2 && o.Runs.All(x => x.Highway == "service" && !DepotMinor(x)) && !o.Runs.All(x => x.Service == "parking_entry") && Yields(o, poly, roads, gated)).ToHashSet();
            loose.ExceptWith(WayOut(roads, access, loose, access2));
            if (access2 is not null) loose.ExceptWith(WayOut(roads, access2, loose, access));
            foreach (var o in roads.Where(loose.Contains).ToList())
            {
                roads.Remove(o); trimmed++;
                // wo nur noch zwei Straßen zusammenkommen, wieder eine durchgehende (sonst kurze Stücke neben Kreuzungen)
                foreach (var e in new[] { o.Start, o.End })
                    if (e is { Kind: "node", OsmNode: long id } && access2?.Start?.OsmNode != id && access2?.End?.OsmNode != id) JoinAt(roads, id);
            }
            // umgelegte Zufahrt: Feld-/Fußwege auf ihr weichen
            foreach (var (acc, lk) in new[] { (access, link), (access2, spot.Link2) })
            {
                if (acc is null || lk is null) continue;
                var a = P(acc.Points[^(lk.Length + 1)]);
                foreach (var (p, q) in lk.Prepend(a).Zip(lk))
                    trimmed += TrimForDepot(roads, Corridor(p, q, 5f), r => r != access && r != access2 && r.Runs.All(DepotMinor), warnings);
            }
            return trimmed;
        }
        if (spot.Path is { } path)
        {
            var a = P(access.Points[0]); bool first = true;
            foreach (var q in path)
            {
                trimmed += TrimForDepot(roads, Corridor(a, q, first ? DepotTeeHalf : 5f), r => r != access && !Touch(r, access)
                    && (r.Runs.All(DepotMinor) || r.Runs.All(x => x.Highway == "service" || DepotMinor(x)) && Yields(r, poly, roads, gated)), warnings);
                a = q; first = false;
            }
            return trimmed;
        }
        var e0 = spot.Zone.Length > 0 ? spot.EntranceAt : default;
        var from = e0 - spot.Side * (spot.End || spot.Ext > 0 ? MathF.Max(spot.Ext, 0) : DepotAccess);
        if (!spot.End || spot.Ext > 0.5f)
            trimmed += TrimForDepot(roads, Corridor(from, e0, spot.End ? 5f : DepotTeeHalf),
                                    r => r != access && !Touch(r, access) && (r.Runs.All(DepotMinor) || r.Runs.All(x => x.Highway == "service" || DepotMinor(x)) && Yields(r, poly, roads, gated)), warnings);
        return trimmed;
    }

    // ------------------------------------------------------------------ Garagen

    /// <summary>Orte, Bodenbedeckung (Äcker, Wiesen) und Gebäude aus dem Zwischenformat (setzt MapWriter).</summary>
    public static List<PlaceEntry> GaragePlaces = [];
    public static List<LandcoverEntry> GarageFields = [];
    public static List<BuildingEntry> GarageBuildings = [];
    /// <summary>Höchstens so viele Garagen je Karte (OSM2ETS_GARAGES=n), mindestens so weit auseinander (m), höchstens so
    /// weit (m) vom Ortsmittelpunkt entfernt.</summary>
    public static int GarageMax = int.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_GARAGES"), out var gm) ? gm : 4;
    /// <summary>Wie <c>cities</c> der Zuordnung: Orte dieser Arten höchstens so weit (m) von einer Straße der Karte
    /// werden Städte – nur für sie lohnt eine Garage (ohne Stadt ist sie ohne Funktion). <c>null</c>: keine Städte.</summary>
    public static CitySpec? GarageCities;
    /// <summary>Ohne Spedition (company=transport) Ersatz-Garagen auf Äckern an den größten Städten (zum Testen).</summary>
    public static bool GarageFallback = Environment.GetEnvironmentVariable("OSM2ETS_GARAGE_FALLBACK") != "0";

    /// <summary>Orte, die Stadt der Karte werden (wie Cities.Apply: Art in <c>cities.size</c>, bis <c>cities.near_road</c>
    /// an einer Straße des Navi-Netzes), nach Rang (Stadt, Kleinstadt, Dorf), Einwohnern und Gebäuden im Umkreis von 1 km.</summary>
    private static List<(PlaceEntry P, Vector2 At, int N)> CityPlaces(List<RoadEntry> roads)
    {
        if (GarageCities is not { } cs || GaragePlaces.Count == 0) return [];
        static int Rank(string? k) => k switch { "city" => 0, "town" => 1, "village" => 2, _ => 9 };
        var segs = new List<(Vector2 A, Vector2 B)>();
        foreach (var r in roads)
        {
            if (r.Points.Count < 2 || MapWriter.IsRail(r) || r.Runs.All(DepotMinor) || r.Runs.All(x => x.Access is not null)) continue;
            for (int i = 1; i < r.Points.Count; i++) segs.Add((P(r.Points[i - 1]), P(r.Points[i])));
        }
        static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a; float l2 = ab.LengthSquared();
            float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
            return Vector2.Distance(p, a + ab * t);
        }
        var bld = GarageBuildings.Select(b => new Vector2((float)b.Center[0], (float)b.Center[1])).ToList();
        return GaragePlaces.Where(p => p.Place is not null && cs.Size.ContainsKey(p.Place) && Rank(p.Place) < 9)
            .Select(p => (P: p, At: new Vector2((float)p.Position[0], (float)p.Position[1])))
            .Where(t => segs.Any(sg => SegDist(t.At, sg.A, sg.B) <= cs.Reach(t.P.Population)))
            .Select(t => (t.P, t.At, N: bld.Count(b => Vector2.DistanceSquared(b, t.At) < 1e6f)))
            .OrderBy(t => Rank(t.P.Place)).ThenByDescending(t => t.P.Population ?? 0).ThenByDescending(t => t.N).ThenBy(t => t.P.Osm).ToList();
    }
    public const float GarageSpacing = 4000f, GarageRadius = 1500f;
    /// <summary>Zweiter Versuch, wenn bis <see cref="GarageRadius"/> nirgends Platz war: so weit (m) vom Ort. Auf Karten
    /// nur mit Autobahn und Anschlussstraßen (L1) liegen die befahrbaren Straßen an den Anschlussstellen, oft 3 km
    /// und mehr von den Orten (Bayreuth-Nord: Ramsenthal, 3,1 km von Harsdorf).</summary>
    public const float GarageRadiusFar = 5000f;
    /// <summary>Garagenhof (75 × 101 m) darf mehr Gefälle haben als ein Depot (Böschungen ringsum): Spanne, Abstand zur Zufahrtshöhe (m).</summary>
    public const float GarageMaxRelief = 10f, GarageMaxOffset = 4f;
    private static readonly HashSet<string> GarageLand = ["farmland", "meadow", "grass", "brownfield", "greenfield"];

    /// <summary>
    /// Garagen (Firmensitz des Spielers; ohne Garage bietet das Spiel keine Startstadt an): für die größten Orte, die
    /// Stadt der Karte werden (Art in <c>cities.size</c>, bis <c>cities.near_road</c> an einer Straße; Stadt vor
    /// Kleinstadt vor Dorf, dann Einwohner, dann Zahl der Gebäude im Umkreis von 1 km) je eine Garage auf einem Acker,
    /// einer Wiese oder einer Firmenfläche ohne Depot bis <see cref="GarageRadius"/> m vom Ort (war nirgends Platz:
    /// bis <see cref="GarageRadiusFar"/> m), gesetzt wie ein Depot (Einmündung oder Straßenende am Navi-Netz, eben,
    /// frei von Straßen). Nur an Orten, denen voraussichtlich eine Firma zufällt (nächster Ort eines Firmen-Depots):
    /// den ersten Auftrag erzeugt das Spiel bei einer Firma in der Stadt des Firmensitzes („No valid offers found for
    /// player's HQ city“, v341). Höchstens <see cref="GarageMax"/>, Garagen und Orte mindestens
    /// <see cref="GarageSpacing"/> m auseinander. Die Stadt setzt <see cref="AssignGarages"/>.
    /// </summary>
    private static int PlaceGarages(List<RoadEntry> roads, Dictionary<DepotDef, DepotShape> shapes,
        ref Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, List<List<Vector2>> stations,
        TerrainGridEntry? dem, List<string> warnings)
    {
        if (GarageMax <= 0 || GaragePlaces.Count == 0 || !shapes.TryGetValue(GarageDef, out var shape)) return 0;
        var used = DepotPlans.Select(d => d.Site.OsmWay).ToHashSet();
        var cands = new List<(CompanyEntry Site, List<Vector2> Poly)>();
        foreach (var f in GarageFields)
        {
            if (!GarageLand.Contains(f.Kind) || f.Outer.Count < 4) continue;
            var poly = f.Outer.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
            if (MathF.Abs(SignedArea(poly)) < 6000f) continue;   // Garage 75 × 101 m, 75 % davon
            long id = long.TryParse(f.Osm.TrimStart('w', 'r', 'n'), out var v) ? v : 0;
            cands.Add((new CompanyEntry { OsmWay = id, Landuse = f.Kind, Points = f.Outer }, poly));
        }
        foreach (var s in CompanySites.Where(s => !used.Contains(s.OsmWay) && s.Points.Count >= 4))
            cands.Add((s, s.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList()));
        var places = CityPlaces(roads);
        if (places.Count == 0) return 0;
        // Orte mit Firma: je Firmen-Depot der nächste künftige Ort (so wählt AssignCompanies in der Regel die Stadt)
        var withCompany = new HashSet<long>();
        foreach (var d in DepotPlans.Where(d => !d.IsGarage && d.Zone.Length > 0))
        {
            var c = Centroid(d.Zone);
            withCompany.Add(places.MinBy(t => Vector2.Distance(t.At, c)).P.Osm);
        }
        var order = places.Where(t => withCompany.Count == 0 || withCompany.Contains(t.P.Osm)).ToList();
        var skipped = places.Where(t => !order.Contains(t)).Select(t => t.P.Name).ToList();
        var at = new List<Vector2>();
        var garages = new List<Vector2>();
        int n = 0, tried = 0;
        var noRoom = new List<string>();
        float lastRadius = GarageRadius;
        foreach (var radius in new[] { GarageRadius, GarageRadiusFar })
        {
            noRoom.Clear();
            lastRadius = radius;
            foreach (var (pl, pos, nb) in order)
            {
                if (n >= GarageMax) break;
                if (at.Any(g => Vector2.Distance(g, pos) < GarageSpacing)) continue;
                tried++;
                Spot? best = null; (CompanyEntry Site, List<Vector2> Poly)? bestSite = null;
                foreach (var c in cands.Where(c => !used.Contains(c.Site.OsmWay) && (Inside(pos, c.Poly) || DistToPoly(pos, c.Poly) < radius))
                                       .OrderBy(c => Inside(pos, c.Poly) ? 0 : DistToPoly(pos, c.Poly)))
                {
                    if (BestDepotSpot(roads, c.Poly, shape, pos, grid, stations, dem, step: 6f, bound: best?.Score ?? float.MaxValue,
                                      maxRelief: GarageMaxRelief, maxOffset: GarageMaxOffset, label: $"Garage {pl.Name} {c.Site.Landuse} w{c.Site.OsmWay}") is { } spot
                        && (best is null || spot.Score < best.Score)
                        && !garages.Any(g => Vector2.Distance(g, Centroid(spot.Zone)) < GarageSpacing))
                    { best = spot; bestSite = c; }
                }
                if (best is null) { noRoom.Add(pl.Name); continue; }
                var bs = bestSite!.Value;
                long node = synthDepot--;
                if (MakeAccess(roads, best, node, $"garage{pl.Osm}", out var how) is not { } access) { noRoom.Add(pl.Name); continue; }
                var plan = new DepotPlan { Site = bs.Site, Def = GarageDef, Kind = "garage", Why = bs.Site.Landuse, PlaceName = pl.Name,
                                           Node = node, Access = access, Tee = !best.End, Zone = best.Zone, Y = best.Y, Side = best.Side };
                DepotPlans.Add(plan);
                used.Add(bs.Site.OsmWay);
                int trimmed = TrimAround(roads, best, bs.Poly, access, warnings);
                grid = BuildGrid(roads);
                if (trimmed > 0) how += $", {trimmed} Wege gekürzt";
                at.Add(pos);
                garages.Add(Centroid(best.Zone));
                n++;
                warnings.Add($"Info: Garage bei {pl.Name} ({nb} Gebäude im Umkreis von 1 km): {GarageDef.Prefab.Unit} auf {bs.Site.Landuse} w{bs.Site.OsmWay} {how}" +
                             $" (Mitte {Vector2.Distance(Centroid(best.Zone), pos):0} m vom Ortsmittelpunkt, {best.Inside:P0} auf der Fläche" +
                             (radius > GarageRadius ? $"; bis {GarageRadius:0} m vom Ort war nirgends Platz" : "") + ")");
            }
            if (n > 0) break;
        }
        if (noRoom.Count > 0)
            warnings.Add($"Info: Garage bei {string.Join(", ", noRoom)}: kein Platz (Acker/Wiese/Firmenfläche bis {lastRadius:0} m vom Ort, " +
                         $"an einer Straße 1+1 des Navi-Netzes, Gelände höchstens {GarageMaxRelief:0} m Spanne, frei von Straßen, {GarageSpacing / 1000:0} km Abstand zu anderen Garagen)");
        if (skipped.Count > 0 && n > 0)
            warnings.Add($"Info: keine Garage bei {string.Join(", ", skipped)} – voraussichtlich keine Firma dort (erster Auftrag kommt aus der Stadt des Firmensitzes)");
        if (n == 0 && tried > 0) warnings.Add($"Warnung: keine Garage gesetzt ({order.Count} Orte versucht) – ohne Garage bietet das Spiel keine Startstadt an");
        return n;
    }

    private const float GridCell = 50f;
    /// <summary>Halbe Breite (m), auf der eine umgelegte Zufahrt frei von anderen Straßen ist.</summary>
    private const float LinkClear = 10f;

    /// <summary>Abtastpunkte (alle 2 m) aller Straßenachsen mit ihrem Mindestabstand zum Depot und der
    /// Straße; dazu die Umrisse der schon gewählten Depots (ohne Straße).</summary>
    private static Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> BuildGrid(List<RoadEntry> roads)
    {
        var g = new Dictionary<(int, int), List<(Vector2, float, RoadEntry?)>>();
        void Put(Vector2 q, float clear, RoadEntry? r)
        {
            var k = ((int)MathF.Floor(q.X / GridCell), (int)MathF.Floor(q.Y / GridCell));
            if (!g.TryGetValue(k, out var l)) g[k] = l = [];
            l.Add((q, clear, r));
        }
        foreach (var r in roads)
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                var a = P(r.Points[i]); var b = P(r.Points[i + 1]);
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
                float clear = DepotMinor(run) ? DepotPathClear : DepotRoadClear;
                int n = Math.Max(1, (int)(Vector2.Distance(a, b) / 2f));
                for (int k = 0; k <= n; k++) Put(a + (b - a) * ((float)k / n), clear, r);
            }
        foreach (var d in DepotPlans)
            for (int k = 0; k < d.Zone.Length; k++)
            {
                var a = d.Zone[k]; var b = d.Zone[(k + 1) % d.Zone.Length];
                int n = Math.Max(1, (int)(Vector2.Distance(a, b) / 2f));
                for (int j = 0; j < n; j++) Put(a + (b - a) * ((float)j / n), DepotRoadClear, null);
            }
        return g;
    }

    /// <summary>
    /// Weg auf der Firmenfläche, der dem Depot weichen darf: Feld-, Fuß- und Radwege, sonst Service-,
    /// Erschließungs- und Wohnstraßen (keine Brücke/Tunnel) mit einem freien Ende auf der Fläche (bis 15 m
    /// davor) – Zufahrten, die in OSM auf das Gelände führen. Nicht: Strecke, Anschluss- und Zufahrtsstraßen
    /// zu Prefabs (Tankstelle, andere Depots).
    /// </summary>
    /// <summary>Für Depots weichende Wege: wie IsMinorWay, dazu auch asphaltierte Feldwege.</summary>
    private static bool DepotMinor(RunEntry r) => IsMinorWay(r) || r.Highway == "track";
    private static bool Yields(RoadEntry r, List<Vector2> poly, List<RoadEntry> roads, bool gated = false)
    {
        if (r.Closed || r.Points.Count < 2 || r.Role is "core" or "link") return false;
        if (PendingGasB.Any(g => g.Access == r) || PendingGasR.Any(g => g.A0 == r || g.A1 == r) || DepotPlans.Any(d => d.Access == r || d.Access2 == r)) return false;
        if (r.Runs.All(DepotMinor)) return true;
        if (JoinedGates.Contains(r)) return false;
        // Firmenfläche mit Straße hinein: Service-Wege darauf gehören zur Firma – das Depot steht an ihrer Stelle
        if (gated && r.Runs.All(x => x.Highway == "service" && !x.Bridge && !x.Tunnel)
            && r.Points.Count(q => Inside(P(q), poly)) * 2 >= r.Points.Count) return true;
        if (r.Runs.Any(x => x.Bridge || x.Tunnel || x.Highway is not ("service" or "unclassified" or "residential" or "living_street" or "road" or "track"))) return false;
        foreach (var atStart in new[] { true, false })
        {
            var e = atStart ? r.Start : r.End;
            bool free = e is null || e.Kind == "cut" || e.Kind == "node" && e.OsmNode is long id
                && !roads.Any(o => o != r && (o.Start?.OsmNode == id || o.End?.OsmNode == id));
            var pe = P(atStart ? r.Points[0] : r.Points[^1]);
            if (free && (Inside(pe, poly) || DistToPoly(pe, poly) < 15)) return true;
        }
        return false;
    }

    /// <summary>
    /// Kürzt die weichenden Wege, die durch den Depotumriss (samt Mindestabstand) laufen: die Abschnitte
    /// darin entfallen, die Reste enden frei ("cut"). Reste kürzer als 10 m entfallen ganz, ebenso Reste von
    /// Straßen (keine Feld-/Fußwege) ohne Anschluss oder als Stummel unter <see cref="DepotStub"/> m.
    /// Zurück: Zahl der betroffenen Wege.
    /// </summary>
    private static int TrimForDepot(List<RoadEntry> roads, List<Vector2> zone, Func<RoadEntry, bool> yields, List<string> warnings)
    {
        int n = 0;
        var freed = new HashSet<long>();
        foreach (var r in roads.ToList())
        {
            if (!roads.Contains(r) || !yields(r)) continue;
            float clear = r.Runs.All(DepotMinor) ? DepotPathClear : DepotRoadClear;
            bool In(Vector2 q) => Inside(q, zone) || DistToPoly(q, zone) < clear;
            double len = Interchanges.ArcLengthOf(r);
            if (len < 0.5) continue;
            // Abschnitte im Depot (Bogenlängen, 1-m-Schritte)
            var iv = new List<(double A, double B)>();
            double? a0 = null;
            for (double t = 0; t <= len + 1e-6; t += 1)
            {
                bool inside = In(PointAlong(r, true, (float)Math.Min(t, len)));
                if (inside && a0 is null) a0 = Math.Max(0, t - 1);
                if (!inside && a0 is { } a) { iv.Add((a, t)); a0 = null; }
            }
            if (a0 is { } a1) iv.Add((a1, len));
            if (iv.Count == 0) continue;
            n++;
            if (DepotDebug) Console.Error.WriteLine($"DEPOTTRIM {r.Id} {string.Join(",", r.Runs.Select(x => x.Highway).Distinct())} len {len:0} im Depot " + string.Join(" ", iv.Select(x => $"{x.A:0}–{x.B:0}")));
            Densify(r, 2);
            // von hinten nach vorn: hinteren Rest abtrennen, Abschnitt im Depot verwerfen
            var keep = new List<RoadEntry>();
            RoadEntry? cur = r;
            foreach (var (a, b) in iv.OrderByDescending(x => x.A))
            {
                if (cur is null) break;
                double cl = Interchanges.ArcLengthOf(cur);
                if (b < cl - 0.5)
                {
                    var tail = SplitAtArc(cur, b, synthDepot--);
                    if (tail is not null) { tail.Start = new EndInfo { Kind = "cut" }; tail.Id = r.Id + "k" + keep.Count; keep.Add(tail); }
                    cur.End = new EndInfo { Kind = "cut" };
                }
                else if (cur.End?.OsmNode is long en) freed.Add(en);
                if (a > 0.5)
                {
                    var mid = SplitAtArc(cur, a, synthDepot--);
                    cur.End = new EndInfo { Kind = "cut" };
                    if (mid is null) { /* zu kurz zum Teilen: Rest bleibt */ }
                }
                else
                {
                    if (cur.Start?.OsmNode is long sn) freed.Add(sn);
                    roads.Remove(cur); cur = null;
                }
            }
            if (cur is not null) keep.Add(cur);
            bool minor = r.Runs.All(DepotMinor);
            foreach (var k in keep)
            {
                bool startFree = k.Start is null || k.Start.Kind == "cut", endFree = k.End is null || k.End.Kind == "cut";
                bool isolated = startFree && endFree;
                // Stummel einer Zufahrt, die jetzt am Depotzaun endet: weg (Feldwege dürfen bleiben)
                double kl = Interchanges.ArcLengthOf(k);
                if (DepotDebug) Console.Error.WriteLine($"DEPOTTRIM   Rest {k.Id} {kl:0} m frei {startFree}/{endFree}");
                if (kl < 10 || !minor && (isolated || kl < DepotStub && (startFree || endFree)))
                {
                    roads.Remove(k);
                    foreach (var e in new[] { k.Start, k.End }) if (e?.OsmNode is long id) freed.Add(id);
                }
                else if (!roads.Contains(k)) roads.Add(k);
            }
        }
        // Knoten mit nur noch zwei Straßen verbinden – nicht an Zufahrten zu Tankstelle oder Depot
        foreach (var id in freed)
        {
            var at = roads.Where(x => x.Start?.OsmNode == id || x.End?.OsmNode == id).ToList();
            if (at.Any(x => PendingGasB.Any(g => g.Access == x) || DepotPlans.Any(d => d.Access == x))) continue;
            JoinAt(roads, id);
        }
        return n;
    }

    private static RunEntry RunAtArc(RoadEntry r, double s)
    {
        double acc = 0;
        for (int i = 0; i + 1 < r.Points.Count; i++)
        {
            double d = Dist(r.Points[i], r.Points[i + 1]);
            if (acc + d >= s) return r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
            acc += d;
        }
        return r.Runs[^1];
    }

    private static Vector2 Centroid(IReadOnlyList<Vector2> p) => p.Aggregate(Vector2.Zero, (s, v) => s + v) / p.Count;

    private sealed record Spot(RoadEntry Host, double S, bool End, bool AtStart, float Ext, Vector2 Side, Vector2[] Zone, float Y, float Score)
    {
        public float Inside { get; init; }
        public Vector2 EntranceAt { get; init; }
        /// <summary>Anteil der Wertung für überdeckte große Hallen und Wege der Firma.</summary>
        public float Cover { get; init; }
        /// <summary>Firmenfläche mit Straße hinein: die Straße endet bei <see cref="S"/> (Teil zum OSM-Anschluss bleibt, ab
        /// <see cref="AtStart"/> = Anfang) und läuft über diese Punkte zum Depoteingang; der Rest auf der Fläche entfällt.</summary>
        public Vector2[]? Link { get; init; }
        /// <summary>Zweites Tor: weitere Straße hinein, ab <see cref="S2"/> (Seite <see cref="AtStart2"/> bleibt) zum Tor umgelegt.</summary>
        public RoadEntry? Host2 { get; init; }
        public double S2 { get; init; }
        public bool AtStart2 { get; init; }
        public Vector2[]? Link2 { get; init; }
        /// <summary>Einmündung mit Zufahrt in Bögen: Punkte nach der Einmündung bis zum Tor (<see cref="HouseSpot"/>).</summary>
        public Vector2[]? Path { get; init; }
    }

    /// <summary>Einmündung lieber an kleinen Straßen (m Zuschlag zur Wertung): Bundesstraße (primary) 40,
    /// Landes-/Staatsstraße (secondary) 20, Kreisstraße (tertiary) 10.</summary>
    private static float HostPenalty(RoadEntry r, double sx, bool end)
    {
        if (end) return 0;
        var hw = RunAtArc(r, sx).Highway;
        return hw switch { "primary" => 40, "secondary" => 20, "tertiary" => 10, _ => 0 };
    }

    /// <summary>Freies Straßenende vor dem Depot: so weit (m) darf die Straße geradeaus verlängert werden.</summary>
    private static readonly float[] DepotEndExt = [0, 5, 10, 15, 20, 30];
    /// <summary>Kürzungen (m) am freien Ende: Eingang so weit vor dem Ende, der Rest entfällt; bleiben mind. DepotEndKeep m.</summary>
    private static readonly float[] DepotEndTrim = [10, 20, 30, 40, 50, 60];
    private const float DepotEndKeep = 20f;
    /// <summary>Vorrang (m) für ein Depot am freien Ende einer Zufahrt vor einer neuen Einmündung.</summary>
    /// <summary>Wertungsbonus (m) für ein Depot am Ende einer Straße aus OSM – lieber die vorhandene Einfahrt als eine
    /// eigene Einmündung (wiegt die längere Zufahrt einer Einmündung, <see cref="DepthBonus"/>, auf).</summary>
    private const float DepotEndBonus = 40f;

    /// <summary>Sichtstück, das als Zufahrt taugt: nur Service-Wege (keine Fahrgassen, Nebenwege, Sperren), zur Hälfte auf
    /// der Fläche, an einem Ende an einer Straße des Navi-Netzes.</summary>
    /// <summary>Höhe der Straße <paramref name="s"/> m vom Ende (atStart: vom Anfang).</summary>
    private static double HeightAlong(RoadEntry r, bool atStart, float s)
    {
        var pts = r.Points; double acc = 0;
        for (int n = 0; n + 1 < pts.Count; n++)
        {
            var a = pts[atStart ? n : pts.Count - 1 - n]; var b = pts[atStart ? n + 1 : pts.Count - 2 - n];
            double d = Dist(a, b);
            if (acc + d >= s) { double t = d > 0 ? (s - acc) / d : 0; return a[1] + (b[1] - a[1]) * t; }
            acc += d;
        }
        return (atStart ? pts[^1] : pts[0])[1];
    }

    private static bool Promotable(RoadEntry r, List<Vector2> poly, Dictionary<long, List<RoadEntry>> ends)
    {
        if (r.Points.Count < 2 || !r.Runs.All(x => x.Highway == "service" && x.Access is null && !x.Oneway && !x.Bridge && !x.Tunnel && !DepotMinor(x)))
            return false;
        if (r.Points.Count(q => Inside(P(q), poly)) * 2 < r.Points.Count) return false;
        bool Nav(EndInfo? e) => e?.OsmNode is long id && ends.TryGetValue(id, out var l) && l.Any(o => o != r && o.Role != MappingConfig.VisibleRole);
        return Nav(r.Start) || Nav(r.End);
    }
    /// <summary>Umgelegte Zufahrt (Firmenfläche mit Straße hinein): Abtastung der Straße (m), Raster der Depoteingänge (m),
    /// gerades Stück vor dem Eingang (m), höchste Länge (m), Wertung je Meter.</summary>
    private const float LinkStep = 5f, LinkGrid = 8f, LinkLead = 15f, LinkMax = 150f, LinkPenalty = 0.3f, LinkArmMin = 30f, LinkGap = 12f, TwoGateBonus = 40f, MaxShift = 15f, LinkBend = 12f, Lead2 = 10f,
        LinkKeep = 20f, JoinMin = 30f;   // so viel der Straße hinein bleibt mindestens (Platz für das Kreuzungs-Prefab draußen)
    private static readonly int LinkDirs = int.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_LINKDIRS"), out var ld) ? ld : 8;
    private static float GapAngle(Vector2 a, Vector2 b) => MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));

    /// <summary>
    /// Beste Stelle für ein Depot. (1) Einmündung an einer Zweirichtungsstraße 1+1 (Platz für das T-Prefab
    /// wie bei der Tankstelle), Depot <see cref="DepotAccess"/> m dahinter quer zur Straße. (2) Freies Ende
    /// einer Straße (Zufahrt aus OSM endet an/auf der Fläche): Depot geradeaus am Ende, die Straße bis
    /// <see cref="DepotEndExt"/> m verlängert. Das Depot liegt zu mindestens <see cref="DepotInside"/> auf
    /// der Fläche, keine Straßenachse näher als <see cref="DepotRoadClear"/> m an seinem Umriss (bei (1) auch
    /// 4,5 m weiter weg – Universal-Einmündung), nicht auf Tank-/Rastanlagen, Gelände darunter höchstens
    /// <see cref="DepotMaxRelief"/> m unterschiedlich und im Mittel höchstens <see cref="DepotMaxOffset"/> m
    /// neben der Zufahrtshöhe. Wertung: Abstand der Depotmitte zum größten Firmengebäude (bei (2) abzüglich
    /// <see cref="DepotEndBonus"/>). <paramref name="gated"/> (Firmenfläche mit Straße hinein): Einmündung bzw.
    /// Straßenende mindestens <see cref="GateDepth"/> m auf der Fläche – keine Einfahrt von einer Straße außen herum.
    /// </summary>
    private static Spot? BestDepotSpot(
        List<RoadEntry> roads, List<Vector2> poly, DepotShape shape, Vector2 main,
        Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, List<List<Vector2>> stations, TerrainGridEntry? dem,
        float step = 2f, float bound = float.MaxValue, float maxRelief = DepotMaxRelief, float maxOffset = DepotMaxOffset,
        bool yardService = false, string label = "", bool gated = false, bool keepHalls = false)
    {
        var yieldsCache = new Dictionary<RoadEntry, bool>();
        bool Yield(RoadEntry? x) => x is not null && (yieldsCache.TryGetValue(x, out var y) ? y : yieldsCache[x] = Yields(x, poly, roads, gated)
            && !(keepHalls && gated && !x.Runs.All(DepotMinor) && Interchanges.ArcLengthOf(x) >= KeepWay));
        // Fuß- oder Radweg, der über das Grundstück hinausführt
        var walksCache = new Dictionary<RoadEntry, bool>();
        bool PublicWalk(RoadEntry? x) => x is not null && (walksCache.TryGetValue(x, out var y) ? y : walksCache[x] =
            x.Runs.All(q => IsMinorWay(q) && q.Highway != "track") && x.Points.Any(q => !Inside(P(q), poly)));
        // hinter einer umgelegten Zufahrt entfallen die übrigen Service-, Feld- und Fußwege (TrimAround), eine Straße bleibt
        bool Cleared(RoadEntry? x) => Yield(x) && x!.Runs.All(q => q.Highway == "service" || DepotMinor(q));
        var ends = new Dictionary<long, List<RoadEntry>>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e?.OsmNode is long id) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add(r);
        float Need(EndInfo? e) => NeedRoom(e, ends);
        // Fläche: Rahmen und Abtastpunkte des Depots (lokal, 6-m-Raster im Umriss)
        float px0 = poly.Min(v => v.X), px1 = poly.Max(v => v.X), pz0 = poly.Min(v => v.Y), pz1 = poly.Max(v => v.Y);
        var local = new List<Vector2>();
        {
            var ol = shape.Outline.ToList();
            float x0 = ol.Min(v => v.X), x1 = ol.Max(v => v.X), z0 = ol.Min(v => v.Y), z1 = ol.Max(v => v.Y);
            for (float x = x0 + 3; x < x1; x += 6)
                for (float z = z0 + 3; z < z1; z += 6)
                    if (Inside(new Vector2(x, z), ol)) local.Add(new Vector2(x, z));
        }
        float reach = shape.Outline.Max(v => Vector2.Distance(v, shape.Entrance)) + AccessLengths.Max() + 10;
        var gates = gated ? GateRoads(roads, poly) : [];
        // Service-Wege der Firma (befahrbar oder zu sehen)
        var siteWays = gated ? roads.Where(x => x.Runs.All(q => q.Highway == "service" && !DepotMinor(q)) && Yields(x, poly, roads, gated)).Select(x => (R: x, Len: (float)Interchanges.ArcLengthOf(x))).ToList() : [];
        var halls = HallsNear(px0 - reach, px1 + reach, pz0 - reach, pz1 + reach);
        var lots = LotsNear(px0 - reach, px1 + reach, pz0 - reach, pz1 + reach);
        // Hallen der Firma: Das Depot soll neben ihnen stehen, gleich an welcher Seite
        var ownHalls = halls.Where(h => Inside(h.Box.C, poly)).Select(h => h.Box).ToList();
        var crossSegs = new List<(Vector2 A, Vector2 B)>();
        foreach (var rr in roads)
        {
            if (rr.Runs.All(x => DepotMinor(x) || x.Highway == "service")) continue;
            for (int i = 0; i + 1 < rr.Points.Count; i++) crossSegs.Add((P(rr.Points[i]), P(rr.Points[i + 1])));
        }
        bool CrossesRoad(Vector2 a, Vector2 b)
        {
            foreach (var (c, d) in crossSegs)
            {
                float d1 = Cross2(b - a, c - a), d2 = Cross2(b - a, d - a), d3 = Cross2(d - c, a - c), d4 = Cross2(d - c, b - c);
                if ((d1 > 0) != (d2 > 0) && (d3 > 0) != (d4 > 0)) return true;
            }
            return false;
        }
        static float Cross2(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;
        Spot? best = null;
        float bestScore = bound;
        var why = DepotDebug ? new Dictionary<string, int>() : null;
        string cur = "";
        void No(string k)
        {
            if (why is not null) why[k] = why.GetValueOrDefault(k) + 1;
            if (DepotDebug2 && cur != "") Console.Error.WriteLine($"DEPOTTRY {cur}: {k}");
        }

        // Depot mit dem Eingang an e, aus dem Depot heraus Richtung outW; prüft und wertet
        void Try(RoadEntry r, double sx, bool end, bool atStart, float ext, Vector2 e, Vector2 outW, float y, float bonus, Vector2? alsoAt,
                 Vector2[]? link = null)
        {
            float th = Ang(outW) - Ang(shape.Out);
            cur = DepotDebug2 ? $"{r.Id} s={sx:0} end={end} ext={ext:0} e=({e.X:0},{e.Y:0}) out=({outW.X:0.00},{outW.Y:0.00})" : "";
            Vector2 W(Vector2 v, Vector2 at) => at + Rot(th, v - shape.Entrance);
            var zone = shape.Outline.Select(v => W(v, e)).ToArray();
            float score = (ownHalls.Count > 0 ? ownHalls.Min(h => h.Distance(Centroid(zone))) : Vector2.Distance(Centroid(zone), main)) - bonus + HostPenalty(r, sx, end);
            // auf der anderen Straßenseite als das größte Gebäude (Fläche über eine Straße hinweg gemappt): schlechter
            bool otherSide = CrossesRoad(Centroid(zone), main);
            if (otherSide) score += OtherSidePenalty;
            if (DepotDebug2) cur += $" sc={score:0} other={otherSide} host={HostPenalty(r, sx, end):0} best={bestScore:0}";
            float two = link is not null && shape.Entrance2 is not null && gates.Count >= 2 ? TwoGateBonus : 0, cover = 0;
            if (score - two >= bestScore) { No("schlechter"); return; }
            // neue Wege zum Depot: umgelegte Zufahrt ab der Straße, Verlängerung am Ende, Einmündung quer zur Straße
            if (OnHall(halls, zone, link is not null ? link.Prepend(PointAlong(r, true, (float)sx)).Zip(link) : [(e + outW * MathF.Max(ext, 0), e)]) is > 0 and var share)
            {
                score += HallPenalty * share; cover += HallPenalty * share;
                if (keepHalls && share > HallShare || score - two >= bestScore) { No("auf einer großen Halle"); return; }
            }
            int inside = 0;
            var samples = local.Select(v => W(v, e)).ToList();
            foreach (var s in samples) if (Inside(s, poly)) inside++;
            if (samples.Count == 0 || inside < (otherSide ? DepotInside : MainSideInside) * samples.Count) { No($"nicht auf der Fläche ({(samples.Count == 0 ? 0 : 100 * inside / samples.Count)} %)"); return; }
            if (lots.Count > 0)
            {
                var ring = zone.ToList();
                foreach (var (area, pts) in lots)
                {
                    float on = pts.Count(q => Inside(q, ring)) / (float)pts.Length;
                    if (on > LotShare && area >= LotKeep && area * (1 - on) < LotRest) { No("auf einem Parkplatz"); return; }
                    score += LotPenalty * on; cover += LotPenalty * on;
                }
                if (score - two >= bestScore) { No("schlechter (Parkplatz)"); return; }
            }
            // Wege auf dem Gelände, die es überdeckt, fehlen danach in der Karte; hinter einer umgelegten Zufahrt alle übrigen (TrimAround)
            if (gated)
            {
                // an zwei Tore kommen beide Straßen hinein
                bool Lost(RoadEntry x) => x != r && !(shape.Entrance2 is not null && gates.Any(g => g.R == x));
                if (keepHalls && link is not null && siteWays.Any(x => Lost(x.R) && x.Len >= KeepWay)) { No("umgelegte Zufahrt, übrige Wege entfielen"); return; }
                float under = link is not null ? WayPenalty * siteWays.Where(x => Lost(x.R)).Sum(x => x.Len) : WayPenalty * WaysUnder(zone, grid, x => x is not null && x != r && Yield(x) && !x.Runs.All(DepotMinor));
                score += under; cover += under;
                if (score - two >= bestScore) { No("überdeckt zu viele Wege"); return; }
            }
            // öffentliche Fuß- und Radwege: Wo das Depot auf ihnen läge, brächen sie an seinem Rand ab
            if (WalkPenalty * WaysUnder(zone, grid, PublicWalk, DepotPathClear) is > 0 and var walk)
            {
                score += walk; cover += walk;
                if (keepHalls && walk > WalkPenalty * KeepWalk || score - two >= bestScore) { No("auf einem Fußweg"); return; }
            }
            // was über die Fläche hinausragt, zählt wie Abstand (je 10 % 20 m)
            score += 200f * (1 - (float)inside / samples.Count);
            if (score >= bestScore) { No("schlechter"); return; }
            // frei von Straßen; am Straßenende zählt die eigene Zufahrt bis zum Eingang nicht
            float skip = end && link is null ? MathF.Max(ext, 0) + DepotRoadClear + 2 : 0;
            // umgelegte Straße: ihr Rest hinter dem Anschluss entfällt; der bleibende Teil hält Abstand (unten);
            // ebenso am gekürzten Ende (ext < 0: die letzten Meter der Straße liegen im Depot und entfallen)
            bool Ignore(RoadEntry? x) => (link is not null || end && ext < 0) && x == r || x != r && Yield(x);
            if (RoadHit(zone, grid, e, skip, outW, Ignore) || alsoAt is { } a2 && RoadHit(shape.Outline.Select(v => W(v, a2)).ToArray(), grid, e, skip, outW, Ignore))
            { No("Straße im Depot"); return; }
            if (link is not null)
            {
                var zl = zone.ToList();
                double len0 = Interchanges.ArcLengthOf(r);
                for (double q = atStart ? 0 : sx; q <= (atStart ? sx : len0); q += 2)
                {
                    var pq = PointAlong(r, true, (float)q);
                    if (Inside(pq, zl) || DistToPoly(pq, zl) < DepotRoadClear) { No("bleibende Straße im Depot"); return; }
                }
                // auch das erste Stück ab der Straße, nicht nur das gerade vor dem Tor; breiter, weil die Bögen an seinen Enden ausholen
                var la = PointAlong(r, true, (float)sx);
                for (int i = 0; i < link.Length; la = link[i++])
                    if (Vector2.Distance(la, link[i]) > 0.5f && CorridorHit(Corridor(la, link[i], i == 0 && link.Length > 1 ? LinkClear : 5f), grid, x => x == r || Cleared(x))) { No("Straße kreuzt die umgelegte Zufahrt"); return; }
            }
            // Einmündung und Zufahrt: keine andere Straße kreuzt (Service-, Feld- und Fußwege der Fläche werden gekürzt)
            var from = e + outW * (end || ext > 0 ? MathF.Max(ext, 0) : DepotAccess);
            if ((!end || ext > 0.5f) && CorridorHit(Corridor(from, e, end ? 5f : DepotTeeHalf), grid, x => x == r || Cleared(x)))
            { No("Straße kreuzt die Zufahrt"); return; }
            if (stations.Any(st => samples.Any(s => Inside(s, st)) || st.Any(v => Inside(v, zone.ToList())))) { No("Tank-/Rastanlage"); return; }
            if (dem is not null)
            {
                var hs = samples.Select(s => dem.HeightAt(s.X, s.Y)).Where(h => !float.IsNaN(h)).ToList();
                // auf der Seite des größten Gebäudes (dort, wo die Firma wirklich ist) etwas mehr Gefälle zulassen
                float extra = otherSide ? 0 : MainSideRelief;
                if (hs.Count > 0 && (hs.Max() - hs.Min() > maxRelief + extra || MathF.Abs(hs.Average() - y) > maxOffset + extra / 2))
                { No($"Gelände (Spanne {hs.Max() - hs.Min():0} m, Mitte {hs.Average() - y:+0;-0} m)"); return; }
                if (hs.Count > 0) score += ReliefPenalty * MathF.Max(0, hs.Max() - hs.Min() - DepotGoodRelief);
                if (score >= bestScore) { No("schlechter (Gelände)"); return; }
            }
            // zweites Tor: eine weitere Straße hinein dorthin umlegen
            (RoadEntry R, double S, bool AtStart, Vector2[] Link)? second = null;
            if (link is not null && shape.Entrance2 is { } e2l)
            {
                var n2 = W(e2l, e); var o2 = Rot(th, shape.Out2);
                var zl2 = zone.ToList();
                float best2 = float.MaxValue;
                foreach (var (r2, ks2, _) in gates)
                {
                    if (r2 == r) continue;
                    double len2 = Interchanges.ArcLengthOf(r2);
                    for (double d2 = LinkKeep; d2 <= len2 - 0.01; d2 += LinkStep)
                    {
                        double s2 = ks2 ? d2 : len2 - d2;
                        var ga2 = PointAlong(r2, true, (float)s2);
                        if (PolyDepth(ga2, poly) < GateDepth) continue;
                        var gb2 = n2 + o2 * Lead2;
                        var tan2 = PointAlong(r2, true, (float)Math.Min(len2, s2 + 1)) - PointAlong(r2, true, (float)Math.Max(0, s2 - 1));
                        if (tan2.LengthSquared() < 1e-4f) continue;
                        tan2 = Vector2.Normalize(ks2 ? tan2 : -tan2);
                        if (PolyDepth(gb2, poly) < 0) { No("2. Tor: nicht auf der Fläche"); continue; }
                        // Wege zum Punkt B vor dem Tor: direkt, erst LinkBend m geradeaus weiter, oder seitlich um das Depot herum
                        // (über D neben B, dann quer zum Tor) – der kürzeste, der nicht durchs Depot führt
                        Vector2[]? path = null; float l2 = float.MaxValue;
                        var side = new Vector2(-o2.Y, o2.X);
                        var cands = new List<Vector2[]> { new[] { ga2, gb2 }, new[] { ga2, ga2 + tan2 * LinkBend, gb2 } };
                        foreach (float w in new[] { 20f, 30f, 40f, 50f, 60f })
                            foreach (float sg in new[] { -1f, 1f })
                            {
                                cands.Add(new[] { ga2, gb2 + side * (sg * w), gb2 });
                                cands.Add(new[] { ga2, ga2 + tan2 * LinkBend, gb2 + side * (sg * w), gb2 });
                            }
                        foreach (var cp in cands)
                        {
                            float len = 0; bool ok = true;
                            var din = tan2;
                            for (int k2 = 0; k2 + 1 < cp.Length && ok; k2++)
                            {
                                var dv = cp[k2 + 1] - cp[k2]; float lv = dv.Length();
                                if (lv < 1) { ok = k2 == 0 && cp.Length == 2; continue; }
                                dv /= lv;
                                ok = MathF.Abs(GapAngle(din, dv)) <= (k2 == 0 ? 0.5f : 0.55f) * MathF.PI;
                                din = dv; len += lv;
                                if (k2 > 0 && PolyDepth(cp[k2], poly) < 0) ok = false;
                            }
                            if (!ok || Vector2.Dot(din, -o2) < -0.05f || len >= l2) continue;
                            path = cp; l2 = len;
                        }
                        if (path is null)
                        {
                            No("2. Tor: Winkel");
                            if (DepotDebug2) Console.Error.WriteLine($"GATE2 {r2.Id} A=({ga2.X:0},{ga2.Y:0}) tan=({tan2.X:0.00},{tan2.Y:0.00}) B=({gb2.X:0},{gb2.Y:0}) out2=({o2.X:0.00},{o2.Y:0.00}) n2=({n2.X:0},{n2.Y:0}) e=({e.X:0},{e.Y:0})");
                            continue;
                        }
                        if (l2 + Lead2 > LinkMax || l2 + Lead2 >= best2) { No("2. Tor: zu weit"); continue; }
                        // bleibender Teil und neue Zufahrt außerhalb des Depots, frei von anderen Straßen
                        bool bad = false;
                        for (double q = ks2 ? 0 : s2; q <= (ks2 ? s2 : len2) && !bad; q += 2)
                        {
                            var pq = PointAlong(r2, true, (float)q);
                            bad = Inside(pq, zl2) || DistToPoly(pq, zl2) < DepotRoadClear;
                        }
                        var l1pts = link.Prepend(PointAlong(r, true, (float)sx)).ToArray();
                        for (int k2 = 0; k2 + 1 < path.Length && !bad; k2++)
                            for (float t = 0; t <= 1 && !bad; t += 0.05f)
                            {
                                var pq = Vector2.Lerp(path[k2], path[k2 + 1], t);
                                bad = Inside(pq, zl2) || DistToPoly(pq, zl2) < 2 || l1pts.Zip(l1pts.Skip(1)).Any(seg => SegDist(pq, seg.First, seg.Second) < 8);
                            }
                        if (bad) { No("2. Tor: durchs Depot/zu nah"); continue; }
                        if (Enumerable.Range(0, path.Length - 1).Any(k2 => CorridorHit(Corridor(path[k2], path[k2 + 1], 5f), grid, x => x == r2 || x == r || Cleared(x))))
                        { No("2. Tor: Straße im Weg"); continue; }
                        best2 = l2 + Lead2;
                        second = (r2, s2, ks2, [.. path.Skip(1), n2]);
                    }
                }
                if (second is not null)
                {
                    score -= TwoGateBonus;
                    if (score >= bestScore) { No("schlechter"); return; }
                }
            }
            bestScore = score; best = new Spot(r, sx, end, atStart, ext, -outW, zone, y, score) { Inside = (float)inside / samples.Count, Cover = cover, EntranceAt = e, Link = link,
                Host2 = second?.R, S2 = second?.S ?? 0, AtStart2 = second?.AtStart ?? false, Link2 = second?.Link };
        }

        foreach (var r in roads)
        {
            // Zufahrt nur über das Navi-Netz: keine Gleise, keine Sichtstücke (Rolle visible: GPS meidet sie, oft ohne
            // Anschluss – die Firma wäre für Aufträge unerreichbar, v341: EuroGoodies und die Garage), keine gesperrten
            // Wege (access=*, geheim). Sie bleiben Hindernis (Raster).
            // Ausnahme: Service-Weg auf der Firmenfläche (Sichtstück), der an einer Navi-Straße hängt – die Einfahrt aus
            // OSM; das Depot darf an sein Ende (dann wird er befahrbar, MakeAccess), keine eigene Einfahrt nötig
            bool promote = r.Role == MappingConfig.VisibleRole && Promotable(r, poly, ends);
            if (r.Closed || r.Points.Count < 2 || MapWriter.IsRail(r) || r.Role == MappingConfig.VisibleRole && !promote
                || r.Runs.Any(x => x.Access is not null)) continue;
            // nur Straßen an der Fläche (bis zur Depottiefe davor) – je Abschnitt, nicht nur die Stützpunkte (lange
            // gerade Abschnitte bis 500 m haben keinen Stützpunkt neben der Fläche)
            bool nearArea = false;
            for (int i = 1; i < r.Points.Count && !nearArea; i++)
            {
                var a = P(r.Points[i - 1]); var b = P(r.Points[i]);
                nearArea = MathF.Max(a.X, b.X) > px0 - reach && MathF.Min(a.X, b.X) < px1 + reach
                        && MathF.Max(a.Y, b.Y) > pz0 - reach && MathF.Min(a.Y, b.Y) < pz1 + reach;
            }
            if (!nearArea) continue;
            double len = Interchanges.ArcLengthOf(r);
            // (2) freies Ende (keine andere Straße, kein Prefab) an oder auf der Fläche
            foreach (var atStart in new[] { true, false })
            {
                var e = atStart ? r.Start : r.End;
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                bool free = e is null || e.Kind == "cut" || e.Kind == "node" && e.OsmNode is long id && ends.TryGetValue(id, out var l) && l.Count == 1;
                if (!free || len < 15 || run.Oneway || run.Bridge || run.Tunnel || DepotMinor(run) || run.Access is not null
                    || run.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") continue;
                var pe = P(atStart ? r.Points[0] : r.Points[^1]);
                if (!Inside(pe, poly) && DistToPoly(pe, poly) > 25) { No($"Ende {r.Id} weit von der Fläche ({DistToPoly(pe, poly):0} m)"); continue; }
                if (gated && PolyDepth(pe, poly) < GateDepth) { No($"Ende {r.Id} nicht {GateDepth:0} m auf der Firmenfläche"); continue; }
                var dirOut = -AwayWithin(r, atStart, 15);
                if (dirOut.LengthSquared() < 0.5f) continue;
                dirOut = Vector2.Normalize(dirOut);
                float y = (float)(atStart ? r.Points[0][1] : r.Points[^1][1]);
                foreach (var ext in DepotEndExt)
                    Try(r, 0, true, atStart, ext, pe + dirOut * ext, -dirOut, y, DepotEndBonus, null);
                // gekürzt (nur Service-Wege der Fläche): Eingang ein Stück vor dem Ende (der Rest der Straße entfällt), mind.
                // DepotEndKeep m bleiben
                foreach (var k in promote || gated && r.Runs.All(x => x.Highway == "service") ? DepotEndTrim : [])
                {
                    if (len - k < DepotEndKeep) break;
                    var pk = PointAlong(r, atStart, k);
                    float yk = (float)HeightAlong(r, atStart, k);
                    Try(r, 0, true, atStart, -k, pk, -dirOut, yk, DepotEndBonus, null);
                }
            }
            // (1) Einmündung (nicht an Sichtstücken)
            if (promote || r.Runs.Any(x => x.Oneway || x.Bridge || x.Tunnel || DepotMinor(x))) continue;
            var cum = new double[r.Points.Count];
            for (int i = 1; i < r.Points.Count; i++) cum[i] = cum[i - 1] + Dist(r.Points[i - 1], r.Points[i]);
            float needA = Need(r.Start), needB = Need(r.End);
            for (double sx = needA; sx <= len - needB; sx += step)
            {
                var run = r.Runs.FirstOrDefault(x => cum[x.From] <= sx && sx <= cum[x.To]);
                if (run is null || Class21(run) != 1) { No($"Straße {r.Id}: kein 1+1"); continue; }
                // Autobahn/Kraftfahrstraße samt Rampen (auch zweispurige Rampenstücke ohne Einbahn): keine Zufahrten
                if (run.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") { No($"Straße {r.Id}: Rampe/Kraftfahrstraße"); continue; }
                var p = PointAlong(r, true, (float)sx);
                // Service-Wege nur als Hofstraße der Firmenfläche (Einmündung auf oder bis 15 m an der Fläche)
                if (run.Highway == "service" && !(yardService && (Inside(p, poly) || DistToPoly(p, poly) < 15f)))
                { No($"Straße {r.Id}: Service-Weg außerhalb der Fläche"); continue; }
                bool ok = true;
                foreach (var x in r.Runs)
                {
                    if (Class21(x) == 1) continue;
                    double d = sx < cum[x.From] ? cum[x.From] - sx : sx > cum[x.To] ? sx - cum[x.To] : 0;
                    if (d < GasNeedChange) { ok = false; break; }
                }
                if (!ok) { No("Spurwechsel"); continue; }
                if (!Inside(p, poly) && DistToPoly(p, poly) > 40) { No("weit von der Fläche"); continue; }
                // Firmenfläche mit Straße hinein: keine Einfahrt von außen, nur an Straßen auf der Fläche
                if (gated && PolyDepth(p, poly) < GateDepth) { No($"Einmündung nicht {GateDepth:0} m auf der Firmenfläche"); continue; }
                var q = PointAlong(r, true, (float)Math.Min(len, sx + 2)) - PointAlong(r, true, (float)Math.Max(0, sx - 2));
                if (q.LengthSquared() < 1) continue;
                var nrm = Vector2.Normalize(new Vector2(-q.Y, q.X));
                float y = HeightAt(r, true, (float)sx);
                foreach (var side in new[] { nrm, -nrm })
                    foreach (var acc in AccessLengths)
                        Try(r, sx, false, false, acc, p + side * acc, -side, y, DepthBonus * (acc - DepotAccess), p + side * (acc + UnSideArm - TrSideArm));
            }
        }
        // (3) Firmenfläche mit Straße hinein: Depot frei auf der Fläche; eine Service-Straße hinein bleibt vom OSM-Anschluss
        // bis zu einem Punkt A auf der Fläche und läuft dann über B (LinkLead m vor dem Eingang, gerade) zum Eingang –
        // die Kreuzung draußen bleibt wie in OSM, die Wege auf dem Grundstück passen sich an
        foreach (var (r, keepStart, _) in gates)
            {
                double len = Interchanges.ArcLengthOf(r);
                for (double d = LinkKeep; d <= len - 0.01; d += LinkStep)
                {
                    double sx = keepStart ? d : len - d;
                    var a = PointAlong(r, true, (float)sx);
                    if (PolyDepth(a, poly) < GateDepth) continue;
                    var tan = PointAlong(r, true, (float)Math.Min(len, sx + 1)) - PointAlong(r, true, (float)Math.Max(0, sx - 1));
                    if (tan.LengthSquared() < 1e-4f) continue;
                    tan = Vector2.Normalize(keepStart ? tan : -tan);   // weiter in die Fläche
                    float ya = HeightAt(r, true, (float)sx);
                    for (float gx = px0; gx <= px1; gx += LinkGrid)
                        for (float gz = pz0; gz <= pz1; gz += LinkGrid)
                        {
                            var e = new Vector2(gx, gz);
                            if (PolyDepth(e, poly) < GateDepth) continue;
                            for (int k = 0; k < LinkDirs; k++)
                            {
                                float ang = k * 2 * MathF.PI / LinkDirs;
                                var outW = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                                var b = e + outW * LinkLead;
                                var ab = b - a; float lab = ab.Length();
                                float total = lab + LinkLead;
                                if (total > LinkMax || MathF.Abs(GapAngle(tan, lab < 1 ? -outW : ab / lab)) > MathF.PI / 2
                                    || lab >= 1 && Vector2.Dot(ab / lab, -outW) < 0) continue;
                                if (PolyDepth(b, poly) < GateDepth) continue;
                                Try(r, sx, true, keepStart, 0, e, outW, ya, -LinkPenalty * total, null, lab < 1 ? [e] : [b, e]);
                            }
                        }
                }
            }
        if (why is not null) Console.Error.WriteLine($"DEPOTDBG {label} ({(best is null ? "nichts" : $"Wertung {best.Score:0}")}): " + string.Join("; ", why.OrderByDescending(kv => kv.Key.StartsWith("2.") ? 1 : 0).ThenByDescending(kv => kv.Value).Take(12).Select(kv => $"{kv.Key} {kv.Value}")));
        return best;
    }

    /// <summary>Straße hinein ab Bogenlänge <paramref name="s"/> umlegen: der Teil zum OSM-Anschluss (Seite
    /// <paramref name="atStart"/> = Anfang) bleibt und läuft über <paramref name="link"/> zum Tor (Knoten
    /// <paramref name="node"/>); der Rest entfällt (ist er keine Service-Straße, endet er frei). Ist der Nachbararm an der
    /// Einmündung draußen zu kurz für ein Kreuzungs-Prefab, rückt sie längs der langen Straße (höchstens MaxShift m).</summary>
    private static RoadEntry? RouteLink(List<RoadEntry> roads, RoadEntry lh, double s, bool atStart, Vector2[] link, long node, float y, out string how)
    {
        how = "";
        if (!atStart) { Connector.Reverse(lh); s = Interchanges.ArcLengthOf(lh) - s; }
        string shiftNote = "";
        if (lh.Start?.OsmNode is long kn && ShiftJunction(roads, lh, kn) is float sh && sh > 0) shiftNote = $", Einmündung {sh:0} m verschoben";
        long atNode = synthDepot--;
        var rest = SplitAtArc(lh, s, atNode); double all = Interchanges.ArcLengthOf(lh);
        if (rest is null && s < all - 0.5) return null;
        string restNote;
        if (rest is null) { restNote = ""; s = all; }     // ganz am Ende: die Straße geht einfach weiter
        else if (rest.Runs.All(x => x.Highway == "service") && Interchanges.ArcLengthOf(rest) > 0)
            restNote = $", Rest {Interchanges.ArcLengthOf(rest):0} m entfällt";
        else { rest.Id = lh.Id + "r"; rest.Start = new EndInfo { Kind = "cut" }; roads.Add(rest); restNote = $", Rest {rest.Id} endet frei"; }
        var pa = lh.Points[^1];
        float ya = (float)pa[1];
        var start = new Vector2((float)pa[0], (float)pa[2]);
        double tot = 0; var prev = start;
        foreach (var q in link) { tot += Vector2.Distance(prev, q); prev = q; }
        double acc = 0; prev = start;
        foreach (var q in link)
        {
            acc += Vector2.Distance(prev, q); prev = q;
            lh.Points.Add([q.X, ya + (y - ya) * (tot < 1e-3 ? 1 : acc / tot), q.Y]);
        }
        lh.Runs[^1].To = lh.Points.Count - 1;
        lh.End = new EndInfo { Kind = "node", OsmNode = node };
        lh.LengthM = Interchanges.ArcLengthOf(lh);
        how = $"an {lh.Id}, ab {s:0} m auf der Fläche umgelegt ({tot:0} m bis zum Tor{restNote}{shiftNote})";
        return lh;
    }

    /// <summary>Zufahrt eines Depots oder einer Tankstelle: Ihre Lage liegt mit dem Prefab fest, die Einmündung rückt nicht.</summary>
    private static bool IsAccess(RoadEntry r) => DepotPlans.Any(d => d.Access == r || d.Access2 == r) || PendingGasB.Any(g => g.Access == r);

    /// <summary>Einmündung von <paramref name="host"/> am Knoten <paramref name="node"/>: ist einer der beiden anderen Arme
    /// kürzer als LinkArmMin, rückt der Knoten längs des langen Arms (der kurze wird um das Stück länger, der Anfang
    /// von <paramref name="host"/> folgt). Rückgabe: Verschiebung (m), 0 = keine nötig, null = nicht möglich.</summary>
    private static float? ShiftJunction(List<RoadEntry> roads, RoadEntry host, long node)
    {
        var others = roads.Where(o => o != host && (o.Start?.OsmNode == node || o.End?.OsmNode == node)).ToList();
        if (others.Count != 2 || others.Any(IsAccess)) return 0;
        var sh = others.Where(o => Interchanges.ArcLengthOf(o) < LinkArmMin).ToList();
        if (sh.Count == 0) return 0;
        if (sh.Count != 1) return null;
        var a = sh[0]; var b = others.First(o => o != a);
        float d = LinkArmMin - (float)Interchanges.ArcLengthOf(a) + 1;
        if (d > MaxShift || Interchanges.ArcLengthOf(b) < d + LinkArmMin) return null;
        bool bs = b.Start?.OsmNode == node, as0 = a.Start?.OsmNode == node;
        var piece = new List<double[]>();
        for (float q = 2; q < d; q += 2) { var v = PointAlong(b, bs, q); piece.Add([v.X, HeightAt(b, bs, q), v.Y]); }
        Overlaps.CutEnd(b, bs, d);
        var np = bs ? b.Points[0] : b.Points[^1];
        piece.Add([np[0], np[1], np[2]]);
        // kurzer Arm: über den alten Knoten hinaus bis zur neuen Lage
        if (as0)
        {
            piece.Reverse();
            a.Points.InsertRange(0, piece);
            foreach (var run in a.Runs) { run.From += piece.Count; run.To += piece.Count; }
            a.Runs[0].From = 0;
        }
        else { a.Points.AddRange(piece); a.Runs[^1].To = a.Points.Count - 1; }
        // Straße hinein: Anfang an die neue Lage
        host.Points[0] = [np[0], np[1], np[2]];
        foreach (var r in new[] { a, b, host }) r.LengthM = Interchanges.ArcLengthOf(r);
        return d;
    }

    /// <summary>Zwei Straßen hinein auf dem Grundstück verbunden (<see cref="JoinGates"/>); OSM2ETS_GATE_JOIN=0: aus.</summary>
    public static bool GateJoin = Environment.GetEnvironmentVariable("OSM2ETS_GATE_JOIN") != "0";
    private static readonly HashSet<RoadEntry> JoinedGates = [];

    /// <summary>Umfahrungen auf der Fläche (Service-Wege, die als Ring wieder an ihrem Anfang enden) in der Mitte teilen: An einem Ring findet
    /// kein Depot Platz, an zwei offenen Straßen schon. Gibt die Zahl der Ringe zurück.</summary>
    private static int OpenRings(List<RoadEntry> roads, List<Vector2> poly)
    {
        int n = 0;
        foreach (var r in roads.ToList())
        {
            if (!(r.Closed || r.Start?.OsmNode is long s0 && s0 == r.End?.OsmNode) || r.Role == MappingConfig.VisibleRole || r.Points.Count < 4 || Interchanges.ArcLengthOf(r) < RingMin
                || !r.Runs.All(x => x.Highway == "service" && !x.Bridge && !x.Tunnel) || r.Points.Count(q => Inside(P(q), poly)) * 2 < r.Points.Count) continue;
            double half = Interchanges.ArcLengthOf(r) / 2, acc = 0; int c = 1;
            for (int i = 1; i < r.Points.Count - 1; i++) { acc += Dist(r.Points[i - 1], r.Points[i]); c = i; if (acc >= half) break; }
            long mid = synthDepot--;
            var far = new RoadEntry
            {
                Id = r.Id + "o", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Start = new EndInfo { Kind = "node", OsmNode = mid }, End = r.End ?? r.Start,
                Points = r.Points.Skip(c).Select(p => (double[])p.Clone()).ToList(),
                Runs = r.Runs.Where(x => x.To > c).Select(x => x.Span(Math.Max(x.From, c) - c, x.To - c)).ToList(),
            };
            r.Points = r.Points.Take(c + 1).ToList(); r.Runs = r.Runs.Where(x => x.From < c).Select(x => x.Span(x.From, Math.Min(x.To, c))).ToList();
            r.End = new EndInfo { Kind = "node", OsmNode = mid }; r.Closed = false;
            foreach (var x in new[] { r, far }) x.LengthM = Interchanges.ArcLengthOf(x);
            roads.Insert(roads.IndexOf(r) + 1, far); n++;
        }
        return n;
    }
    /// <summary>Kürzere Ringe (m) bleiben (Wendeschleifen).</summary>
    public const float RingMin = 150f;

    private sealed record RoadsSnap(List<RoadEntry> Order, List<(RoadEntry R, List<double[]> Points, List<(RunEntry Run, int From, int To, string Role)> Runs,
                                                                EndInfo? Start, EndInfo? End, double Len, string Id, bool Closed, string Role)> Items);

    private static RoadsSnap Snapshot(List<RoadEntry> roads) =>
        new(roads.ToList(), roads.Select(r => (r, r.Points.Select(p => (double[])p.Clone()).ToList(), r.Runs.Select(x => (x, x.From, x.To, x.Role)).ToList(),
                                               r.Start, r.End, r.LengthM, r.Id, r.Closed, r.Role)).ToList());

    private static void Restore(List<RoadEntry> roads, RoadsSnap s)
    {
        roads.Clear(); roads.AddRange(s.Order);
        foreach (var (r, pts, runs, st, en, len, id, closed, role) in s.Items)
        {
            r.Points = pts.Select(p => (double[])p.Clone()).ToList();
            r.Runs = runs.Select(t => { t.Run.From = t.From; t.Run.To = t.To; t.Run.Role = t.Role; return t.Run; }).ToList();
            r.Start = st; r.End = en; r.LengthM = len; r.Id = id; r.Closed = closed; r.Role = role;
        }
    }

    /// <summary>
    /// Zwei Service-Straßen hinein (Firmenfläche mit Straße hinein) auf dem Grundstück zu einer Straße verbinden: beide
    /// bleiben vom OSM-Anschluss bis zu einem Punkt mindestens <see cref="LinkKeep"/> m weit und <see cref="GateDepth"/> m
    /// tief auf der Fläche, dazwischen ein gerades Stück (mindestens <see cref="JoinMin"/> m, ganz auf der Fläche); die
    /// Reste und die übrigen Service-Wege des Grundstücks entfallen. Das Depot hängt danach mit einer Einmündung daran.
    /// Rückgabe: die neue Straße (null: keine passende Verbindung).
    /// </summary>
    private static RoadEntry? JoinGates(List<RoadEntry> roads, List<Vector2> poly, out string how)
    {
        how = "";
        var gates = GateRoads(roads, poly);
        (int I, int J, double S1, double S2, float Cost)? best = null;
        IEnumerable<(double S, Vector2 A, Vector2 Tan)> Points((RoadEntry R, bool KeepStart, float Shift) g)
        {
            double len = Interchanges.ArcLengthOf(g.R);
            for (double d = LinkKeep; d <= len - 0.01 && d <= LinkKeep + 40; d += LinkStep)
            {
                double s = g.KeepStart ? d : len - d;
                var a = PointAlong(g.R, true, (float)s);
                if (PolyDepth(a, poly) < GateDepth) continue;
                var tan = PointAlong(g.R, true, (float)Math.Min(len, s + 1)) - PointAlong(g.R, true, (float)Math.Max(0, s - 1));
                if (tan.LengthSquared() < 1e-4f) continue;
                yield return (s, a, Vector2.Normalize(g.KeepStart ? tan : -tan));
            }
        }
        for (int i = 0; i < gates.Count; i++)
            for (int j = i + 1; j < gates.Count; j++)
            {
                var p2 = Points(gates[j]).ToList();
                foreach (var (s1, a1, t1) in Points(gates[i]))
                    foreach (var (s2, a2, t2) in p2)
                    {
                        var d = a2 - a1; float l = d.Length();
                        if (l < JoinMin || l > 200) continue;
                        d /= l;
                        // Knicke an beiden Enden höchstens 100°
                        float k1 = MathF.Abs(GapAngle(t1, d)), k2 = MathF.Abs(GapAngle(t2, -d));
                        if (k1 > 1.75f || k2 > 1.75f) continue;
                        bool inside = true;
                        for (float t = 0; t <= 1 && inside; t += 0.05f) inside = PolyDepth(Vector2.Lerp(a1, a2, t), poly) >= GateDepth;
                        if (!inside) continue;
                        float cost = k1 + k2 + 0.01f * l;
                        if (best is null || cost < best.Value.Cost) best = (i, j, s1, s2, cost);
                    }
            }
        if (best is not { } b) return null;
        var g1 = gates[b.I]; var g2 = gates[b.J];
        // beide ab dem Anschluss ausrichten (Anfang = OSM-Knoten draußen), Einmündung ggf. verschieben, bei A teilen
        RoadEntry? Keep((RoadEntry R, bool KeepStart, float Shift) g, double s, out string note)
        {
            note = "";
            var r = g.R;
            if (!g.KeepStart) { Connector.Reverse(r); s = Interchanges.ArcLengthOf(r) - s; }
            if (r.Start?.OsmNode is long kn && ShiftJunction(roads, r, kn) is float sh && sh > 0) note = $", Einmündung {sh:0} m verschoben";
            var rest = SplitAtArc(r, s, synthDepot--);
            if (rest is null) return null;
            if (!rest.Runs.All(x => x.Highway == "service")) { rest.Id = r.Id + "r"; rest.Start = new EndInfo { Kind = "cut" }; roads.Add(rest); }
            return r;
        }
        var r1 = Keep(g1, b.S1, out var n1); var r2 = Keep(g2, b.S2, out var n2);
        if (r1 is null || r2 is null) return null;
        // r1 (OSM-Knoten 1 → A1) + gerades Stück + r2 rückwärts (A2 → OSM-Knoten 2)
        Connector.Reverse(r2);
        int off = r1.Points.Count;
        r1.Points.AddRange(r2.Points.Select(p => (double[])p.Clone()));
        r1.Runs[^1].To = off;          // das gerade Stück gehört zum letzten Lauf von r1
        foreach (var x in r2.Runs) r1.Runs.Add(x.Span(x.From + off, x.To + off));
        r1.End = r2.End;
        r1.LengthM = Interchanges.ArcLengthOf(r1);
        roads.Remove(r2);
        JoinedGates.Add(r1);
        // übrige Service-Wege des Grundstücks entfallen (Durchgangsknoten wieder verbinden)
        int dropped = 0;
        foreach (var o in roads.Where(o => o != r1 && o.Runs.All(x => x.Highway == "service" && !DepotMinor(x)) && Yields(o, poly, roads, true)).ToList())
        {
            roads.Remove(o); dropped++;
            foreach (var e in new[] { o.Start, o.End })
                if (e is { Kind: "node", OsmNode: long id }) JoinAt(roads, id);
        }
        how = $"zwei Straßen hinein auf dem Grundstück verbunden ({g1.R.Id}{n1} + {Vector2.Distance(P(r1.Points[off - 1]), P(r1.Points[off])):0} m + {g2.R.Id}{n2}" +
              (dropped > 0 ? $", {dropped} weitere Wege entfallen" : "") + ")";
        return r1;
    }

    /// <summary>Service-Straßen hinein (Firmenfläche mit Straße hinein): bleibende Seite (dort hängen andere Straßen,
    /// außerhalb bzw. nahe am Rand) und Verschiebung (m) der Einmündung längs der Straße draußen, damit ein
    /// Kreuzungs-Prefab passt (0 = keine; höchstens <see cref="MaxShift"/>).</summary>
    private static List<(RoadEntry R, bool KeepStart, float Shift)> GateRoads(List<RoadEntry> roads, List<Vector2> poly)
    {
        var ends = new Dictionary<long, List<RoadEntry>>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e?.OsmNode is long id) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add(r);
        var res = new List<(RoadEntry, bool, float)>();
        foreach (var r in roads)
        {
            if (JoinedGates.Contains(r)) continue;
            if (r.Closed || r.Points.Count < 2 || r.Role == MappingConfig.VisibleRole || MapWriter.IsRail(r)
                || !r.Runs.All(x => x.Highway == "service" && !x.Oneway && !x.Bridge && !x.Tunnel && x.Access is null && !DepotMinor(x))) continue;
            bool Joined(EndInfo? x) => x?.OsmNode is long id && ends.TryGetValue(id, out var l) && l.Count >= 2;
            bool j0 = Joined(r.Start), j1 = Joined(r.End);
            if (!j0 && !j1) continue;
            var p0 = P(r.Points[0]); var p1 = P(r.Points[^1]);
            bool keepStart = j0 && j1 ? PolyDepth(p0, poly) <= PolyDepth(p1, poly) : j0;
            if (PolyDepth(keepStart ? p0 : p1, poly) >= GateDepth) continue;   // ganz auf der Fläche: kein Anschluss nach draußen
            float shift = 0;
            if ((keepStart ? r.Start : r.End)?.OsmNode is long kn && ends[kn].Count >= 3)
            {
                // Kreuzungs-Prefab braucht lange Nachbararme; ein zu kurzer: Einmündung längs des langen Arms verschieben
                var others = ends[kn].Where(o => o != r).ToList();
                var shortArms = others.Where(o => Interchanges.ArcLengthOf(o) < LinkArmMin).ToList();
                if (shortArms.Count > 0)
                {
                    if (others.Count != 2 || shortArms.Count != 1) continue;
                    var lng = others.First(o => o != shortArms[0]);
                    shift = LinkArmMin - (float)Interchanges.ArcLengthOf(shortArms[0]) + 1;
                    if (shift > MaxShift || Interchanges.ArcLengthOf(lng) < shift + LinkArmMin) continue;
                }
            }
            res.Add((r, keepStart, shift));
        }
        return res;
    }

    private static float SegDist(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.LengthSquared();
        float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    public static bool DepotDebug = Environment.GetEnvironmentVariable("OSM2ETS_DEPOTDBG") is not null;
    public static bool DepotDebug2 = Environment.GetEnvironmentVariable("OSM2ETS_DEPOTDBG") == "2";

    /// <summary>Wege der Firma ab dieser Länge (m) bleiben, wenn irgendwo ein Depot daneben passt.</summary>
    private const float KeepWay = 60f;
    /// <summary>Ab so viel <see cref="Spot.Cover"/> werden auch die Depots versucht, die in der Liste weiter hinten stehen.</summary>
    private const float MuchCovered = 25f;
    /// <summary>Wertung (m) je Meter Weg der Firma, den das Depot überdeckt: lieber neben die Fahrgassen aus OSM als auf sie.</summary>
    private static readonly float WayPenalty = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_DEPOT_WAYS"), System.Globalization.CultureInfo.InvariantCulture, out var wp) ? wp : 0.3f;

    /// <summary>Mehr (m) von öffentlichen Fuß- und Radwegen verdeckt es nur, wenn sonst keins passt.</summary>
    private const float KeepWalk = 10f;
    /// <summary>Wertung (m) je Meter öffentlichem Fuß- oder Radweg im Depot.</summary>
    private static readonly float WalkPenalty = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_DEPOT_WALKS"), System.Globalization.CultureInfo.InvariantCulture, out var wk) ? wk : 1f;

    /// <summary>So viele Meter Weg (Abtastung alle 2 m) liegen im Umriss oder näher als <paramref name="rim"/> m daran.</summary>
    private static float WaysUnder(Vector2[] zone, Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, Func<RoadEntry?, bool> counts, float rim = 0)
    {
        float x0 = zone.Min(v => v.X) - rim, x1 = zone.Max(v => v.X) + rim, z0 = zone.Min(v => v.Y) - rim, z1 = zone.Max(v => v.Y) + rim;
        var zl = zone.ToList(); int n = 0;
        for (int gx = (int)MathF.Floor(x0 / GridCell); gx <= (int)MathF.Floor(x1 / GridCell); gx++)
            for (int gz = (int)MathF.Floor(z0 / GridCell); gz <= (int)MathF.Floor(z1 / GridCell); gz++)
                if (grid.TryGetValue((gx, gz), out var l))
                    foreach (var (q, _, road) in l)
                        if (q.X > x0 && q.X < x1 && q.Y > z0 && q.Y < z1 && counts(road) && (Inside(q, zl) || rim > 0 && DistToPoly(q, zl) < rim)) n++;
        return n * 2f;
    }

    /// <summary>Liegt eine Straßenachse im Umriss oder näher als <see cref="DepotRoadClear"/> m daran? Punkte bis
    /// <paramref name="skip"/> m vor dem Eingang <paramref name="e"/> (Richtung <paramref name="outW"/>) zählen nicht.</summary>
    private static bool RoadHit(Vector2[] zone, Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, Vector2 e, float skip, Vector2 outW,
                                Func<RoadEntry?, bool> ignore)
    {
        const float cell = GridCell;
        float x0 = zone.Min(v => v.X) - DepotRoadClear, x1 = zone.Max(v => v.X) + DepotRoadClear;
        float z0 = zone.Min(v => v.Y) - DepotRoadClear, z1 = zone.Max(v => v.Y) + DepotRoadClear;
        var zl = zone.ToList();
        for (int gx = (int)MathF.Floor(x0 / cell); gx <= (int)MathF.Floor(x1 / cell); gx++)
            for (int gz = (int)MathF.Floor(z0 / cell); gz <= (int)MathF.Floor(z1 / cell); gz++)
                if (grid.TryGetValue((gx, gz), out var l))
                    foreach (var (q, qc, qr) in l)
                    {
                        if (q.X < x0 || q.X > x1 || q.Y < z0 || q.Y > z1) continue;
                        if (ignore(qr)) continue;
                        if (skip > 0)
                        {
                            var d = q - e;
                            float along = Vector2.Dot(d, outW);
                            if (along > -1f && along < skip && MathF.Abs(outW.X * d.Y - outW.Y * d.X) < 3f) continue;
                        }
                        if (Inside(q, zl) || DistToPoly(q, zl) < qc)
                        {
                            if (DepotDebug2) Console.Error.WriteLine($"DEPOTHIT ({q.X:0.0},{q.Y:0.0}) {(Inside(q, zl) ? "innen" : $"{DistToPoly(q, zl):0.0} m")}");
                            return true;
                        }
                    }
        return false;
    }

    /// <summary>Halbe Breite (m) des Bereichs um Einmündung und Zufahrt, den kein anderer Weg kreuzen darf
    /// (Durchgangsarme des T-Prefabs etwa ±18 m längs der Straße).</summary>
    public const float DepotTeeHalf = 20f;

    /// <summary>Rechteck um die Strecke a → b mit der halben Breite <paramref name="half"/>.</summary>
    private static List<Vector2> Corridor(Vector2 a, Vector2 b, float half)
    {
        var d = b - a;
        if (d.LengthSquared() < 1e-4f) d = Vector2.UnitX;
        var n = Vector2.Normalize(new Vector2(-d.Y, d.X)) * half;
        return [a - n, a + n, b + n, b - n];
    }

    /// <summary>Liegt ein Abtastpunkt einer anderen Straße im Rechteck?</summary>
    private static bool CorridorHit(List<Vector2> rect, Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, Func<RoadEntry?, bool> ignore)
    {
        float x0 = rect.Min(v => v.X), x1 = rect.Max(v => v.X), z0 = rect.Min(v => v.Y), z1 = rect.Max(v => v.Y);
        for (int gx = (int)MathF.Floor(x0 / GridCell); gx <= (int)MathF.Floor(x1 / GridCell); gx++)
            for (int gz = (int)MathF.Floor(z0 / GridCell); gz <= (int)MathF.Floor(z1 / GridCell); gz++)
                if (grid.TryGetValue((gx, gz), out var l))
                    foreach (var (q, _, qr) in l)
                        if (q.X >= x0 && q.X <= x1 && q.Y >= z0 && q.Y <= z1 && qr is not null && !ignore(qr) && Inside(q, rect)) return true;
        return false;
    }

    // ------------------------------------------------------------------ nach dem Setzen

    /// <summary>Gesetzte Depots: Umriss aus der Lage des Prefabs (Zone für Gebäude/Bäume/Parkplätze).</summary>
    public static void FinishDepots(Map map, Func<string, PrefabDescriptor> ppdOf, List<Plan> plans, List<string> warnings)
    {
        DepotZones.Clear(); ParkRowZones.Clear(); ParkRowItems.Clear(); ParkRowsRemoved = 0;
        foreach (var d in DepotPlans)
        {
            d.Plan = plans.FirstOrDefault(p => p.OsmNode == d.Node && IsDepot(p.Def));
            d.Placed = d.Plan?.Placed;
            if (d.Placed is null || !map.MapItems.ContainsKey(d.Placed.Uid))
            {
                d.Placed = null; GarageBuildings.AddRange(d.Replaced);
                warnings.Add((d.IsGarage ? $"Info: Garage bei {d.PlaceName}" : $"Info: Firmenfläche w{d.Site.OsmWay}: Depot {d.Def.Prefab.Unit}") +
                             " nicht gesetzt (Kreuzungs-Prefab fehlgeschlagen) – Zufahrt endet frei");
                continue;
            }
            var ppd = ppdOf(d.Def.Prefab.PpdPath);
            if (ShapeOf(ppd, d.Def.Entrance) is { } shape && PrefabFootprint.ToWorld(d.Placed, ppd, shape.Outline) is { } world)
                d.Zone = world.ToArray();
            DepotZones.Add(d.Zone.ToList());
            PrefabFootprint.RegisterArea(d.Placed, d.Zone.ToList(), d.Def.Ground);
            // das ersetzte Gebäude stand eben: Was von ihm neben dem Depot liegt, auf dessen Höhe (im Geländemodell steht dort oft ein Buckel)
            foreach (var b in d.Replaced)
            {
                float a = (float)(b.Angle * Math.PI / 180); var c = new Vector2((float)b.Center[0], (float)b.Center[1]); var (h0, g, o) = PrefabFootprint.Plane(d.Placed);
                Yards.Flats.Add(new(new(c, new(MathF.Cos(a), MathF.Sin(a)), (float)b.Length / 2, (float)b.Width / 2), h0 + Vector2.Dot(g, c - o), g));
            }
            foreach (var x in d.Def.Parts) if (!d.Placed.AdditionalParts.Any(t => t.ToString() == x)) d.Placed.AdditionalParts.Add(x);
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEPOTJSON") is { } dj)
            File.WriteAllText(dj, System.Text.Json.JsonSerializer.Serialize(new
            {
                zones = DepotPlans.Select(d => d.Zone.Select(v => new[] { v.X, v.Y }).ToArray()).ToArray(),
                sites = DepotPlans.Select(d => d.Site.OsmWay).ToArray(),
                units = DepotPlans.Select(d => d.Def.Prefab.Unit).ToArray(),
            }));
    }

    /// <summary>Liegt der Punkt in einem Depot (oder näher als <paramref name="margin"/> m daran)?</summary>
    public static bool InDepot(Vector2 q, float margin = 0, bool rows = true)
    {
        foreach (var z in DepotZones)
        {
            if (!rows && ParkRowZones.Contains(z)) continue;
            if (z.Count < 3) continue;
            float mg = ParkRowZones.Contains(z) ? MathF.Min(margin, ParkRowGap) : margin;
            if (Inside(q, z) || (mg > 0 && DistToPoly(q, z) < mg)) return true;
        }
        return false;
    }

    /// <summary>
    /// Abstellplätze jeder Firma: Auflieger-Plätze (Load) zuerst, dann die Abladeplätze, je in der Reihenfolge der
    /// Prefab-Beschreibung. TruckLib übernimmt die Reihenfolge der .ppd; beim Stokes-Depot (at_0j005) steht dort
    /// ein Abladeplatz vorn. Aufträge AB diesem Depot scheiterten („[take job] Failed to extract trailer!“, danach
    /// teils Absturz), bei EuroGoodies (at_0j00a, Auflieger-Plätze vorn) nie; in Harsdorf klappte der erste Auftrag
    /// erst im zweiten Versuch, dann immer am zweiten Platz der Liste (dem ersten Auflieger-Platz). Das Spiel zählt
    /// die Auflieger-Plätze offenbar vom Anfang der Liste: umsortiert (v351-test5) klappten vier Aufträge nacheinander
    /// ab Stokes Unterbrücklein und der erste in Harsdorf gleich. Mit OSM2ETS_SPAWN_ORDER=ppd bleibt die Reihenfolge
    /// der .ppd.
    /// </summary>
    public static int OrderSpawnPoints(Map map)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_SPAWN_ORDER") == "ppd") return 0;
        int n = 0;
        foreach (var c in map.MapItems.Values.OfType<Company>())
        {
            var cur = Enumerable.Range(0, c.SpawnPoints.Count).Select(i => c.SpawnPoints[i]).ToList();
            var sorted = cur.OrderBy(sp => sp.DepotType == CompanyDepotType.Load ? 0 : 1).ToList();   // stabil
            if (cur.SequenceEqual(sorted)) continue;
            for (int i = 0; i < sorted.Count; i++) c.SpawnPoints[i] = sorted[i];
            n++;
        }
        return n;
    }

    /// <summary>Mitte des Depots (Umriss, sonst erster Knoten).</summary>
    internal static Vector2 DepotCenter(DepotPlan d) => Centroid(d.Zone.Length > 0 ? d.Zone : [new(d.Placed!.Nodes[0].Position.X, d.Placed.Nodes[0].Position.Z)]);

    /// <summary>
    /// Firma und Stadt je gesetztem Depot: Stadt = nächste der Karte, in der Firma und Depot-Prefab noch
    /// frei sind (SCS: eine company_def je Firma und Stadt, jedes Depot-Prefab einmal je Stadt). Unter den
    /// Firmen des Depots die Originalfirma, sonst nach Vorliebe (Lebensmittel → EuroGoodies, Logistik →
    /// Stokes) und so, dass sich die Firmen abwechseln. Setzt Firmen-Item und Prefab-Variante.
    /// </summary>
    public static int AssignCompanies(Map map, Cities.Result? cities, List<string> warnings)
    {
        CompanyDefs.Clear(); RealCompanies.Clear();
        int n = 0;
        var placedCities = cities?.Placed ?? [];
        var usedCo = new HashSet<(string, string)>();
        var usedPf = new HashSet<(string, string)>();
        var count = new Dictionary<string, int>();
        var realTokens = new Dictionary<string, (string Name, string Source)>();
        foreach (var d in DepotPlans.Where(x => x.Placed is not null && !x.IsGarage))
        {
            var pf = d.Placed!;
            var item = pf.SlaveItems.OfType<Company>().FirstOrDefault();
            string site = $"Firmenfläche w{d.Site.OsmWay}";
            if (item is null) { warnings.Add($"Info: {site}: Depot {d.Def.Prefab.Unit} ohne Firmen-Item (kein CompanyPoint) – keine Aufträge"); continue; }
            var center = Centroid(d.Zone.Length > 0 ? d.Zone : [new(pf.Nodes[0].Position.X, pf.Nodes[0].Position.Z)]);
            var cos = d.Def.Companies.Where(c => d.Brand is not null ? c.Token == d.Brand : c.Generic)
                .OrderBy(c => Prefer(c.Token, d.Kind, d.Flavor)).ThenBy(c => count.GetValueOrDefault(c.Token)).ToList();
            // echter Name aus OSM (nicht bei Originalfirmen): eigene Firma, Fracht wie die SCS-Firma
            var real = d.Brand is null && RealNames && CompanySource is not null ? RealName(d.Site, d.Kind, d.Flavor) : null;
            string CargoOf(DepotCompany c) => c.Cargo is { } g && CompanySource?.Has(g) == true ? g : c.Token;
            string Final(DepotCompany c) =>
                real is { } r && CompanySource!.Has(CargoOf(c)) && RealToken(r.Name, CargoOf(c), realTokens) is { } t ? t : c.Token;
            (DepotCompany Co, string City)? pick = null;
            foreach (var (token, _) in placedCities.OrderBy(t => t.City.Rank(center)))
            {
                if (usedPf.Contains((d.Def.Prefab.Unit, token))) continue;
                var co = cos.FirstOrDefault(c => !usedCo.Contains((Final(c), token)));
                if (co is null) continue;
                pick = (co, token); break;
            }
            if (pick is null)
            {
                warnings.Add($"Info: {site}: keine Stadt der Karte frei für {string.Join("/", cos.Select(c => c.Token))} mit {d.Def.Prefab.Unit} – Depot ohne Firma");
                map.Delete(item);
                pf.SlaveItems.Remove(item);
                continue;
            }
            var (pc, city) = pick.Value;
            var final = Final(pc);
            string realNote = "";
            if (final != pc.Token)
            {
                var name = real!.Value.Name;
                if (!realTokens.ContainsKey(final))
                {
                    realTokens[final] = (name, CargoOf(pc));
                    RealCompanies.Add(new RealCompany(final, name, Plain(name), CargoOf(pc)));
                }
                realNote = $" „{name}“ (echter Name: {real.Value.Why}; Fracht und Anhänger wie {CargoOf(pc)})";
            }
            else if (real is { } r0)
                realNote = $" (echter Name „{r0.Name}“ nicht möglich: keine Fracht von {CargoOf(pc)} in den Firmen-Definitionen des Spiels)";
            usedCo.Add((final, city)); usedPf.Add((d.Def.Prefab.Unit, city));
            count[pc.Token] = count.GetValueOrDefault(pc.Token) + 1;
            item.CompanyName = new Token(final);
            item.CityName = new Token(city);
            pf.Variant = new Token(pc.Variant);
            d.Company = final; d.City = city;
            CompanyDefs.Add((final, city, d.Def.Prefab.Unit));
            var cname = placedCities.First(t => t.Token == city).City.Name;
            warnings.Add($"Info: {site}: Firma {final}{realNote} in {cname} ({city}), Depot {d.Def.Prefab.Unit} Variante {pc.Variant}" + (d.Brand is not null ? " – Originalfirma laut OSM" : ""));
            n++;
        }
        return n;

        // EuroGoodies ist ein Lebensmittelmarkt: nur für Supermärkte. Lager → Stokes; ein Lager auf einem
        // Markt-Depot (kein Platz fürs Lagerdepot) → Sellplan; übriger Handel → Kaarfor
        static int Prefer(string token, string kind, string flavor) => (kind, flavor, token) switch
        {
            ("retail", "grocery", "eurogoodies") => 0,
            ("retail", "grocery", "kaarfor") => 1,
            ("retail", _, "kaarfor") => 0,
            ("retail", _, "sellplan") => 1,
            (_, _, "stokes") => 0,
            (_, _, "sellplan") => 1,
            (_, _, "kaarfor") => 2,
            (_, _, "eurogoodies") => 9,
            _ => 5,
        };
    }

    /// <summary>
    /// Stadt je gesetzter Garage: der Ort, für den sie gesucht wurde, wenn er Stadt der Karte ist, sonst die
    /// nächste Stadt bis 3 km ohne Garage (eine Garage je Stadt). Setzt beide Garagen-Items (Garage und
    /// Kaufpunkt); ohne Stadt werden sie entfernt (das Prefab bleibt als Kulisse).
    /// </summary>
    public static int AssignGarages(Map map, Cities.Result? cities, List<string> warnings)
    {
        int n = 0;
        var placedCities = cities?.Placed ?? [];
        var usedCity = new HashSet<string>();
        foreach (var d in DepotPlans.Where(x => x.Placed is not null && x.IsGarage))
        {
            var pf = d.Placed!;
            var items = pf.SlaveItems.OfType<Garage>().ToList();
            if (items.Count == 0) { warnings.Add($"Info: Garage bei {d.PlaceName}: Prefab ohne Garagen-Item (kein GaragePoint)"); continue; }
            var center = Centroid(d.Zone.Length > 0 ? d.Zone : [new(pf.Nodes[0].Position.X, pf.Nodes[0].Position.Z)]);
            var pick = placedCities.Where(t => !usedCity.Contains(t.Token)
                                               && (t.City.Name == d.PlaceName || Vector2.Distance(t.City.At, center) < 3000f))
                // den ersten Auftrag gibt es nur in einer Stadt mit Firma
                .OrderBy(t => DepotPlans.Any(x => !x.IsGarage && x.City == t.Token) ? 0 : 1).ThenBy(t => t.City.Name == d.PlaceName ? 0 : 1).ThenBy(t => t.City.Rank(center))
                .Select(t => ((string Token, Cities.City City)?)t).FirstOrDefault();
            if (pick is not { } pc)
            {
                warnings.Add($"Info: Garage bei {d.PlaceName}: keine Stadt der Karte bis 3 km ohne Garage – Garage ohne Funktion");
                foreach (var g in items) { map.Delete(g); pf.SlaveItems.Remove(g); }
                continue;
            }
            usedCity.Add(pc.Token);
            foreach (var g in items) g.CityName = new Token(pc.Token);
            d.City = pc.Token;
            n++;
            warnings.Add($"Info: Garage bei {d.PlaceName}: Stadt {pc.City.Name} ({pc.Token}), {items.Count} Garagen-Items (Garage, Kaufpunkt)");
        }
        return n;
    }

    /// <summary>Navi-Weg von einer Firma/Garage zur anderen: Ziel, Länge (m, Spielkoordinaten).</summary>
    public sealed record Route(string From, string To, double Meters);

    /// <summary>Ergebnis von <see cref="CheckReachable"/>: Meldungen und alle gefundenen Wege.</summary>
    public static readonly List<Route> Routes = [];

    /// <summary>Knoten eines Prefabs, zu denen man vom Knoten k aus kommt: über die Navigationskurven der .ppd (InputLines → NextLines →
    /// OutputLines), ohne .ppd alle anderen.</summary>
    public static List<int> NavExits(Prefab p, int k)
    {
        List<int> l = [];
        int n = p.Nodes.Count;
        var d = PrefabFootprint.Descriptor(p);
        if (d is null || d.Nodes.Count != n || d.NavCurves.Count == 0)
        {
            for (int j = 0; j < n; j++) if (j != k || n == 1) l.Add(j);
            return l;
        }
        int a = (k + p.Origin) % n, nc = d.NavCurves.Count;
        var seen = new HashSet<int>();
        var q = new Queue<int>();
        foreach (var c in d.Nodes[a].InputLines) if (c >= 0 && c < nc && seen.Add(c)) q.Enqueue(c);
        while (q.Count > 0)
            foreach (var nx in d.NavCurves[q.Dequeue()].NextLines)
                if (nx >= 0 && nx < nc && seen.Add(nx)) q.Enqueue(nx);
        for (int b = 0; b < n; b++)
            if (d.Nodes[b].OutputLines.Any(c => c >= 0 && seen.Contains(c)))
                l.Add(((b - p.Origin) % n + n) % n);
        return l;
    }

    /// <summary>
    /// Navi-Wege zwischen Firmen und Garagen, gerichtet wie im Spiel: Zustand = (Knoten, Item, aus dem man kommt);
    /// weiter geht es nur in das andere Item am Knoten (kein Wenden auf der Straße). Straßen: vorwärts immer, rückwärts
    /// nur ohne Einbahn (<see cref="MapWriter.OneWayRoads"/>), nicht über Straßen mit GPS-Meiden oder „geheim“.
    /// Prefabs: vom Eingangs- zu den Ausgangsknoten über die Navigationskurven der .ppd (InputLines → NextLines →
    /// OutputLines); ohne .ppd alle Knoten (optimistisch). Länge: Straßen Knotenabstand, Prefabs Abstand Ein-/Ausgang.
    /// Aufträge gibt es nur zwischen Firmen verschiedener Städte; den ersten Auftrag nach dem Anlegen des Profils
    /// erzeugt das Spiel bei einer Firma in der Stadt des Firmensitzes (Garage) – fehlt dort ein Weg zu einer Firma in
    /// einer anderen Stadt, scheitert er („No valid offers found for player's HQ city“, v341).
    /// </summary>
    public static List<string> CheckReachable(Map map)
    {
        Routes.Clear();
        var msgs = new List<string>();
        var sites = new List<(string Name, string City, Prefab Pf, bool Garage)>();
        foreach (var c in map.MapItems.Values.OfType<Company>())
            if (c.Prefab is Prefab pf && pf.Nodes.Count > 0) sites.Add(($"{c.CompanyName}", $"{c.CityName}", pf, false));
        foreach (var g in map.MapItems.Values.OfType<Garage>().Where(g => !g.IsBuyPoint))
            if (g.Prefab is Prefab pf && pf.Nodes.Count > 0) sites.Add(("Garage", $"{g.CityName}", pf, true));
        if (sites.Count == 0) return msgs;
        string Label((string Name, string City, Prefab Pf, bool Garage) s) => $"{s.Name} ({s.City})";

        var exitCache = new Dictionary<(Prefab, int), List<int>>();
        List<int> Exits(Prefab p, int k) => exitCache.TryGetValue((p, k), out var l) ? l : exitCache[(p, k)] = NavExits(p, k);

        var targets = new Dictionary<Prefab, (string Name, string City, Prefab Pf, bool Garage)>();
        foreach (var s in sites) targets.TryAdd(s.Pf, s);
        var reach = new Dictionary<(Prefab From, Prefab To), double>();
        foreach (var src in sites)
        {
            var dist = new Dictionary<(ulong, ulong), double>();
            var pq = new PriorityQueue<(INode N, IMapObject From), double>();
            void Relax(INode y, IMapObject from, double d)
            {
                var key = (y.Uid, from.Uid);
                if (dist.TryGetValue(key, out var old) && old <= d) return;
                dist[key] = d;
                pq.Enqueue((y, from), d);
            }
            foreach (var nd in src.Pf.Nodes) Relax(nd, src.Pf, 0);
            while (pq.TryDequeue(out var st, out var dd))
            {
                var (x, from) = st;
                if (dist[(x.Uid, from.Uid)] < dd - 1e-6) continue;
                var next = ReferenceEquals(x.ForwardItem, from) ? x.BackwardItem : ReferenceEquals(x.BackwardItem, from) ? x.ForwardItem : null;
                if (next is Prefab p)
                {
                    if (p != src.Pf && targets.ContainsKey(p) && !reach.ContainsKey((src.Pf, p))) reach[(src.Pf, p)] = dd;
                    int k = -1;
                    for (int j = 0; j < p.Nodes.Count; j++) if (ReferenceEquals(p.Nodes[j], x)) { k = j; break; }
                    if (k < 0) continue;
                    foreach (var b in Exits(p, k)) Relax(p.Nodes[b], p, dd + Vector3.Distance(x.Position, p.Nodes[b].Position));
                }
                else if (next is Road r && !r.GpsAvoid && !r.Secret)
                {
                    if (ReferenceEquals(r.Node, x)) Relax(r.ForwardNode, r, dd + Vector3.Distance(x.Position, r.ForwardNode.Position));
                    else if (ReferenceEquals(r.ForwardNode, x) && !MapWriter.OneWayRoads.Contains(r))
                        Relax(r.Node, r, dd + Vector3.Distance(x.Position, r.Node.Position));
                }
            }
        }
        foreach (var ((a, b), m) in reach) Routes.Add(new Route(Label(targets[a]), Label(targets[b]), m));
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null)
            Console.Error.WriteLine($"Navi-Wege: {map.MapItems.Values.OfType<Road>().Count()} Straßen-Items, {MapWriter.OneWayRoads.Count} Einbahn, " +
                                    $"{exitCache.Count} Prefab-Eingänge, {reach.Count} Wege");

        // je Firma: Wege zu Firmen in anderen Städten (nur dorthin gibt es Aufträge)
        var companies = sites.Where(s => !s.Garage).ToList();
        var lines = new List<string>();
        var dead = new List<string>();
        foreach (var a in companies)
        {
            var to = companies.Where(b => b.Pf != a.Pf && b.City != a.City).ToList();
            if (to.Count == 0) continue;
            var ok = to.Where(b => reach.ContainsKey((a.Pf, b.Pf))).ToList();
            var miss = to.Where(b => !reach.ContainsKey((a.Pf, b.Pf))).ToList();
            lines.Add($"{Label(a)} → " + (ok.Count == 0 ? "keine" : string.Join(", ", ok.Select(b => string.Create(CultureInfo.InvariantCulture,
                $"{b.Name} {reach[(a.Pf, b.Pf)] / 1000:0.0} km")))));
            dead.AddRange(miss.Select(b => $"{Label(a)} → {Label(b)}"));
        }
        if (lines.Count > 0)
            msgs.Add($"Info: Navi-Wege zwischen Firmen verschiedener Städte (gerichtet, Länge im Spiel): {string.Join("; ", lines)}");
        if (dead.Count > 0)
            msgs.Add($"Warnung: kein Navi-Weg (keine Aufträge auf dieser Strecke): {string.Join(", ", dead.Take(12))}{(dead.Count > 12 ? $" und {dead.Count - 12} weitere" : "")}");
        // Garagen: erreichbar und Firmensitz-Stadt mit Firma, die Aufträge in andere Städte bekommen kann
        foreach (var g in sites.Where(s => s.Garage))
        {
            int toN = companies.Count(c => reach.ContainsKey((g.Pf, c.Pf))), fromN = companies.Count(c => reach.ContainsKey((c.Pf, g.Pf)));
            var home = companies.Where(c => c.City == g.City).ToList();
            var homeOk = home.Where(c => companies.Any(b => b.City != c.City && reach.ContainsKey((c.Pf, b.Pf)))).ToList();
            string state = home.Count == 0 ? "Warnung: keine Firma in dieser Stadt – erster Auftrag beim Firmensitz hier unmöglich"
                         : homeOk.Count == 0 ? "Warnung: keine Firma dieser Stadt hat einen Navi-Weg in eine andere Stadt – erster Auftrag unmöglich"
                         : $"Firmen hier mit Wegen in andere Städte: {string.Join(", ", homeOk.Select(c => c.Name))}";
            msgs.Add($"{(state.StartsWith("Warnung") ? "Warnung" : "Info")}: Garage ({g.City}): Navi-Weg zu {toN}/{companies.Count} Firmen, von {fromN}/{companies.Count}; " +
                     (state.StartsWith("Warnung: ") ? state["Warnung: ".Length..] : state));
        }
        return msgs;
    }

    /// <summary>Inhalt von def/company/&lt;firma&gt;/editor/&lt;stadt&gt;.sii.</summary>
    public static string CompanyDefFile(string company, string city, string prefab, string mapName) =>
        "SiiNunit\n{\n" +
        $"# Firma {company} in {city} (Karte {mapName}, erzeugt von osm2ets)\n" +
        $"company_def : .{city} {{\n\tcity: {city}\n\tprefab: {prefab}\n}}\n" +
        "}\n";
}
