// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Kurze Steilstücke ausgleichen. Die Höhen aus osm2ets steigen höchstens mit 6 % (Nebenstraßen 10 %, Wege 15 %); waagrechte
/// Kreuzungs-Prefabs, Übergänge und verschobene Enden drängen die Steigung danach auf wenige Meter zusammen (gemessen:
/// 26 % auf 11 m an einer schmalen Einmündung). Straßen mit einem Stück über Trigger verteilen sie auf die Strecke davor:
/// jedes Stück höchstens Target steil, Stücke, die schon steiler waren, höchstens so steil wie vorher. Knoten an
/// Prefabs, Tunneln und Gleisen bleiben; Brücken und Stellen über einer anderen Straße sinken nicht, Stellen darunter steigen nicht.
/// Aus: OSM2ETS_NO_GRADES=1.
/// </summary>
internal static class RoadGrades
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_GRADES") != "1";
    public const float Trigger = 0.12f, Target = 0.10f;
    /// <summary>Feld-, Rad- und Fußwege dürfen steiler sein.</summary>
    public const float PathTrigger = 0.16f, PathTarget = 0.15f;
    /// <summary>Andere Straße näher als CrossReach m und mehr als CrossLevel m höher oder tiefer: Bauwerk, Höhe bleibt.</summary>
    public const float CrossReach = 12f, CrossLevel = 2.5f;
    /// <summary>So weit (m) entlang der Straßen verteilt ein Steilstück seine Höhe höchstens.</summary>
    public const float Reach = 250f;
    /// <summary>Ein Ende so nah (m) an der Mitte einer anderen Straße stößt an deren Rand.</summary>
    public const float EndReach = 9f;
    const float Same = 0.3f, PrefabSnap = 2.5f;

    public sealed record Result(int Pieces, int Points, float Most, int Left);

    sealed class Node
    {
        public required Vector3 P;
        public float Y, Y0, Next;   // Höhe jetzt, in den Punkten, im nächsten Schritt
        /// <summary>Darf nicht steigen bzw. nicht sinken; beides: fest.</summary>
        public bool NoUp, NoDown, Checked;
        public bool Fixed { get => NoUp && NoDown; set => NoUp = NoDown = value; }
        public readonly List<int> Edges = [];
        public readonly List<double[]> Points = [];
    }

    /// <summary>Enden am selben Punkt auf verschiedener Höhe (am Rand des Sichtbaren abgeschnittener Weg auf einer Brücke und der
    /// Feldweg dahinter: 1,6 m Stufe): das Ende ohne Brücke auf die Höhe der Brücke, sonst beide in die Mitte.</summary>
    static void JoinEnds(IReadOnlyList<RoadEntry> roads)
    {
        var ends = roads.Where(r => r.Points.Count > 1).SelectMany(r => new[] { (R: r, P: r.Points[0], Run: r.Runs[0]), (R: r, P: r.Points[^1], Run: r.Runs[^1]) })
                        .GroupBy(e => ((int)Math.Round(e.P[0] * 20), (int)Math.Round(e.P[2] * 20)));
        foreach (var g in ends)
        {
            var l = g.ToList(); double min = l.Min(e => e.P[1]), max = l.Max(e => e.P[1]);
            if (l.Count < 2 || max - min < 0.1 || max - min > PrefabSnap) continue;
            var bridge = l.Where(e => e.Run.Bridge).ToList();
            double y = bridge.Count > 0 ? bridge.Max(e => e.P[1]) : (min + max) / 2;
            foreach (var e in l) if (!e.Run.Bridge && !e.Run.Tunnel) e.P[1] = y;
        }
    }

    static (float Trigger, float Target)? Limit(string highway) => highway switch
    {
        "steps" or "rail" or "" => null,
        "track" or "path" or "footway" or "cycleway" or "bridleway" or "pedestrian" => (PathTrigger, PathTarget),
        _ => (Trigger, Target),
    };

    /// <param name="prefabNodes">Knoten, die ihre Höhe behalten (Prefabs, Enden am Autobahnrand).</param>
    /// <param name="attached">Enden, die nur an den Rand einer anderen Straße stoßen, gibt es schon: Diese Straße bleibt dort
    /// auf ihrer Höhe.</param>
    public static Result Apply(IReadOnlyList<RoadEntry> roads, IEnumerable<Vector3> prefabNodes, bool attached = false)
    {
        if (!Enabled) return new(0, 0, 0, 0);
        if (!attached) JoinEnds(roads);
        var nodes = new List<Node>(); var at = new Dictionary<(int, int), List<Node>>();
        var of = new Dictionary<double[], Node>();
        void Get(double[] p)
        {
            var v = new Vector3((float)p[0], (float)p[1], (float)p[2]);
            var k = ((int)MathF.Round(v.X * 20), (int)MathF.Round(v.Z * 20));
            if (!at.TryGetValue(k, out var l)) at[k] = l = [];
            var n = l.FirstOrDefault(x => MathF.Abs(x.P.Y - v.Y) < Same);
            if (n is null) { n = new Node { P = v, Y = v.Y, Y0 = v.Y }; l.Add(n); nodes.Add(n); }
            if (of.TryAdd(p, n)) n.Points.Add(p);
        }
        foreach (var e in roads) foreach (var p in e.Points) Get(p);
        // Enden an Prefabs auf deren Höhe (eine Angleichung am anderen Ende eines kurzen Stücks reicht manchmal bis hierher)
        foreach (var p in prefabNodes)
        {
            var k = ((int)MathF.Round(p.X * 20), (int)MathF.Round(p.Z * 20));
            for (int dx = -2; dx <= 2; dx++) for (int dz = -2; dz <= 2; dz++)
                if (at.TryGetValue((k.Item1 + dx, k.Item2 + dz), out var l) && l.MinBy(n => MathF.Abs(n.P.Y - p.Y)) is { } n && MathF.Abs(n.P.Y - p.Y) < PrefabSnap)
                {
                    n.Fixed = true; n.Y = p.Y; n.P = n.P with { Y = p.Y };
                }
        }
        var edges = new List<(Node A, Node B, float Len, float Max, float Target, bool Steep, RoadEntry Road)>();
        foreach (var e in roads)
            for (int i = 0; i + 1 < e.Points.Count; i++)
            {
                var a = of[e.Points[i]]; var b = of[e.Points[i + 1]];
                if (ReferenceEquals(a, b)) continue;
                var run = e.Runs.FirstOrDefault(r => r.From <= i && i < r.To);
                var limit = run is null ? null : Limit(run.Highway);
                if (run is null || run.Tunnel || run.Highway == "rail") a.Fixed = b.Fixed = true;
                else if (run.Bridge) a.NoDown = b.NoDown = true;
                float len = Vector2.Distance(new(a.P.X, a.P.Z), new(b.P.X, b.P.Z));
                if (len < 0.05f) continue;
                float g = MathF.Abs(a.P.Y - b.P.Y) / len;
                var (trigger, target) = limit ?? (float.MaxValue, float.MaxValue);
                a.Edges.Add(edges.Count); b.Edges.Add(edges.Count);
                edges.Add((a, b, len, g <= trigger ? MathF.Max(target, g) : target, target, g > trigger, e));
            }
        var steep = Enumerable.Range(0, edges.Count).Where(i => edges[i].Steep).ToList();
        if (steep.All(i => edges[i].A.Fixed && edges[i].B.Fixed)) return new(0, 0, 0, 0);

        // Stücke für die Prüfung über/unter anderen Straßen
        const float Cell = 32f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < edges.Count; i++)
        {
            var (a, b, _, _, _, _, _) = edges[i];
            for (int x = (int)MathF.Floor((MathF.Min(a.P.X, b.P.X) - CrossReach) / Cell); x <= (int)MathF.Floor((MathF.Max(a.P.X, b.P.X) + CrossReach) / Cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(a.P.Z, b.P.Z) - CrossReach) / Cell); z <= (int)MathF.Floor((MathF.Max(a.P.Z, b.P.Z) + CrossReach) / Cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(i);
        }
        if (attached)
            foreach (var n in nodes.Where(n => n.Edges.Count == 1).ToList())
            {
                if (!grid.TryGetValue(((int)MathF.Floor(n.P.X / Cell), (int)MathF.Floor(n.P.Z / Cell)), out var l)) continue;
                var p = new Vector2(n.P.X, n.P.Z);
                foreach (int i in l)
                {
                    var (a, b, _, _, _, _, _) = edges[i];
                    if (ReferenceEquals(edges[i].Road, edges[n.Edges[0]].Road)) continue;
                    Vector2 pa = new(a.P.X, a.P.Z), d = new Vector2(b.P.X, b.P.Z) - pa;
                    float t = Math.Clamp(Vector2.Dot(p - pa, d) / d.LengthSquared(), 0, 1);
                    if (Vector2.Distance(pa + d * t, p) >= EndReach || MathF.Abs(a.P.Y + (b.P.Y - a.P.Y) * t - n.P.Y) >= 1f) continue;
                    n.Fixed = true;
                    if (t < 0.7f) a.Fixed = true;
                    if (t > 0.3f) b.Fixed = true;
                }
            }
        // über einer anderen Straße: nicht tiefer, darunter: nicht höher
        void Levels(Node n)
        {
            if (n.Checked) return;
            n.Checked = true;
            if (!grid.TryGetValue(((int)MathF.Floor(n.P.X / Cell), (int)MathF.Floor(n.P.Z / Cell)), out var l)) return;
            var p = new Vector2(n.P.X, n.P.Z);
            // die eigene Straße auf den nächsten Metern zählt nicht: ein steiles Stück daneben ist keine Brücke darüber
            var near = new HashSet<int>(n.Edges); var open = new List<(Node N, float D)> { (n, 0) };
            for (int q = 0; q < open.Count; q++)
                foreach (int k in open[q].N.Edges)
                {
                    near.Add(k);
                    var o = ReferenceEquals(edges[k].A, open[q].N) ? edges[k].B : edges[k].A; float at2 = open[q].D + edges[k].Len;
                    if (at2 < 2 * CrossReach && !open.Any(x => ReferenceEquals(x.N, o))) open.Add((o, at2));
                }
            foreach (int i in l)
            {
                if (near.Contains(i)) continue;
                var (a, b, _, _, _, _, _) = edges[i];
                Vector2 pa = new(a.P.X, a.P.Z), d = new Vector2(b.P.X, b.P.Z) - pa;
                float t = Math.Clamp(Vector2.Dot(p - pa, d) / d.LengthSquared(), 0, 1);
                if (Vector2.Distance(pa + d * t, p) >= CrossReach) continue;
                float h = a.P.Y + (b.P.Y - a.P.Y) * t - n.P.Y;
                if (h > CrossLevel) n.NoUp = true; else if (h < -CrossLevel) n.NoDown = true;
            }
        }

        // Je Steilstück: Umgebung bis Reach m entlang der Straßen; darin die mittlere der beiden Hüllen, die höchstens so steil
        // sind wie erlaubt, zwischen den Schranken der festen Knoten. Passt Target nicht zwischen die festen Knoten, etwas mehr.
        foreach (int s0 in steep)
        {
            float Now(int i) { var (a, b, len, _, _, _, _) = edges[i]; return MathF.Abs(a.Y - b.Y) / len; }
            if (Now(s0) <= edges[s0].Max + 0.005f) continue;
            var dist = new Dictionary<Node, float> { [edges[s0].A] = 0, [edges[s0].B] = 0 };
            var edge = new HashSet<Node>(); var open = new PriorityQueue<Node, float>();
            open.Enqueue(edges[s0].A, 0); open.Enqueue(edges[s0].B, 0);
            var part = new HashSet<int>();
            while (open.TryDequeue(out var n, out float d))
            {
                if (d > dist[n]) continue;
                Levels(n);
                if (n.Fixed || d >= Reach) { edge.Add(n); continue; }
                foreach (int k in n.Edges)
                {
                    part.Add(k);
                    var o = ReferenceEquals(edges[k].A, n) ? edges[k].B : edges[k].A;
                    if (!dist.TryGetValue(o, out float od) || d + edges[k].Len < od) { dist[o] = d + edges[k].Len; open.Enqueue(o, d + edges[k].Len); }
                }
            }
            part.Add(s0);
            if (dist.Keys.All(edge.Contains)) continue;
            float worst = part.Max(Now);
            for (float level = 0; level < worst - 0.015f; level += 0.005f)
            {
                float Drop(int k) => edges[k].Len * (edges[k].Max == float.MaxValue ? MathF.Max(Now(k), PathTarget) : MathF.Max(edges[k].Max, edges[k].Target + level));
                // Ausbreitung: je Knoten der größte Wert „Quelle − Gefälle bis hier“ (sign −1: der kleinste mit Steigung)
                Dictionary<Node, float> Spread(IEnumerable<Node> from, int sign)
                {
                    var v = new Dictionary<Node, float>(); var q = new PriorityQueue<Node, float>();
                    foreach (var n in from) { v[n] = sign * n.Y; q.Enqueue(n, -sign * n.Y); }
                    while (q.TryDequeue(out var n, out float pr))
                    {
                        if (-pr < v[n]) continue;
                        foreach (int k in n.Edges)
                        {
                            if (!part.Contains(k)) continue;
                            var o = ReferenceEquals(edges[k].A, n) ? edges[k].B : edges[k].A;
                            float w = v[n] - Drop(k);
                            if (!v.TryGetValue(o, out float ov) || w > ov + 1e-4f) { v[o] = w; q.Enqueue(o, -w); }
                        }
                    }
                    return v;
                }
                var lo = Spread(dist.Keys.Where(n => n.NoDown || edge.Contains(n)), 1);
                var hi = Spread(dist.Keys.Where(n => n.NoUp || edge.Contains(n)), -1);   // negiert
                if (dist.Keys.Any(n => lo.TryGetValue(n, out float l0) && hi.TryGetValue(n, out float h0) && l0 > -h0 + 0.01f)) continue;
                var up = Spread(dist.Keys, 1); var down = Spread(dist.Keys, -1);
                foreach (var n in dist.Keys)
                {
                    if (edge.Contains(n)) continue;
                    float y = (up[n] - down[n]) / 2;
                    if (lo.TryGetValue(n, out float l1)) y = MathF.Max(y, l1);
                    if (hi.TryGetValue(n, out float h1)) y = MathF.Min(y, -h1);
                    n.Next = y;
                }
                foreach (var n in dist.Keys) if (!edge.Contains(n)) n.Y = n.Next;
                break;
            }
        }

        int points = 0; float most = 0;
        foreach (var n in nodes)
        {
            float d = n.Y - n.Y0;
            if (MathF.Abs(d) < 5e-3f) continue;
            foreach (var p in n.Points) p[1] += d;
            points++; most = MathF.Max(most, MathF.Abs(d));
        }
        int left = steep.Count(i => { var (a, b, len, max, _, _, _) = edges[i]; return MathF.Abs(a.Y - b.Y) / len > max + 0.03f; });
        if (Environment.GetEnvironmentVariable("OSM2ETS_GRADEDBG") is not null)
            foreach (int i in steep)
            {
                var (a, b, len, max, _, _, _) = edges[i];
                Console.Error.WriteLine($"GRADE ({a.P.X:0},{a.P.Z:0}) {len:0.0} m: {100 * (b.P.Y - a.P.Y) / len:0.0} % → {100 * (b.Y - a.Y) / len:0.0} %, Knoten {a.Y - a.Y0:+0.00;-0.00} {b.Y - b.Y0:+0.00;-0.00}{(a.Fixed ? " a fest" : a.NoDown ? " a nicht tiefer" : a.NoUp ? " a nicht höher" : "")}{(b.Fixed ? " b fest" : b.NoDown ? " b nicht tiefer" : b.NoUp ? " b nicht höher" : "")}");
            }
        return new(steep.Count - left, points, most, left);
    }
}
