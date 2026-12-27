// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Tankstelle (amenity=fuel) als Dach über den Zapfsäulen: Rechteck wie bei <see cref="BuildingEntry"/>.</summary>
public sealed class FuelRoofEntry
{
    /// <summary>OSM-Weg, bei einem Punkt negativ (wie <c>areas[]</c>).</summary>
    public long OsmWay { get; set; }
    /// <summary>Marke, sonst Name.</summary>
    public string? Brand { get; set; }
    /// <summary>Gebäude, das selbst die Tankstelle ist: Das Dach ersetzt es.</summary>
    public string? Building { get; set; }
    public double[] Center { get; set; } = [0, 0];
    public double Length { get; set; }
    public double Width { get; set; }
    /// <summary>Richtung der Längsseite in Grad (x-z-Ebene, 0 = +x, 90 = +z).</summary>
    public double Angle { get; set; }
    /// <summary>Fährt man quer zur Längsseite durch? null: unbekannt.</summary>
    public bool? Across { get; set; }
    /// <summary>Hof (Ring [x, z]), befestigt.</summary>
    public List<double[]>? Site { get; set; }
}

/// <summary>
/// Tankstellen, für die keine ganze Anlage passt (<see cref="Junctions.PrepareFuel"/>): frei stehende Zapfsäulen-Dächer („gas station truck modern 01/02
/// global“) wie in der Originalkarte von SCS, ohne Anschluss an eine Straße, auf einem asphaltierten Hof. Variante und Look sind die deutschen von dort.
/// Aus: OSM2ETS_NO_FUEL_ROOFS=1.
/// </summary>
internal static class FuelRoofs
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_FUEL_ROOFS") != "1";
    /// <summary>Dach: Länge in Fahrtrichtung und Breite (m). Die Mitte liegt zwischen den Knoten 0 und 1.</summary>
    internal sealed record Roof(string Unit, string Ppd, string Variant, string Look, float Length, float Width);
    static readonly Roof[] Roofs =
    [
        new("3v00a", "/prefab2/gas_station/gas_station_truck_modern_02_global_blkw.ppd", "gryfoil", "gryf_de", 15.1f, 9.0f),
        new("3v009", "/prefab2/gas_station/gas_station_truck_modern_01_global_blkw.ppd", "gryfoil", "gryfoil_de", 9.1f, 8.9f),
    ];
    /// <summary>Höchstens so viele Dächer; so weit (m) darf es verrücken, um neben einer Straße Platz zu finden.</summary>
    public const int MostRoofs = 4;
    public const float MaxShift = 8f;
    /// <summary>Höfe der gesetzten Dächer, für den Untergrund.</summary>
    public static readonly List<(string Osm, Vector2[] Ring)> Sites = [];

    /// <summary>Eigene Modelle (Dach und Mast), die ins Mod gehören.</summary>
    public static readonly List<FuelBrand.Shape> Shapes = [];

    /// <summary>Gesetzte Zapfsäulen.</summary>
    public static readonly List<Prefab> Items = [];

    /// <summary>Dach, Anzahl hintereinander und nebeneinander, Fahrtrichtung quer zum Rechteck: was das Rechteck am besten deckt;
    /// <paramref name="drive"/> legt die Fahrtrichtung fest.</summary>
    internal static (Roof Roof, int Row, int Side, bool Across) Choose(float length, float width, bool? drive = null)
    {
        (Roof, int, int, bool) best = (Roofs[0], 1, 1, drive ?? false); float cost = float.PositiveInfinity;
        foreach (var r in Roofs)
            foreach (bool across in drive is { } d ? [d] : new[] { false, true })
                for (int n = 1; n <= MostRoofs; n++)
                    for (int k = 1; k * n <= MostRoofs; k++)
                    {
                        float l = across ? n * r.Width : k * r.Length, w = across ? k * r.Length : n * r.Width;
                        // offene und überstehende Fläche
                        float cover = MathF.Min(l, length) * MathF.Min(w, width), c = length * width - cover + 1.2f * (l * w - cover);
                        if (c < cost - 0.01f) (best, cost) = ((r, k, n, across), c);
                    }
        return best;
    }

    public static (int Placed, List<string> Blocked) Plan(Map map, IntermediateFile input, List<RoadEntry> roads,
        IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, Func<string, PrefabDescriptor> ppds,
        IReadOnlyList<FuelBrandSpec>? brands = null)
    {
        Clear(); var blocked = new List<string>(); int placed = 0;
        if (input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid) return (0, blocked);
        var around = Pitches.Surroundings(map, roads, styles);
        foreach (var f in input.FuelRoofs.Where(f => !Junctions.FuelPlaced.Contains(f.OsmWay)))
        {
            float a = (float)(f.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var v = new Vector2(-u.Y, u.X);
            var c = new Vector2((float)f.Center[0], (float)f.Center[1]);
            string name = $"{(f.OsmWay > 0 ? "w" : "n")}{Math.Abs(f.OsmWay)} ({c.X:0}, {c.Y:0})";
            var (roof, row, count, across) = Choose((float)f.Length, (float)f.Width, f.Across);
            var (along, side) = across ? (v, u) : (u, v);
            // zuerst an der Stelle, sonst daneben; notfalls weniger Dächer
            Yards.Box? spot = null;
            for (; count >= 1; count--)
            {
                var at = new List<Vector2> { Vector2.Zero };
                for (float d = 1; d <= MaxShift; d++) for (int k = 0; k < 16; k++) at.Add(new(d * MathF.Cos(k * MathF.PI / 8), d * MathF.Sin(k * MathF.PI / 8)));
                foreach (var o in at)
                {
                    var b = new Yards.Box(c + o, along, row * roof.Length / 2, count * roof.Width / 2);
                    if (around.Free(b)) { spot = b; break; }
                }
                if (spot is not null) break;
            }
            if (spot is not { } box) { blocked.Add($"{name}: kein Platz"); continue; }
            var hs = box.Corners().Append(box.C).Select(q => grid.HeightAt(q.X, q.Y)).Where(h => !float.IsNaN(h)).Order().ToList();
            if (hs.Count == 0) { blocked.Add($"{name}: kein Gelände"); continue; }
            float level = hs[hs.Count / 2];
            var ppd = ppds(roof.Ppd); var unit = new Token(roof.Unit);
            var loc = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
            var rot = Interchanges.YawTo(ppd, unit, loc[1] - loc[0], new Vector3(along.X, 0, along.Y));
            for (int i = 0; i < count; i++) for (int j = 0; j < row; j++)
            {
                var m = box.C + along * ((j - (row - 1) / 2f) * roof.Length) + side * ((i - (count - 1) / 2f) * roof.Width);
                var want = new Vector3(m.X, level - TerrainFill.FillDrop, m.Y);
                var pf = Interchanges.AddPrefab(map, want, unit, ppd, rot);
                var delta = want - (pf.Nodes[0].Position + pf.Nodes[1].Position) / 2;
                map.Delete(pf);
                pf = Interchanges.AddPrefab(map, want + delta, unit, ppd, rot);
                pf.Variant = roof.Variant; pf.Look = roof.Look; pf.ViewDistance = 950; Items.Add(pf);
                foreach (var n in pf.Nodes) map.AddSector(Map.GetSectorOfCoordinate(n.Position));
            }
            // das Dach selbst ist ein eigenes Modell (FuelBrand): Größe wie in OSM, mindestens über allen Zapfsäulen; Stützen auf deren Inseln
            var spec = FuelBrand.Find(brands, f.Brand);
            float rl = MathF.Max((float)f.Length, 2 * (across ? box.HW - 1.5f : box.HL - 1.5f)), rw = MathF.Max((float)f.Width, 2 * (across ? box.HL - 1.5f : box.HW - 1.5f));
            var posts = new List<Vector2>();
            for (int i = 0; i < count; i++)
                foreach (int s in new[] { -1, 1 })
                {
                    var q = along * (s * (row * roof.Length / 2 - PostInset)) + side * ((i - (count - 1) / 2f) * roof.Width);
                    posts.Add(new(Vector2.Dot(q, u), Vector2.Dot(q, v)));
                }
            Set(map, FuelBrand.Canopy(spec, rl, rw, posts), box.C, u, level);
            Yards.Flats.Add(new(new(box.C, box.U, box.HL + 3, box.HW + 3), level));
            List<Vector2> zone = [.. box.Corners()];
            Junctions.DepotZones.Add(zone); around.Zones.Add([.. zone]);
            if (f.Building is { } own) input.Buildings.RemoveAll(b => b.Osm.Split('/')[0] == own);
            // Asphalt: Platz unter dem Dach und die Durchfahrt bis zu den Fahrwegen davor und dahinter; der Weg zum Shop folgt in PaveShops
            float ahead = ToRoad(around, box, 1), behind = ToRoad(around, box, -1);
            var pave = new Yards.Box(box.C + box.U * ((ahead - behind) / 2), box.U, box.HL + (ahead + behind) / 2, box.HW + PaveSide);
            // dazu die Fläche zwischen der Durchfahrt und den schmalen Fahrwegen, die um sie herumführen
            var lanePoints = around.Roads.Where(r => r.Half <= LaneHalf).SelectMany(r => new[] { r.A, (r.A + r.B) / 2, r.B }).Where(q => box.Distance(q) < PaveMost);
            Sites.Add(($"fuel{Math.Abs(f.OsmWay)}", Hull([.. pave.Corners(), .. lanePoints]))); Pumps.Add((f.OsmWay, box));
            if (f.Site is { Count: > 2 } yard && Mast(around, Paved(input), input.Buildings, [.. yard.Select(q => new Vector2((float)q[0], (float)q[1]))],
                new(box.C, box.U, box.HL + DriveClear, box.HW + 1)) is { } mast)
            {
                Set(map, FuelBrand.Totem(spec), mast.C, mast.U, level);
                List<Vector2> own2 = [.. mast.Corners()]; Junctions.DepotZones.Add(own2); around.Zones.Add([.. own2]);
            }
            Centres.Add(box.C); placed++;
        }
        return (placed, blocked);
    }

    /// <summary>Stützen so weit (m) vor dem Ende der Zapfsäulen-Reihe, auf deren Mittellinie: zwischen den Spuren.</summary>
    const float PostInset = 1.4f;

    /// <summary>Vor jedem Lauf.</summary>
    public static void Clear() { Sites.Clear(); Items.Clear(); Shapes.Clear(); Centres.Clear(); Pumps.Clear(); }

    static readonly List<(long Osm, Yards.Box Box)> Pumps = [];
    const float PaveSide = 1f, PaveAhead = 6f, PaveMost = 14f, ShopEdge = 1.5f;

    /// <summary>So weit (m) in Fahrtrichtung bis auf die nächste Fahrbahn; ohne Fahrbahn PaveAhead.</summary>
    static float ToRoad(Pitches.Around around, Yards.Box b, int sign)
    {
        float far = 0;
        foreach (float w in new[] { -0.9f, -0.45f, 0, 0.45f, 0.9f })
            for (float d = 0; d <= PaveMost; d += 0.5f)
            {
                var p = b.C + b.U * (sign * (b.HL + d)) + b.V * (w * b.HW);
                if (Road(around, p).D > -1 && !around.Lanes.Any(q => Vector2.Distance(q, p) < 1.5f)) continue;
                far = MathF.Max(far, d); break;
            }
        return far > 0 ? far : PaveAhead;
    }

    /// <summary>Asphalt zwischen den Zapfsäulen und dem Eingang des Shops (nach den Gebäuden).</summary>
    public static void PaveShops(IntermediateFile input)
    {
        foreach (var (osm, box) in Pumps)
        {
            // der Shop der Tankstelle, sonst das nächste Gebäude (Tankstelle nur als Punkt erfasst)
            var close = OsmBuildings.Boxes.Where(b => b.Value.Area.Distance(box.C) < 30 && b.Value.Area.HL * b.Value.Area.HW > 10).ToList();
            var shops = input.Buildings.Where(b => b.FuelShop).Select(b => b.Osm).ToHashSet();
            var own = close.Where(b => shops.Contains(b.Key.Split('/')[0])).ToList();
            foreach (var (_, shop) in own.Count > 0 ? own : close.OrderBy(b => b.Value.Area.Distance(box.C)).Take(1).ToList())
                {
                    // Umriss um den Shop und die ihm zugewandte Seite des Dachs
                    var near = box.Corners().OrderBy(shop.Area.Distance).Take(2);
                    Sites.Add(($"shop{Math.Abs(osm)}", Hull([.. shop.Area.Corners(ShopEdge), .. near])));
                }
        }
    }

    internal static Vector2[] Hull(List<Vector2> pts)
    {
        var p = pts.OrderBy(q => q.X).ThenBy(q => q.Y).ToList(); var h = new List<Vector2>();
        foreach (var way in new[] { p, Enumerable.Reverse(p).ToList() })
        {
            int start = h.Count;
            foreach (var q in way)
            {
                while (h.Count >= start + 2 && (h[^1] - h[^2]) is var a && (q - h[^2]) is var c && a.X * c.Y - a.Y * c.X <= 0) h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
        }
        return [.. h];
    }

    static readonly List<Vector2> Centres = [];
    /// <summary>Richtung zu den Zapfsäulen, wenn welche in der Nähe stehen.</summary>
    internal static Vector2? Nearest(Vector2 p) => Centres.Where(c => Vector2.Distance(c, p) is > 1 and < 60).OrderBy(c => Vector2.Distance(c, p)).Select(c => (Vector2?)Vector2.Normalize(c - p)).FirstOrDefault();

    /// <summary>Mast mit der Marke neben jedem Supermarkt (nach Gebäuden und Parkplätzen, vor Bäumen): auf freier Fläche nah an der Straße,
    /// Bildseiten längs zu ihr; ist sie weit weg, zu ihr hin. Aus: OSM2ETS_NO_MARKET_MASTS=1.</summary>
    public static int MarketMasts(Map map, IntermediateFile input, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles,
        IReadOnlyList<FuelBrandSpec>? brands, Func<float, float, float> height)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_MARKET_MASTS") == "1") return 0;
        var todo = input.Buildings.Where(b => b.Brand is not null).ToList(); if (todo.Count == 0) return 0;
        var around = Pitches.Surroundings(map, roads, styles); int n = 0;
        var boxes = OsmBuildings.Boxes.Values.Select(b => b.Area).ToList();
        var things = map.MapItems.Values.OfType<Model>().Select(m => new Vector2(m.Node.Position.X, m.Node.Position.Z)).ToList();
        var (rings, lanes) = Paved(input); rings.AddRange(ParkEdges.Shapes.Select(s => s.ToArray()));
        foreach (var b in todo)
        {
            var own = OsmBuildings.Boxes.Where(k => k.Key == b.Osm || k.Key.StartsWith(b.Osm + "/")).Select(k => k.Value.Area).ToList();
            if (own.Count == 0) continue;
            var c = new Vector2((float)b.Center[0], (float)b.Center[1]); float r = (float)b.Length / 2 + MarketFar;
            var near = things.Where(q => Vector2.Distance(q, c) < r + 5).ToList(); var walls = boxes.Where(x => x.Distance(c) < r + 5).ToList();
            (Yards.Box Box, float Cost)? best = null;
            var here = around with
            {
                Roads = [.. around.Roads.Where(s => Vector2.Distance((s.A + s.B) / 2, c) < r + 150)], Lanes = [.. around.Lanes.Where(q => Vector2.Distance(q, c) < r + 10)],
                Zones = [.. around.Zones.Where(z => z.Any(q => Vector2.Distance(q, c) < r + 60))],
            };
            // an die Straße, von der man kommt, nicht an einen Lieferweg
            var street = here with { Roads = [.. here.Roads.Where(s => s.Half > LaneHalf)] }; if (street.Roads.Count == 0) street = here;
            for (float x = -r; x <= r; x += 1) for (float z = -r; z <= r; z += 1)
            {
                var p = c + new Vector2(x, z); float wall = own.Min(o => o.Distance(p));
                if (wall is < 2.5f or > MarketFar) continue;
                if (rings.Any(g => Pitches.InRing(g, p))) continue;
                if (Road(here, p).D < MastClear) continue;
                var (d, at, t) = Road(street, p); float cost = d + 0.25f * wall; if (best is { } o1 && cost >= o1.Cost) continue;
                // längs lesbar; im schmalen Streifen neben der Straße oder weit weg zur Straße hin
                foreach (bool facing in d < 40 ? new[] { false, true } : [true])
                {
                float price = cost + (facing && d < 40 ? FacingCost : 0); if (best is { } o2 && price >= o2.Cost) continue;
                var normal = facing ? Vector2.Normalize(at - p) : t;
                var box = new Yards.Box(p, new(-normal.Y, normal.X), FuelBrand.TotemWidth / 2 + 0.3f, 0.6f);
                if (!here.Free(box) || box.Corners().Any(q => Road(street, q).D < MastWalk) || !OffPaved(box, rings, lanes) || here.Lanes.Any(q => box.Distance(q) < MastMouth) || walls.Any(w => w.Overlaps(box, 1)) || near.Any(q => box.Distance(q) < 3) || float.IsNaN(height(p.X, p.Y))) continue;
                best = (box, price); break;
                }
            }
            if (best is not { } mast) continue;
            Set(map, FuelBrand.Totem(FuelBrand.Find(brands, b.Brand)), mast.Box.C, mast.Box.U, mast.Box.Corners().Append(mast.Box.C).Min(q => height(q.X, q.Y) is var h && float.IsNaN(h) ? float.MaxValue : h) + TerrainFill.FillDrop);
            List<Vector2> zone = [.. mast.Box.Corners()]; Junctions.DepotZones.Add(zone); around.Zones.Add([.. zone]);
            n++;
        }
        return n;
    }
    const float MastWalk = 4.4f;     // hinter dem Gehweg der Straße (CarParks.WalkEdge, ab der Fahrbahn von 8 m)
    const float MarketFar = 60f, MastMouth = 5f, FacingCost = 5f, MastOff = 0.4f, AisleClear = 3.5f;     // MastMouth: Abstand zu den Spuren einer Kreuzung

    /// <summary>Wo Autos fahren und parken, auch ohne eigene Straße in der Karte: Parkplätze und Höfe, dazu die Fahrgassen (führen über den Rand hinaus).</summary>
    static (List<Vector2[]> Rings, List<(Vector2 A, Vector2 B)> Lanes) Paved(IntermediateFile input)
    {
        static Vector2[] Pts(IEnumerable<double[]> l) => [.. l.Select(q => new Vector2((float)q[0], (float)q[1]))];
        return ([.. input.CarParks.Select(p => p.Points).Concat(input.Buildings.Where(b => b.Site is { Count: > 2 }).Select(b => b.Site!)).Select(Pts)],
            [.. input.CarParks.SelectMany(p => p.Aisles).Select(Pts).SelectMany(l => l.Zip(l.Skip(1)))]);
    }

    /// <summary>Steht der Mast ganz neben den befestigten Flächen und Fahrgassen?</summary>
    internal static bool OffPaved(Yards.Box b, List<Vector2[]> rings, List<(Vector2 A, Vector2 B)> lanes) =>
        !rings.Any(g => b.Corners().Append(b.C).Any(q => Pitches.InRing(g, q)) || Enumerable.Range(0, g.Length).Any(i => b.Near(g[i], g[(i + 1) % g.Length], MastOff)))
        && !lanes.Any(l => b.Near(l.A, l.B, AisleClear));

    /// <summary>Nächste Fahrbahn: Abstand vom Rand, Punkt auf der Achse, Richtung.</summary>
    static (float D, Vector2 At, Vector2 T) Road(Pitches.Around around, Vector2 p)
    {
        (float D, Vector2 At, Vector2 T) near = (float.PositiveInfinity, p, Vector2.UnitX);
        foreach (var (a, b, half) in around.Roads)
        {
            var ab = b - a; float l2 = ab.LengthSquared(); if (l2 < 1e-4f) continue;
            var q = a + ab * Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1); float d = Vector2.Distance(p, q) - half;
            if (d < near.D) near = (d, q, ab / MathF.Sqrt(l2));
        }
        return near;
    }

    static void Set(Map map, FuelBrand.Shape shape, Vector2 at, Vector2 u, float level)
    {
        if (Shapes.All(s => s.Token != shape.Token)) Shapes.Add(shape);
        var item = Model.Add(map, new Vector3(at.X, level - TerrainFill.FillDrop, at.Y), shape.Token, "default", "default");
        item.Node.Rotation = OsmBuildings.Facing(new(u.Y, -u.X)); item.ViewDistance = 950;     // lokales x nach u
        Kdop.ModelBoxes[item] = shape.Bounds();
    }

    /// <summary>Platz für den Mast: auf dem Hof, frei, nicht vor oder hinter den Zapfsäulen (<paramref name="lanes"/>), möglichst nah an der nächsten Straße; die Bildseiten zeigen in deren Richtung.</summary>
    static Yards.Box? Mast(Pitches.Around around, (List<Vector2[]> Rings, List<(Vector2 A, Vector2 B)> Lanes) paved, List<BuildingEntry> buildings, List<Vector2> yard, Yards.Box lanes)
    {
        Yards.Box? best = null; float cost = float.PositiveInfinity;
        // an die Straße davor, nicht an einen Fahrweg auf dem Hof
        var street = around.Roads.Any(r => r.Half > LaneHalf) ? around with { Roads = [.. around.Roads.Where(r => r.Half > LaneHalf && Vector2.Distance(r.A, lanes.C) < 200)] } : around;
        if (street.Roads.Count == 0) street = around;
        float x0 = yard.Min(q => q.X), x1 = yard.Max(q => q.X), z0 = yard.Min(q => q.Y), z1 = yard.Max(q => q.Y);
        for (float x = x0; x <= x1; x += 1) for (float z = z0; z <= z1; z += 1)
        {
            var p = new Vector2(x, z);
            if (!Pitches.InRing([.. yard], p)) continue;
            if (Road(around, p).D < MastClear) continue;
            var near = Road(street, p);
            float c = near.D + 0.15f * Vector2.Distance(p, lanes.C);
            if (c >= cost) continue;
            var box = new Yards.Box(p, new(-near.T.Y, near.T.X), FuelBrand.TotemWidth / 2 + 0.3f, 0.6f);
            if (!box.Corners().All(q => Pitches.InRing([.. yard], q)) || lanes.Overlaps(box, 0) || !around.Free(box) || !OffPaved(box, paved.Rings, paved.Lanes)) continue;
            if (buildings.Any(b => Vector2.Distance(p, new((float)b.Center[0], (float)b.Center[1])) < 80 && OsmBuildings.Overlap([.. box.Corners(1.5f)], b) > 0)) continue;
            (best, cost) = (box, c);
        }
        return best;
    }
    const float LaneHalf = 2.6f;    // breiter als die schmalen Service-Wege
    const float DriveClear = 9f;    // so weit bleibt die Durchfahrt vor und hinter den Zapfsäulen frei
    const float MastClear = 3f;     // Abstand zum Fahrbahnrand: davor kann ein Gehweg liegen
}
