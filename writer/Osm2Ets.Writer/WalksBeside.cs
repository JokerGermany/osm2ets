// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.Models.Ppd;

namespace Osm2Ets.Writer;

/// <summary>
/// Gehwege neben Prefabs: Hat eine Straße in OSM einen Gehweg (sidewalk=*), baut ihn der Straßentyp als Rand. An Kreisverkehren, Übergängen und
/// kleinen Einmündungen bricht er ab, weil deren Prefabs keine Gehweg-Ecken haben. Dort läuft ein eigener Gehweg (un11_sw wie footway=sidewalk)
/// am Rand der äußeren Fahrspur entlang, von einem Arm zum nächsten, über Übergänge hinweg bis an den Gehweg der Straße dahinter.
/// Aus: OSM2ETS_NO_WALKS_BESIDE=1.
/// </summary>
internal static class WalksBeside
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_WALKS_BESIDE") is null;
    /// <summary>Halbe Breite des Gehwegs, Höhe über der Fahrbahn, kürzestes Stück, Punktabstand (m).</summary>
    public const float Half = 1.5f, Lift = 0.1f, Shortest = 9f, Step = 3f;
    /// <summary>Quert oder begleitet schon ein Fußweg die Ecke, bleiben nur Stücke ab dieser Länge (m).</summary>
    public const float ShortestCut = 12f;
    /// <summary>So nah (m) an einem Fuß- oder Gehweg, den es schon gibt, entfällt das Stück.</summary>
    public const float Beside = 2.8f;
    /// <summary>Asphalt neben der Mitte eines breiten Prefab-Arms (m).</summary>
    const float WideHalf = 5f;

    /// <summary>Ein Übergangs-Prefab an einem Arm: vom Kreuzungsknoten nach außen (U) bis zur Straße.</summary>
    public sealed record Trans(Vector3 P, Vector3 U);

    /// <summary>Kennung der Stücke, die über eine Feldweg-Einmündung laufen: ohne eigenes Gelände, es läge auf dem Feldweg.</summary>
    public const string Across = "wba";

    static Vector2 V(Vector3 p) => new(p.X, p.Z);
    static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);
    /// <summary>Rechts von einer Fahrtrichtung (x nach Osten, z nach Süden).</summary>
    static Vector2 Right(Vector2 d) => new(-d.Y, d.X);

    /// <summary>Spur von Knoten <paramref name="from"/> zu Knoten <paramref name="to"/> aus den Kurven der .ppd (Weltlage); die äußerste, dann die
    /// kürzeste. Leer, wenn keine hinüberführt.</summary>
    internal static List<Vector2> LanePath(List<List<Vector3>> lines, Vector2 from, Vector2 inFrom, Vector2 to, Vector2 inTo)
    {
        const float Join = 0.6f, Lane = 9f, Along = 1.5f;
        bool At(Vector2 q, Vector2 node, Vector2 dir) => MathF.Abs(Vector2.Dot(q - node, dir)) < Along && Vector2.Distance(q, node) < Lane;
        var curves = lines.Select(l => l.Select(V).ToList()).Where(l => l.Count > 1).ToList();
        List<Vector2> best = []; float cost = float.PositiveInfinity;
        for (int s = 0; s < curves.Count; s++)
        {
            if (!At(curves[s][0], from, inFrom) || Vector2.Dot(curves[s][1] - curves[s][0], inFrom) <= 0) continue;
            float off = Vector2.Dot(curves[s][0] - from, Right(inFrom));
            if (off < -0.5f) continue;
            float Len(int k) { float a = 0; for (int i = 1; i < curves[k].Count; i++) a += Vector2.Distance(curves[k][i - 1], curves[k][i]); return a; }
            var dist = new Dictionary<int, float> { [s] = Len(s) }; var prev = new Dictionary<int, int>(); var queue = new PriorityQueue<int, float>(); queue.Enqueue(s, dist[s]);
            while (queue.TryDequeue(out int k, out float d))
            {
                if (d > dist[k] + 1e-3f) continue;
                if (At(curves[k][^1], to, inTo) && Vector2.Dot(curves[k][^1] - curves[k][^2], inTo) < 0)
                {
                    float c = d - 20 * off - 20 * Vector2.Dot(curves[k][^1] - to, Right(-inTo));
                    if (c < cost)
                    {
                        cost = c; var chain = new List<int> { k }; while (prev.TryGetValue(chain[^1], out int q)) chain.Add(q); chain.Reverse();
                        best = [.. chain.SelectMany((q, i) => i == 0 ? curves[q] : curves[q].Skip(1))];
                    }
                    continue;
                }
                for (int n = 0; n < curves.Count; n++)
                {
                    if (Vector2.Distance(curves[n][0], curves[k][^1]) > Join || dist.GetValueOrDefault(n, float.PositiveInfinity) <= d + Len(n)) continue;
                    dist[n] = d + Len(n); prev[n] = k; queue.Enqueue(n, dist[n]);
                }
            }
        }
        // manche Spuren beginnen oder enden bis zu 1,5 m vor dem Knoten: gerade bis an ihn heran, sonst fehlt dem Gehweg dort ein Stück
        if (best.Count > 1)
        {
            float a = Vector2.Dot(best[0] - from, inFrom), b = Vector2.Dot(best[^1] - to, inTo);
            if (a > 0.05f) best.Insert(0, best[0] - inFrom * a);
            if (b > 0.05f) best.Add(best[^1] - inTo * b);
        }
        return best;
    }

    /// <summary>So weit (m) reicht ein Stück in den Gehweg der Straße hinein: Genau auf Kante gesetzt schaut in der Fuge das Gras durch.</summary>
    public const float Lap = 0.3f;

    /// <summary>Linie an Enden, die an den Gehweg einer Straße stoßen, um <see cref="Lap"/> nach außen verlängern (null: offenes Ende).</summary>
    internal static List<Vector2> Overlap(List<Vector2> line, Vector2? start, Vector2? end)
    {
        var res = line.ToList();
        if (start is { } a) res[0] += a * Lap;
        if (end is { } b) res[^1] += b * Lap;
        return res;
    }

    /// <summary>Linie rechts neben einer Spur; der Abstand geht gleichmäßig von a nach b über.</summary>
    static List<Vector2> Offset(List<Vector2> path, float a, float b)
    {
        var len = new List<float> { 0 }; for (int i = 1; i < path.Count; i++) len.Add(len[^1] + Vector2.Distance(path[i - 1], path[i]));
        var res = new List<Vector2>();
        for (int i = 0; i < path.Count; i++)
        {
            var d = path[Math.Min(i + 1, path.Count - 1)] - path[Math.Max(i - 1, 0)];
            if (d.LengthSquared() < 1e-6f) continue;
            res.Add(path[i] + Right(Vector2.Normalize(d)) * (a + (b - a) * len[i] / MathF.Max(len[^1], 1e-3f)));
        }
        // innen in engen Bögen läuft die versetzte Linie zurück: solche Punkte weglassen
        for (int i = 1; i < res.Count; ) if (Vector2.Dot(res[i] - res[i - 1], path[Math.Min(i, path.Count - 1)] - path[Math.Min(i, path.Count - 1) - 1]) <= 0) res.RemoveAt(i); else i++;
        return res;
    }

    /// <summary>Endet das Stück an einem Fußweg, der selbst schon an denselben Gehweg führt? Dann wäre es ein zweiter Weg daneben mit totem Ende.
    /// <paramref name="loose"/>: das offene Ende; <paramref name="at"/>: Anschluss an der Straße, <paramref name="u"/> von der Kreuzung weg,
    /// <paramref name="side"/> zur Gehwegseite.</summary>
    internal static bool Doubled(List<(Vector2 A, Vector2 B)> foot, Vector2 loose, Vector2 at, Vector2 u, Vector2 side)
    {
        const float Touch = 1.5f, Near = 6f, Reach = 60f, Along = 25f;
        static Vector2 On(Vector2 q, Vector2 a, Vector2 b) { var d = b - a; float l = d.LengthSquared(); return a + d * (l < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(q - a, d) / l, 0, 1)); }
        var near = foot.Where(s => Vector2.Distance(On(at, s.A, s.B), at) < Reach).ToList();
        // quer über die Straße gilt nicht: nur Wege auf der Gehwegseite des Anschlusses
        near.RemoveAll(s => s is var (a, b) && new[] { a, b }.Any(q => Vector2.Dot(q - at, u) > 0 && Vector2.Dot(q - at, side) < -3 * Half));
        var seen = new HashSet<int>(); var queue = new Queue<int>();
        for (int i = 0; i < near.Count; i++) if (Vector2.Distance(On(loose, near[i].A, near[i].B), loose) < Near && seen.Add(i)) queue.Enqueue(i);
        while (queue.TryDequeue(out int k))
        {
            foreach (var q in new[] { near[k].A, near[k].B })
                if (Vector2.Dot(q - at, u) is > -2 and < Along && MathF.Abs(Vector2.Dot(q - at, side)) < 2 * Half + 1) return true;
            for (int j = 0; j < near.Count; j++)
                if (!seen.Contains(j) && (Vector2.Distance(On(near[k].A, near[j].A, near[j].B), near[k].A) < Touch || Vector2.Distance(On(near[k].B, near[j].A, near[j].B), near[k].B) < Touch
                    || Vector2.Distance(On(near[j].A, near[k].A, near[k].B), near[j].A) < Touch || Vector2.Distance(On(near[j].B, near[k].A, near[k].B), near[j].B) < Touch)) { seen.Add(j); queue.Enqueue(j); }
        }
        return false;
    }

    /// <summary>Fußweg, der eine Ecke durchs Gras abkürzt (<see cref="Doubled"/>): ab dem offenen Ende des Gehwegs läuft er stattdessen auf diesem weiter.
    /// <paramref name="walk"/>: vom offenen Ende bis an die Straße. Liefert die neue Linie in der Richtung des Fußwegs, die Zahl der behaltenen
    /// Punkte und ob sein Anfang ersetzt ist; null, wenn keines seiner Enden an dieser Straße liegt oder der Weg zu weit weg verläuft.</summary>
    internal static (List<double[]> Points, int Kept, bool Start)? Reroute(List<double[]> way, List<double[]> walk, Vector2 u, Vector2 side)
    {
        const float Near = 6f, Aside = 14f, Ease = 5f, Along = 25f;
        var at = V(walk[^1]); var loose = V(walk[0]);
        bool There(double[] q) => Vector2.Dot(V(q) - at, u) is > -2 and < Along && MathF.Abs(Vector2.Dot(V(q) - at, side)) < 2 * Half + 1;
        foreach (bool start in new[] { false, true })
        {
            var l = start ? Enumerable.Reverse(way).ToList() : way.ToList();
            if (l.Count < 2 || !There(l[^1])) continue;
            // nächste Stelle am offenen Ende
            int seg = -1; float best = Near; Vector2 c = default;
            for (int i = 0; i + 1 < l.Count; i++)
            {
                var a = V(l[i]); var d = V(l[i + 1]) - a; float n = d.LengthSquared(); var q = a + d * (n < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(loose - a, d) / n, 0, 1));
                if (Vector2.Distance(q, loose) < best) { best = Vector2.Distance(q, loose); seg = i; c = q; }
            }
            if (seg < 0 || l.Skip(seg + 1).Any(q => walk.Min(w => Vector2.Distance(V(w), V(q))) > Aside)) continue;
            var keep = l.Take(seg + 1).ToList();
            while (keep.Count > 0 && Vector2.Distance(V(keep[^1]), c) < Ease) keep.RemoveAt(keep.Count - 1);
            if (keep.Count == 0) continue;
            int kept = keep.Count; keep.AddRange(walk);
            if (start) keep.Reverse();
            return (keep, kept, start);
        }
        return null;
    }

    static List<Vector2> Even(List<Vector2> l, float step)
    {
        float len = 0; for (int i = 1; i < l.Count; i++) len += Vector2.Distance(l[i - 1], l[i]);
        int n = Math.Max(1, (int)MathF.Round(len / step)); var res = new List<Vector2> { l[0] }; float acc = 0, next = len / n;
        for (int i = 1; i < l.Count; i++)
        {
            float d = Vector2.Distance(l[i - 1], l[i]);
            while (next <= acc + d + 1e-3f && res.Count < n) { res.Add(Vector2.Lerp(l[i - 1], l[i], d < 1e-6f ? 0 : Math.Clamp((next - acc) / d, 0, 1))); next += len / n; }
            acc += d;
        }
        res.Add(l[^1]); return res;
    }

    /// <summary>Führt der Weg an dem Kreisverkehr mit der Mitte <paramref name="c"/> um die Ecke zwischen zwei Armen (Winkel im Uhrzeigersinn)? Er
    /// liegt nahe am Ring und kommt keinem der beiden Arme näher als 15°.</summary>
    internal static bool Around(RoundPathEntry w, Vector2 c, float from, float to)
    {
        const float Margin = 15 * MathF.PI / 180, Reach = 36; float len = 0;
        static float Turn(float a) { while (a < 0) a += 2 * MathF.PI; while (a >= 2 * MathF.PI) a -= 2 * MathF.PI; return a; }
        float span = Turn(to - from);
        for (int i = 1; i < w.Points.Count; i++)
        {
            Vector2 a = new((float)w.Points[i - 1][0], (float)w.Points[i - 1][^1]), b = new((float)w.Points[i][0], (float)w.Points[i][^1]), q = (a + b) / 2 - c;
            if (q.Length() < Reach && Turn(MathF.Atan2(q.Y, q.X) - from) is var t && t > Margin && t < span - Margin) len += Vector2.Distance(a, b);
        }
        return len > 8;
    }

    public static int Built, Rerouted; public static float Metres;

    public static List<RoadEntry> Plan(List<RoadEntry> valid, Dictionary<RoadEntry, ResolvedStyle[]> styles, List<Junctions.Plan> plans, Interchanges.PpdSource src,
                                       IReadOnlyDictionary<(Junctions.Plan, int), Trans> trans, List<BuildingEntry> buildings,
                                       List<RoundPathEntry>? roundPaths = null)
    {
        Built = 0; Rerouted = 0; Metres = 0; var res = new List<RoadEntry>();
        if (!Enabled) return res;
        var foot = new List<(Vector2 A, Vector2 B)>(); var roads = new List<(Vector2 A, Vector2 B, float Half, RoadEntry R)>();
        foreach (var r in valid)
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To); if (run is null) continue;
                var a = V(r.Points[i]); var b = V(r.Points[i + 1]);
                if (Overlaps.IsFoot(run)) foot.Add((a, b));
                else if (styles.TryGetValue(r, out var st)) roads.Add((a, b, st[Math.Min(i, st.Length - 1)].Width / 2, r));
            }
        var mapped = foot.ToList();
        static float Dist(Vector2 q, Vector2 a, Vector2 b) { var d = b - a; float l = d.LengthSquared(); return Vector2.Distance(q, a + d * (l < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(q - a, d) / l, 0, 1))); }

        // neben einem Fußweg; an seinem Ende darf der Gehweg anschließen
        static bool Next(Vector2 q, Vector2 a, Vector2 b)
        {
            var d = b - a; float l = d.LengthSquared(); if (l < 1e-6f) return false;
            float t = Vector2.Dot(q - a, d) / l;
            return t is >= 0 and <= 1 ? Vector2.Distance(q, a + d * t) < Beside : MathF.Min(Vector2.Distance(q, a), Vector2.Distance(q, b)) < 1;
        }

        foreach (var p in plans)
        {
            int n = p.NodePos.Length;
            if (n < 2 || p.Inward.Length < n || Junctions.IsGravel(p.Def) || Junctions.IsSurfaceChange(p.Def) || RestAreas.IsTee(p.Def) || Junctions.OwnWalks(p.Def) || OwnJunctions.Is(p.Def)) continue;
            // Kreisverkehr: auch Ecken, um die in OSM ein eigener Fußweg führt
            bool round = SmallRounds.Is(p.Def) && roundPaths is { Count: > 0 };
            if (!round && !p.Arms.Any(a => a.Road is { Runs.Count: > 0 } r && r.Runs.Any(x => x.Sidewalk is not null))) continue;
            List<List<Vector3>> lines;
            try { lines = PrefabFootprint.LinesFromNodes(src.Get(p.Def.Prefab.PpdPath), p.NodePos, 0).Where((_, i) => i % 3 == 0).ToList(); } catch (FileNotFoundException) { continue; }
            var c = new Vector2(p.NodePos.Average(q => q.X), p.NodePos.Average(q => q.Z));
            var ang = p.NodePos.Select(q => MathF.Atan2(q.Z - c.Y, q.X - c.X)).ToArray();
            static float Turn(float a) { while (a < 0) a += 2 * MathF.PI; while (a >= 2 * MathF.PI) a -= 2 * MathF.PI; return a; }
            bool Track(int k) => Array.IndexOf(p.NodeOf, (ushort)k) is var a and >= 0 && p.Arms[a].Road is { Runs.Count: > 0 } r
                && (Junctions.StartsAt(r, p.NodePos[k]) ? r.Runs[0] : r.Runs[^1]) is var x && (x.Highway == "track" || Overlaps.IsFoot(x));
            Vector2 In(int k) => Vector2.Normalize(V(p.Inward[k]));
            // halbe Asphaltbreite am Knoten, auf der Seite „rechts, von der Kreuzung weg gesehen“ oder links
            float HalfAt(int k, bool right)
            {
                int arm = Array.IndexOf(p.NodeOf, (ushort)k);
                if (arm < 0 || trans.ContainsKey((p, arm)) || Junctions.WideArm(p.Def, (ushort)k) || !styles.TryGetValue(p.Arms[arm].Road, out var st)) return WideHalf;
                bool away = Junctions.StartsAt(p.Arms[arm].Road, p.NodePos[k]); var (l, r) = TerrainClearance.Asphalt(away ? st[0] : st[^1]);
                return right == away ? r : l;
            }
            for (int k = 0; k < n; k++)
            {
                // im Uhrzeigersinn nächster Knoten m: Die Ecke dazwischen liegt rechts, wenn man von m kommend bei k hinausfährt
                int m = Enumerable.Range(0, n).Where(j => j != k).MinBy(j => Turn(ang[j] - ang[k]));
                // Feldweg: Der Gehweg biegt nicht in ihn ab, sondern läuft über seine Einmündung hinweg zum nächsten Arm
                if (n >= 3 && Track(k)) continue;
                bool over = n >= 3 && Track(m);
                if (over) { int t = m; m = Enumerable.Range(0, n).Where(j => j != k && j != t).MinBy(j => Turn(ang[j] - ang[k])); if (Track(m)) continue; }
                bool atK = Junctions.SidewalkAt(p, k, true), atM = Junctions.SidewalkAt(p, m, false);
                if (!atK && !atM && !(round && roundPaths!.Any(w => Around(w, c, ang[k], ang[m])))) continue;
                int corner = over ? -1 : Enumerable.Range(0, n).FirstOrDefault(i => Junctions.CornerNodes(i, n) is var (a, b) && (a == k && b == m || a == m && b == k), -1);
                if (n >= 3 && corner >= 0 && (src.CornerToken(p.Def.Prefab.Unit, corner, "sw_a") is not null
                    || Junctions.SidewalkEnds.ContainsKey(p) && src.CornerToken(p.Def.Prefab.Unit, corner, "sw_c") is not null)) continue;
                var path = LanePath(lines, V(p.NodePos[m]), In(m), V(p.NodePos[k]), In(k));
                if (path.Count < 2) continue;
                // Abstand der Gehwegmitte von der Spur: an den Knoten Fahrbahnrand + halber Gehweg
                float offM = HalfAt(m, false) - Vector2.Dot(path[0] - V(p.NodePos[m]), Right(In(m))), offK = HalfAt(k, true) - Vector2.Dot(path[^1] - V(p.NodePos[k]), Right(-In(k)));
                var line = Offset(path, MathF.Max(offM, 1) + Half, MathF.Max(offK, 1) + Half);
                if (line.Count < 2) continue;
                // Übergang an einem Arm mit Gehweg: weiter bis an das Ende der Straße dahinter
                void Lead(int node, bool walk, bool right)
                {
                    int arm = Array.IndexOf(p.NodeOf, (ushort)node);
                    if (!walk || arm < 0 || !trans.TryGetValue((p, arm), out var t) || !styles.TryGetValue(p.Arms[arm].Road, out var st)) return;
                    var r = p.Arms[arm].Road; bool start = Vector2.Distance(V(r.Points[0]), V(t.P)) < Vector2.Distance(V(r.Points[^1]), V(t.P));
                    var end = V(r.Points[start ? 0 : ^1]); var u = Vector2.Normalize(V(t.U)); var (l, rr) = TerrainClearance.Asphalt(start ? st[0] : st[^1]);
                    if (Vector2.Dot(end - V(t.P), u) < 1) return;
                    var q = end + Right(u) * (right ? 1 : -1) * ((right == start ? rr : l) + Half);
                    if (node == k) line.Add(q); else line.Insert(0, q);
                }
                Lead(k, atK, true); Lead(m, atM, false);
                var own = p.Arms.Select(a => a.Road).ToHashSet();
                bool Free(Vector2 q) => !foot.Any(s => Next(q, s.A, s.B)) && !roads.Any(s => Dist(q, s.A, s.B) < s.Half + (own.Contains(s.R) ? 0.8f : Half))
                    && !buildings.Any(b => { float a = (float)(b.Angle * Math.PI / 180); var d = q - new Vector2((float)b.Center[0], (float)b.Center[1]); var u = new Vector2(MathF.Cos(a), MathF.Sin(a));
                                             return MathF.Abs(Vector2.Dot(d, u)) < b.Length / 2 + 0.5f && MathF.Abs(Vector2.Dot(d, new(-u.Y, u.X))) < b.Width / 2 + 0.5f; });
                var pts = Even(line, Step); float least = pts.All(Free) ? Shortest : ShortestCut; var piece = new List<Vector2>();
                void Flush()
                {
                    float len = 0; for (int i = 1; i < piece.Count; i++) len += Vector2.Distance(piece[i - 1], piece[i]);
                    bool first = atM && piece.Count > 1 && piece[0] == pts[0], last = atK && piece.Count > 1 && piece[^1] == pts[^1];
                    // ein Ende am Gehweg der Straße, das andere offen: führt der Fußweg dort schon hin?
                    bool doubled = first != last && !over && (last ? Doubled(mapped, piece[0], pts[^1], -In(k), Right(-In(k))) : Doubled(mapped, piece[^1], pts[0], -In(m), -Right(-In(m))));
                    if (len >= least && doubled)
                    {
                        // der Fußweg selbst nimmt den Weg am Fahrbahnrand
                        var walk = piece.Select(q => new double[] { q.X, MapWriter.PlaneHeight(p.NodePos, new(q.X, 0, q.Y)) + Lift, q.Y }).ToList(); if (first) walk.Reverse();
                        var u = -In(last ? k : m); var side = last ? Right(u) : -Right(u);
                        foreach (var w in valid)
                        {
                            if (w.Runs.Count != 1 || w.Closed || !Overlaps.IsFoot(w.Runs[0]) || w.Runs[0].Bridge || w.Runs[0].Tunnel || !styles.TryGetValue(w, out var ws) || ws.Length == 0
                                || Reroute(w.Points, walk, u, side) is not var (np, kept, start)) continue;
                            // zur Kreuzung hin kein eigenes Gelände: dort liegt das Prefab
                            bool left = last != start; int seg = np.Count - 1; var end = start ? ws[0] : ws[^1];
                            var beside = left ? end with { TerrainLeft = 0 } : end with { TerrainRight = 0 };
                            var keep = start ? ws[^Math.Min(kept - 1, ws.Length)..] : ws[..Math.Min(kept - 1, ws.Length)];
                            var add = Enumerable.Repeat(beside, seg - keep.Length);
                            foot.RemoveAll(f => w.Points.Zip(w.Points.Skip(1)).Any(x => f.A == V(x.First) && f.B == V(x.Second)));
                            w.Points = np; w.Runs[0].From = 0; w.Runs[0].To = seg; styles[w] = start ? [.. add, .. keep] : [.. keep, .. add];
                            for (int i = 1; i < np.Count; i++) foot.Add((V(np[i - 1]), V(np[i])));
                            Rerouted++; break;
                        }
                    }
                    if (len >= least && !doubled)
                    {
                        var e = new RoadEntry
                        {
                            Id = $"{(over ? Across : "wb")}{Built}", Role = MappingConfig.VisibleRole, LengthM = len, Start = new EndInfo { Kind = "cut" }, End = new EndInfo { Kind = "cut" },
                            Points = [.. Overlap(piece, first ? -In(m) : null, last ? -In(k) : null).Select(q => new double[] { q.X, MapWriter.PlaneHeight(p.NodePos, new(q.X, 0, q.Y)) + (over ? MathF.Max(Lift, Junctions.SidewalkLift) : Lift), q.Y })],
                            Runs = [new RunEntry { From = 0, To = piece.Count - 1, Highway = "footway", Service = "sidewalk", Role = MappingConfig.VisibleRole, Lanes = 1 }],
                        };
                        MapWriter.DropShort(e, MapWriter.MinSegment * 1.2f);
                        res.Add(e); Built++; Metres += len; for (int i = 1; i < piece.Count; i++) foot.Add((piece[i - 1], piece[i]));
                    }
                    piece = [];
                }
                // bis dicht an das Hindernis heran
                Vector2 Edge(Vector2 free, Vector2 not) { for (int i = 0; i < 5; i++) { var mid = (free + not) / 2; if (Free(mid)) free = mid; else not = mid; } return free; }
                for (int i = 0; i < pts.Count; i++)
                {
                    bool free = Free(pts[i]);
                    if (i > 0 && free != piece.Count > 0)
                    {
                        var e = free ? Edge(pts[i], pts[i - 1]) : Edge(pts[i - 1], pts[i]);
                        if (Vector2.Distance(e, free ? pts[i] : pts[i - 1]) > 1) piece.Add(e);
                        else if (!free && piece.Count > 1) piece[^1] = e; else if (free) { piece.Add(e); continue; }
                    }
                    if (free) piece.Add(pts[i]); else Flush();
                }
                Flush();
            }
        }
        return res;
    }
}
