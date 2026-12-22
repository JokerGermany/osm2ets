// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Gebiet „innerorts“ wie in der SCS-Karte: Verkehrsflächen (TrafficArea) mit einer Regel [context][urban]
/// (traffic_rules.sii: village_area, city_area, city_xl_area – je mit der Spurregel urban_area). Darin gilt im
/// Spiel die Regelgeschwindigkeit innerorts. Die Ortstafel allein (traffic_rule.city_start) schaltet das nicht
/// um: in v267 zeigte das HUD hinter dem Ortsanfang weiter 60 (Lkw außerorts). In der SCS-Karte (Ausschnitt
/// einer deutschen Ortseinfahrt) liegt eine city_area-Fläche über dem Ort, die Ortstafeln stehen an ihrem Rand.
///
/// Ausdehnung: vom Ortsanfang (Ortstafel, Fahrt in den Ort) über das Straßennetz der Karte (auch durch Prefabs)
/// bis zu den nächsten Ortstafeln. Halt außerdem an Autobahnen/Kraftfahrstraßen samt Rampen, an Wegen ohne
/// Kfz-Verkehr und an Straßen, deren OSM-Tempolimit nach außerorts aussieht (nur 0 = keine Begrenzung bzw.
/// Regelgeschwindigkeit außerorts, oder ≥ 70 km/h), höchstens <see cref="MaxFlood"/> m weit (Daten mit
/// fehlender Ortstafel laufen sonst ins Umland aus). Flächen: Streifen um die Straßenmodelle (Modellränder +
/// <see cref="Margin"/>) je Kette von Straßen-Items, konvexe Hülle um die Knoten der Prefabs.
/// </summary>
public static class UrbanAreas
{
    /// <summary>Ortsanfang: Straßen-Item, Fahrtrichtung in den Ort, Bogenlänge ab Item-Anfang, Regel.</summary>
    public sealed record Seed(Road Road, bool Fwd, float At, string Rule, string? Name = null, string? Kind = null, int? Population = null);

    public sealed class Result
    {
        public int Areas, Items, Prefabs, Seeds, Capped;
        /// <summary>Orte nach Ortstafel-Namen: Mitte (nach Länge gewichtet) ihres Gebiets innerorts.</summary>
        public List<(string Name, string? Kind, int? Population, Vector2 At)> Towns = [];
        public float Km;
        public SortedDictionary<string, int> ByRule = [];
    }

    public const float MaxFlood = 8000f, Margin = 1.5f, Tol = 0.5f, PrefabHalf = 7f, PrefabPad = 2f;
    /// <summary>Flächen reichen so weit (m) über ihre Enden hinaus: An der Ortstafel liegt ein Straßenknoten (osm2ets
    /// behält den Tafel-Knoten als Scheitel); das Stück dahinter liegt so ganz in der Fläche, das davor nur mit
    /// diesem Rest. Im Spiel (v272) begann „innerorts“ erst am nächsten Knoten nach dem Flächenrand – offenbar zählt
    /// ein Straßenstück nur, wenn es ganz (oder mit seinem Anfang) in der Fläche liegt. In der SCS-Karte liegt der
    /// Flächenrand ebenso einige Meter vor dem Knoten an der Ortstafel.</summary>
    public const float EndPad = 2f;
    public const int MaxSide = 48;

    static int Rank(string rule) => rule.Contains("xl") ? 3 : rule.Contains("city") ? 2 : 1;

    /// <summary>Urbane Abschnitte je Straßen-Item (Bogenlänge ab item.Node, Regel); setzt die Flächen.</summary>
    public static Dictionary<Road, (float A, float B, string Rule)> Build(Map map, Dictionary<Road, SpeedLimits.Info> info,
        List<Seed> seeds, Dictionary<Road, List<float>> bounds, Result res)
    {
        var samples = new Dictionary<Road, List<(float S, Vector3 P, Vector2 D, Road R)>>();
        List<(float S, Vector3 P, Vector2 D, Road R)> Sm(Road r)
            => samples.TryGetValue(r, out var s) ? s : samples[r] = SpeedLimits.Samples(r, true, 0);
        float Len(Road r) => Sm(r) is { Count: > 0 } s ? s[^1].S : 0;
        List<float> Bd(Road r) => bounds.TryGetValue(r, out var b) ? b : [];

        bool Allowed(Road q)
        {
            if (!info.TryGetValue(q, out var i) || SpeedLimits.Excluded(i)) return false;
            if (i.Run.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") return false;
            var known = new List<int>();
            if (i.Run.SpeedForward is int f) known.Add(f);
            if (!i.Run.Oneway && i.Run.SpeedBackward is int b) known.Add(b);
            return !(known.Count > 0 && known.All(v => v == 0 || v >= 70));
        }

        var urban = new Dictionary<Road, (float A, float B, string Rule)>();
        var owner = new Dictionary<Road, int>();
        var prefabs = new Dictionary<Prefab, string>();
        foreach (var si in Enumerable.Range(0, seeds.Count).OrderByDescending(i => Rank(seeds[i].Rule)))
        {
            var seed = seeds[si];
            var r0 = seed.Road;
            if (urban.ContainsKey(r0)) continue;
            res.Seeds++;
            string rule = seed.Rule;
            var queue = new Queue<(INode N, IMapItem From, float Dist)>();
            float len0 = Len(r0);
            var b0 = Bd(r0);
            if (seed.Fwd)
            {
                var after = b0.Where(a => a > seed.At + Tol).ToList();
                if (after.Count > 0) { urban[r0] = (seed.At, after.Min(), rule); owner[r0] = si; }
                else
                {
                    // Tafel am Ende der Straße vor einem Übergangs-Prefab: das Gebiet beginnt erst mit dem Prefab
                    if (len0 - seed.At > Tol) { urban[r0] = (seed.At, len0, rule); owner[r0] = si; }
                    queue.Enqueue((r0.ForwardNode, r0, len0 - seed.At));
                }
            }
            else
            {
                var before = b0.Where(a => a < seed.At - Tol).ToList();
                if (before.Count > 0) { urban[r0] = (before.Max(), seed.At, rule); owner[r0] = si; }
                else
                {
                    if (seed.At > Tol) { urban[r0] = (0, seed.At, rule); owner[r0] = si; }
                    queue.Enqueue((r0.Node, r0, seed.At));
                }
            }

            void Enter(Road q, INode n, float dist)
            {
                if (urban.ContainsKey(q) || !Allowed(q)) return;
                if (dist > MaxFlood) { res.Capped++; return; }
                bool fromStart = ReferenceEquals(q.Node, n);
                float l = Len(q);
                var b = Bd(q);
                if (fromStart)
                {
                    if (b.Count > 0) { float m = b.Min(); if (m > Tol) { urban[q] = (0, m, rule); owner[q] = si; } return; }
                    urban[q] = (0, l, rule); owner[q] = si;
                    queue.Enqueue((q.ForwardNode, q, dist + l));
                }
                else
                {
                    if (b.Count > 0) { float m = b.Max(); if (m < l - Tol) { urban[q] = (m, l, rule); owner[q] = si; } return; }
                    urban[q] = (0, l, rule); owner[q] = si;
                    queue.Enqueue((q.Node, q, dist + l));
                }
            }

            while (queue.Count > 0)
            {
                var (n, from, dist) = queue.Dequeue();
                var o = SpeedLimits.Other(n, from);
                if (o is Road q) Enter(q, n, dist);
                else if (o is Prefab p && !prefabs.ContainsKey(p))
                {
                    prefabs[p] = rule;
                    foreach (var pn in p.Nodes)
                        if (!ReferenceEquals(pn, n) && SpeedLimits.Other(pn, p) is Road q2) Enter(q2, pn, dist);
                }
            }
        }

        // Flächen: Ketten aus Straßen-Items gleicher Regel, die lückenlos aneinander anschließen
        bool Full(Road r, bool atEnd) => urban.TryGetValue(r, out var iv) && (atEnd ? iv.B >= Len(r) - Tol : iv.A <= Tol);
        Road? Link(Road r, bool forward)
        {
            var node = forward ? r.ForwardNode : r.Node;
            if (SpeedLimits.Other(node, r) is not Road o || !urban.TryGetValue(o, out var ov) || ov.Rule != urban[r].Rule) return null;
            if (forward ? !ReferenceEquals(o.Node, node) : !ReferenceEquals(o.ForwardNode, node)) return null;
            return Full(r, forward) && Full(o, !forward) ? o : null;
        }
        var done = new HashSet<Road>();
        foreach (var q in urban.Keys.ToList())
        {
            if (done.Contains(q)) continue;
            var start = q;
            var walked = new HashSet<Road> { q };
            while (Link(start, false) is { } pr && !done.Contains(pr) && walked.Add(pr)) start = pr;
            var line = new List<(Vector3 P, float L, float R, bool Keep)>();
            for (Road? cur = start; cur is not null && done.Add(cur); cur = Link(cur, true))
            {
                var (a, b, _) = urban[cur];
                var (el, er) = TerrainClearance.Edges(info[cur].Style);
                var sm = Sm(cur);
                var pts = new List<Vector3> { At(sm, a) };
                pts.AddRange(sm.Where(x => x.S > a + 0.2f && x.S < b - 0.2f).Select(x => x.P));
                pts.Add(At(sm, b));
                for (int i = 0; i < pts.Count; i++)
                {
                    if (line.Count > 0 && i == 0 && Vector3.Distance(line[^1].P, pts[0]) < 0.05f) continue;
                    line.Add((pts[i], el, er, i == 0 || i == pts.Count - 1));
                }
                res.Items++;
                res.Km += (b - a) / 1000f;
            }
            foreach (var poly in Strips(line))
                AddArea(map, poly, urban[start].Rule, res);
        }
        foreach (var (p, rule) in prefabs)
        {
            var pts = new List<Vector2>();
            foreach (var n in p.Nodes)
            {
                var d3 = Vector3.Transform(new Vector3(0, 0, -1), n.Rotation);
                var d = new Vector2(d3.X, d3.Z);
                if (d.LengthSquared() > 1e-6f) d = Vector2.Normalize(d);
                var c = new Vector2(n.Position.X, n.Position.Z);
                var rt = new Vector2(-d.Y, d.X);
                pts.Add(c + rt * PrefabHalf); pts.Add(c - rt * PrefabHalf);
            }
            var hull = Hull(pts);
            if (hull.Count < 3) continue;
            var ctr = hull.Aggregate(Vector2.Zero, (s, v) => s + v) / hull.Count;
            float y = p.Nodes.Average(n => n.Position.Y);
            var poly = hull.Select(v => { var e = v - ctr; float l = e.Length(); var w = l > 1e-3f ? v + e / l * PrefabPad : v; return new Vector3(w.X, y, w.Y); }).ToList();
            AddArea(map, poly, rule, res);
            res.Prefabs++;
        }
        // Mitte je Ortsname (alle Ortsanfänge gleichen Namens zusammen)
        var sum = new Dictionary<string, (Vector2 S, float W, string? Kind, int? Pop)>();
        foreach (var (r, iv) in urban)
        {
            if (!owner.TryGetValue(r, out var si) || seeds[si].Name is not { } nm) continue;
            var sm = Sm(r);
            float w = MathF.Max(iv.B - iv.A, 0.1f);
            var mid = At(sm, (iv.A + iv.B) / 2);
            var cur = sum.TryGetValue(nm, out var have) ? have : (S: Vector2.Zero, W: 0f, Kind: seeds[si].Kind, Pop: seeds[si].Population);
            sum[nm] = (cur.S + new Vector2(mid.X, mid.Z) * w, cur.W + w, cur.Kind ?? seeds[si].Kind, cur.Pop ?? seeds[si].Population);
        }
        foreach (var (nm, v) in sum)
            if (v.W > 0) res.Towns.Add((nm, v.Kind, v.Pop, v.S / v.W));
        return urban;
    }

    static Vector3 At(List<(float S, Vector3 P, Vector2 D, Road R)> sm, float s)
    {
        if (sm.Count == 0) return Vector3.Zero;
        if (s <= sm[0].S) return sm[0].P;
        for (int i = 1; i < sm.Count; i++)
            if (sm[i].S >= s)
            {
                float t = (s - sm[i - 1].S) / MathF.Max(sm[i].S - sm[i - 1].S, 1e-6f);
                return Vector3.Lerp(sm[i - 1].P, sm[i].P, t);
            }
        return sm[^1].P;
    }

    /// <summary>Streifen-Polygone um eine Mittellinie (vereinfacht, höchstens <see cref="MaxSide"/> Punkte je Seite).</summary>
    static IEnumerable<List<Vector3>> Strips(List<(Vector3 P, float L, float R, bool Keep)> line)
    {
        if (line.Count < 2) yield break;
        // Douglas-Peucker auf der Mittellinie (Lage), Item-Grenzen bleiben
        var keep = new bool[line.Count];
        keep[0] = keep[^1] = true;
        for (int i = 0; i < line.Count; i++) if (line[i].Keep) keep[i] = true;
        void Dp(int a, int b)
        {
            if (b <= a + 1) return;
            var pa = new Vector2(line[a].P.X, line[a].P.Z); var pb = new Vector2(line[b].P.X, line[b].P.Z);
            float best = -1; int bi = -1;
            for (int i = a + 1; i < b; i++)
            {
                var p = new Vector2(line[i].P.X, line[i].P.Z);
                var ab = pb - pa; float l2 = ab.LengthSquared();
                float t = l2 > 1e-9f ? Math.Clamp(Vector2.Dot(p - pa, ab) / l2, 0, 1) : 0;
                float d = Vector2.Distance(p, pa + ab * t);
                if (d > best) { best = d; bi = i; }
            }
            if (best > Tol) { keep[bi] = true; Dp(a, bi); Dp(bi, b); }
        }
        int last = 0;
        for (int i = 1; i < line.Count; i++) if (keep[i]) { Dp(last, i); last = i; }
        var pts = line.Where((_, i) => keep[i]).ToList();
        // Enden um EndPad verlängern (in Richtung der Linie)
        if (pts.Count >= 2)
        {
            var d0 = Dir(pts[1].P, pts[0].P); var d1 = Dir(pts[^2].P, pts[^1].P);
            pts[0] = pts[0] with { P = pts[0].P + new Vector3(d0.X, 0, d0.Y) * EndPad };
            pts[^1] = pts[^1] with { P = pts[^1].P + new Vector3(d1.X, 0, d1.Y) * EndPad };
        }
        // Stücke nur an Item-Grenzen teilen: jedes Straßenstück liegt ganz in einer Fläche
        var cuts = new List<int> { 0 };
        while (cuts[^1] < pts.Count - 1)
        {
            int from = cuts[^1], limit = Math.Min(from + MaxSide - 1, pts.Count - 1);
            int to = limit;
            if (limit < pts.Count - 1)
                for (int i = limit; i > from; i--) if (pts[i].Keep) { to = i; break; }
            cuts.Add(to);
        }
        for (int ci = 0; ci + 1 < cuts.Count; ci++)
        {
            int from = cuts[ci], to = cuts[ci + 1];
            var seg = pts.GetRange(from, to - from + 1);
            // an inneren Schnitten ebenfalls etwas überlappen
            if (from > 0) { var e0 = Dir(seg[1].P, seg[0].P); seg[0] = seg[0] with { P = seg[0].P + new Vector3(e0.X, 0, e0.Y) * EndPad }; }
            if (to < pts.Count - 1) { var e1 = Dir(seg[^2].P, seg[^1].P); seg[^1] = seg[^1] with { P = seg[^1].P + new Vector3(e1.X, 0, e1.Y) * EndPad }; }
            var right = new List<Vector3>(); var left = new List<Vector3>();
            for (int i = 0; i < seg.Count; i++)
            {
                var c = new Vector2(seg[i].P.X, seg[i].P.Z);
                Vector2 d = Vector2.Zero;
                if (i > 0) d += Dir(seg[i - 1].P, seg[i].P);
                if (i < seg.Count - 1) d += Dir(seg[i].P, seg[i + 1].P);
                if (d.LengthSquared() < 1e-9f) d = i > 0 ? Dir(seg[i - 1].P, seg[i].P) : Vector2.UnitX;
                d = Vector2.Normalize(d);
                var n = new Vector2(-d.Y, d.X);
                var pr = c + n * (seg[i].R + Margin); var pl = c - n * (seg[i].L + Margin);
                right.Add(new Vector3(pr.X, seg[i].P.Y, pr.Y));
                left.Add(new Vector3(pl.X, seg[i].P.Y, pl.Y));
            }
            left.Reverse();
            yield return right.Concat(left).ToList();
        }
    }

    static Vector2 Dir(Vector3 a, Vector3 b)
    {
        var d = new Vector2(b.X - a.X, b.Z - a.Z);
        return d.LengthSquared() > 1e-9f ? Vector2.Normalize(d) : Vector2.Zero;
    }

    /// <summary>Fläche mit positivem Umlaufsinn in (x, z) wie die SCS-Karte.</summary>
    static void AddArea(Map map, List<Vector3> poly, string rule, Result res)
    {
        if (poly.Count < 3) return;
        double a = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var p = poly[i]; var q = poly[(i + 1) % poly.Count];
            a += (double)p.X * q.Z - (double)q.X * p.Z;
        }
        if (a < 0) poly.Reverse();
        var ta = TrafficArea.Add(map, poly, rule);
        res.Areas++;
        res.ByRule[rule] = res.ByRule.GetValueOrDefault(rule) + 1;
    }

    static List<Vector2> Hull(List<Vector2> pts)
    {
        var p = pts.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
        if (p.Count < 3) return p;
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var h = new List<Vector2>();
        foreach (var v in p) { while (h.Count >= 2 && Cross(h[^2], h[^1], v) <= 0) h.RemoveAt(h.Count - 1); h.Add(v); }
        int lower = h.Count + 1;
        for (int i = p.Count - 2; i >= 0; i--) { var v = p[i]; while (h.Count >= lower && Cross(h[^2], h[^1], v) <= 0) h.RemoveAt(h.Count - 1); h.Add(v); }
        h.RemoveAt(h.Count - 1);
        return h;
    }
}
