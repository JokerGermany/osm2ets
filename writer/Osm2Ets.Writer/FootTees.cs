// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen und Feldwege, die an einem durchlaufenden Fuß- oder Radweg enden. In OSM reichen sie bis auf dessen Mitte; im Spiel ist ein
/// Straßenende ein gerader Schnitt quer zur Straße, bei spitzem Winkel ragte es deshalb als Rechteck über den Weg hinaus. Hier biegt die
/// Straße in einem Bogen rechtwinklig ein und endet knapp unter dem Rand des Weges, der ohne Senke durchläuft.
/// Aus: OSM2ETS_NO_FOOT_TEES=1.
/// </summary>
internal static class FootTees
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_FOOT_TEES") != "1";
    /// <summary>So weit (m) reicht das Ende unter den Rand des Weges, so viel (m) liegt es tiefer; auf einem Weg mit Gefälle etwas mehr,
    /// weil das Straßenende waagrecht ist und sonst eine Ecke herausschaut.</summary>
    public const float Reach = 0.35f, Drop = 0.03f;
    /// <summary>Halbmesser des Bogens (m) in der Straßenmitte und gerades Stück davor (m).</summary>
    public const float Radius = 8f, Straight = 1.5f;
    /// <summary>Flacher (Grad) auftreffende Straßen laufen neben dem Weg her und bleiben.</summary>
    public const float LeastAngle = 20f;
    /// <summary>So weit (m) muss der Weg nach beiden Seiten weitergehen; so lang (m) muss die Straße sein.</summary>
    const float Beyond = 4f, Least = 30f;

    static Vector2 Flat(double[] p) => new((float)p[0], (float)p[2]);

    static (float Dist, float S, Vector2 Foot, Vector2 Dir, float Y, int Seg) Nearest(RoadEntry way, Vector2 p)
    {
        (float, float, Vector2, Vector2, float, int) best = (float.MaxValue, 0, default, default, 0, 0); float s = 0;
        for (int i = 0; i + 1 < way.Points.Count; i++)
        {
            Vector2 a = Flat(way.Points[i]), ab = Flat(way.Points[i + 1]) - a; float l = ab.Length(); if (l < 1e-3f) continue;
            float t = Math.Clamp(Vector2.Dot(p - a, ab) / (l * l), 0, 1), d = Vector2.Distance(p, a + ab * t);
            if (d < best.Item1) best = (d, s + t * l, a + ab * t, ab / l, (float)(way.Points[i][1] + t * (way.Points[i + 1][1] - way.Points[i][1])), i);
            s += l;
        }
        return best;
    }

    /// <summary>Neuer Punkt auf dem Weg bei <paramref name="at"/> m, wenn dort nicht schon fast einer liegt.</summary>
    static void Insert(RoadEntry way, float at)
    {
        for (int i = 0; i + 1 < way.Points.Count; i++)
        {
            double[] a = way.Points[i], b = way.Points[i + 1]; float l = Vector2.Distance(Flat(a), Flat(b));
            if (at > 1.5f && at < l - 1.5f)
            {
                double t = at / l; way.Points.Insert(i + 1, a.Zip(b, (u, v) => u + (v - u) * t).ToArray());
                foreach (var x in way.Runs) { if (x.From > i) x.From++; if (x.To > i) x.To++; }
                return;
            }
            if ((at -= l) < 0) return;
        }
    }

    /// <summary>Rückgabe: Straße, Ende und Weg jeder umgelegten Stelle.</summary>
    public static List<(RoadEntry Street, bool AtStart, RoadEntry Way)> Apply(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        var res = new List<(RoadEntry, bool, RoadEntry)>();
        if (!Enabled) return res;
        var ways = roads.Where(r => r.Points.Count >= 2 && r.Runs.All(Headroom.Foot)).ToList();
        var streets = roads.Where(r => r.Points.Count >= 2 && !r.Runs.Any(Headroom.Foot) && !MapWriter.IsRail(r)).ToList();
        foreach (var r in streets)
            foreach (bool atStart in new[] { true, false })
            {
                if (r.Closed || (atStart ? r.Start : r.End)?.Kind == "prefab") continue;
                var run = atStart ? r.Runs[0] : r.Runs[^1]; if (run.Bridge || run.Tunnel) continue;
                // Punkte vom Ende her
                var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList(); var end = Flat(pts[0]);
                var at = ways.Select(w => (W: w, N: Nearest(w, end))).Where(x => x.N.Dist < 1f && MathF.Abs(x.N.Y - (float)pts[0][1]) < 1.5f).OrderBy(x => x.N.Dist).FirstOrDefault();
                if (at.W is not { } way) continue;
                var wrun = way.Runs.FirstOrDefault(x => x.From <= at.N.Seg && at.N.Seg < x.To) ?? way.Runs[^1]; if (wrun.Bridge || wrun.Tunnel) continue;
                // geht die Straße hier weiter, ist es kein Ende
                if (streets.Any(o => new[] { (o.Points[0], true), (o.Points[^1], false) }.Any(e => !(o == r && e.Item2 == atStart) && Vector2.Distance(Flat(e.Item1), end) < 1f))) continue;
                float len = 0; for (int i = 1; i < pts.Count; i++) len += Vector2.Distance(Flat(pts[i - 1]), Flat(pts[i]));
                if (len < Least) continue;

                Vector2 axis = at.N.Dir, n = new(-axis.Y, axis.X), o0 = at.N.Foot;
                float half = halfWidth(wrun);
                // Linie der Straße hinter dem Ende: erster Punkt in 25 m
                float s = 0; var back = end; int bi = 1;
                for (; bi < pts.Count; bi++) { float l = Vector2.Distance(back, Flat(pts[bi])); if (s + l >= 25) { back += (Flat(pts[bi]) - back) * ((25 - s) / l); break; } s += l; back = Flat(pts[bi]); }
                var h = Vector2.Normalize(back - end); if (Vector2.Dot(h, n) < 0) n = -n;
                float sin = Vector2.Dot(h, n), turn = MathF.Acos(Math.Clamp(sin, -1, 1));      // Winkel, um den der Bogen dreht
                if (sin < MathF.Sin(LeastAngle * MathF.PI / 180)) continue;
                float tangent = Radius * MathF.Tan(turn / 2), high = half - Reach + Straight + tangent;
                // Knick des Bogens: Punkt der Straße, der high m neben der Wegmitte liegt; das neue Ende liegt genau davor
                Vector2 corner = o0 + h * (high / sin), foot = corner - n * high;
                var f = Nearest(way, foot); if (f.Dist > 1f) continue;      // der Weg biegt vorher ab
                float total = 0; for (int i = 0; i + 1 < way.Points.Count; i++) total += Vector2.Distance(Flat(way.Points[i]), Flat(way.Points[i + 1]));
                if (f.S < Beyond || total - f.S < Beyond || at.N.S < Beyond || total - at.N.S < Beyond) continue;
                var tip = f.Foot + n * (half - Reach);
                float used = high / sin + tangent;      // so viel der alten Straße entfällt
                if (used > len - 10 || used > 25) continue;

                // Das Spiel legt eine Kurve durch die Punkte des Weges: vor und hinter dem Straßenende je ein Punkt, dazwischen ist er gerade
                foreach (float side in new[] { -1f, 1f }) Insert(way, f.S + side * (halfWidth(run) + 1.5f));
                f = Nearest(way, foot);
                var (wa, wb) = (way.Points[f.Seg], way.Points[f.Seg + 1]); float slope = MathF.Abs((float)(wb[1] - wa[1])) / MathF.Max(Vector2.Distance(Flat(wa), Flat(wb)), 1f);
                Overlaps.CutEnd(r, atStart, used);
                if (!atStart) Connector.Reverse(r);
                var from = r.Points[0]; float y0 = (float)from[1], y1 = f.Y - Drop - slope * halfWidth(run) / 2; Vector2 p0 = Flat(from), p2 = corner - n * tangent, mid = corner * 0.5f + (p0 + p2) * 0.25f;
                var add = new List<Vector2> { tip };
                if (turn > 0.2f) { add.Add(p2); if (tangent > 2.2f) add.Add(mid); }
                float all = 0; var q = p0; foreach (var v in Enumerable.Reverse(add)) { all += Vector2.Distance(q, v); q = v; }
                float arc = 0; q = tip;
                r.Points.InsertRange(0, add.Select(v => { arc += Vector2.Distance(q, v); q = v; return new double[] { v.X, y1 + (y0 - y1) * arc / all, v.Y }; }));
                foreach (var x in r.Runs) { x.From += add.Count; x.To += add.Count; }
                r.Runs[0].From = 0;
                if (!atStart) Connector.Reverse(r);
                r.LengthM = Interchanges.ArcLengthOf(r);
                if (atStart) r.Start = new EndInfo { Kind = "trimmed" }; else r.End = new EndInfo { Kind = "trimmed" };
                res.Add((r, atStart, way));
            }
        return res;
    }
}
