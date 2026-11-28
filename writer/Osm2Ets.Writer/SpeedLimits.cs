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

        // Ortstafeln: Richtung aus den Tempolimits davor/dahinter (dahinter 50 = Ortseingang)
        var cities = new List<(Vector2 C, Vector2 D, bool Start)>();
        if (cityLimits is { Count: > 0 } && (spec.CityStart is not null || spec.CityEnd is not null))
        {
            var all = info.Keys.Where(r => HasTraffic(info, r, true) || HasTraffic(info, r, false))
                          .Select(r => (R: r, S: Samples(r, true, 0))).ToList();
            foreach (var cl in cityLimits)
            {
                var pt = new Vector2((float)cl.Position[0], (float)cl.Position[1]);
                Road? best = null; int bi = -1; float bd = float.MaxValue; List<(float S, Vector3 P, Vector2 D, Road R)>? bs = null;
                foreach (var (r, sm) in all)
                    for (int k = 0; k < sm.Count; k++)
                    {
                        float d = Vector2.Distance(new Vector2(sm[k].P.X, sm[k].P.Z), pt);
                        if (d < bd) { bd = d; best = r; bi = k; bs = sm; }
                    }
                if (best is null || bd > spec.CitySnap) { res.CityFar++; continue; }
                float len = bs![^1].S, at = bs[bi].S;
                int Score(bool fwd)
                {
                    if (!HasTraffic(info, best, fwd)) return 0;
                    float t = fwd ? at : len - at;
                    int? Val((Road? R, bool F, Prefab? P) n) => n.R is not null ? Speed(info, n.R, n.F) : null;
                    int? before = t > 3 ? Speed(info, best, fwd) : Val(Next(best, fwd, pred: true));
                    int? after = t < len - 3 ? Speed(info, best, fwd) : Val(Next(best, fwd, pred: false));
                    bool Rural(int? v) => v is 0 or >= 70;
                    return (after == 50 ? 1 : 0) + (Rural(before) ? 1 : 0) - (before == 50 ? 1 : 0) - (Rural(after) ? 1 : 0);
                }
                int score = Score(true) - Score(false);
                if (score == 0) { res.CityUnclear++; continue; }
                foreach (bool fwd in new[] { true, false })
                {
                    if (!HasTraffic(info, best, fwd)) continue;
                    bool start = (score > 0) == fwd;
                    var model = start ? spec.CityStart : spec.CityEnd;
                    if (model is null) continue;
                    var sm = fwd ? bs : Samples(best, false, 0);
                    int k0 = fwd ? bi : sm.FindIndex(x => x.S >= len - at - 0.01f);
                    if (k0 < 0) k0 = sm.Count - 1;
                    var (el, er) = TerrainClearance.Edges(info[best].Style);
                    for (int k = k0; k < sm.Count && sm[k].S <= sm[k0].S + 20; k++)
                    {
                        var (_, pos, dir, _) = sm[k];
                        var c = new Vector2(pos.X, pos.Z);
                        var pr = c + new Vector2(-dir.Y, dir.X) * ((fwd ? er : el) + spec.Clearance);
                        if (!Free(pr)) continue;
                        Add(map, spec, model, new Vector3(pr.X, pos.Y, pr.Y), dir);
                        cities.Add((c, dir, start));
                        if (start) res.CityStart++; else res.CityEnd++;
                        res.Signs++;
                        break;
                    }
                }
            }
        }
        bool ReplacedByCity(Vector2 c, Vector2 dir, int v)
        {
            foreach (var (cc, cd, start) in cities)
                if (Vector2.Dot(dir, cd) > 0.7f && Vector2.Distance(c, cc) < 60 && Vector2.Dot(dir, c - cc) > -5
                    && (start ? v == 50 : v is 0 or 100)) return true;
            return false;
        }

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
                    if (ReplacedByCity(c, dir, v.Value)) { res.Replaced++; placed = true; break; }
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
                if (!placed && pts.Count > 0 && !ReplacedByCity(new Vector2(pts[0].P.X, pts[0].P.Z), pts[0].D, v.Value) && pts[^1].S >= at) res.NoSpace++;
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
