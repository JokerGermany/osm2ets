// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Nebenfahrbahn: ein Service-Weg, der von einer Straße abgeht, ein paar Meter neben ihr herläuft und wieder in sie mündet (Haltebucht, Zufahrt
/// entlang der Häuser). In OSM liegt er oft nur 5 bis 10 m neben der Straßenachse; dort ragt schon der Seitenarm einer Einmündung hinein, und der
/// Weg käme fast längs an. Er rückt so weit hinaus, dass er an beiden Enden quer abgeht und dahinter einen Bogen hat.
/// </summary>
public static partial class Junctions
{
    /// <summary>Abstand (m) der Nebenfahrbahn zur Straßenachse: am liebsten der erste, bei Häusern oder anderen Straßen weniger. Näher als
    /// <see cref="LaybyNear"/> gilt sie als zu dicht.</summary>
    static readonly float[] LaybyWide = [18f, 17f, 16f, 15f];
    public const float LaybyNear = 13f, LaybyMin = 60f, LaybyRound = 7f;

    /// <summary>Hinausgerückte Nebenfahrbahnen: An ihren Einmündungen zählt das erste Stück quer zur Straße.</summary>
    static readonly HashSet<RoadEntry> Laybys = [];

    public static int WidenLaybys(List<RoadEntry> roads, List<string> warnings)
    {
        var done = new List<string>(); Laybys.Clear();
        foreach (var r in roads.ToList())
        {
            if (r.Closed || r.Runs is not [{ Highway: "service", Oneway: false, Bridge: false, Tunnel: false }] || IsAccess(r)
                || r.Start is not { Kind: "node", OsmNode: long a } || r.End is not { Kind: "node", OsmNode: long b } || a == b) continue;
            // die Straße daneben: ein Stück von einem Ende zum anderen, ziemlich gerade
            var m = roads.FirstOrDefault(o => o != r && !o.Closed && o.Runs.All(x => !x.Oneway && !x.Bridge && !x.Tunnel && Class21(x) == 1 && x.Highway != "service")
                && o.Start?.OsmNode is long s && o.End?.OsmNode is long e && (s == a && e == b || s == b && e == a));
            if (m is null) continue;
            Vector2 pa = P(r.Points[0]), pb = P(r.Points[^1]); float len = Vector2.Distance(pa, pb);
            if (len < LaybyMin || Interchanges.ArcLengthOf(m) > 1.02f * len || Interchanges.ArcLengthOf(r) > 1.2f * len) continue;
            var u = (pb - pa) / len; var n = new Vector2(-u.Y, u.X);
            var off = r.Points.Select(q => Vector2.Dot(P(q) - pa, n)).ToList(); float side = off.MaxBy(MathF.Abs);
            if (MathF.Abs(side) is < 3 or >= LaybyNear || off.Any(o => o * side < -1)) continue;
            n *= MathF.Sign(side);
            foreach (float w in LaybyWide)
            {
                // quer hinaus, runde Ecke, längs, runde Ecke, quer zurück
                var line = new List<Vector2> { pa };
                void Corner(Vector2 c, Vector2 from, Vector2 to)
                {
                    for (int k = 0; k <= 3; k++) { float t = k / 3f * MathF.PI / 2; line.Add(c - from * LaybyRound + to * LaybyRound + from * (MathF.Sin(t) * LaybyRound) - to * (MathF.Cos(t) * LaybyRound)); }
                }
                Corner(pa + n * w, n, u);
                // Zwischenpunkte: Über ein langes Stück ohne Punkte schwänge die Kurve sonst zur Straße hin
                Vector2 s0 = line[^1], s1 = pb + n * w - u * LaybyRound; int parts = Math.Max(1, (int)(Vector2.Distance(s0, s1) / 8));
                for (int k = 1; k < parts; k++) line.Add(Vector2.Lerp(s0, s1, k / (float)parts));
                Corner(pb + n * w, u, -n); line.Add(pb);
                if (Driveways.HousesHit([.. line.Select(q => new double[] { q.X, 0, q.Y })], true, 1e4f) > Driveways.HousesHit(r.Points, true, 1e4f)) continue;
                bool Blocked(RoadEntry o) => Enumerable.Range(1, o.Points.Count - 1).Any(k => Enumerable.Range(2, line.Count - 3).Any(j => LinesMeet(line[j - 1], line[j], P(o.Points[k - 1]), P(o.Points[k]), out _, out _)));
                if (roads.Any(o => o != r && o != m && Blocked(o))) continue;
                double ya = r.Points[0][1], yb = r.Points[^1][1], all = 0; for (int k = 1; k < line.Count; k++) all += Vector2.Distance(line[k - 1], line[k]);
                double at = 0; r.Points = [.. line.Select((q, k) => { if (k > 0) at += Vector2.Distance(line[k - 1], q); return new double[] { q.X, ya + (yb - ya) * at / all, q.Y }; })];
                r.Runs[0] = r.Runs[0].Span(0, r.Points.Count - 1); r.LengthM = Interchanges.ArcLengthOf(r); Laybys.Add(r); done.Add($"{r.Id} neben {m.Id} von {MathF.Abs(side):0} auf {w:0} m");
                break;
            }
        }
        if (done.Count > 0) warnings.Add($"Info: {done.Count} Nebenfahrbahnen so weit neben die Straße gerückt, dass sie quer einmünden: {string.Join(", ", done)}");
        return done.Count;
    }
}
