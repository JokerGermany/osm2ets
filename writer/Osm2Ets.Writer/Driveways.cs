using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Grundstückszufahrten (OSM service=driveway), die man von einer befahrbaren Straße aus sieht: schmale Wege ohne
/// Verkehr, nicht auf Karte und Navi. Sie gehören nicht zum Straßennetz – keine Kreuzung, kein Prefab, keine Teilung der
/// Straße; das Ende liegt knapp unter dem Fahrbahnrand. Gesetzt wird erst, wenn Straßen und Prefabs endgültig liegen.
/// Fehlt die zugehörige Straße (sie gehört zu einer höheren Stufe), hat das sichtbare Stück ein offenes Ende. Vor
/// Häusern, Parkplätzen und Firmen-Depots ist Schluss. Aus: OSM2ETS_NO_DRIVEWAYS=1.
/// </summary>
internal static class Driveways
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_DRIVEWAYS") != "1";
    public const string Prefix = "driveway";
    public const float Step = 1f;            // Abtastung der OSM-Linie (m)
    public const float Half = 2.25f;         // halbe Wegbreite
    public const float Tuck = 0.6f;          // so weit reicht das Ende unter den Fahrbahnrand
    public const float Sink = 0.03f;         // und liegt dort so viel tiefer als die Fahrbahn
    public const float Lift = 0.1f;          // dahinter so viel höher: über dem Straßengelände der Straße
    const int Flat = 5;                      // Abtastschritte ohne Gefälle: unter dem Rand und auf dem ebenen Streifen daneben (3 m)
    public const float SnapGap = 8f;         // Lücke zwischen OSM-Ende und (verschobener) Straße, die geschlossen wird
    public const float MinLength = 6f, RestMax = 15f, PointGap = 4f, MaxGrade = 0.15f;
    public const float SightRange = 150f, SightFar = 300f, EyeHeight = 2.5f, EyeStep = 4f, EyeSide = 2.25f, YardStep = 8f, StationReach = 30f, CheckEvery = 5f, TargetAbove = 0.3f;
    public const float WallGap = 0.3f, LaneHalf = 2.5f, MaxStep = 3f;

    /// <summary>OSM-Wege, die mit Kreuzungen im Straßennetz stehen (<see cref="Join"/>).</summary>
    public static readonly HashSet<long> InNetwork = [];
    /// <summary>Mitten der schmalen Kreuzungs-Prefabs, an denen nur Zufahrten oder Sichtstücke hängen (setzt der MapWriter nach der Planung).</summary>
    public static readonly List<Vector2> Forks = [];
    const int NetFlat = 8;                   // mit Kreuzung: so weit (m) eben ab der Achse (Arm des Prefabs)
    public const float ArmRoom = 13f;        // Platz (m) je Arm auf der Straße für ein schmales T-Prefab
    /// <summary>Anschlussbogen am Prefab: kleinster gewünschter Radius, kürzester und längster ersetzter Teil der Zufahrt (m).</summary>
    public const float LeadRadius = 12f, LeadMin = 10f, LeadMax = 45f, HugMin = 5f, WetCost = 3f, HouseCost = 4f;
    static List<BuildingEntry> _buildings = [];
    internal static List<BuildingEntry> Houses { get => _buildings; set => _buildings = value; }
    static List<Vector2[]> _water = [];
    public const float JunctionArm = 18f;    // Arm eines Landstraßen-Prefabs an der nächsten Kreuzung
    public const float MergeMax = 25f;       // höchstens so weit neben einer Einmündung der Gegenseite: Arm von deren Kreuzung
    public const float CrossArm = 10f;       // Arm der kleinen Kreuzung (rund 9 m) und 1 m gerade; den Bogen am fertigen Prefab legt Lead
    public static int Joined, Merged, NetBuilt;

    public static int Built, Open, Unseen, NoRoom;
    public static bool Is(RoadEntry r) => r.Id.StartsWith(Prefix, StringComparison.Ordinal);

    sealed record Seg(Vector2 A, Vector2 B, float YA, float YB, float Half);
    sealed record Box(Vector2 C, Vector2 U, float HL, float HW, float H);
    sealed class Line { public bool Far; public required List<Vector2> P; public required List<long> Ways; public string? Surface; }

    static Vector2 V2(double[] p) => p.Length == 3 ? new((float)p[0], (float)p[2]) : new((float)p[0], (float)p[1]);

    static (float D, float T) Dist(Vector2 q, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.LengthSquared();
        float t = l2 < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1);
        return (Vector2.Distance(q, a + ab * t), t);
    }

    static bool Inside(IReadOnlyList<Vector2> ring, Vector2 q)
    {
        bool c = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].Y > q.Y != ring[j].Y > q.Y
                && q.X < (ring[j].X - ring[i].X) * (q.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) c = !c;
        return c;
    }

    static float Length(List<Vector2> p) => Enumerable.Range(1, p.Count - 1).Sum(i => Vector2.Distance(p[i - 1], p[i]));

    /// <summary>So lang (m) ist das Ende einer Zufahrt jenseits der Straße höchstens, das entfällt (aus: OSM2ETS_NO_DRIVE_BEYOND=1).</summary>
    const float BeyondMax = 25f;
    static readonly bool UseBeyond = Environment.GetEnvironmentVariable("OSM2ETS_NO_DRIVE_BEYOND") != "1";

    /// <summary>Zufahrten, die in OSM Ende an Ende liegen (genau zwei, Knick unter 60°), zu einer Linie verbinden.</summary>
    static List<Line> Merge(List<DrivewayEntry> src)
    {
        var l = src.Where(d => d.Points.Count >= 2)
                   .Select(d => new Line { P = d.Points.Select(V2).ToList(), Ways = [d.OsmWay], Surface = d.Surface, Far = d.Far }).ToList();
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < l.Count && !again; i++)
                for (int j = i + 1; j < l.Count && !again; j++)
                {
                    if (l[i].Surface != l[j].Surface) continue;
                    foreach (var (ri, rj) in new[] { (false, false), (false, true), (true, false), (true, true) })
                    {
                        var a = ri ? Enumerable.Reverse(l[i].P).ToList() : l[i].P; var b = rj ? Enumerable.Reverse(l[j].P).ToList() : l[j].P;
                        if (Vector2.Distance(a[^1], b[0]) > 0.05f) continue;
                        if (l.Count(o => o.P.Any(q => Vector2.Distance(q, b[0]) < 0.05f)) != 2) continue;
                        var u = Vector2.Normalize(a[^1] - a[^2]); var v = Vector2.Normalize(b[1] - b[0]);
                        if (Vector2.Dot(u, v) < 0.5f) continue;
                        l[i] = new Line { P = [.. a, .. b.Skip(1)], Ways = [.. l[i].Ways, .. l[j].Ways], Surface = l[i].Surface, Far = l[i].Far || l[j].Far };
                        l.RemoveAt(j); again = true;
                        break;
                    }
                }
        }
        return l;
    }

    static float ToRing(List<Vector2> z, Vector2 q)
    {
        float d = float.PositiveInfinity;
        for (int i = 0; i < z.Count; i++) d = MathF.Min(d, Dist(q, z[i], z[(i + 1) % z.Count]).D);
        return d;
    }

    static List<Vector2> Resample(List<Vector2> p, float step)
    {
        float len = 0; for (int i = 1; i < p.Count; i++) len += Vector2.Distance(p[i - 1], p[i]);
        int n = Math.Max(1, (int)MathF.Round(len / step)); float st = len / n;
        var res = new List<Vector2> { p[0] };
        float acc = 0; int k = 1;
        for (int i = 1; i < p.Count; i++)
        {
            float d = Vector2.Distance(p[i - 1], p[i]);
            while (k < n && k * st <= acc + d) { res.Add(Vector2.Lerp(p[i - 1], p[i], (k * st - acc) / d)); k++; }
            acc += d;
        }
        res.Add(p[^1]);
        return res;
    }

    /// <summary>Baut die sichtbaren Zufahrten und gibt sie zurück (noch nicht in <paramref name="roads"/>).
    /// <paramref name="prefabLines"/>: Spurmitten der Prefabs, <paramref name="height"/>: Geländehöhe.</summary>
    public static List<RoadEntry> Plan(IntermediateFile input, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                                       List<RoadEntry> prefabLines, Func<float, float, float> height, bool network = false)
    {
        Built = Open = Unseen = NoRoom = 0;
        var result = new List<RoadEntry>();
        if (!Enabled || input.Driveways.Count == 0) return result;
        var segs = new List<Seg>(); var eyes = new List<Vector3>();
        void Add(RoadEntry r, Func<int, float> half, Func<int, bool> drive)
        {
            float acc = EyeStep;
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var a = MapWriter.ToVector(r.Points[k]); var b = MapWriter.ToVector(r.Points[k + 1]);
                segs.Add(new Seg(new(a.X, a.Z), new(b.X, b.Z), a.Y, b.Y, half(k)));
                if (!drive(k)) continue;
                float d = Vector3.Distance(a, b);
                for (float t = 0; t < d; t += 1)
                    if ((acc += 1) >= EyeStep)
                    {
                        // Fahrer auf beiden Spuren, nicht auf der Mittellinie
                        acc = 0;
                        var side = Vector3.Normalize(new Vector3(a.Z - b.Z, 0, b.X - a.X)) * EyeSide;
                        var e = Vector3.Lerp(a, b, t / d) + new Vector3(0, EyeHeight, 0);
                        eyes.Add(e + side); eyes.Add(e - side);
                    }
            }
        }
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st) || st.Length == 0) continue;
            RunEntry Run(int k) => r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1];
            // Gehwege sperren nicht: die Zufahrt quert sie
            if (Run(0).Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian" or "steps") continue;
            bool rail = MapWriter.IsRail(r);
            Add(r, k => st[Math.Min(k, st.Length - 1)].Width / 2,
                k => !rail && Run(k).Role != MappingConfig.VisibleRole && st[Math.Min(k, st.Length - 1)].Secret != true && !Run(k).Tunnel);
        }
        if (network)
        {
            // Firmenhöfe und Tankstellen (deren Prefabs stehen erst später): Raster auf dem Umriss,
            // bei Tankstellen samt StationReach m darum (das Prefab ist größer als die OSM-Fläche und liegt an der Straße)
            var yards = Junctions.DepotPlans.Select(d => (Ring: d.Zone.ToList(), d.Y, Reach: 0f))
                .Concat(input.Areas.Where(a => a.Kind == "fuel").Select(a => (Ring: a.Points.Select(V2).ToList(), Y: 0f, Reach: StationReach)));
            foreach (var (ring, y, reach) in yards.Where(q => q.Ring.Count >= 3))
                for (float x = ring.Min(p => p.X) + EyeStep - reach; x < ring.Max(p => p.X) + reach; x += YardStep)
                    for (float z = ring.Min(p => p.Y) + EyeStep - reach; z < ring.Max(p => p.Y) + reach; z += YardStep)
                        if ((Inside(ring, new(x, z)) || ToRing(ring, new(x, z)) < reach) && (y != 0 ? y : height(x, z)) is var h && !float.IsNaN(h)) eyes.Add(new(x, h + EyeHeight, z));
            // Arme der Kreuzungen, die später Prefabs sind: dort fährt man auch in Sichtstücke hinein
            var nodes = roads.Where(r => r.Role != MappingConfig.VisibleRole && !MapWriter.IsRail(r)).SelectMany(r => new[] { r.Start, r.End })
                .Where(e => e is { Kind: "node", OsmNode: not null }).Select(e => e!.OsmNode!.Value).ToHashSet();
            foreach (var r in roads.Where(r => r.Role == MappingConfig.VisibleRole && !MapWriter.IsRail(r)))
                foreach (var st in new[] { true, false })
                {
                    if ((st ? r.Start : r.End) is not { Kind: "node", OsmNode: long id } || !nodes.Contains(id)) continue;
                    if ((st ? r.Runs[0] : r.Runs[^1]).Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian" or "steps" or "track") continue;
                    var p = (st ? r.Points : Enumerable.Reverse(r.Points)).Select(MapWriter.ToVector).ToList();
                    float acc = 0;
                    for (int k = 0; k + 1 < p.Count && acc < JunctionArm; k++)
                    {
                        float d = Vector3.Distance(p[k], p[k + 1]);
                        for (float t = 0; t < d && acc + t < JunctionArm; t += EyeStep) eyes.Add(Vector3.Lerp(p[k], p[k + 1], t / d) + new Vector3(0, EyeHeight, 0));
                        acc += d;
                    }
                }
        }
        foreach (var r in prefabLines) Add(r, _ => r.Id == BridgeBodies.JunctionLineId ? LaneHalf : r.Runs[0].Lanes > 1 ? 8f : 4f, _ => true);
        int fixedSegs = segs.Count;
        var boxes = input.Buildings.Select(b =>
        {
            float a = (float)(b.Angle * Math.PI / 180);
            return new Box(V2(b.Center), new(MathF.Cos(a), MathF.Sin(a)), (float)b.Length / 2, (float)b.Width / 2,
                           (float)(b.Height ?? (b.Levels is double lv ? lv * 3 + 2 : 8)));
        }).ToList();
        var forest = Waterways.Index.Occluders(input.Forests, []);
        var closed = input.CarParks.Select(c => c.Points.Select(V2).ToList())
            .Concat(Junctions.DepotPlans.Select(d => d.Zone.ToList())).Where(z => z.Count >= 3).ToList();

        // Höhe der Straße, in deren Fahrbahn der Punkt liegt (Abstand zum Rand negativ), sonst nächste
        (float Edge, float Y, int I) Near(Vector2 q, float y)
        {
            (float, float, int) best = (float.PositiveInfinity, 0, -1);
            for (int i = 0; i < segs.Count; i++)
            {
                var (d, t) = Dist(q, segs[i].A, segs[i].B);
                if (d - segs[i].Half >= best.Item1) continue;
                float sy = segs[i].YA + (segs[i].YB - segs[i].YA) * t;
                if (MathF.Abs(sy - y) > MaxStep) continue;       // Brücke oder Damm: weder Hindernis noch Anschluss
                best = (d - segs[i].Half, sy, i);
            }
            return best;
        }
        bool InBox(Box b, Vector2 q, float gap)
        {
            var d = q - b.C;
            return MathF.Abs(Vector2.Dot(d, b.U)) < b.HL + gap && MathF.Abs(Vector2.Dot(d, new(-b.U.Y, b.U.X))) < b.HW + gap;
        }
        bool Seen(Vector2 q, float y, List<Box> near, float range)
        {
            var w = new Vector3(q.X, y + TargetAbove, q.Y);
            foreach (var e in eyes)
            {
                float len = Vector2.Distance(new(e.X, e.Z), q);
                if (len > range) continue;
                bool free = true;
                for (float s = 1; s < len - 1 && free; s += 1)
                {
                    float u = s / len; var p = Vector3.Lerp(e, w, u); var p2 = new Vector2(p.X, p.Z);
                    float g = height(p.X, p.Z);
                    if (float.IsNaN(g)) continue;
                    if (g > p.Y + 0.05f && s > 6 && s < len - 3) free = false;      // Raster direkt an Fahrbahn und Ziel ungenau
                    else if (s > Waterways.OccSkipEye && s < len - Waterways.OccSkipTarget && g + forest(p.X, p.Z) > p.Y) free = false;
                    else if (near.Any(b => g + b.H > p.Y && InBox(b, p2, 0))) free = false;
                }
                if (free) return true;
            }
            return false;
        }

        // erst Zufahrten an Straßen, dann die an schon gebauten Zufahrten (Abzweige)
        var pending = Merge(input.Driveways.Where(d => !InNetwork.Contains(d.OsmWay)).ToList());
        var unseen = new HashSet<Line>();
        // zuletzt die ohne Straße der Karte (die Straße gehört zu einer höheren Stufe), einzeln, die längste zuerst –
        // ihre Abzweige hängen danach an ihr
        bool open = false;
        while (pending.Count > 0)
        {
            bool progress = false;
            foreach (var line in open ? pending.OrderByDescending(l => Length(l.P)).ToList() : pending.ToList())
            {
                var pts = line.P;
                float yOf(Vector2 q) => height(q.X, q.Y);
                // Straße liegt nicht mehr genau am OSM-Knoten: das Ende geradeaus bis an den Fahrbahnrand verlängern
                List<Vector2> Reach(List<Vector2> p)
                {
                    float y = yOf(p[^1]);
                    if (float.IsNaN(y) || Near(p[^1], y).Edge is var e && (e <= -Tuck || e > SnapGap)) return p;
                    var u = Vector2.Normalize(p[^1] - p[^2]);
                    for (float t = 0.25f; t <= SnapGap + Tuck; t += 0.25f)
                        if (Near(p[^1] + u * t, y).Edge <= -Tuck) return [.. p, p[^1] + u * (t + 0.5f)];
                    return p;
                }
                if (!network) pts = Reach(pts); if (!network) pts = Enumerable.Reverse(Reach(Enumerable.Reverse(pts).ToList())).ToList();
                var s = Resample(pts, Step);
                var y0 = s.Select(yOf).ToArray();
                var nr = s.Select((q, i) => float.IsNaN(y0[i]) ? (Edge: float.PositiveInfinity, Y: 0f, I: -1) : Near(q, y0[i])).ToArray();
                bool Closed(int i) => float.IsNaN(y0[i]) || boxes.Any(b => InBox(b, s[i], WallGap)) || closed.Any(z => Inside(z, s[i]) || ToRing(z, s[i]) < Half);
                var road = nr.Select(n => n.Edge <= -Tuck).ToArray();
                var free = Enumerable.Range(0, s.Count).Select(i => !road[i] && !Closed(i)).ToArray();
                bool any = false, wasUnseen = false;
                for (int i = 0; i < s.Count; i++)
                {
                    if (!free[i]) continue;
                    int a = i, b = i; while (b + 1 < s.Count && free[b + 1]) b++;
                    i = b;
                    bool ra = a > 0 && road[a - 1], rb = b < s.Count - 1 && road[b + 1];
                    // kurzes Stück jenseits der Straße, an der die Zufahrt in OSM endet: Die Straße verläuft in der Karte weiter außen
                    if (UseBeyond && line.Ways.Count == 1 && (b - a) * Step <= BeyondMax && (ra && road.Skip(b + 1).All(x => x) && free.Take(a).Count(x => x) > b - a + 1 || rb && road.Take(a).All(x => x) && free.Skip(b + 1).Count(x => x) > b - a + 1)) continue;
                    // läuft dicht neben der Straße her (mehr als die ersten Meter): der Teil gehört nicht dazu
                    int along = Enumerable.Range(a, b - a + 1).Count(k => nr[k].Edge < Half);
                    if (along > 12 && along > (b - a + 1) / 2) continue;
                    if (!open && !ra && !rb || (b - a) * Step < MinLength) continue;
                    float range = line.Far ? SightFar : SightRange;      // weiter weg nur die, die deshalb dabei sind (lang und an einer Straße)
                    var cand = boxes.Where(x => Vector2.Distance(x.C, s[(a + b) / 2]) < range + (b - a) * Step + x.HL + x.HW).ToList();
                    int every = Math.Max(1, (int)(CheckEvery / Step));
                    var vis = Enumerable.Range(a, b - a + 1).Where(k => (k - a) % every == 0 || k == b).Where(k => Seen(s[k], y0[k], cand, range)).ToList();
                    if (vis.Count == 0) { wasUnseen = true; continue; }
                    // vom Anschluss bis zum letzten sichtbaren Punkt; kurze Reste bis zum Ende mitnehmen
                    int from = ra ? a : vis[0], to = rb ? b : vis[^1];
                    if ((from - a) * Step <= RestMax) from = a;
                    if ((b - to) * Step <= RestMax) to = b;
                    if ((to - from) * Step < MinLength) continue;
                    // fürs Straßennetz bis auf die Achse (OSM-Knoten), sonst bis unter den Fahrbahnrand
                    if (ra) from = network && road.Take(a).All(x => x) ? 0 : a - 1;
                    if (rb) to = network && road.Skip(b + 1).All(x => x) ? s.Count - 1 : b + 1;
                    var entry = Build(line, s, y0, from, to, ra ? nr[from].Y : null, rb ? nr[to].Y : null, any ? Built : 0, network);
                    result.Add(entry); any = true; Built++;
                    foreach (var k in Enumerable.Range(0, entry.Points.Count - 1))
                    {
                        var p = MapWriter.ToVector(entry.Points[k]); var q = MapWriter.ToVector(entry.Points[k + 1]);
                        segs.Add(new Seg(new(p.X, p.Z), new(q.X, q.Z), p.Y, q.Y, Half));
                    }
                }
                if (!any && wasUnseen) unseen.Add(line);
                if (!any) continue;
                pending.Remove(line); unseen.Remove(line); progress = true;
                if (open) { Open++; break; }
            }
            if (open && !progress) break;
            open = !progress;
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_DRIVEDBG") == "1")
            Console.Error.WriteLine($"DRIVE Plan network={network} Augen {eyes.Count}, gebaut {string.Join(" ", result.Select(r => r.Id))}, verdeckt {string.Join(" ", unseen.Select(l => l.Ways[0]))}, offen {string.Join(" ", pending.Select(l => l.Ways[0]))}");
        Unseen = unseen.Count; NoRoom = pending.Count - unseen.Count;
        return result;
    }

    static RoadEntry Build(Line line, List<Vector2> s, float[] ground, int from, int to, float? yFrom, float? yTo, int suffix, bool network)
    {
        int n = to - from + 1;
        var p = s.GetRange(from, n);
        // Ecken runden (gleitendes Mittel, Enden fest)
        for (int pass = 0; pass < 2; pass++)
        {
            var q = p.ToList();
            for (int i = 1; i < n - 1; i++) { int w = Math.Min(2, Math.Min(i, n - 1 - i)); q[i] = Enumerable.Range(i - w, 2 * w + 1).Select(k => p[k]).Aggregate(Vector2.Zero, (x, v) => x + v) / (2 * w + 1); }
            p = q;
        }
        // Höhe: Gelände geglättet; am Anschluss die Straße, von dort höchstens MaxGrade zum Gelände
        var y = new float[n];
        for (int i = 0; i < n; i++) { int w = Math.Min(4, Math.Min(i, n - 1 - i)); y[i] = Enumerable.Range(i - w, 2 * w + 1).Average(k => ground[from + k]); }
        float grade = MaxGrade, sink = network ? 0 : Sink, lift = network ? 0 : Lift;
        int flat = network ? NetFlat : Flat;
        if (yFrom is float f0 && yTo is float t0) grade = MathF.Max(grade, MathF.Abs(f0 - t0) / MathF.Max(1, n - 1 - 2 * flat));
        for (int i = 0; i < n; i++)
        {
            float da = Math.Max(0, i - flat) * Step * grade, db = Math.Max(0, n - 1 - i - flat) * Step * grade;
            float la = i < 1 ? -sink : i >= 3 ? lift : 0, lb = n - 1 - i < 1 ? -sink : n - 1 - i >= 3 ? lift : 0;
            if (yFrom is float f) y[i] = Math.Clamp(y[i], f + la - da, f + la + da);
            if (yTo is float t) y[i] = Math.Clamp(y[i], t + lb - db, t + lb + db);
        }
        int m = Math.Max(1, (int)MathF.Round((n - 1) * Step / PointGap));
        var pts = Enumerable.Range(0, m + 1).Select(k => (int)MathF.Round((float)k * (n - 1) / m)).Distinct()
                            .Select(i => new double[] { p[i].X, y[i], p[i].Y }).ToList();
        var r = new RoadEntry
        {
            Id = $"{Prefix}{line.Ways[0]}{(suffix > 0 ? $"_{suffix}" : "")}", Role = MappingConfig.VisibleRole,
            Start = new EndInfo { Kind = yFrom is null ? "cut" : "trimmed" }, End = new EndInfo { Kind = yTo is null ? "cut" : "trimmed" },
            Points = pts,
            Runs = [new RunEntry { From = 0, To = pts.Count - 1, Highway = "service", Service = "driveway", Role = MappingConfig.VisibleRole, Surface = line.Surface, OsmWays = [.. line.Ways] }],
        };
        r.LengthM = Interchanges.ArcLengthOf(r);
        return r;
    }

    /// <summary>Zufahrten und schmal gebaute Sichtstücke bekommen den engen Anschlussbogen (<see cref="Lead"/>).</summary>
    public static bool TightLead(RoadEntry r) => Is(r) || r.Runs.All(x => x.Narrow);

    /// <summary>Zufahrt am Prefab-Knoten in dessen Richtung beginnen lassen und im Bogen auf ihre Linie zurückführen: der
    /// kürzeste Bogen mit Radius ab <see cref="LeadRadius"/>, sonst der mit dem größten Radius; nicht durch Häuser. Der
    /// Bogen der Landstraßen (<see cref="Interchanges.SetHead"/>) schnitte enge Schleifen ab. Mit <paramref name="hug"/>
    /// (Schotterwege) zählt stattdessen, dass der Weg möglichst nah an seiner Linie bleibt: der Bogen mit der kleinsten Fläche
    /// zwischen beiden, auch auf einen Punkt mitten in einem Abschnitt; Radien unter <paramref name="hug"/> m und Gewässer
    /// kosten extra, unter <see cref="HugMin"/> m Radius geht keiner. <paramref name="houses"/>: Führt kein Bogen an den Häusern vorbei (der
    /// Weg liegt schon in OSM dicht an der Wand), den nehmen, der sie am wenigsten berührt.</summary>
    public static bool Lead(RoadEntry r, bool atStart, Vector3 node, Vector3 dirOut, float hug = 0, bool houses = false)
    {
        if (hug > 0) Junctions.Densify(r, PointGap);
        if ((LeadCurve(r, atStart, node, dirOut, hug) ?? (houses ? LeadCurve(r, atStart, node, dirOut, hug, true) : null)) is not var (best, bestK)) return false;
        var p = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(MapWriter.ToVector).ToList();
        var line = Resample(best, PointGap);
        var np = line.Select((x, i) => new double[] { x.X, node.Y + (p[bestK].Y - node.Y) * i / (line.Count - 1), x.Y }).ToList();
        np.AddRange(p.Skip(bestK + 1).Select(v => new double[] { v.X, v.Y, v.Z }));
        int shift = line.Count - 1 - bestK;                  // neuer Index = alter Index + shift
        if (atStart) foreach (var x in r.Runs) { if (x.From > 0) x.From += shift; x.To += shift; }
        else { np.Reverse(); r.Runs[^1].To = np.Count - 1; }
        r.Points = np;
        r.LengthM = Len(r);
        return true;
    }

    /// <summary>Anschlussbogen für <see cref="Lead"/> und der Index des Punkts (vom Prefab aus gezählt), an dem er die Linie trifft.</summary>
    static (List<Vector2> Curve, int K)? LeadCurve(RoadEntry r, bool atStart, Vector3 node, Vector3 dirOut, float hug, bool houses = false)
    {
        var p = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(MapWriter.ToVector).ToList();
        var a = new Vector2(node.X, node.Z); var u = Vector2.Normalize(new Vector2(dirOut.X, dirOut.Z));
        var line0 = p.Select(v => new Vector2(v.X, v.Z)).ToList();
        float acc = 0, bestR = 0, bestOff = float.MaxValue; int bestK = -1; List<Vector2>? best = null;
        // der Bogen ersetzt nur Punkte des ersten Abschnitts (gleiche Klasse, keine Brücke)
        int first = r.Runs.Count == 0 ? 0 : atStart ? r.Runs[0].To : p.Count - 1 - r.Runs[^1].From;
        var ponds = hug > 0 ? _water.Where(w => w.Any(q => Vector2.Distance(q, a) < LeadMax * 2)).ToList() : [];
        float[] grips = hug > 0 ? [0.25f, 0.35f, 0.5f, 0.7f, 0.9f] : [0.35f, 0.5f, 0.7f];
        for (int k = 1; k < p.Count; k++)
        {
            acc += Vector3.Distance(p[k - 1], p[k]);
            if (acc < LeadMin) continue;
            if (acc > LeadMax || k > first) break;
            var f = line0[k]; float d = Vector2.Distance(a, f);
            if (d < 5) continue;
            var q = k + 1 < p.Count ? p[k + 1] : p[k]; var o = k + 1 < p.Count ? p[k] : p[k - 1];
            var t = Vector2.Normalize(new Vector2(q.X - o.X, q.Z - o.Z));
            foreach (float h in grips)
                foreach (float h2 in hug > 0 ? grips : [h])
                {
                    Vector2 c1 = a + u * d * h, c2 = f - t * d * h2;
                    var c = Enumerable.Range(0, 41).Select(i => { float w = i / 40f, v = 1 - w; return v * v * v * a + 3 * v * v * w * c1 + 3 * v * w * w * c2 + w * w * w * f; }).ToList();
                    float rad = float.PositiveInfinity;
                    for (int i = 2; i + 2 < c.Count; i += 2)
                    {
                        float la = Vector2.Distance(c[i - 2], c[i]), lb = Vector2.Distance(c[i], c[i + 2]), lc = Vector2.Distance(c[i - 2], c[i + 2]);
                        float s2 = MathF.Abs((c[i].X - c[i - 2].X) * (c[i + 2].Y - c[i - 2].Y) - (c[i].Y - c[i - 2].Y) * (c[i + 2].X - c[i - 2].X)) * 2;
                        if (s2 > 1e-6f) rad = MathF.Min(rad, la * lb * lc / s2);
                    }
                    float off = 0;
                    if (hug > 0 && rad >= HugMin)
                    {
                        // Fläche zwischen Bogen und Linie (m²), dazu die Fläche im Gewässer
                        for (int i = 1; i < c.Count; i++)
                            off += Vector2.Distance(c[i - 1], c[i]) * (Enumerable.Range(0, Math.Min(k + 1, line0.Count - 1)).Min(j => Dist(c[i], line0[j], line0[j + 1]).D) + WetCost * Wet(c[i], ponds));
                        off *= MathF.Max(1, hug / rad * hug / rad);
                        if (houses) off += HouseCost * c.Count(x => _buildings.Any(b => NearHouse(b, x)));
                        if (off >= bestOff) continue;
                    }
                    else if (rad <= bestR || bestOff < float.MaxValue) continue;
                    if (!houses && c.Any(x => _buildings.Any(b => NearHouse(b, x)))) continue;
                    bestR = rad; bestK = k; best = c; if (off > 0) bestOff = off;
                }
            if (hug == 0 && bestR >= LeadRadius) break;
        }
        return best is null ? null : (best, bestK);
    }

    /// <summary>So viel mehr Fläche (m²) läge ein Schotterweg im Gewässer, wenn er vom Knoten <paramref name="anchor"/> über den
    /// Prefab-Arm <paramref name="center"/> – <paramref name="node"/> und den Anschlussbogen liefe statt auf seiner Linie.</summary>
    public static float WetGain(RoadEntry r, bool atStart, Vector3 center, Vector3 node, Vector3 dirOut, float hug)
    {
        Vector2 c = new(center.X, center.Z), n = new(node.X, node.Z);
        var ponds = _water.Where(w => w.Any(q => Vector2.Distance(q, n) < LeadMax * 2)).ToList();
        if (ponds.Count == 0) return 0;
        float Area(IReadOnlyList<Vector2> l) => Enumerable.Range(1, Math.Max(0, l.Count - 1)).Sum(i => Vector2.Distance(l[i - 1], l[i]) * Wet((l[i - 1] + l[i]) / 2, ponds));
        var copy = new RoadEntry { Id = r.Id, Points = [.. r.Points], Runs = [.. r.Runs.Select(x => x.Span(x.From, x.To))] };
        Junctions.Densify(copy, 2);
        var old = (atStart ? copy.Points : Enumerable.Reverse(copy.Points)).Select(V2).ToList();
        var arm = Enumerable.Range(0, 5).Select(i => Vector2.Lerp(c, n, i / 4f)).ToList();
        if (LeadCurve(copy, atStart, node, dirOut, hug) is not var (curve, k)) return Area(arm);
        return Area([.. arm, .. curve.Skip(1)]) - Area(old.Take(k + 1).ToList());
    }

    /// <summary>So weit (m) ragt ein Schotterweg mit der Achse durch <paramref name="q"/> über das Ufer (höchstens seine Breite).</summary>
    static float Wet(Vector2 q, List<Vector2[]> ponds)
    {
        float worst = 0;
        foreach (var w in ponds)
        {
            float d = Enumerable.Range(0, w.Length).Min(i => Dist(q, w[i], w[(i + 1) % w.Length]).D);
            worst = MathF.Max(worst, MathF.Min(2 * Half, Half + (Inside(w, q) ? d : -d)));
        }
        return worst;
    }

    static bool NearHouse(BuildingEntry b, Vector2 q) => InHouse(b, q, Half);

    /// <summary>So viele Häuser stehen auf den ersten <paramref name="reach"/> m einer Straße in der Fahrbahn (<paramref name="margin"/> m um ihre Mitte).</summary>
    public static int HousesHit(List<double[]> points, bool atStart, float reach, float margin = 3)
    {
        var hit = new HashSet<int>(); double acc = 0; int n = points.Count;
        for (int k = 1; k < n && acc < reach; k++)
        {
            Vector2 a = new((float)points[atStart ? k - 1 : n - k][0], (float)points[atStart ? k - 1 : n - k][2]), b = new((float)points[atStart ? k : n - 1 - k][0], (float)points[atStart ? k : n - 1 - k][2]);
            float len = Vector2.Distance(a, b); int m = Math.Max(1, (int)(len / 2));
            for (int i = 0; i <= m && acc + len * i / m <= reach; i++)
            {
                var q = Vector2.Lerp(a, b, i / (float)m);
                for (int h = 0; h < _buildings.Count; h++) if (InHouse(_buildings[h], q, margin)) hit.Add(h);
            }
            acc += len;
        }
        return hit.Count;
    }

    static bool InHouse(BuildingEntry b, Vector2 q, float margin)
    {
        float a = (float)(b.Angle * Math.PI / 180); var d = q - V2(b.Center); var u = new Vector2(MathF.Cos(a), MathF.Sin(a));
        return MathF.Abs(Vector2.Dot(d, u)) < b.Length / 2 + margin && MathF.Abs(Vector2.Dot(d, new(-u.Y, u.X))) < b.Width / 2 + margin;
    }

    /// <summary>Breiter (m) laut OSM ist eine Straße nicht mehr schmal; so nah (m) an einer Firmenfläche liegt sie im Gewerbegebiet.</summary>
    public const double NarrowWidth = 5.5; public const float SiteReach = 30f, DenseEnds = 40f;
    public static bool UseNarrowMinor = Environment.GetEnvironmentVariable("OSM2ETS_NO_NARROW_MINOR") != "1";

    /// <summary>
    /// Wohn- und Nebenstraßen, die nur Sichtstück sind und in OSM weder zwei Fahrstreifen noch eine Markierung haben, sind in Wirklichkeit
    /// vier bis fünf Meter breit: schmal bauen (Zuordnung "narrow"). In Gewerbegebieten (mindestens die Hälfte des OSM-Wegs auf oder neben
    /// einer Firmenfläche) fahren Lkw, dort bleiben sie breit. Gibt ihre Länge (km) zurück.
    /// </summary>
    public static double NarrowMinor(List<RoadEntry> roads, List<CompanyEntry> sites)
    {
        if (!UseNarrowMinor) return 0;
        double km = 0; var rings = sites.Where(s => s.Points.Count > 2).Select(s => s.Points.Select(V2).ToArray()).ToList();
        // je OSM-Weg entscheiden: Er ist in der Karte in Stücke geteilt, und die sollen gleich breit sein
        var all = new List<(RunEntry X, long Way, double Len)>(); var share = new Dictionary<long, (double Len, double Near)>();
        foreach (var r in roads)
            foreach (var x in r.Runs)
            {
                if (x.Role != MappingConfig.VisibleRole || x.Markings != false || x.Oneway || x.Lanes > 1 || x.Width > NarrowWidth
                    || x.Highway is not ("residential" or "living_street" or "unclassified" or "road")) continue;
                double len = 0, near = 0;
                for (int k = x.From; k < x.To; k++)
                {
                    var a = V2(r.Points[k]); var b = V2(r.Points[k + 1]); double l = Vector2.Distance(a, b); len += l;
                    if (rings.Any(w => Inside(w, (a + b) / 2) || Enumerable.Range(0, w.Length).Any(i => Dist((a + b) / 2, w[i], w[(i + 1) % w.Length]).D < SiteReach))) near += l;
                }
                long way = x.OsmWays.FirstOrDefault(); var s = share.GetValueOrDefault(way); share[way] = (s.Len + len, s.Near + near);
                all.Add((x, way, len));
            }
        foreach (var (x, way, len) in all)
            if (share[way] is var s && s.Near <= s.Len / 2) { x.Narrow = true; km += len / 1000; }
        foreach (var r in roads.Where(r => r.Runs.Count > 0 && r.Runs.All(x => x.Narrow))) { MapWriter.Subdivide(r, PointGap, DenseEnds); r.LengthM = Len(r); }     // dichtere Punkte für die engen Anschlussbögen
        return km;
    }

    static bool CanNarrow(RoadEntry r) => r.Role == MappingConfig.VisibleRole && r.Runs.All(x => x is { Oneway: false, Lanes: null, Width: null, Bridge: false, Tunnel: false }
        && x.Highway is "residential" or "living_street" or "service" or "unclassified" or "road");

    /// <summary>Kürzeste Verbindung (m) zweier Kreuzungen mit breiten Seitenarmen (je 18 m).</summary>
    public const float WideLink = 36f;

    /// <summary>
    /// Zwei Kreuzungen dicht hintereinander, verbunden durch eine Wohn- oder Nebenstraße, die nur Sichtstück ist: Für breite Kreuzungen
    /// reicht die Verbindung nicht, eine entfiele. Dann werden die Straßen dieser Art an beiden Knoten schmal gebaut (kleine Kreuzungen,
    /// Arme von 8 bis 10 m), jede bis zu ihrer nächsten Kreuzung.
    /// </summary>
    /// <returns>Zahl der Verbindungen.</returns>
    public static int NarrowLinks(List<RoadEntry> roads)
    {
        var at = new Dictionary<long, List<RoadEntry>>();
        foreach (var r in roads.Where(r => !Overlaps.IsFoot(r.Runs[0]) && !MapWriter.IsRail(r)))
            foreach (var e in new[] { r.Start, r.End })
                if (e is { Kind: "node", OsmNode: long id }) (at.TryGetValue(id, out var l) ? l : at[id] = []).Add(r);
        static IEnumerable<long> Nodes(RoadEntry r) => new[] { r.Start, r.End }.Where(e => e is { Kind: "node", OsmNode: not null }).Select(e => e!.OsmNode!.Value);
        int n = 0;
        foreach (var link in roads.Where(r => !Is(r) && r.Runs[0].Highway != "service" && CanNarrow(r) && Len(r) < WideLink && Nodes(r).Count() == 2 && Nodes(r).All(x => at[x].Count >= 3)).ToList())
        {
            var todo = new Queue<RoadEntry>(Nodes(link).SelectMany(x => at[x])); var seen = new HashSet<RoadEntry>();
            while (todo.TryDequeue(out var r))
            {
                if (!CanNarrow(r) || !seen.Add(r)) continue;
                foreach (var x in r.Runs) x.Narrow = true;
                if (r.Runs.Count == 1 && Len(r) >= WideLink) { MapWriter.Subdivide(r, PointGap); r.LengthM = Len(r); }     // dichtere Punkte für den engen Anschlussbogen
                foreach (long x in Nodes(r)) if (at[x].Count == 2) foreach (var o in at[x]) todo.Enqueue(o);
            }
            n++;
        }
        return n;
    }

    static double Len(RoadEntry r) => Interchanges.ArcLengthOf(r);

    static Vector2 Dir(RoadEntry r, bool atStart, float reach)
    {
        var p = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        var a = V2(p[0]); var q = p.Skip(1).Select(V2).FirstOrDefault(x => Vector2.Distance(x, a) >= reach, V2(p[^1]));
        return q == a ? Vector2.Zero : Vector2.Normalize(q - a);
    }

    /// <summary>
    /// Zufahrten vor der Kreuzungsplanung ins Straßennetz hängen: die Straße (oder eine andere Zufahrt) wird am Abzweig
    /// geteilt und bekommt einen Knoten; Prefab, Kürzen und Verbinden übernehmen die üblichen Schritte. Ohne Platz für die
    /// Arme (<see cref="ArmRoom"/>) wird sie Arm einer nahen Einmündung der Gegenseite (<see cref="MergeMax"/>). Geht auch
    /// das nicht, setzt sie später <see cref="Plan"/> ohne Kreuzung. Aus: OSM2ETS_NO_DRIVEWAY_JUNCTIONS=1.
    /// </summary>
    public static int Join(IntermediateFile input, List<RoadEntry> roads, Func<RunEntry, ResolvedStyle> resolve, Func<float, float, float> height)
    {
        _buildings = input.Buildings; _water = input.Water.Select(w => w.Outer.Select(V2).ToArray()).Where(w => w.Length > 2).ToList();
        InNetwork.Clear(); Joined = Merged = NetBuilt = 0;
        if (!Enabled || input.Driveways.Count == 0 || Environment.GetEnvironmentVariable("OSM2ETS_NO_DRIVEWAY_JUNCTIONS") == "1") return 0;
        var styles = new Dictionary<RoadEntry, ResolvedStyle[]>();
        foreach (var r in roads)
            styles[r] = Enumerable.Range(0, r.Points.Count - 1).Select(k => resolve(r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1])).ToArray();
        var own = Plan(input, roads, styles, [], height, true);
        foreach (var e in own) foreach (var x in e.Runs) x.FieldArm = true;       // zählt an Knoten als Straße, nicht als Nebenweg
        static bool Usable(RunEntry x) => !x.Oneway && !x.Bridge && !x.Tunnel && x.Highway is "primary" or "secondary" or "tertiary" or "unclassified"
            or "residential" or "living_street" or "road" or "service" or "track" && !(x.Highway == "track" && Junctions.IsDirtTrack(x)) && (x.Lanes is null or <= 2);
        long next = -8_000_000_000_000;
        var failed = new List<RoadEntry>(); var joinedNow = new HashSet<RoadEntry>(); var done = new HashSet<(RoadEntry, bool)>();

        // Straße (nicht Zufahrt) bzw. Zufahrt, auf deren Achse der Punkt liegt: Bogenlänge dort
        (RoadEntry R, double S)? Target(RoadEntry e, bool atStart, bool driveway)
        {
            var q = V2(atStart ? e.Points[0] : e.Points[^1]); double y = (atStart ? e.Points[0] : e.Points[^1])[1];
            (RoadEntry, double)? best = null; float bd = 1.5f;
            foreach (var r in driveway ? own : roads.Where(r => !Is(r) && !MapWriter.IsRail(r)).ToList())
            {
                double acc = 0, total = Len(r);
                for (int k = 0; k + 1 < r.Points.Count; k++)
                {
                    var a = V2(r.Points[k]); var b = V2(r.Points[k + 1]); float l = Vector2.Distance(a, b);
                    var (d, t) = Dist(q, a, b); double s = acc + l * t;
                    acc += l;
                    if (r == e && (atStart ? s : total - s) < ArmRoom) continue;       // eigener Anfang
                    if (d < bd && Math.Abs(r.Points[k][1] - y) < MaxStep && (r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) is { } run && Usable(run))) { bd = d; best = (r, s); }
                }
            }
            return best;
        }
        void Say(string t) { if (Environment.GetEnvironmentVariable("OSM2ETS_DRIVEDBG") == "1") Console.Error.WriteLine("DRIVE " + t); }
        void SetEnd(RoadEntry e, bool atStart, double[] p, long node)
        {
            e.Points[atStart ? 0 : e.Points.Count - 1] = [p[0], p[1], p[2]];
            var end = new EndInfo { Kind = "node", OsmNode = node };
            if (atStart) e.Start = end; else e.End = end;
            e.LengthM = Len(e);
        }
        bool Attach(RoadEntry e, bool atStart, RoadEntry r, double s, List<RoadEntry> into)
        {
            double L = Len(r);
            if (s < 1.5 || s > L - 1.5)
            {
                bool st = s < 1.5; var end = st ? r.Start : r.End;
                if (end is not { Kind: "node", OsmNode: long n0 })
                {
                    if (!Is(r)) return false;
                    n0 = next--;
                    end = new EndInfo { Kind = "node", OsmNode = n0 };
                    if (st) r.Start = end; else r.End = end;
                }
                // schon ein Knoten: dazu, wenn dort nur Zufahrten hängen und noch ein Arm frei ist
                else if (n0 > next && n0 > -8_000_000_000_001 || own.Count(o => o.Start?.OsmNode == n0 || o.End?.OsmNode == n0) >= 4
                         || roads.Any(o => !Is(o) && (o.Start?.OsmNode == n0 || o.End?.OsmNode == n0))) return false;
                SetEnd(e, atStart, st ? r.Points[0] : r.Points[^1], n0);
                return true;
            }
            // Landstraße: an einer Kreuzung am Ende braucht deren Arm (18 m) zusätzlich Platz; mündet dort nur ein Fußweg, gibt es kein Prefab
            double Room(EndInfo? end) => ArmRoom + (resolve(r.Runs[0]).RoadType is not ("ger4" or "ger5") && end is { Kind: "node", OsmNode: long id }
                && roads.Count(o => o.Start?.OsmNode == id && !Headroom.Foot(o.Runs[0]) || o.End?.OsmNode == id && !Headroom.Foot(o.Runs[^1])) >= 3 ? JunctionArm : 0);
            if (s < Room(r.Start) || s > L - Room(r.End) || Len(e) < ArmRoom) return false;
            double acc = 0; var u = Vector2.Zero;
            for (int k = 0; k + 1 < r.Points.Count; k++) { var a = V2(r.Points[k]); var b = V2(r.Points[k + 1]); acc += Vector2.Distance(a, b); u = Vector2.Normalize(b - a); if (acc >= s) break; }
            if (MathF.Abs(Vector2.Dot(u, Dir(e, atStart, 8))) > MathF.Cos(40 * MathF.PI / 180)) return false;       // zu spitz für ein T
            bool self = r == e;
            var far = Junctions.SplitAtArc(r, s, next);
            if (far is null) return false;
            foreach (var x in far.Runs) x.FieldArm = Is(r);
            into.Add(far);
            SetEnd(self && !atStart ? far : e, atStart, far.Points[0], next--);
            return true;
        }
        // kein Platz, weil dicht daneben auf der Gegenseite eine Einmündung liegt: vierter Arm dieser Kreuzung
        bool ToNeighbour(RoadEntry e, bool atStart, RoadEntry r, double s)
        {
            double L = Len(r); bool st = s <= L - s;
            if ((st ? s : L - s) > MergeMax || (st ? r.Start : r.End) is not { Kind: "node", OsmNode: long n }) return false;
            // auch eine Einmündung, die selbst erst durch eine Zufahrt entstanden ist (die steht noch nicht in roads)
            var arms = roads.Concat(own).SelectMany(o => new[] { (R: o, S: true), (R: o, S: false) }).Where(o => (o.S ? o.R.Start : o.R.End) is { Kind: "node" } i && i.OsmNode == n).ToList();
            if (arms.Count != 3 || arms.Any(a => a.R.Closed || !Usable(a.S ? a.R.Runs[0] : a.R.Runs[^1]))) return false;
            var u = Dir(r, st, 10);
            var side = arms.Where(a => a.R != r).OrderBy(a => MathF.Abs(Vector2.Dot(Dir(a.R, a.S, 10), u))).First();
            if (MathF.Abs(Vector2.Dot(Dir(side.R, side.S, 10), u)) > 0.7f) return false;
            var c3 = st ? r.Points[0] : r.Points[^1]; var c = V2(c3);
            var arm = new Vector2(-u.Y, u.X);
            var tail = V2(atStart ? e.Points[^1] : e.Points[0]); var p0 = V2(atStart ? e.Points[0] : e.Points[^1]);
            var off = (tail + p0) / 2 - c;
            if (Vector2.Dot(off, arm) < 0) arm = -arm;
            if (Vector2.Dot(Dir(side.R, side.S, 10), arm) > 0) return false;             // gleiche Seite wie die Einmündung
            var a0 = c + arm * CrossArm;
            var pts = (atStart ? e.Points : Enumerable.Reverse(e.Points)).ToList();
            // Bogen vom Kreuzungsarm auf die Zufahrt: der erste Punkt mit genug Abstand und ohne Kehre
            for (int k = 1; k < pts.Count; k++)
            {
                var f = V2(pts[k]); float span = Vector2.Distance(a0, f);
                if (span < 12 || Vector2.Dot(Vector2.Normalize(f - a0), arm) < 0.2f) continue;
                var t = k + 1 < pts.Count ? Vector2.Normalize(V2(pts[k + 1]) - f) : Vector2.Normalize(f - V2(pts[k - 1]));
                if (Vector2.Dot(t, Vector2.Normalize(f - a0)) < 0.3f) continue;
                Vector2 c1 = a0 + arm * span * 0.35f, c2 = f - t * span * 0.35f;
                int m = Math.Max(3, (int)(span / PointGap));
                var np = new List<double[]> { new[] { c3[0], c3[1], c3[2] }, new[] { (double)a0.X, c3[1], a0.Y } };
                for (int i = 1; i <= m; i++)
                {
                    float w = (float)i / m, v = 1 - w; var q = v * v * v * a0 + 3 * v * v * w * c1 + 3 * v * w * w * c2 + w * w * w * f;
                    np.Add([q.X, c3[1] + (pts[k][1] - c3[1]) * w, q.Y]);
                }
                if (np.Skip(2).Any(q => input.Buildings.Any(b => Near(b, V2(q))))) continue;
                np.AddRange(pts.Skip(k + 1));
                if (!atStart) np.Reverse();
                e.Points = np; e.Runs = [e.Runs[0].Span(0, np.Count - 1)];
                foreach (var x in e.Runs) x.FieldArm = true;
                SetEnd(e, atStart, c3, n);
                // Straße gegenüber nur ein Sichtstück (Wohn- oder Nebenstraße ohne Spurangabe): ebenso schmal, dann passt die
                // kleine Kreuzung – samt ihrer Fortsetzung auf denselben OSM-Wegen, sonst wechselte die Breite am nächsten Knoten
                if (!Is(side.R) && CanNarrow(side.R))
                {
                    var ways = side.R.Runs.SelectMany(x => x.OsmWays).ToHashSet();
                    foreach (var o in roads.Where(o => o == side.R || CanNarrow(o) && o.Runs.Any(x => x.OsmWays.Any(ways.Contains))).ToList())
                    {
                        foreach (var x in o.Runs) x.Narrow = true;
                        // dichtere Punkte für den engen Anschlussbogen (Lead)
                        if (o.Runs.Count == 1) { MapWriter.Subdivide(o, PointGap); o.LengthM = Len(o); }
                    }
                }
                return true;
            }
            return false;
        }
        static bool Near(BuildingEntry b, Vector2 q) => NearHouse(b, q);

        // erst alle mit eigener Einmündung, dann die übrigen: Die Kreuzung gegenüber entsteht oft selbst erst durch eine Zufahrt
        foreach (bool second in new[] { false, true })
        foreach (var e in own.ToList())
            foreach (bool st in new[] { true, false })
                if ((st ? e.Start : e.End)?.Kind == "trimmed" && !done.Contains((e, st)) && Target(e, st, false) is { } t)
                {
                    Say($"{e.Id} an {t.R.Id} bei {t.S:0.0} von {Len(t.R):0.0} m");
                    if (!second) { if (Attach(e, st, t.R, t.S, roads)) { Joined++; joinedNow.Add(e); } }
                    else if (ToNeighbour(e, st, t.R, t.S)) { Merged++; joinedNow.Add(e); }
                    else if ((joinedNow.Contains(e) || Target(e, !st, true) is not null) && Len(e) > 2 * ArmRoom)
                    {
                        // hier kein Platz, am anderen Ende hängt sie an einer Straße oder Zufahrt: dieses Ende nur unter den Fahrbahnrand
                        Overlaps.CutEnd(e, st, resolve(t.R.Runs[0]).Width / 2 - Tuck);
                        (st ? e.Points[0] : e.Points[^1])[1] -= Sink;
                        if (st) e.Start = new EndInfo { Kind = "trimmed" }; else e.End = new EndInfo { Kind = "trimmed" };
                        done.Add((e, st)); joinedNow.Add(e);
                    }
                    else if (!joinedNow.Contains(e)) failed.Add(e);
                }
        failed.RemoveAll(joinedNow.Contains);
        // was an einer Zufahrt ohne Kreuzung hängt, kommt ebenfalls erst später
        for (bool more = true; more;)
        {
            var add = own.Where(e => !failed.Contains(e) && !joinedNow.Contains(e) && new[] { true, false }.Any(st => (st ? e.Start : e.End)?.Kind == "trimmed" && Target(e, st, true) is { } t && failed.Contains(t.R))).ToList();
            failed.AddRange(add); more = add.Count > 0;
        }
        var late = failed.SelectMany(e => e.Runs[0].OsmWays).ToHashSet();
        own.RemoveAll(e => e.Runs[0].OsmWays.Any(late.Contains) && !joinedNow.Contains(e));
        // Gabelungen der Zufahrten untereinander (auch eine Schleife, die auf sich selbst endet)
        foreach (var e0 in own.ToList())
            foreach (bool st in new[] { true, false })
            {
                var e = st ? e0 : own.Where(x => x == e0 || x.Id.StartsWith(e0.Id + "w")).MinBy(x => x == e0 ? 1 : 0) is { } l && l != e0 && e0.End?.Kind == "node" ? l : e0;
                if (done.Contains((e, st)) || (st ? e.Start : e.End)?.Kind is not ("trimmed" or "cut") || Target(e, st, true) is not { } t)
                { Say($"{e.Id} {(st ? "Anfang" : "Ende")} {(st ? e.Start : e.End)?.Kind} ({(st ? e.Points[0] : e.Points[^1])[0]:0.0},{(st ? e.Points[0] : e.Points[^1])[2]:0.0}): nichts"); continue; }
                if (Attach(e, st, t.R, t.S, own)) { Joined++; continue; }
                Say($"{e.Id} an {t.R.Id} bei {t.S:0.0} von {Len(t.R):0.0} m, eigene Länge {Len(e):0.0}: kein Knoten");
                // kein Platz für ein Prefab: bis unter den Rand der anderen Zufahrt
                if (Len(e) > 8) { Overlaps.CutEnd(e, st, Half - Tuck); (st ? e.Points[0] : e.Points[^1])[1] -= Sink; if (st) e.Start = new EndInfo { Kind = "trimmed" }; else e.End = new EndInfo { Kind = "trimmed" }; }
            }
        foreach (var e in own) Say($"{e.Id} {Len(e):0.0} m {e.Start?.Kind}/{e.Start?.OsmNode} – {e.End?.Kind}/{e.End?.OsmNode} " + string.Join(" ", e.Points.Select(p => $"({p[0]:0},{p[2]:0})")));
        roads.AddRange(own);
        foreach (var e in own) foreach (var w in e.Runs.SelectMany(x => x.OsmWays)) InNetwork.Add(w);
        NetBuilt = InNetwork.Count;
        return Joined + Merged;
    }
}
