// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text.Json.Serialization;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Kleines Objekt an der Straße aus OSM (Bushaltestelle, Laterne, Briefkasten, Wertstoffcontainer, Hydrant, Notrufsäule).</summary>
public sealed class StreetItemEntry
{
    public string Osm { get; set; } = "";
    /// <summary>bus_stop, street_lamp, post_box, recycling, hydrant oder emergency_phone.</summary>
    public string Kind { get; set; } = "";
    public double[] Position { get; set; } = [0, 0];
    /// <summary>OSM direction=* in Grad im Uhrzeigersinn ab Nord; null = nicht angegeben.</summary>
    public double? Bearing { get; set; }
    /// <summary>Haltestelle mit Wartehäuschen und dessen Lage, wenn es in OSM ein eigenes Objekt ist.</summary>
    public bool Shelter { get; set; }
    public double[]? ShelterPosition { get; set; }
    /// <summary>Haltestelle mit Bank bzw. Abfalleimer (bench, bin).</summary>
    public bool Bench { get; set; }
    public bool Bin { get; set; }
    /// <summary>Haltestelle mit Fahrplanaushang; nur mit departures_board=no nicht.</summary>
    public bool Timetable { get; set; } = true;
    /// <summary>Gesammelte Wertstoffe (recycling:*=yes).</summary>
    public List<string> Materials { get; set; } = [];
}

/// <summary>Fußweg an einem Kreisverkehr: Punkte [x, z].</summary>
public sealed class RoundPathEntry
{
    public string Osm { get; set; } = "";
    public List<double[]> Points { get; set; } = [];
}

/// <summary>Modell eines Objekts an der Straße (Zuordnung "street_items").</summary>
public sealed class StreetItemSpec
{
    /// <summary>Token aus sign.sii bzw. model.sii (eins von beiden).</summary>
    public string? Sign { get; set; }
    public string? Model { get; set; }
    public string? Look { get; set; }
    public string? Variant { get; set; }
    /// <summary>Drehung (Grad im Uhrzeigersinn) gegen die Richtung zur Straße: 90 = Blickrichtung des Fahrers auf der näheren Spur.</summary>
    public float Turn { get; set; }
    /// <summary>Abstand (m) vom Fahrbahnrand, den es mindestens hat.</summary>
    public float Clearance { get; set; } = 0.8f;
    public ushort ViewDistance { get; set; } = 400;

    internal void Validate(string name, List<string> errors)
    {
        if (Sign is null == Model is null) errors.Add($"{name}: genau eins von sign und model erwartet");
        StyleSpec.CheckToken(Sign, $"{name}.sign", errors); StyleSpec.CheckToken(Model, $"{name}.model", errors);
        StyleSpec.CheckToken(Look, $"{name}.look", errors); StyleSpec.CheckToken(Variant, $"{name}.variant", errors);
        if (Clearance is < 0 or > 20) errors.Add($"{name}.clearance: 0–20 erwartet");
    }
}

/// <summary>
/// Bushaltestellen, Straßenlaternen, Briefkästen, Wertstoffcontainer, Hydranten und Notrufsäulen nach OSM. Sie stehen, wo sie in OSM stehen –
/// die Straßen der Karte sind aber oft breiter als in Wirklichkeit und liegen an Kreuzungen neben ihrer Linie: Was dort auf der Fahrbahn stünde,
/// rückt quer zur Straße an ihren Rand. Gedreht nach der nächsten Straße wie in den deutschen Sektoren der SCS-Karte (gemessen über
/// Laternen, Haltestellen, Wartehäuschen, Notrufsäulen). Aus: OSM2ETS_NO_STREET_ITEMS=1.
/// </summary>
internal static class StreetItems
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_STREET_ITEMS") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_ITEMDBG") == "1";
    /// <summary>So weit (m) von einer Straße der Karte entfernt lohnt kein Objekt mehr; so weit rückt es höchstens.</summary>
    public const float NearRoad = 60f, MaxShift = 9f;
    /// <summary>Wartehäuschen ohne eigene Lage: so weit (m) vor dem Haltestellenschild (gegen die Fahrtrichtung) und so viel weiter von der
    /// Straße weg (SCS-Karte, Mitte von 136 Haltestellen).</summary>
    public const float ShelterBack = 4.5f, ShelterAside = 1.5f;
    /// <summary>Haltestelle ohne Häuschen: Bank so weit (m) in Fahrtrichtung hinter dem Schild und so viel weiter von der Straße weg; der Abfalleimer steht
    /// so weit vor dem Schild, zwischen ihm und dem Häuschen. Weiter als <see cref="StopShift"/> von dort weg gehört es nicht mehr dazu.</summary>
    public const float BenchAhead = 2f, BenchAside = 1f, BinBack = 1f, StopShift = 1.5f;
    /// <summary>Abstand (m) nebeneinander stehender Container.</summary>
    public const float BinStep = 1.7f;
    /// <summary>Fußwege halten nur diesen Abstand (m).</summary>
    const float FootClearance = 0.4f;
    /// <summary>Gehweg am Fahrbahnrand (ger_sw_3m_a): so hoch (m) liegt er über der Straßenlinie.</summary>
    internal const float WalkTop = 0.1f;
    const float Cell = 25f;

    public sealed record Result(SortedDictionary<string, int> Placed, SortedDictionary<string, int> Far, SortedDictionary<string, int> Blocked, int Shelters, int Benches, int Bins, int Moved);

    readonly record struct Seg(Vector2 A, Vector2 B, float Ya, float Yb, float Half, bool Foot);

    static Vector2 P(double[] p) => new((float)p[0], (float)p[^1]);

    /// <summary>Halbe Breite der befestigten Fläche (m); ger1 und ger3 haben neben den Fahrstreifen (8 m) noch einen Rand.</summary>
    internal static float Half(ResolvedStyle s) => s.RoadType is "ger1" or "ger3" ? MathF.Max(s.Width / 2, 5.25f) : s.Width / 2;

    public static Result Apply(Map map, List<StreetItemEntry> items, Dictionary<string, StreetItemSpec> specs, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
        IEnumerable<JunctionLane> lanes, List<BuildingEntry> buildings, Ground ground)
    {
        SortedDictionary<string, int> placed = [], far = [], blocked = []; int shelters = 0, benches = 0, bins = 0, moved = 0;
        var walks = new List<(Vector2 A, Vector2 B, float Ya, float Yb, Vector2 Out, float From, float To)>();
        var segs = new List<Seg>(); var grid = new Dictionary<(int, int), List<int>>();
        void Add(Seg s)
        {
            if (Vector2.DistanceSquared(s.A, s.B) < 1e-4f) return;
            int id = segs.Count; segs.Add(s);
            Vector2 lo = Vector2.Min(s.A, s.B), hi = Vector2.Max(s.A, s.B);
            for (int x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell); x++)
                for (int z = (int)MathF.Floor(lo.Y / Cell); z <= (int)MathF.Floor(hi.Y / Cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(id);
        }
        foreach (var r in roads.Where(r => !MapWriter.IsRail(r) && styles.ContainsKey(r)))
            for (int i = 0; i + 1 < r.Points.Count && i < styles[r].Length; i++)
            {
                var st = styles[r][i]; Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]), d = b - a; if (d.LengthSquared() < 1e-4f) continue;
                var side = Vector2.Normalize(new Vector2(-d.Y, d.X)) * st.ModelCenter;
                Add(new(a + side, b + side, (float)r.Points[i][1], (float)r.Points[i + 1][1], Half(st), st.RoadType is "un11_sw" or "look29"));
                if (r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) is not { Sidewalk: { } on, Tunnel: false }) continue;
                var right = Vector2.Normalize(new Vector2(-d.Y, d.X)); float to = CarParks.WalkEdge(st.RoadType, st.Width);
                foreach (int k in new[] { 1, -1 })
                    if (on == "both" || on == (k > 0 ? "right" : "left"))
                        walks.Add((a, b, (float)r.Points[i][1], (float)r.Points[i + 1][1], right * k, to - CarParks.WalkWide + k * st.Offset, to + k * st.Offset));
            }
        foreach (var (r, edge, _) in lanes)
            for (int i = 0; i + 1 < r.Points.Count; i++) Add(new(P(r.Points[i]), P(r.Points[i + 1]), (float)r.Points[i][1], (float)r.Points[i + 1][1], edge, false));

        // Straßen um einen Punkt auf seiner Höhe: Abstand vom Rand, Fußpunkt, Richtung
        IEnumerable<(float Edge, float Dist, Vector2 Foot, Vector2 Dir, Seg S)> Around(Vector2 p, float y, float reach)
        {
            var seen = new HashSet<int>();
            for (int x = (int)MathF.Floor((p.X - reach) / Cell); x <= (int)MathF.Floor((p.X + reach) / Cell); x++)
                for (int z = (int)MathF.Floor((p.Y - reach) / Cell); z <= (int)MathF.Floor((p.Y + reach) / Cell); z++)
                    foreach (int k in grid.GetValueOrDefault((x, z)) ?? [])
                    {
                        if (!seen.Add(k)) continue;
                        var s = segs[k]; var ab = s.B - s.A; float t = Math.Clamp(Vector2.Dot(p - s.A, ab) / ab.LengthSquared(), 0, 1); var q = s.A + ab * t; float d = Vector2.Distance(p, q);
                        if (d - s.Half > reach || !float.IsNaN(y) && MathF.Abs(s.Ya + (s.Yb - s.Ya) * t - y) > 4) continue;
                        yield return (d - s.Half, d, q, Vector2.Normalize(ab), s);
                    }
        }
        // Oberseite des Gehwegs der Straße: Das Gelände liegt darunter fast einen halben Meter tiefer, dort steckte der Pfosten im Pflaster
        float? WalkAt(Vector2 p, float y)
        {
            foreach (var w in walks)
            {
                var ab = w.B - w.A; float t = Vector2.Dot(p - w.A, ab) / ab.LengthSquared(), off = Vector2.Dot(p - w.A, w.Out);
                if (t < -0.02f || t > 1.02f || off < w.From || off > w.To) continue;
                float h = float.Lerp(w.Ya, w.Yb, Math.Clamp(t, 0, 1)) + WalkTop;
                if (MathF.Abs(h - y) < 2) return h;
            }
            return null;
        }
        // nach vorn sortiert nach Größe: Ein Punkt liegt selten in mehr als einem Gebäude
        var boxes = buildings.Select(b => { float a = (float)(b.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); return (C: P(b.Center), U: u, L: (float)b.Length / 2, W: (float)b.Width / 2); }).ToList();
        bool InHouse(Vector2 p) => boxes.Any(b => { var d = p - b.C; return MathF.Abs(Vector2.Dot(d, b.U)) < b.L + 0.3f && MathF.Abs(Vector2.Dot(d, new(-b.U.Y, b.U.X))) < b.W + 0.3f; });

        // an den Rand aller Fahrbahnen rücken; null, wenn dafür kein Platz ist
        Vector2? Settle(Vector2 p0, float y, float clearance)
        {
            var p = p0;
            for (int round = 0; round < 8; round++)
            {
                var worst = Around(p, y, 12).Select(n => (N: n, Miss: (n.S.Foot ? FootClearance : clearance) - n.Edge)).Where(x => x.Miss > 0.02f).OrderByDescending(x => x.Miss).FirstOrDefault();
                if (worst.Miss <= 0.02f) return Vector2.Distance(p, p0) <= MaxShift && !InHouse(p) ? p : null;
                // auf der Mittellinie: rechts in Fahrtrichtung
                var away = worst.N.Dist > 0.3f ? (p - worst.N.Foot) / worst.N.Dist : new Vector2(-worst.N.Dir.Y, worst.N.Dir.X);
                p += away * (worst.Miss + 0.01f);
            }
            return null;
        }
        // Richtung zur nächsten Straße, Fußwege nur, wenn sie deutlich näher sind
        Vector2? ToRoad(Vector2 p, float y)
        {
            var near = Around(p, y, NearRoad).Select(n => (N: n, Cost: n.Edge + (n.S.Foot ? 4 : 0))).OrderBy(x => x.Cost).FirstOrDefault();
            if (near.N.S.Half == 0) return null;
            return near.N.Dist > 0.05f ? (near.N.Foot - p) / near.N.Dist : new Vector2(near.N.Dir.Y, -near.N.Dir.X);
        }
        void Put(StreetItemSpec spec, Vector2 p, float y, Vector2 toRoad) => Set(map, spec, new Vector3(p.X, Platforms.FloorAt(p) ?? WalkAt(p, y) ?? Ground.Stand(ground.At(p), y), p.Y), toRoad);
        void Count(SortedDictionary<string, int> c, string kind) => c[kind] = c.GetValueOrDefault(kind) + 1;

        foreach (var e in items)
        {
            if (!specs.TryGetValue(e.Kind, out var spec)) continue;
            var p0 = P(e.Position); float y = ground.At(p0) ?? float.NaN;
            var near = Around(p0, y, NearRoad).Select(n => (n.Edge, Y: n.S.Ya)).OrderBy(n => n.Edge).FirstOrDefault((Edge: float.MaxValue, Y: 0));
            if (near.Edge > NearRoad) { Count(far, e.Kind); continue; }
            if (float.IsNaN(y)) y = near.Y;
            if (Settle(p0, y, spec.Clearance) is not { } p || Junctions.InDepot(p, 0) || (e.Bearing is { } deg ? Turn(new(0, -1), (float)deg) : ToRoad(p, y)) is not { } to)
            { Count(blocked, e.Kind); if (Debug) Console.Error.WriteLine($"ITEM {e.Kind} {e.Osm} ({p0.X:0.0},{p0.Y:0.0}) kein Platz"); continue; }
            if (Vector2.Distance(p, p0) > 0.05f) moved++;
            if (Debug) Console.Error.WriteLine($"ITEM {e.Kind} {e.Osm} ({p0.X:0.0},{p0.Y:0.0}) → ({p.X:0.0},{p.Y:0.0}) {Vector2.Distance(p, p0):0.0} m, zur Straße {to.X:0.00},{to.Y:0.00}");
            Count(placed, e.Kind);
            if (e.Kind == "recycling")
            {
                // ein Glascontainer-Modell, dazu je weitere Art eine Tonne daneben
                var sorts = e.Materials.Select(Sort).Distinct().DefaultIfEmpty("recycling").Where(specs.ContainsKey).ToList(); var along = Turn(to, 90);
                for (int k = 0; k < sorts.Count; k++)
                    if (Settle(p + along * BinStep * (k - (sorts.Count - 1) / 2f), y, spec.Clearance) is { } q) Put(specs[sorts[k]], q, y, to);
                continue;
            }
            // Haltestellenschild je nach Aushang und Abfalleimer; das mit beidem hat den Eimer am Pfosten
            bool canOnPost = false;
            if (e.Kind == "bus_stop")
            {
                if (!e.Timetable) spec = specs.GetValueOrDefault("bus_stop_plain", spec);
                else if (e.Bin && specs.TryGetValue("bus_stop_bin", out var both)) { spec = both; canOnPost = true; bins++; }
            }
            Put(spec, p, y, to);
            if (e.Kind != "bus_stop") continue;
            var drive = Turn(to, 90); Vector2? hutAt = null;
            // Bank und Abfalleimer neben dem Schild, zuerst auf ihrer Seite, sonst auf der anderen; nicht ins Häuschen
            bool Beside(StreetItemSpec s, float along, float aside)
            {
                foreach (float a in new[] { along, -along })
                {
                    var at = p + drive * a - to * aside;
                    if (Settle(at, y, s.Clearance) is not { } q || Vector2.Distance(q, at) > StopShift || Junctions.InDepot(q, 0) || hutAt is { } h && Vector2.Distance(q, h) < 3) continue;
                    Put(s, q, y, to); return true;
                }
                return false;
            }
            if (e.Shelter && specs.TryGetValue("bus_shelter", out var hut)) hutAt = Shelter(e, hut, p, y, to, drive);
            if (hutAt is not null) shelters++;
            // das Häuschen hat schon eine Bank
            else if (e.Bench && specs.TryGetValue("bus_bench", out var bench) && Beside(bench, BenchAhead, BenchAside)) benches++;
            if (e.Bin && !canOnPost && specs.TryGetValue("bus_bin", out var can) && Beside(can, -BinBack, 0)) bins++;
        }
        return new(placed, far, blocked, shelters, benches, bins, moved);

        Vector2? Shelter(StreetItemEntry e, StreetItemSpec hut, Vector2 p, float y, Vector2 to, Vector2 drive)
        {
            var tries = e.ShelterPosition is { Length: 2 } sp ? new[] { P(sp) } : [];
            foreach (var at in tries.Concat(new[] { -ShelterBack, ShelterBack, 0 }.Select(d => p + drive * d - to * (d == 0 ? 2 * ShelterAside : ShelterAside))))
                if (Settle(at, y, hut.Clearance) is { } h && !Junctions.InDepot(h, 1) && ToRoad(h, y) is { } ht) { Put(hut, h, y, ht); return h; }
            return null;
        }
    }

    static Vector2 Turn(Vector2 d, float deg) { float a = deg * MathF.PI / 180; return new(d.X * MathF.Cos(a) - d.Y * MathF.Sin(a), d.X * MathF.Sin(a) + d.Y * MathF.Cos(a)); }

    /// <summary>Objekt setzen, gedreht gegen die Richtung <paramref name="to"/> (zur Straße, auf Bahnsteigen zum Gleis).</summary>
    internal static void Set(Map map, StreetItemSpec spec, Vector3 pos, Vector2 to)
    {
        var f = Turn(to, spec.Turn); var rot = MathEx.GetNodeRotation(new Vector3(f.X, 0, f.Y));
        if (spec.Sign is { } sign)
        {
            var it = Sign.Add(map, pos, sign);
            it.Node.Rotation = rot; it.ItemFile = ItemFile.Base; it.ViewDistance = spec.ViewDistance;
            if (spec.Look is { } l) it.Look = l;
            if (spec.Variant is { } v) it.Variant = v;
        }
        else
        {
            var it = Model.Add(map, pos, spec.Model!, spec.Variant ?? "default", spec.Look ?? "default");
            it.Node.Rotation = rot; it.ItemFile = ItemFile.Base; it.ViewDistance = spec.ViewDistance;
        }
    }

    /// <summary>Modell für einen Wertstoff: Glas im großen Container, Papier, Verpackungen und Altkleider in Tonnen.</summary>
    static string Sort(string material) => material switch
    {
        "glass" or "glass_bottles" => "recycling",
        "paper" or "cardboard" or "cartons" or "newspaper" or "magazines" => "recycling_paper",
        "cans" or "plastic" or "plastic_packaging" or "plastic_bottles" or "scrap_metal" or "aluminium" or "beverage_cartons" => "recycling_cans",
        _ => "recycling_other",
    };
}
