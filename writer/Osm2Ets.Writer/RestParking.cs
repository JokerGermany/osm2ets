// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Parkplätze auf Rastplätzen (Zwischenformat: rest_areas) neben den Fahrgassen aus <see cref="RestAreas"/>:
/// <list type="bullet">
/// <item>Lkw-Plätze (hgv=yes|designated): schräge Durchfahrstände „parking 45 angled truck“ (curve.blke_19) – 6 m breit, 45°,
/// links der Fahrgasse, aus der die Lkw kommen (dort sitzt der Fahrer); vorwärts hinaus auf die Fahrgasse dahinter.</item>
/// <item>lange, schmale Streifen neben einer Fahrgasse: Lkw längs hintereinander.</item>
/// <item>alles andere: Pkw-Reihen „at parking lines“ wie auf den übrigen Parkplätzen (<see cref="CarParks"/>), quer zur Gasse
/// und möglichst am hinteren Rand.</item>
/// </list>
/// Abgestellte Fahrzeuge sind Hookups aus den Pools des Spiels; ein Teil der Lkw-Plätze bleibt für den Spieler frei. Die Fläche ist
/// Asphalt bis an die Fahrbahn und liegt als Ebene auf deren Höhe. Dazu je Parkplatz eine Fläche in der Spielkarte, je
/// Rastplatz die Verkehrsregel „Rest area“ (keine KI-Lkw, 30 km/h), Tische und Bänke aus OSM – so macht es SCS an deutschen
/// Rastplätzen (Originalkarte, z. B. Sektor −2/+1).
/// Aus: OSM2ETS_NO_REST_PARKING=1.
/// </summary>
public static class RestParking
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_REST_PARKING") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_RESTDBG") is not null;

    /// <summary>OSM-Wege der hier belegten Parkplätze (kein Schotter durch <see cref="ParkingTriggers"/>).</summary>
    public static readonly HashSet<long> Lots = [];
    /// <summary>Fahrgassen: das Füllgelände schließt ohne Mulde an sie an (<see cref="CoverCap"/>).</summary>
    public static readonly HashSet<RoadEntry> LevelLanes = [];

    // ---- Lkw-Schrägplätze: aus 454 abgestellten Lkw der Originalkarte und der .pmg gemessen --------------------------------
    /// <summary>Markierung der Schrägplätze: Kurve entlang der Grundlinie, alle 6 m eine Linie unter 45°, 15,4 m tief. Die erste Linie
    /// beginnt 0,25 m vor dem Kurvenanfang, die Kurve ist zwei Plätze länger als belegt.</summary>
    public const string TruckCurve = "blke_19", TruckPool = "traffic.parked.truck.trailer";
    public const float TruckW = 6f, TruckDepth = 15.4f, TruckLead = 0.25f;
    /// <summary>So tief (m) bleibt der Platz vor der Front frei zum Hinausfahren.</summary>
    public const float TruckExit = 8f;
    /// <summary>Front eines Lkw so weit (m) neben und vor der Mitte seines Platzes auf der Grundlinie.</summary>
    public const float TruckFront = 14.3f;
    /// <summary>Lkw längs: Länge und Breite des belegten Rechtecks, Abstand bis zum nächsten (m).</summary>
    public const float RigL = 16.5f, RigW = 2.6f, RigGap = 2.5f;
    /// <summary>Ein Parkplatz ab so viel m Länge und im Mittel weniger als so viel m Tiefe neben der Fahrbahn ist für Lkw längs; sie
    /// dürfen so weit (m) über den Umriss ragen.</summary>
    public const float StripL = 40f, StripDepth = 4.25f, RigOut = 2.7f;
    /// <summary>Anteil belegter Lkw-Plätze; mindestens so viele bleiben frei.</summary>
    public const float TruckShare = 0.6f; public const int TruckFree = 2;

    // ---- Abstände -------------------------------------------------------------------------------------------------------------
    /// <summary>Parkplatz und Fahrgasse gehören zusammen bis zu so viel m Lücke (Grünstreifen gibt es dort nicht).</summary>
    public const float Gap = 3.5f;
    /// <summary>Plätze dürfen so weit (m) über den OSM-Umriss hinausragen: die Fahrgassen der Karte sind breiter als die echten.</summary>
    public const float MaxOut = 2.5f;
    public const float LaneClear = 0.3f, ForkClear = 1.5f, RoadClear = 1.5f, WallClear = 1f, RowGap = 0.15f;
    /// <summary>Boden so viel (m) unter der Fahrbahnhöhe.</summary>
    public const float Sink = 0.06f;
    /// <summary>Höchstens so weit (m) steht eine Pkw-Reihe hinter der Fahrbahn; höchstens so viele Plätze am Stück.</summary>
    public const float MaxAisle = 9f; public const int MaxStalls = 12;
    /// <summary>Seitenstreifen aus Asphalt neben Parkplätzen (road_edge „ger_sh_asp_15“).</summary>
    public const string Edge = "ger_sh_as_15";
    public const string Rule = "rest_area";

    /// <summary>Punkt auf einer Fahrgasse: Mitte der Fahrbahn, Fahrtrichtung, halbe Breite, Höhe, Querneigung (je m nach rechts).</summary>
    internal readonly record struct Lane(Vector2 C, Vector2 D, float Half, float Y, float Roll, Road Item)
    {
        /// <summary>Nach rechts in Fahrtrichtung.</summary>
        public Vector2 R => new(-D.Y, D.X);
        /// <summary>Höhe der Fahrbahn an der <paramref name="p"/> nächsten Stelle quer zu ihr.</summary>
        public float At(Vector2 p) => Y + Roll * Math.Clamp(Vector2.Dot(p - C, R), -Half, Half);
    }
    const float LaneStep = 0.5f;

    /// <summary>Pflaster ums WC-Haus: so viel m Rand, höchstens so weit bis zur Fahrgasse und zum nächsten Parkplatz, Breite des Wegs.</summary>
    public const float PaveMargin = 1.2f, PaveReach = 14f, PathW = 2.5f;
    /// <summary>Tisch „table 02“ (vier Seiten gleich) und Bank „bench 01“ (Blick nach +x) – wie an deutschen Rastplätzen der Originalkarte;
    /// Hüllen aus der Karte.</summary>
    static readonly Dictionary<string, (string Token, string Variant, Vector3 Min, Vector3 Max, bool SideFront)> Furniture = new()
    {
        ["picnic_table"] = ("dlc_fr_149", "no_pavement1", new(-1.08f, -0.13f, -1.39f), new(1.08f, 0.93f, 1.39f), false),
        ["bench"] = ("dlc_balt_605", "light_brown", new(-0.41f, -0.15f, -1.18f), new(0.71f, 1.01f, 1.18f), true),
    };
    /// <summary>Tische und Bänke: Abstand (m) ihrer Mitte zu Parkplatz, Fahrbahn, Haus und zueinander; so weit rücken sie dafür höchstens.</summary>
    public const float ItemLot = 2f, ItemLane = 3f, ItemWall = 2.5f, ItemGap = 2.8f, ItemShift = 8f;

    static readonly List<Lane> lanePoints = []; static readonly List<Vector2> forkPoints = [];
    /// <summary>Boden unter Gabeln und Übergängen (auch in <see cref="Yards.Rings"/>).</summary>
    static readonly List<Yards.FlatRing> forkFlats = [];
    static readonly List<(Vector2[] Ring, long Area)> shapes = [];

    public static void Reset() { Lots.Clear(); LevelLanes.Clear(); Yards.Rings.Clear(); lanePoints.Clear(); forkPoints.Clear(); forkFlats.Clear(); shapes.Clear(); }

    /// <summary>Abstand (m) zur nächsten Fahrbahn eines Rastplatzes (Fahrgassen und ihre Prefabs).</summary>
    static float LaneDist(Vector2 p)
    {
        float best = float.MaxValue;
        foreach (var l in lanePoints) best = MathF.Min(best, Vector2.Distance(l.C, p) - l.Half);
        foreach (var f in forkPoints) best = MathF.Min(best, Vector2.Distance(f, p) - 3.25f);
        return best;
    }

    /// <summary>Pflaster um die WC-Häuser bis zur Fahrgasse davor und ein Weg zum nächsten Parkplatz (nach den Gebäuden, vor dem Gelände).</summary>
    public static int Pave(IntermediateFile input)
    {
        int n = 0;
        if (shapes.Count == 0) return 0;
        void Add(Vector2[] ring)
        {
            input.Landcover.Add(new LandcoverEntry { Osm = $"restpath{n}", Kind = "carpark_paving", Outer = [.. ring.Append(ring[0]).Select(p => new double[] { p.X, p.Y })] });
            TerrainFill.FineAreas.Add(ring); ParkEdges.Shapes.Add(ring); n++;
        }
        foreach (var (c, f, hd, hw) in OsmBuildings.Toilets)
        {
            if (LaneDist(c) > 40) continue;
            var r = new Vector2(-f.Y, f.X); float w = hw + PaveMargin, t = hd;
            while (t < hd + PaveReach && LaneDist(c + f * t) > 0) t += 0.25f;
            float front = t < hd + PaveReach ? t + 1 : hd + 3;
            Vector2[] yard = [c - f * (hd + PaveMargin) - r * w, c - f * (hd + PaveMargin) + r * w, c + f * front + r * w, c + f * front - r * w];
            // Weg vom Vorplatz zum nächsten Parkplatz auf derselben Seite der Fahrgasse
            var door = c + f * (hd + MathF.Min(1.5f, (front - hd) / 2));
            (float D, Vector2 A, Vector2 B) best = (PaveReach, default, default);
            foreach (var (ring, _) in shapes)
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    int m = Math.Max(1, (int)(Vector2.Distance(ring[i], ring[j]) / 0.5f));
                    for (int k = 0; k <= m; k++)
                    {
                        var b = Vector2.Lerp(ring[j], ring[i], (float)k / m); float side = MathF.Sign(Vector2.Dot(b - door, r));
                        var a = door + r * side * w; float d = Vector2.Distance(a, b);
                        if (d >= best.D || LaneDist(b) < PathW / 2) continue;
                        bool free = true;
                        for (float q = 0; free && q <= d; q += 0.5f) free = LaneDist(Vector2.Lerp(a, b, d < 1e-3f ? 0 : q / d)) > PathW / 2 - 0.3f;
                        if (free) best = (d, a, b);
                    }
                }
            if (best.D is < PaveReach and > 0.5f)
            {
                var u = Vector2.Normalize(best.B - best.A); var v = new Vector2(-u.Y, u.X) * (PathW / 2);
                yard = Union(yard, [best.A - u - v, best.A - u + v, best.B + u * 0.5f + v, best.B + u * 0.5f - v]) ?? yard;
            }
            Add(Smooth(yard));
        }
        return n;
    }

    /// <summary>Tische und Bänke aus OSM aufstellen, zur Fahrgasse gedreht (zuletzt, wenn die Geländehöhe feststeht). Was in OSM dicht am
    /// Parkplatz steht, rückt vom breiteren Platz der Karte weg.</summary>
    public static int Furnish(Map map, IntermediateFile input, Func<float, float, float> heightAt)
    {
        var set = new List<Vector2>();
        if (shapes.Count == 0) return 0;
        foreach (var rest in input.RestAreas.Where(r => shapes.Any(s => s.Area == r.OsmWay)))
            foreach (var it in rest.Furniture)
            {
                if (!Furniture.TryGetValue(it.Kind, out var f)) continue;
                var o = new Vector2((float)it.Position[0], (float)it.Position[1]);
                bool Free(Vector2 p) => LaneDist(p) >= ItemLane && set.All(q => Vector2.Distance(p, q) >= ItemGap)
                    && shapes.All(s => !InRing(s.Ring, p) && Enumerable.Range(0, s.Ring.Length).All(i => Dist(p, s.Ring[i], s.Ring[(i + 1) % s.Ring.Length]) >= ItemLot))
                    && OsmBuildings.Toilets.All(t =>
                    {
                        var d = p - t.C; float a = MathF.Abs(Vector2.Dot(d, t.Front)) - t.HalfDepth, b = MathF.Abs(Vector2.Dot(d, new Vector2(-t.Front.Y, t.Front.X))) - t.HalfWidth;
                        return new Vector2(MathF.Max(a, 0), MathF.Max(b, 0)).Length() >= ItemWall && (a > 0 || b > 0);
                    });
                Vector2? at = null;
                for (float rad = 0; at is null && rad <= ItemShift; rad += 0.5f)
                    for (int k = 0; k < (rad == 0 ? 1 : 24); k++)
                        if (o + Turn(new Vector2(rad, 0), k * 15) is var p && Free(p)) { at = p; break; }
                if (at is not { } q) continue;
                var near = lanePoints.MinBy(l => Vector2.DistanceSquared(l.C, q));
                var to = Vector2.Normalize(near.C - q);
                float y = heightAt(q.X, q.Y);
                if (float.IsNaN(y)) continue;
                var item = Model.Add(map, new Vector3(q.X, y - ItemSunk, q.Y), f.Token, f.Variant, "default");
                item.Node.Rotation = OsmBuildings.Facing(f.SideFront ? new Vector2(to.Y, -to.X) : to);
                item.ViewDistance = 200;
                Kdop.ModelBoxes[item] = (f.Min, f.Max);
                set.Add(q);
            }
        return set.Count;
    }
    /// <summary>So tief (m) unter der Rasterhöhe: das Füllgelände liegt 0,15 m darunter, die Beine reichen 0,13 m in den Boden.</summary>
    public const float ItemSunk = 0.1f;

    /// <summary>Alles auf den Rastplätzen setzen: nach den Prefabs und den übrigen Parkplätzen, vor Gebäuden und Gelände.</summary>
    public static int Plan(Map map, IntermediateFile input, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                           Dictionary<RoadEntry, Road> firstItem, Dictionary<RoadEntry, Road> lastItem, List<string> warnings)
    {
        Reset();
        if (!Enabled || input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid) return 0;
        var inv = CultureInfo.InvariantCulture;
        var lanes = new List<(RoadEntry Entry, List<Lane> P)>();
        var others = new List<(Vector2 A, Vector2 B, float Half)>();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st) || st.Length == 0) continue;
            if (r.Runs.Any(x => x.Service == RestAreas.Lane) && firstItem.TryGetValue(r, out var it))
            {
                var l = new List<Lane>(); int seg = 0;
                for (var rd = it; rd is not null; rd = rd.ForwardNode.ForwardItem as Road, seg++)
                {
                    var (eL, eR) = TerrainClearance.Edges(st[Math.Min(seg, st.Length - 1)]);
                    var chord = rd.ForwardNode.Position - rd.Node.Position; int n = Math.Max(1, (int)MathF.Round(chord.Length() / LaneStep));
                    float r0 = TerrainFill.Roll(rd.Node.Rotation, chord), r1 = TerrainFill.Roll(rd.ForwardNode.Rotation, chord), mid = (eR - eL) / 2;
                    for (int k = 0; k < n; k++)
                    {
                        float t = (k + 0.5f) / n, roll = r0 + (r1 - r0) * t; var (p, right) = AreaCheck.Hermite(rd, t);
                        l.Add(new(new Vector2(p.X, p.Z) + right * mid, new Vector2(right.Y, -right.X), (eL + eR) / 2, p.Y + roll * mid, roll, rd));
                    }
                    if (rd == lastItem[r]) break;
                }
                lanes.Add((r, l));
            }
            else
                for (int k = 0; k + 1 < r.Points.Count; k++)
                {
                    var (eL, eR) = TerrainClearance.Edges(st[Math.Min(k, st.Length - 1)]);
                    var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]); var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                    if (Vector2.Distance(a, b) < 1e-3f) continue;
                    var d = Vector2.Normalize(b - a); var off = new Vector2(-d.Y, d.X) * ((eR - eL) / 2);
                    others.Add((a + off, b + off, (eL + eR) / 2));
                }
        }
        if (lanes.Count == 0) return 0;
        LevelLanes.UnionWith(lanes.Select(l => l.Entry));
        var forks = PrefabFootprint.All(map);
        LevelForks(map);
        lanePoints.AddRange(lanes.SelectMany(l => l.P)); forkPoints.AddRange(forks.Where(f => lanePoints.Any(l => Vector2.DistanceSquared(l.C, f) < 900)));
        var walls = input.Buildings.Select(b =>
        {
            float a = (float)b.Angle * MathF.PI / 180f;
            return new Yards.Box(new((float)b.Center[0], (float)b.Center[1]), new(MathF.Cos(a), MathF.Sin(a)), (float)b.Length / 2, (float)b.Width / 2);
        }).ToList();
        int lotsN = 0, angled = 0, strips = 0, cars = 0, trucks = 0; var notes = new List<string>();
        foreach (var rest in input.RestAreas)
        {
            int before = lotsN;
            foreach (var src in rest.Parking)
            {
                var ring = src.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
                if (ring.Length > 1 && Vector2.Distance(ring[0], ring[^1]) < 0.01f) ring = ring[..^1];
                if (ring.Length < 3) continue;
                var lot = new Lot(src, ring, lanes, forks, others, walls);
                if (lot.Sides.Count == 0) { notes.Add($"w{src.OsmWay}: keine Fahrgasse daneben"); continue; }
                lot.Fill();
                shapes.Add((lot.Build(map, input), rest.OsmWay));
                lotsN++; angled += lot.Angled; strips += lot.Rigs.Count; cars += lot.Cars; trucks += lot.Trucks;
                Lots.Add(src.OsmWay);
                notes.Add(string.Create(inv, $"w{src.OsmWay}: {lot.Angled} Lkw schräg, {lot.Rigs.Count} Lkw längs, {lot.Rows.Count} Pkw-Reihen ({lot.Cars} Plätze)"));
            }
            if (lotsN == before) continue;
            // Verkehrsregel über den ganzen Rastplatz, Umlaufsinn wie bei den übrigen Verkehrsflächen
            var area = rest.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
            if (area.Count > 1 && Vector2.Distance(area[0], area[^1]) < 0.01f) area.RemoveAt(area.Count - 1);
            if (area.Count >= 3) TrafficArea.Add(map, Polygon(area, p => grid.HeightAt(p.X, p.Y)), Rule);
        }
        if (lotsN > 0)
            warnings.Add($"Info: Rastplätze: {lotsN} Parkplätze mit {angled} Schrägplätzen und {strips} Längsplätzen für Lkw ({trucks} belegt) und {cars} Pkw-Plätzen: {string.Join("; ", notes)}");
        return lotsN;
    }

    /// <summary>Boden unter Gabeln, Übergängen und Einmündungen: ihre Ebene bis zum Rand des flachen Seitenstreifens – ihre Modelle haben
    /// keine Böschung, und das gewöhnliche Füllgelände läge dort bis 0,6 m tiefer.</summary>
    static void LevelForks(Map map)
    {
        foreach (var (pf, pts) in PrefabFootprint.Beside(map, ForkHalf, PrefabFootprint.Flush.Contains))
        {
            var (y, g, o) = PrefabFootprint.Plane(pf); var hull = Hull(pts);
            forkFlats.Add(new(hull, p => y + Vector2.Dot(g, p - o) - Sink + TerrainFill.FillDrop, ForkSoft));
            TerrainFill.FineAreas.Add(hull);
        }
        Yards.Rings.AddRange(forkFlats);
    }
    /// <summary>Halbe Breite der Gabeln und Übergänge ab der Spurmitte samt Seitenstreifen; Übergang vom Boden darunter ins Gelände (m) –
    /// kurz, denn die Straße daran verlässt die geneigte Ebene bald.</summary>
    const float ForkHalf = 4.25f, ForkSoft = 4f;

    /// <summary>Konvexe Hülle.</summary>
    internal static Vector2[] Hull(IEnumerable<Vector2> points)
    {
        var p = points.OrderBy(q => q.X).ThenBy(q => q.Y).ToList(); var h = new List<Vector2>();
        foreach (var part in new[] { p, Enumerable.Reverse(p).ToList() })
        {
            int first = h.Count;
            foreach (var q in part)
            {
                while (h.Count >= first + 2 && (h[^1].X - h[^2].X) * (q.Y - h[^2].Y) - (h[^1].Y - h[^2].Y) * (q.X - h[^2].X) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
        }
        return [.. h];
    }

    /// <summary>Polygon als Kartenpunkte im Umlaufsinn der Verkehrsflächen.</summary>
    static List<Vector3> Polygon(IReadOnlyList<Vector2> ring, Func<Vector2, float> y)
    {
        double sa = 0;
        for (int i = 0; i < ring.Count; i++) { var p = ring[i]; var q = ring[(i + 1) % ring.Count]; sa += (double)p.X * q.Y - (double)q.X * p.Y; }
        var l = ring.Select(p => new Vector3(p.X, y(p), p.Y)).ToList();
        if (sa < 0) l.Reverse();
        return l;
    }

    static Vector2 Turn(Vector2 v, float deg)
    {
        float a = deg * MathF.PI / 180, c = MathF.Cos(a), s = MathF.Sin(a);
        return new(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    static bool InRing(Vector2[] r, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Außenumriss der Vereinigung zweier einfacher Polygone; null, wenn sie sich nicht überlappen.</summary>
    internal static Vector2[]? Union(Vector2[] a, Vector2[] b)
    {
        static float Area(Vector2[] r) { float s = 0; for (int i = 0; i < r.Length; i++) { var p = r[i]; var q = r[(i + 1) % r.Length]; s += p.X * q.Y - q.X * p.Y; } return s; }
        if (Area(a) < 0) a = [.. a.Reverse()];
        if (Area(b) < 0) b = [.. b.Reverse()];
        var keep = new List<(Vector2 P, Vector2 Q)>(); int cuts = 0;
        void Cut(Vector2[] s, Vector2[] o)
        {
            for (int i = 0; i < s.Length; i++)
            {
                var p = s[i]; var d = s[(i + 1) % s.Length] - p; var ts = new List<float> { 0, 1 };
                for (int j = 0; j < o.Length; j++)
                {
                    var c = o[j]; var e = o[(j + 1) % o.Length] - c; float den = d.X * e.Y - d.Y * e.X;
                    if (MathF.Abs(den) < 1e-6f) continue;
                    var w = c - p; float t = (w.X * e.Y - w.Y * e.X) / den, f = (w.X * d.Y - w.Y * d.X) / den;
                    if (t > 0 && t < 1 && f >= 0 && f <= 1) { ts.Add(t); cuts++; }
                }
                ts.Sort();
                for (int k = 1; k < ts.Count; k++)
                    if (ts[k] - ts[k - 1] > 1e-5f && !InRing(o, p + d * ((ts[k] + ts[k - 1]) / 2))) keep.Add((p + d * ts[k - 1], p + d * ts[k]));
            }
        }
        Cut(a, b); Cut(b, a);
        if (cuts == 0) return InRing(b, a[0]) ? b : InRing(a, b[0]) ? a : null;
        // Außenrand verketten: ab dem Stück mit dem äußersten Punkt
        var cur = keep.MinBy(e => MathF.Min(e.P.X, e.Q.X)); var res = new List<Vector2>(); var first = cur.P;
        while (keep.Count > 0)
        {
            keep.Remove(cur); res.Add(cur.P);
            if (Vector2.Distance(cur.Q, first) < 0.02f) break;
            if (keep.Count == 0) return null;
            var next = keep.MinBy(e => Vector2.DistanceSquared(e.P, cur.Q));
            if (Vector2.Distance(next.P, cur.Q) > 0.02f) return null;
            cur = next;
        }
        // Punkte auf einer Geraden und winzige Kanten weg
        for (int i = res.Count - 1; i >= 0 && res.Count > 3; i--)
        {
            var p = res[(i + res.Count - 1) % res.Count]; var q = res[(i + 1) % res.Count];
            if (Dist(res[i], p, q) < 0.03f || Vector2.Distance(res[i], p) < 0.1f) res.RemoveAt(i);
        }
        return [.. res];
    }

    /// <summary>Kleine Kerben des Umrisses füllen (bis <see cref="Notch"/> m²) und winzige Ecken kappen: das Gelände darunter hat Quads
    /// von 1 × 2,5 m, kleinere Formen ergäben Zacken.</summary>
    internal static Vector2[] Smooth(Vector2[] ring)
    {
        var r = ring.ToList(); float area = 0;
        for (int i = 0; i < r.Count; i++) { var p = r[i]; var q = r[(i + 1) % r.Count]; area += p.X * q.Y - q.X * p.Y; }
        float sg = area > 0 ? 1 : -1;
        while (r.Count > 4)
        {
            int pick = -1; float best = 1;
            for (int i = 0; i < r.Count; i++)
            {
                var a = r[(i + r.Count - 1) % r.Count]; var b = r[i]; var c = r[(i + 1) % r.Count];
                float t = ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * sg / 2;      // > 0: Ecke nach außen
                float cost = t < 0 ? -t / Notch : t / Nib;
                if (cost < best) { best = cost; pick = i; }
            }
            if (pick < 0) break;
            r.RemoveAt(pick);
        }
        return [.. r];
    }
    public const float Notch = 4f, Nib = 0.3f;

    static float Dist(Vector2 p, Vector2 a, Vector2 b)
    {
        var e = b - a; float l2 = e.LengthSquared();
        return Vector2.Distance(p, a + e * (l2 < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, e) / l2, 0, 1)));
    }

    /// <summary>Ein Parkplatz: Raster der freien Fläche, darauf die Stellplätze.</summary>
    /// <summary>Drehung eines Knotens auf einer geneigten Fläche: Blick nach <paramref name="d"/>, samt Quer- und Längsneigung.</summary>
    internal static Quaternion On(Vector2 d, Vector2 grad) => Quaternion.CreateFromYawPitchRoll(MathF.Atan2(-d.Y, d.X) - MathF.PI / 2,
        MathF.Atan(Vector2.Dot(grad, d)), MathF.Atan(Vector2.Dot(grad, new Vector2(-d.Y, d.X))));

    /// <summary>Markierung schräger Lkw-Plätze (<see cref="TruckCurve"/>): Grundlinie ab <paramref name="o"/> in Richtung <paramref name="u"/>, die
    /// Plätze auf der Seite <paramref name="n"/>.</summary>
    internal static void TruckLines(Map map, Vector2 o, Vector2 u, Vector2 n, int stalls, Func<Vector2, float> top, Vector2 grad, uint seed)
    {
        var a = o + u * TruckLead; var b = a + u * ((stalls + 2) * TruckW);
        var cv = Curve.Add(map, new Vector3(a.X, top(a), a.Y), new Vector3(b.X, top(b), b.Y), TruckCurve);
        var sc = cv.Subcurves[0];
        sc.FirstPart = "start"; sc.CenterPartVariation = "var1"; sc.LastPart = "end"; sc.Look = "default";
        sc.Stretch = 1; sc.Scale = 1; sc.FixedStep = TruckW; sc.Seed = seed;
        sc.InvertGeometry = Vector2.Dot(n, new Vector2(-u.Y, u.X)) < 0;     // Plätze links der Kurve
        cv.UseLinearPath = true; cv.Collision = true; cv.Shadows = true; cv.ViewDistance = 400;
        cv.Node.Rotation = cv.ForwardNode.Rotation = On(u, grad);
    }

    internal sealed class Lot
    {
        const float Cell = 0.25f, Pad = 6f;
        readonly RestLotEntry src; readonly Vector2[] ring; readonly List<(RoadEntry Entry, List<Lane> P)> lanes;
        readonly Vector2 min; readonly int nx, nz;
        /// <summary>Je Zelle: Abstand zur nächsten Fahrgasse (Rand), Überstand über den Umriss, gesperrt.</summary>
        readonly float[] lane, over; readonly bool[] shut;
        /// <summary>Anliegende Fahrgassen: Straße, Seite (−1 links, +1 rechts), Punkte daran.</summary>
        public readonly List<(int Entry, int Side, bool[] At)> Sides = [];
        public readonly List<(Yards.Box Box, Vector2 In, int Stalls, int Entry)> Rows = [];
        public readonly List<(Vector2 O, Vector2 U, Vector2 N, int Stalls, int Entry)> Blocks = [];
        public readonly List<(Vector2 Front, Vector2 Dir, int Entry)> Rigs = [];
        public int Angled => Blocks.Sum(b => b.Stalls);
        public int Cars, Trucks;
        bool Hgv => src.Hgv is "yes" or "designated";

        public Lot(RestLotEntry src, Vector2[] ring, List<(RoadEntry Entry, List<Lane> P)> lanes, List<Vector2> forks,
                   List<(Vector2 A, Vector2 B, float Half)> others, List<Yards.Box> walls)
        {
            this.src = src; this.ring = ring; this.lanes = lanes;
            min = new Vector2(ring.Min(p => p.X), ring.Min(p => p.Y)) - new Vector2(Pad);
            var max = new Vector2(ring.Max(p => p.X), ring.Max(p => p.Y)) + new Vector2(Pad);
            nx = (int)MathF.Ceiling((max.X - min.X) / Cell); nz = (int)MathF.Ceiling((max.Y - min.Y) / Cell);
            lane = new float[nx * nz]; over = new float[nx * nz]; shut = new bool[nx * nz];
            bool Close(Vector2 p, float m) => p.X > min.X - m && p.X < max.X + m && p.Y > min.Y - m && p.Y < max.Y + m;
            var nl = lanes.SelectMany(l => l.P).Where(p => Close(p.C, 12)).ToList();
            var nf = forks.Where(p => Close(p, 6)).ToList();
            var no = others.Where(o => Close(o.A, 30) || Close(o.B, 30) || Dist((min + max) / 2, o.A, o.B) < Vector2.Distance(min, max)).ToList();
            var nw = walls.Where(w => Close(w.C, 30)).ToList();
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    var p = min + new Vector2(i + 0.5f, j + 0.5f) * Cell; int k = j * nx + i;
                    float d = float.MaxValue;
                    foreach (var l in nl) d = MathF.Min(d, Vector2.Distance(p, l.C) - l.Half);
                    lane[k] = d;
                    float o = InRing(ring, p) ? 0 : Edge(p);
                    over[k] = d + o <= Gap ? 0 : o;
                    shut[k] = nf.Any(f => Vector2.Distance(f, p) < 3.25f + ForkClear) || no.Any(s => Dist(p, s.A, s.B) < s.Half + RoadClear)
                              || nw.Any(w => w.Distance(p) < WallClear);
                }
            for (int e = 0; e < lanes.Count; e++)
                foreach (int side in new[] { -1, 1 })
                {
                    var P = lanes[e].P; var at = new bool[P.Count];
                    for (int k = 0; k < P.Count; k++) at[k] = Close(P[k].C, 8) && Depth(P[k], side) > 1.5f;
                    if (at.Count(x => x) * LaneStep >= 4) Sides.Add((e, side, at));
                }
        }

        float Edge(Vector2 p)
        {
            float best = float.MaxValue;
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) best = MathF.Min(best, Dist(p, ring[j], ring[i]));
            return best;
        }
        int At(Vector2 p)
        {
            int i = (int)MathF.Floor((p.X - min.X) / Cell), j = (int)MathF.Floor((p.Y - min.Y) / Cell);
            return i < 0 || j < 0 || i >= nx || j >= nz ? -1 : j * nx + i;
        }
        /// <summary>Tiefe des Platzes quer zur Fahrgasse, vom Fahrbahnrand bis zum Umriss.</summary>
        float Depth(Lane l, int side)
        {
            float t = 0.25f;
            for (; t < 40; t += 0.25f)
            {
                int k = At(l.C + l.R * side * (l.Half + t));
                if (k < 0 || over[k] > 0 || lane[k] < 0) break;
            }
            return t - 0.25f;
        }
        /// <summary>Größter Überstand über den Umriss, wenn der Punktsatz frei ist, sonst NaN.</summary>
        float Fit(IEnumerable<Vector2> pts, float clear, float maxOut)
        {
            float o = 0;
            foreach (var p in pts)
            {
                int k = At(p);
                if (k < 0 || shut[k] || lane[k] < clear || over[k] > maxOut) return float.NaN;
                o = MathF.Max(o, over[k]);
            }
            return o;
        }
        static IEnumerable<Vector2> Grid(Vector2 o, Vector2 a, Vector2 b, float step)
        {
            int m = Math.Max(1, (int)MathF.Ceiling(a.Length() / step)), n = Math.Max(1, (int)MathF.Ceiling(b.Length() / step));
            // Ecken zuerst: die meisten Lagen scheiden dort aus
            yield return o; yield return o + a; yield return o + b; yield return o + a + b;
            for (int i = 0; i <= m; i++) for (int j = 0; j <= n; j++) yield return o + a * ((float)i / m) + b * ((float)j / n);
        }
        void Shut(Vector2[] poly, float margin)
        {
            var lo = new Vector2(poly.Min(p => p.X), poly.Min(p => p.Y)) - new Vector2(margin); var hi = new Vector2(poly.Max(p => p.X), poly.Max(p => p.Y)) + new Vector2(margin);
            for (float x = lo.X; x <= hi.X + Cell; x += Cell)
                for (float z = lo.Y; z <= hi.Y + Cell; z += Cell)
                {
                    var p = new Vector2(x, z); int k = At(p);
                    if (k < 0 || shut[k]) continue;
                    if (InRing(poly, p)) shut[k] = true;
                    else for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++) if (Dist(p, poly[j], poly[i]) < margin) { shut[k] = true; break; }
                }
        }

        public void Fill()
        {
            if (Hgv) while (Blocks.Count < 4 && Slanted(Blocks.Count == 0 ? 2 : 1)) { }
            if (Blocks.Count > 0) return;
            // langer Streifen, zu schmal für Plätze quer zur Gasse: Lkw längs
            if (Length() >= StripL)
                foreach (var (e, side, at) in Sides.OrderByDescending(s => s.At.Count(x => x)))
                {
                    var depth = Enumerable.Range(0, at.Length).Where(k => at[k]).Select(k => Depth(lanes[e].P[k], side)).OrderBy(x => x).ToList();
                    if (depth[depth.Count / 2] < StripDepth && Lengthwise(e, side)) return;
                }
            while (Rows.Count < 20 && Row()) { }
        }

        /// <summary>Größte Ausdehnung des Umrisses.</summary>
        float Length() => ring.Max(a => ring.Max(b => Vector2.Distance(a, b)));

        /// <summary>Schrägplätze: so viele wie möglich; links einer Fahrgasse, sonst rechts.</summary>
        bool Slanted(int least)
        {
            foreach (int want in new[] { -1, 1 })
            {
                (float Score, Vector2 O, Vector2 U, Vector2 N, int Stalls, int Entry) best = (least - 1, default, default, default, 0, 0);
                foreach (var (e, side, at) in Sides.Where(s => s.Side == want))
                {
                    var P = lanes[e].P;
                    for (int k0 = 0; k0 < P.Count; k0 += 2)
                        for (int n = (int)((P.Count - 1 - k0) * LaneStep / TruckW); n >= least; n--)
                        {
                            int k1 = k0 + (int)(n * TruckW / LaneStep);
                            if (n <= best.Score || k1 >= P.Count || !at[k0] || !at[(k0 + k1) / 2]) continue;
                            var a = P[k0].C + P[k0].R * side * P[k0].Half; var b = P[k1].C + P[k1].R * side * P[k1].Half;
                            foreach (float ang in new[] { 0f, 2, -2, 4, -4, 6, -6, 8, -8, 10, -10, 12, -12 })
                            {
                                var u = Turn(Vector2.Normalize(b - a), ang); var nn = new Vector2(-u.Y, u.X) * side;
                                for (float off = 0.3f; off <= 3; off += 0.3f)
                                {
                                    var o = (a + b) / 2 + nn * off - u * (n * TruckW / 2);
                                    float over = Fit(Grid(o, u * (n * TruckW), (u + nn) * TruckDepth, 0.75f), LaneClear, 1f);
                                    if (float.IsNaN(over)) continue;
                                    float score = n - 0.3f * over - 0.03f * MathF.Abs(ang) - 0.05f * off;
                                    if (score > best.Score) best = (score, o, u, nn, n, e);
                                    break;
                                }
                            }
                        }
                }
                if (best.Stalls == 0) continue;
                var (_, O, U, N, S, _) = best;
                Blocks.Add((O, U, N, S, best.Entry));
                // vor den Plätzen bleibt die Ausfahrt frei: kein zweiter Block mit der Front dagegen
                Shut([O, O + U * (S * TruckW), O + U * (S * TruckW) + (U + N) * (TruckDepth + TruckExit), O + (U + N) * (TruckDepth + TruckExit)], RowGap);
                return true;
            }
            return false;
        }

        /// <summary>Lkw hintereinander längs der Fahrgasse.</summary>
        bool Lengthwise(int e, int side)
        {
            var P = lanes[e].P; int span = (int)(RigL / LaneStep);
            for (int k0 = 0; k0 + span < P.Count; k0++)
            {
                var l0 = P[k0]; var l1 = P[k0 + span];
                var a = l0.C + l0.R * side * l0.Half; var b = l1.C + l1.R * side * l1.Half;
                var u = Vector2.Normalize(b - a); var n = new Vector2(-u.Y, u.X) * side;
                for (float off = 0.2f; off <= 2; off += 0.1f)
                {
                    var o = (a + b) / 2 + n * off - u * (RigL / 2);
                    if (float.IsNaN(Fit(Grid(o, u * RigL, n * RigW, 0.5f), 0.2f, RigOut))) continue;
                    Rigs.Add((o + u * RigL + n * (RigW / 2), u, e));
                    Shut([o, o + u * (RigL + RigGap), o + u * (RigL + RigGap) + n * RigW, o + n * RigW], 0);
                    k0 += span + (int)(RigGap / LaneStep) - 1;
                    break;
                }
            }
            return Rigs.Count > 0;
        }

        /// <summary>Nächste Pkw-Reihe: viele Plätze, wenig Überstand, möglichst am hinteren Rand.</summary>
        bool Row()
        {
            const float depth = CarParks.RowDepth;
            (float Score, Yards.Box Box, Vector2 In, int Stalls, float Off, int Entry) best = (0.7f, default, default, 0, 0, 0);
            foreach (var (e, side, at) in Sides)
            {
                var P = lanes[e].P;
                for (int k0 = 0; k0 < P.Count; k0++)
                    for (int n = MaxStalls; n >= 2; n--)
                    {
                        float rl = CarParks.RowLen(n); int k1 = k0 + (int)(rl / LaneStep);
                        if (n <= best.Score || k1 >= P.Count || !at[(k0 + k1) / 2]) continue;
                        var a = P[k0].C + P[k0].R * side * P[k0].Half; var b = P[k1].C + P[k1].R * side * P[k1].Half;
                        foreach (float ang in new[] { 0f, 3, -3, 6, -6, 10, -10 })
                        {
                            var u = Turn(Vector2.Normalize(b - a), ang); var nn = new Vector2(-u.Y, u.X) * side;
                            for (float off = LaneClear; off <= MaxAisle; off += 0.25f)
                            {
                                var o = (a + b) / 2 + nn * off - u * (rl / 2);
                                float over = Fit(Grid(o, u * rl, nn * depth, 0.5f), LaneClear, MaxOut);
                                if (float.IsNaN(over)) { if (off > 5) break; continue; }
                                // Zufahrt von der Fahrgasse frei
                                if (Grid(o, u * rl, -nn * MathF.Max(0, off - LaneClear), 0.5f).Any(p => At(p) is var q && (q < 0 || shut[q]))) break;
                                float behind = 0;
                                var back = o + u * (rl / 2) + nn * depth;
                                while (behind < 10 && At(back + nn * (behind + 0.25f)) is var q && q >= 0 && !shut[q] && this.over[q] <= 0 && lane[q] > 0) behind += 0.25f;
                                float score = n - 0.5f * over - 0.1f * behind - 0.02f * MathF.Abs(ang);
                                if (score > best.Score) best = (score, new(o + u * (rl / 2) + nn * (depth / 2), u, rl / 2, depth / 2), -nn, n, off, e);
                            }
                        }
                    }
            }
            if (Debug && best.Stalls == 0) Console.Error.WriteLine($"RESTROW w{src.OsmWay} keine Reihe mehr; Seiten " + string.Join(", ", Sides.Select(s => $"{lanes[s.Entry].Entry.Id}/{s.Side} {s.At.Count(x => x) * LaneStep:0} m, Tiefe {string.Join(" ", Enumerable.Range(0, s.At.Length).Where(k => s.At[k] && k % 6 == 0).Select(k => Depth(lanes[s.Entry].P[k], s.Side).ToString("0.0")))}")));
            if (best.Stalls == 0) return false;
            Rows.Add((best.Box, best.In, best.Stalls, best.Entry));
            // belegt samt der Gasse davor
            var (c, uu, hl, hw) = (best.Box.C, best.Box.U, best.Box.HL, best.Box.HW);
            var near = c + best.In * (hw + best.Off); var far = c - best.In * hw;
            Shut([far - uu * hl, far + uu * hl, near + uu * hl, near - uu * hl], RowGap);
            if (Debug) Console.Error.WriteLine($"RESTROW w{src.OsmWay} {best.Stalls} Plätze, Wertung {best.Score:0.00}, {best.Off:0.0} m hinter der Fahrbahn");
            return true;
        }

        // ---- setzen --------------------------------------------------------------------------------------------------------------

        /// <summary>Asphalt unter einer Reihe, die über den OSM-Umriss ragt: Rechteck mit etwas Rand, vorn bis an die Fahrbahn.</summary>
        IEnumerable<Vector2[]> Bays()
        {
            const float m = 0.3f;
            foreach (var (b, n, _, _) in Rows)
            {
                float front = b.HW; while (front < b.HW + MaxAisle && At(b.C + n * front) is var k && k >= 0 && lane[k] > -0.3f) front += 0.25f;
                yield return [b.C - n * (b.HW + m) - b.U * (b.HL + m), b.C - n * (b.HW + m) + b.U * (b.HL + m), b.C + n * front + b.U * (b.HL + m), b.C + n * front - b.U * (b.HL + m)];
            }
            foreach (var r in Rigs) yield return RigBox(r).Corners(m);
        }

        /// <summary>Umriss der Fläche: OSM, an den Fahrgassen bis unter die Fahrbahn.</summary>
        Vector2[] Shape()
        {
            var g = ring;
            foreach (var bay in Bays()) if (bay.Any(q => At(q) is var k && k >= 0 && over[k] > 0.05f)) g = Union(g, bay) ?? g;
            g = Smooth(g);
            float area = 0;
            for (int i = 0; i < g.Length; i++) { var p = g[i]; var q = g[(i + 1) % g.Length]; area += p.X * q.Y - q.X * p.Y; }
            float sg = area > 0 ? 1 : -1;
            var near = Sides.SelectMany(s => lanes[s.Entry].P.Where((_, k) => s.At[k])).ToList();
            var pts = new List<(Vector2 P, bool Vertex, Vector2? On)>();
            for (int i = 0; i < g.Length; i++)
            {
                var a = g[i]; var d = g[(i + 1) % g.Length] - a; float len = d.Length();
                if (len < 1e-3f) continue;
                var o = new Vector2(d.Y, -d.X) * sg / len;
                int m = Math.Max(1, (int)MathF.Ceiling(len / LaneStep));
                for (int k = 0; k < m; k++)
                {
                    var p = a + d * ((float)k / m); Vector2? on = null;
                    if (near.Count > 0)
                    {
                        var l = near.MinBy(q => Vector2.DistanceSquared(q.C, p)); float dc = Vector2.Distance(l.C, p);
                        if (dc < l.Half || dc - l.Half < Gap && Vector2.Dot(o, l.C - p) > 0.5f * dc) on = l.C;
                    }
                    pts.Add((p, k == 0, on));
                }
            }
            var res = new List<Vector2>();
            for (int i = 0; i < pts.Count; i++)
            {
                var (p, vertex, on) = pts[i];
                bool step = pts[(i + 1) % pts.Count].On is null != on is null || pts[(i + pts.Count - 1) % pts.Count].On is null != on is null;
                if (on is null && !vertex && !step) continue;
                var q = on ?? p;
                if (res.Count == 0 || Vector2.Distance(res[^1], q) > 0.3f) res.Add(q);
            }
            // fast gerade Folgen auf der Fahrgasse zusammenfassen
            for (int i = res.Count - 2; i > 0; i--)
                if (Dist(res[i], res[i - 1], res[i + 1]) < 0.05f) res.RemoveAt(i);
            return [.. res];
        }

        static Yards.Box RigBox((Vector2 Front, Vector2 Dir, int Entry) r) => new(r.Front - r.Dir * (RigL / 2), r.Dir, RigL / 2, RigW / 2);

        /// <summary>Höhe der Fahrgasse neben der Strecke c ± u·half als Ausgleichsgerade: Höhe bei c, Steigung je m in Richtung u. Die Plätze
        /// stehen darauf quer waagrecht – sonst lägen ihre Linien im Hang.</summary>
        (float Y, float G) Beside(int e, Vector2 c, Vector2 u, float half)
        {
            var q = lanes[e].P.Where(l => Vector2.Distance(l.C, c) < half + 15).Select(l => (S: Vector2.Dot(l.C - c, u), Y: l.At(c))).Where(p => MathF.Abs(p.S) <= half + 1).ToList();
            if (q.Count == 0) { var l = lanes[e].P.MinBy(l => Vector2.DistanceSquared(l.C, c)); return (l.At(c), 0); }
            float ms = q.Average(p => p.S), my = q.Average(p => p.Y), ss = q.Sum(p => (p.S - ms) * (p.S - ms));
            float g = ss < 1 ? 0 : Math.Clamp(q.Sum(p => (p.S - ms) * (p.Y - my)) / ss, -CarParks.SlopeMax, CarParks.SlopeMax);
            return (my - g * ms, g);
        }

        /// <summary>Ausgleichsebene durch die Fahrgassen vor und hinter einem Block Schrägplätze; null, wenn der Platz nur auf einer Seite an
        /// einer liegt.</summary>
        (Vector2 C, float Y, Vector2 G)? Between(Vector2 o, Vector2 u, Vector2 n, int stalls)
        {
            var q = Sides.SelectMany(s => lanes[s.Entry].P.Where((_, k) => s.At[k]))
                         .Where(l => Vector2.Dot(l.C - o, u) is var a && a > -6 && a < stalls * TruckW + TruckDepth + 6).ToList();
            if (q.Count < 10 || q.Max(l => Vector2.Dot(l.C - o, n)) < TruckDepth || q.Min(l => Vector2.Dot(l.C - o, n)) > 0) return null;
            var c = q.Aggregate(Vector2.Zero, (a, l) => a + l.C) / q.Count; float my = q.Average(l => l.Y);
            double xx = 0, zz = 0, xz = 0, xh = 0, zh = 0;
            foreach (var l in q) { var d = l.C - c; float h = l.Y - my; xx += d.X * d.X; zz += d.Y * d.Y; xz += d.X * d.Y; xh += d.X * h; zh += d.Y * h; }
            double det = xx * zz - xz * xz;
            var g = new Vector2((float)((xh * zz - zh * xz) / det), (float)((zh * xx - xh * xz) / det));
            return det < 1 || g.Length() > CarParks.SlopeMax ? null : (c, my, g);
        }

        /// <summary>Setzt alles in die Karte; zurück: Umriss der Fläche.</summary>
        public Vector2[] Build(Map map, IntermediateFile input)
        {
            string kind = CarParks.KindFor(src.Surface);
            var shape = Shape();
            // Boden: unter den Plätzen Ebenen auf Höhe der Fahrgasse, aus der man hineinfährt; dazwischen weich (Abstandsgewichte) von den
            // Fahrbahnrändern ringsum zu diesen Ebenen
            var flats = new List<Yards.Flat>(); var blockFlat = new List<Yards.Flat>();
            foreach (var (o, u, n, stalls, e) in Blocks)
            {
                // Durchfahrstände: Ebene durch die Fahrgassen vorn und hinten
                var c = o + u * (stalls * TruckW / 2); var (y, along) = Beside(e, c, u, stalls * TruckW / 2); var g = u * along;
                if (Between(o, u, n, stalls) is { } pl) (y, g) = (pl.Y + Vector2.Dot(pl.G, c - pl.C), pl.G);
                var h = Vector2.Normalize(u + n);
                for (int j = 0; j < stalls; j++)      // je Platz ein Streifen unter 45°
                {
                    var m = o + u * ((j + 0.5f) * TruckW) + (u + n) * (TruckDepth / 2);
                    flats.Add(new(new Yards.Box(m, h, TruckDepth / MathF.Sqrt(2), TruckW / MathF.Sqrt(2) / 2), y - Sink + Vector2.Dot(g, m - c), g));
                }
                blockFlat.Add(new(new Yards.Box(c, u, 0, 0), y - Sink, g));
            }
            var rigFlat = new List<Yards.Flat>();
            foreach (var r in Rigs) { var b = RigBox(r); var (y, g) = Beside(r.Entry, b.C, b.U, b.HL); rigFlat.Add(new(b, y - Sink, b.U * g)); }
            flats.AddRange(rigFlat);
            var rowFlat = new List<Yards.Flat>();
            foreach (var (box, _, _, e) in Rows) { var (y, g) = Beside(e, box.C, box.U, box.HL); rowFlat.Add(new(box, y - Sink, box.U * g)); }
            flats.AddRange(rowFlat);
            var edge = lanes.SelectMany(l => l.P).Where(l => Near(l.C, 12)).ToArray();
            bool Near(Vector2 p, float m) => p.X > min.X - m && p.X < min.X + nx * Cell + m && p.Y > min.Y - m && p.Y < min.Y + nz * Cell + m;
            float Top(Vector2 p)                                              // sichtbarer Boden
            {
                float num = 0, den = 0;
                foreach (var f in flats)
                {
                    float d = f.Area.Distance(p);
                    if (d <= 0) return f.At(p);
                    float w = 2 / ((d + 0.05f) * (d + 0.05f)); num += w * f.At(p); den += w;
                }
                foreach (var f in forkFlats)
                {
                    if (f.Far(p, 12)) continue;
                    float d = f.Distance(p), y = f.At(p) - TerrainFill.FillDrop;
                    if (d <= 0) return y;
                    float w = 2 / ((d + 0.05f) * (d + 0.05f)); num += w * y; den += w;
                }
                foreach (var l in edge)
                {
                    float d = MathF.Max(0, Vector2.Distance(p, l.C) - l.Half) + 0.05f, w = LaneStep / (d * d * d);
                    num += w * (l.At(p) - Sink); den += w;
                }
                return num / den;
            }
            Yards.Rings.Add(new(shape, p => Top(p) + TerrainFill.FillDrop));
            foreach (var f in flats) Yards.Flats.Add(f with { Level = f.Level + TerrainFill.FillDrop });
            input.Landcover.Add(new LandcoverEntry { Osm = $"rest{src.OsmWay}", Kind = kind, Outer = [.. shape.Append(shape[0]).Select(p => new double[] { p.X, p.Y })] });
            TerrainFill.FineAreas.Add(shape); ParkEdges.Shapes.Add(shape); Junctions.DepotZones.Add([.. shape]);
            MapArea.Add(map, Polygon(shape, Top), MapAreaType.Visual);
            Vector3 V(Vector2 p, float y) => new(p.X, y, p.Y);
            foreach (var ((o, u, n, stalls, _), flat) in Blocks.Zip(blockFlat))
            {
                TruckLines(map, o, u, n, stalls, flat.At, flat.Grad, (uint)src.OsmWay);
                foreach (int j in Taken(stalls))
                {
                    var front = o + u * ((j + 0.5f) * TruckW) + (u + n) * TruckFront;
                    Vehicle(map, TruckPool, V(front, flat.At(front)), Vector2.Normalize(u + n), flat.Grad); Trucks++;
                }
            }
            if (Rigs.Count > 0)
            {
                // schmaler Streifen: ParkingTriggers setzt den Auslöser (Rasten) nur auf große Plätze
                var c = Rigs.Select(r => (A: r.Front - r.Dir * RigL, B: r.Front, N: new Vector2(-r.Dir.Y, r.Dir.X) * (RigW / 2 + 0.2f))).ToList();
                var poly = c.SelectMany(r => new[] { r.A + r.N, r.B + r.N }).Concat(Enumerable.Reverse(c).SelectMany(r => new[] { r.B - r.N, r.A - r.N })).ToList();
                var tr = Trigger.Add(map, Polygon(poly, Top));
                tr.Actions.Add(new TriggerAction { Name = new Token("hud_parking") });
            }
            foreach (int j in Taken(Rigs.Count, 1)) { Vehicle(map, TruckPool, V(Rigs[j].Front, Top(Rigs[j].Front)), Rigs[j].Dir, rigFlat[j].Grad); Trucks++; }
            foreach (var ((box, inward, stalls, _), flat) in Rows.Zip(rowFlat))
            {
                var f = new Vector2(-inward.Y, inward.X);
                float Y(Vector2 p) => flat.At(p);
                var back = box.C - inward * box.HW; float rl = box.HL * 2;
                var p0 = back - f * box.HL; var p1 = back + f * box.HL;
                if (kind is not ("carpark_gravel" or "carpark_dirt" or "carpark_grass" or "carpark_grasspaver"))
                {
                    var cv = Curve.Add(map, V(p0, Y(p0)), V(p1, Y(p1)), CarParks.LineCurve);
                    var sc = cv.Subcurves[0];
                    sc.FirstPart = CarParks.LineStart; sc.CenterPartVariation = CarParks.LineCenter; sc.LastPart = CarParks.LineEnd;
                    sc.Look = "default"; sc.Stretch = 1; sc.Scale = 1; sc.Seed = (uint)(src.OsmWay * 31 + stalls);
                    cv.ColorVariant = (Nibble)1; cv.UseLinearPath = true; cv.Collision = true; cv.Shadows = true; cv.ViewDistance = 200;
                    cv.Node.Rotation = cv.ForwardNode.Rotation = On(f, flat.Grad);
                }
                Cars += stalls;
                for (int k = 0; k < stalls; k++)
                {
                    var front = p0 + f * (CarParks.LineStartL + CarParks.LineStallW * (k + 0.5f)) + inward * CarParks.LineFront;
                    Vehicle(map, CarParks.CarPool, V(front, Y(front)), -inward, flat.Grad);
                }
            }
            // Seitenstreifen aus Asphalt, wo der Platz an die Fahrbahn stößt
            foreach (var (e, side, at) in Sides)
                foreach (var item in lanes[e].P.Select((l, k) => (l.Item, At: at[k])).GroupBy(x => x.Item))
                    if (item.Count(x => x.At) * 2 >= item.Count())
                        if (side < 0) item.Key.Right.LeftEdge = RestParking.Edge; else item.Key.Right.RightEdge = RestParking.Edge;
            return shape;
        }

        /// <summary>Belegte unter <paramref name="n"/> Lkw-Plätzen, fest je Parkplatz gestreut.</summary>
        IEnumerable<int> Taken(int n, int free = TruckFree)
        {
            int k = Math.Clamp((int)MathF.Round(n * TruckShare), 0, Math.Max(0, n - free));
            return Enumerable.Range(0, n).OrderBy(j => Hash(src.OsmWay * 131 + j)).Take(k).OrderBy(j => j);
        }
        static uint Hash(long v)
        {
            uint h = 2166136261;
            for (int i = 0; i < 8; i++) { h ^= (byte)(v >> (8 * i)); h *= 16777619; }
            return h ^ (h >> 15);
        }

        static void Vehicle(Map map, string pool, Vector3 front, Vector2 dir, Vector2 grad)
        {
            if (!CarParks.HookupsEnabled) return;
            var h = Hookup.Add(map, front, pool);
            h.Node.Rotation = On(dir, grad);
            h.NodeAlignment = HookupNodeAlignment.Front;
            h.FixedSeed = true;
        }
    }
}
