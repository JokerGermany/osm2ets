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

    /// <summary>Gesetzte Dächer.</summary>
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
        IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, Func<string, PrefabDescriptor> ppds)
    {
        Sites.Clear(); Items.Clear(); var blocked = new List<string>(); int placed = 0;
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
                var pf = Prefab.Add(map, want, unit, ppd, rot);
                var delta = want - (pf.Nodes[0].Position + pf.Nodes[1].Position) / 2;
                map.Delete(pf);
                pf = Prefab.Add(map, want + delta, unit, ppd, rot);
                pf.Variant = roof.Variant; pf.Look = roof.Look; pf.ViewDistance = 950; Items.Add(pf);
                foreach (var n in pf.Nodes) map.AddSector(Map.GetSectorOfCoordinate(n.Position));
            }
            Yards.Flats.Add(new(new(box.C, box.U, box.HL + 3, box.HW + 3), level));
            List<Vector2> zone = [.. box.Corners()];
            Junctions.DepotZones.Add(zone); around.Zones.Add([.. zone]);
            if (f.Building is { } own) input.Buildings.RemoveAll(b => b.Osm.Split('/')[0] == own);
            if (f.Site is { Count: > 2 } site) Sites.Add(($"fuel{Math.Abs(f.OsmWay)}", [.. site.Select(q => new Vector2((float)q[0], (float)q[1]))]));
            placed++;
        }
        return (placed, blocked);
    }
}
