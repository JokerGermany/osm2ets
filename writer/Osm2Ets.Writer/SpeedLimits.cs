// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Tempolimits nach OSM (maxspeed, maxspeed:forward/backward; im Zwischenformat speed_forward/backward je Lauf).
/// Im Spiel gelten Tempolimits über Schilder, deren sign_model eine traffic_rule trägt (limit_NN, limit_end);
/// ohne Schild gilt die Regelgeschwindigkeit des Landes für die Spurklasse.
///
/// Je Straßen-Item und Fahrtrichtung: Schild am Beginn eines Abschnitts mit anderem Wert als davor
/// (0 = Ende-Schild, nur wenn davor eine Zahl galt), nach Prefabs und am Straßenanfang wiederholt
/// (Ende-Schild nach Prefabs nur, wenn ein einmündender Arm eine Zahl hatte). Lage wie in der SCS-Karte:
/// rechts in Fahrtrichtung, knapp außerhalb des Modellrands, Drehung = Fahrtrichtung; Richtungsfahrbahnen
/// ab <see cref="SpeedLimitSpec.LeftMinLanes"/> Spuren zusätzlich links. Nicht auf Brücken/in Tunneln,
/// nicht auf anderen Fahrbahnen oder in Prefabs (dann weiter stromab, bis 40 m).
/// </summary>
public static class SpeedLimits
{
    public sealed record Info(RunEntry Run, ResolvedStyle Style);

    public sealed class Result
    {
        public int Signs, End, Left, Changes, Repeats;
        public int NoModel, NoSpace, Short;
        public int CityStart, CityEnd, CityUnclear, CityFar, Replaced;
        public SortedDictionary<int, int> ByValue = [];
        public SortedSet<int> MissingValues = [];
    }

    const float Step = 5f, MaxShift = 40f, Margin = 0.3f, PrefabGap = 3f;

    static bool Excluded(Info i) => i.Run.Highway == "railway" || i.Style.Secret == true
                                    || i.Style.AiVehicles == false || i.Style.ShowInUiMap == false;

    static bool HasTraffic(Dictionary<Road, Info> info, Road r, bool fwd)
        => info.TryGetValue(r, out var i) && !Excluded(i) && (fwd || !i.Run.Oneway);

    static int? Speed(Dictionary<Road, Info> info, Road r, bool fwd)
        => info.TryGetValue(r, out var i) ? (fwd ? i.Run.SpeedForward : i.Run.SpeedBackward) : null;

    static IMapItem? Other(INode n, IMapItem self) => ReferenceEquals(n.ForwardItem, self) ? n.BackwardItem as IMapItem : n.ForwardItem as IMapItem;

    /// <summary>Nachbar am Anfang (pred) oder Ende (succ) der Fahrt: Straße samt Fahrtrichtung, Prefab oder nichts.</summary>
    static (Road? R, bool Fwd, Prefab? P) Next(Road r, bool fwd, bool pred)
    {
        var node = (fwd == pred) ? r.Node : r.ForwardNode;
        var o = Other(node, r);
        if (o is Prefab p) return (null, false, p);
        if (o is Road q)
        {
            // q setzt die Fahrt fort: Vorgänger endet am Knoten in Fahrtrichtung
            bool qFwd = pred ? ReferenceEquals(q.ForwardNode, node) : ReferenceEquals(q.Node, node);
            return (q, qFwd, null);
        }
        return (null, false, null);
    }

    /// <summary>Punkte entlang einer Fahrtrichtung (Position, Richtung, Item), Abstand ab Beginn.</summary>
    static List<(float S, Vector3 P, Vector2 D, Road R)> Samples(Road r, bool fwd, float s0)
    {
        var res = new List<(float, Vector3, Vector2, Road)>();
        int n = Math.Clamp((int)(Vector3.Distance(r.Node.Position, r.ForwardNode.Position) / 1f), 8, 400);   // etwa 1 m
        Vector3? last = null; float s = s0;
        for (int k = 0; k <= n; k++)
        {
            float t = fwd ? k / (float)n : 1 - k / (float)n;
            var op = r.InterpolateCurve(t);
            if (last is { } l) s += Vector3.Distance(l, op.Position);
            var d3 = Vector3.Transform(new Vector3(0, 0, -1), op.Rotation);
            var d = new Vector2(d3.X, d3.Z);
            if (d.LengthSquared() < 1e-9f) continue;
            d = Vector2.Normalize(fwd ? d : -d);
            res.Add((s, op.Position, d, r));
            last = op.Position;
        }
        return res;
    }

    public static Result Apply(Map map, Dictionary<Road, Info> info, SpeedLimitSpec spec,
                               List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                               List<CityLimitEntry>? cityLimits = null)
    {
        var res = new Result();
        var live = info.Keys.Where(r => map.MapItems.ContainsKey(r.Uid)).ToHashSet();
        foreach (var dead in info.Keys.Where(r => !live.Contains(r)).ToList()) info.Remove(dead);
        var prefabLanes = PrefabFootprint.Centres3(map).Select(v => new Vector2(v.X, v.Z)).ToList();
        // Fahrbahnbänder aller Straßen (Linie, Modellränder) für die Platzprüfung
        var segs = new List<(Vector2 A, Vector2 B, float L, float R)>();
        foreach (var e in roads)
        {
            if (!styles.TryGetValue(e, out var st)) continue;
            for (int i = 0; i + 1 < e.Points.Count && i < st.Length; i++)
            {
                var (l, rr) = TerrainClearance.Edges(st[i]);
                segs.Add((new((float)e.Points[i][0], (float)e.Points[i][2]), new((float)e.Points[i + 1][0], (float)e.Points[i + 1][2]), l, rr));
            }
        }
        bool Free(Vector2 p)
        {
            foreach (var (a, b, l, rr) in segs)
            {
                var ab = b - a; float len = ab.Length();
                if (len < 1e-3f) continue;
                var d = ab / len; var ap = p - a;
                float u = Vector2.Dot(ap, d);
                if (u < -0.5f || u > len + 0.5f) continue;
                float lat = d.X * ap.Y - d.Y * ap.X;   // > 0: rechts (x Osten, z Süden)
                if (lat > -l - Margin && lat < rr + Margin) return false;
            }
            foreach (var q in prefabLanes) if (Vector2.DistanceSquared(q, p) < PrefabGap * PrefabGap) return false;
            return true;
        }

        string? Model(int v) => spec.Signs.TryGetValue(v == 0 ? "end" : v.ToString(), out var m) ? m : null;

        // Ortstafeln. Am OSM-Punkt beginnende Fahrten (Straßen-Item und Richtung, die dort losgehen – an
        // Kreuzungen mehrere): führt eine in 50 hinein, ist sie der Ortsanfang; die Fahrten in die
        // Gegenrichtung sind das Ortsende. Ersetzt wird ein Tempolimit-Schild nur, wenn sein Abschnitt genau
        // an der Tafel beginnt (Ortsanfang: 50, Ortsende: 100 bzw. keine Begrenzung) – sonst bleibt es.
        var cityStarts = new HashSet<(Road, bool)>();
        var cityEnds = new HashSet<(Road, bool)>();
        if (cityLimits is { Count: > 0 } && (spec.CityStart is not null || spec.CityEnd is not null))
        {
            var all = info.Keys.Where(r => HasTraffic(info, r, true) || HasTraffic(info, r, false))
                          .Select(r => (R: r, S: Samples(r, true, 0))).ToList();
            foreach (var cl in cityLimits)
            {
                var pt = new Vector2((float)cl.Position[0], (float)cl.Position[1]);
                float Dist((float S, Vector3 P, Vector2 D, Road R) x) => Vector2.Distance(new Vector2(x.P.X, x.P.Z), pt);
                float bd = all.Count == 0 ? float.MaxValue : all.Min(a => a.S.Min(Dist));
                if (bd > spec.CitySnap) { res.CityFar++; continue; }
                // Fahrten, die am Punkt beginnen: (Item, Richtung, Abstand ab Item-Anfang in Fahrtrichtung)
                var leave = new List<(Road R, bool Fwd, bool AtStart, Vector3 P, Vector2 D)>();
                foreach (var (r, sm) in all)
                {
                    int k = Enumerable.Range(0, sm.Count).MinBy(q => Dist(sm[q]));
                    if (Dist(sm[k]) > bd + 1.5f) continue;
                    float len = sm[^1].S, at = sm[k].S;
                    foreach (bool f in new[] { true, false })
                    {
                        if (!HasTraffic(info, r, f)) continue;
                        float t = f ? at : len - at;
                        if (t > len - 1.5f) continue;   // Fahrt endet hier
                        leave.Add((r, f, t < 1.5f, sm[k].P, f ? sm[k].D : -sm[k].D));
                    }
                }
                var starts = leave.Where(x => Speed(info, x.R, x.Fwd) == 50).ToList();
                if (starts.Count != 1) { res.CityUnclear++; continue; }
                var st0 = starts[0];
                var ends = leave.Where(x => x.R != st0.R || x.Fwd != st0.Fwd).Where(x => Vector2.Dot(x.D, st0.D) < -0.5f).ToList();
                foreach (var (x, start) in ends.Select(e => (e, false)).Prepend((st0, true)))
                {
                    var model = start ? spec.CityStart : spec.CityEnd;
                    if (model is null) continue;
                    var sm = Samples(x.R, x.Fwd, 0);
                    int k0 = Enumerable.Range(0, sm.Count).MinBy(q => Dist(sm[q]));
                    var (el, er) = TerrainClearance.Edges(info[x.R].Style);
                    for (int k = k0; k < sm.Count && sm[k].S <= sm[k0].S + 20; k++)
                    {
                        var (_, pos, dir, _) = sm[k];
                        var pr = new Vector2(pos.X, pos.Z) + new Vector2(-dir.Y, dir.X) * ((ItemForward(x.R, pos, dir) ? er : el) + spec.Clearance);
                        if (!Free(pr)) continue;
                        Add(map, spec, model, new Vector3(pr.X, pos.Y, pr.Y), dir);
                        if (x.AtStart) (start ? cityStarts : cityEnds).Add((x.R, x.Fwd));
                        if (start) res.CityStart++; else res.CityEnd++;
                        res.Signs++;
                        break;
                    }
                }
            }
        }
        bool ReplacedByCity(Road r, bool fwd, int v)
            => (v == 50 && cityStarts.Contains((r, fwd))) || (v is 0 or 100 && cityEnds.Contains((r, fwd)));

        foreach (var r in info.Keys.ToList())
            foreach (bool fwd in new[] { true, false })
            {
                if (!HasTraffic(info, r, fwd)) continue;
                int? v = Speed(info, r, fwd);
                if (v is null) continue;
                var (q, qf, p) = Next(r, fwd, pred: true);
                float at;
                if (q is not null && info.ContainsKey(q))
                {
                    int? u = Speed(info, q, qf);
                    if (u == v || (v == 0 && u is null or 0)) continue;
                    at = 0.5f; res.Changes++;
                }
                else
                {
                    if (!spec.RepeatAfterJunctions && p is not null) continue;
                    if (v == 0)
                    {
                        // Ende nur, wenn ein einmündender Arm des Prefabs eine Begrenzung hatte
                        if (p is null || !p.Nodes.Any(nd => Other(nd, p) is Road a && a != r
                                && (ReferenceEquals(a.ForwardNode, nd) ? HasTraffic(info, a, true) && Speed(info, a, true) > 0
                                                                       : HasTraffic(info, a, false) && Speed(info, a, false) > 0)))
                            continue;
                    }
                    at = spec.AfterJunction; res.Repeats++;
                }
                if (ReplacedByCity(r, fwd, v.Value)) { res.Replaced++; continue; }
                if (Model(v.Value) is not { } model) { res.NoModel++; res.MissingValues.Add(v.Value); continue; }

                // Strecke gleichen Werts in Fahrtrichtung abtasten
                var pts = new List<(float S, Vector3 P, Vector2 D, Road R)>();
                Road? cur = r; bool cf = fwd; float s = 0;
                var seen = new HashSet<Road>();
                while (cur is not null && seen.Add(cur) && HasTraffic(info, cur, cf) && Speed(info, cur, cf) == v && s < at + MaxShift + 1)
                {
                    var sm = Samples(cur, cf, s);
                    pts.AddRange(sm);
                    s = sm.Count > 0 ? sm[^1].S : s;
                    var (nq, nf, _) = Next(cur, cf, pred: false);
                    cur = nq; cf = nf;
                }
                bool placed = false;
                for (float want = at; want <= at + MaxShift && !placed; want += Step)
                {
                    int k = pts.FindIndex(x => x.S >= want);
                    if (k < 0) { res.Short++; break; }
                    var (_, pos, dir, item) = pts[k];
                    var run = info[item].Run;
                    if (run.Bridge || run.Tunnel) continue;
                    var (el, er) = TerrainClearance.Edges(info[item].Style);
                    var right = new Vector2(-dir.Y, dir.X);
                    bool itemFwd = ItemForward(item, pos, dir);
                    float edgeR = itemFwd ? er : el, edgeL = itemFwd ? el : er;
                    var c = new Vector2(pos.X, pos.Z);
                    
                    var pr = c + right * (edgeR + spec.Clearance);
                    if (!Free(pr)) continue;
                    Add(map, spec, model, new Vector3(pr.X, pos.Y, pr.Y), dir);
                    placed = true; res.Signs++;
                    if (v == 0) res.End++;
                    res.ByValue[v.Value] = res.ByValue.GetValueOrDefault(v.Value) + 1;
                    if (run.Oneway && (run.Lanes ?? 1) >= spec.LeftMinLanes)
                    {
                        var pl = c - right * (edgeL + spec.Clearance);
                        if (Free(pl)) { Add(map, spec, model, new Vector3(pl.X, pos.Y, pl.Y), dir); res.Left++; res.Signs++; }
                    }
                    if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null)
                        Console.Error.WriteLine($"SPEED {v} at ({pr.X:0.0},{pr.Y:0.0}) dir ({dir.X:0.00},{dir.Y:0.00}) {(at > 1 ? "repeat" : "change")}");
                }
                if (!placed && pts.Count > 0 && pts[^1].S >= at) res.NoSpace++;
            }
        return res;
    }

    /// <summary>Fährt man in Richtung <paramref name="dir"/> mit der Linienrichtung des Items?</summary>
    static bool ItemForward(Road item, Vector3 pos, Vector2 dir)
    {
        var d = item.ForwardNode.Position - item.Node.Position;
        return Vector2.Dot(new Vector2(d.X, d.Z), dir) >= 0;
    }

    static void Add(Map map, SpeedLimitSpec spec, string model, Vector3 pos, Vector2 dir)
    {
        var sign = Sign.Add(map, pos, model);
        sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
        sign.ItemFile = ItemFile.Base;   // mit Verkehrsregel (TruckLib-Doku)
        sign.ViewDistance = spec.ViewDistance;
    }
}
