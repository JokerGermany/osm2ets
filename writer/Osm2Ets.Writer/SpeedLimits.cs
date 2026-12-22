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
/// Ortstafeln (OSM traffic_sign=city_limit) siehe unten; innerorts (<see cref="UrbanAreas"/>) entfallen
/// 50er-Schilder, außer nach einer anderen Begrenzung.
/// </summary>
public static class SpeedLimits
{
    public sealed record Info(RunEntry Run, ResolvedStyle Style);

    public sealed class Result
    {
        public int Signs, End, Left, Changes, Repeats;
        public int NoModel, NoSpace, Short;
        public int CityStart, CityEnd, CityUnclear, CityFar, Replaced, UrbanSkipped, CityByPlace, CityByResidential, CityByBuiltUp, CityInPrefab, CityNamedNear, CityNoName;
        public UrbanAreas.Result Urban = new();
        public List<long> UnclearOsm = [];
        public SortedDictionary<int, int> ByValue = [];
        public SortedSet<int> MissingValues = [];
    }

    const float Step = 5f, MaxShift = 40f, Margin = 0.3f, PrefabGap = 3f;
    /// <summary>Ortstafel und Beginn eines Tempolimit-Abschnitts gelten als dieselbe Stelle (m): OSM teilt den Weg
    /// oft am Kreuzungsknoten wenige Meter neben dem Tafel-Knoten; die Kartenlinie ist zudem vereinfacht.</summary>
    public const float SameSpot = 10f;
    /// <summary>So weit (m) bleibt ein Tempolimit-Schild von einer Ortstafel weg (sonst stehen sie ineinander).</summary>
    public const float CityGap = 4f;

    internal static bool Excluded(Info i) => i.Run.Highway == "railway" || i.Style.Secret == true
                                    || i.Style.AiVehicles == false || i.Style.ShowInUiMap == false;

    static bool HasTraffic(Dictionary<Road, Info> info, Road r, bool fwd)
        => info.TryGetValue(r, out var i) && !Excluded(i) && (fwd || !i.Run.Oneway);

    static int? Speed(Dictionary<Road, Info> info, Road r, bool fwd)
        => info.TryGetValue(r, out var i) ? (fwd ? i.Run.SpeedForward : i.Run.SpeedBackward) : null;

    internal static IMapItem? Other(INode n, IMapItem self) => ReferenceEquals(n.ForwardItem, self) ? n.BackwardItem as IMapItem : n.ForwardItem as IMapItem;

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

    /// <summary>Straße samt Fahrtrichtung hinter bzw. (pred) vor einem Übergangs-Prefab: Prefabs mit genau zwei Knoten
    /// (Spurwechsel, Verbreiterung) sind durchlaufende Straße. null an Kreuzungen und offenen Enden.</summary>
    static (Road R, bool Fwd)? Through(Road r, bool fwd, bool pred)
    {
        var node = (fwd == pred) ? r.Node : r.ForwardNode;
        var o = Other(node, r);
        for (int k = 0; k < 4 && o is Prefab { Nodes.Count: 2 } p; k++)
        {
            node = ReferenceEquals(p.Nodes[0], node) ? p.Nodes[1] : p.Nodes[0];
            o = Other(node, p);
            if (o is Road q) return (q, pred ? ReferenceEquals(q.ForwardNode, node) : ReferenceEquals(q.Node, node));
        }
        return null;
    }

    /// <summary>Punkte entlang einer Fahrtrichtung (Position, Richtung, Item), Abstand ab Beginn.</summary>
    internal static List<(float S, Vector3 P, Vector2 D, Road R)> Samples(Road r, bool fwd, float s0)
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
        // Kreuzungen mehrere). Ortsanfang: die einzige mit einer Begrenzung bis 50 km/h dahinter, sonst die
        // Gegenrichtung der einzigen mit außerorts-Wert (0 oder ab 70), sonst die zum Ort (place-Knoten
        // gleichen Namens) weisende; Ortsende: die Gegenrichtung derselben Straße (sonst die nächste Fahrt in
        // Gegenrichtung). Ersetzt wird ein Tempolimit-Schild nur, wenn sein Abschnitt an der Tafel beginnt
        // (<see cref="SameSpot"/>) und dort 50 (Ortsanfang) bzw. 100/keine Begrenzung (Ortsende) gemappt ist –
        // sonst bleibt es. Die Punkte begrenzen das Gebiet „innerorts“ (UrbanAreas).
        // gesetzte Ortstafeln: Punkt auf der Straßenlinie, Fahrtrichtung, Ortsanfang?
        var citySigns = new List<(Vector2 C, Vector2 D, bool Start)>();
        var citySpots = new List<Vector2>();   // Standorte der Tafeln
        var seeds = new List<UrbanAreas.Seed>();
        var bounds = new Dictionary<Road, List<float>>();
        if (cityLimits is { Count: > 0 } && (spec.CityStart is not null || spec.CityEnd is not null || spec.UrbanVillage is not null))
        {
            var all = info.Keys.Where(r => HasTraffic(info, r, true) || HasTraffic(info, r, false))
                          .Select(r => (R: r, S: Samples(r, true, 0))).ToList();
            foreach (var cl in cityLimits)
            {
                var pt = new Vector2((float)cl.Position[0], (float)cl.Position[1]);
                float Dist((float S, Vector3 P, Vector2 D, Road R) x) => Vector2.Distance(new Vector2(x.P.X, x.P.Z), pt);
                // Liegt der Tafel-Knoten in OSM auf Straßen, kommen nur deren Stücke in Frage (sonst fängt eine
                // nahe Landstraße die Tafel einer Nebenstraße, die nicht in der Karte ist)
                var on = cl.Ways.Count == 0 ? all : all.Where(a => info[a.R].Run.OsmWays.Any(cl.Ways.Contains)).ToList();
                float bd = on.Count == 0 ? float.MaxValue : on.Min(a => a.S.Min(Dist));
                if (bd > spec.CitySnap) { res.CityFar++; continue; }
                // Fahrten, die am Punkt beginnen: (Item, Richtung, beginnt am Item-Anfang, Lage, Richtung, Bogenlänge; On: Straße,
                // an der die Tafel steht und „innerorts“ beginnt). Liegt der Punkt an oder in einem Übergangs-Prefab mit zwei
                // Knoten, beginnt die Fahrt dahinter: es zählt das Tempolimit der Straße dahinter, die Tafel steht davor.
                var leave = new List<(Road R, bool Fwd, bool AtStart, Vector3 P, Vector2 D, float At, (Road R, bool Fwd, float At) On)>();
                foreach (var (r, sm) in on)
                {
                    int k = Enumerable.Range(0, sm.Count).MinBy(q => Dist(sm[q]));
                    if (Dist(sm[k]) > bd + 1.5f) continue;
                    float len = sm[^1].S, at = sm[k].S;
                    if (!bounds.TryGetValue(r, out var bl)) bounds[r] = bl = [];
                    bl.Add(at);
                    foreach (bool f in new[] { true, false })
                    {
                        if (!HasTraffic(info, r, f)) continue;
                        float t = f ? at : len - at;
                        if (t > len - 1.5f)
                        {
                            // Fahrt endet hier oder läuft durch ein Übergangs-Prefab weiter
                            if (Through(r, f, pred: false) is { } nx && HasTraffic(info, nx.R, nx.Fwd))
                                leave.Add((nx.R, nx.Fwd, true, sm[k].P, f ? sm[k].D : -sm[k].D, nx.Fwd ? 0 : Samples(nx.R, true, 0)[^1].S, (r, f, at)));
                            continue;
                        }
                        leave.Add((r, f, t < 1.5f, sm[k].P, f ? sm[k].D : -sm[k].D, at, (r, f, at)));
                    }
                }
                static int Kind(int? v) => v is > 0 and <= 50 ? 1 : v is 0 or >= 70 ? -1 : 0;
                // Tafel im Kreuzungs-Prefab (nächste Straße endet dort): die Fahrten, die das Prefab verlassen
                if (leave.Count == 0)
                {
                    var pfs = new HashSet<Prefab>();
                    foreach (var (r, sm) in on)
                        if (Vector2.Distance(new Vector2(sm[0].P.X, sm[0].P.Z), pt) <= bd + 25 || Vector2.Distance(new Vector2(sm[^1].P.X, sm[^1].P.Z), pt) <= bd + 25)
                            foreach (var n in new[] { r.Node, r.ForwardNode })
                                if (Other(n, r) is Prefab pf && Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), pt) <= spec.CitySnap + 15) pfs.Add(pf);
                    foreach (var pf in pfs)
                        foreach (var n in pf.Nodes)
                            if (Other(n, pf) is Road a && info.ContainsKey(a))
                            {
                                bool f = ReferenceEquals(a.Node, n);
                                if (!HasTraffic(info, a, f)) continue;
                                var sm = Samples(a, f, 0);
                                if (sm.Count == 0) continue;
                                var full = Samples(a, true, 0);
                                leave.Add((a, f, true, sm[0].P, sm[0].D, f ? 0 : full[^1].S, (a, f, f ? 0 : full[^1].S)));
                                if (!bounds.TryGetValue(a, out var bl2)) bounds[a] = bl2 = [];
                                bl2.Add(f ? 0 : full[^1].S);
                            }
                    if (leave.Count > 0) res.CityInPrefab++;
                }
                var inner = leave.Where(x => Kind(Speed(info, x.R, x.Fwd)) == 1).ToList();
                var outer = leave.Where(x => Kind(Speed(info, x.R, x.Fwd)) == -1).ToList();
                (Road R, bool Fwd, bool AtStart, Vector3 P, Vector2 D, float At, (Road R, bool Fwd, float At) On)? st = null;
                if (inner.Count == 1) st = inner[0];
                else if (outer.Count == 1 && leave.Where(x => Vector2.Dot(x.D, outer[0].D) < -0.5f).ToList() is { Count: 1 } opp) st = opp[0];
                else if (Residential(cl, leave.Select(x => (x.P, x.D)).ToList()) is int ri and >= 0) { st = leave[ri]; res.CityByResidential++; }
                else if (ShorterExit(cl, leave.Select(x => (x.P, x.D)).ToList()) is int bi and >= 0) { st = leave[bi]; res.CityByBuiltUp++; }
                else if (cl.PlacePosition is { Length: 2 } pp && leave.Count > 0)
                {
                    // zum Ort hin: Fahrt, deren Richtung am meisten auf den place-Knoten zeigt
                    var toPlace = new Vector2((float)pp[0], (float)pp[1]) - pt;
                    if (toPlace.Length() > 30)
                    {
                        var best = leave.MaxBy(x => Vector2.Dot(x.D, Vector2.Normalize(toPlace)));
                        if (Vector2.Dot(best.D, Vector2.Normalize(toPlace)) > 0.3f) { st = best; res.CityByPlace++; }
                    }
                }
                if (st is not { } st0) { res.CityUnclear++; res.UnclearOsm.Add(cl.Osm); continue; }
                // Ortsname: Tafel-Knoten, sonst der nächste Ort auf der Ortsseite (bis 3 km)
                string? name = string.IsNullOrWhiteSpace(cl.Name) ? null : cl.Name;
                string? kind = cl.Place; int? pop = cl.Population;
                if (name is null)
                {
                    var np = cl.NearPlaces
                        .Select(n => (N: n, V: new Vector2((float)n.Position[0], (float)n.Position[1]) - pt))
                        .Where(t => t.V.Length() < 1f || Vector2.Dot(Vector2.Normalize(t.V), st0.D) > 0.2f)
                        .OrderBy(t => t.V.Length()).Select(t => t.N).FirstOrDefault();
                    if (np is not null) { name = np.Name; kind ??= np.Place; pop ??= np.Population; res.CityNamedNear++; }
                }
                if (name is null) res.CityNoName++;
                bool limit50 = Speed(info, st0.R, st0.Fwd) == 50;
                string rule = (pop >= spec.UrbanXlPopulation ? spec.UrbanXl : null)
                              ?? (kind is "city" or "town" ? spec.UrbanCity : null) ?? spec.UrbanVillage ?? "";
                if (rule.Length > 0) seeds.Add(new(st0.On.R, st0.On.Fwd, st0.On.At, rule, name, kind, pop));
                // Ortsende: Gegenrichtung derselben Straße, sonst die nächste Fahrt in Gegenrichtung (eine Tafel)
                var back = leave.Where(x => x.R == st0.R && x.Fwd != st0.Fwd).ToList();
                if (back.Count == 0)
                    back = leave.Where(x => x.R != st0.R && Vector2.Dot(x.D, st0.D) < -0.5f)
                                .OrderBy(x => Vector2.Distance(new Vector2(x.P.X, x.P.Z), pt)).Take(1).ToList();
                var ends = back;
                foreach (var (x, start) in ends.Select(e => (e, false)).Prepend((st0, true)))
                {
                    var model = start ? spec.CityStart : spec.CityEnd;
                    if (model is null) continue;
                    var stand = x.On.R;
                    var sm = Samples(stand, x.On.Fwd, 0);
                    int k0 = Enumerable.Range(0, sm.Count).MinBy(q => Dist(sm[q]));
                    var (el, er) = TerrainClearance.Edges(info[stand].Style);
                    var spots = Enumerable.Range(k0, sm.Count - k0).Where(k => sm[k].S <= sm[k0].S + 20);
                    // vor einem Übergangs-Prefab: notfalls weiter zurück
                    if (stand != x.R) spots = spots.Concat(Enumerable.Range(0, k0).Reverse().Where(k => sm[k].S >= sm[k0].S - 20));
                    foreach (int k in spots)
                    {
                        var (_, pos, dir, _) = sm[k];
                        var pr = new Vector2(pos.X, pos.Z) + new Vector2(-dir.Y, dir.X) * ((ItemForward(stand, pos, dir) ? er : el) + spec.Clearance);
                        if (!Free(pr)) continue;
                        citySpots.Add(pr);
                        AddCity(map, spec, model, start, name, start && limit50, new Vector3(pr.X, pos.Y, pr.Y), dir);
                        citySigns.Add((new Vector2(sm[k0].P.X, sm[k0].P.Z), dir, start));
                        if (start) res.CityStart++; else res.CityEnd++;
                        break;
                    }
                }
            }
        }
        var urban = seeds.Count > 0 ? UrbanAreas.Build(map, info, seeds, bounds, res.Urban) : [];
        // Innerorts gilt die Regelgeschwindigkeit des Spiels (50): 50er nur nach einer anderen Begrenzung
        bool UrbanAt(Road r, bool fwd, float at)
        {
            if (!urban.TryGetValue(r, out var iv)) return false;
            var sm = Samples(r, true, 0);
            float len = sm.Count > 0 ? sm[^1].S : 0, s0 = fwd ? Math.Min(at, len) : Math.Max(len - at, 0);
            return s0 >= iv.A - 1f && s0 <= iv.B + 1f;
        }
        // Ortstafel an derselben Stelle (Beginn des Abschnitts höchstens SameSpot m entfernt, gleiche Richtung):
        // ersetzt 50 (Ortsanfang) bzw. 100/keine Begrenzung (Ortsende) – gemappt direkt hinter der Tafel
        bool ReplacedByCity(Vector2 c, Vector2 d, int v)
        {
            foreach (var (cc, cd, start) in citySigns)
                if (Vector2.Distance(c, cc) <= SameSpot && Vector2.Dot(d, cd) > 0.7f && (start ? v == 50 : v is 0 or 100)) return true;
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
                    // Wechsel an einem Übergangs-Prefab: Schild gleich dahinter, sonst (Kreuzung) mit Abstand
                    bool change = Through(r, fwd, pred: true) is { } pv && Speed(info, pv.R, pv.Fwd) is int pvv && pvv != v;
                    at = change ? 0.5f : spec.AfterJunction;
                    if (change) res.Changes++; else res.Repeats++;
                }
                {
                    var first = Samples(r, fwd, 0);
                    if (first.Count > 0 && ReplacedByCity(new Vector2(first[0].P.X, first[0].P.Z), first[0].D, v.Value)) { res.Replaced++; continue; }
                }
                if (v == 50 && UrbanAt(r, fwd, at) && !(q is not null && Speed(info, q, qf) is > 0 and not 50)) { res.UrbanSkipped++; continue; }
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
                    if (!Free(pr) || citySpots.Any(q => Vector2.Distance(q, pr) < CityGap)) continue;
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

    /// <summary>Ortsanfang nach landuse=residential (Ortsausgang = vom Wohngebiet weg): mittlerer Abstand der
    /// Punkte 30/60/90/120 m voraus zum Wohngebiet (0 innen, höchstens 60 m gezählt) – OSM-Wohngebiete lassen die
    /// Straße oft aus, sie läuft dann am Rand entlang. Gewählt wird die Fahrt mit dem kleinsten Mittel (höchstens
    /// 20 m), wenn jede Fahrt in Gegenrichtung mindestens 10 m mehr hat und keine andere Fahrt so nah ist. −1 = unklar.</summary>
    static int Residential(CityLimitEntry cl, List<(Vector3 P, Vector2 D)> trips)
    {
        if (cl.Residential.Count == 0 || trips.Count == 0) return -1;
        const float Cap = 60f, Max = 20f, Gap = 10f;
        float Dist(Vector2 q)
        {
            float best = Cap;
            foreach (var ring in cl.Residential)
            {
                bool c = false;
                for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                {
                    var a = new Vector2((float)ring[j][0], (float)ring[j][1]); var b = new Vector2((float)ring[i][0], (float)ring[i][1]);
                    if ((b.Y > q.Y) != (a.Y > q.Y) && q.X < (a.X - b.X) * (q.Y - b.Y) / (a.Y - b.Y) + b.X) c = !c;
                    var ab = b - a; float l2 = ab.LengthSquared();
                    float t = l2 > 1e-9f ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
                    best = MathF.Min(best, Vector2.Distance(q, a + ab * t));
                }
                if (c) return 0;
            }
            return best;
        }
        var mean = trips.Select(t => new[] { 30f, 60f, 90f, 120f }.Average(d => Dist(new Vector2(t.P.X, t.P.Z) + t.D * d))).ToList();
        int k = Enumerable.Range(0, trips.Count).MinBy(i => mean[i]);
        if (mean[k] > Max) return -1;
        // andere Fahrten in dieselbe Richtung (Kreuzung) dürfen nicht ebenso nah sein
        if (Enumerable.Range(0, trips.Count).Any(i => i != k && mean[i] < mean[k] + Gap && Vector2.Dot(trips[i].D, trips[k].D) <= -0.5f)) return -1;
        if (Enumerable.Range(0, trips.Count).Any(i => i != k && mean[i] <= mean[k] + 1e-3f)) return -1;
        return k;
    }

    /// <summary>Steht die Tafel in einer bebauten Fläche (landuse=residential/commercial/retail/industrial): Wo es kürzer
    /// bis zu ihrem Rand ist, ist der Ortsausgang. Gerade voraus in 5-m-Schritten bis 1000 m; Ortsanfang ist die Fahrt
    /// mit dem längsten Weg, wenn die Gegenrichtung mindestens 30 m kürzer ist. −1 = unklar.</summary>
    static int ShorterExit(CityLimitEntry cl, List<(Vector3 P, Vector2 D)> trips)
    {
        if (cl.BuiltUp.Count == 0 || trips.Count < 2) return -1;
        bool In(Vector2 q) => cl.BuiltUp.Any(ring =>
        {
            bool c = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double xi = ring[i][0], zi = ring[i][1], xj = ring[j][0], zj = ring[j][1];
                if ((zi > q.Y) != (zj > q.Y) && q.X < (xj - xi) * (q.Y - zi) / (zj - zi) + xi) c = !c;
            }
            return c;
        });
        float Exit((Vector3 P, Vector2 D) t)
        {
            var p = new Vector2(t.P.X, t.P.Z);
            for (float d = 5; d <= 1000; d += 5) if (!In(p + t.D * d)) return d;
            return 1000;
        }
        var dist = trips.Select(Exit).ToList();
        int k = Enumerable.Range(0, trips.Count).MaxBy(i => dist[i]);
        var opp = Enumerable.Range(0, trips.Count).Where(i => Vector2.Dot(trips[i].D, trips[k].D) < -0.5f).ToList();
        if (opp.Count == 0 || opp.Any(i => dist[i] > dist[k] - 30)) return -1;
        if (Enumerable.Range(0, trips.Count).Any(i => i != k && !opp.Contains(i) && dist[i] > dist[k] - 30)) return -1;
        return k;
    }

    /// <summary>Fährt man in Richtung <paramref name="dir"/> mit der Linienrichtung des Items?</summary>
    static bool ItemForward(Road item, Vector3 pos, Vector2 dir)
    {
        var d = item.ForwardNode.Position - item.Node.Position;
        return Vector2.Dot(new Vector2(d.X, d.Z), dir) >= 0;
    }

    // Textfelder der Tafel sign_board.148 („de city small“, /def/sign/board/de_city_small.sii) und Attribut-Indizes
    // der Textobjekte (0 Text, 1 Schrift, 2 Größe, 4 Deckkraft) – so von der SCS-Karte belegt (Ortstafel Kassel)
    const uint TextTop = 211812352, TextName = 1351614464, TextBottom = 727449600, TextTwoLine = 1177550848, TextExit = 2099118079;
    const string FontNormal = "/font/sign/de_n.font", FontNarrow = "/font/sign/de_s.font";

    /// <summary>Schriftgröße und Schrift für den Ortsnamen auf der 0,8 m breiten Tafel (geschätzt: Zeichenbreite
    /// ≈ 0,45 × Größe in de_n; lange Namen schmal in de_s). SCS: „Kassel“ mit 0,2 bzw. 0,22.</summary>
    internal static (float Size, string Font) NameFont(string name)
    {
        int n = Math.Max(name.Length, 1);
        return n <= 10 ? (MathF.Min(0.22f, 1.3f / n), FontNormal) : (MathF.Max(0.09f, MathF.Min(0.2f, 1.7f / n)), FontNarrow);
    }

    static SignOverride Text(uint id, string? text = null, string? font = null, float? size = null, float? opacity = null)
    {
        var o = new SignOverride { Id = id, AreaName = "ml1" };
        if (text is not null) o.Attributes.Add(new SignOverrideAttribute<string> { Index = 0, Value = text });
        if (font is not null) o.Attributes.Add(new SignOverrideAttribute<string> { Index = 1, Value = font });
        if (size is not null) o.Attributes.Add(new SignOverrideAttribute<float> { Index = 2, Value = size.Value });
        if (opacity is not null) o.Attributes.Add(new SignOverrideAttribute<float> { Index = 4, Value = opacity.Value });
        return o;
    }

    /// <summary>Ortstafel mit Vorlage und Ortsnamen; Ortsanfang mit 50 dahinter trägt traffic_rule.limit_50 (wie SCS).</summary>
    static void AddCity(Map map, SpeedLimitSpec spec, string model, bool start, string? name, bool limit50, Vector3 pos, Vector2 dir)
    {
        var template = start ? spec.CityStartTemplate : spec.CityEndTemplate;
        var sign = Sign.Add(map, pos, model, template ?? "");
        sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
        sign.ItemFile = ItemFile.Base;
        sign.ViewDistance = spec.ViewDistance;
        if (template is null) return;
        sign.BoardOverrides = [];
        var (size, font) = NameFont(name ?? "");
        if (start)
        {
            sign.SignOverrides = [Text(TextTop, ""), Text(TextName, name ?? "", font, size), Text(TextBottom, ""), Text(TextTwoLine, "")];
            if (limit50)
                sign.SignOverrides.Add(new SignOverride { Id = uint.MaxValue, AreaName = "",
                    Attributes = [new SignOverrideAttribute<string> { Index = 0, Value = "traffic_rule.limit_50" }] });
        }
        else
            sign.SignOverrides = [Text(TextTop, opacity: 0), Text(TextName, opacity: 0), Text(TextBottom, "", opacity: 0),
                                  Text(TextExit, name ?? "", font, size, 1)];
    }

    static void Add(Map map, SpeedLimitSpec spec, string model, Vector3 pos, Vector2 dir)
    {
        var sign = Sign.Add(map, pos, model);
        sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
        sign.ItemFile = ItemFile.Base;   // mit Verkehrsregel (TruckLib-Doku)
        sign.ViewDistance = spec.ViewDistance;
    }
}
