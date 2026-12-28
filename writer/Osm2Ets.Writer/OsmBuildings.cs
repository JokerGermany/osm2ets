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
    /// <summary>Kleine Häuser, Garagen und Schuppen, für die so nichts passt: im zweiten Anlauf bis auf dieses Maß verkleinert bzw. vergrößert.</summary>
    public const float SmallMinScale = 0.72f, SmallMaxScale = 1.25f;
    /// <summary>Ein kleineres Gebäude entfällt, wenn ein vor der Straße gewichenes mehr als diesen Anteil von ihm überdeckt.</summary>
    const float HiddenShare = 0.4f;
    /// <summary>So viel seiner Grundfläche darf ein Gebäude, das der Straße weicht, in Nachbarhäusern stehen.</summary>
    const float BesideShare = 0.25f;
    static readonly HashSet<string> SmallKinds = ["house", "garage", "shed"];
    /// <summary>Aufschlag je Land: Jedes passende deutsche Modell (Kosten aus der Skalierung höchstens
    /// 2 · ln 1,15 ≈ 0,28) schlägt jedes ausländische; danach Österreich, Schweiz, ohne Land, Benelux.</summary>
    static float CountryCost(string c) => c switch { "de" => 0f, "at" => 0.30f, "ch" => 0.32f, "-" or "" => 0.35f, "lux" or "be" or "nl" => 0.40f, _ => 0.45f };
    /// <summary>Aufschlag für eine verwandte Art – höher als jeder Länderaufschlag: lieber ein Wohnhaus aus
    /// Luxemburg als ein deutscher Wohnblock.</summary>
    public const float OtherKindCost = 0.5f;
    public const float VarietyCost = 0.15f;  // so viel schlechter darf ein Modell zur Abwechslung sein
    /// <summary>Abstand (m) eines Fußwegs (Achse) von der Gebäudewand: Modell etwas größer als OSM + halbe Wegbreite.</summary>
    public const float PathWallGap = 1.3f;
    /// <summary>Fuß-, Rad- und Reitwege, die über ein Gebäude laufen oder an der Wand kleben, neben die Wand legen: das Gebäude hat Vorrang.
    /// Das ganze Stück im Gebäude rückt quer zu seiner Richtung auf die Seite mit dem kürzeren Weg hinaus. Wegenden im Gebäude (Eingang)
    /// bleiben. Gibt die Zahl der Stücke zurück.</summary>
    public static int PathsOffBuildings(List<RoadEntry> roads, List<BuildingEntry> buildings)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_PATH_WALLS") == "1") return 0;
        var paths = roads.Where(r => r.Runs.Any(Overlaps.IsFoot)).Select(r => (R: r, Lo: new Vector2((float)r.Points.Min(p => p[0]), (float)r.Points.Min(p => p[2])), Hi: new Vector2((float)r.Points.Max(p => p[0]), (float)r.Points.Max(p => p[2])))).ToList();
        if (paths.Count == 0) return 0;
        int moved = 0;
        foreach (var b in buildings)
        {
            if (b.Area < 60) continue;
            var c = new Vector2((float)b.Center[0], (float)b.Center[1]);
            float ang = (float)(b.Angle * Math.PI / 180);
            var u = new Vector2(MathF.Cos(ang), MathF.Sin(ang)); var n = new Vector2(-u.Y, u.X);
            float hl = (float)b.Length / 2 + PathWallGap, hw = (float)b.Width / 2 + PathWallGap, reach = MathF.Sqrt(hl * hl + hw * hw);
            Vector2 Own(double[] p) { var d = new Vector2((float)p[0], (float)p[2]) - c; return new(Vector2.Dot(d, u), Vector2.Dot(d, n)); }
            foreach (var (r, lo, hi) in paths)
            {
                if (lo.X > c.X + reach || hi.X < c.X - reach || lo.Y > c.Y + reach || hi.Y < c.Y - reach) continue;
                bool Foot(int seg) => seg >= 0 && seg < r.Points.Count - 1 && (r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? r.Runs[^1]) is { Bridge: false, Tunnel: false } x && Overlaps.IsFoot(x);
                // dichte Punkte, wo der Weg durch das Rechteck läuft: Er schneidet oft nur eine Ecke
                for (int i = 0; i + 1 < r.Points.Count; i++)
                {
                    if (!Foot(i) || !Clips(Own(r.Points[i]), Own(r.Points[i + 1]), hl, hw)) continue;
                    var (p, q) = (r.Points[i], r.Points[i + 1]); int parts = (int)MathF.Ceiling(Vector2.Distance(Own(p), Own(q)) / PathStep);
                    if (parts < 2) continue;
                    r.Points.InsertRange(i + 1, Enumerable.Range(1, parts - 1).Select(k => new double[] { p[0] + (q[0] - p[0]) * k / parts, p[1] + (q[1] - p[1]) * k / parts, p[2] + (q[2] - p[2]) * k / parts }));
                    foreach (var x in r.Runs) { if (x.From > i) x.From += parts - 1; if (x.To > i) x.To += parts - 1; }
                    i += parts - 1;
                }
                bool In(int i) { var v = Own(r.Points[i]); return MathF.Abs(v.X) < hl - 0.01f && MathF.Abs(v.Y) < hw - 0.01f; }
                for (int i = 1; i < r.Points.Count - 1; i++)
                {
                    if (!In(i)) continue;
                    int e = i; while (e + 1 < r.Points.Count && In(e + 1)) e++;
                    int first = In(i - 1) ? i - 1 : i;
                    // Anfang oder Ende im Gebäude (Eingang) oder ein Stück, das kein Fußweg ist: bleibt
                    if (first == 0 && In(0) || e == r.Points.Count - 1 || !Enumerable.Range(i - 1, e - i + 2).All(Foot)) { i = e; continue; }
                    Vector2 from = Own(r.Points[i - 1]), to = Own(r.Points[e + 1]), t = to - from;
                    if (t.LengthSquared() < 0.01f) { i = e; continue; }
                    var m = Vector2.Normalize(new Vector2(-t.Y, t.X));
                    // Weg (m) aus dem Rechteck hinaus in Richtung d
                    float Out(Vector2 v, Vector2 d) => MathF.Min(MathF.Abs(d.X) < 1e-4f ? float.MaxValue : (MathF.CopySign(hl, d.X) - v.X) / d.X, MathF.Abs(d.Y) < 1e-4f ? float.MaxValue : (MathF.CopySign(hw, d.Y) - v.Y) / d.Y);
                    var part = Enumerable.Range(i, e - i + 1).ToList();
                    if (part.Max(k => Out(Own(r.Points[k]), -m)) < part.Max(k => Out(Own(r.Points[k]), m))) m = -m;
                    // so weit in Richtung m, dass der Punkt gap m von der Wand entfernt ist (um die Hausecke rund)
                    void Push(int k, float gap)
                    {
                        var v = Own(r.Points[k]); float Wall(float s) => RectDistance(v + m * s, v + m * s, hl - PathWallGap, hw - PathWallGap);
                        if (Wall(0) >= gap - 0.01f) return;
                        float lo = 0, hi = Out(v, m) + PathRound + 1; for (int q = 0; q < 20; q++) { float half = (lo + hi) / 2; if (Wall(half) < gap) lo = half; else hi = half; }
                        v += m * hi; var w = c + u * v.X + n * v.Y;
                        r.Points[k][0] = w.X; r.Points[k][2] = w.Y;
                    }
                    // erst etwas weiter weg, dann die Knicke auf die Punkte daneben verteilen, ohne wieder an die Wand zu geraten
                    foreach (int k in part) Push(k, PathWallGap + PathRound);
                    int k0 = i, k1 = e;
                    while (k0 > i - 3 && k0 > 1 && Foot(k0 - 2)) k0--;
                    while (k1 < e + 3 && k1 < r.Points.Count - 2 && Foot(k1 + 1)) k1++;
                    for (int round = 0; round < 4; round++)
                        for (int k = k0; k <= k1; k++)
                        {
                            foreach (int x in new[] { 0, 2 }) r.Points[k][x] = r.Points[k][x] / 2 + (r.Points[k - 1][x] + r.Points[k + 1][x]) / 4;
                            Push(k, PathWallGap);
                        }
                    moved++; i = e;
                }
            }
        }
        return moved;
    }
    /// <summary>Punktabstand (m) eines Fußwegs, der um ein Gebäude herumgelegt wird.</summary>
    const float PathStep = 3f;
    /// <summary>So viel (m) weiter holt er vor dem Glätten aus.</summary>
    const float PathRound = 1.2f;
    /// <summary>Größte Verschiebung (m) eines Gebäudes, das sonst auf einer Fahrbahn läge; bis <see cref="NearShift"/> m wird es
    /// verschoben, bevor es an der Seite zur Straße gekürzt wird (höchstens auf <see cref="CutKeep"/> seiner Fläche, dann mit einem
    /// Modell, das dazu passt): Das OSM-Rechteck eines Gebäudes mit Winkel oder Innenhof reicht oft über eine Straße.
    /// Findet sich gar kein Platz, darf es bis <see cref="FarShift"/> m weit rücken.</summary>
    public const float MaxShift = 6f, NearShift = 3f, FarShift = 8f, CutKeep = 0.55f;
    public static int Shifted, Shrunk, Cut;
    /// <summary>Anteile, um die ein Rechteck an seinen vier Seiten (Länge vorn/hinten, Breite links/rechts) gekürzt wird – höchstens an
    /// zweien, die größte bleibende Fläche zuerst.</summary>
    static readonly List<(float L0, float L1, float W0, float W1, float Keep)> CutSet = CutsBySize(2, CutKeep), DealerCuts = CutsBySize(4, 0.4f);
    static List<(float, float, float, float, float)> CutsBySize(int sides, float least)
    {
        var v = Enumerable.Range(0, 10).Select(k => k * 0.05f).ToArray();
        return [.. from a in v from b in v from c in v from d in v
                   where new[] { a, b, c, d }.Count(x => x > 0) is var k && k >= 1 && k <= sides
                   let keep = (1 - a - b) * (1 - c - d)
                   where keep >= least
                   orderby keep descending
                   select (a, b, c, d, keep)];
    }

    /// <summary>Abstand (m) einer Strecke zum Rechteck [−hl, hl] × [−hw, hw]; 0, wenn sie es schneidet.</summary>
    internal static float RectDistance(Vector2 p, Vector2 q, float hl, float hw)
    {
        if (Clips(p, q, hl, hw)) return 0;
        static float ToRect(Vector2 v, float hl, float hw) => new Vector2(MathF.Max(MathF.Abs(v.X) - hl, 0), MathF.Max(MathF.Abs(v.Y) - hw, 0)).Length();
        float d = MathF.Min(ToRect(p, hl, hw), ToRect(q, hl, hw)); var pq = q - p; float l2 = pq.LengthSquared();
        foreach (var c in new Vector2[] { new(hl, hw), new(-hl, hw), new(-hl, -hw), new(hl, -hw) })
            d = MathF.Min(d, Vector2.Distance(c, p + pq * (l2 < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(c - p, pq) / l2, 0, 1))));
        return d;
    }

    /// <summary>Läuft die Strecke durch das Rechteck [−hl, hl] × [−hw, hw] (Liang-Barsky)?</summary>
    static bool Clips(Vector2 p, Vector2 q, float hl, float hw)
    {
        float t0 = 0, t1 = 1; var d = q - p;
        foreach (var (pp, qq) in new[] { (-d.X, p.X + hl), (d.X, hl - p.X), (-d.Y, p.Y + hw), (d.Y, hw - p.Y) })
        {
            if (MathF.Abs(pp) < 1e-9f) { if (qq < 0) return false; continue; }
            float t = qq / pp;
            if (pp < 0) t0 = MathF.Max(t0, t); else t1 = MathF.Min(t1, t);
            if (t0 > t1) return false;
        }
        return true;
    }

    static List<Vector2> Corners(Vector2 c, Vector2 u, float l, float w)
    {
        var n = new Vector2(-u.Y, u.X);
        return [c - u * (l / 2) - n * (w / 2), c + u * (l / 2) - n * (w / 2), c + u * (l / 2) + n * (w / 2), c - u * (l / 2) + n * (w / 2)];
    }

    /// <summary>Fläche (m²), auf der ein Viereck im OSM-Rechteck eines Gebäudes liegt (an dessen vier Seiten abgeschnitten).</summary>
    internal static float Overlap(List<Vector2> poly, BuildingEntry o)
    {
        float a = (float)(o.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var n = new Vector2(-u.Y, u.X); var c = new Vector2((float)o.Center[0], (float)o.Center[1]);
        foreach (var (dir, max) in new[] { (u, (float)o.Length / 2), (-u, (float)o.Length / 2), (n, (float)o.Width / 2), (-n, (float)o.Width / 2) })
        {
            var next = new List<Vector2>();
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                float dp = Vector2.Dot(p - c, dir) - max, dq = Vector2.Dot(q - c, dir) - max;
                if (dp <= 0) next.Add(p);
                if (dp < 0 && dq > 0 || dp > 0 && dq < 0) next.Add(p + (q - p) * (dp / (dp - dq)));
            }
            poly = next;
            if (poly.Count < 3) return 0;
        }
        float s = 0;
        for (int i = 0; i < poly.Count; i++) { var p = poly[i] - c; var q = poly[(i + 1) % poly.Count] - c; s += p.X * q.Y - p.Y * q.X; }
        return MathF.Abs(s) / 2;
    }

    /// <summary>Große Gebäude (ab <see cref="DepotCutArea"/> m²), die ein Depot zum Teil überdeckt: Es ersetzt nur den Teil, auf dem es
    /// steht. Der Rest bleibt als ein bis drei Rechtecke daneben stehen, mit <see cref="DepotGap"/> m Abstand, jedes mindestens
    /// <see cref="DepotCutSide"/> m breit und <see cref="DepotCutRest"/> m² groß. Gibt die Zahl der gekürzten Gebäude zurück.</summary>
    public static int CutByDepots(List<BuildingEntry> buildings, IEnumerable<IReadOnlyList<Vector2>> depots)
    {
        int n = 0;
        foreach (var zone in depots.Where(z => z.Count >= 3))
        {
            var c = zone.Aggregate(Vector2.Zero, (s, v) => s + v) / zone.Count; float r = zone.Max(v => Vector2.Distance(v, c));
            foreach (var b in buildings.ToList())
            {
                if (b.Area < DepotCutArea) continue;
                float ang = (float)(b.Angle * Math.PI / 180), hl = (float)b.Length / 2, hw = (float)b.Width / 2;
                Vector2 m = new((float)b.Center[0], (float)b.Center[1]), u = new(MathF.Cos(ang), MathF.Sin(ang)), v = new(-u.Y, u.X);
                if (Vector2.Distance(m, c) > r + hl + hw) continue;
                // Umriss des Depots im System des Gebäudes, an dessen Rechteck abgeschnitten
                var clip = ClipToRect([.. zone.Select(q => new Vector2(Vector2.Dot(q - m, u), Vector2.Dot(q - m, v)))], hl, hw);
                if (clip.Count < 3) continue;
                const float gap = DepotGap + 0.5f;
                float a0 = MathF.Max(-hl, clip.Min(q => q.X) - gap), a1 = MathF.Min(hl, clip.Max(q => q.X) + gap),
                      b0 = MathF.Max(-hw, clip.Min(q => q.Y) - gap), b1 = MathF.Min(hw, clip.Max(q => q.Y) + gap);
                static float Size((float X0, float X1, float Y0, float Y1) q) => MathF.Max(0, q.X1 - q.X0) * MathF.Max(0, q.Y1 - q.Y0);
                static bool Useful((float X0, float X1, float Y0, float Y1) q) => q.X1 - q.X0 >= DepotCutSide && q.Y1 - q.Y0 >= DepotCutSide && Size(q) >= DepotCutRest;
                // die Stücke vor und hinter dem Depot über die ganze Breite, die neben ihm dazwischen – oder umgekehrt
                var rest = new[]
                {
                    new[] { (-hl, a0, -hw, hw), (a1, hl, -hw, hw), (a0, a1, -hw, b0), (a0, a1, b1, hw) },
                    [(-hl, hl, -hw, b0), (-hl, hl, b1, hw), (-hl, a0, b0, b1), (a1, hl, b0, b1)],
                }.Select(q => q.Where(Useful).ToList()).MaxBy(q => q.Sum(Size))!;
                int at = buildings.IndexOf(b); buildings.RemoveAt(at); n++;
                for (int k = 0; k < rest.Count; k++)
                {
                    var (x0, x1, y0, y1) = rest[k]; var mid = m + u * ((x0 + x1) / 2) + v * ((y0 + y1) / 2); bool turn = y1 - y0 > x1 - x0;
                    buildings.Insert(at + k, new BuildingEntry
                    {
                        Osm = $"{b.Osm}d{k}", Building = b.Building, Kind = b.Kind, Landuse = b.Landuse, Center = [mid.X, mid.Y],
                        Length = MathF.Max(x1 - x0, y1 - y0), Width = MathF.Min(x1 - x0, y1 - y0), Angle = turn ? (b.Angle > 0 ? b.Angle - 90 : b.Angle + 90) : b.Angle,
                        Area = Size(rest[k]) * b.Fill, Fill = b.Fill, Height = b.Height, Levels = b.Levels, Street = b.Street,
                    });
                }
            }
        }
        return n;
    }
    public const float DepotCutArea = 800f, DepotCutSide = 10f, DepotCutRest = 250f;

    /// <summary>Vieleck am Rechteck [−hl, hl] × [−hw, hw] abschneiden.</summary>
    static List<Vector2> ClipToRect(List<Vector2> poly, float hl, float hw)
    {
        foreach (var (dir, max) in new[] { (Vector2.UnitX, hl), (-Vector2.UnitX, hl), (Vector2.UnitY, hw), (-Vector2.UnitY, hw) })
        {
            var next = new List<Vector2>();
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                float dp = Vector2.Dot(p, dir) - max, dq = Vector2.Dot(q, dir) - max;
                if (dp <= 0) next.Add(p);
                if (dp < 0 && dq > 0 || dp > 0 && dq < 0) next.Add(p + (q - p) * (dp / (dp - dq)));
            }
            poly = next;
            if (poly.Count < 3) break;
        }
        return poly;
    }

    static IEnumerable<Vector2> ShiftsFor(Vector2 u, Vector2 nrm)
    {
        // Raster aus Quer- und Längsverschiebungen (1 m), nach Weite geordnet
        var l = new List<(float D, Vector2 V)>();
        for (int a = -(int)FarShift; a <= FarShift; a++)
            for (int b = -(int)FarShift; b <= FarShift; b++)
                if (a * a + b * b <= FarShift * FarShift) l.Add((a * a + b * b, nrm * a + u * b));
        return l.OrderBy(x => x.D).Select(x => x.V);
    }
    public const float RoadGap = 2f;         // Abstand zum Fahrbahnrand (Modellbreite)
    /// <summary>Liegt die Straße um mehr als <see cref="BankHeight"/> m über oder unter dem Gelände am Haus, hält es Abstand (m) zu
    /// ihrer Böschung: ebener Streifen neben der Fahrbahn, dann 1 : 1,5; höchstens <see cref="BankDist"/> m vom Fahrbahnrand.</summary>
    public const float BankDist = 20f, BankHeight = 2f, BankFlat = 6f, BankRun = 1.5f;
    static bool InBank(float edge, float dh) => MathF.Abs(dh) > BankHeight && edge < MathF.Min(BankDist, BankFlat + BankRun * MathF.Abs(dh));
    /// <summary>Abstand (m) zu den Spurpunkten der Anschlussstellen (Seitenstreifen); an Kreuzungen wie neben Straßen
    /// <see cref="RoadGap"/> zur Fläche (<see cref="PrefabFootprint.SurfaceReach"/> neben den Spurmitten).</summary>
    public const float PrefabGap = 8f;
    /// <summary>WC-Haus (Rastplatz) zur Spurmitte eines Prefabs: es steht dicht an den schmalen Gabeln der Fahrgassen (halbe
    /// Fahrbahn 3,25 m und 2 m Abstand).</summary>
    public const float ToiletsGap = 5.25f;
    /// <summary>Gesetzte Gebäude je OSM-Kennung: Rechteck des Modells.</summary>
    public static readonly Dictionary<string, (Yards.Box Area, float Y)> Boxes = [];
    /// <summary>Größere Gebäude ohne Platz neben Fahrbahn ("road") oder Prefab ("prefab").</summary>
    public static readonly List<(BuildingEntry B, string Why)> Squeezed = [];
    /// <summary>Ab dieser Grundfläche (m²) geht ein Gebäude der Einmündung eines Wegs vor, den man nur sieht.</summary>
    public const double YieldArea = 200;

    /// <summary>Einmündungen, deren Prefab einem größeren Gebäude den Platz nimmt und deren einmündende Wege man nur sieht: Dort endet der Weg
    /// besser am Fahrbahnrand (<see cref="Junctions.Yielding"/>), das Gebäude steht. Bei <c>road</c> zählt der Weg, der über das Gebäude läuft –
    /// der Arm des Prefabs rückt ihn von seiner Linie dorthin.</summary>
    public static HashSet<long> YieldsFor(List<Junctions.Plan> plans, List<RoadEntry> roads)
    {
        static bool Sight(Junctions.Arm a) => a.Road.Role == MappingConfig.VisibleRole;
        var res = new HashSet<long>(); if (Squeezed.Count == 0) return res;
        var open = plans.Where(p => p.OsmNode > 0 && !Junctions.IsGravel(p.Def) && p.Arms.Count(a => !Sight(a)) >= 2 && p.Arms.Any(Sight)).ToList();
        foreach (var (b, why) in Squeezed)
            if (roads.Any(r => r.Role != MappingConfig.VisibleRole && r.Points.Count > 1 && Over(r, b, -3))) continue;   // eine befahrbare Straße läuft durch: hilft nichts
            else if (why == "prefab")
                res.UnionWith(open.Where(p => p.NodePos.Any(q => InRect(b, new(q.X, q.Z), YieldNear))).Select(p => p.OsmNode));
            else
            {
                var on = roads.Where(r => r.Role == MappingConfig.VisibleRole && r.Points.Count > 1 && Over(r, b, 0)).ToHashSet();
                res.UnionWith(open.Where(p => p.Arms.Any(a => Sight(a) && on.Contains(a.Road))).Select(p => p.OsmNode));
            }
        return res;
        static bool Over(RoadEntry r, BuildingEntry b, float margin)
        {
            float len = (float)Interchanges.ArcLengthOf(r);
            for (float s = 0; s <= len; s += 1) if (InRect(b, Junctions.PointAlong(r, true, s), margin)) return true;
            return false;
        }
    }
    public const float YieldNear = 8f;
    /// <summary>Gesetzte WC-Häuser: Mitte, Richtung der Vorderseite, halbe Tiefe und Breite (für <see cref="RestParking"/>).</summary>
    public static readonly List<(Vector2 C, Vector2 Front, float HalfDepth, float HalfWidth)> Toilets = [];
    public const float DepotGap = 3f;        // Abstand zum Umriss eines Firmen-Depots (eigene Gebäude)
    /// <summary>Sichtweite (m) der Kirchen, deren Türme man von weitem sieht.</summary>
    public const int ChurchView = 1500;
    public const float MaxBuried = 3f;       // so tief darf die Bergseite im Gelände stecken
    public const int MaxTiles = 8;
    public const int MaxRows = 4;
    /// <summary>Gewächshäuser: Module 9,3 m breit, 10 bzw. 21,7 m lang – Spannweiten und Längen echter Häuser
    /// schwanken stärker, und große Anlagen bestehen aus vielen Modulen. Der Bereich 0,7…1,45 ist mindestens
    /// ein Faktor 2: jede Breite/Länge lässt sich mit n Modulen treffen.</summary>
    public const float GreenhouseMinScale = 0.7f, GreenhouseMaxScale = 1.45f;
    public const int GreenhouseMaxTiles = 30, GreenhouseMaxRows = 16;
    /// <summary>Kirchen: Es gibt nur wenige Modelle, und die Seitenschiffe, Sakristeien und Anbauten im Umriss haben sie nicht. Lieber eine
    /// etwas andere Größe als keine: so weit gestreckt, und der Umriss darf noch so viel größer sein.</summary>
    public const float ChurchMinScale = 0.75f, ChurchMaxScale = 1.4f, ChurchSpare = 1.5f;
    static (float Min, float Max) ScaleRange(string kind) => kind switch
    {
        "greenhouse" => (GreenhouseMinScale, GreenhouseMaxScale), "church" => (ChurchMinScale, ChurchMaxScale), _ => (1 / MaxScale, MaxScale),
    };
    static readonly HashSet<string> WideTileable = ["industrial", "retail", "commercial", "farm", "greenhouse"];
    static readonly HashSet<string> PathLike = ["footway", "path", "cycleway", "steps", "bridleway", "pedestrian", "track"];

    static readonly Dictionary<string, string[]> Related = new()
    {
        ["house"] = ["apartments"], ["apartments"] = ["commercial", "house"], ["garage"] = ["shed"],
        ["shed"] = ["garage"], ["farm"] = ["industrial", "house"], ["retail"] = ["commercial", "industrial"],
        ["commercial"] = ["apartments", "industrial"], ["industrial"] = ["commercial"], ["church"] = ["commercial"],
        ["silo"] = ["industrial"], ["toilets"] = ["shed", "commercial"],
    };
    static readonly HashSet<string> Tileable = ["industrial", "farm", "retail", "garage", "house", "apartments", "commercial", "greenhouse"];

    public sealed record Result(int Placed, int Items, int Tiled, int NoModel, int OnRoad, int OnPrefab, int Steep,
                                Dictionary<string, int> ByKind, Dictionary<string, int> ByCountry, List<Pad> Pads, int Markets = 0);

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

    /// <summary>Übliche Höhe (m) je Art, wenn OSM weder height noch building:levels nennt. Ab dem 1,4-Fachen ist ein Modell im Nachteil,
    /// ab dem Doppelten scheidet es aus: Zu 28 × 28 m im Dorf passte sonst allein ein Hochhaus mit 53 m.</summary>
    static float UsualHeight(string kind) => kind switch
    {
        "house" or "farm" => 11f, "apartments" or "commercial" => 14f, "retail" => 9f, "shed" or "garage" or "toilets" => 5f, "greenhouse" => 6f, "church" => 30f, "silo" => 25f, _ => 12f,
    };

    /// <summary>Bestes Modell für ein Rechteck L × B (Höhe h oder null) der Art kind; null, wenn keins passt.</summary>
    public static Choice? Choose(BuildingCatalog cat, string kind, double length, double width, double? height, string seed) =>
        Choose(cat, kind, length, width, height, seed, false) ?? (SmallKinds.Contains(kind) ? Choose(cat, kind, length, width, height, seed, true) : null);

    static Choice? Choose(BuildingCatalog cat, string kind, double length, double width, double? height, string seed, bool small)
    {
        var all = new List<Choice>();
        foreach (var (k, extra) in new[] { (kind, 0f) }.Concat((Related.GetValueOrDefault(kind) ?? []).Select(r => (r, OtherKindCost))))
        {
            var (smin, smax) = small ? (SmallMinScale, SmallMaxScale) : ScaleRange(k);
            if (small && !SmallKinds.Contains(k)) continue;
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
                float sl = (float)(length / n / m.Long), sw = (float)(width / w / m.Short), spare = 0;
                if (k == "church" && kind == "church" && sl <= smax * ChurchSpare && sw <= smax * ChurchSpare)
                {
                    spare = MathF.Max(0, MathF.Log(sl / smax)) + MathF.Max(0, MathF.Log(sw / smax));
                    (sl, sw) = (MathF.Min(sl, smax), MathF.Min(sw, smax));
                }
                if (!In(sl, smin, smax) || !In(sw, smin, smax)) continue;
                // Höhe: aus OSM, sonst mit der Grundfläche – höchstens ±15 % (auch bei Gewächshäusern)
                float sy = height is double h ? Math.Clamp((float)(h / m.SizeY), 1 / MaxScale, MaxScale)
                                              : k == "church" ? MathF.Sqrt(sl * sw) : Math.Clamp(MathF.Sqrt(sl * sw), small ? SmallMinScale : 1 / MaxScale, MaxScale);
                float cost = MathF.Abs(MathF.Log(sl)) + MathF.Abs(MathF.Log(sw)) + spare + extra + (n * w - 1) * (gh ? 0.005f : 0.05f)
                           + CountryCost(m.Country)
                           + (height is double h2 ? 0.5f * MathF.Abs(MathF.Log((float)(h2 / m.SizeY))) : 0);
                if (height is null)
                {
                    float over = m.Max[1] * sy / UsualHeight(kind);
                    if (over > 2) continue;
                    cost += MathF.Max(0, MathF.Log(over / 1.4f));
                }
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

    /// <summary>Supermarktmodelle: Eingang unter dem Vordach (Ecke −x/+z) und Mitte vor den Toren (Anbau an +x, von +z angefahren), lokal; der Anbau
    /// beginnt bei x = <see cref="MarketHall"/> und reicht bis z = <see cref="MarketGate"/>. Gemessen an der .pmg. Die Variante mit vertiefter
    /// Rampe (default) fehlt hier: Ihr Boden läge 1,2 m unter dem Gelände.</summary>
    static readonly string[] Markets = ["de_1s001", "de_1s002"], MarketVariants = ["gate", "clear"];
    static readonly Vector2 MarketDoor = new(-16, 27), MarketDock = new(21.5f, 0);
    /// <summary>Höfe vor den Toren der Supermärkte auf Asphalt. So weit (m) reichen sie höchstens bis zu einer Fahrbahn oder einem
    /// Parkplatz daneben, so weit unter dessen Rand und so weit unter die Wände.</summary>
    public static readonly List<(string Osm, Yards.Box Area)> Courts = [];
    const float CourtReach = 8f, CourtLap = 0.5f, CourtUnder = 1f;
    /// <summary>Untergrund der Grundstücke um Supermärkte und Autohäuser und der <see cref="Courts"/>, die darüber hinausreichen.</summary>
    static readonly HashSet<string> MarketsPlaced = [];
    public static int DealersPlaced;
    public static int PaveCourts(IntermediateFile input)
    {
        int n = 0;
        void Pave(string osm, Vector2[] ring)
        {
            input.Landcover.Add(new LandcoverEntry { Osm = osm, Kind = "carpark_asphalt", Outer = [.. ring.Append(ring[0]).Select(p => new double[] { p.X, p.Y })] });
            TerrainFill.FineAreas.Add(ring); ParkEdges.Shapes.Add(ring); n++;
        }
        var sites = new List<Vector2[]>();
        foreach (var b in input.Buildings.Where(b => b.Site is { Count: > 2 } && MarketsPlaced.Contains(b.Osm)))
        {
            Vector2[] ring = [.. b.Site!.Select(p => new Vector2((float)p[0], (float)p[1]))];
            sites.Add(ring); Pave($"site{b.Osm}", ring);
        }
        FuelRoofs.PaveShops(input);
        foreach (var (osm, ring) in FuelRoofs.Sites) { sites.Add(ring); Pave(osm, ring); }
        foreach (var (osm, a) in Courts)
        {
            Vector2[] ring = [a.C - a.U * a.HL - a.V * a.HW, a.C + a.U * a.HL - a.V * a.HW, a.C + a.U * a.HL + a.V * a.HW, a.C - a.U * a.HL + a.V * a.HW];
            if (!sites.Any(g => ring.All(q => CarParks.InRing(g, q)))) Pave($"court{osm}", ring);
        }
        return n;
    }
    /// <summary>Autohaus-Modelle: car dealer 01 de, car dealer, cardealer1–3 mid. Die Glasfront liegt bei allen auf der +z-Seite.</summary>
    static readonly string[] Dealers = ["0u00n", "266", "4s00d", "4s00e", "4s00f"];
    /// <summary>Autohaus für das Rechteck: wie <see cref="ChooseMarket"/>, aber mit der Glasfront zur Straße (<paramref name="street"/>).
    /// Vor einer Straße gekürzt ist eine Achse bis <see cref="DealerCut"/> erlaubt – sonst schrumpfte das ganze Gebäude.</summary>
    public const float DealerCut = 0.7f;
    public static MarketFit? ChooseDealer(BuildingCatalog cat, BuildingEntry b, Vector2? street, float min = MarketMin)
    {
        float a = (float)(b.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var n = new Vector2(-u.Y, u.X);
        var all = new List<(MarketFit Fit, float Cost)>();
        foreach (var m in cat.Models.Where(m => Dealers.Contains(m.Token)))
            foreach (var (z, lz, lx) in new[] { (u, b.Length, b.Width), (-u, b.Length, b.Width), (n, b.Width, b.Length), (-n, b.Width, b.Length) })
            {
                float sx = (float)lx / m.SizeX, sz = (float)lz / m.SizeZ;
                if (!In(sx, min, MaxScale) || !In(sz, min, MaxScale)) continue;
                float cost = MathF.Abs(MathF.Log(sx)) + MathF.Abs(MathF.Log(sz)) + (street is { } s ? 0.5f * (1 + Vector2.Dot(z, s)) : 0);
                float sy = b.Height is double h ? Math.Clamp((float)(h / m.SizeY), 1 / MaxScale, MaxScale) : Math.Clamp(MathF.Sqrt(sx * sz), 1 / MaxScale, MaxScale);
                all.Add((new(m, z, sx, sz, sy), cost));
            }
        return all.Count == 0 ? null : all.OrderBy(t => t.Cost).ThenBy(t => t.Fit.Model.Token, StringComparer.Ordinal).ThenBy(t => t.Fit.Model.Variant, StringComparer.Ordinal).First().Fit;
    }
    /// <summary>Flacher Shop einer Tankstelle; seine Glasfront (+z) zu den Zapfsäulen oder zur Straße (<paramref name="front"/>). null, wenn er nicht passt.</summary>
    public static MarketFit? ChooseFuelShop(BuildingCatalog cat, BuildingEntry b, Vector2? front)
    {
        float a = (float)(b.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var n = new Vector2(-u.Y, u.X);
        if (cat.Models.FirstOrDefault(m => m.Kind == "fuel_shop") is not { } m) return null;
        float sx = (float)b.Length / m.SizeX, sz = (float)b.Width / m.SizeZ;
        if (!In(sx, FuelShopMin, FuelShopMax) || !In(sz, FuelShopMin, FuelShopMax)) return null;
        var back = front is { } f && Vector2.Dot(f, n) > 0 ? -n : n;
        return new(m, back, sx, sz, Math.Clamp(MathF.Sqrt(sx * sz), 1 / MaxScale, MaxScale));
    }
    const float FuelShopMin = 0.7f, FuelShopMax = 1.4f;
    const float MarketHall = 16.8f, MarketGate = -7f, MarketMin = 0.8f;
    public sealed record MarketFit(BuildingModel Model, Vector2 NegZ, float ScaleX, float ScaleZ, float ScaleY);
    /// <summary>Supermarkt für das Rechteck: Modell, Variante und eine der vier Drehungen so, dass der Eingang möglichst nah an dem aus OSM
    /// (<paramref name="door"/>) und die Tore an der Laderampe (<paramref name="dock"/>) liegen; null, wenn keins passt.</summary>
    public static MarketFit? ChooseMarket(BuildingCatalog cat, BuildingEntry b, Vector2? door, Vector2? dock)
    {
        float a = (float)(b.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var n = new Vector2(-u.Y, u.X);
        var c = new Vector2((float)b.Center[0], (float)b.Center[1]);
        var all = new List<(MarketFit Fit, float Cost)>();
        foreach (var m in cat.Models.Where(m => Markets.Contains(m.Token) && MarketVariants.Contains(m.Variant)))
            foreach (var (z, lz, lx) in new[] { (u, b.Length, b.Width), (-u, b.Length, b.Width), (n, b.Width, b.Length), (-n, b.Width, b.Length) })
            {
                float sx = (float)lx / m.SizeX, sz = (float)lz / m.SizeZ;
                if (!In(sx, MarketMin, MaxScale) || !In(sz, MarketMin, MaxScale)) continue;
                var x = new Vector2(-z.Y, z.X);         // lokales +x, wenn −z nach z zeigt
                Vector2 At(Vector2 q) => c + x * ((q.X - (m.Min[0] + m.Max[0]) / 2) * sx) - z * ((q.Y - (m.Min[2] + m.Max[2]) / 2) * sz);
                float cost = MathF.Abs(MathF.Log(sx)) + MathF.Abs(MathF.Log(sz)) + (m.Variant == "gate" ? 0 : dock is null ? 0.3f : 0.75f);
                if (door is { } d) cost += Vector2.Distance(At(MarketDoor), d) / 20;
                if (dock is { } k && m.Variant == "gate") cost += Vector2.Distance(At(MarketDock), k) / 40;
                float sy = b.Height is double h ? Math.Clamp((float)(h / m.SizeY), 1 / MaxScale, MaxScale) : Math.Clamp(MathF.Sqrt(sx * sz), 1 / MaxScale, MaxScale);
                all.Add((new(m, z, sx, sz, sy), cost));
            }
        if (all.Count == 0) return null;
        float top = all.Min(t => t.Cost);
        var good = all.Where(t => t.Cost <= top + VarietyCost).GroupBy(t => t.Fit.Model.Token).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        return good[(int)(StableHash(b.Osm) % (uint)good.Count)].MinBy(t => t.Cost).Fit;
    }
    /// <summary>Ohne Eingang in OSM: zum nächsten Parkplatz hin (bis 60 m), sonst zur Straße.</summary>
    internal static Vector2? MarketDoorOf(BuildingEntry b, List<CarParkEntry> parks)
    {
        if (b.Entrance is { Length: 2 } e) return new((float)e[0], (float)e[1]);
        var c = new Vector2((float)b.Center[0], (float)b.Center[1]); (Vector2 P, float D) best = (c, 60 + (float)b.Length / 2);
        foreach (var p in parks)
            for (int i = 0; i < p.Points.Count; i++)
            {
                var a = new Vector2((float)p.Points[i][0], (float)p.Points[i][1]); var q = p.Points[(i + 1) % p.Points.Count]; var ab = new Vector2((float)q[0], (float)q[1]) - a;
                var at = a + ab * Math.Clamp(Vector2.Dot(c - a, ab) / MathF.Max(ab.LengthSquared(), 1e-6f), 0, 1);
                if (Vector2.Distance(at, c) < best.D) best = (at, Vector2.Distance(at, c));
            }
        if (best.P != c) return best.P;
        return b.Street is { Length: 2 } s ? c + new Vector2((float)s[0], (float)s[1]) * (float)b.Width / 2 : null;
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

    /// <summary>Ein Straßenende, das in OSM bis ins Gebäude reicht (Hallentor, Innenhof), endet so weit (m) vor der Wand; Sichtstücke,
    /// von denen dann weniger als <see cref="EndWallMin"/> m bleiben, entfallen.</summary>
    public const float EndWallGap = 1f, EndWallMin = 15f;
    /// <summary>So nah (m) vor einer Straße, die auf das Haus zuführt und davor endet, weicht das Haus ihr nicht aus – auf den letzten
    /// <see cref="EndLead"/> m zählt nur ihre Achse.</summary>
    public const float EndNear = 6f, EndLead = 8f;

    static bool InRect(BuildingEntry b, Vector2 q, float margin)
    {
        float a = (float)(b.Angle * Math.PI / 180); var d = q - new Vector2((float)b.Center[0], (float)b.Center[1]); var u = new Vector2(MathF.Cos(a), MathF.Sin(a));
        return MathF.Abs(Vector2.Dot(d, u)) < b.Length / 2 + margin && MathF.Abs(Vector2.Dot(d, new(-u.Y, u.X))) < b.Width / 2 + margin;
    }

    /// <summary>Kürzere Strecken (m) eines Wegs in einem Gebäude sind Ungenauigkeiten der Karte.</summary>
    public const float ThroughMin = 4f;
    /// <summary>Straßen, die man nur sieht, und die durch ein Gebäude führen (gesperrte Zufahrt rund ums Haus, Durchfahrt im Hof), dort
    /// unterbrechen: Fahren kann man sie nicht, und das Gebäude fehlte sonst. <see cref="EndsBeforeWalls"/> nimmt die Enden bis vor die Wand
    /// zurück. Nicht unter Dächern (building=roof).</summary>
    static int SplitSight(List<RoadEntry> roads, List<BuildingEntry> buildings)
    {
        var big = buildings.Where(b => b.Area >= 40 && b.Fill >= 0.75 && b.Building is not ("roof" or "carport")).ToList(); int n = 0;
        for (int k = 0; k < roads.Count; k++)
        {
            var r = roads[k];
            if (r.Closed || r.Points.Count < 2 || Driveways.Is(r) || r.Runs.Any(x => x.Role != MappingConfig.VisibleRole || x.Bridge || x.Tunnel || x.Oneway && x.Highway != "service" || Junctions.IsMinorWay(x)) || MapWriter.IsRail(r)) continue;
            Vector2 lo = new((float)r.Points.Min(p => p[0]), (float)r.Points.Min(p => p[2])), hi = new((float)r.Points.Max(p => p[0]), (float)r.Points.Max(p => p[2]));
            float len = (float)Interchanges.ArcLengthOf(r);
            foreach (var b in big)
            {
                float m = (float)(b.Length + b.Width) / 2, x = (float)b.Center[0], z = (float)b.Center[1];
                if (x + m < lo.X || x - m > hi.X || z + m < lo.Y || z - m > hi.Y) continue;
                // erste Strecke im Haus, vor und hinter der der Weg draußen weiterführt
                float from = -1, to = -1;
                for (float s = 0; s <= len; s += 0.5f)
                    if (InRect(b, Junctions.PointAlong(r, true, s), -0.5f)) { if (from < 0) from = s; to = s; }
                    else if (from >= 0) { if (from > 1 && to - from >= ThroughMin) break; from = to = -1; }
                if (from <= 1 || to - from < ThroughMin || to >= len - 1) continue;
                if (Junctions.SplitAtArc(r, (from + to) / 2, 0) is not { } rest) continue;
                r.End = new EndInfo { Kind = "cut" }; rest.Start = new EndInfo { Kind = "cut" };
                r.LengthM = Interchanges.ArcLengthOf(r); rest.LengthM = Interchanges.ArcLengthOf(rest);
                roads.Insert(k + 1, rest); n++; k--; break;
            }
        }
        return n;
    }

    /// <summary>Freie Straßenenden im Gebäude bis vor die Wand zurücknehmen: Sonst wich das Gebäude der Straße aus oder fehlte. Nicht
    /// an Depots (eigener Knoten) und nicht an Fußwegen (Hauseingang). Aus: OSM2ETS_NO_END_WALLS=1.</summary>
    public static (int Trimmed, int Dropped) EndsBeforeWalls(List<RoadEntry> roads, List<BuildingEntry> buildings)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_END_WALLS") == "1" || buildings.Count == 0) return (0, 0);
        SplitSight(roads, buildings);
        var use = roads.SelectMany(r => new[] { r.Start, r.End }).Where(e => e is { Kind: "node", OsmNode: not null }).GroupBy(e => e!.OsmNode!.Value).ToDictionary(g => g.Key, g => g.Count());
        int trimmed = 0; var drop = new HashSet<RoadEntry>();
        foreach (var r in roads)
        {
            if (r.Closed || r.Points.Count < 2 || MapWriter.IsRail(r) || Driveways.Is(r) || r.Runs.Any(Overlaps.IsFoot)) continue;
            foreach (bool atStart in new[] { true, false })
            {
                var e = atStart ? r.Start : r.End;
                if (e is { Kind: "prefab" } or { Kind: "node", OsmNode: < 0 } || e is { Kind: "node", OsmNode: long id } && use.GetValueOrDefault(id) > 1) continue;
                var p = r.Points[atStart ? 0 : ^1]; var q = new Vector2((float)p[0], (float)p[2]);
                if (buildings.FirstOrDefault(b => b.Area >= 20 && InRect(b, q, 0.3f)) is not { } house) continue;
                // von innen nach außen bis zum ersten Punkt vor der Wand
                double len = Interchanges.ArcLengthOf(r), s = 0.5;
                Vector2 At(double d) { var v = Junctions.PointAlong(r, atStart, (float)d); return v; }
                while (s < len && InRect(house, At(s), EndWallGap)) s += 0.5;
                if (len - s < EndWallMin && r.Role == MappingConfig.VisibleRole) { drop.Add(r); break; }
                if (len - s < 5) continue;
                if (!atStart) Connector.Reverse(r);
                bool ok = Interchanges.TrimStartExact(r, (float)s);
                if (!atStart) Connector.Reverse(r);
                if (ok) { r.LengthM = Interchanges.ArcLengthOf(r); trimmed++; }
            }
        }
        roads.RemoveAll(drop.Contains);
        return (trimmed, drop.Count);
    }

    /// <summary>Spurpunkte der gesetzten Prefabs mit dem Abstand (m), den ein Gebäude zu ihnen hält: Anschlussstellen samt
    /// Seitenstreifen, Kreuzungen nur mit den Spurmitten und ihrer gemessenen Fläche daneben. Früher hielten Gebäude an allen Prefabs
    /// bis 12,5 m Abstand zur Spurmitte und blieben aus dem ganzen Umkreis der Knoten weg – mitten im Ort fehlten sie an jeder Einmündung.</summary>
    public static List<(Vector2 P, float Gap)> PrefabRoom(Map map)
    {
        static bool Kit(Prefab pf) => Interchanges.ShoulderOf(pf.Model) > 0;
        return [.. PrefabFootprint.All(map, Kit).Select(p => (p, PrefabGap)),
                .. PrefabFootprint.Beside(map, 0, pf => !Kit(pf)).SelectMany(e => e.Points.Select(p => (p, PrefabFootprint.SurfaceReach(e.Pf.Model) + RoadGap)))];
    }

    /// <summary>Straßenenden, an denen weder eine andere Straße noch ein Prefab anschließt.</summary>
    static HashSet<(RoadEntry, bool)> FreeEnds(Map map, List<RoadEntry> roads)
    {
        static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);
        var at = new Dictionary<(int, int), List<(Vector2 P, RoadEntry? R)>>();
        static (int, int) Key(Vector2 p) => ((int)MathF.Floor(p.X / 4), (int)MathF.Floor(p.Y / 4));
        void Add(Vector2 p, RoadEntry? r) { var k = Key(p); (at.TryGetValue(k, out var l) ? l : at[k] = []).Add((p, r)); }
        foreach (var r in roads.Where(r => r.Points.Count > 1)) { Add(V(r.Points[0]), r); Add(V(r.Points[^1]), r); }
        foreach (var pf in map.MapItems.Values.OfType<Prefab>()) foreach (var n in pf.Nodes) Add(new(n.Position.X, n.Position.Z), null);
        bool Free(Vector2 p, RoadEntry r)
        {
            var (kx, kz) = Key(p);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if (at.TryGetValue((kx + dx, kz + dz), out var l) && l.Any(e => e.R != r && Vector2.DistanceSquared(e.P, p) < 1)) return false;
            return true;
        }
        var res = new HashSet<(RoadEntry, bool)>();
        foreach (var r in roads.Where(r => r.Points.Count > 1 && !r.Closed && !MapWriter.IsRail(r)))
        {
            if (Free(V(r.Points[0]), r)) res.Add((r, true));
            if (Free(V(r.Points[^1]), r)) res.Add((r, false));
        }
        return res;
    }

    public static Result Apply(Map map, IntermediateFile input, List<RoadEntry> roads,
                               IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, BuildingCatalog cat,
                               IReadOnlyList<(Vector2 P, float Gap)> prefabLanes, Func<float, float, float>? terrain, IReadOnlyDictionary<RoadEntry, Road>? firstItems = null)
    {
        var byKind = new Dictionary<string, int>();
        var byCountry = new Dictionary<string, int>();
        int markets = 0, placed = 0, items = 0, tiled = 0, noModel = 0, onRoad = 0, onPrefab = 0, steep = 0;
        Toilets.Clear(); Boxes.Clear(); Squeezed.Clear(); Courts.Clear(); MarketsPlaced.Clear(); DealersPlaced = 0;
        Shifted = Shrunk = Cut = 0;
        var pads = new List<Pad>();
        if (input.Buildings.Count == 0) return new(0, 0, 0, 0, 0, 0, 0, byKind, byCountry, pads);

        // Fahrbahnen (alle Straßen und Gleise) und Prefab-Spurpunkte in Raster
        const float cell = 50f;
        var segs = new Dictionary<(int, int), List<(Vector3 A, Vector3 B, float Half, bool Path, bool Dirt)>>();
        var freeEnds = FreeEnds(map, roads);
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st) || r.Points.Count < 2) continue;
            if (Driveways.Is(r)) continue;      // Zufahrten enden vor dem Haus, das Haus weicht ihnen nicht
            // Straße, die auf ein Haus zuführt und davor endet: auf den letzten Metern zählt nur ihre Achse
            double total = Interchanges.ArcLengthOf(r), from = 0, till = total;
            bool Meets(bool atStart)
            {
                if (!freeEnds.Contains((r, atStart))) return false;
                var p = MapWriter.ToVector(r.Points[atStart ? 0 : ^1]); var o = p - MapWriter.ToVector(r.Points[atStart ? 1 : ^2]); var d = new Vector2(o.X, o.Z);
                if (d.LengthSquared() < 1e-6f) return false;
                d = Vector2.Normalize(d); var e = new Vector2(p.X, p.Z);
                return input.Buildings.Any(b => Enumerable.Range(0, (int)EndNear + 1).Any(k => InRect(b, e + d * k, 0)));
            }
            if (Meets(true)) from = EndLead;
            if (Meets(false)) till = total - EndLead;
            double pos = 0; var item = firstItems?.GetValueOrDefault(r);
            for (int i = 0; i + 1 < r.Points.Count; i++, item = item?.ForwardNode.ForwardItem as Road)
            {
                var s = st[Math.Min(i, st.Length - 1)];
                var a0 = MapWriter.ToVector(r.Points[i]); var b0 = MapWriter.ToVector(r.Points[i + 1]);
                double len = Vector3.Distance(a0, b0), s0 = pos; pos += len;
                if (len < 1e-6) continue;
                // die gebaute Kurve (sie wölbt sich hinter einem Knick bis 3 m neben die Sehne), an den Grenzen der letzten Meter geteilt
                bool curve = item is not null && Vector3.Distance(item.Node.Position, a0) < 1 && Vector3.Distance(item.ForwardNode.Position, b0) < 1;
                int n = curve ? Math.Clamp((int)(len / 4), 1, 50) : 1;
                var cuts = Enumerable.Range(0, n + 1).Select(k => s0 + len * k / n).ToList();
                foreach (var c in new[] { from, till }) if (c > s0 + 0.01 && c < pos - 0.01) cuts.Add(c);
                cuts.Sort();
                Vector3 On(double at) => curve ? AreaCheck.Hermite(item!, (float)((at - s0) / len)).P : Vector3.Lerp(a0, b0, (float)((at - s0) / len));
                for (int k = 0; k + 1 < cuts.Count; k++)
                {
                var a = On(cuts[k]); var b = On(cuts[k + 1]);
                double mid = (cuts[k] + cuts[k + 1]) / 2;
                float half = s.Width / 2 + MathF.Abs(s.ModelCenter) + MathF.Abs(s.Offset);
                // Fuß-, Rad- und Feldwege führen in OSM oft dicht an der Hauswand entlang: dort zählt nur, dass
                // die Wegachse nicht durchs Gebäude läuft (die Wegbreite der Karte ist meist breiter als real)
                var run = r.Runs.FirstOrDefault(u => u.From <= i && i < u.To);
                var hw = run?.Highway ?? "";
                // asphaltierte Feldwege sind als richtige Straße gebaut (ger3): volle Breite; an Schotterwegen darf die Wand am Rand stehen
                bool dirt = hw == "track" && run is not null && Junctions.IsDirtTrack(run);
                if (dirt) half = MathF.Max(half - RoadGap, 0);
                else if (PathLike.Contains(hw) && hw != "track") half = 0.5f - RoadGap;
                // Service-Wege sind in der Karte breiter als meist real (ger3 6 m, Zufahrten oft 3–4 m): 2 m halbe Breite
                else if (hw == "service") half = MathF.Min(half, 2f);
                if (mid < from || mid > till) half = 0.5f - RoadGap;
                bool pathAxis = half < 0;   // nur die Achse zählt (Fuß-/Feldweg, Drive-in)
                float pad = MathF.Max(half, 0) + BankDist;
                for (int gx = (int)MathF.Floor((MathF.Min(a.X, b.X) - pad) / cell); gx <= (int)MathF.Floor((MathF.Max(a.X, b.X) + pad) / cell); gx++)
                    for (int gz = (int)MathF.Floor((MathF.Min(a.Z, b.Z) - pad) / cell); gz <= (int)MathF.Floor((MathF.Max(a.Z, b.Z) + pad) / cell); gz++)
                    {
                        if (!segs.TryGetValue((gx, gz), out var l)) segs[(gx, gz)] = l = [];
                        l.Add((a, b, half, pathAxis, dirt));
                    }
                }
            }
        }
        var lanes = new Dictionary<(int, int), List<(Vector2 P, float Gap)>>();
        float maxGap = 0;
        foreach (var e in prefabLanes)
        {
            var key = ((int)MathF.Floor(e.P.X / cell), (int)MathF.Floor(e.P.Y / cell));
            (lanes.TryGetValue(key, out var l) ? l : lanes[key] = []).Add(e);
            maxGap = MathF.Max(maxGap, e.Gap);
        }

        // letzter Versuch: auch an Schotterwegen zählt nur, dass ihre Achse nicht durchs Gebäude läuft
        bool tight = false;
        // nächster Fahrbahnpunkt: (Abstand zum Rand, Punkt, Höhe der Fahrbahn)
        (float Edge, Vector2 P, float Y) Nearest(Vector2 q, bool paths = true)
        {
            (float, Vector2, float) best = (float.PositiveInfinity, q, float.NaN);
            if (!segs.TryGetValue(((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell)), out var l)) return best;
            foreach (var (a, b, width, path, dirt) in l)
            {
                bool pathAxis = path || dirt && tight; float half = dirt && tight ? 0.5f - RoadGap : width;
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
        bool AxisCrosses(Vector2 c, Vector2 u, Vector2 n, float hl, float hw)
        {
            if (hl <= 0 || hw <= 0) return false;
            float r = MathF.Sqrt(hl * hl + hw * hw);
            var seen = new HashSet<(Vector3, Vector3)>();
            for (int gx = (int)MathF.Floor((c.X - r) / cell); gx <= (int)MathF.Floor((c.X + r) / cell); gx++)
                for (int gz = (int)MathF.Floor((c.Y - r) / cell); gz <= (int)MathF.Floor((c.Y + r) / cell); gz++)
                {
                    if (!segs.TryGetValue((gx, gz), out var l)) continue;
                    foreach (var (a, b, _, path, dirt) in l)
                    {
                        if (!path && !(dirt && tight) || !seen.Add((a, b))) continue;
                        var p0 = new Vector2(a.X, a.Z) - c; var p1 = new Vector2(b.X, b.Z) - c;
                        if (Clips(new(Vector2.Dot(p0, u), Vector2.Dot(p0, n)), new(Vector2.Dot(p1, u), Vector2.Dot(p1, n)), hl, hw)) return true;
                    }
                }
            return false;
        }
        // Spurpunkt eines Prefabs näher am Rechteck (Mitte c, Achsen u und n, halbe Länge und Breite) als erlaubt?
        bool OnPrefab(Vector2 c, Vector2 u, Vector2 n, float hl, float hw, float limit)
        {
            float r = MathF.Sqrt(hl * hl + hw * hw) + maxGap;
            for (int gx = (int)MathF.Floor((c.X - r) / cell); gx <= (int)MathF.Floor((c.X + r) / cell); gx++)
                for (int gz = (int)MathF.Floor((c.Y - r) / cell); gz <= (int)MathF.Floor((c.Y + r) / cell); gz++)
                    if (lanes.TryGetValue((gx, gz), out var l))
                        foreach (var (p, g) in l)
                        {
                            var d = p - c; float gap = MathF.Min(g, limit);
                            float x = MathF.Max(MathF.Abs(Vector2.Dot(d, u)) - hl, 0), y = MathF.Max(MathF.Abs(Vector2.Dot(d, n)) - hw, 0);
                            if (x * x + y * y < gap * gap) return true;
                        }
            return false;
        }

        // Fahrbahnrand näher am Rechteck als RoadGap (Wege, bei denen nur die Achse zählt: AxisCrosses)?
        bool RoadHit(Vector2 c, Vector2 u, Vector2 n, float hl, float hw)
        {
            float r = MathF.Sqrt(hl * hl + hw * hw);
            for (int gx = (int)MathF.Floor((c.X - r) / cell); gx <= (int)MathF.Floor((c.X + r) / cell); gx++)
                for (int gz = (int)MathF.Floor((c.Y - r) / cell); gz <= (int)MathF.Floor((c.Y + r) / cell); gz++)
                    if (segs.TryGetValue((gx, gz), out var l))
                        foreach (var (a, b, half, path, dirt) in l)
                        {
                            if (path || dirt && tight) continue;
                            var da = new Vector2(a.X, a.Z) - c; var db = new Vector2(b.X, b.Z) - c;
                            if (RectDistance(new(Vector2.Dot(da, u), Vector2.Dot(da, n)), new(Vector2.Dot(db, u), Vector2.Dot(db, n)), hl, hw) < half + RoadGap - 0.02f) return true;
                        }
            return false;
        }
        var houses = new Dictionary<(int, int), List<BuildingEntry>>();
        foreach (var b in input.Buildings)
        {
            var key = ((int)MathF.Floor((float)b.Center[0] / cell), (int)MathF.Floor((float)b.Center[1] / cell));
            (houses.TryGetValue(key, out var l) ? l : houses[key] = []).Add(b);
        }
        // Fläche (m²), auf der das Rechteck in Nachbarhäusern steht
        // schon gewichene Häuser zählen dort, wo sie jetzt stehen
        var movedTo = new Dictionary<BuildingEntry, BuildingEntry>();
        float Crowd(BuildingEntry own, Vector2 c, Vector2 u, float l, float w)
        {
            float sum = 0; int kx = (int)MathF.Floor(c.X / cell), kz = (int)MathF.Floor(c.Y / cell);
            for (int dx = -2; dx <= 2; dx++)
                for (int dz = -2; dz <= 2; dz++)
                    if (houses.TryGetValue((kx + dx, kz + dz), out var list))
                        foreach (var o0 in list)
                            if (o0 != own && movedTo.GetValueOrDefault(o0, o0) is var o && Vector2.Distance(c, new((float)o.Center[0], (float)o.Center[1])) < (l + w + o.Length + o.Width) / 2) sum += Overlap(Corners(c, u, l, w), o) * (o.Osm.Split('/')[0] == own.Osm.Split('/')[0] ? 0.2f : 1);   // Flügel desselben Hauses dürfen ineinander stehen
            return sum;
        }
        // Darf das Gebäude so stehen? Grund, warum nicht (road, prefab, depot, path), sonst null; dazu die Mitten der Kacheln und die
        // Geländespanne an Ecken, Kantenmitten und Mitte jeder Kachel
        string? Blocked(BuildingEntry b, Choice ch, Vector2 c, Vector2 u, float bl, float bw, bool moved, List<Vector2> tiles, out float hmin, out float hmax)
        {
            var nrm = new Vector2(-u.Y, u.X);
            tiles.Clear(); hmin = float.PositiveInfinity; hmax = float.NegativeInfinity;
            if (OnPrefab(c, u, nrm, bl / 2, bw / 2, ch.Model.Kind == "toilets" ? ToiletsGap : float.MaxValue)) return "prefab";
            if (RoadHit(c, u, nrm, bl / 2, bw / 2)) return "road";
            float tileLen = bl / ch.Tiles, rowW = bw / ch.Rows;
            for (int k = 0; k < ch.Tiles * ch.Rows; k++)
            {
                int i = k % ch.Tiles, j = k / ch.Tiles;
                var tc = c + u * ((i + 0.5f) * tileLen - bl / 2) + nrm * ((j + 0.5f) * rowW - bw / 2);
                foreach (var (fl, fw) in new[] { (0f, 0f), (-0.5f, -0.5f), (0.5f, -0.5f), (0.5f, 0.5f), (-0.5f, 0.5f), (0f, -0.5f), (0f, 0.5f), (-0.5f, 0f), (0.5f, 0f) })
                {
                    var q = tc + u * (fl * tileLen) + nrm * (fw * rowW);
                    // Wege, bei denen nur die Achse zählt, dürfen den Rand streifen (Modell oft etwas größer als OSM)
                    bool outline = MathF.Abs(fl) == 0.5f && (i == 0 || i == ch.Tiles - 1) || MathF.Abs(fw) == 0.5f && (j == 0 || j == ch.Rows - 1);
                    var nq = Nearest(q, paths: !outline || moved);
                    float hq = terrain?.Invoke(q.X, q.Y) ?? float.NaN;
                    if (float.IsNaN(hq)) hq = float.IsNaN(nq.Y) ? 0 : nq.Y;
                    if (Junctions.InDepot(q, DepotGap, rows: false)) return "depot";
                    if (Platforms.Near(q, 0.5f)) return "platform";
                    if (nq.Edge < RoadGap - 0.02f || InBank(nq.Edge, nq.Y - hq)) return "road";
                    hmin = MathF.Min(hmin, hq); hmax = MathF.Max(hmax, hq);
                }
                tiles.Add(tc);
            }
            // Wegachsen zwischen den Prüfpunkten: kein Fuß-/Feldweg quer durchs (verschobene) Gebäude
            return AxisCrosses(c, u, nrm, bl / 2 - (moved ? 0f : 0.5f), bw / 2 - (moved ? 0f : 0.5f)) ? "path" : null;
        }

        var parkRings = input.CarParks.Where(p => p.Points.Count > 2).Select(p => p.Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToList()).ToList();
        foreach (var b in input.Buildings)
        {
            var center0 = new Vector2((float)b.Center[0], (float)b.Center[1]);
            double? h = b.Height ?? (b.Levels is double lv ? lv * 3.0 + 2.0 : null);
            var door = b.Market ? MarketDoorOf(b, input.CarParks) : null;
            var dock = b.Market ? input.LoadingDocks.Where(d => d.Building == b.Osm).Select(d => (Vector2?)new Vector2((float)d.Position[0], (float)d.Position[1])).FirstOrDefault() : null;
            Vector2? street = b.Street is { Length: 2 } sd ? new Vector2((float)sd[0], (float)sd[1]) : null;
            MarketFit? Special(BuildingEntry e, bool cut = false) => b.Market ? ChooseMarket(cat, e, door, dock) : b.Dealer ? ChooseDealer(cat, e, street, cut ? DealerCut : MarketMin)
                : b.FuelShop ? ChooseFuelShop(cat, e, FuelRoofs.Nearest(center0) ?? street) : null;
            var market = Special(b);
            static Choice Of(MarketFit f) => new(f.Model, 1, f.ScaleZ, f.ScaleX, f.ScaleY, 0);
            var ch = market is { } mf ? Of(mf) : Choose(cat, b.Kind, b.Length, b.Width, h, b.Osm);
            if (ch is null) { noModel++; if (Debug) Console.Error.WriteLine($"BNOMODEL {b.Kind} {b.Length:0.0} {b.Width:0.0} {b.Osm}"); continue; }
            bool wc = ch.Model.Kind == "toilets";
            float ang = (float)(b.Angle * Math.PI / 180), len0 = (float)b.Length, wid0 = (float)b.Width;
            // Ein Silo oder Güllebehälter ist rund: gerade zur Straße gedreht braucht sein Rechteck dort am wenigsten Platz
            if (b.Kind == "silo" && wid0 > 0.9f * len0 && b.Street is { Length: 2 } round) ang = MathF.Atan2((float)round[1], (float)round[0]);
            var u = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            // Platz suchen: an seiner Stelle; bis NearShift m zur Seite; an der Seite zur Straße gekürzt; weiter weg oder bis auf 80 %
            // verkleinert – beim Verschieben möglichst nicht in ein Nachbarhaus
            var tiles = new List<Vector2>();
            Vector2 center = center0, along = u;
            float bl = len0, bw = wid0, fac = 1, hmin, hmax;
            var why = Blocked(b, ch, center0, u, len0, wid0, false, tiles, out hmin, out hmax);
            if (why is not null && (why != "depot" || wc))      // das Depot bringt seine Gebäude mit: nicht daneben schieben
            {
                float crowd0 = MathF.Min(Crowd(b, center0, u, len0, wid0), BesideShare * len0 * wid0) + 1;
                bool Shift(Vector2 v, float f, bool apart)
                {
                    if (apart && Crowd(b, center0 + v, u, len0 * f, wid0 * f) > crowd0 || Blocked(b, ch, center0 + v, u, len0 * f, wid0 * f, v != Vector2.Zero, tiles, out hmin, out hmax) is not null) return false;
                    (center, bl, bw, fac) = (center0 + v, len0 * f, wid0 * f, f);
                    if (v != Vector2.Zero) Shifted++;
                    if (f < 1) Shrunk++;
                    return true;
                }
                bool Trim()
                {
                    var nrm0 = new Vector2(-u.Y, u.X); int tries = 0;
                    foreach (var (l0, l1, w0, w1, _) in b.Dealer ? DealerCuts : CutSet)     // ein Autohaus steht oft ringsum an Fahrwegen
                    {
                        float l = len0 * (1 - l0 - l1), w = wid0 * (1 - w0 - w1);
                        var c = center0 + u * (len0 * (l0 - l1) / 2) + nrm0 * (wid0 * (w0 - w1) / 2); var a = u;
                        if (l < w) { (l, w) = (w, l); a = nrm0; }
                        var an = new Vector2(-a.Y, a.X);
                        if (OnPrefab(c, a, an, l / 2, w / 2, float.MaxValue) || RoadHit(c, a, an, l / 2, w / 2) || AxisCrosses(c, a, an, l / 2, w / 2)) continue;
                        // ein gekürzter Supermarkt bleibt einer, wenn er noch passt
                        var less = market is null ? null : Special(new BuildingEntry { Osm = b.Osm, Center = [c.X, c.Y], Length = l, Width = w, Angle = MathF.Atan2(a.Y, a.X) * 180 / Math.PI, Height = b.Height }, true);
                        if (market is not null && less is null) continue;
                        if ((less is null ? Choose(cat, b.Kind, l, w, h, b.Osm) : Of(less)) is { } other && Blocked(b, other, c, a, l, w, true, tiles, out hmin, out hmax) is null)
                        {
                            (ch, center, along, bl, bw) = (other, c, a, l, w); Cut++; market = less;
                            return true;
                        }
                        if (++tries >= 12) break;
                    }
                    return false;
                }
                var far = ShiftsFor(u, new Vector2(-u.Y, u.X)).ToLookup(v => v.Length() > MaxShift + 0.01f); var shifts = far[false].ToList();
                // geht es nicht ohne ein Nachbarhaus, dann dorthin, wo es am wenigsten davon überdeckt; steckte es dort großenteils darin, entfällt es
                float[] sizes = [1f, 0.9f, 0.8f];
                bool Apart(IEnumerable<Vector2> to) => sizes.Any(f => to.Any(v => Shift(v, f, true)));
                bool Beside() => sizes.SelectMany(f => shifts.Select(v => (V: v, F: f, On: MathF.Round(Crowd(b, center0 + v, u, len0 * f, wid0 * f)))))
                    .Where(t => t.On <= BesideShare * len0 * wid0 * t.F * t.F).OrderBy(t => t.On).Any(t => Shift(t.V, t.F, false));
                bool Tight(Func<bool> place) { tight = true; bool ok = place(); tight = false; return ok; }
                bool found = shifts.Any(v => v != Vector2.Zero && v.Length() <= NearShift + 0.01f && Shift(v, 1, true)) || !wc && Trim()
                    || Apart(shifts) || Apart(far[true]) || Beside() || Tight(() => Apart(shifts)) || Tight(Beside);
                if (Debug) Console.Error.WriteLine($"BPLACE {b.Kind} {b.Osm} {why} {(found ? $"verschoben {Vector2.Distance(center, center0):0.0} m, {bl:0.0} × {bw:0.0} statt {len0:0.0} × {wid0:0.0} m" : "kein Platz")}");
                if (found) why = null;
            }
            if (why is not null)
            {
                if (why is "road" or "path" or "platform") onRoad++; else onPrefab++;
                if (b.Area >= YieldArea && why != "path") Squeezed.Add((b, why));
                if (Debug) Console.Error.WriteLine($"{(why is "road" or "path" or "platform" ? "BROAD" : "BPREFAB")} {b.Kind} {b.Osm} {why}");
                continue;
            }
            // ein anderes Haus ist vor der Straße hierher gewichen und überdeckt dieses zum größten Teil
            if (movedTo.Values.Any(o => Vector2.Distance(center, new((float)o.Center[0], (float)o.Center[1])) < (bl + bw + o.Length + o.Width) / 2 && Overlap(Corners(center, along, bl, bw), o) > HiddenShare * bl * bw))
            {
                onRoad++; if (Debug) Console.Error.WriteLine($"BHIDDEN {b.Kind} {b.Osm}");
                continue;
            }
            if (center != center0) movedTo[b] = (new BuildingEntry { Osm = b.Osm, Center = [center.X, center.Y], Length = bl, Width = bw, Angle = MathF.Atan2(along.Y, along.X) * 180 / Math.PI });
            var m = ch.Model; u = along;
            var nrm = new Vector2(-u.Y, u.X);
            // Vorderseite zur nächsten Straße: aus OSM (auch Straßen außerhalb der Karte), sonst die nächste
            // Fahrbahn der Karte
            var near = Nearest(center0);
            var toRoad = b.Street is { Length: 2 } st ? new Vector2((float)st[0], (float)st[1])
                       : float.IsFinite(near.Edge) ? near.P - center0 : nrm;
            var axis = m.LongIsX ? nrm : u;   // Richtung der lokalen z-Achse in der Welt (bis aufs Vorzeichen)
            var front = Vector2.Dot(axis, toRoad) >= 0 ? axis : -axis;
            var negZ = cat.Front == "-z" ? front : -front;
            var rot = Facing(negZ);
            float sx = (m.LongIsX ? ch.ScaleLong : ch.ScaleShort) * fac, sz = (m.LongIsX ? ch.ScaleShort : ch.ScaleLong) * fac;
            if (market is not null) { rot = Facing(market.NegZ); (sx, sz) = (market.ScaleX * fac, market.ScaleZ * fac); MarketsPlaced.Add(b.Osm); if (b.Market) markets++; else if (b.Dealer) DealersPlaced++; }
            var scale = new Vector3(sx, ch.ScaleY, sz);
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
                pads.Add(new Pad(center, u, bl / 2, bw / 2, baseY));
                flatten = false;
            }
            if (flatten) { steep++; if (Debug) Console.Error.WriteLine($"BSTEEP {b.Kind} {b.Osm} {hmax - hmin:0.0} m"); continue; }
            var cLocal = new Vector3((m.Min[0] + m.Max[0]) / 2 * sx, 0, (m.Min[2] + m.Max[2]) / 2 * sz);
            var off = Vector3.Transform(cLocal, rot);
            var look = LookFor(m, b.Osm);
            foreach (var tc in tiles)
            {
                var pos = new Vector3(tc.X - off.X, baseY - 0.1f, tc.Y - off.Z);
                var item = Model.Add(map, pos, m.Token, m.Variant, look);
                item.Node.Rotation = rot;
                item.Scale = scale;
                Kdop.ModelBoxes[item] = (new Vector3(m.Min[0], m.Min[1], m.Min[2]), new Vector3(m.Max[0], m.Max[1], m.Max[2]));
                item.ViewDistance = (ushort)(m.Kind == "church" ? ChurchView : b.Length > 25 || m.SizeY * ch.ScaleY > 15 ? 900 : 600);
                items++;
            }
            placed++;
            if (market is { Model.Variant: "gate" })
            {
                // Halle und Toranbau einzeln: Der Hof davor bleibt frei für den Auflieger
                Yards.Box Part(float x0, float x1, float z0, float z1)
                {
                    var o = Vector3.Transform(new Vector3((x0 + x1) / 2 * sx - cLocal.X, 0, (z0 + z1) / 2 * sz - cLocal.Z), rot);
                    return new(center + new Vector2(o.X, o.Z), market.NegZ, (z1 - z0) / 2 * sz, (x1 - x0) / 2 * sx);
                }
                Boxes[b.Osm + "/0"] = (Part(m.Min[0], MarketHall, m.Min[2], m.Max[2]), baseY); Boxes[b.Osm + "/1"] = (Part(MarketHall, m.Max[0], m.Min[2], MarketGate), baseY);
                // Hof vor den Toren bis ans Ende der Halle, von dort seitlich und nach vorn bis an eine Fahrbahn daneben
                var court = Part(MarketHall - CourtUnder / sx, m.Max[0], MarketGate - CourtUnder / sz, m.Max[2]);
                float Reach(Vector2 dir, Vector2 along, float outer, float half)
                {
                    float best = float.PositiveInfinity;
                    for (float t = -half; t <= half; t += 1)
                    {
                        var q = court.C + dir * outer + along * t; var r = Nearest(q, paths: false); var to = r.P - q;
                        if (r.Edge < CourtReach && (r.Edge <= 0 || Vector2.Dot(to, dir) > 0.8f * to.Length())) best = MathF.Min(best, r.Edge);
                        // oder bis an die Fläche eines Parkplatzes
                        for (float d = 0; d < MathF.Min(best, CourtReach); d += 0.5f)
                            if (parkRings.Any(g => CarParks.InRing(g, q + dir * d))) { best = d; break; }
                    }
                    return float.IsFinite(best) ? MathF.Max(0, best) + CourtLap : 0;
                }
                var front2 = -market.NegZ; var side2 = new Vector2(-market.NegZ.Y, market.NegZ.X);
                float ahead = Reach(front2, side2, court.HL, court.HW), aside = Reach(side2, front2, court.HW, court.HL);
                court = new(court.C + front2 * (ahead / 2) + side2 * (aside / 2), front2, court.HL + ahead / 2, court.HW + aside / 2);
                Courts.Add((b.Osm, court));
            }
            else Boxes[b.Osm] = (new(center, u, bl / 2, bw / 2), baseY);
            if (wc) Toilets.Add((center, front, (m.LongIsX ? bw : bl) / 2, (m.LongIsX ? bl : bw) / 2));
            // Stellplatz-Reihen weichen dem Gebäude (sie sind vorher gesetzt, das Gebäude hat Vorrang)
            Junctions.RemoveParkRows(map, center, u, nrm, bl / 2, bw / 2);
            if (ch.Tiles * ch.Rows > 1) tiled++;
            byKind[m.Kind] = byKind.GetValueOrDefault(m.Kind) + 1;
            byCountry[m.Country] = byCountry.GetValueOrDefault(m.Country) + 1;
        }
        return new(placed, items, tiled, noModel, onRoad, onPrefab, steep, byKind, byCountry, pads, markets);
    }
}
