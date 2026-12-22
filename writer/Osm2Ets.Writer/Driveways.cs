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
    public const float SightRange = 150f, EyeHeight = 2.5f, EyeStep = 10f, CheckEvery = 5f, TargetAbove = 0.3f;
    public const float WallGap = 0.3f, LaneHalf = 2.5f, MaxStep = 3f;

    public static int Built, Open, Unseen, NoRoom;
    public static bool Is(RoadEntry r) => r.Id.StartsWith(Prefix, StringComparison.Ordinal);

    sealed record Seg(Vector2 A, Vector2 B, float YA, float YB, float Half);
    sealed record Box(Vector2 C, Vector2 U, float HL, float HW, float H);
    sealed class Line { public required List<Vector2> P; public required List<long> Ways; public string? Surface; }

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

    /// <summary>Zufahrten, die in OSM Ende an Ende liegen (genau zwei, Knick unter 60°), zu einer Linie verbinden.</summary>
    static List<Line> Merge(List<DrivewayEntry> src)
    {
        var l = src.Where(d => d.Points.Count >= 2)
                   .Select(d => new Line { P = d.Points.Select(V2).ToList(), Ways = [d.OsmWay], Surface = d.Surface }).ToList();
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
                        l[i] = new Line { P = [.. a, .. b.Skip(1)], Ways = [.. l[i].Ways, .. l[j].Ways], Surface = l[i].Surface };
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
                                       List<RoadEntry> prefabLines, Func<float, float, float> height)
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
                    if ((acc += 1) >= EyeStep) { acc = 0; eyes.Add(Vector3.Lerp(a, b, t / d) + new Vector3(0, EyeHeight, 0)); }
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
        bool Seen(Vector2 q, float y, List<Box> near)
        {
            var w = new Vector3(q.X, y + TargetAbove, q.Y);
            foreach (var e in eyes)
            {
                float len = Vector2.Distance(new(e.X, e.Z), q);
                if (len > SightRange) continue;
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
        var pending = Merge(input.Driveways);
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
                pts = Reach(pts); pts = Enumerable.Reverse(Reach(Enumerable.Reverse(pts).ToList())).ToList();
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
                    // läuft dicht neben der Straße her (mehr als die ersten Meter): der Teil gehört nicht dazu
                    int along = Enumerable.Range(a, b - a + 1).Count(k => nr[k].Edge < Half);
                    if (along > 12 && along > (b - a + 1) / 2) continue;
                    if (!open && !ra && !rb || (b - a) * Step < MinLength) continue;
                    var cand = boxes.Where(x => Vector2.Distance(x.C, s[(a + b) / 2]) < SightRange + (b - a) * Step + x.HL + x.HW).ToList();
                    int every = Math.Max(1, (int)(CheckEvery / Step));
                    var vis = Enumerable.Range(a, b - a + 1).Where(k => (k - a) % every == 0 || k == b).Where(k => Seen(s[k], y0[k], cand)).ToList();
                    if (vis.Count == 0) { wasUnseen = true; continue; }
                    // vom Anschluss bis zum letzten sichtbaren Punkt; kurze Reste bis zum Ende mitnehmen
                    int from = ra ? a : vis[0], to = rb ? b : vis[^1];
                    if ((from - a) * Step <= RestMax) from = a;
                    if ((b - to) * Step <= RestMax) to = b;
                    if ((to - from) * Step < MinLength) continue;
                    var entry = Build(line, s, y0, ra ? a - 1 : from, rb ? b + 1 : to, ra ? nr[a - 1].Y : null, rb ? nr[b + 1].Y : null, any ? Built : 0);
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
        Unseen = unseen.Count; NoRoom = pending.Count - unseen.Count;
        return result;
    }

    static RoadEntry Build(Line line, List<Vector2> s, float[] ground, int from, int to, float? yFrom, float? yTo, int suffix)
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
        float grade = MaxGrade;
        if (yFrom is float f0 && yTo is float t0) grade = MathF.Max(grade, MathF.Abs(f0 - t0) / MathF.Max(1, n - 1 - 2 * Flat));
        for (int i = 0; i < n; i++)
        {
            float da = Math.Max(0, i - Flat) * Step * grade, db = Math.Max(0, n - 1 - i - Flat) * Step * grade;
            float la = i < 1 ? -Sink : i >= 3 ? Lift : 0, lb = n - 1 - i < 1 ? -Sink : n - 1 - i >= 3 ? Lift : 0;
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
}
