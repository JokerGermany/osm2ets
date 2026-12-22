// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// „Durchfahrt verboten“ (Zeichen 250) an jeder Einfahrt in einen Weg mit access=no/private: an dem Ende, an dem
/// er an eine andere, nicht gesperrte Straße oder ein Prefab anschließt, <see cref="Into"/> m in den Weg hinein
/// rechts in Fahrtrichtung (wie die Tempolimit-Schilder); auch an am Fahrbahnrand gekürzten Abzweigen. Auch an
/// Stichwegen, die frei am Autobahnrand enden – von der Autobahn aus sichtbar.
/// </summary>
public static class AccessSigns
{
    public const float Into = 3f, Snap = 1.5f;
    static bool Closed(RunEntry r) => r.Access is "no" or "private";

    /// <summary>Abstand (m) des Schilds an Autobahn-Stummeln außerhalb von Rand + Seitenabstand.</summary>
    public const float MotorwayOffset = 3f;
    /// <summary>Abstand (m) des Schilds vom Rand des Stummels.</summary>
    public const float StubGap = 1.5f;
    public static int Apply(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, SpeedLimitSpec spec, Ground? ground = null)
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
                // Stummel an der Autobahn (endet frei am Seitenstreifen): Schild neben der Autobahn, quer zu ihr,
                // vor der Zufahrt (stromauf), damit man es von der Autobahn aus sieht
                if (!joined && end?.Kind is "cut" or "trimmed" && Motorway(roads, styles, pe) is { } mw)
                {
                    var (foot, tg, edge) = mw;
                    var outward = Vector2.Normalize(pe - foot);
                    if (float.IsNaN(outward.X)) continue;
                    var stub = styles[r][atStart ? 0 : ^1];
                    // Punkt auf dem Stummel, der MotorwayOffset m außerhalb von Rand + Seitenabstand liegt
                    // (dem Verlauf des Stummels folgen, er kann gebogen sein)
                    float want = edge + spec.Clearance + MotorwayOffset;
                    var sp = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
                    Vector3 at = V(sp[0]); Vector2 sdir = Vector2.Zero;
                    for (int k2 = 0; k2 + 1 < sp.Count; k2++)
                    {
                        var a2 = V(sp[k2]); var b2 = V(sp[k2 + 1]);
                        float da = Vector2.Dot(new Vector2(a2.X, a2.Z) - foot, outward), db = Vector2.Dot(new Vector2(b2.X, b2.Z) - foot, outward);
                        sdir = Vector2.Normalize(new Vector2(b2.X - a2.X, b2.Z - a2.Z));
                        if (db >= want) { at = Vector3.Lerp(a2, b2, Math.Clamp((want - da) / MathF.Max(db - da, 1e-3f), 0, 1)); break; }
                        at = b2;
                    }
                    if (float.IsNaN(sdir.X) || sdir == Vector2.Zero) sdir = outward;
                    // seitlich StubGap m neben dem Weg, auf der Seite stromauf der Autobahn (-tg)
                    var side = new Vector2(-sdir.Y, sdir.X);
                    if (Vector2.Dot(side, tg) > 0) side = -side;
                    var pos2 = new Vector2(at.X, at.Z) + side * (stub.Width / 2 + StubGap);
                    float y = Ground.Stand(ground?.At(pos2), at.Y);
                    var sg = Sign.Add(map, new Vector3(pos2.X, y, pos2.Y), model);
                    // Bildseite zur Autobahn (wie bei den übrigen Schildern: Richtung = Blickrichtung des Betrachters)
                    sg.Node.Rotation = MathEx.GetNodeRotation(new Vector3(outward.X, 0, outward.Y));
                    sg.ItemFile = ItemFile.Base;
                    sg.ViewDistance = spec.ViewDistance;
                    n++;
                    continue;
                }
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
                var sign = Sign.Add(map, new Vector3(c.X, Ground.Stand(ground?.At(c), pos.Y), c.Y), model);
                sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
                sign.ItemFile = ItemFile.Base;
                sign.ViewDistance = spec.ViewDistance;
                n++;
            }
        }
        return n;
    }

    /// <summary>Nächste Autobahn-/Rampenfahrbahn bis 25 m: Fußpunkt auf ihrer Achse (Modellmitte), Fahrtrichtung,
    /// halbe Modellbreite.</summary>
    static (Vector2 Foot, Vector2 Dir, float Edge)? Motorway(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, Vector2 q)
    {
        (Vector2, Vector2, float)? best = null; float bd = 25f;
        foreach (var r in roads)
        {
            if (!r.Runs.Any(x => x.Highway is "motorway" or "motorway_link") || !styles.TryGetValue(r, out var st)) continue;
            for (int i = 1; i < r.Points.Count; i++)
            {
                var a = new Vector2((float)r.Points[i - 1][0], (float)r.Points[i - 1][2]); var b = new Vector2((float)r.Points[i][0], (float)r.Points[i][2]);
                var ab = b - a; float l2 = ab.LengthSquared();
                if (l2 < 1e-4f) continue;
                float t = Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1);
                var f = a + ab * t;
                var dir = ab / MathF.Sqrt(l2);
                var s0 = st[Math.Min(i - 1, st.Length - 1)];
                // Modellmitte liegt um ModelCenter rechts der Linie
                var fc = f + new Vector2(-dir.Y, dir.X) * s0.ModelCenter;
                float d = Vector2.Distance(q, fc);
                if (d < bd) { bd = d; best = (fc, dir, s0.Width / 2); }
            }
        }
        return best;
    }

    static bool Near(double[] q, Vector2 p) => Vector2.Distance(new Vector2((float)q[0], (float)q[2]), p) < Snap;
    static float D(double[] a, double[] b) => Vector2.Distance(new((float)a[0], (float)a[2]), new((float)b[0], (float)b[2]));
    static Vector3 V(double[] a) => new((float)a[0], (float)a[1], (float)a[2]);
}
