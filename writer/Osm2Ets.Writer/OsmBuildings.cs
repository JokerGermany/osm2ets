// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text.Json;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Gebäudekatalog (buildings.jsonc): SCS-Modelle mit Art, Land und Bounding-Box.</summary>
public sealed class BuildingCatalog
{
    /// <summary>Lokale Achse, die zur Straße zeigen soll (Vorderseite): "-z" oder "+z".</summary>
    public string Front { get; set; } = "-z";
    public List<BuildingModel> Models { get; set; } = [];

    public static BuildingCatalog Load(string path)
    {
        var cat = JsonSerializer.Deserialize<BuildingCatalog>(File.ReadAllText(path), IntermediateFile.JsonOptions)
                  ?? throw new InvalidDataException($"{path}: leer");
        if (cat.Front is not ("-z" or "+z")) throw new InvalidDataException($"{path}: front muss \"-z\" oder \"+z\" sein");
        var seen = new HashSet<(string, string)>();
        foreach (var m in cat.Models)
        {
            if (!TruckLib.Token.IsValidToken(m.Token) || !TruckLib.Token.IsValidToken(m.Variant)
                || !m.Looks.All(TruckLib.Token.IsValidToken) || !TruckLib.Token.IsValidToken(m.Look)
                || m.Min.Length != 3 || m.Max.Length != 3 || m.SizeX <= 0 || m.SizeY <= 0 || m.SizeZ <= 0)
                throw new InvalidDataException($"{path}: Modell '{m.Token}' (Variante '{m.Variant}') ungültig");
            if (!seen.Add((m.Token, m.Variant)))
                throw new InvalidDataException($"{path}: Modell '{m.Token}' Variante '{m.Variant}' doppelt");
        }
        return cat;
    }
}

public sealed class BuildingModel
{
    public string Token { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Country { get; set; } = "";
    public float[] Min { get; set; } = [0, 0, 0];
    public float[] Max { get; set; } = [0, 0, 0];
    public string Model { get; set; } = "";
    /// <summary>Variante (aus der .pmd); Min/Max gelten für die in ihr sichtbaren Teile.</summary>
    public string Variant { get; set; } = "default";
    /// <summary>Looks des Modells (aus der .pmd); leer: <see cref="Look"/>.</summary>
    public List<string> Looks { get; set; } = [];
    public string Look { get; set; } = "default";
    public float SizeX => Max[0] - Min[0];
    public float SizeY => Max[1] - Min[1];
    public float SizeZ => Max[2] - Min[2];
    public bool LongIsX => SizeX >= SizeZ;
    public float Long => MathF.Max(SizeX, SizeZ);
    public float Short => MathF.Min(SizeX, SizeZ);
}

/// <summary>
/// Gebäude aus OSM als SCS-Modelle (Model-Items). Je Gebäude das Modell seiner Art (sonst einer
/// verwandten) samt Variante, dessen Grundfläche am besten passt: je Achse höchstens ±15 % skaliert, deutsche
/// Modelle bevorzugt, unter gleich guten Modellen und bei Variante und Look nach OSM-ID gestreut. Lange Hallen und Reihenhäuser werden aus
/// mehreren gleichen Modellen längs zusammengesetzt. Die Längsachse folgt dem OSM-Rechteck, die Vorderseite
/// (Katalog: front) zeigt zur nächsten Straße (Zwischenformat: street; sonst die nächste Fahrbahn der Karte).
/// Höhe: tiefster Geländepunkt unter dem Gebäude, am Hang angehoben, soweit der Sockel reicht.
/// Weggelassen: kein passendes Modell, Fahrbahn oder Prefab zu nah, Gelände darunter zu steil.
/// Aus: OSM2ETS_NO_BUILDINGS=1.
/// </summary>
internal static class OsmBuildings
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_BUILDINGS") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_BUILDING_DEBUG") == "1";
    public const float MaxScale = 1.15f;     // je Achse höchstens ±15 %
    /// <summary>Aufschlag je Land: Jedes passende deutsche Modell (Kosten aus der Skalierung höchstens
    /// 2 · ln 1,15 ≈ 0,28) schlägt jedes ausländische; danach Österreich, Schweiz, ohne Land, Benelux.</summary>
    static float CountryCost(string c) => c switch { "de" => 0f, "at" => 0.30f, "ch" => 0.32f, "-" or "" => 0.35f, "lux" or "be" or "nl" => 0.40f, _ => 0.45f };
    /// <summary>Aufschlag für eine verwandte Art – höher als jeder Länderaufschlag: lieber ein Wohnhaus aus
    /// Luxemburg als ein deutscher Wohnblock.</summary>
    public const float OtherKindCost = 0.5f;
    public const float VarietyCost = 0.15f;  // so viel schlechter darf ein Modell zur Abwechslung sein
    public const float RoadGap = 2f;         // Abstand zum Fahrbahnrand (Modellbreite)
    public const float BankDist = 20f;       // näher am Fahrbahnrand nur, wenn die Straße etwa auf
    public const float BankHeight = 2f;      //   Geländehöhe liegt (sonst steht das Haus in der Böschung)
    public const float PrefabGap = 8f;       // Abstand zu Prefab-Spurpunkten
    public const float DepotGap = 3f;        // Abstand zum Umriss eines Firmen-Depots (eigene Gebäude)
    public const float MaxBuried = 3f;       // so tief darf die Bergseite im Gelände stecken
    public const int MaxTiles = 8;
    public const int MaxRows = 4;
    /// <summary>Gewächshäuser: Module 9,3 m breit, 10 bzw. 21,7 m lang – Spannweiten und Längen echter Häuser
    /// schwanken stärker, und große Anlagen bestehen aus vielen Modulen. Der Bereich 0,7…1,45 ist mindestens
    /// ein Faktor 2: jede Breite/Länge lässt sich mit n Modulen treffen.</summary>
    public const float GreenhouseMinScale = 0.7f, GreenhouseMaxScale = 1.45f;
    public const int GreenhouseMaxTiles = 30, GreenhouseMaxRows = 16;
    static (float Min, float Max) ScaleRange(string kind) =>
        kind == "greenhouse" ? (GreenhouseMinScale, GreenhouseMaxScale) : (1 / MaxScale, MaxScale);
    static readonly HashSet<string> WideTileable = ["industrial", "retail", "commercial", "farm", "greenhouse"];
    static readonly HashSet<string> PathLike = ["footway", "path", "cycleway", "steps", "bridleway", "pedestrian", "track"];

    static readonly Dictionary<string, string[]> Related = new()
    {
        ["house"] = ["apartments"], ["apartments"] = ["commercial", "house"], ["garage"] = ["shed"],
        ["shed"] = ["garage"], ["farm"] = ["industrial", "house"], ["retail"] = ["commercial", "industrial"],
        ["commercial"] = ["apartments", "industrial"], ["industrial"] = ["commercial"], ["church"] = ["commercial"],
        ["silo"] = ["industrial"],
    };
    static readonly HashSet<string> Tileable = ["industrial", "farm", "retail", "garage", "house", "apartments", "commercial", "greenhouse"];

    public sealed record Result(int Placed, int Items, int Tiled, int NoModel, int OnRoad, int OnPrefab, int Steep,
                                Dictionary<string, int> ByKind, Dictionary<string, int> ByCountry, List<Pad> Pads);

    /// <summary>Eingeebnete Fläche unter einem Gebäude am Hang: Rechteck (Mitte, Längsrichtung U, halbe
    /// Länge/Breite) auf Höhe H.</summary>
    public sealed record Pad(Vector2 C, Vector2 U, float HalfL, float HalfW, float H);
    public const float MaxFlatten = 12f;     // bis zu diesem Höhenunterschied wird das Gelände eingeebnet
    public const float PadMargin = 2f;       // eben noch so weit um das Gebäude
    public const float PadBlend = 12f;       // danach Übergang ins Gelände auf dieser Breite

    /// <summary>Rasterhöhe mit eingeebneten Flächen: innen Padhöhe, außen linear zurück ins Gelände.</summary>
    public static Func<float, float, float, float> PadPost(List<Pad> pads, Func<float, float, float, float>? inner)
    {
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<Pad>>();
        foreach (var p in pads)
        {
            float r = MathF.Sqrt(p.HalfL * p.HalfL + p.HalfW * p.HalfW) + PadMargin + PadBlend;
            for (int gx = (int)MathF.Floor((p.C.X - r) / cell); gx <= (int)MathF.Floor((p.C.X + r) / cell); gx++)
                for (int gz = (int)MathF.Floor((p.C.Y - r) / cell); gz <= (int)MathF.Floor((p.C.Y + r) / cell); gz++)
                {
                    if (!grid.TryGetValue((gx, gz), out var l)) grid[(gx, gz)] = l = [];
                    l.Add(p);
                }
        }
        return (x, z, h) =>
        {
            if (grid.TryGetValue(((int)MathF.Floor(x / cell), (int)MathF.Floor(z / cell)), out var l))
            {
                // stärkster Einfluss gewinnt (nächstes Pad)
                float bestW = 0, bestH = h;
                foreach (var p in l)
                {
                    var d = new Vector2(x, z) - p.C;
                    float a = MathF.Abs(Vector2.Dot(d, p.U)) - p.HalfL - PadMargin;
                    float b = MathF.Abs(p.U.X * d.Y - p.U.Y * d.X) - p.HalfW - PadMargin;
                    float dist = MathF.Sqrt(MathF.Max(a, 0) * MathF.Max(a, 0) + MathF.Max(b, 0) * MathF.Max(b, 0));
                    float w = Math.Clamp(1 - dist / PadBlend, 0, 1);
                    if (w > bestW) { bestW = w; bestH = p.H; }
                }
                if (bestW > 0) h = h + (bestH - h) * bestW;
            }
            return inner is null ? h : inner(x, z, h);
        };
    }

    /// <summary>Tiles: Stücke längs, Rows: Reihen quer (nur Hallen, Läden, Büros, Höfe).</summary>
    public sealed record Choice(BuildingModel Model, int Tiles, float ScaleLong, float ScaleShort, float ScaleY, float Cost, int Rows = 1);

    /// <summary>Bestes Modell für ein Rechteck L × B (Höhe h oder null) der Art kind; null, wenn keins passt.</summary>
    public static Choice? Choose(BuildingCatalog cat, string kind, double length, double width, double? height, string seed)
    {
        var all = new List<Choice>();
        foreach (var (k, extra) in new[] { (kind, 0f) }.Concat((Related.GetValueOrDefault(kind) ?? []).Select(r => (r, OtherKindCost))))
        {
            var (smin, smax) = ScaleRange(k);
            bool gh = k == "greenhouse";
            foreach (var m in cat.Models.Where(m => m.Kind == k))
            {
                int n = 1;
                if (length > m.Long * smax && Tileable.Contains(k))
                    n = (int)Math.Ceiling(length / (m.Long * smax));
                if (n > (gh ? GreenhouseMaxTiles : MaxTiles)) continue;
                int w = 1;
                if (width > m.Short * smax && WideTileable.Contains(k) && WideTileable.Contains(kind))
                    w = (int)Math.Ceiling(width / (m.Short * smax));
                if (w > (gh ? GreenhouseMaxRows : MaxRows)) continue;
                float sl = (float)(length / n / m.Long), sw = (float)(width / w / m.Short);
                if (!In(sl, smin, smax) || !In(sw, smin, smax)) continue;
                // Höhe: aus OSM, sonst mit der Grundfläche – höchstens ±15 % (auch bei Gewächshäusern)
                float sy = height is double h ? Math.Clamp((float)(h / m.SizeY), 1 / MaxScale, MaxScale)
                                              : Math.Clamp(MathF.Sqrt(sl * sw), 1 / MaxScale, MaxScale);
                float cost = MathF.Abs(MathF.Log(sl)) + MathF.Abs(MathF.Log(sw)) + extra + (n * w - 1) * (gh ? 0.005f : 0.05f)
                           + CountryCost(m.Country)
                           + (height is double h2 ? 0.5f * MathF.Abs(MathF.Log((float)(h2 / m.SizeY))) : 0);
                all.Add(new Choice(m, n, sl, sw, sy, cost, w));
            }
        }
        if (all.Count == 0) return null;
        var top = all.MinBy(c => c.Cost)!;
        // zur Abwechslung fast gleich gute Modelle – aber keins aus einem weniger bevorzugten Land; erst das
        // Modell, dann die Variante, damit Modelle mit vielen Varianten nicht öfter drankommen
        var good = all.Where(c => c.Cost <= top.Cost + VarietyCost && CountryCost(c.Model.Country) <= CountryCost(top.Model.Country))
                      .GroupBy(c => c.Model.Token).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var pick = good[(int)(StableHash(seed) % (uint)good.Count)].OrderBy(c => c.Model.Variant, StringComparer.Ordinal).ToList();
        return pick[(int)(StableHash(seed + "/variant") % (uint)pick.Count)];
    }

    /// <summary>Look für ein Gebäude: nach OSM-ID gestreut, für alle Stücke eines Gebäudes gleich.</summary>
    public static string LookFor(BuildingModel m, string seed) =>
        m.Looks.Count == 0 ? m.Look : m.Looks[(int)(StableHash(seed + "/look") % (uint)m.Looks.Count)];

    static bool In(float s, float min, float max) => s >= min - 1e-4f && s <= max + 1e-4f;

    static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) { h ^= c; h *= 16777619; }
        return h;
    }

    /// <summary>Drehung, die die lokale −z-Achse auf <paramref name="d"/> legt (wie TruckLib-Knoten).</summary>
    public static Quaternion Facing(Vector2 d)
    {
        float yaw = MathF.Atan2(-d.Y, d.X) - MathF.PI / 2;
        return Quaternion.CreateFromYawPitchRoll(yaw, 0, 0);
    }

    public static Result Apply(Map map, IntermediateFile input, List<RoadEntry> roads,
                               IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, BuildingCatalog cat,
                               IReadOnlyList<Vector2> prefabLanes, Func<float, float, float>? terrain)
    {
        var byKind = new Dictionary<string, int>();
        var byCountry = new Dictionary<string, int>();
        int placed = 0, items = 0, tiled = 0, noModel = 0, onRoad = 0, onPrefab = 0, steep = 0;
        var pads = new List<Pad>();
        if (input.Buildings.Count == 0) return new(0, 0, 0, 0, 0, 0, 0, byKind, byCountry, pads);

        // Fahrbahnen (alle Straßen und Gleise) und Prefab-Spurpunkte in Raster
        const float cell = 50f;
        var segs = new Dictionary<(int, int), List<(Vector3 A, Vector3 B, float Half, bool Path)>>();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st) || r.Points.Count < 2) continue;
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                var s = st[Math.Min(i, st.Length - 1)];
                var a = MapWriter.ToVector(r.Points[i]); var b = MapWriter.ToVector(r.Points[i + 1]);
                float half = s.Width / 2 + MathF.Abs(s.ModelCenter) + MathF.Abs(s.Offset);
                // Fuß-, Rad- und Feldwege führen in OSM oft dicht an der Hauswand entlang: dort zählt nur, dass
                // die Wegachse nicht durchs Gebäude läuft (die Wegbreite der Karte ist meist breiter als real)
                var run = r.Runs.FirstOrDefault(u => u.From <= i && i < u.To);
                var hw = run?.Highway ?? "";
                // asphaltierte Feldwege sind als richtige Straße gebaut (ger3): volle Breite
                if (PathLike.Contains(hw) && !(hw == "track" && run is not null && !Junctions.IsDirtTrack(run))) half = 0.5f - RoadGap;
                // Drive-in: führt in OSM dicht am Gebäude entlang (Schalterfenster) – nur die Achse darf nicht hindurch
                else if (run?.Service == "drive-through") half = 0.5f - RoadGap;
                // Service-Wege sind in der Karte breiter als meist real (ger3 6 m, Zufahrten oft 3–4 m): 2 m halbe Breite
                else if (hw == "service") half = MathF.Min(half, 2f);
                bool pathAxis = half < 0;   // nur die Achse zählt (Fuß-/Feldweg, Drive-in)
                float pad = MathF.Max(half, 0) + BankDist;
                for (int gx = (int)MathF.Floor((MathF.Min(a.X, b.X) - pad) / cell); gx <= (int)MathF.Floor((MathF.Max(a.X, b.X) + pad) / cell); gx++)
                    for (int gz = (int)MathF.Floor((MathF.Min(a.Z, b.Z) - pad) / cell); gz <= (int)MathF.Floor((MathF.Max(a.Z, b.Z) + pad) / cell); gz++)
                    {
                        if (!segs.TryGetValue((gx, gz), out var l)) segs[(gx, gz)] = l = [];
                        l.Add((a, b, half, pathAxis));
                    }
            }
        }
        var lanes = new Dictionary<(int, int), List<Vector2>>();
        foreach (var p in prefabLanes)
        {
            var key = ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell));
            if (!lanes.TryGetValue(key, out var l)) lanes[key] = l = [];
            l.Add(p);
        }
        // Prefab-Flächen (Kreis um die Knoten)
        var prefabDisks = map.MapItems.Values.OfType<Prefab>().Select(pf =>
        {
            var c = pf.Nodes.Aggregate(Vector2.Zero, (s, n) => s + new Vector2(n.Position.X, n.Position.Z)) / pf.Nodes.Count;
            float rad = pf.Nodes.Max(n => Vector2.Distance(c, new Vector2(n.Position.X, n.Position.Z)));
            return (C: c, R: rad);
        }).ToList();

        // nächster Fahrbahnpunkt: (Abstand zum Rand, Punkt, Höhe der Fahrbahn)
        (float Edge, Vector2 P, float Y) Nearest(Vector2 q, bool paths = true)
        {
            (float, Vector2, float) best = (float.PositiveInfinity, q, float.NaN);
            if (!segs.TryGetValue(((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell)), out var l)) return best;
            foreach (var (a, b, half, pathAxis) in l)
            {
                if (pathAxis && !paths) continue;
                var a2 = new Vector2(a.X, a.Z); var ab = new Vector2(b.X, b.Z) - a2;
                float l2 = ab.LengthSquared();
                float t = l2 < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(q - a2, ab) / l2, 0, 1);
                var p = a2 + t * ab;
                float e = Vector2.Distance(q, p) - half;
                if (e < best.Item1) best = (e, p, a.Y + t * (b.Y - a.Y));
            }
            return best;
        }
        bool NearLane(Vector2 q)
        {
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if (lanes.TryGetValue(((int)MathF.Floor(q.X / cell) + dx, (int)MathF.Floor(q.Y / cell) + dz), out var l))
                        foreach (var p in l)
                            if (Vector2.DistanceSquared(p, q) < PrefabGap * PrefabGap) return true;
            return false;
        }

        foreach (var b in input.Buildings)
        {
            var center = new Vector2((float)b.Center[0], (float)b.Center[1]);
            double? h = b.Height ?? (b.Levels is double lv ? lv * 3.0 + 2.0 : null);
            var ch = Choose(cat, b.Kind, b.Length, b.Width, h, b.Osm);
            if (ch is null) { noModel++; if (Debug) Console.Error.WriteLine($"BNOMODEL {b.Kind} {b.Length:0.0} {b.Width:0.0} {b.Osm}"); continue; }
            var m = ch.Model;
            float ang = (float)(b.Angle * Math.PI / 180);
            var u = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            var nrm = new Vector2(-u.Y, u.X);
            // Vorderseite zur nächsten Straße: aus OSM (auch Straßen außerhalb der Karte), sonst die nächste
            // Fahrbahn der Karte
            var near = Nearest(center);
            var toRoad = b.Street is { Length: 2 } st ? new Vector2((float)st[0], (float)st[1])
                       : float.IsFinite(near.Edge) ? near.P - center : nrm;
            var axis = m.LongIsX ? nrm : u;   // Richtung der lokalen z-Achse in der Welt (bis aufs Vorzeichen)
            var front = Vector2.Dot(axis, toRoad) >= 0 ? axis : -axis;
            var negZ = cat.Front == "-z" ? front : -front;
            var rot = Facing(negZ);
            float sx = m.LongIsX ? ch.ScaleLong : ch.ScaleShort, sz = m.LongIsX ? ch.ScaleShort : ch.ScaleLong;
            var scale = new Vector3(sx, ch.ScaleY, sz);
            float tileLen = (float)(b.Length / ch.Tiles);
            // Lage prüfen: je Kachel Ecken, Kantenmitten und Mitte
            var tiles = new List<(Vector2 C, float H)>();
            bool skip = false;
            float hmin = float.PositiveInfinity, hmax = float.NegativeInfinity;
            float rowW = (float)(b.Width / ch.Rows);
            for (int k = 0; k < ch.Tiles * ch.Rows && !skip; k++)
            {
                int i = k % ch.Tiles, j = k / ch.Tiles;
                var tc = center + u * (float)((i + 0.5) * tileLen - b.Length / 2) + nrm * ((j + 0.5f) * rowW - (float)b.Width / 2);
                foreach (var (fl, fw) in new[] { (0f, 0f), (-0.5f, -0.5f), (0.5f, -0.5f), (0.5f, 0.5f), (-0.5f, 0.5f), (0f, -0.5f), (0f, 0.5f), (-0.5f, 0f), (0.5f, 0f) })
                {
                    var q = tc + u * (fl * tileLen) + nrm * (fw * rowW);
                    // Wege, bei denen nur die Achse zählt, dürfen den Rand streifen (Modell oft etwas größer als OSM)
                    bool outline = MathF.Abs(fl) == 0.5f && i is var _ && (i == 0 || i == ch.Tiles - 1) || MathF.Abs(fw) == 0.5f && (j == 0 || j == ch.Rows - 1);
                    var nq = Nearest(q, paths: !outline);
                    float hq = terrain?.Invoke(q.X, q.Y) ?? float.NaN;
                    if (float.IsNaN(hq)) hq = float.IsNaN(nq.Y) ? 0 : nq.Y;
                    if (nq.Edge < RoadGap || (nq.Edge < BankDist && MathF.Abs(nq.Y - hq) > BankHeight)) { onRoad++; skip = true; if (Debug) Console.Error.WriteLine($"BROAD {b.Kind} {b.Osm} q {q} p {nq.P} rand {nq.Edge:0.0} m, Höhe Fahrbahn−Gelände {nq.Y - hq:0.0} m"); break; }
                    if (NearLane(q) || prefabDisks.Any(d => Vector2.DistanceSquared(d.C, q) < d.R * d.R) || Junctions.InDepot(q, DepotGap)) { onPrefab++; skip = true; if (Debug) Console.Error.WriteLine($"BPREFAB {b.Kind} {b.Osm}"); break; }
                    hmin = MathF.Min(hmin, hq); hmax = MathF.Max(hmax, hq);
                }
                tiles.Add((tc, 0));
            }
            if (skip) continue;
            if (Debug) Console.Error.WriteLine($"BTILT {hmax - hmin:0.00} {b.Kind} {m.Min[1]:0.00} {b.Osm}");
            // Hanglage: das Modell so weit anheben, wie sein Sockel unter y = 0 reicht (höchstens um den
            // halben Höhenunterschied) – die Talseite steht dann auf dem Sockel, die Bergseite steckt
            // um den Rest im Gelände
            float lift = MathF.Min((hmax - hmin) / 2, MathF.Max(0, -m.Min[1] * ch.ScaleY));
            float baseY = hmin + lift;
            bool flatten = hmax - hmin - lift > MaxBuried;
            if (flatten && hmax - hmin <= MaxFlatten)
            {
                // zu steil zum Hineinstellen: Gelände unter dem Gebäude einebnen (Mitte zwischen Berg und Tal)
                baseY = (hmin + hmax) / 2;
                pads.Add(new Pad(center, u, (float)b.Length / 2, (float)b.Width / 2, baseY));
                flatten = false;
            }
            if (flatten) { steep++; if (Debug) Console.Error.WriteLine($"BSTEEP {b.Kind} {b.Osm} {hmax - hmin:0.0} m"); continue; }
            var cLocal = new Vector3((m.Min[0] + m.Max[0]) / 2 * sx, 0, (m.Min[2] + m.Max[2]) / 2 * sz);
            var off = Vector3.Transform(cLocal, rot);
            var look = LookFor(m, b.Osm);
            foreach (var (tc, _) in tiles)
            {
                var pos = new Vector3(tc.X - off.X, baseY - 0.1f, tc.Y - off.Z);
                var item = Model.Add(map, pos, m.Token, m.Variant, look);
                item.Node.Rotation = rot;
                item.Scale = scale;
                Kdop.ModelBoxes[item] = (new Vector3(m.Min[0], m.Min[1], m.Min[2]), new Vector3(m.Max[0], m.Max[1], m.Max[2]));
                item.ViewDistance = (ushort)(b.Length > 25 || m.SizeY * ch.ScaleY > 15 ? 900 : 600);
                items++;
            }
            placed++;
            if (ch.Tiles * ch.Rows > 1) tiled++;
            byKind[m.Kind] = byKind.GetValueOrDefault(m.Kind) + 1;
            byCountry[m.Country] = byCountry.GetValueOrDefault(m.Country) + 1;
        }
        return new(placed, items, tiled, noModel, onRoad, onPrefab, steep, byKind, byCountry, pads);
    }
}
