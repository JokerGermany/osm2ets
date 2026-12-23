// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Ein Weg gabelt sich gleich neben der Straße, von der er abzweigt (Runde um einen Teich, Dreieck einer Zufahrt): zwei Einmündungen
/// wenige Meter auseinander. Zusammengefasst gäbe das vier Arme, zwei davon auf derselben Seite, und dafür gibt es kein Prefab. Die kurze
/// Verbindung entfällt, beide Äste münden einzeln, je <see cref="Side"/> m links und rechts davon. Nur schmale, befestigte Wege.
/// Aus: OSM2ETS_NO_FORK_SPREAD=1.
/// </summary>
public static class ForkSpread
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_FORK_SPREAD") != "1";
    /// <summary>Abstand (m) der neuen Einmündungen von der alten: Das T-Prefab schmaler Wege (mod_ger_42) reicht längs 8 m, quer 9 m weit.</summary>
    public const float Side = 10f;
    /// <summary>Breiteste Straße (m), für die das passt.</summary>
    public const float MaxWidth = 5f;
    /// <summary>Punkte eines Astes näher (m) an seiner neuen Einmündung fallen weg: Platz für Prefab und Bogen.</summary>
    const float Clear = 14f;
    /// <summary>So lang (m) müssen die Äste und die durchgehende Straße beiderseits sein.</summary>
    const float LeastBranch = 30f, LeastMain = 30f;

    static Vector2 Flat(double[] p) => new((float)p[0], (float)p[2]);
    static long? Node(EndInfo? e) => e?.Kind == "node" ? e.OsmNode : null;

    /// <summary>Punkt in <paramref name="at"/> m Entfernung vom Anfang der Punktfolge und Nummer des ersten Punkts dahinter.</summary>
    static (double[] P, int Next) Along(List<double[]> p, float at)
    {
        for (int i = 1; i < p.Count; i++)
        {
            float len = Vector2.Distance(Flat(p[i - 1]), Flat(p[i]));
            if (at < len) { double t = at / len; return (p[i - 1].Zip(p[i], (a, b) => a + (b - a) * t).ToArray(), i); }
            at -= len;
        }
        return (p[^1], p.Count);
    }

    /// <summary>Straße am Ende <paramref name="start"/> kürzen: Sie beginnt bei <paramref name="p"/>, danach Punkt <paramref name="next"/> (von dort gezählt).</summary>
    static void Cut(RoadEntry r, bool start, double[] p, int next, long node)
    {
        int n = r.Points.Count, drop = next - 1;    // entfallende Punkte; p ersetzt den letzten davon
        if (start)
        {
            r.Points = [p, .. r.Points.Skip(next)];
            r.Runs = r.Runs.Where(x => x.To > drop).Select(x => x.Span(Math.Max(0, x.From - drop), x.To - drop)).ToList();
            r.Start = new EndInfo { Kind = "node", OsmNode = node };
        }
        else
        {
            int last = n - 1 - drop;
            r.Points = [.. r.Points.Take(last), p];
            r.Runs = r.Runs.Where(x => x.From < last).Select(x => x.Span(x.From, Math.Min(x.To, last))).ToList();
            r.End = new EndInfo { Kind = "node", OsmNode = node };
        }
        r.LengthM = Interchanges.ArcLengthOf(r);
    }

    /// <summary>Rückgabe: OSM-Knoten der aufgelösten Gabelungen.</summary>
    public static List<long> Apply(List<RoadEntry> roads, Func<RunEntry, float> width)
    {
        var done = new List<long>();
        if (!Enabled) return done;
        long id = Math.Min(-1_000_000, roads.SelectMany(r => new[] { Node(r.Start), Node(r.End) }).Min() ?? 0) - 1;
        foreach (var link in roads.ToList())
        {
            if (!roads.Contains(link) || Node(link.Start) is null || Node(link.End) is null || Node(link.Start) == Node(link.End)
                || Interchanges.ArcLengthOf(link) >= Junctions.CollapseMax || link.Runs.Any(x => x.Oneway)) continue;
            foreach (bool atStart in new[] { true, false })
            {
                // die beiden anderen Straßen am Knoten der durchgehenden Straße und an der Gabelung, je vom Knoten aus gesehen
                long main = Node(atStart ? link.Start : link.End)!.Value, fork = Node(atStart ? link.End : link.Start)!.Value;
                List<(RoadEntry R, bool Start)> At(long node) => roads.Where(r => r != link)
                    .SelectMany(r => new[] { (r, true), (r, false) }).Where(x => Node(x.Item2 ? x.r.Start : x.r.End) == node).ToList();
                var m = At(main); var f = At(fork);
                if (m.Count != 2 || f.Count != 2 || m.Concat(f).Select(x => x.R).Distinct().Count() != 4) continue;
                List<double[]> Pts((RoadEntry R, bool Start) x) => x.Start ? x.R.Points : Enumerable.Reverse(x.R.Points).ToList();
                bool Fits((RoadEntry R, bool Start) x, float least)
                {
                    // schmaler, befestigter Weg ohne Bauwerk bis least m
                    float s = 0; var p = Pts(x); int n = p.Count - 1;
                    for (int i = 0; i < n && s < least; i++)
                    {
                        int seg = x.Start ? i : n - 1 - i; var run = x.R.Runs.FirstOrDefault(q => q.From <= seg && seg < q.To) ?? x.R.Runs[^1];
                        if (run.Bridge || run.Tunnel || run.Oneway || Junctions.IsDirtTrack(run) || Headroom.Foot(run) || width(run) > MaxWidth) return false;
                        s += Vector2.Distance(Flat(p[i]), Flat(p[i + 1]));
                    }
                    return s >= least && !x.R.Closed;
                }
                if (!m.All(x => Fits(x, LeastMain)) || !f.All(x => Fits(x, LeastBranch))) continue;
                Vector2 o = Flat(Pts(m[0])[0]), q = Flat(Pts(f[0])[0]);
                Vector2 Dir((RoadEntry, bool) x, Vector2 from) => Vector2.Normalize(Flat(Along(Pts(x), Side).P) - from);
                Vector2 d0 = Dir(m[0], o), d1 = Dir(m[1], o), up = Vector2.Normalize(q - o);
                // durchgehende Straße gerade, Verbindung quer dazu, die Äste gehen nach beiden Seiten und nicht zurück über die Straße
                var along = Vector2.Normalize(d1 - d0);
                if (Vector2.Dot(d0, d1) > -0.9f || MathF.Abs(Vector2.Dot(up, along)) > 0.5f) continue;
                Vector2 e0 = Dir(f[0], q), e1 = Dir(f[1], q);
                if (Vector2.Dot(e0, along) > Vector2.Dot(e1, along)) { f.Reverse(); (e0, e1) = (e1, e0); }
                var nr = new Vector2(-along.Y, along.X); if (Vector2.Dot(nr, up) < 0) nr = -nr;
                if (Vector2.Dot(e0, along) > -0.4f || Vector2.Dot(e1, along) < 0.4f || Vector2.Dot(e0, nr) < 0.1f || Vector2.Dot(e1, nr) < 0.1f) continue;

                var style = m[0].R; var run0 = m[0].Start ? style.Runs[0] : style.Runs[^1];
                var mid = new RoadEntry { Id = style.Id + "f", Chain = style.Chain, Piece = style.Piece, Role = style.Role, Points = [Pts(m[0])[0]] };
                for (int k = 0; k < 2; k++)
                {
                    long node = id--; var (p, next) = Along(Pts(m[k]), Side); var inner = Pts(m[k]).Take(next).Skip(1).Append(p).ToList();
                    if (k == 0) { mid.Points.InsertRange(0, Enumerable.Reverse(inner)); mid.Start = new EndInfo { Kind = "node", OsmNode = node }; }
                    else { mid.Points.AddRange(inner); mid.End = new EndInfo { Kind = "node", OsmNode = node }; }
                    Cut(m[k].R, m[k].Start, p, next, node);
                    var b = Pts(f[k]); int first = b.FindIndex(x => Vector2.Distance(Flat(x), Flat(p)) >= Clear); if (first < 1) first = b.Count - 1;
                    Cut(f[k].R, f[k].Start, (double[])p.Clone(), first, node);
                }
                mid.Runs = [run0.Span(0, mid.Points.Count - 1)]; mid.LengthM = Interchanges.ArcLengthOf(mid);
                roads.Remove(link); roads.Insert(roads.IndexOf(style) + 1, mid);
                done.Add(fork);
                break;
            }
        }
        return done;
    }
}
