// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

public sealed record WriteResult(
    int RoadsWritten,
    int RoadsSkipped,
    int Items,
    int StyleChanges,
    Vector3 StartPosition,
    string? StartRoad,
    List<string> Warnings,
    int Connections = 0,
    int Reversed = 0,
    int TerrainClamped = 0,
    List<Overlaps.Violation>? Overlaps = null,
    int BranchesTrimmed = 0);

/// <summary>Spurmitte eines Kreuzungs-Prefabs mit der Höhe seiner Fläche.</summary>
/// <param name="Edge">Abstand von der Spurmitte bis zum Fahrbahnrand (m).</param>
/// <param name="Arms">Straßen an dieser Kreuzung.</param>
public readonly record struct JunctionLane(RoadEntry Lane, float Edge, HashSet<RoadEntry>? Arms = null);

/// <summary>Baut aus dem Zwischenformat eine TruckLib-Karte.</summary>
public static class MapWriter
{
    /// <summary>Gesperrte Zufahrt am Autobahnrand: so viele Meter ab dem Rand ohne Straßengelände.</summary>
    public const double InsideBare = 0.0;
    /// <summary>Autobahnstücke, deren Mittellinie so nah (m) am Ende einer gesperrten Zufahrt liegt, verlieren dort ihr Straßengelände.</summary>
    public const float EdgeTerrainReach = 15f;
    public static int FieldTransPlaced;
    /// <summary>Pseudo-Straßenklasse der Gleise im Zwischenformat (railway=rail, Gleiszahl als lanes). Gleise
    /// sind ein eigenes Netz ohne Verbindung zu den Straßen: keine Kreuzungs-Prefabs, keine Sperrbaken, kein
    /// Auseinanderrücken als Richtungsfahrbahn; Straßentyp, KI-Züge usw. aus mapping.jsonc.</summary>
    public const string RailClass = "railway";

    public static bool IsRail(RoadEntry r) => r.Runs.Any(x => x.Highway == RailClass);

    /// <summary>Straßen-Items mit Einbahn (OSM oneway): befahrbar nur vom Anfangs- zum Endknoten (die Pipeline richtet
    /// Ketten mit Einbahn in Fahrtrichtung aus). Für die Prüfung der Navi-Wege (<see cref="Junctions.CheckReachable"/>).</summary>
    public static readonly HashSet<Road> OneWayRoads = [];

    // Spielgrenzen (TruckLib: Road.MinLength bei HighPoly, Road.MaxLength).
    // TruckLib prüft beides NICHT selbst; doppelte Punkte bringen den Prozess
    // sogar zum Absturz (Stapelüberlauf). Daher hier streng prüfen.
    public const float MinSegment = 1.25f;
    public const float MaxSegment = 1000f;

    /// <summary>So oft höchstens beginnt die Planung der Kreuzungen von vorn (<see cref="Junctions.Replan"/>).</summary>
    public const int Replans = 3;

    public static (Map Map, WriteResult Result) Build(IntermediateFile input, MappingConfig mapping,
        Interchanges.PpdSource? prefabs = null, BuildingCatalog? buildings = null)
    {
        Junctions.Yielding.Clear();
        // die Planung verändert die Eingabe (Straßen, gekürzte Hallen …): für einen neuen Anlauf eine unberührte Fassung ohne das große Raster
        var grid = input.TerrainGrid; string? first = null;
        if (prefabs is not null && Junctions.UseYield)
        {
            input.TerrainGrid = null;
            first = System.Text.Json.JsonSerializer.Serialize(input, IntermediateFile.JsonOptions);
            input.TerrainGrid = grid;
        }
        for (int pass = 0; ; pass++)
        {
            Junctions.MayReplan = first is not null && pass < Replans;
            try { return BuildOnce(input, mapping, prefabs, buildings); }
            catch (Junctions.Replan again)
            {
                Junctions.Yielding.UnionWith(again.Nodes);
                var fresh = System.Text.Json.JsonSerializer.Deserialize<IntermediateFile>(first!, IntermediateFile.JsonOptions)!;
                foreach (var p in typeof(IntermediateFile).GetProperties().Where(p => p.CanRead && p.CanWrite)) p.SetValue(input, p.GetValue(fresh));
                input.TerrainGrid = grid; if (grid is not null) grid.Post = null;
            }
        }
    }

    static (Map Map, WriteResult Result) BuildOnce(IntermediateFile input, MappingConfig mapping, Interchanges.PpdSource? prefabs, BuildingCatalog? buildings)
    {
        var map = new Map
        {
            NormalScale = mapping.Map.NormalScale ?? (float)input.Projection.Scale,
            CityScale = mapping.Map.CityScale ?? (float)input.Projection.Scale,
        };

        var warnings = new List<string>();
        OneWayRoads.Clear();
        Kdop.Reset(); Platforms.Reset(); CrossingGuards.Reset();
        int written = 0, skipped = 0, items = 0, styleChanges = 0;
        // Wasserflächen nur mit Geländeraster (Becken und Wasserspiegel kommen aus den Rasterhöhen)
        TerrainFill.ExtraZoneRects = null;
        TerrainFill.FlatNear = null; TerrainFill.FlatAreaNear = null;
        Yards.Placed.Clear(); Yards.AccessRoads.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear(); TerrainFill.FineAreas.Clear(); ParkEdges.Shapes.Clear(); ParkEdges.Moved = 0;
        Forests.WaterDistance = null;
        var water = Water.Enabled && input.Water.Count > 0 && input.TerrainGrid is { Nx: > 1, Nz: > 1 } ? new Water.Index(input.Water) : null;
        var waterways = Waterways.Enabled && input.Waterways.Count > 0 && input.TerrainGrid is { Nx: > 1, Nz: > 1 } ? new Waterways.Index(input.Waterways) : null;
        RoadEntry? startRoad = null;
        Viewshed.Result? vsPrune = null;

        var valid = new List<RoadEntry>();
        foreach (var entry in input.Roads)
        {
            var problem = Validate(entry, out _, out _);
            if (problem is not null)
            {
                skipped++;
                warnings.Add($"{entry.Id}: übersprungen – {problem}");
                continue;
            }
            valid.Add(entry);
        }
        foreach (var e in valid) foreach (var x in e.Runs) x.OsmLanes = x.Lanes;
        if (LaneSplit.Fill(valid) is > 0 and var split3) warnings.Add($"Info: {split3} dreispurige Abschnitte ohne Angabe je Richtung: Aufteilung aus den anschließenden Straßen (2+1)");
        // Parkplatzeinfahrt aus Schotter: dieselbe schmale Einmündung wie aus Asphalt, der Schotter beginnt hinter ihrem Arm
        string TypeOf(RunEntry run) => run is { Service: "parking_entry", Surface: not null } ? "ger4" : mapping.Resolve(run).RoadType;
        var oldRails = OldRails.Hold(valid);
        Junctions.MarkKerbs(valid);
        CarParks.SplitEntries(valid);
        int parkRoads = CarParks.MarkParkRoads(valid, input.CarParks, input.Buildings);
        if (parkRoads > 0) warnings.Add($"Info: {parkRoads} Service-Wege auf Parkplätzen schmal gebaut (Platz für Stellplätze)");
        int turnLanes = TurnLaneRuns(valid);
        int flipped21 = Junctions.UseLaneChange21 ? Junctions.AlignShort21(valid) : 0;
        if (flipped21 > 0) warnings.Add($"Info: {flipped21} kurze 2+1-Abschnitte neben der Landstraße mit umgekehrter mittlerer Spur an den folgenden Abschnitt angeglichen");
        if (turnLanes > 0) warnings.Add($"Info: {turnLanes} kurze dreispurige Abschnitte vor Kreuzungen als Abbiegespur gewertet (zweispurig gebaut)");
        Triangles.Collapse(valid, warnings);
        Triangles.CollapseStreets(valid, warnings);
        Interchanges.LeadSmoothed = 0;
        int rounded = CornerRounding.Apply(valid);
        RProbe("round", valid);
        if (rounded > 0) warnings.Add($"Info: {rounded} Ecken in Autobahn-/Rampenlinien gerundet (Bogen statt Knick am OSM-Knoten)");
        if (Junctions.JoinNearCorners(valid, run => mapping.Resolve(run).Width / 2) is > 0 and var nearCorners) warnings.Add($"Info: {nearCorners} Ecken dicht neben querenden Wegen als eine Straße gerundet");
        if (CornerRounding.Corners(valid) is > 0 and var corners) warnings.Add($"Info: {corners} scharfe Ecken zwischen langen Geraden als enger Bogen gebaut (die Straße schwänge sonst neben ihre Linie)");
        // Anschlussstellen mit Prefabs (nur wenn Prefab-Daten verfügbar sind)
        // Modelle mittig auf die OSM-Linie setzen, dann Gegenfahrbahnen höchstens berühren lassen
        Junctions.Stations = input.Areas.Where(a => a.Kind is "fuel" or "services" or "rest_area").ToList();
        Junctions.CompanySites = input.Companies; Junctions.CarParkAreas = input.CarParks;
        Junctions.GaragePlaces = input.Places; Junctions.GarageFields = input.Landcover; Junctions.GarageBuildings = input.Buildings;
        Junctions.GarageCities = mapping.Cities;
        var plain21 = new HashSet<long>();
        Junctions.Plain21.Clear(); Junctions.Side50Nodes.Clear();
        if (prefabs is not null)
        {
            if (Interchanges.RouteShortRamps(valid, prefabs) > 0)
                warnings.Add($"Info: kurze Auffahrten als Bogen neben die Fahrbahn gelegt: {string.Join(", ", Interchanges.DownShift.Select(kv => $"Knoten {kv.Key} (Einmündung {kv.Value:0} m stromab)"))}");
            int ra = RestAreas.Prepare(valid);
            if (ra > 0) warnings.Add($"Info: Rastplätze: {ra} Fahrgassen, {RestAreas.Tees.Count} Einmündungen von Zufahrten, {RestAreas.Transitions.Count} Übergänge zu Rampen");
            TwinMerge.Apply(valid, warnings);
            OneWayForks.Prepare(valid);
            if (SmallRounds.Prepare(valid) is > 0 and var rounds) warnings.Add($"Info: {rounds} kleine Kreisverkehre als Prefab gebaut: Knoten {string.Join(", ", SmallRounds.Nodes)}");
        }
        else { RestAreas.Tees.Clear(); RestAreas.Transitions.Clear(); OneWayForks.Nodes.Clear(); SmallRounds.Nodes.Clear(); TwinMerge.Splits.Clear(); TwinMerge.Tight.Clear(); TwinMerge.Changes.Clear(); }
        Time("vor Depots");
        int culverts = Junctions.Culverts(valid);       // vor den Depots: An einer Straße mit Brücke bekommen sie keine Einmündung
        if (prefabs is not null) { Junctions.PrepareSlips(valid, warnings); Junctions.PrepareFuel(valid, warnings); Junctions.PrepareDepots(valid, prefabs.Get, input.TerrainGrid, warnings); }
        RProbe("Depots", valid);
        if (OsmBuildings.EndsBeforeWalls(valid, input.Buildings) is var (wallEnds, wallDrops) && wallEnds + wallDrops > 0)
            warnings.Add($"Info: {wallEnds} Straßen, die in einem Gebäude enden, bis vor die Wand gekürzt, {wallDrops} kurze weggelassen");
        RProbe("Wände", valid);
        Junctions.JoinSight(valid);
        if (Junctions.JoinAcrossFoot(valid) is > 0 and var footJoins)
            warnings.Add($"Info: {footJoins} kurze Straßenstücke zwischen Kreuzung und querendem Fuß-/Radweg mit der Straße dahinter verbunden");
        if ((culverts += Junctions.Culverts(valid)) > 0)
            warnings.Add($"Info: {culverts} Brücken bis {Junctions.CulvertMax:0} m über Bäche dicht an einer Kreuzung als Durchlass gebaut (Straße auf dem Boden)");
        if (Driveways.NarrowMinor(valid, input.Companies) is > 0 and var minorKm)
            warnings.Add($"Info: {minorKm:0.0} km Wohn- und Nebenstraßen ohne Markierung, die nur Sichtstück sind, schmal gebaut");
        if (prefabs is not null)
        {
            int pg = Junctions.PaveGaps(valid);
            if (pg > 0) warnings.Add($"Info: {pg} kurze Feldwegstücke ohne surface zwischen befestigten Straßen als Straße gebaut");
            Junctions.WidenLaybys(valid, warnings);
            OwnJunctions.Prepare(TypeOf, prefabs);
            Junctions.PrepareFieldTees(valid, warnings);
            int gf = Junctions.PrepareGravelForks(valid);
            if (gf > 0) warnings.Add($"Info: {gf} Gabelungen von Schotterwegen{(Junctions.ForksMoved > 0 ? $", {Junctions.ForksMoved} davon einem flach abzweigenden Weg entgegengerückt" : "")}");
            int dt = Junctions.DirtThroughTees(valid);
            if (Junctions.DirtSides.Count > 0) warnings.Add($"Info: {Junctions.DirtSides.Count} Einmündungen von Schotterwegen in Service-Wege und asphaltierte Feldwege: {string.Join(", ", Junctions.DirtSides)}");
            if (dt > 0) warnings.Add($"Info: {dt} Einmündungen mit einem Schotterweg geradeaus: {string.Join(", ", Junctions.DirtThrough)}");
            if (Junctions.DirtCrossings.Count > 0) warnings.Add($"Info: {Junctions.DirtCrossings.Count} kleine Kreuzungen und Einmündungen mit Übergängen an den Schotterwegen: {string.Join(", ", Junctions.DirtCrossings)}");
            OwnJunctions.KeepRest(valid);
            if (OwnJunctions.Kept.Count > 0) warnings.Add($"Info: {OwnJunctions.Kept.Count} Einmündungen von Feldwegen bleiben für ein eigenes Prefab an ihrer Stelle: {string.Join(", ", OwnJunctions.Kept)}");
            if (Junctions.BranchesRoom > 0) warnings.Add($"Info: {Junctions.BranchesRoom} Einmündungen von Schotterwegen eine schmale Straße entlang gerückt (dort zu wenig Platz oder zu flach)");
            if (Driveways.NarrowLinks(valid) is > 0 and var narrowed) warnings.Add($"Info: an {narrowed} kurzen Verbindungen zweier Kreuzungen die Nebenstraßen schmal gebaut (sonst kein Platz für beide)");
            // Grundstückszufahrten mit Kreuzung (Depots stehen fest, Kreuzungen noch nicht)
            Driveways.InNetwork.Clear();
            if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } tge && Driveways.Join(input, valid, mapping.Resolve, (x, z) => tge.HeightAt(x, z)) > 0)
                warnings.Add($"Info: Grundstückszufahrten im Straßennetz: {Driveways.NetBuilt} Wege, {Driveways.Joined} Einmündungen/Gabelungen, {Driveways.Merged} als vierter Arm einer nahen Kreuzung");
            Platforms.MarkWays(input.Platforms, valid);
            Junctions.DetachMinorWays(valid, run => mapping.Resolve(run).Width / 2, warnings); Junctions.Detached.AddRange(SmallRounds.Rest.Where(e => valid.Contains(e.R))); Junctions.EndAtKerb(valid, run => mapping.Resolve(run).Width / 2, warnings); Junctions.SlipsForYards(valid, warnings); Junctions.PrepareFork21(valid, warnings); int lc = Junctions.SplitLaneChanges21(valid); if (lc > 0) warnings.Add($"Info: {lc} Wechsel 2+1 ↔ Landstraße innerhalb einer OSM-Linie geteilt (Übergangs-Prefab)"); Junctions.PrepareUnT(valid, warnings); Junctions.PrepareT12(valid); plain21 = Junctions.PlainLaneChanges(valid, warnings); int s50 = Junctions.PrepareSide50(valid); if (s50 > 0) warnings.Add($"Info: {s50} kurze 2+1-Abschnitte vor einer Kreuzung: Übergang (50 m) liegt ganz auf der Landstraße davor"); }
        TurnRules.Nodes.Clear();
        if (prefabs is not null) TurnRules.Prepare(valid, input.TurnRestrictions, mapping.Resolve);
        if (Environment.GetEnvironmentVariable("OSM2ETS_NOCENTER") is null) LaneCentering.Apply(valid, mapping.Resolve, plain21);
        if (LaneCentering.Shifted > 0) warnings.Add($"Info: {LaneCentering.Shifted} Straßen seitlich versetzt (Modell mittig auf OSM-Linie)");
        if (plain21.Count > 0) warnings.Add($"Info: {plain21.Count} Wechsel 2+1 ↔ Landstraße ohne Übergangs-Prefab (kein Platz, Knick oder Brückenende); an {LaneCentering.Kept} davon mit kurzer Landstraße läuft die Linie gerade durch, die zusätzliche Spur kommt außen hinzu");
        RProbe("center", valid);
        if (Environment.GetEnvironmentVariable("OSM2ETS_NOTWINSEP") is null)
            TwinSeparation.Apply(valid, run => mapping.Resolve(run).EdgeLeft, warnings);
        int laneDrops = prefabs is not null ? Interchanges.PrepareLaneDrops(valid) : 0;
        foreach (var entry in valid) LaneSmoothing.Apply(entry);
        // Brückenläufe vor den Prefabs: Unterführungen auch unter Prefabs, die auf einer Brücke liegen
        var bridgeShots = Underpasses.Snapshot(valid);
        var interchangePlans = new List<Interchanges.Plan>();
        Interchanges.OffsetOf = run => mapping.Resolve(run).Offset;
        if (prefabs is not null)
        {
            foreach (var plan in Interchanges.Find(valid, warnings))
            {
                bool ok;
                try { ok = Interchanges.Prepare(plan, prefabs); }
                catch (Exception ex) { warnings.Add($"Knoten {plan.OsmNode}: {ex.Message}"); ok = false; }
                if (!ok)
                {
                    warnings.Add(plan.Blocked
                        ? $"Knoten {plan.OsmNode} ({plan.Kind}): Brücke/Tunnel im Prefab-Bereich – ohne Prefab gebaut"
                        : $"Knoten {plan.OsmNode} ({plan.Kind}): Straßen zu kurz für Prefabs – übersprungen");
                    continue;
                }
                plan.MainIn.End = new EndInfo { Kind = "prefab" };
                plan.MainOut.Start = new EndInfo { Kind = "prefab" };
                if (plan.Kind == "exit") plan.Ramp.Start = new EndInfo { Kind = "prefab" };
                else if (plan.Kind == "entry") plan.Ramp.End = new EndInfo { Kind = "prefab" };
                // Bauwerk unter dem äußeren Prefab: Straße mit Zusatzspur dazwischen
                if (plan.ExtRoad is not null)
                {
                    valid.Add(plan.ExtRoad);
                    warnings.Add($"Info: Knoten {plan.OsmNode} ({plan.Kind}): {(plan.ExtForCurve ? "Kurve" : "Bauwerk")} im Prefab-Bereich – {plan.Ext:0} m Zusatzspur-Straße zwischen den Prefabs"
                                 + (plan.Shift > 0 ? $", {(plan.Kind == "exit" ? "Teilung" : "Zusammenführung")} {plan.Shift:0} m vom Bauwerk weggerückt" : ""));
                    if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
                        Console.Error.WriteLine($"EXT {plan.ExtRoad.Id} pts " + string.Join(" ", plan.ExtRoad.Points.Select(q => $"({q[0]:0.0},{q[1]:0.0},{q[2]:0.0})")) +
                            " runs " + string.Join(" ", plan.ExtRoad.Runs.Select(x => $"{x.From}-{x.To}{(x.Bridge ? "B" : "")}{(x.Tunnel ? "T" : "")} {x.Role}")));
                }
                if (plan.Moved > 0)
                    warnings.Add($"Info: Knoten {plan.OsmNode} ({plan.Kind}): Einmündung {plan.Moved:0} m stromauf (Rampe läuft in OSM getrennt nebenher)");
                interchangePlans.Add(plan);
            }
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
            foreach (var p in interchangePlans) Console.Error.WriteLine($"PRE {p.OsmNode} {p.Kind} anchor {p.Anchor} dir {p.Direction}");
        // nach den Anschluss-Prefabs: deren Enden zählen nicht mehr als Knoten
        int twoLaneLinks = Interchanges.NormalizeLinkLanes(valid);
        int icSep = Interchanges.SeparateOpposite(interchangePlans);
        warnings.Add($"Info: zweispurige Rampen: {twoLaneLinks}");
        if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
            foreach (var p in interchangePlans) Console.Error.WriteLine($"SEP {p.OsmNode} {p.Kind} anchor {p.Anchor}");
        if (icSep > 0) warnings.Add($"Info: {icSep} gegenüberliegende Anschlussstellen-Prefabs seitlich auseinandergerückt");

        // Stichwege, die auf der Autobahn enden und zu kurz zum Kürzen sind: vor den Kreuzungen weglassen
        Overlaps.PreDropStubs(valid, run => mapping.Resolve(run).Width / 2, warnings);
        RProbe("pre-split", valid);
        TightSplits.Apply(valid, run => ParallelClearance.Reach(mapping.Resolve(run)), warnings);
        RProbe("split", valid);
        var (bent, squeezed) = ParallelClearance.Bend(valid, run => run.Service == RestAreas.Lane ? RestAreas.LaneReach : ParallelClearance.Reach(mapping.Resolve(run)),
            run => mapping.Resolve(run) is var st ? (st.Width / 2 - st.ModelCenter, st.Width / 2 + st.ModelCenter) : default);
        if (bent > 0) warnings.Add($"Info: {bent} Straßen in größerem Bogen um dicht daneben laufende Straßen höherer Klasse geführt" +
                                   (squeezed > 0 ? $" ({squeezed:0} m zwischen zwei Straßen eingeklemmt, unverändert)" : ""));
        RProbe("bend", valid);
        // ebenerdige Kreuzungen normaler Straßen (T/X-Prefabs)
        var junctionPlans = new List<Junctions.Plan>();
        Junctions.Reset();
        PrefabFootprint.Reset();
        PrefabTerrainPoints.Reset();
        if (prefabs is not null)
        {
            string TypeAt(RoadEntry r, bool atStart) => TypeOf(atStart ? r.Runs[0] : r.Runs[^1]);
            // mehrere Durchgänge: eine Kreuzung, deren Arm zu kurz ist, kann im nächsten
            // Durchgang direkt an das inzwischen gesetzte Nachbar-Prefab angeschlossen werden
            // Tankstellen-Einmündungen zuerst: ihre Lage ist auf die Tankstelle abgestimmt, eine Kreuzung
            // daneben schließt direkt an sie an (stabile Sortierung, sonst Reihenfolge wie gefunden)
            if (ForkSpread.Apply(valid, run => mapping.Resolve(run).Width) is { Count: > 0 } spread)
                warnings.Add($"Info: {spread.Count} Gabelungen dicht neben ihrer Straße in zwei Einmündungen aufgeteilt: Knoten {string.Join(", ", spread)}");
            Junctions.YieldVisible(valid, run => mapping.Resolve(run).Width / 2, warnings);
            Junctions.YardsBesideSlips(valid, run => mapping.Resolve(run).Width / 2, warnings);
            int collapsed = Junctions.CollapseShortLinks(valid); Junctions.SpreadShortLinks(valid); int oldRoom = OldRails.MakeRoom(valid, oldRails);
            if (collapsed > 0) warnings.Add($"Info: {collapsed} Kreuzungen dicht nebeneinander (Verbindung unter {Junctions.CollapseMax:0} m) zu einer zusammengefasst");
            Junctions.MergeSameSide(valid, run => mapping.Resolve(run).Width / 2, warnings);
            Junctions.ExtendStubs(valid, warnings);
            Junctions.FreeSlips(valid, run => mapping.Resolve(run).Width / 2, warnings);
            var yields = Junctions.YieldCandidates(valid);
            var pending = Junctions.Find(valid, TypeAt, warnings).OrderBy(p => Junctions.FuelTees.Contains(p.OsmNode) ? 0 : Junctions.SpreadTees.Contains(p.OsmNode) ? 2 : 1).ToList();
            pending.RemoveAll(p => Overlaps.NoPrefabNodes.Contains(p.OsmNode));
            pending = Junctions.OrderPairs(pending, prefabs);
            valid.RemoveAll(Junctions.BypassDrops.Contains);
            var lastReason = new Dictionary<Junctions.Plan, string>();
            foreach (var jp in pending) Junctions.PendingNodes.Add(jp.OsmNode);
            OneWayForks.Edges = run => mapping.Resolve(run) is var st ? (st.Width / 2 - st.ModelCenter, st.Width / 2 + st.ModelCenter) : default;
            RestAreas.SetPlans(pending, prefabs);
            if (pending.Any(p => RestAreas.Is(p.Def))) pending = pending.OrderBy(p => RestAreas.Order(p, prefabs)).ToList();
            var oneways = Junctions.OnewayParts(valid);
            // Kreuzungen, zu denen das Prefab des Spiels nicht passt, bekommen eins nach dem Verlauf ihrer Straßen
            List<Vector2> lights = [.. input.Areas.Where(a => a.Kind == "traffic_signals" && a.Points.Count > 0).Select(a => new Vector2((float)a.Points[0][0], (float)a.Points[0][1]))];
            var own = OwnJunctions.Pick(pending, TypeOf, prefabs, lights); OwnJunctions.Rails = Junctions.CrossingSpots([.. valid, .. oldRails], run => mapping.Resolve(run).Offset);
            // Gabelungen von Schotterwegen zuletzt: sie richten sich nach den Kreuzungen der Straßen
            void Settle()
            {
                foreach (bool gravel in new[] { false, true })
                for (bool progress = true; progress;)
                {
                    progress = false;
                    foreach (var jp in pending.Where(q => Junctions.IsGravel(q.Def) == gravel).ToList())
                    {
                        if (Junctions.B2BNext.ContainsValue(jp)) continue;   // wartet auf die Kette davor
                        try
                        {
                            if (Junctions.Prepare(jp, prefabs, out var reason)) { junctionPlans.Add(jp); if (Junctions.Back2BackMiddle(jp, prefabs) is { } mid) junctionPlans.Add(mid); pending.Remove(jp); Junctions.PendingNodes.Remove(jp.OsmNode); progress = true; }
                            else lastReason[jp] = reason ?? "?";
                        }
                        catch (Exception ex) { lastReason[jp] = $"{ex.GetType().Name}: {ex.Message}"; pending.Remove(jp); if (Junctions.DepotDebug) Console.Error.WriteLine(ex); }
                    }
                }
            }
            Settle();
            // die eigenen nach denen des Spiels: Sie kommen mit dem Platz aus, der übrig ist. Wo eins des Spiels nicht hinpasst, springen sie ein – und umgekehrt
            own.AddRange(OwnJunctions.Rescue(pending, TypeOf, prefabs));
            foreach (var o in own)
                if (OwnJunctions.Place(o, prefabs)) { junctionPlans.Add(o.P); Junctions.PendingNodes.Remove(o.P.OsmNode); }
                else { lastReason[o.P] = "eigenes Prefab: " + o.Why; pending.Add(o.P); }
            if (own.Count > 0) Settle();
            if (OwnJunctions.Sites.Count > 0) warnings.Add($"Info: {OwnJunctions.Sites.Count} Kreuzungen als eigenes Prefab nach dem Verlauf der Straßen gebaut, {own.Count - OwnJunctions.Sites.Count} passten nicht: {string.Join(", ", own.Where(o => !OwnJunctions.Sites.ContainsKey(o.P)).Select(o => $"{o.P.OsmNode} {o.Why}"))}");
            if (Environment.GetEnvironmentVariable("OSM2ETS_OWNDUMP") is { } dump) { OwnJunctions.Dump(dump, own, valid, junctionPlans, lastReason); if (Environment.GetEnvironmentVariable("OSM2ETS_OWNSTOP") == "1") Environment.Exit(3); }
            if (Junctions.MayReplan && lastReason.Keys.Where(q => !junctionPlans.Contains(q)).SelectMany(q => yields.GetValueOrDefault(q.OsmNode, []))
                    .Where(q => !Junctions.Yielding.Contains(q)).ToHashSet() is { Count: > 0 } more) throw new Junctions.Replan(more);
            Junctions.KeepOneway(valid, oneways);
            if (junctionPlans.Where(p => TurnRules.Nodes.TryGetValue(p.OsmNode, out var d) && p.Def == d).Select(p => p.OsmNode).ToList() is { Count: > 0 } ruled)
                warnings.Add($"Info: {ruled.Count} Einmündungen einer Einbahnstraße nach Abbiege-Relationen gebaut: Knoten {string.Join(", ", ruled)}");
            if (Junctions.SurfaceChanges(valid, junctionPlans, run => mapping.Resolve(run).RoadType, prefabs) is var (sc, noTrans) && sc + noTrans.Count > 0)
                warnings.Add($"Info: {sc} Wechsel zwischen Asphalt und Schotter mit Übergang, {noTrans.Count} ohne: {string.Join(", ", noTrans)}");
            OldRails.Enter(valid, oldRails, run => mapping.Resolve(run).Offset);
            if (Junctions.LevelCrossings(valid, junctionPlans, run => mapping.Resolve(run).Offset, run => mapping.Resolve(run).RoadType, prefabs, input.LevelCrossings) is var (railSet, railSkipped) && railSet + railSkipped.Count > 0)
                warnings.Add($"Info: {railSet} Bahnübergänge als Prefab gebaut, {railSkipped.Count} ohne: {string.Join(", ", railSkipped)}");
            if (OldRails.Cut(valid, junctionPlans, [.. JunctionLowerRoads([.. junctionPlans.Where(p => !Junctions.IsLevelCrossing(p.Def))], prefabs, true).Where((_, i) => i % 3 == 0).Select(l => l.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList())],
                    run => mapping.Resolve(run).Width / 2, run => mapping.Resolve(run).Offset) is var (oldPieces, oldGaps) && oldPieces > 0)
                warnings.Add($"Info: {oldRails.Count} stillgelegte Gleise (railway=disused) in {oldPieces} Stücken, {oldGaps}× an einer Straße unterbrochen{(oldRoom > 0 ? $"; an {oldRoom} Stellen Kreuzungen für einen Bahnübergang auseinandergerückt" : "")}");
            foreach (var (jp, reason) in lastReason.Where(kv => !junctionPlans.Contains(kv.Key)))
            {
                warnings.Add($"Knoten {jp.OsmNode} (Kreuzung): kein Prefab – {reason}");
                if (Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null) Console.Error.WriteLine($"JFAIL {jp.OsmNode} {reason}");
            }
            if (Junctions.PairFitted.Count > 0)
                warnings.Add($"Info: {Junctions.PairFitted.Count} Kreuzungen dicht hinter einer anderen nach dem kurzen Stück dazwischen eingepasst: {string.Join(", ", Junctions.PairFitted.Select(x => x.Node))}");
            int dropped = valid.RemoveAll(Junctions.Dropped.Contains);
            if (dropped > 0) warnings.Add($"Info: {dropped} kurze Verbindungsstraßen durch direkt verbundene Kreuzungs-Prefabs ersetzt");
            if (Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null)
                foreach (var jp in junctionPlans) Console.Error.WriteLine($"JNODE {jp.OsmNode} {jp.Def.Prefab.Unit} {jp.NodePos.Average(q => q.X):0.0} {jp.NodePos.Average(q => q.Z):0.0} {string.Join(' ', jp.Arms.Select(q => q.Road.Id))}");
            int reached = Junctions.ReachPrefabs(junctionPlans, run => mapping.Resolve(run).Width / 2);
            if (reached > 0) warnings.Add($"Info: {reached} gelöste Feld-/Fußwege bis an den Rand des Kreuzungs-Prefabs verlängert");
            Junctions.TrimKerbs(junctionPlans.Count == 0 ? [] : [.. JunctionLowerRoads(junctionPlans, prefabs, true).Where((_, i) => i % 3 == 0).Select(l => l.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList())], run => mapping.Resolve(run).Width / 2);
            Junctions.TuckAtSide50(junctionPlans, run => mapping.Resolve(run).Width / 2);
            if (Junctions.KeptOnLine.Count > 0) warnings.Add($"Info: {Junctions.KeptOnLine.Count} Kreuzungsarme gleich hinter ihrem Bogen zurück auf der Linie (auf einer langen Geraden lagen sie bis zu deren Ende daneben): {string.Join(", ", Junctions.KeptOnLine)}");
            if (Junctions.HousesAvoided.Count > 0) warnings.Add($"Info: {Junctions.HousesAvoided.Count} Kreuzungsarme enger angeschlossen, der weite Bogen lief durch Häuser: {string.Join(", ", Junctions.HousesAvoided)}");
            int asideOf = OneWayForks.Clear(valid, junctionPlans, p => [.. JunctionLowerRoads([p], prefabs, true).Where((_, i) => i % 3 == 0).Select(l => l.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList())],
                run => mapping.Resolve(run) is var st ? (st.Width / 2 - st.ModelCenter, st.Width / 2 + st.ModelCenter) : default);
            if (asideOf > 0) warnings.Add($"Info: {asideOf} Einbahnstraßen neben einer Gabelung zur Seite gerückt");
            int smooth = Junctions.SmoothPlainChains(valid);
            Junctions.SmoothShortEnds(junctionPlans);
            if (smooth > 0) warnings.Add($"Info: {smooth} kurze Verbindungen zwischen zwei Prefabs (Wechsel 2+1 ↔ Landstraße oder scharfer Knick) als ein glatter Bogen gelegt");
        }

        if (Junctions.Dragged > 0) warnings.Add($"Info: {Junctions.Dragged} Arme weggerückter Kreuzungen seitlich mitgezogen (Versatz weich ausgeglichen, {Junctions.DraggedOn} davon über den nächsten Knoten hinaus)");
        if (Interchanges.LeadSmoothed > 0) warnings.Add($"Info: {Interchanges.LeadSmoothed} Kreuzungsarme in einem Bogen ab dem Prefab-Knoten an die weiterlaufende Straße angeschlossen (statt 8 m gerade und Knick)");
        RProbe("junctions", valid);
        {
            // eigene Gehwege (Pipeline: service "sidewalk") an Kreuzungs-Prefabs unterbrechen – sie liefen sonst
            // quer über die Kreuzungsfläche
            Junctions.SidewalkEnds.Clear(); Junctions.SidewalkCornersSet = 0; Junctions.RoadSidewalkCorners = 0; Junctions.SidewalksLifted = 0;
            int cut = Junctions.CutSidewalks(valid, junctionPlans);
            if (cut > 0) warnings.Add($"Info: {cut} Gehweg-Abschnitte an Kreuzungen unterbrochen, {Junctions.SidewalkEnds.Values.Sum(l => l.Count)} Enden an Kreuzungen (Gehweg-Ecke), {Junctions.SidewalksLifted} angehoben (Feldweg-Einmündung/Prefab-Rand, {Junctions.SidewalkLift:0.00} m), {Junctions.SidewalksExtended} offene Enden bis an die Kreuzung verlängert, {Junctions.SidewalksLedIn} am Straßenrand bis an einen Seitenarm geführt");
            if (OwnJunctions.Walks() is > 0 and var ownWalks) warnings.Add($"Info: {ownWalks} Ecken eigener Kreuzungen mit Gehweg, an {OwnJunctions.WalksOver} Zufahrten und Feldwegen läuft er durch, an {OwnJunctions.WalksRound} fehlt der Platz dafür");
        }
        FieldTransPlaced = 0;
        TransBends.Clear();
        // Flip: die Straße beginnt am Übergang (ihre Richtung liegt am anderen Ende fest) – sein Ursprung kommt an die Kreuzung
        var fieldCuts = new Dictionary<(Junctions.Plan, int), (Vector3 P, Vector3 U, Interchanges.PrefabDef T, bool Flip, Interchanges.PrefabDef? T2)>();
        var transHeads = new List<(Vector2 P, Vector2 Out)>();   // straßenseitige Enden der Übergänge
        var transNodes = new List<Vector3>();                    // … mit ihrer Höhe: waagrecht am Kreuzungs-Prefab
        foreach (var jp in junctionPlans)
            for (int i = 0; i < jp.Arms.Length; i++)
            {
                var ar = jp.Arms[i].Road;
                if (!valid.Contains(ar)) continue;
                var pk = jp.NodePos[jp.NodeOf[i]];
                bool st = Junctions.StartsAt(ar, pk);
                // auch wo der Asphalt vor dem Schotter so kurz ist, dass ihn das Prefab schon verschluckt hat
                bool dirtArm = Junctions.UseGravelT ? Junctions.IsDirtTrack(st ? ar.Runs[0] : ar.Runs[^1]) : Junctions.FieldArmAt(ar, st);
                // schmale Straße (ger4) an einem breiten Kreuzungsarm: Übergang breit → schmal
                bool narrowing = Junctions.UseMinimTrans && !dirtArm && i != jp.SnapArm && Junctions.WideArm(jp.Def, jp.NodeOf[i])
                    && mapping.Resolve(st ? ar.Runs[0] : ar.Runs[^1]).RoadType == "ger4";
                // eigene Feldweg-Einmündung und Schotter-Gabelung bringen den Schotter mit; sonst (T + Übergang, Kreuzung mit
                // Feldweg-Arm) Übergang setzen
                if (Junctions.IsGravel(jp.Def) || (narrowing ? (Junctions.MinimTrans, Junctions.MinimTransLength)
                    : dirtArm ? Junctions.GravelTransition(jp.Def, jp.NodeOf[i]) : null) is not var (transDef, L)) continue;
                if (Junctions.Unmarked(st ? ar.Runs[0] : ar.Runs[^1])) transDef = Junctions.Plain(transDef);
                var pts = st ? ar.Points : Enumerable.Reverse(ar.Points).ToList();
                var p0 = ToVector(pts[0]);
                // kleiner Kreisverkehr: zwei Stücke, die in der Breite genau passen, wenn der Platz reicht
                Interchanges.PrefabDef? second = null;
                if (narrowing && SmallRounds.Is(jp.Def) && (st ? ar.End : ar.Start)?.Kind == "prefab" && Interchanges.ArcLengthOf(ar) >= SmallRounds.TransLength + SmallRounds.TransRest)
                {
                    bool plain = Junctions.Unmarked(st ? ar.Runs[0] : ar.Runs[^1]); L = SmallRounds.TransLength;
                    (transDef, second) = plain ? (Junctions.Plain(SmallRounds.TransWide), Junctions.Plain(SmallRounds.TransSlim)) : (SmallRounds.TransWide, SmallRounds.TransSlim);
                }
                var u = ToVector(pts[1]) - p0; u.Y = 0;
                if (u.LengthSquared() < 1e-4f) continue;
                u = Vector3.Normalize(u);
                // kurzes Stück bis zur nächsten Kreuzung: auch ein schmaler Übergang, wenn die Straße dahinter ohne engen Bogen hinüberfindet
                bool Reaches()
                {
                    var o = -Vector2.Normalize(new Vector2(jp.Inward[jp.NodeOf[i]].X, jp.Inward[jp.NodeOf[i]].Z)); var fe = ToVector(pts[^1]); var fb = ToVector(pts[^2]);
                    var far = new Vector2(fe.X, fe.Z); var into = far - new Vector2(fb.X, fb.Z); if (into.LengthSquared() < 1e-4f) return false;
                    foreach (var q in junctionPlans) for (int k = 0; k < q.NodePos.Length; k++) if (q != jp && Vector3.Distance(q.NodePos[k], fe) < 1) into = new(q.Inward[k].X, q.Inward[k].Z);
                    return Relax.Tightest(new Vector2(pk.X, pk.Z) + o * L, o, far, Vector2.Normalize(into)) < 1 / Junctions.PairNarrow;
                }
                bool atPrefab = (st ? ar.End : ar.Start)?.Kind == "prefab";
                if (second is null && Interchanges.ArcLengthOf(ar) < L + (atPrefab && (dirtArm || (SmallRounds.Is(jp.Def) || Junctions.IsLevelCrossing(jp.Def)) && Reaches()) ? Junctions.TransRestPrefab : Junctions.TransRest)) continue;
                // Übergang auf der Achse des Prefab-Arms (nicht der Feldwegrichtung), danach ein Bogen zurück auf den
                // Feldweg – so lang, wie Feldweg und Umgebung zulassen (TransBendMax…TransBendMin m vom Knoten, keine
                // andere Straße näher als TransClear m)
                var inw = jp.Inward.Length > jp.NodeOf[i] ? jp.Inward[jp.NodeOf[i]] : Vector3.Zero; inw.Y = 0;
                var dOut = inw.LengthSquared() > 1e-4f ? -Vector3.Normalize(inw) : u;
                if (Vector3.Dot(dOut, u) < MathF.Cos(60 * MathF.PI / 180)) dOut = u;
                var head = new Vector3(pk.X, p0.Y, pk.Z) + dOut * L;
                var cum = new List<double> { 0 };
                for (int q = 1; q < pts.Count; q++) cum.Add(cum[^1] + Vector3.Distance(ToVector(pts[q - 1]) with { Y = 0 }, ToVector(pts[q]) with { Y = 0 }));
                var others = valid.Where(r => r != ar).SelectMany(r => r.Points).Select(q => new Vector2((float)q[0], (float)q[2])).ToList();
                List<double[]>? np = null; int jFar = -1;
                // Läuft der Bogen durch Häuser, einen kürzeren nehmen, der weniger davon trifft
                int fewest = int.MaxValue; float usedBend = 0;
                transHeads.Add((new(head.X, head.Z), new(dOut.X, dOut.Z))); transNodes.Add(head with { Y = pk.Y });
                if (narrowing && Driveways.Is(ar) || dirtArm && Junctions.TightGravel(jp, ar))
                {
                    if (!Driveways.Lead(ar, st, head, dOut, narrowing ? 0 : Junctions.GravelRadius, houses: !narrowing)) continue;
                    // wie unten: Richtung schon vom Prefab am anderen Ende festgelegt → Ursprung des Übergangs an die Kreuzung
                    bool turn = st && Junctions.Fixed.Contains(ar) && jp.Origin != jp.NodeOf[i];
                    if (st && !turn) Connector.Reverse(ar);
                    Junctions.Fixed.Add(ar);
                    fieldCuts[(jp, i)] = (pk, dOut, transDef, turn, second);
                    continue;
                }
                for (float bend = TransBendMax; bend >= (narrowing ? L + 10 : TransBendMin) && fewest > 0; bend -= 5)
                {
                    int jj = cum.FindIndex(c => c >= bend);
                    if (jj < 1 || jj >= pts.Count - 1 || cum[^1] - cum[jj] < 15) continue;
                    var pFar = ToVector(pts[jj]); var tF = ToVector(pts[jj + 1]) - pFar; tF.Y = 0;
                    if (tF.LengthSquared() < 1e-4f) continue;
                    tF = Vector3.Normalize(tF);
                    var h2 = new Vector2(head.X, head.Z); var f2 = new Vector2(pFar.X, pFar.Z);
                    float span = Vector2.Distance(h2, f2);
                    if (span < 5) continue;
                    var c1 = h2 + new Vector2(dOut.X, dOut.Z) * (span * 0.4f);
                    var c2 = f2 - new Vector2(tF.X, tF.Z) * (span * 0.4f);
                    var curve = Enumerable.Range(1, 7).Select(q => { float t = q / 8f, v = 1 - t; return v * v * v * h2 + 3 * v * v * t * c1 + 3 * v * t * t * c2 + t * t * t * f2; }).ToList();
                    var pk2 = new Vector2(pk.X, pk.Z);
                    bool clear = curve.All(c => others.All(o => Vector2.DistanceSquared(o, c) > TransClear * TransClear || Vector2.DistanceSquared(o, pk2) < 20 * 20));
                    if (!clear && bend - 5 >= TransBendMin) continue;
                    int hit = Driveways.HousesHit([[head.X, 0, head.Z], .. curve.Select(c => new double[] { c.X, 0, c.Y }), .. pts.Skip(jj)], true, 60);
                    if (hit >= fewest) continue;
                    fewest = hit; usedBend = bend;
                    np = [new double[] { head.X, p0.Y, head.Z }];
                    for (int q = 0; q < curve.Count; q++)
                        np.Add([curve[q].X, p0.Y + (pFar.Y - p0.Y) * (q + 1) / 8f, curve[q].Y]);
                    np.AddRange(pts.Skip(jj));
                    jFar = jj;
                }
                if (np is not null) TransBends.Add(usedBend);
                if (np is null)
                {
                    // zu kurz für einen Bogen: wie bisher Punkte bis L+2 m entfernen, Kopf in L m
                    int Behind() { double acc = 0; int q = 1; for (; q < pts.Count; q++) { acc += Vector3.Distance(ToVector(pts[q - 1]), ToVector(pts[q])); if (acc > L + (second is null ? 2 : 0.5f)) break; } return q; }
                    int k = Behind();
                    if (k >= pts.Count - 1 && second is null)
                    {
                        // gerade Straße ohne Zwischenpunkte bis zur nächsten Kreuzung: unterteilen, sonst entfiele der Übergang
                        SubdivideLinear(ar, L); pts = st ? ar.Points : Enumerable.Reverse(ar.Points).ToList(); k = Behind();
                    }
                    if (k >= pts.Count - (second is null ? 1 : 0)) continue;      // die zwei Stücke lassen nur den letzten Punkt übrig
                    np = [new double[] { head.X, p0.Y, head.Z }];
                    np.AddRange(pts.Skip(k));
                    jFar = k;
                }
                int removed = jFar - (np.Count - (pts.Count - jFar));     // alte Punkte vor jFar minus neue davor
                if (!st) np.Reverse();
                ar.Points = np;
                // ein erster Abschnitt, den Übergang und Bogen ganz ersetzen, entfällt
                ar.Runs = ar.Runs.Where((x, k) => !st || x.To - removed > 0 || k == ar.Runs.Count - 1).Select(x => st ? x.Span(Math.Max(0, x.From - removed), Math.Max(1, x.To - removed)) : x.Span(x.From, Math.Min(x.To, np.Count - 1))).Where(x => x.To > x.From).ToList();
                if (st) ar.Runs[0] = ar.Runs[0].Span(0, ar.Runs[0].To); else ar.Runs[^1] = ar.Runs[^1].Span(ar.Runs[^1].From, np.Count - 1);
                ar.LengthM = Interchanges.ArcLengthOf(ar);
                u = dOut;
                // der Übergang hat seinen Ursprungsknoten (0) am Feldweg: die Straße muss dort enden. Liegt ihre Richtung schon am
                // anderen Ende fest, wechselt der Ursprung an die Kreuzung (deren eigener Ursprung liegt dann an einem anderen Arm)
                bool flip = st && Junctions.Fixed.Contains(ar) && jp.Origin != jp.NodeOf[i];
                if (st && !flip) Connector.Reverse(ar);
                Junctions.Fixed.Add(ar);
                fieldCuts[(jp, i)] = (pk, u, transDef, flip, second);
            }
        var (pairs, reversed) = Connector.Plan(valid, Junctions.Fixed);
        if (Connector.Conflicts.Count > 0 && Junctions.ReOrigin(junctionPlans, Connector.Conflicts) is int ro and > 0)
        {
            var (p2, r2) = Connector.Plan(valid, Junctions.Fixed);
            pairs = p2; reversed += r2;
            warnings.Add($"Info: {ro} Kreuzungs-Prefabs mit anderem Ursprungsarm, damit gerade Fortsetzungen verbunden werden können");
        }
        // Feldweg-Einmündungen: am Prefab-Knoten FieldTransLength m gerade für den Übergang Schotter → Landstraße
        var firstItem = new Dictionary<RoadEntry, Road>();
        var lastItem = new Dictionary<RoadEntry, Road>();

        // Prefabs zuerst setzen, dann die Straßen tangential an ihre Knoten heranführen
        Interchanges.Structures = valid.SelectMany(e => e.Runs.Where(x => x.Bridge || x.Tunnel)
            .SelectMany(x => Enumerable.Range(x.From, x.To - x.From).Select(i =>
                (new Vector2((float)e.Points[i][0], (float)e.Points[i][2]), new Vector2((float)e.Points[i + 1][0], (float)e.Points[i + 1][2]))))).ToList();
        var placed = new List<Interchanges.Placed>();
        var directRamps = new HashSet<RoadEntry>();
        foreach (var plan in interchangePlans)
        {
            try
            {
                var pl = Interchanges.Build(map, plan, prefabs!);
                Interchanges.Adjust(pl);
                // Einfahrt direkt am Spurende-Prefab: die Rampenstraße dazwischen entfällt
                if (plan.DirectRamp) { valid.Remove(plan.Ramp); directRamps.Add(plan.Ramp); }
                if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
                {
                    string R(RoadEntry r) => $"{r.Id} start {string.Join('/', r.Points[0].Select(v => v.ToString("0.0")))} next {string.Join('/', r.Points[1].Select(v => v.ToString("0.0")))} end {string.Join('/', r.Points[^1].Select(v => v.ToString("0.0")))} prev {string.Join('/', r.Points[^2].Select(v => v.ToString("0.0")))}";
                    Console.Error.WriteLine($"IC {plan.OsmNode} {plan.Kind} anchor {plan.Anchor} grade {plan.Grade:0.000}");
                    foreach (var pf in new[] { pl.First, pl.Last }.Distinct()) for (int k = 0; k < pf.Nodes.Count; k++)
                        Console.Error.WriteLine($"   node {k} {pf.Nodes[k].Position} fwd {Vector3.Transform(Vector3.UnitZ * -1, pf.Nodes[k].Rotation)}");
                    foreach (var (nm, rr, st) in new[] { ("in", plan.MainIn, false), ("out", plan.MainOut, true), ("ramp", plan.Ramp, plan.Kind == "exit") }) { if (rr is null) continue; var pts = st ? rr.Points.Take(6) : rr.Points.TakeLast(6); Console.Error.WriteLine($"   {nm} {rr.Id}: " + string.Join(" | ", pts.Select(q => $"{q[0]:0.0},{q[1]:0.00},{q[2]:0.0}"))); }
                }
                placed.Add(pl);
                // direkt angehängte Einfahrt hat ein Spurende-Prefab neu gesetzt: Liste nachführen
                for (int k = 0; k < placed.Count; k++)
                {
                    var q = placed[k];
                    if (Interchanges.Replaced.TryGetValue(q.First, out var nf) || Interchanges.Replaced.ContainsKey(q.Last) || Interchanges.Replaced.ContainsKey(q.RampPrefab))
                        placed[k] = q with { First = Interchanges.Replaced.GetValueOrDefault(q.First, q.First), Last = Interchanges.Replaced.GetValueOrDefault(q.Last, q.Last), RampPrefab = Interchanges.Replaced.GetValueOrDefault(q.RampPrefab, q.RampPrefab) };
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Knoten {plan.OsmNode} ({plan.Kind}): Prefab nicht gesetzt – {ex.GetType().Name}: {ex.Message}");
                if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null) Console.Error.WriteLine(ex);
            }
        }

        var junctionLanes = JunctionLanes(junctionPlans, prefabs);
        // Nebenstraßen von Autobahnen, Rampen und Anschluss-Prefabs wegschieben, wo sie sich überdecken
        {
            var pfObs = new List<(Vector3[] Nodes, float HalfWidth)>();
            foreach (var pl in placed)
                foreach (var pf in new[] { pl.First, pl.Last }.Distinct())
                    pfObs.Add((pf.Nodes.Select(n => n.Position).ToArray(), 8f));
            // lange Segmente fein unterteilen, sonst liegt kein Punkt dort, wo der Weg die Rampe überdeckt
            if (MinorPush.Enabled)
                foreach (var e in valid)
                    if (!e.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")) SubdivideLinear(e, MinorPush.Sample);
            MinorPush.Apply(valid, run => { var st = mapping.Resolve(run); return (st.Width / 2, st.ModelCenter); }, pfObs, warnings, links: true);
            MinorPush.Apply(valid, run => { var st = mapping.Resolve(run); return (st.Width / 2, st.ModelCenter); }, pfObs, warnings);
            MinorPush.Apply(valid, run => { var st = mapping.Resolve(run); return (st.Width / 2, st.ModelCenter); }, pfObs, warnings, tracks: true, junctions: junctionLanes, onPark: CarParks.OnPark(input.CarParks));
            if (LaneGaps.Apply(valid, run => mapping.Resolve(run) is var st ? (st.Width / 2 - st.ModelCenter, st.Width / 2 + st.ModelCenter) : default) is { Count: > 0 } gaps)
                warnings.Add($"Info: {gaps.Count} Zufahrten von einer Straße dicht daneben weggerückt, höchstens {gaps.Max(g => g.M):0.0} m: {string.Join(", ", gaps.Select(g => g.Id))}");
            RProbe("push", valid);
            var pathCorners = CarParks.PathCorners(valid, input.CarParks);
            int offWalls = OsmBuildings.PathsOffBuildings(valid, input.Buildings);
            CarParks.RestoreCorners(pathCorners);
            if (offWalls > 0) warnings.Add($"Info: {offWalls} Punkte von Fußwegen aus Gebäuden heraus neben die Wand gelegt");
            // eingefügte Prüfpunkte, die gerade geblieben sind, wieder entfernen
            if (MinorPush.Enabled)
                foreach (var e in valid)
                    if (!e.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")) DropCollinear(e, 0.02);
        }

        RProbe("walls", valid);
        // Straßenenden an Kreuzungen, denen das Wegschieben einen S-Knick gegeben hat
        var curves = new List<string>();
        if (EndCurves.Apply(valid, junctionPlans.SelectMany(jp => jp.NodePos.Select((q, k) => (new Vector2(q.X, q.Z), Vector2.Normalize(-new Vector2(jp.Inward[k].X, jp.Inward[k].Z))))).Concat(transHeads).ToList(),
                            run => mapping.Resolve(run).Width / 2, curves) is > 0 and var ec)
            warnings.Add($"Info: {ec} Straßenenden an Kreuzungen ohne S-Knick geführt: {string.Join("; ", curves)}");
        RProbe("curves", valid);
        if (Junctions.EaseArms(valid, junctionPlans) is > 0 and var eased) warnings.Add($"Info: {eased} befestigte Arme kleiner oder versetzter Einmündungen in weiterem Bogen geführt");
        RProbe("ease", valid);
        var relaxed = new List<string>();
        if (Relax.Apply(valid, junctionPlans.SelectMany((jp, i) => jp.NodePos.Select((q, k) => (new Vector2(q.X, q.Z), Vector2.Normalize(-new Vector2(jp.Inward[k].X, jp.Inward[k].Z)), i))).Concat(transHeads.Select((h, i) => (h.P, h.Out, -1 - i))).ToList(),
                        run => mapping.Resolve(run) is var st ? (st.Width / 2 - st.ModelCenter, st.Width / 2 + st.ModelCenter) : default, relaxed) is > 0 and var rx)
            warnings.Add($"Info: {rx} Straßen hinter Kreuzungen ohne enge S-Bögen geführt (engster Radius vorher → nachher): {string.Join("; ", relaxed)}");
        RProbe("relax", valid);
        // Steilstücke an waagrechten Prefabs auf die Strecke davor verteilen (bevor Abzweige und Zufahrten sich nach den Höhen richten)
        var levels = placed.SelectMany(pl => new[] { pl.First, pl.Last, pl.RampPrefab }).OfType<Prefab>().SelectMany(pf => pf.Nodes.Select(n => n.Position))
                           .Concat(junctionPlans.SelectMany(jp => jp.NodePos)).Concat(transNodes).ToList();
        var grades = RoadGrades.Apply(valid, levels);

        // Abzweige ohne Prefab bis an den Fahrbahnrand der anderen Straße zurücknehmen
        Overlaps.CenterOf = run => mapping.Resolve(run).ModelCenter;
        Overlaps.FootEnds = 0;
        Overlaps.FlatMerges.Clear();
        int branchesTrimmed = Overlaps.TrimBranches(valid, pairs, run => mapping.Resolve(run).Width / 2, warnings);
        var ownNotes = new List<string>();
        if (prefabs is not null && OwnTees.Apply(valid, pairs, junctionPlans, mapping.Resolve, prefabs, ownNotes) is > 0 and var ownTees) warnings.Add($"Info: {ownTees} Einmündungen als eigenes Prefab gebaut");
        if (ownNotes.Count > 0) warnings.Add($"Info: kein eigenes Prefab: {string.Join("; ", ownNotes)}");
        if (Overlaps.TuckYields(valid, run => mapping.Resolve(run).Width / 2) is > 0 and var tucked) warnings.Add($"Info: {tucked} davon treffen die Straße spitz und laufen unter ihren Rand aus");
        Junctions.ClearSlipEnds(valid, junctionPlans);
        if (Overlaps.FlatMerges.Count > 0) warnings.Add($"Info: {Overlaps.FlatMerges.Count} flache Abzweige ohne Kreuzungs-Prefab laufen in die andere Straße aus: {string.Join(", ", Overlaps.FlatMerges)}");
        if (Overlaps.FootEnds > 0) warnings.Add($"Info: {Overlaps.FootEnds} Fußwegenden bis an den Fahrbahnrand geführt");
        if (Overlaps.FootUnderRoads(valid, pairs, run => mapping.Resolve(run).Width / 2) is > 0 and var under)
            warnings.Add($"Info: Fuß-/Radwege an {under} Stellen unter der Fahrbahn unterbrochen");
        if (Overlaps.FootUnderPrefabs(valid, junctionLanes) is > 0 and var sunk)
            warnings.Add($"Info: Fuß-/Radwege an {sunk} Stellen unter ein Kreuzungs-Prefab gesenkt");
        if (Overlaps.CloseFootGaps(valid, pairs, junctionLanes, run => mapping.Resolve(run).Width / 2) is > 0 and var gapsClosed)
            warnings.Add($"Info: {gapsClosed} Fuß-/Radwege, die bis {Overlaps.FootGap:0} m vor einer Fahrbahn aufhörten, bis unter ihren Rand verlängert");
        if (SmallRounds.ReachUnder(valid, junctionPlans) is > 0 and var onRing) warnings.Add($"Info: {onRing} Wege ohne eigenen Arm bis unter den Rand eines kleinen Kreisverkehrs geführt");
        if (Overlaps.FootFromRoadEnds(valid, run => mapping.Resolve(run).Width / 2) is > 0 and var fromEnds) warnings.Add($"Info: {fromEnds} Fuß-/Radwege beginnen am Rand des Endes einer Straße oder eines Feldwegs");
        if (WalkJoins.Apply(valid, pairs, junctionLanes, run => mapping.Resolve(run).Width / 2) is > 0 and var onWalks) warnings.Add($"Info: {onWalks} Fuß-/Radwege schließen bündig an Gehweg-Ecken eigener Kreuzungen an");
        if (WalkJoins.Level(valid, run => mapping.Resolve(run).Width / 2) is > 0 and var levelled) warnings.Add($"Info: Fuß-/Radwege laufen an {levelled} Zufahrten und Feldwegen auf Höhe der Fahrbahn durch");
        if (Overlaps.FootTeesPlaced > 0) warnings.Add($"Info: {Overlaps.FootTeesPlaced} Straßen und Feldwege enden rechtwinklig am Rand eines durchlaufenden Fuß-/Radwegs");
        if (Overlaps.StepEnds(valid, run => mapping.Resolve(run).Width / 2) is > 0 and var steps)
            warnings.Add($"Info: {steps} freie Straßenenden neben einer höheren oder tieferen Straße gekürzt (Platz für die Böschung)");

        Time("Abzweige");
        // lange Abschnitte teilen, damit die Geländebreite nicht über hunderte Meter
        // an der engsten Stelle hängt
        if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } && TerrainFill.WideRoadTerrain)
            foreach (var entry in valid) Subdivide(entry, 40f);

        // durch Unterteilen und Kürzen entstandene Kleinstabschnitte entfernen
        foreach (var entry in valid) DropShort(entry, MinSegment);

        TurnRules.Split(valid, pairs, junctionPlans);
        // Stile je Abschnitt auflösen, dann Gelände an Nachbarstraßen anpassen
        var styles = new Dictionary<RoadEntry, ResolvedStyle[]>();
        foreach (var entry in valid)
        {
            if (Validate(entry, out var pts, out var ros) is { } verr) throw new InvalidOperationException($"{entry.Id}: {verr}");
            styles[entry] = Enumerable.Range(0, pts.Count - 1).Select(i => mapping.Resolve(entry.Runs[ros[i]])).ToArray();
        }
        int separated = CarriagewaySeparation.Apply(valid, styles);
        // gesperrte Zufahrten erst jetzt (Lage der Autobahn steht), danach Stile neu auflösen
        Overlaps.InsideEnds.Clear();
        Overlaps.LoweredRoads = 0;
        Overlaps.LaneExt = run => Overlaps.LaneExtOf(mapping.Resolve(run).RoadType);
        if (Overlaps.TrimStubs(valid, pairs, run => mapping.Resolve(run).Width / 2, warnings) > 0)
        {
            styles.Clear();
            Junctions.EaseArms(valid, junctionPlans, stubs: true);
            foreach (var entry in valid)
            {
                Overlaps.CloseRunGaps(entry);
                DropShort(entry, MinSegment);
                if (Validate(entry, out var pts, out var ros) is { } verr) throw new InvalidOperationException($"{entry.Id}: {verr}");
                styles[entry] = Enumerable.Range(0, pts.Count - 1).Select(i => mapping.Resolve(entry.Runs[ros[i]])).ToArray();
                if (Overlaps.Through.Contains(entry))
                    styles[entry] = styles[entry].Select(x => x with { Secret = true, ShowInUiMap = true }).ToArray();
            }
            if (Overlaps.Through.Count > 0) warnings.Add($"Info: {Overlaps.Through.Count} gesperrte Wege zwischen zwei Fahrbahnen als Geheimstraße ohne Sperren");
        }
        if (Overlaps.LoweredRoads > 0) warnings.Add($"Info: {Overlaps.LoweredRoads} Straßen am Abzweig zur Autobahn auf Autobahnhöhe gesenkt (Höhenmodell verschmiert die Böschung)");
        Time("gesperrte Zufahrten");
        // Brückenkörper (Railing mit Widerlagern) für Paare paralleler Autobahnbrücken über Straßen:
        // nach dem Auseinanderrücken (Abstand der Linien), Brücke des Trägers als ein Stück
        var decks = new List<Headroom.Deck>();
        {
            var bodies = mapping.BridgeBody is { } bb0 ? BridgeBodies.Plan(valid, bb0, warnings) : [];
            // alle übrigen Brücken: Körper je Straßentyp (Brücke als ein Stück)
            var covered = new HashSet<RunEntry>(bodies.SelectMany(b => new[] { b.Run, b.PartnerRun }).OfType<RunEntry>());
            var open = new List<(RoadEntry Road, RunEntry Run, BridgeOpen Open)>();
            var singles = mapping.BridgeBodies is { Count: > 0 }
                ? BridgeBodies.PlanSingle(valid, mapping.Resolve, mapping.BodyFor, covered,
                                          mapping.BridgeBody?.MaxLength ?? 200f, warnings, PrefabLowerRoads(placed).Concat(JunctionLowerRoads(junctionPlans, prefabs)).ToList(), open)
                : [];
            decks.AddRange(singles.Select(s => new Headroom.Deck(s.Road, s.Run, s.Type.HalfWidth ?? 6.6f, s.Type.Depth)));
            foreach (var (road, run) in bodies.SelectMany(b => new[] { (b.Road, b.Run), (valid.First(r => r.Id == b.Partner), b.PartnerRun) }))
                if (run is not null) decks.Add(new(road, run, 10f, 1.58f));
            var segRun = new Dictionary<RoadEntry, int[]>();
            foreach (var r in bodies.Select(x => x.Road).Concat(singles.Select(x => x.Road)).Concat(open.Select(x => x.Road)).Distinct())
            {
                Validate(r, out var pts2, out var ros2);
                styles[r] = Enumerable.Range(0, pts2.Count - 1).Select(i => mapping.Resolve(r.Runs[ros2[i]])).ToArray();
                segRun[r] = ros2.ToArray();
            }
            foreach (var b in bodies)
            {
                int seg = b.Run?.From ?? b.Segment;
                styles[b.Road][seg] = styles[b.Road][seg] with { Body = mapping.BridgeBody!.Railing, BodyOffset = b.Offset };
            }
            // Abschnitte über ihren Lauf zuordnen: Validate kann Punkte entfernen, dann passen die
            // Punktnummern des Laufs nicht mehr zu den Abschnitten (Körper lag nur auf einem Teil der
            // Brücke, mitten auf der Brücke stand ein Widerlager)
            foreach (var s in singles)
                for (int k = 0; k < styles[s.Road].Length; k++)
                    if (!ReferenceEquals(s.Road.Runs[segRun[s.Road][k]], s.Run)) continue;
                    else styles[s.Road][k] = s.Type.OnBridge(styles[s.Road][k]) with
                    {
                        Deck = s.Type.Drop > 0 || s.Type.Pillar is not null ? s.Type : null,
                        Body = s.Type.Railing, BodyOffset = s.Type.Offset, BodyRight = s.Type.Side == "right", BodyParapet = s.Type.Parapet,
                    };
            foreach (var s in open)
                for (int k = 0; k < styles[s.Road].Length; k++)
                    if (ReferenceEquals(s.Road.Runs[segRun[s.Road][k]], s.Run)) styles[s.Road][k] = s.Open.Apply(styles[s.Road][k]);
            if (open.Count > 0)
                warnings.Add($"Info: {open.Count} Fußwegbrücken ohne Körper: Weg läuft durch, nur Geländer (" + string.Join(", ", open.Select(s => $"({s.Road.Points[s.Run.From][0]:0},{s.Road.Points[s.Run.From][2]:0})")) + ")");
            if (bodies.Count > 0)
                warnings.Add($"Info: Brückenkörper ({mapping.BridgeBody!.Railing}) an {bodies.Count} Brückenpaaren über Straßen: " +
                             string.Join(", ", bodies.Select(b => $"{b.Road.Id}/{b.Partner} {b.Offset:0.0} m")));
            if (singles.Count > 0)
                warnings.Add($"Info: Brückenkörper an {singles.Count} einzelnen Brücken ({singles.Count(s => !s.Merged)} aus mehreren Stücken): " +
                             string.Join(", ", singles.GroupBy(s => s.Type.Railing).Select(g => $"{g.Key} {g.Count()}×")));
        }
        Time("Brückenkörper");
        // noch einmal: Brücken als ein Stück heben ihre Enden, Enden an der Autobahn wurden gesenkt
        foreach (var (ie, ist) in Overlaps.InsideEnds)
            if (ie.Points.Count >= 2) { levels.Add(ToVector(ie.Points[ist ? 0 : ^1])); levels.Add(ToVector(ie.Points[ist ? 1 : ^2])); }
        // Durchfahrtshöhe unter den Brücken – vor dem Ausgleich der Steigungen (senkt die Strecke davor mit) und noch einmal danach
        Headroom.Result Lower() => Headroom.Apply(valid, decks, (r, i) => TerrainClearance.Edges(styles[r][Math.Min(i, styles[r].Length - 1)]),
            (r, i) => styles[r] = [.. styles[r][..(i + 1)], styles[r][i], .. styles[r][(i + 1)..]]);
        var room = Lower();
        var late = RoadGrades.Apply(valid, levels, attached: true);
        if (Lower() is var again && room.Roads + again.Roads > 0)
            warnings.Add($"Info: {Math.Max(room.Roads, again.Roads)} Straßen unter Brücken für die Durchfahrtshöhe gesenkt, höchstens {MathF.Max(room.Most, again.Most):0.0} m");
        if (again.Low.Count > 0)
            warnings.Add($"Warnung: Durchfahrtshöhe unter {again.Low.Count} Brücken zu klein (Kreuzung oder Straßenende darunter): {string.Join(", ", again.Low.Select(x => $"({x.At.X:0},{x.At.Z:0}) {x.Clear:0.0} statt {x.Want:0.0} m"))}");
        grades = new(grades.Pieces + late.Pieces, grades.Points + late.Points, MathF.Max(grades.Most, late.Most), late.Left);
        if (grades.Points > 0) warnings.Add($"Info: {grades.Pieces} steile Straßenstücke (über {RoadGrades.Trigger:P0}) flacher gelegt, {grades.Points} Punkte bis {grades.Most:0.0} m verschoben" + (grades.Left > 0 ? $"; {grades.Left} bleiben steil" : ""));
        // An Anschluss-Prefabs kein Straßengelände auf den ersten 30 m: die Geländestreifen von
        // Rampe und Hauptfahrbahn kreuzen sich dort im spitzen Winkel und falten sich ins Prefab
        foreach (var pl in TerrainFill.WideRoadTerrain ? [] : interchangePlans)
        {
            void Clear(RoadEntry r, bool atStart, bool left)
            {
                if (!styles.TryGetValue(r, out var st)) return;
                double acc = 0;
                int n = r.Points.Count - 1;
                for (int k = 0; k < n && acc < IcTerrainGap; k++)
                {
                    int i = atStart ? k : n - 1 - k;
                    st[i] = left ? st[i] with { TerrainLeft = 0 } : st[i] with { TerrainRight = 0 };
                    acc += Vector3.Distance(ToVector(r.Points[i]), ToVector(r.Points[i + 1]));
                }
            }
            // nur die Seite zum Zwickel: Hauptfahrbahn rechts, Rampe links (Rechtsverkehr)
            Clear(pl.MainIn, false, false); Clear(pl.MainOut, true, false);
            if (pl.Kind != "drop") Clear(pl.Ramp, pl.Kind == "exit", true);
        }
        if (separated > 0) warnings.Add($"Info: {separated} Richtungsfahrbahnen seitlich verschoben (OSM-Abstand kleiner als Vorlagenbreite)");
        Time("Steigungen");
        // Prefab-Flächen als Hindernisse: Strecken von jedem Knoten zur Prefab-Mitte
        var obstacles = new List<(Vector3[] Nodes, float HalfWidth)>();
        foreach (var pl in placed)
            foreach (var pf in new[] { pl.First, pl.Last }.Distinct())
                obstacles.Add((pf.Nodes.Select(n => n.Position).ToArray(), 8f));
        foreach (var jp in junctionPlans) obstacles.Add((jp.NodePos, OwnJunctions.Sites.TryGetValue(jp, out var site) ? site.Kinds.Max(k => k.Half) + 0.75f : Junctions.IsGravel(jp.Def) || Junctions.IsSurfaceChange(jp.Def) ? 2.65f : 6f));
        Driveways.Forks.Clear();
        Driveways.Forks.AddRange(junctionPlans.Where(p => p.NodePos.Length >= 3 && (p.Arms.All(a => Driveways.Is(a.Road))
            || p.Arms.All(a => (Junctions.StartsAt(a.Road, p.Anchor) ? a.Road.Runs[0] : a.Road.Runs[^1]).Role == MappingConfig.VisibleRole) && (p.Def == Junctions.TMM || p.Def == Junctions.TMINIM || p.Def == Junctions.XMM || p.Def == Junctions.XMINIM)))
            .Select(p => p.NodePos.Aggregate(Vector2.Zero, (a, v) => a + new Vector2(v.X, v.Z)) / p.NodePos.Length));
        // Grundstückszufahrten, die man von der Strecke aus sieht (Straßen und Prefabs liegen jetzt fest)
        if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } tgd && Driveways.Enabled && input.Driveways.Count > 0)
        {
            foreach (var e in Driveways.Plan(input, valid, styles, PrefabLowerRoads(placed).Concat(JunctionLowerRoads(junctionPlans, prefabs, true).Where((_, i) => i % 3 == 0)).ToList(),   // je Spur: Mitte, links, rechts
                                             (x, z) => tgd.HeightAt(x, z)))
            {
                valid.Add(e);
                styles[e] = Enumerable.Range(0, e.Points.Count - 1).Select(_ => mapping.Resolve(e.Runs[0])).ToArray();
            }
            warnings.Add($"Info: Grundstückszufahrten ohne Kreuzung: {Driveways.Built} Stücke gebaut ({Driveways.Open} Wege ohne Straße der Karte, offenes Ende), {Driveways.Unseen} Wege von der Strecke aus nicht zu sehen, {Driveways.NoRoom} ohne Platz");
        }
        // Gehwege an Prefabs, die keine haben (Kreisverkehre, Übergänge, kleine Einmündungen)
        if (prefabs is not null)
        {
            var walks = WalksBeside.Plan(valid, styles, junctionPlans, prefabs, fieldCuts.ToDictionary(kv => kv.Key, kv => new WalksBeside.Trans(kv.Value.P, kv.Value.U)), input.Buildings, input.RoundPaths);
            foreach (var e in walks)
            {
                valid.Add(e);
                // links liegt das Prefab mit seinem eigenen Gelände
                styles[e] = Enumerable.Range(0, e.Points.Count - 1).Select(_ => mapping.Resolve(e.Runs[0]) with { TerrainLeft = 0 }).Select(s => e.Id.StartsWith(WalksBeside.Across) ? s with { TerrainRight = 0 } : s).ToArray();
            }
            if (WalksBeside.Rerouted > 0) warnings.Add($"Info: {WalksBeside.Rerouted} Fußwege an einer Ecke auf den Gehweg am Fahrbahnrand gelegt");
            if (walks.Count > 0) warnings.Add($"Info: Gehwege neben Prefabs ohne Gehweg-Ecken (sidewalk=*): {walks.Count} Stücke, {WalksBeside.Metres:0} m");
        }
        Time("Grundstückszufahrten");
        TerrainClearance.Share = false; TerrainClearance.SearchRadius = 80f;
        if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } && TerrainFill.WideRoadTerrain) TerrainClearance.Widen(styles);
        string Stat(string n) { var all = styles.Values.SelectMany(x => x).ToList(); return $"{n}: L {all.Average(x => x.TerrainLeft):0.0} R {all.Average(x => x.TerrainRight):0.0} L0 {all.Count(x => x.TerrainLeft <= 0)} R0 {all.Count(x => x.TerrainRight <= 0)}"; }
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null) Console.Error.WriteLine(Stat("vor"));
        TerrainClearance.HardLimited = 0;
        int terrainClamped = TerrainClearance.Apply(valid, styles, obstacles);
        Time("Geländebreite");
        int rampTerrainCleared = 0;
        foreach (var (ie, ist) in Overlaps.InsideEnds)
            if (styles.TryGetValue(ie, out var ss) && ss.Length > 0)
            {
                // Stück im Autobahnmodell und die nächsten Meter davor ohne Straßengelände: sonst endete das
                // Gelände als breite Stufe kurz vor dem Rand (gesperrte Zufahrt an der A 9 bei Harsdorf);
                // das Füllgelände schließt bis an die Fahrbahn an
                double acc = 0;
                for (int n = 0; n < ss.Length; n++)
                {
                    int k = ist ? n : ss.Length - 1 - n;
                    ss[k] = ss[k] with { TerrainLeft = 0, TerrainRight = 0 };
                    if (k + 1 >= ie.Points.Count) break;
                    acc += Math.Sqrt(Math.Pow(ie.Points[k + 1][0] - ie.Points[k][0], 2) + Math.Pow(ie.Points[k + 1][2] - ie.Points[k][2], 2));
                    if (acc >= InsideBare) break;
                }
            }
        // Gesperrte Zufahrt am Autobahnrand: das Straßengelände der Autobahn auf dieser Seite lag über dem der
        // Zufahrt (Grasecke zwischen Zufahrt und Fahrbahnrand) – dort weglassen, das der Zufahrt reicht bis an den Rand
        int edgeTerrainCleared = 0;
        foreach (var (ie, ist) in Overlaps.InsideEnds)
        {
            if (ie.Points.Count < 2) continue;
            // Knoten am Modellrand über das Randmodell (Bankett) der Autobahn heben – sonst deckte es das
            // Straßengelände der Zufahrt ab (die Höhenangleichung nach TrimStubs hatte ihn wieder gesenkt)
            if (ie.Points.Count >= 3)
            {
                var pe = ie.Points[ist ? 0 : ^1]; var ps = ie.Points[ist ? 1 : ^2];
                ps[1] = Math.Max(ps[1], pe[1] + Overlaps.SplitLift - Overlaps.StubLift);
            }
            var e0 = ie.Points[ist ? 0 : ^1]; var e1 = ie.Points[ist ? 1 : ^2];
            var ep = new Vector2((float)e0[0], (float)e0[2]);
            var inward = Vector2.Normalize(new Vector2((float)(e1[0] - e0[0]), (float)(e1[2] - e0[2])));
            foreach (var o in valid)
            {
                if (o == ie || !o.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")) continue;
                if (!styles.TryGetValue(o, out var os) || os.Length == 0) continue;
                for (int i = 0; i + 1 < o.Points.Count && i < os.Length; i++)
                {
                    var a = new Vector2((float)o.Points[i][0], (float)o.Points[i][2]);
                    var b = new Vector2((float)o.Points[i + 1][0], (float)o.Points[i + 1][2]);
                    var dv = b - a; float l2 = dv.LengthSquared(); if (l2 < 1e-4f) continue;
                    float t = Math.Clamp(Vector2.Dot(ep - a, dv) / l2, 0, 1);
                    if (Vector2.Distance(a + dv * t, ep) > EdgeTerrainReach) continue;
                    if (MathF.Abs((float)o.Points[i][1] - (float)e0[1]) > 3) continue;
                    var rightN = Vector2.Normalize(new Vector2(-dv.Y, dv.X));
                    os[i] = Vector2.Dot(inward, rightN) >= 0 ? os[i] with { TerrainRight = 0 } : os[i] with { TerrainLeft = 0 };
                    edgeTerrainCleared++;
                }
            }
        }
        if (edgeTerrainCleared > 0) warnings.Add($"Info: Straßengelände der Autobahn an {edgeTerrainCleared} Stücken neben gesperrten Zufahrten weggelassen");
        // Abzweige an Kreuzungen ohne Prefab: das Straßengelände der anderen Fahrbahnen am Knoten bedeckte
        // sonst den Abzweig (Wand, nicht befahrbar) – auf seiner Seite weglassen (Füllgelände übernimmt)
        foreach (var (rr, rst, node, others) in Overlaps.RampJoins)
        {
            if (rr.Points.Count < 2) continue;
            var inner = rr.Points[rst ? Math.Min(2, rr.Points.Count - 1) : Math.Max(0, rr.Points.Count - 3)];
            var toward = new Vector2((float)inner[0], (float)inner[2]) - node;
            foreach (var o in others)
            {
                if (!styles.TryGetValue(o, out var os) || os.Length == 0) continue;
                for (int i = 0; i + 1 < o.Points.Count && i < os.Length; i++)
                {
                    var a = new Vector2((float)o.Points[i][0], (float)o.Points[i][2]);
                    var b = new Vector2((float)o.Points[i + 1][0], (float)o.Points[i + 1][2]);
                    if (Vector2.Distance(a, node) > 0.5f && Vector2.Distance(b, node) > 0.5f) continue;
                    var dv = b - a; if (dv.LengthSquared() < 1e-4f) continue; dv = Vector2.Normalize(dv);
                    var rightN = new Vector2(-dv.Y, dv.X);
                    os[i] = Vector2.Dot(toward, rightN) >= 0 ? os[i] with { TerrainRight = 0 } : os[i] with { TerrainLeft = 0 };
                    rampTerrainCleared++;
                }
            }
        }
        Overlaps.RampJoins.Clear();
        if (rampTerrainCleared > 0) warnings.Add($"Info: Straßengelände an {rampTerrainCleared} Seiten an Abzweigen ohne Prefab weggelassen");
        if (TerrainClearance.HardLimited > 0) warnings.Add($"Info: Straßengelände an {TerrainClearance.HardLimited} Seiten schmaler als 2 m (fremder Fahrbahnrand näher)");
        if (TerrainClearance.Share) terrainClamped += TerrainClearance.ClampCurves(valid, styles);
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null) Console.Error.WriteLine(Stat("clear"));
        Time("Kurven");
        Overlaps.ExactRoads = TerrainClearance.Share && UseModelEdges && TerrainFill.GapRamp;
        terrainClamped += Overlaps.EnforceTerrain(valid, styles, obstacles);
        Time("Gelände begrenzt");
        // Straßengelände endet vor Wasserflächen: dort übernimmt das Füllgelände mit feinen Reihen ums Ufer
        if (water is not null && TerrainFill.WideRoadTerrain)
        {
            int wc = water.ClampRoadTerrain(valid, styles);
            if (wc > 0) warnings.Add($"Info: Straßengelände an {wc} Seiten vor Wasserflächen gekürzt (mindestens {Water.RoadMin:0} m)");
        }
        if (waterways is not null)
        {
            // Wasserspiegel grob vorab aus dem Raster (blendet zu tiefe Stellen aus), unter Straßen und Prefabs
            // ausblenden; das Straßengelände endet vor den übrigen Rinnen
            if (input.TerrainGrid is { } tgw) waterways.ComputeLevels((x, z) => tgw.HeightAt(x, z));
            waterways.HideNear(valid, styles, obstacles);
            int wwc = TerrainFill.WideRoadTerrain ? waterways.ClampRoadTerrain(valid, styles) : 0;
            if (wwc > 0) warnings.Add($"Info: Straßengelände an {wwc} Seiten vor Wasserläufen gekürzt (mindestens {Water.RoadMin:0} m)");
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null) Console.Error.WriteLine(Stat("enforce"));
        if (Environment.GetEnvironmentVariable("OSM2ETS_PROBE") is { } probe)
        {
            var pp = probe.Split(',').Select(float.Parse).ToArray();
            foreach (var e in valid) for (int i = 0; i < e.Points.Count - 1; i++)
            {
                var m = new Vector2((float)(e.Points[i][0] + e.Points[i + 1][0]) / 2, (float)(e.Points[i][2] + e.Points[i + 1][2]) / 2);
                if (Vector2.Distance(m, new Vector2(pp[0], pp[1])) < 400)
                    Console.Error.WriteLine($"{e.Id}[{i}] mid {m} y {e.Points[i][1]:0.0} w {styles[e][i].Width} L {styles[e][i].TerrainLeft} R {styles[e][i].TerrainRight}");
            }
        }
        if (CarParks.Enabled && CarParks.KerbBays(input.CarParks, valid, styles, junctionPlans) is > 0 and var bays) warnings.Add($"Info: {bays} Parkbuchten an den Rand ihrer Straße gelegt");
        int entriesCut = CarParks.ShortenEntries(input, valid, styles);
        if (entriesCut > 0) warnings.Add($"Info: {entriesCut} Parkplatzeinfahrten kurz hinter dem Rand der Fläche beendet (Rampe auf die Höhe des Platzes)");
        if (mapping.Platforms is { } rampSpec && Platforms.Reach(input.Platforms, rampSpec, valid, styles) is > 0 and var ways)
            warnings.Add($"Info: {ways} Fußwege zu Bahnsteigen bis auf deren Höhe geführt");
        if (Overlaps.TrimLooseEnds(valid, styles) is > 0 and var loose) warnings.Add($"Info: {loose} offene Wegenden neben einer anderen Fahrbahn gekürzt, bis sie nicht mehr übereinanderliegen");
        OwnTees.KeepOff(valid, styles);
        RProbe("final", valid);
        // Übergänge Asphalt ↔ Schotter liegen auf ihrer eigenen Straße: nur deren Anschlüsse würden gemeldet
        var surfaceNodes = junctionPlans.Where(p => Junctions.IsSurfaceChange(p.Def)).Select(p => p.NodePos).ToHashSet();
        var overlaps = Overlaps.Report(valid, styles, pairs, obstacles.Where(o => !surfaceNodes.Contains(o.Nodes)).ToList());

        if (Markings.Apply(valid, styles, mapping.Markings, input.CityLimits) is { Count: > 0 } lines)
            warnings.Add($"Info: Fahrbahnmarkierungen (km): {string.Join(", ", lines.Select(x => $"{x.Key} {x.Value:0.0}"))}");
        OwnJunctions.Mark(styles);

        var speedInfo = new Dictionary<Road, SpeedLimits.Info>();
        foreach (var entry in valid)
        {
            Validate(entry, out var points, out var runOfSegment);

            Road? road = null;
            ResolvedStyle? previous = null;
            for (int i = 0; i < points.Count - 1; i++)
            {
                var style = styles[entry][i];
                // Auflösung mit zu großer Mindestlänge für dieses Stück: HighPoly nehmen
                float length = Vector3.Distance(points[i], points[i + 1]);
                if (length < MinLengthFor(style.Resolution))
                    style = style with { Resolution = RoadResolution.HighPoly };
                if (road is null)
                {
                    road = Road.Add(map, points[0], points[1], style.RoadType, style.TerrainLeft, style.TerrainRight);
                    ApplyStyle(road, style);
                }
                else if (style == previous)
                {
                    road = road.Append(points[i + 1]);
                    ApplyFlags(road, style);
                }
                else
                {
                    road = road.Append(points[i + 1], style.RoadType, style.TerrainLeft, style.TerrainRight);
                    ApplyStyle(road, style);
                    styleChanges++;
                }
                RegisterSector(map, road);
                if (entry.Runs[runOfSegment[i]].Service == "car_park_road")
                    foreach (var side in new[] { road.Left, road.Right })
                    {
                        // Zufahrt auf dem Parkplatz: Gelände daneben Parkplatz-Asphalt (Farbe „light“ = Standard), kein Seitenrand
                        side.Terrain.QuadData.BrushMaterials[0] = new Material(new Token(Landcover.Materials["carpark_asphalt"]));
                        side.LeftEdge = default; side.RightEdge = default;
                    }
                speedInfo[road] = new SpeedLimits.Info(entry.Runs[runOfSegment[i]], style);
                if (entry.Runs[runOfSegment[i]].Oneway) OneWayRoads.Add(road);
                if (i == 0) firstItem[entry] = road;
                previous = style;
                items++;
            }
            lastItem[entry] = road!;
            written++;

            if (IsBetterStart(entry, startRoad))
                startRoad = entry;
        }

        var startPos = Vector3.Zero;
        if (startRoad is not null)
        {
            int k = StartSegment(startRoad);
            var a = ToVector(startRoad.Points[k]);
            var b = ToVector(startRoad.Points[k + 1]);
            startPos = (a + b) / 2f;  // Mitte des Abschnitts, nicht an einem Bauwerksende
            map.StartPosition = startPos;
            map.StartRotation = MathEx.GetNodeRotation(a, b);
        }

        // Trennstellen vor einer Einbahn-Einmündung: beide Enden in derselben Richtung, sonst bleibt ein Keil zwischen ihnen offen
        foreach (var (exit, rest, dir, restFirst) in TurnRules.Splits)
            if (lastItem.TryGetValue(restFirst ? rest : exit, out var la) && firstItem.TryGetValue(restFirst ? exit : rest, out var fi))
            {
                var slope = fi.ForwardNode.Position - la.Node.Position; float flat = new Vector2(slope.X, slope.Z).Length();
                la.ForwardNode.Rotation = fi.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, slope.Y / MathF.Max(flat, 0.1f), dir.Y));
                la.ForwardNode.FreeRotation = fi.Node.FreeRotation = true;   // sonst rechnet Recalculate sie wieder aus
            }
        // Durchgehende Fahrbahnen an Knoten verbinden (Ende von A = Anfang von B)
        int connections = 0;
        foreach (var (a, b) in pairs)
        {
            try
            {
                lastItem[a].ForwardNode.Merge(firstItem[b].Node);
                connections++;
            }
            catch (InvalidOperationException ex)
            {
                warnings.Add($"{a.Id} → {b.Id}: nicht verbunden – {ex.Message}");
            }
        }

        if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } tg)
        {
            if (!TerrainFill.WideRoadTerrain && Environment.GetEnvironmentVariable("OSM2ETS_MEDIAN_SLOPES") is not null)
            {
                int sloped = MedianSlopes.Apply(valid, styles, firstItem, lastItem);
                warnings.Insert(0, $"Info: Mittelstreifen-Böschungen: {sloped} Geländeseiten zur tieferen Nachbarfahrbahn geneigt");
            }
        }

        int prefabCount = 0;
        foreach (var pl in placed)
        {
            var plan = pl.Plan;
            try
            {
                // Rampen direkt angehängter Einfahrten gibt es nicht mehr: ihre Prefabs hängen schon aneinander
                bool Gone(RoadEntry r) => directRamps.Contains(r);
                if (!Gone(plan.MainIn)) pl.First.Attach(pl.FirstIn, lastItem[plan.MainIn].ForwardNode);
                if (!Gone(plan.MainOut)) pl.Last.Attach(pl.LastOut, firstItem[plan.MainOut].Node);
                if (Gone(plan.Ramp)) { }
                else if (plan.Kind == "exit") pl.RampPrefab.Attach(pl.RampNode, firstItem[plan.Ramp].Node);
                else if (plan.Kind == "entry") pl.RampPrefab.Attach(pl.RampNode, lastItem[plan.Ramp].ForwardNode);
                if (plan.ExtRoad is not null && pl.ExtFrom is not null && pl.ExtTo is not null)
                {
                    pl.ExtFrom.Attach(pl.ExtFromNode, firstItem[plan.ExtRoad].Node);
                    pl.ExtTo.Attach(pl.ExtToNode, lastItem[plan.ExtRoad].ForwardNode);
                }
                Interchanges.FixRotations(pl);   // Attach übernimmt sonst die gekippte Prefab-Knotendrehung
                foreach (var pf in new[] { pl.First, pl.Last })
                    RegisterSector(map, pf.Nodes[0].Position);
                prefabCount += 2;
            }
            catch (Exception ex)
            {
                warnings.Add($"Knoten {plan.OsmNode} ({plan.Kind}): Prefab nicht gesetzt – {ex.GetType().Name}: {ex.Message}");
                if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null) Console.Error.WriteLine(ex);
            }
        }
        // Übergangs-Prefab (Schotter → Asphalt, breit → schmal): Knoten 1 (Straßenseite) an Knoten ni von pf, Knoten 0 am
        // Feldweg; zurück kommt es mit dem Index seines freien Knotens
        (Prefab Part, ushort Outer) PutTransition(Prefab pf, ushort ni, Interchanges.PrefabDef t, Vector3 dir, bool flip)
        {
            var at = pf.Nodes[ni].Position;
            var tppd = prefabs!.Get(t.PpdPath);
            var loc = Interchanges.CalibrateNodes(tppd, t.Unit, Quaternion.Identity);
            bool wideFirst = SmallRounds.WideFirst(t);                 // Knoten 0 an der Kreuzung statt an der Straße
            var v01 = wideFirst ? loc[0] - loc[1] : loc[1] - loc[0];   // von der Straße zur Kreuzung
            // Achse des Kreuzungsarms statt der Feldwegrichtung: beide Prefabs teilen den Knoten, er hat nur eine Richtung.
            // v380/v381 lag der Übergang entlang des Feldwegs, 4,7° gegen den Arm verdreht (Knick mitten in der
            // Prefab-Verbindung). Der Feldweg biegt danach ab.
            var uOut = ArmAxisOut(pf, ni, dir);
            var rot = Interchanges.YawTo(tppd, t.Unit, v01, -uOut);
            var pos0 = wideFirst ? at : at + uOut * new Vector2(v01.X, v01.Z).Length();
            var part = Interchanges.AddPrefab(map, pos0, t.Unit, tppd, rot);
            // Lage nachjustieren: Straßenknoten genau auf den Kreuzungsknoten
            var delta = at - part.Nodes.MinBy(nn => Vector3.Distance(nn.Position, at))!.Position;
            if (delta.Length() > 0.01f) { map.Delete(part); part = Interchanges.AddPrefab(map, pos0 + delta, t.Unit, tppd, rot); }
            part.Variant = t.Variant; part.Look = t.Look; part.ViewDistance = 1400;
            PrefabTerrainPoints.Register(part, tppd);
            PrefabFootprint.Register(part, tppd);            // Gelände darunter absenken wie unter Kreuzungen
            if (flip != wideFirst) part.ChangeOrigin(1);
            int t1 = Vector3.Distance(part.Nodes[0].Position, at) < Vector3.Distance(part.Nodes[1].Position, at) ? 0 : 1;
            pf.Attach(ni, part, (ushort)t1);
            FieldTransPlaced++;
            return (part, (ushort)(1 - t1));
        }
        int junctionsSet = 0;
        foreach (var jp in junctionPlans)
        {
            try
            {
                var pf = Junctions.Build(map, jp, prefabs!);
                if (jp.NoLines) pf.Variant = Junctions.Plain(jp.Def.Prefab).Variant;
                try
                {
                    // Knoten 0 zuerst, damit ein Fehler dort nichts halb verbunden zurücklässt
                    int cnt = pf.Nodes.Count;
                    foreach (int i in Enumerable.Range(0, jp.Arms.Length).OrderBy(i => Junctions.NodeIndex(jp, jp.NodeOf[i], cnt)))
                    {
                        var a = jp.Arms[i];
                        ushort ni = Junctions.NodeIndex(jp, jp.NodeOf[i], cnt);
                        if (Junctions.Dropped.Contains(a.Road))
                        {
                            if (i == jp.SnapArm && jp.SnapTo.Plan.Placed is { } other)
                            {
                                var q = jp.SnapTo;
                                ushort qi = Junctions.NodeIndex(q.Plan, q.Plan.NodeOf[q.Arm], other.Nodes.Count);
                                if (jp.SnapTrans is { } mid)
                                {
                                    // Asphalt-Prefab – Übergang – Schotter-Gabelung: jeder gemeinsame Knoten schaut in das Teil, dem er gehört
                                    var inQ = q.Plan.Inward[q.Plan.NodeOf[q.Arm]];
                                    var (mp, outer) = PutTransition(other, qi, mid, -inQ, false);
                                    pf.Attach(ni, mp, outer);
                                    other.Nodes[qi].Rotation = MathEx.GetNodeRotation(inQ);
                                    pf.Nodes[ni].Rotation = MathEx.GetNodeRotation(-jp.Inward[jp.NodeOf[i]]);
                                    continue;
                                }
                                pf.Attach(ni, other, qi);
                                // der gemeinsame Knoten behält beim Verbinden die Drehung des Nachbarn. Ist er hier der Ursprung, legt das
                                // Spiel dieses Prefab nach ihm: er muss hineinschauen, sonst läge es rückwärts über dem Nachbarn
                                if (ni == 0) pf.Nodes[0].Rotation = MathEx.GetNodeRotation(jp.Inward[jp.NodeOf[i]]);
                                // Kette Rücken an Rücken: gemeinsamer Knoten schaut in das zuletzt gesetzte Prefab
                                if (jp.Def == Junctions.B2BX || jp.SnapTo.Plan.Def == Junctions.B2BX) pf.Nodes[ni].Rotation = MathEx.GetNodeRotation(jp.Inward[jp.NodeOf[i]]);
                            }
                            else if (jp.Direct.TryGetValue(i, out var beside) && beside.Plan.Placed is { } next)
                            {
                                pf.Attach(ni, next, Junctions.NodeIndex(beside.Plan, beside.Plan.NodeOf[beside.Arm], next.Nodes.Count));
                                if (ni == 0) pf.Nodes[0].Rotation = MathEx.GetNodeRotation(jp.Inward[jp.NodeOf[i]]);
                            }
                            continue;
                        }
                        var at = pf.Nodes[ni].Position;
                        if (!firstItem.ContainsKey(a.Road)) continue;   // Arm später ganz entfallen (zu kurz)
                        if (fieldCuts.TryGetValue((jp, i), out var fc))
                        {
                            var (ftp, outer) = PutTransition(pf, ni, fc.T, fc.U, fc.Flip);
                            if (fc.T2 is { } slim)
                            {
                                var before = ftp;
                                (ftp, outer) = PutTransition(before, outer, slim, fc.U, fc.Flip);
                            }
                            var ffr = Junctions.StartsAt(a.Road, ftp.Nodes[outer].Position) ? firstItem[a.Road].Node : lastItem[a.Road].ForwardNode;
                            ftp.Attach(outer, ffr);
                            if (fc.Flip) ftp.Nodes[outer].Rotation = MathEx.GetNodeRotation(fc.U);
                            continue;
                        }
                        if (Junctions.StartsAt(a.Road, at)) pf.Attach(ni, firstItem[a.Road].Node);
                        else pf.Attach(ni, lastItem[a.Road].ForwardNode);
                    }
                    Junctions.FixNodeRotations(jp, pf);
                }
                catch { map.Delete(pf); throw; }
                RegisterSector(map, pf.Nodes[0].Position);
                foreach (var n in pf.Nodes) RegisterSector(map, n.Position);
                junctionsSet++;
            }
            catch (Exception ex)
            {
                warnings.Add($"Knoten {jp.OsmNode} (Kreuzung): Prefab nicht gesetzt – {ex.GetType().Name}: {ex.Message}");
                if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null) Console.Error.WriteLine(ex);
            }
        }
        // Neigung aller Prefab-Knoten aus der Prefab-Ebene (das Spiel setzt Prefabs nach dem Ursprungsknoten)
        PrefabFootprint.FixPitch(map);
        if (prefabs is not null) Junctions.FinishDepots(map, prefabs.Get, junctionPlans, warnings);
        Time("Straßen gesetzt");
        FuelRoofs.Clear();
        // Tankstellen ohne ganze Anlage: Dach mit Zapfsäulen, vor Gebäuden, Parkplätzen und Gelände
        if (prefabs is not null && FuelRoofs.Enabled && input.FuelRoofs.Count > 0)
        {
            var (roofs, noRoof) = FuelRoofs.Plan(map, input, valid, styles, prefabs.Get, mapping.FuelBrands);
            warnings.Add($"Info: Tankstellen als Zapfsäulen-Dach: {roofs} von {input.FuelRoofs.Count(f => !Junctions.FuelPlaced.Contains(f.OsmWay))}{(noRoof.Count > 0 ? "; nicht: " + string.Join("; ", noRoof) : "")}");
        }
        if (OsmBuildings.CutByDepots(input.Buildings, Junctions.DepotZones) is > 0 and var cutHalls)
            warnings.Add($"Info: {cutHalls} große Gebäude neben ihrem Firmen-Depot gekürzt (der Rest steht als eigene Halle daneben)");
        // Firmenhöfe auf den OSM-Flächen: vor Gebäuden, Bäumen und Gelände (die halten Abstand, das Gelände wird eben)
        if (prefabs is not null && Yards.Enabled)
        {
            int ny = Yards.Plan(map, input, valid, styles, warnings);
            if (ny > 0) warnings.Add($"Info: Firmenhöfe: {ny} – Abstellplätze aus dem Depot auf einen eigenen Hof auf der Firmenfläche verlegt");
        }
        // Parkplätze auf Firmenflächen: Untergrund nach OSM-surface, Stellplatz-Markierungen (nach den Höfen)
        Time("Zufahrten");
        if (prefabs is not null && CarParks.Enabled && input.CarParks.Count > 0)
            CarParks.Plan(map, input, valid, styles, warnings);
        // Fußball- und Hubschrauberlandeplätze: vor Gebäuden, Bäumen und Gelände
        if (mapping.Pitches is { Count: > 0 } pitchSpecs && Pitches.Plan(map, input, pitchSpecs, valid, styles) is { } pt && pt.Placed + pt.Blocked.Count > 0)
            warnings.Add($"Info: Plätze aus OSM: {pt.Placed} von {input.Pitches.Count} gesetzt (sport=soccer, aeroway=helipad){(pt.Blocked.Count > 0 ? "; nicht: " + string.Join("; ", pt.Blocked) : "")}");
        // Bahnsteige neben den gebauten Gleisen: ebenfalls vor Gebäuden, Bäumen und Gelände
        if (mapping.Platforms is { } platformSpec && Platforms.Plan(input.Platforms, platformSpec, valid, styles, firstItem, lastItem) is var pl0 && pl0.Placed + pl0.Skipped.Count > 0)
            warnings.Add($"Info: Bahnsteige (railway=platform): {pl0.Placed} von {input.Platforms.Count}, zusammen {pl0.Length:0} m{(pl0.Skipped.Count > 0 ? "; ohne: " + string.Join("; ", pl0.Skipped) : "")}");
        // Rastplätze: Stellplätze für Lkw und Pkw neben den Fahrgassen
        Time("Parkplätze");
        RestParking.Reset();
        if (prefabs is not null && input.RestAreas.Count > 0)
            RestParking.Plan(map, input, valid, styles, firstItem, lastItem, warnings);
        if (PrefabFootprint.TurnedOrigins(map) is { Count: > 0 } turned)
            warnings.Add($"Warnung: {turned.Count} Prefabs, deren Ursprungsknoten nicht in ihre Richtung schaut (das Spiel legte sie falsch): {string.Join(", ", turned.Select(p => $"{p.Model} ({p.Nodes[0].Position.X:0}, {p.Nodes[0].Position.Z:0})"))}");
        if (PrefabFootprint.PitchFixed > 0) warnings.Add($"Info: Neigung von {PrefabFootprint.PitchFixed} Prefab-Knoten an die Prefab-Lage angepasst");
        if (prefabs is not null)
            warnings.Insert(0, $"Info: Kreuzungen mit Prefabs: {junctionPlans.Count} geplant, {junctionsSet} gesetzt, {Junctions.BridgeShifted} von Brücken weggerückt, {Interchanges.OsmAux} Zusatzspuren mit OSM-Länge, {Overlaps.Transitions} gesperrte Zufahrten schräg an den Autobahnrand geführt, {junctionPlans.Count(q => q.Placed is not null && q.Grade != 0)} Übergänge nach dem Gefälle geneigt, {Junctions.SidewalkCornersSet} Gehweg-Ecken, {Junctions.RoadSidewalkCorners} Ecken mit dem Gehweg der Straße, {FieldTransPlaced} Feldweg-Übergänge (Schotter → Landstraße){(TransBends.Count > 0 ? $", Bogen danach {string.Join("/", TransBends.Select(b => b.ToString("0")))} m" : "")}");
        if (prefabs is not null)
            warnings.Insert(0, $"Info: Anschlussstellen mit Prefabs: {interchangePlans.Count} geplant, {prefabCount / 2} gesetzt");

        OsmBuildings.Result? buildingResult = null;
        Forests.Result? forestResult = null;
        // Füllgelände zuletzt: dann sind alle Prefabs gesetzt und ihre Fahrspuren bekannt
        if (input.TerrainGrid is { Nx: > 1, Nz: > 1 } tg2 && Environment.GetEnvironmentVariable("OSM2ETS_NOFILL") is null)
        {
            // Fahrbahnmitte der gesetzten Stücke einer Straße, alle 2 m
            List<Vector3>? Written(RoadEntry e)
            {
                if (!firstItem.TryGetValue(e, out var it) || !lastItem.TryGetValue(e, out var end)) return null;
                var l = new List<Vector3>();
                for (var rd = it; rd is not null; rd = ReferenceEquals(rd, end) ? null : rd.ForwardNode.ForwardItem as Road)
                {
                    int n = Math.Max(2, (int)(Vector3.Distance(rd.Node.Position, rd.ForwardNode.Position) / 2f));
                    for (int k = 0; k <= n; k++) l.Add(AreaCheck.Hermite(rd, k / (float)n).P);
                }
                return l;
            }
            // Unterführungen: unter Brücken über Straßen Gelände auf Höhe der unteren Straße,
            // Böschungen von den Brückenenden (wie in der SCS-Karte) – als Obergrenze des Rasters
            var underpasses = Underpasses.Enabled ? Underpasses.Build(valid, styles, PrefabFootprint.All3(map), bridgeShots, mapping.Resolve, Written) : null;
            Func<float, float, float, float>? post = underpasses is { Count: > 0 } ? underpasses.Cap : null;
            // Böschung neben Prefabs als Untergrenze jeder Rasterabfrage – auch für das Straßengelände
            // anderer Straßen. Bisher nur für das Füllgelände; das breite Straßengelände einer Straße
            // daneben folgte dem tiefen Raster. An der Zusammenführung vor der A-70-Brücke über die
            // Gemeindeverbindung lag das Gelände neben dem Prefab so 3–4 m tiefer (Mulde mit Wänden).
            // Unter Brücken gilt weiter die Obergrenze der Unterführung (danach angewandt).
            if (PrefabBanks && TerrainFill.WideRoadTerrain)
            {
                var banks = RoadCap.PrefabsOnly(PrefabFootprint.All3(map));
                var cap = post;
                post = (x, z, h) =>
                {
                    float f = banks.Floor(x, z);
                    if (f > h) h = f;
                    return cap is null ? h : cap(x, z, h);
                };
            }
            tg2.Post = post;
            // Wasser: Spiegel aus den Rasterhöhen (samt Prefab-Böschungen) und Straßen am Ufer, dann die Becken als
            // erste Nachbearbeitung – Prefab-Böschungen und Unterführungen gelten danach weiter
            if (water is not null)
            {
                water.ComputeLevels((x, z) => tg2.HeightAt(x, z), valid, styles);
                var before = post;
                post = (x, z, h) =>
                {
                    h = water.Post(x, z, h);
                    return before is null ? h : before(x, z, h);
                };
                tg2.Post = post;
                TerrainFill.ExtraZoneRects = water.ZoneRects();
                Forests.WaterDistance = water.Distance;
            }
            // Wasserläufe: Spiegel entlang der Linien, Rinnen als weitere Nachbearbeitung (nach den Becken)
            if (waterways is not null)
            {
                waterways.ComputeLevels((x, z) => tg2.HeightAt(x, z));
                waterways.HideUnseen(valid, styles, (x, z) => tg2.HeightAt(x, z), Waterways.Index.Occluders(input.Forests, input.Buildings));
                var before = post;
                post = (x, z, h) =>
                {
                    h = waterways.Post(x, z, h);
                    return before is null ? h : before(x, z, h);
                };
                tg2.Post = post;
                TerrainFill.ExtraZoneRects = [.. TerrainFill.ExtraZoneRects ?? [], .. waterways.ZoneRects()];
                var wd = Forests.WaterDistance;
                Forests.WaterDistance = wd is null ? waterways.Distance : p => MathF.Max(wd(p), waterways.Distance(p));
            }
            // Gebäude vor dem Gelände: am Hang wird das Raster unter ihnen eingeebnet
            Time("vor Gebäuden");
            if (OsmBuildings.Enabled && buildings is not null && input.Buildings.Count > 0)
            {
                buildingResult = OsmBuildings.Apply(map, input, valid, styles, buildings, OsmBuildings.PrefabRoom(map), (x, z) => tg2.HeightAt(x, z), firstItem);
                if (Junctions.MayReplan && OsmBuildings.YieldsFor(junctionPlans, valid).Except(Junctions.Yielding).ToHashSet() is { Count: > 0 } yieldTo) throw new Junctions.Replan(yieldTo);
                if (buildingResult.Pads.Count > 0) tg2.Post = OsmBuildings.PadPost(buildingResult.Pads, post);
            }
            Time("Gebäude");
            if (Pitches.Docks(map, input, valid, styles, (x, z) => tg2.HeightAt(x, z)) is { } dk && dk.Docks + dk.Blocked.Count > 0)
                warnings.Add($"Info: Laderampen (amenity=loading_dock): {dk.Docks} mit abgestelltem Auflieger{(dk.Blocked.Count > 0 ? "; ohne: " + string.Join("; ", dk.Blocked) : "")}");
            if (FuelRoofs.MarketMasts(map, input, valid, styles, mapping.FuelBrands, (x, z) => tg2.HeightAt(x, z)) is > 0 and var masts) warnings.Add($"Info: {masts} Supermärkte mit Mast ihrer Marke");
            if (OsmBuildings.PaveCourts(input) is > 0 and var courts) warnings.Add($"Info: {courts} asphaltierte Flächen um Supermärkte");
            if (TurnRules.BareOnYard([.. input.Landcover.Where(c => c.Kind == "carpark_asphalt").Select(c => c.Outer.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray())], firstItem, lastItem, mapping.Resolve) is > 0 and var bare)
                warnings.Add($"Info: {bare} Einbahnstraßen vor einer Einmündung ohne Randlinien bis zum Rand des Hofs, auf dem sie beginnen");
            if (RestParking.Pave(input) is > 0 and var restPaved) warnings.Add($"Info: Rastplätze: {restPaved} gepflasterte Flächen um WC-Häuser");
            // Firmenhöfe: eben, Zufahrt als Rampe – als letzte Nachbearbeitung, damit keine Böschung o. Ä. die Ebene
            // wieder verändert; feinere Füllreihen dort. Straßengelände endet vor Hof und Zufahrt und läuft in
            // ihrer Nähe ganz ins Raster (sonst hingen seine großen Quads in den Hof hinein, bis 2 m)
            tg2.Post = Platforms.Post(tg2.Post);
            if (Yards.Any)
            {
                tg2.Post = Yards.Post(tg2.Post);
                TerrainFill.ExtraZoneRects = [.. TerrainFill.ExtraZoneRects ?? [], .. Yards.ZoneRects()];
                TerrainFill.FlatNear = Yards.FlatDistance;
                TerrainFill.FlatAreaNear = Yards.AreaDistance;
            }
            if (RestParking.Furnish(map, input, (x, z) => tg2.HeightAt(x, z)) is > 0 and var restItems) warnings.Add($"Info: Rastplätze: {restItems} Tische und Bänke");
            if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null && underpasses is not null)
                Console.Error.WriteLine("UNDERPASS " + string.Join(" ", underpasses.Ids));
            if (TerrainFill.WideRoadTerrain)
            {
                int shaped = 0, bad = 0, folded = 0;
                // Zwickel an Gabelungen: nahe anderer Straßen/Prefabs kürzerer Übergang ins Raster
                RoadCap.PrefabLanes = PrefabFootprint.All3(map);
                RoadCap.PrefabCentres = PrefabFootprint.Centres3Bounded(map);
                RoadCap.RoadTerrainLowered = 0; TerrainFill.GapRamped = 0; TerrainFill.ColumnsClamped = 0; TerrainFill.SlopeLimited = 0; TerrainFill.FoldLimited = 0;
                TerrainFill.PrefabRamped = 0; TerrainFill.FlatRamped = 0; Yards.RaysClamped = 0;
                var others = Environment.GetEnvironmentVariable("OSM2ETS_NO_ROADTERRAIN_CAP") is null
                    ? RoadCap.Build(valid, styles, null) : null;
                // nächste Prefab-Spur für die Rampe ans Prefab – nicht im Bereich einer Unterführung
                // (dort liegt das Prefab womöglich über der Straße)
                var kits = others is null || PrefabFootprint.KitShoulder <= 0 ? null : RoadCap.PrefabsOnly(PrefabFootprint.Kits3(map));
                Func<float, float, (float, float)>? kitNear = kits is null ? null : (x, z) => kits.NearestPrefab(x, z, TerrainFill.GoreDist);
                Func<float, float, (float, float)>? prefabNear = others is null ? null : (x, z) =>
                    underpasses is { Count: > 0 } && underpasses.Inside(x, z) ? (TerrainFill.GoreDist, float.NaN)
                                                                              : others.NearestPrefab(x, z, TerrainFill.GoreDist);
                foreach (var entry in valid)
                {
                    if (!firstItem.TryGetValue(entry, out var it)) continue;
                    var forced = Environment.GetEnvironmentVariable("OSM2ETS_ROADFRAME");
                    TerrainFill.Mode = forced is { Length: > 0 } ? (forced == "mixed" ? entry.Id[0] : forced[0]) : 'D';
                    TerrainFill.RoadEdgeInData = TerrainFill.Mode is 'B' or 'D';
                    int seg = 0;
                    for (var rd = it; rd is not null; rd = rd.ForwardNode.ForwardItem as Road, seg++)
                    {
                        rd.Recalculate();
                        // Geländebeginn je Seite = Rand des Straßenmodells. Die Einbahn-Vorlagen sind
                        // asymmetrisch (ger13: −4,5…+8,0 m, ger2: −5,5…+2,5 m um die Straßenlinie);
                        // mit der halben Breite (symmetrisch) lag die erste Geländereihe rechts bzw.
                        // links INNERHALB des Modells – das Spiel setzt Reihe 0 an den Modellrand,
                        // die Quads dazwischen klappten um (schwarzer Streifen entlang der Fahrbahn).
                        var st = styles[entry][Math.Min(seg, styles[entry].Length - 1)];
                        if (RtProbe is { } rp && Vector2.Distance(new Vector2(rd.Node.Position.X, rd.Node.Position.Z), rp) < 40)
                        {
                            var rr = entry.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To);
                            Console.Error.WriteLine($"RT {entry.Id}[{seg}] {rd.Uid:X} {rd.RoadType} L {rd.Left.Terrain.Size} R {rd.Right.Terrain.Size} style L {st.TerrainLeft} R {st.TerrainRight} bridge {rr?.Bridge} tunnel {rr?.Tunnel} hw {rr?.Highway} pts {entry.Points.Count}");
                            if (seg == 0 || Environment.GetEnvironmentVariable("OSM2ETS_RTPROBE_ALL") is not null)
                                Console.Error.WriteLine("   pts " + string.Join(" ", entry.Points.Select(p => $"({p[0]:0.0},{p[2]:0.0})")) + " runs " + string.Join(" ", entry.Runs.Select(x => $"{x.From}-{x.To}{(x.Bridge ? "B" : "")}")));
                        }
                        var (edL, edR) = TerrainClearance.Ground(st); var (walkL, walkR) = TerrainClearance.Walk(st);
                        float eL = TerrainFill.RoadEdgeInData ? edL : 0;
                        float eR = TerrainFill.RoadEdgeInData ? edR : 0;
                        var pa = rd.Node.Position; var pb = rd.ForwardNode.Position;
                        Vector2 Tan(Quaternion q)
                        {
                            var v = Vector3.Transform(-Vector3.UnitZ, q); var t = new Vector2(v.X, v.Z);
                            var ch = new Vector2(pb.X - pa.X, pb.Z - pa.Z);
                            if (t.LengthSquared() < 1e-6f) t = ch;
                            t = Vector2.Normalize(t);
                            return Vector2.Dot(t, ch) < 0 ? -t : t;
                        }
                        Vector3 Dir3(Quaternion q)
                        {
                            var v = Vector3.Transform(-Vector3.UnitZ, q);
                            return Vector3.Dot(v, pb - pa) < 0 ? -v : v;
                        }
                        Vector2? ta = null, tb = null;
                        Vector3? da = null, db = null;
                        if (TerrainFill.Mode is 'C' or 'D') { ta = Tan(rd.Node.Rotation); tb = Tan(rd.ForwardNode.Rotation); da = Dir3(rd.Node.Rotation); db = Dir3(rd.ForwardNode.Rotation); }
                        float rollA = TerrainFill.Roll(rd.Node.Rotation, pb - pa), rollB = TerrainFill.Roll(rd.ForwardNode.Rotation, pb - pa);
                        for (int tries = 0; tries < 4; tries++)
                        {
                            Func<float, float, float, (float, float, bool, Vector2)>? cap = others is null ? null : (x, z, y) => others.NearestOther(x, z, entry, TerrainFill.GoreDist, y);
                            var sa2 = new Vector2(pa.X, pa.Z); var sb2 = new Vector2(pb.X, pb.Z);
                            Func<Vector2, Vector2, float, float>? ray0 = others is null || !TerrainFill.ClampColumns || !Overlaps.ExactRoads ? null
                                : (o, dir, maxD) => others.RayFree(o, dir, maxD, entry, sa2, sb2);
                            Func<Vector2, Vector2, float, float>? ray = !Yards.Any ? ray0
                                : (o, dir, maxD) => MathF.Min(ray0?.Invoke(o, dir, maxD) ?? maxD, Yards.RayFree(o, dir, maxD, entry));
                            if (TerrainFill.ShapeRoadSide(rd.Left.Terrain, tg2, pa, pb, rd.Left.Terrain.Size, -1, eL, ta, tb, cap, da, db, ray, prefabNear, rollA, rollB, kitNear, walkL ? TerrainClearance.WalkHeight : 0) < 0) bad++;
                            if (TerrainFill.ShapeRoadSide(rd.Right.Terrain, tg2, pa, pb, rd.Right.Terrain.Size, +1, eR, ta, tb, cap, da, db, ray, prefabNear, rollA, rollB, kitNear, walkR ? TerrainClearance.WalkHeight : 0) < 0) bad++;
                            // gefaltete Quads (Innenseite enger Kurven/Knoten) → Seite schmaler machen
                            float nl = TerrainFill.FoldFreeSize(rd, rd.Left.Terrain, -1, eL, ta, tb, da, db);
                            float nr = TerrainFill.FoldFreeSize(rd, rd.Right.Terrain, +1, eR, ta, tb, da, db);
                            if (nl >= rd.Left.Terrain.Size && nr >= rd.Right.Terrain.Size) break;
                            rd.Left.Terrain.Size = nl; rd.Right.Terrain.Size = nr; folded++;
                            rd.Recalculate();
                        }
                        shaped++;
                        if (rd == lastItem[entry]) break;
                    }
                }
                warnings.Insert(0, $"Info: Straßengelände an Höhenraster angepasst: {shaped} Stücke, Raster unpassend: {bad}, wegen Faltung verschmälert: {folded}, im Zwickel schneller ins Raster: {RoadCap.RoadTerrainLowered} Punkte, als Rampe zur Nachbarfahrbahn: {TerrainFill.GapRamped} Punkte, als Rampe ans Prefab: {TerrainFill.PrefabRamped} Punkte, Spalten vor fremder Fahrbahn gekürzt: {TerrainFill.ColumnsClamped}, Spaltenpaare vor dem Umklappen begrenzt: {TerrainFill.FoldLimited}, Neigung begrenzt: {TerrainFill.SlopeLimited} Punkte");
                var settled = TerrainSettle.Apply(valid, firstItem, lastItem, styles);
                if (settled.Points > 0)
                    warnings.Insert(0, $"Info: Straßengelände über fremden Fahrbahnen gesenkt: {settled.Points} Punkte an {settled.Quads} Quads (bis {settled.Max:0.00} m darüber), {settled.Left} Dreiecke am eigenen Fahrbahnrand bleiben");
                if (settled.Seams > 0) warnings.Insert(0, $"Info: Straßengelände an {settled.Seams} gemeinsamen Punkten zweier Straßenstücke auf eine Höhe gelegt (Stufen bis {settled.Step:0.0} m)");
                if (underpasses is { Count: > 0 })
                {
                    int paved = underpasses.Pave(valid, firstItem, lastItem);
                    warnings.Insert(0, $"Info: Unterführungen: {underpasses.Count} Brücken über Straßen – Gelände darunter auf Höhe der unteren Straße, Böschungen von den Brückenenden, {paved} Böschungsquads mit Steinmaterial");
                }
            }
            Time("Straßengelände");
            var lanes = PrefabFootprint.All(map);
            RoadCap.PrefabLanes = PrefabFootprint.All3(map);
            var cover = TerrainFill.WideRoadTerrain && CoverCap.Enabled ? CoverCap.Build(valid, firstItem, lastItem, styles) : null;
            cover?.AddPrefabLanes(PrefabFootprint.Centres3(map));
            TerrainFill.FinePrefabLanes = PrefabFootprint.KitLanes(map);
            TerrainFill.Pocket = (x, z) => PrefabFootprint.Pocket(map, x, z);
            Viewshed.Result? vs = null;
            if (Viewshed.Enabled)
            {
                vs = Viewshed.Build(tg2, (x, z) => tg2.HeightAt(x, z), valid, styles);
                TerrainFill.Hidden = vs.Hidden;
                vsPrune = vs;
            }
            Time("Sichtfeld");
            var tf = TerrainFill.Build(map, tg2, valid, styles, obstacles, lanes, cover);
            Time("Füllgelände");
            TerrainFill.Hidden = null;
            if (TerrainEdges.Close(map, valid, firstItem, lastItem, styles) is { Points: > 0 } edges)
                warnings.Insert(0, $"Info: Rand des Straßengeländes an {edges.Points} Punkten auf den Boden daneben gesenkt (bis {edges.Max:0.0} m)");
            if (Yards.Any)
            {
                warnings.Add($"Info: Firmenhöfe: Straßengelände bis an Hof/Zufahrt ganz ins Raster: {TerrainFill.FlatRamped} Punkte, davor gekürzt: {Yards.RaysClamped} Spalten");
                foreach (var line in Yards.CheckWritten(map)) warnings.Add(line);
            }
            TerrainFill.FlatNear = null; TerrainFill.FlatAreaNear = null;
            if (vs is not null)
                warnings.Add($"Info: Gelände von keiner befahrbaren Straße sichtbar (hinter Bergen oder weiter als {Viewshed.Range - Viewshed.Margin:0} m): {vs.HiddenShare * 100:0.0} % der Fläche ohne Füllgelände");
            TerrainFill.ExtraZoneRects = null;
            if (waterways is not null)
            {
                var ww = waterways.Emit(map, tg2);
                var (wbed, wgrass) = waterways.PaintBeds(map);
                warnings.Insert(0, $"Info: Wasserläufe: {ww.Lines} von {input.Waterways.Count} gezeichnet, {ww.Km:0.0} km in {ww.Parts} Abschnitten, " +
                                   $"{ww.Items} Wasser-Items (" +
                                   string.Join(", ", ww.KmByKind.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value:0.0} km")) +
                                   $"); ausgeblendet: {ww.CutKm:0.0} km zu tief unter dem Gelände, {ww.RoadKm:0.0} km unter Straßen/Prefabs, {ww.UnseenKm:0.0} km von keiner befahrbaren Straße sichtbar; " +
                                   $"Grund: {wbed} Quads, ohne Detailvegetation: {wgrass} Quads");
            }
            if (water is not null)
            {
                var wr = water.Emit(map, tg2);
                var (bedQuads, noGrass) = water.PaintBeds(map);
                warnings.Insert(0, $"Info: Wasserflächen: {wr.Bodies} von {input.Water.Count} gesetzt ({wr.Strips} Wasserstreifen, {wr.AreaM2 / 1e4:0.0} ha, " +
                                   $"{wr.NarrowBodies} mit 1-m-Streifen neben anderem Wasser; {wr.Skipped} ohne Geländeraster): " +
                                   string.Join(", ", wr.ByKind.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) +
                                   $"; Grund: {bedQuads} Quads, ohne Detailvegetation: {noGrass} Quads");
            }
            // Waldwände und Baumreihen zuletzt auf das fertige Gelände (Höhen samt eingeebneter Gebäudeflächen)
            Time("Wasser");
            if (Forests.Enabled && (input.Forests.Count > 0 || input.TreeRows.Count > 0 || input.Trees.Count > 0 || input.Landcover.Any(e => e.Kind == "orchard")))
                forestResult = Forests.Apply(map, input, valid, styles, PrefabFootprint.All(map), (x, z) => tg2.HeightAt(x, z));
            if (cover is not null)
                warnings.Insert(0, $"Info: Füllgelände unter Fahrbahn/Straßengelände begrenzt: {CoverCap.CoverLowered} Punkte, am Rand per Böschung ({CoverCap.Slope:0.0}) gesenkt: {CoverCap.ConeLowered}, angehoben: {CoverCap.ConeRaised} Punkte, Durchstoßungen nachträglich abgesenkt: {CoverCap.SettledQuads} Quads ({CoverCap.Settled} Höhenpunkte, höchstens {CoverCap.SettledMax:0.00} m; geprüft auch gegen {cover.PrefabSquares} Prefab-Spurpunkte)");
            warnings.Insert(0, $"Info: flächiges Gelände: {tf.Items} Terrain-Stücke in {tf.Rows} Reihen, {tf.AreaKm2:0.0} km², Raster unpassend: {TerrainFill.Mismatch}, Raster eine Zeile mehr: {TerrainFill.RowShort}, freie Fläche ohne Gelände: {TerrainFill.Uncovered:P1}, Stücke mit 4-m-Raster an Prefabs: {TerrainFill.FinePieces}, davon in feinen Reihen um Anschluss-Prefabs: {TerrainFill.ZonePieces}, kurze Stücke mit feinerem Raster: {TerrainFill.ShortPieces}, Prefab-Spurpunkte: {lanes.Count} (nicht zuordenbar: {PrefabFootprint.Unfitted}), an Fahrbahnen abgesenkt: {RoadCap.Lowered}, angehoben: {RoadCap.Raised} Punkte");
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_ONLYBOX") is { } ob)
        {
            var q = ob.Split(',').Select(float.Parse).ToArray(); // x0,z0,x1,z1
            bool In(Vector3 v) => v.X >= q[0] && v.X <= q[2] && v.Z >= q[1] && v.Z <= q[3];
            foreach (var it in map.MapItems.Values.ToList())
            {
                bool keep = it is Terrain t ? In(t.Node.Position) || In(t.ForwardNode.Position)
                          : it is Road r ? In(r.Node.Position) || In(r.ForwardNode.Position) : false;
                if (!keep) map.Delete(it);
            }
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_TPROBE") is { } tp)
        {
            var q = tp.Split(',').Select(float.Parse).ToArray();
            foreach (var t in map.MapItems.Values.OfType<Terrain>())
            {
                var a = t.Node.Position; var b = t.ForwardNode.Position;
                if (MathF.Max(a.X, b.X) < q[0] - 40 || MathF.Min(a.X, b.X) > q[0] + 40 || MathF.Abs(a.Z - q[1]) > 40) continue;
                Console.Error.WriteLine($"T {a.X:0.0}..{b.X:0.0} z {a.Z:0.0} y {a.Y:0.0}/{b.Y:0.0} L {t.Left.Terrain.Size:0.0} R {t.Right.Terrain.Size:0.0} offs {t.Left.Terrain.QuadData.Offsets.Count}/{t.Right.Terrain.QuadData.Offsets.Count} cols {t.Left.Terrain.QuadData.Cols} rows {t.Left.Terrain.QuadData.Rows}/{t.Right.Terrain.QuadData.Rows}");
            }
        }
        Time("Wald");
        // Stufen im Gelände schließen, sobald alles Gelände steht (Abstände und Höhen ändern sich danach nicht mehr)
        TerrainSkirts.Result? CloseSteps() => TerrainSkirts.Enabled && input.TerrainGrid is { Nx: > 1, Nz: > 1 }
            ? TerrainSkirts.Apply(map, speedInfo.ToDictionary(kv => kv.Key, kv => kv.Value.Style), TerrainFill.Material()) : null;
        if (CloseSteps() is { Items: > 0 } sk)
            warnings.Add($"Info: Stufen im Gelände geschlossen: {sk.Items} Böschungen auf {sk.Metres:0} m Kante, höchste {sk.Highest:0.0} m");
        if (TerrainSkirts.Linings is { Items: > 0 } li)
            warnings.Add($"Info: niedrige Stufen im Gelände: {li.Items} waagrechte Unterlagen auf {li.Metres:0} m Kante, damit kein Spalt durchscheint");
        Time("Stufen");
        if (vsPrune is not null)
        {
            var pr = Viewshed.Prune(map, vsPrune);
            if (pr.Count > 0) warnings.Add("Info: von keiner Straße sichtbar, gelöscht: " + string.Join(", ", pr.Select(kv => $"{kv.Value} {kv.Key}")));
        }
        if (Reachability.Apply(map, valid.Where(e => e.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") && firstItem.ContainsKey(e)).Select(e => (IMapItem)firstItem[e]).Concat(Overlaps.Through.Where(firstItem.ContainsKey).Select(e => (IMapItem)firstItem[e])), RampItemLinks(firstItem, lastItem)) is int unreach and > 0)
            warnings.Add($"Info: {unreach} nicht erreichbare Straßenstücke/Prefabs (auch geheime) nicht auf der Karte");
        {
            foreach (var pf in FuelRoofs.Items) pf.ShowInUiMap = true;     // ohne Straßenanschluss, aber mit Tanksymbol wie bei SCS
            int sl = SecretLinks.Apply(map, RampItemLinks(firstItem, lastItem));
            if (sl > 0) warnings.Add($"Info: {sl} Sichtstraßen-Stücke als Anschluss von Geheimwegen ans Kartennetz ebenfalls Geheimstraße");
        }
        // Das Spiel lehnt „GPS meiden“ an Geheimstraßen ab („Secret road item with 'GPS avoid' flag set!
        // Please remove 'GPS avoid' from road item“); das Navi nutzt Geheimstraßen ohnehin nicht.
        // Erst hier: die Erreichbarkeit nimmt unerreichbaren Wegen das Geheim-Flag wieder
        int secretGps = 0;
        foreach (var rd in map.MapItems.Values.OfType<Road>())
            if (rd.Secret && rd.GpsAvoid) { rd.GpsAvoid = false; secretGps++; }
        if (secretGps > 0) warnings.Add($"Info: {secretGps} Geheimstraßen-Stücke ohne „GPS meiden“");
        Time("Erreichbarkeit");
        var (sigSet, sigMissing) = TrafficSignals.Apply(map, input.Areas.Where(a => a.Kind is "traffic_signals" or TrafficSignals.Pedestrian).ToList());
        var (partSet, partZebra, partPmg) = PrefabParts.Apply(map, input.Areas.Where(a => a.Kind == "zebra_crossing").ToList(), prefabs,
            junctionPlans.Where(x => x.TrackOnly && !RestAreas.IsTee(x.Def) && x.Placed is not null).Select(x => x.Placed!).ToHashSet(), input.Areas.Where(a => a.Kind == "marked_crossing").ToList());
        warnings.Add($"Info: Zusatzteile (Vorfahrt, Mittellinien, Parken, Haltlinien) an {partSet} Prefabs ({partPmg} mit Teileliste aus der .pmg), {partZebra} mit Zebrastreifen, {PrefabParts.Bare} Feldwegkreuzungen ohne Zusatzteile");
        if (sigSet > 0) warnings.Add($"Info: {sigSet} Kreuzungen mit Ampel");
        foreach (var m in sigMissing) warnings.Add($"Ampel in OSM, aber Prefab ohne Ampelplätze: {m}");
        // vor den Sperrbaken: Netze mit einem Lkw-Parkplatz sind keine Sackgassen
        {
            int np = ParkingTriggers.Apply(map, input.Areas, valid,
                input.TerrainGrid is { Nx: > 1, Nz: > 1 } tgp ? (x, z) => tgp.HeightAt((float)x, (float)z) : null, input.Landcover);
            if (np > 0) warnings.Add($"Info: {np} Lkw-Parkplätze (Auslöser hud_parking): {string.Join(", ", ParkingTriggers.Placed)}");
            if (ParkingTriggers.Skipped.Count > 0) warnings.Add($"Info: Parkplätze groß genug, aber ohne Straße der Karte (Zufahrt länger als industry.parking_max_m): {string.Join(", ", ParkingTriggers.Skipped)}");
        }
        // Autobahnen, die aus der Karte hinausführen; auch diese Sperren stehen in der Begleitdatei
        var mapEnds = MapEnds.Apply(map, valid, styles, firstItem, lastItem, input.Signs.MotorwayExits, warnings);
        DeadEndsPlaced = DeadEnds.Apply(map, valid, styles, firstItem, lastItem);
        if (DeadEndsPlaced.Count > 0) warnings.Add($"Info: {DeadEndsPlaced.Count} Sperrbaken an Straßenenden, die ins Nichts führen (davon {DeadEnds.Networks} vor Sackgassen-Netzen, {DeadEnds.AtEdge.Count} längs am Rand einer Straße{(DeadEnds.AtEdge.Count > 0 ? ": " + string.Join(", ", DeadEnds.AtEdge) : "")})");
        DeadEndsPlaced.AddRange(mapEnds);
        Time("Sperrbaken");
        var towns = new List<Cities.City>();
        var passed = new List<Cities.City>();
        // alles Gelände steht: Schilder auf den Boden stellen
        var signGround = new Ground(map);
        if (mapping.SpeedLimits is { } sls)
        {
            int nt = AccessSigns.Apply(map, valid, styles, sls, signGround);
            if (nt > 0) warnings.Add($"Info: {nt} Schilder „Durchfahrt verboten“ an Einfahrten in gesperrte Wege (access=no/private)");
            var sl = SpeedLimits.Apply(map, speedInfo, sls, input.CityLimits, signGround);
            foreach (var (nm, kind, pop, at) in sl.Urban.Towns) towns.Add(new(nm, kind ?? "village", pop, at, "ortstafel"));
            passed = sl.Passed;
            warnings.Add($"Info: Tempolimits: {sl.Signs} Schilder ({sl.Changes} Wechsel, {sl.Repeats} nach Prefab/Straßenanfang, {sl.End} Ende, {sl.Left} zusätzlich links)" +
                         (sl.ByValue.Count > 0 ? ": " + string.Join(", ", sl.ByValue.Select(kv => $"{(kv.Key == 0 ? "Ende" : kv.Key.ToString())} {kv.Value}")) : "") +
                         $"; ohne Schildmodell: {sl.NoModel}" + (sl.MissingValues.Count > 0 ? $" ({string.Join(", ", sl.MissingValues)} km/h)" : "") +
                         $", kein Platz/Brücke: {sl.NoSpace}, Strecke zu kurz: {sl.Short}");
            if (input.CityLimits.Count > 0)
                warnings.Add($"Info: Ortstafeln: {sl.CityStart} Anfang, {sl.CityEnd} Ende von {input.CityLimits.Count} OSM-Punkten " +
                             $"({sl.CityFar} ohne Straße der Karte in {sls.CitySnap:0} m, {sl.CityUnclear} Richtung unklar" + (sl.UnclearOsm.Count > 0 ? " – OSM-Knoten " + string.Join(", ", sl.UnclearOsm.Take(12)) : "") + $", {sl.CityByResidential} Richtung nach landuse=residential, {sl.CityByBuiltUp} nach dem kürzeren Weg aus der bebauten Fläche, {sl.CityInPrefab} im Kreuzungs-Prefab, {sl.CityNamedNear} Namen vom nächsten Ort, {sl.CityNoName} ohne Namen, {sl.CityByPlace} nach dem Ortsmittelpunkt); " +
                             $"{sl.Replaced} Tempolimit-Schilder direkt dahinter ersetzt; innerorts: {sl.Urban.Seeds} Ortsanfänge, {sl.Urban.Items} Straßen-Items ({sl.Urban.Km:0.0} km) " +
                             $"und {sl.Urban.Prefabs} Prefabs in {sl.Urban.Areas} Verkehrsflächen" +
                             (sl.Urban.ByRule.Count > 0 ? " (" + string.Join(", ", sl.Urban.ByRule.Select(kv => $"{kv.Key} {kv.Value}")) + ")" : "") +
                             $", {sl.Urban.Capped}× Ausbreitung nach {UrbanAreas.MaxFlood / 1000:0} km gestoppt, {sl.UrbanSkipped} 50er-Schilder innerorts entbehrlich");
        }
        if (mapping.TurnArrows is { } arrowSpec && TurnArrows.Apply(map, speedInfo, input.TurnArrows, arrowSpec) is { Arms: > 0 } arr)
            warnings.Add($"Info: {arr.Arrows} Richtungspfeile vor {arr.Arms} Kreuzungsarmen (turn:lanes)" + (arr.OtherLanes > 0 ? $"; {arr.OtherLanes} Arme ohne, weil die Straße der Karte dort andere Fahrstreifen hat" : ""));
        if (mapping.StreetItems is { Count: > 0 } itemSpecs && StreetItems.Enabled && input.StreetItems.Count > 0)
        {
            var si = StreetItems.Apply(map, input.StreetItems, itemSpecs, valid, styles, junctionLanes, input.Buildings, signGround);
            string N(SortedDictionary<string, int> c) => string.Join(", ", c.Select(kv => $"{kv.Key} {kv.Value}"));
            warnings.Add($"Info: Objekte an der Straße aus OSM: {N(si.Placed)}" + (si.Shelters > 0 ? $", Wartehäuschen {si.Shelters}" : "") + (si.Benches + si.Bins > 0 ? $", Bänke {si.Benches} und Abfalleimer {si.Bins} an Haltestellen" : "") + $"; {si.Moved} vom Fahrbahnrand weggerückt" +
                         (si.Far.Count > 0 ? $"; weiter als {StreetItems.NearRoad:0} m von einer Straße der Karte: {N(si.Far)}" : "") + (si.Blocked.Count > 0 ? $"; ohne Platz: {N(si.Blocked)}" : ""));
        }
        int saltires = mapping.LevelCrossings is { } guardSpec ? CrossingGuards.Saltires(map, input.LevelCrossings, guardSpec, junctionPlans, signGround) : 0;
        if (CrossingGuards.Barriers + CrossingGuards.Open + saltires > 0)
            warnings.Add($"Info: Bahnübergänge nach OSM: {CrossingGuards.Barriers} mit beweglichen Schranken, {CrossingGuards.Open} mit crossing:barrier=no ohne, {saltires} Andreaskreuze an Übergängen ohne Schranke");
        if (mapping.Platforms is { } pfSpec && Platforms.Slabs.Count > 0)
        {
            var b = Platforms.Build(map, pfSpec, signGround, [.. input.StreetItems.Where(x => x.Kind == "street_lamp").Select(x => new Vector2((float)x.Position[0], (float)x.Position[^1]))]);
            warnings.Add($"Info: Bahnsteige gebaut: {b.Curves} Kurven, {b.Shelters} Wartehäuschen, {b.Benches} Bänke, {b.Bins} Abfalleimer, {b.Lamps} Lampen");
        }
        var fenceItems = new List<Curve>();
        if (mapping.Walls is { Count: > 0 } wallSpecs && Walls.Enabled && input.Walls.Count > 0)
        {
            var wl = Walls.Apply(map, input.Walls, wallSpecs, valid, styles, junctionLanes, input.Buildings, signGround, Gates.Enabled && mapping.Gates is not null ? Gates.InFences(input.Gates, input.Walls, valid, styles) : null);
            fenceItems = wl.Items;
            warnings.Add($"Info: Mauern und Zäune aus OSM (barrier=wall|retaining_wall|fence): {wl.Noise} Lärmschutzwände, {wl.Retaining} Stützmauern, {wl.Fences} Zäune, {wl.Plain} andere, zusammen {wl.Length:0} m in {wl.Items.Count} Stücken" + (wl.Moved > 0 ? $"; {wl.Moved:0} m vom Straßenrand weggerückt" : "")
                         + (wl.Open > 0 ? $"; {wl.Open:0} m offen (Straße, Haus oder kein Platz)" : "") + (wl.Far > 0 ? $"; {wl.Far} zu weit von einer Straße der Karte" : "") + (wl.Bridge > 0 ? $"; {wl.Bridge} auf Brücken ausgelassen" : ""));
        }
        if (mapping.Gates is { Count: > 0 } gateSpecs && Gates.Enabled && input.Gates.Count > 0)
        {
            var gt = Gates.Apply(map, input.Gates, gateSpecs, input.Walls, valid, styles, junctionLanes, fenceItems, signGround, OsmBuildings.Boxes.Values.Select(b => b.Area), DeadEnds.Passes);
            warnings.Add($"Info: Tore, Schranken und Drehkreuze aus OSM: {gt.Closed} geschlossen, {gt.Open} offen an befahrbaren Straßen; {gt.LeftOut} auf befahrbaren Straßen ausgelassen, {gt.Elsewhere} an Wegen, die nicht auf der Karte sind, {gt.Blocked} ohne Platz (Kreuzung, Firmenhof)");
        }
        HeightsPlaced = [];
        if (mapping.Signs is { } sgs && Signage.Enabled)
        {
            var sg = Signage.Apply(map, speedInfo, sgs, input, signGround, Headroom.Covered(decks));
            HeightsPlaced = sg.Heights;
            if (sg.MaxHeight > 0) warnings.Add($"Info: {sg.MaxHeight} Schilder „Durchfahrtshöhe“ (Zeichen 265) vor Brücken mit maxheight: {string.Join(", ", sg.Heights.Select(HeightSignModel.Text))}");
            if (sg.HeightMissing.Count > 0) warnings.Add($"Info: kein Platz für die Durchfahrtshöhe (Kreuzung an der Brücke): {string.Join(", ", sg.HeightMissing.Select(p => $"({p.X:0},{p.Z:0})"))}");
            warnings.Add($"Info: Schilder an Kreuzungen und Ausfahrten: {sg.Total} – Vorfahrt achten {sg.GiveWay}, Stopp {sg.Stop} (davon {sg.FromOsm} aus OSM give_way/stop" +
                         (sg.OsmOff > 0 ? $", {sg.OsmOff} OSM-Knoten ohne Kreuzung in der Karte" : "") + (sg.PrefabMajor > 0 ? $"; {sg.PrefabMajor} Arme mit Vorfahrt im Prefab ausgelassen" : "") + $"), Vorfahrtstraße {sg.PriorityRoad}, Vorfahrt {sg.Priority} aus OSM DE:301" + (sg.PriorityOff > 0 ? $" ({sg.PriorityOff} ohne Straße der Karte)" : "") + ", " +
                         $"Einfahrt verboten {sg.NoEntry}, Autobahn {sg.MotorwayStart}, Autobahnende {sg.MotorwayEnd}; {sg.Exits} Gabelungen/Ausfahrten: {sg.Announce} Ankündigungen, {sg.Advance} Vorwegweiser, " +
                         $"{sg.Countdown} Baken, {sg.ExitBoards} Wegweiser, {sg.Gore} „Ausfahrt“, {sg.Forks} Tafelpaare, {sg.Rest} Rastplatz; {sg.Distances} Entfernungstafeln, " +
                         $"{sg.Arrows} Pfeilwegweiser, {sg.Crosses} Wegweiser gegenüber, {sg.CrossAhead} vor der Kreuzung; {sg.NoSpace} ohne Platz");
            foreach (var nt in sg.Notes) warnings.Add("Info: " + nt);
            // Platz für Tafeln im Hang: dabei können Nähte zu Nachbarstreifen aufgehen
            if (sg.Lowered > 0) warnings.Add($"Info: Hang vor Tafeln abgesenkt: {sg.Lowered} Punkte, danach {CloseSteps()?.Items ?? 0} Böschungen ergänzt");
        }
        // Städtenamen der Weltkarte: OSM-Orte, dann Orte nur aus Ortstafeln (Name noch nicht vergeben)
        CitiesPlaced = null;
        if (mapping.Cities is { } cs)
        {
            var cand = input.Places.Where(p => p.Place is not null)
                .OrderBy(p => p.Place switch { "city" => 0, "town" => 1, _ => 2 })
                .Select(p => new Cities.City(p.Name, p.Place!, p.Population, new Vector2((float)p.Position[0], (float)p.Position[1]), "osm"))
                .Concat(towns).ToList();
            // Stadt wird, wo es etwas gibt (Firma, Garage, Tankstelle) oder wohin man fahren kann oder wessen Ortstafel man passiert; eine Autobahn, die nur vorbeiläuft, zählt nicht
            var needs = Junctions.DepotPlans.Where(d => d.Placed is not null).OrderBy(d => d.IsGarage).Select(d => new Cities.Need(Junctions.DepotCenter(d), d.IsGarage ? null : d.Def.Prefab.Unit))
                .Concat(map.MapItems.Values.OfType<Prefab>().Where(p => p.Model == (Token)Junctions.GASR.Prefab.Unit || p.Model == (Token)Junctions.GASB.Prefab.Unit)
                    .Select(p => new Cities.Need(new(p.Nodes[0].Position.X, p.Nodes[0].Position.Z), null))).ToList();
            var cr = Cities.Apply(map, cand, cs, needs, r => !speedInfo.TryGetValue(r, out var si) || si.Run.Highway is not ("motorway" or "motorway_link" or "trunk" or "trunk_link"), passed);
            CitiesPlaced = cr;
            warnings.Add($"Info: Städte auf der Weltkarte: {cr.Placed.Count} ({cr.Placed.Count(t => t.City.Source == "osm")} aus OSM-Orten, {cr.Placed.Count(t => t.City.Source != "osm")} nur aus Ortstafeln" +
                         (cr.Placed.Count > 0 ? ": " + string.Join(", ", cr.Placed.Take(40).Select(t => t.City.Name)) : "") +
                         $"); {passed.Select(p => p.Name).Distinct().Count()} mit Ortstafel an einer befahrbaren Straße, {cr.BySign} nur deshalb; {cr.Far} ohne Firma, Garage, Tankstelle, Ortstafel und befahrbare Straße (außer Autobahnen) bis {cs.NearRoad:0} m (große Orte weiter), {cr.Duplicate} Namen doppelt");
        }
        // Firmen der Depots: Stadt und Firma (braucht die Städte)
        if (Junctions.DepotPlans.Count > 0)
        {
            int nc = Junctions.AssignCompanies(map, CitiesPlaced, warnings);
            int ordered = Junctions.OrderSpawnPoints(map);
            if (ordered > 0) warnings.Add($"Info: Abstellplätze von {ordered} Firmen umsortiert (Auflieger-Plätze zuerst)");
            var deps = Junctions.DepotPlans.Where(d => !d.IsGarage).ToList();
            warnings.Insert(0, $"Info: Firmen: {nc} Depots mit Firma von {input.Companies.Count} angebundenen Firmenflächen ({deps.Count} Depots geplant, {deps.Count(d => d.Placed is not null)} gesetzt)" +
                               (nc > 0 ? ": " + string.Join(", ", deps.Where(d => d.Company is not null).Select(d => $"{d.Company} ({d.City})")) : ""));
            int ng = Junctions.AssignGarages(map, CitiesPlaced, warnings);
            var gars = Junctions.DepotPlans.Where(d => d.IsGarage).ToList();
            warnings.Insert(1, $"Info: Garagen: {ng} mit Stadt ({gars.Count} geplant, {gars.Count(d => d.Placed is not null)} gesetzt)" +
                               (ng > 0 ? ": " + string.Join(", ", gars.Where(d => d.City is not null).Select(d => $"{d.PlaceName} ({d.City})")) : ""));
            foreach (var msg in Junctions.CheckReachable(map)) warnings.Insert(2, msg);
        }
        MapEnds.Hide();
        // Brücken: Stützen, bei schmalen auch der Körper unter der Fahrbahn (auf der fertigen Lage der Straßen)
        {
            var dk = BridgeDecks.Apply(map, speedInfo.ToDictionary(kv => kv.Key, kv => kv.Value.Style),
                PrefabLowerRoads(placed).Concat(JunctionLowerRoads(junctionPlans, prefabs)).Select(e => (e, mapping.Resolve(e.Runs[0]))), signGround);
            if (dk.Narrow > 0) warnings.Add($"Info: {dk.Narrow} schmale Brücken: Körper in {dk.Decks} eigenen Stücken unter der Fahrbahn");
            if (dk.Supported > 0) warnings.Add($"Info: {dk.Pillars} Stützen unter {dk.Supported} Brücken");
        }
        // ohne Geländeraster: Waldwände auf Höhe 0 (Tests)
        if (forestResult is null && Forests.Enabled && input.TerrainGrid is null &&
            (input.Forests.Count > 0 || input.TreeRows.Count > 0 || input.Trees.Count > 0 || input.Landcover.Any(e => e.Kind == "orchard")))
            forestResult = Forests.Apply(map, input, valid, styles, PrefabFootprint.All(map), null);
        if (forestResult is { } fr)
            warnings.Insert(0, $"Info: Wälder: {fr.Forests} Flächen, Waldwände {fr.EdgeKm:0.0} km Waldrand und {fr.RoadKm:0.0} km an Straßen durch Wald " +
                               $"({fr.Rows} Reihen, {fr.Items} Kurven-Items); Baumreihen: {fr.TreeRows} ({fr.TreeRowKm:0.0} km); Einzelbäume: {fr.Trees} von {input.Trees.Count} gesetzt " +
                               $"({fr.TreesShifted} aus dem Weg verschoben, höchstens {Forests.MaxShift:0} m; {fr.TreesBlocked} ohne Platz oder ohne Gelände)" +
                               (fr.TreesByModel is { Count: > 0 } bm ? ": " + string.Join(", ", bm.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) : "") +
                               $"; Obstwiesen: {fr.Orchards} von {input.Landcover.Count(e => e.Kind == "orchard")} mit {fr.OrchardTrees} Apfelbäumen ({fr.OrchardBlocked} ohne Platz; nur bis {input.ForestNearM:0} m neben der Strecke)");
        // Geländematerial zuletzt: alle Straßen-, Füll- und Prefab-Gelände stehen
        if (Landcover.Enabled)
        {
            var lr = Landcover.Apply(map, input);
            warnings.Insert(0, $"Info: Geländematerial: Gras auf {lr.Sides} Geländeseiten und {lr.PrefabSides} Prefab-Geländen; {lr.Quads} Quads nach OSM-Bodenbedeckung " +
                               $"({input.Landcover.Count} Flächen)" + (lr.ByKind.Count > 0 ? ": " + string.Join(", ", lr.ByKind.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) : ""));
            if (lr.Fields.Count > 0)
                warnings.Insert(1, $"Info: Äcker: {lr.Fields.Values.Sum()} Flächen mit Feldmaterial (nah/mittel/fern {lr.FieldDistance[0]}/{lr.FieldDistance[1]}/{lr.FieldDistance[2]}): " +
                                   string.Join(", ", lr.Fields.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) +
                                   $"; {lr.Rotated} Quads mit gedrehtem Material (Reihen an der Längsseite)");
        }
        if (buildingResult is null && OsmBuildings.Enabled && buildings is not null && input.Buildings.Count > 0)
            buildingResult = OsmBuildings.Apply(map, input, valid, styles, buildings, OsmBuildings.PrefabRoom(map),
                input.TerrainGrid is { Nx: > 1, Nz: > 1 } tgb ? (x, z) => tgb.HeightAt(x, z) : null);
        if (buildingResult is { } br)
        {
            if (Junctions.ParkRowsRemoved > 0) warnings.Add($"Info: {Junctions.ParkRowsRemoved} Stellplatz-Reihen einem Gebäude gewichen");
            if (OsmBuildings.Shifted + OsmBuildings.Cut > 0)
                warnings.Add($"Info: Platz für Fahrbahnen: {OsmBuildings.Shifted} Gebäude bis {OsmBuildings.FarShift:0} m weggerückt, {OsmBuildings.Shrunk} bis auf 80 % verkleinert, {OsmBuildings.Cut} an der Seite zur Straße gekürzt");
            warnings.Add($"Info: Gebäude: {br.Placed} von {input.Buildings.Count} gesetzt ({br.Items} Modelle, {br.Tiled} aus mehreren zusammengesetzt, {br.Markets} Supermärkte, {OsmBuildings.DealersPlaced} Autohäuser, {br.Pads.Count} am Hang eingeebnet); " +
                         $"weggelassen: {br.NoModel} ohne passendes Modell, {br.OnRoad} zu nah an Fahrbahn oder Böschung, {br.OnPrefab} an Prefabs, {br.Steep} zu steiles Gelände; " +
                         "Arten: " + string.Join(", ", br.ByKind.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")) +
                         "; Länder: " + string.Join(", ", br.ByCountry.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")));
        }
        else if (input.Buildings.Count > 0 && buildings is null)
            warnings.Add($"Info: {input.Buildings.Count} Gebäude im Zwischenformat, aber kein Gebäudekatalog (--buildings) – keine gesetzt");
        // zuletzt: Land in den Knoten von Straßen und Prefabs, ein Grenzknoten je Netz
        if (LookSplits.Apply(map) is > 0 and var lookSplits) warnings.Add($"Info: {lookSplits} Stellen, an denen Gehweg und Straße ohne Kreuzung aneinander hängen, auf zwei Knoten getrennt (sonst sucht das Spiel den Look im falschen Modell)");
        int countryNets = Country.Apply(map, input.Profile);
        if (countryNets > 0) warnings.Add($"Info: Land {Country.Id} an {countryNets} Netzen gesetzt (Grenzknoten)");
        else warnings.Add("Info: kein Land gesetzt (Profil ohne Länder-ID oder OSM2ETS_COUNTRY_ID=0) – länderabhängige Modelle wie Ampeln fehlen");
        if (AreaCheck.Run(map, input.Areas.Where(a => a.Kind is not ("fuel" or "services" or "rest_area" or "traffic_signals" or TrafficSignals.Pedestrian or "zebra_crossing" or "marked_crossing" or "parking" or "parking_hgv")).ToList()) is { } ac)
            warnings.Add($"Info: Lage zu area:highway: {ac.Points} Spurpunkte an Autobahnflächen, {ac.Outside} mehr als {AreaCheck.Tol:0} m außerhalb" +
                         $" ({100.0 * ac.Outside / Math.Max(ac.Points, 1):0.0} %), höchstens {ac.Max:0.0} m" +
                         (ac.Spots.Count > 0 ? "; Stellen: " + string.Join(", ", ac.Spots.Take(6).Select(sp => $"({sp.At.X:0},{sp.At.Y:0}) {sp.N}× bis {sp.Max:0.0} m")) : ""));
        return (map, new WriteResult(written, skipped, items, styleChanges, startPos, startRoad?.Id, warnings,
                                     connections, reversed, terrainClamped, overlaps, branchesTrimmed));
    }

    /// <summary>
    /// Abschnitte länger als maxLen teilen. Neue Punkte auf einer Catmull-Rom-Kurve durch
    /// die Nachbarpunkte (nähert die Spielkurve), Höhe linear. Runs werden umnummeriert.
    /// </summary>
    /// <summary>
    /// Anschluss-Prefabs als untere Straßen für die Brückenverlängerung: Hauptfahrbahn (Eingang →
    /// Ausgang) und Rampe als dreispurige Autobahn bzw. Rampe. Sonst stand ein Widerlager auf der
    /// Fahrbahn eines Prefabs unter einer Brücke (die Prefabs liegen nicht genau auf der OSM-Linie).
    /// </summary>
    /// <summary>Kreuzungs-Prefabs als tiefere Straßen für die Brückenkörper: ihre Spurlinien (Mitte und
    /// Fahrbahnränder aus der .ppd), sonst stand das Widerlager in der Kreuzungsfläche.</summary>
    private static List<RoadEntry> JunctionLowerRoads(List<Junctions.Plan> plans, Interchanges.PpdSource? src, bool sloped = false)
    {
        var res = new List<RoadEntry>();
        if (src is null) return res;
        static double[] V(Vector3 v) => [v.X, v.Y, v.Z];
        foreach (var jp in plans)
        {
            if (jp.NodePos.Length < 2) continue;
            TruckLib.Models.Ppd.PrefabDescriptor ppd;
            try { ppd = src.Get(jp.Def.Prefab.PpdPath); } catch { continue; }
            foreach (var line in PrefabFootprint.LinesFromNodes(ppd, jp.NodePos, PrefabFootprint.JunctionSide))
                res.Add(new RoadEntry
                {
                    Id = BridgeBodies.JunctionLineId,
                    Points = line.Select(q => V(sloped ? q with { Y = PlaneHeight(jp.NodePos, q) } : q)).ToList(),
                    Runs = [new RunEntry { From = 0, To = line.Count - 1, Highway = "service", Oneway = false, Lanes = 1 }],
                });
        }
        return res;
    }

    /// <summary>Rand der Fahrbahn neben der Mitte einer Spur eines Kreuzungs-Prefabs (m): an breiten Armen (ger1: Spur 2,25 m, Rand 5,25 m neben
    /// der Straßenmitte) und an schmalen (ger4: 1,25 und 2,5 m).</summary>
    public const float LaneEdgeWide = 3f, LaneEdgeNarrow = 1.25f;

    /// <summary>Spurmitten der Kreuzungs-Prefabs mit der Höhe ihrer Fläche, dem Abstand bis zum Fahrbahnrand und den Straßen an der Kreuzung.</summary>
    private static List<JunctionLane> JunctionLanes(List<Junctions.Plan> plans, Interchanges.PpdSource? src) =>
        [.. plans.Where(p => p.NodePos.Length >= 3).SelectMany(p =>
        {
            var arms = p.Arms.Select(a => a.Road).ToHashSet();
            return JunctionLowerRoads([p], src, true).Where((_, i) => i % 3 == 0).Select(l => new JunctionLane(l, Narrow(p, l) ? LaneEdgeNarrow : LaneEdgeWide, arms));
        })];

    /// <summary>Liegt die Spur an beiden Enden so nah an der Mitte ihres Arms wie auf einer schmalen Straße?</summary>
    private static bool Narrow(Junctions.Plan p, RoadEntry lane) => new[] { lane.Points[0], lane.Points[^1] }.All(e =>
    {
        int k = Enumerable.Range(0, p.NodePos.Length).MinBy(i => Vector3.DistanceSquared(p.NodePos[i], ToVector(e)));
        var d = ToVector(e) - p.NodePos[k]; var a = p.Inward[k]; float l = MathF.Sqrt(a.X * a.X + a.Z * a.Z);
        return l > 1e-3f && MathF.Abs(d.X * a.Z - d.Z * a.X) / l < 1.6f;
    });

    /// <summary>Höhe der Ausgleichsebene durch die Prefab-Knoten (zwei Knoten: linear dazwischen).</summary>
    internal static float PlaneHeight(IReadOnlyList<Vector3> nodes, Vector3 q)
    {
        var c = nodes.Aggregate(Vector3.Zero, (a, b) => a + b) / nodes.Count;
        float xx = 0, xz = 0, zz = 0, xy = 0, zy = 0;
        foreach (var n in nodes) { var d = n - c; xx += d.X * d.X; xz += d.X * d.Z; zz += d.Z * d.Z; xy += d.X * d.Y; zy += d.Z * d.Y; }
        float reg = 1e-3f * (xx + zz) + 1e-6f;      // Knoten auf einer Geraden: quer dazu eben
        xx += reg; zz += reg;
        float det = xx * zz - xz * xz;
        return c.Y + (xy * zz - zy * xz) / det * (q.X - c.X) + (zy * xx - xy * xz) / det * (q.Z - c.Z);
    }

    private static List<RoadEntry> PrefabLowerRoads(List<Interchanges.Placed> placed)
    {
        var res = new List<RoadEntry>();
        static double[] V(Vector3 v) => [v.X, v.Y, v.Z];
        foreach (var pl in placed)
        {
            var a = pl.First.Nodes[pl.FirstIn].Position; var b = pl.Last.Nodes[pl.LastOut].Position;
            var ramp = pl.RampPrefab.Nodes[pl.RampNode].Position;
            var c = (a + b) / 2;
            foreach (var (p, q, lanes) in new[] { (a, b, 3), (c, ramp, 1) })
                res.Add(new RoadEntry
                {
                    Id = $"prefab@{pl.Plan.OsmNode}", Points = [V(p), V(q)],
                    Runs = [new RunEntry { From = 0, To = 1, Highway = lanes == 1 ? "motorway_link" : "motorway", Oneway = true, Lanes = lanes }],
                });
        }
        return res;
    }

    /// <summary>Innere Punkte entfernen, die einen Abschnitt kürzer als minLen machen (Läufe angepasst).</summary>
    /// <summary>Innere Punkte auf der Geraden ihrer Nachbarn (Abweichung unter tol, auch in der Höhe) entfernen; Laufgrenzen bleiben.</summary>
    internal static void DropCollinear(RoadEntry r, double tol)
    {
        var keep = new HashSet<int> { 0, r.Points.Count - 1 };
        foreach (var run in r.Runs) { keep.Add(run.From); keep.Add(Math.Min(run.To, r.Points.Count - 1)); }
        for (int i = r.Points.Count - 2; i >= 1; i--)
        {
            if (keep.Contains(i)) continue;
            var a = r.Points[i - 1]; var b = r.Points[i]; var c = r.Points[i + 1];
            double len2 = (c[0] - a[0]) * (c[0] - a[0]) + (c[1] - a[1]) * (c[1] - a[1]) + (c[2] - a[2]) * (c[2] - a[2]);
            if (len2 < 1e-9) continue;
            double t = ((b[0] - a[0]) * (c[0] - a[0]) + (b[1] - a[1]) * (c[1] - a[1]) + (b[2] - a[2]) * (c[2] - a[2])) / len2;
            double dx = a[0] + t * (c[0] - a[0]) - b[0], dy = a[1] + t * (c[1] - a[1]) - b[1], dz = a[2] + t * (c[2] - a[2]) - b[2];
            if (t <= 0 || t >= 1 || dx * dx + dy * dy + dz * dz > tol * tol) continue;
            // neben dem Punkt darf kein Abschnitt länger als das Maximum werden
            if (Math.Sqrt(len2) > MaxSegment * 0.9) continue;
            r.Points.RemoveAt(i);
            foreach (var run in r.Runs) { if (run.From > i) run.From--; if (run.To > i) run.To--; }
            keep = keep.Select(k => k > i ? k - 1 : k).ToHashSet();
        }
    }

    internal static void DropShort(RoadEntry r, float minLen)
    {
        static float D(double[] a, double[] b) => MathF.Sqrt((float)((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2])));
        for (int i = 0; i < r.Points.Count - 1 && r.Points.Count > 2;)
        {
            if (D(r.Points[i], r.Points[i + 1]) >= minLen) { i++; continue; }
            int k = i + 1 < r.Points.Count - 1 ? i + 1 : i;      // inneren Punkt entfernen
            if (k == 0) { i++; continue; }
            // Lauf, der an Punkt k beginnt, beginnt nun einen früher; Indizes dahinter rücken auf
            r.Points.RemoveAt(k);
            foreach (var run in r.Runs)
            {
                if (run.From >= k) run.From--;
                if (run.To >= k) run.To--;
            }
            r.Runs.RemoveAll(x => x.From >= x.To);
        }
    }

    /// <summary>Gerade Zwischenpunkte einfügen (Form bleibt), Läufe angepasst.</summary>
    internal static void SubdivideLinear(RoadEntry r, float maxLen)
    {
        var p = r.Points;
        if (p.Count < 2) return;
        var np = new List<double[]> { p[0] };
        var map = new int[p.Count];
        for (int i = 0; i < p.Count - 1; i++)
        {
            var a = p[i]; var b = p[i + 1];
            double len = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[2] - a[2]) * (b[2] - a[2]));
            int n = (int)Math.Ceiling(len / maxLen);
            for (int k = 1; k < n; k++)
            {
                double t = (double)k / n;
                np.Add([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]);
            }
            np.Add(b);
            map[i + 1] = np.Count - 1;
        }
        if (np.Count == p.Count) return;
        foreach (var run in r.Runs) { run.From = map[run.From]; run.To = map[Math.Min(run.To, map.Length - 1)]; }
        r.Points = np;
    }

    /// <param name="ends">Nur Abschnitte, die höchstens so weit (m) von einem Ende der Straße entfernt sind.</param>
    internal static void Subdivide(RoadEntry r, float maxLen, float ends = float.MaxValue)
    {
        var p = r.Points;
        if (p.Count < 2) return;
        double total = Interchanges.ArcLengthOf(r), from = 0;
        var np = new List<double[]> { p[0] };
        var map = new int[p.Count];
        static Vector2 V(double[] a) => new((float)a[0], (float)a[2]);
        for (int i = 0; i < p.Count - 1; i++)
        {
            var a = p[i]; var b = p[i + 1];
            float len = Vector2.Distance(V(a), V(b));
            // reicht ein langer Abschnitt über das Ende hinaus, wird er ganz geteilt, aber höchstens in Stücke von einem Viertel dieser Weite
            float most = ends == float.MaxValue || from + len <= ends || from >= total - ends ? maxLen : from < ends || from + len > total - ends ? MathF.Max(maxLen, ends / 4) : float.MaxValue;
            from += len;
            int n = (int)MathF.Ceiling(len / most);
            var p0 = i > 0 ? V(p[i - 1]) : 2 * V(a) - V(b);
            var p3 = i + 2 < p.Count ? V(p[i + 2]) : 2 * V(b) - V(a);
            var p1 = V(a); var p2 = V(b);
            // Nachbarabschnitte zählen höchstens mit der eigenen Länge: Ein viel längerer schöbe die Punkte sonst bis vor das andere Ende und zur Seite
            Vector2 Near(Vector2 at, Vector2 q) => Vector2.Distance(at, q) is var d && d > len ? at + (q - at) * (len / d) : q;
            p0 = Near(p1, p0); p3 = Near(p2, p3);
            for (int k = 1; k < n; k++)
            {
                float t = (float)k / n, t2 = t * t, t3 = t2 * t;
                var q = 0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
                np.Add([q.X, a[1] + (b[1] - a[1]) * t, q.Y]);
            }
            np.Add(b);
            map[i + 1] = np.Count - 1;
        }
        if (np.Count == p.Count) return;
        int M(int k) => k >= map.Length ? np.Count - 1 + (k - map.Length + 1) : map[k];   // To kann hinter dem letzten Punkt liegen
        foreach (var run in r.Runs) { run.From = M(run.From); run.To = M(run.To); }
        r.Points = np;
    }

    public const float IcTerrainGap = 30f;

    /// <summary>Böschung neben Prefabs auch im Straßengelände (aus: OSM2ETS_NO_PREFAB_BANKS).</summary>
    public static bool PrefabBanks = Environment.GetEnvironmentVariable("OSM2ETS_NO_PREFAB_BANKS") is null;

    internal static void ApplyStyle(Road road, ResolvedStyle style)
    {
        // flaches Gelände neben der Straße (Standard wäre 100 % Rauschen)
        road.Left.Terrain.Noise = TerrainNoise.Percent0;
        road.Right.Terrain.Noise = TerrainNoise.Percent0;
        if (road.Resolution != style.Resolution)
        {
            road.Resolution = style.Resolution;
            // TruckLib hat das Geländeraster schon für HighPoly berechnet
            road.Recalculate();
        }
        // Ränder nie vom vorigen Stück übernehmen (Rand auf der Brücke liefe sonst auf der Straße dahinter weiter)
        road.Right.LeftEdge = road.Right.RightEdge = "";
        style.Left?.ApplyTo(road.Left);
        style.Right?.ApplyTo(road.Right);
        road.Boundary = style.Boundary;
        road.Material = style.Material is { } belag ? new Token(belag) : default;      // auch zurücksetzen: Append übernimmt den Belag des vorigen Stücks
        ApplyFlags(road, style);
        // Geländer an beiden Modellrändern (Brücken), Brückenkörper links (zur Gegenfahrbahn); alle
        // Plätze immer setzen – Append übernimmt die Einstellungen des vorigen Stücks
        for (int k = 0; k < road.Left.Railings.Models.Length; k++) road.Left.Railings.Models[k] = default;
        for (int k = 0; k < road.Right.Railings.Models.Length; k++) road.Right.Railings.Models[k] = default;
        // Körper liegt tiefer an einem eigenen Stück (BridgeDecks): hier nur das Geländer
        if (style.Deck is { Drop: > 0 } deck)
        {
            if (deck.Rail is { } dr)
                road.Left.Railings.Models[0] = road.Right.Railings.Models[0] = new Railing { Model = new Token(dr.Model), Offset = dr.Offset };
            style = style with { Railing = null, Body = null };
        }
        // Körper mit eigener Brüstung: kein zusätzliches Geländer
        if (style.Railing is { } rail && !(style.Body is not null && style.BodyParapet))
        {
            if (style.RailingLeft)
                road.Left.Railings.Models[0] = new Railing { Model = new Token(rail), Offset = style.Width / 2 - style.ModelCenter + style.RailingOffset };
            road.Right.Railings.Models[0] = new Railing { Model = new Token(rail), Offset = style.Width / 2 + style.ModelCenter + style.RailingOffset };
        }
        if (style.Body is { } body && style.BodyParapet)
            (style.BodyRight ? road.Right : road.Left).Railings.Models[0] = new Railing { Model = new Token(body), Offset = style.BodyOffset };
        else if (style.Body is { } body2)   // erster freier Platz links (wie in der SCS-Karte Platz 1 ohne Geländer)
            road.Left.Railings.Models[style.Railing is not null && style.RailingLeft ? 1 : 0] = new Railing { Model = new Token(body2), Offset = style.BodyOffset };
        // Standard wären 400 m – bei langen Stücken verschwinden ferne Straßen,
        // während der Verkehr darauf sichtbar bleibt ("schwebende" Fahrzeuge)
        road.ViewDistance = 1400; // TruckLib KdopItem.ViewDistanceExtremelyFar
    }

    /// <summary>Geländebeginn am asymmetrischen Modellrand (aus: OSM2ETS_RT_SYMMETRIC).</summary>
    public static bool UseModelEdges = Environment.GetEnvironmentVariable("OSM2ETS_RT_SYMMETRIC") is null;
    private static readonly Vector2? RtProbe = Environment.GetEnvironmentVariable("OSM2ETS_RTPROBE") is { } e
        ? new Vector2(float.Parse(e.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(e.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture)) : null;

    /// <summary>Navi-/Karten-Schalter aus der Zuordnung (nur gesetzte Werte).</summary>
    private static void ApplyFlags(Road road, ResolvedStyle style)
    {
        if (style.ShowInUiMap is bool show) road.ShowInUiMap = show;
        if (style.GpsAvoid is bool avoid) road.GpsAvoid = avoid;
        if (style.Secret is bool secret) road.Secret = secret;
        if (style.AiVehicles is bool ai) road.AiVehicles = ai;
    }

    public const float TransBendMax = 70f, TransBendMin = 25f, TransClear = 6f;
    public static readonly List<float> TransBends = [];

    /// <summary>Richtung des Prefab-Arms an Knoten <paramref name="ni"/>, vom Prefab weg (waagrecht). Aus der
    /// Knotendrehung, Vorzeichen über die Lage zur Prefab-Mitte; ohne brauchbare Drehung <paramref name="fallback"/>.</summary>
    internal static Vector3 ArmAxisOut(Prefab pf, int ni, Vector3 fallback)
    {
        var node = pf.Nodes[ni];
        var f = Vector3.Transform(-Vector3.UnitZ, node.Rotation); f.Y = 0;
        if (f.LengthSquared() < 1e-6f) return fallback;
        f = Vector3.Normalize(f);
        var center = Vector3.Zero;
        foreach (var n in pf.Nodes) center += n.Position;
        center /= pf.Nodes.Count;
        var away = node.Position - center; away.Y = 0;
        if (Vector3.Dot(f, away) < 0) f = -f;
        // Sicherung: weicht die Achse stark vom Feldweg ab, stimmt etwas mit der Knotendrehung nicht
        return Vector3.Dot(f, Vector3.Normalize(new Vector3(fallback.X, 0, fallback.Z))) < MathF.Cos(45 * MathF.PI / 180) ? fallback : f;
    }

    /// <summary>Mindestlänge eines Straßenstücks je Auflösung (TruckLib Road.MinLength).</summary>
    internal static float MinLengthFor(RoadResolution resolution) => resolution switch
    {
        RoadResolution.Superfine => 0.4f,
        RoadResolution.Normal => 3.75f,
        _ => 1.25f,
    };

    /// <summary>
    /// TruckLib 0.5.1 legt beim Anhängen keinen Sektor für den Mittelpunkt des
    /// neuen Stücks an; Map.Save schreibt nur angelegte Sektoren. Ein Stück,
    /// dessen Mittelpunkt in einem Sektor ohne Knoten liegt, ginge sonst beim
    /// Speichern verloren.
    /// </summary>
    private static void RegisterSector(Map map, Road road) =>
        map.AddSector(Map.GetSectorOfCoordinate((road.Node.Position + road.ForwardNode.Position) / 2f));

    private static void RegisterSector(Map map, Vector3 pos) => map.AddSector(Map.GetSectorOfCoordinate(pos));

    /// <summary>Startpunkt für "Run Map": möglichst eine lange Autobahn-Richtungsfahrbahn.</summary>
    private static bool IsBetterStart(RoadEntry candidate, RoadEntry? current)
    {
        static int Rank(RoadEntry r) =>
            r.Runs.Any(x => x.Highway == "motorway") ? 0 :
            r.Role == "core" ? 1 : 2;
        if (candidate.Points.Count < 2) return false;
        if (current is null) return true;
        int rc = Rank(candidate), rr = Rank(current);
        return rc < rr || (rc == rr && candidate.LengthM > current.LengthM);
    }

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

    /// <summary>
    /// Abschnitt möglichst in Straßenmitte, der selbst und dessen Nachbarn weder
    /// auf einer Brücke noch im Tunnel liegen (ersatzweise nur er selbst).
    /// </summary>
    internal static int StartSegment(RoadEntry road)
    {
        int segments = road.Points.Count - 1;
        int mid = segments / 2;
        bool Plain(int k)
        {
            if (k < 0 || k >= segments) return true;
            var run = road.Runs.FirstOrDefault(r => r.From <= k && k < r.To);
            return run is not null && !run.Bridge && !run.Tunnel;
        }
        foreach (bool strict in new[] { true, false })
        {
            for (int d = 0; d <= segments; d++)
            {
                foreach (var k in new[] { mid + d, mid - d })
                {
                    if (k < 0 || k >= segments || !Plain(k)) continue;
                    if (!strict || (Plain(k - 1) && Plain(k + 1)))
                        return k;
                }
            }
        }
        return Math.Clamp(mid, 0, segments - 1);
    }

    public static Vector3 ToVector(double[] p) => new((float)p[0], (float)p[1], (float)p[2]);

    /// <summary>Prüft ein Straßenstück und liefert Punkte und Lauf je Abschnitt.</summary>
    /// <summary>Zuletzt gesetzte Sperrbaken (für die Begleitdatei).</summary>
    /// <summary>Höchstlänge (m) eines dreispurigen Abschnitts am Straßenende vor einer Kreuzung, der als
    /// Abbiegespur gilt.</summary>
    public const double TurnLaneMax = 100;

    /// <summary>Dreispurige Zweirichtungsabschnitte (lanes=3, 2+1) am Ende einer Straße, höchstens
    /// <see cref="TurnLaneMax"/> m lang (doppelt so lang an einer Straße, die man nur sieht), an einer Kreuzung (≥ 3 Wegenden) und mit einem schmaleren Abschnitt
    /// davor: in OSM eine Abbiegespur, keine 2+1-Strecke – zweispurig bauen (sonst Wechsel-Prefab und
    /// 2+1-Arm direkt an der Kreuzung, beides passt dort nicht).</summary>
    internal static int TurnLaneRuns(List<RoadEntry> roads)
    {
        var ends = new Dictionary<long, int>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e?.Kind == "node" && e.OsmNode is long id) ends[id] = ends.GetValueOrDefault(id) + 1;
        int n = 0;
        foreach (var r in roads)
            foreach (var atStart in new[] { true, false })
            {
                var end = atStart ? r.Start : r.End;
                if (end?.Kind != "node" || end.OsmNode is not long id || ends.GetValueOrDefault(id) < 3) continue;
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                var before = r.Runs.Count < 2 ? null : atStart ? r.Runs[1] : r.Runs[^2];
                // Sichtstück, das noch vor dem schmaleren Abschnitt abgeschnitten ist oder ganz dreispurig von Kreuzung zu Kreuzung führt: ebenso
                // (es fährt dort niemand, und an der dreispurigen Straße fände die Kreuzung kein Prefab)
                bool sight = r.Role == MappingConfig.VisibleRole;
                if (run.Oneway || run.Lanes != 3 || !(sight && before is null || before is { Lanes: null or <= 2 })) continue;
                double len = 0;
                for (int i = run.From; i < run.To; i++)
                {
                    var a = r.Points[i]; var b = r.Points[i + 1];
                    len += Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[2] - a[2]) * (b[2] - a[2]));
                }
                if (len > (sight ? 2 : 1) * TurnLaneMax) continue;
                run.Lanes = 2; run.LanesForward = null; run.LanesBackward = null;
                n++;
            }
        return n;
    }

    internal static List<DeadEnds.Placed> DeadEndsPlaced = [];
    /// <summary>Gesetzte Städte (für def/city.&lt;karte&gt;.sii), null = keine Städte.</summary>
    internal static Cities.Result? CitiesPlaced;
    /// <summary>Höhen (dm) der gesetzten Zeichen 265, für die das Mod Modelle braucht.</summary>
    internal static IReadOnlyCollection<int> HeightsPlaced = [];

    /// <summary>Fehlersuche: Punkte der Straßen aus OSM2ETS_RPROBE (Ids, Komma) je Schritt auf stderr.</summary>
    /// <summary>Abzweig an Kreuzung ohne Prefab und andere Fahrbahn: jeweils die einander nächsten Endstücke.</summary>
    static List<(IMapItem A, IMapItem B)> RampItemLinks(Dictionary<RoadEntry, Road> firstItem, Dictionary<RoadEntry, Road> lastItem)
    {
        var res = new List<(IMapItem, IMapItem)>();
        foreach (var (a, b) in Overlaps.RampLinks)
        {
            var ca = new[] { firstItem.GetValueOrDefault(a), lastItem.GetValueOrDefault(a) }.OfType<Road>().ToList();
            var cb = new[] { firstItem.GetValueOrDefault(b), lastItem.GetValueOrDefault(b) }.OfType<Road>().ToList();
            if (ca.Count == 0 || cb.Count == 0) continue;
            static float D(Road x, Road y) => new[] { x.Node.Position, x.ForwardNode.Position }
                .SelectMany(p => new[] { y.Node.Position, y.ForwardNode.Position }, (p, q) => System.Numerics.Vector3.Distance(p, q)).Min();
            var best = ca.SelectMany(x => cb, (x, y) => (x, y)).MinBy(t => D(t.x, t.y));
            res.Add((best.x, best.y));
        }
        return res;
    }
    /// <summary>Laufzeit je Abschnitt auf stderr (Umgebungsvariable OSM2ETS_TIME).</summary>
    internal static void Time(string stage)
    {
        if (!TimeStages) return;
        Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ZEIT {stage} {(clock ??= System.Diagnostics.Stopwatch.StartNew()).Elapsed.TotalSeconds:0.0}"));
    }
    private static readonly bool TimeStages = Environment.GetEnvironmentVariable("OSM2ETS_TIME") is not null;
    private static System.Diagnostics.Stopwatch? clock;
    static void RProbe(string stage, List<RoadEntry> roads)
    {
        Time(stage);
        if (Environment.GetEnvironmentVariable("OSM2ETS_RPROBE") is not { } ids) return;
        var want = ids.Split(',');
        foreach (var e in roads.Where(e => want.Contains(e.Id)))
            Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"RPROBE {stage} {e.Id} {e.Start?.Kind}/{e.End?.Kind} [{string.Join(" ", e.Runs.Select(x => $"{x.From}-{x.To}"))}] ") + string.Join(" ", e.Points.Select(q => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({q[0]:0.000},{q[2]:0.000})"))));
    }

    internal static string? Validate(RoadEntry entry, out List<Vector3> points, out int[] runOfSegment)
    {
        points = [];
        runOfSegment = [];
        if (entry.Points.Count < 2)
            return "weniger als zwei Punkte";
        foreach (var p in entry.Points)
        {
            if (p.Length != 3 || p.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                return "ungültige Koordinate";
            points.Add(ToVector(p));
        }
        int segments = points.Count - 1;
        for (int i = 0; i < segments; i++)
        {
            float len = Vector3.Distance(points[i], points[i + 1]);
            if (len < MinSegment)
                return $"Abschnitt {i} ist {len:0.###} m kurz (Minimum {MinSegment} m)";
            if (len > MaxSegment)
                return $"Abschnitt {i} ist {len:0.#} m lang (Maximum {MaxSegment} m)";
        }
        runOfSegment = new int[segments];
        Array.Fill(runOfSegment, -1);
        for (int r = 0; r < entry.Runs.Count; r++)
        {
            var run = entry.Runs[r];
            if (run.From < 0 || run.To > segments || run.From >= run.To)
                return $"Lauf {r} hat ungültige Grenzen {run.From}..{run.To}";
            for (int s = run.From; s < run.To; s++)
            {
                if (runOfSegment[s] != -1)
                    return $"Abschnitt {s} gehört zu mehreren Läufen";
                runOfSegment[s] = r;
            }
        }
        if (runOfSegment.Any(r => r == -1))
            return "nicht alle Abschnitte haben Attribute";
        return null;
    }
}
