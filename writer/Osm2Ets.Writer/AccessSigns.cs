// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// „Durchfahrt verboten“ (Zeichen 250) an jeder Einfahrt in einen Weg mit access=no/private: an dem Ende, an dem
/// er an eine andere, nicht gesperrte Straße oder ein Prefab anschließt, <see cref="Into"/> m in den Weg hinein
/// rechts in Fahrtrichtung (wie die Tempolimit-Schilder); auch an am Fahrbahnrand gekürzten Abzweigen. Offene
/// Enden (z. B. Stichwege, die an der Autobahn enden) bekommen keins.
/// </summary>
public static class AccessSigns
{
    public const float Into = 4f, Snap = 1.5f;
    static bool Closed(RunEntry r) => r.Access is "no" or "private";

    public static int Apply(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, SpeedLimitSpec spec)
    {
        if (spec.NoThroughTraffic is not { } model) return 0;
        int n = 0;
        foreach (var r in roads)
        {
            if (r.Points.Count < 2 || !styles.TryGetValue(r, out var st)) continue;
            foreach (var atStart in new[] { true, false })
            {
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                if (!Closed(run) || run.Bridge || run.Tunnel) continue;
                var end = atStart ? r.Start : r.End;
                var p = atStart ? r.Points[0] : r.Points[^1];
                var pe = new Vector2((float)p[0], (float)p[2]);
                bool joined = end?.Kind == "prefab"
                    || end?.Kind == "node" && roads.Any(o => o != r && o.Points.Count > 1
                        && (Near(o.Points[0], pe) && !Closed(o.Runs[0]) || Near(o.Points[^1], pe) && !Closed(o.Runs[^1])))
                    // am Fahrbahnrand gekürzter Abzweig: die Straßen am alten Knoten
                    || end?.Kind == "trimmed" && end.OsmNode is long id && roads.Any(o => o != r
                        && (o.Start?.OsmNode == id && !Closed(o.Runs[0]) || o.End?.OsmNode == id && !Closed(o.Runs[^1])));
                if (!joined) continue;
                // Punkt Into m in den Weg hinein, Richtung = in den Weg hinein
                var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
                float acc = 0; int k = 0;
                while (k + 1 < pts.Count && acc + D(pts[k], pts[k + 1]) < Into) { acc += D(pts[k], pts[k + 1]); k++; }
                if (k + 1 >= pts.Count) continue;
                var a = V(pts[k]); var b = V(pts[k + 1]);
                float t = (Into - acc) / MathF.Max(D(pts[k], pts[k + 1]), 1e-3f);
                var pos = Vector3.Lerp(a, b, Math.Clamp(t, 0, 1));
                var dir = Vector2.Normalize(new Vector2(b.X - a.X, b.Z - a.Z));
                var style = st[atStart ? 0 : st.Length - 1];
                var right = new Vector2(-dir.Y, dir.X);
                var c = new Vector2(pos.X, pos.Z) + right * (style.Width / 2 + spec.Clearance);
                var sign = Sign.Add(map, new Vector3(c.X, pos.Y, c.Y), model);
                sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
                sign.ItemFile = ItemFile.Base;
                sign.ViewDistance = spec.ViewDistance;
                n++;
            }
        }
        return n;
    }

    static bool Near(double[] q, Vector2 p) => Vector2.Distance(new Vector2((float)q[0], (float)q[2]), p) < Snap;
    static float D(double[] a, double[] b) => Vector2.Distance(new((float)a[0], (float)a[2]), new((float)b[0], (float)b[2]));
    static Vector3 V(double[] a) => new((float)a[0], (float)a[1], (float)a[2]);
}
