using System.Numerics;
using System.Text.Json;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Sperrbaken (Buildings „dead end“, scheme18) quer über befahrbare Straßenenden, die im Spiel ins
/// Nichts führen: in OSM geht die Straße auf befahrbaren Wegen weiter, die nicht in dieser Karte
/// sind (Stufengrenze), oder sie ist am Kartenrand abgeschnitten (Issue #2). Enden, die an einer
/// anderen Straße oder einem Prefab hängen, bleiben frei. Jede gesetzte Sperre steht mit uid und
/// OSM-Knoten in der Begleitdatei, damit eine spätere Stufe sie beim Weiterbauen entfernen kann.
/// Aus: OSM2ETS_NO_DEAD_ENDS=1.
/// </summary>
internal static class DeadEnds
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_DEAD_ENDS") != "1";
    public const string Scheme = "scheme18";   // „dead end“, im Editor 7,09 m lang
    public const float Inset = 0.5f;           // so weit vor dem Straßenende (m)
    public const float Extra = 0.5f;
    /// <summary>Sperre an einer Autobahn: so weit außerhalb ihres Modellrands (m).</summary>
    public const float EdgeGap = 0.5f;

    /// <summary>Führt eine Straße (auch Geheimweg oder Sichtstück) in beide Richtungen zu einer Autobahn, also irgendwo hindurch? Nur hinter
    /// solchen Armen steht keine Sperre. Gesetzt von <see cref="Apply"/>.</summary>
    public static Func<RoadEntry, bool>? Passes;

    public sealed record Placed(ulong Uid, string Road, string End, long? OsmNode, List<long> OsmWays, float X, float Y, float Z, string Scheme = DeadEnds.Scheme);

    /// <summary>Liegt die Barke (Mitte <paramref name="at"/>, quer <paramref name="n"/>, halbe Länge) auf einer fremden
    /// Fahrbahn (Abstand zur Achse kleiner als deren halbe Breite + <see cref="ClearOfRoad"/>)?</summary>
    public const float ClearOfRoad = 1f;   // Bankett
    /// <summary>Höchstens so weit (m) rückt eine Sperre hinter die Kreuzung – läuft der Abzweig neben einer anderen
    /// Straße her, käme sie sonst nie frei (v344: Sperre weit hinten an der Stokes-Zufahrt).</summary>
    public const float MaxPush = 3f;
    static bool OnOtherRoad(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, RoadEntry? own,
                            Vector2 at, Vector2 n, float half)
    {
        var pts = new[] { at, at + n * half, at - n * half };
        foreach (var r in roads)
        {
            if (ReferenceEquals(r, own) || MapWriter.IsRail(r) || !styles.TryGetValue(r, out var st)) continue;
            for (int i = 1; i < r.Points.Count; i++)
            {
                var s0 = new Vector2((float)r.Points[i - 1][0], (float)r.Points[i - 1][2]);
                var s1 = new Vector2((float)r.Points[i][0], (float)r.Points[i][2]);
                float hw = st[Math.Min(i - 1, st.Length - 1)].Width / 2 + ClearOfRoad;
                var ab = s1 - s0; float l2 = ab.LengthSquared();
                foreach (var q in pts)
                {
                    float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - s0, ab) / l2, 0f, 1f) : 0f;
                    if (Vector2.Distance(q, s0 + ab * t) < hw) return true;
                }
            }
        }
        return false;
    }

    /// <summary>Punkt, Richtung (vom Ende weg) und Höhe in Bogenlänge <paramref name="arc"/> ab dem Ende.</summary>
    static (Vector2 P, Vector2 D, float Y) AtArc(RoadEntry r, bool atStart, float arc)
    {
        var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        float acc = 0;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var a = new Vector2((float)pts[i][0], (float)pts[i][2]); var b = new Vector2((float)pts[i + 1][0], (float)pts[i + 1][2]);
            float len = Vector2.Distance(a, b);
            if (len < 1e-4f) continue;
            if (acc + len >= arc || i + 2 == pts.Count)
            {
                float t = Math.Clamp((arc - acc) / len, 0, 1);
                return (Vector2.Lerp(a, b, t), (b - a) / len, (float)(pts[i][1] + (pts[i + 1][1] - pts[i][1]) * t));
            }
            acc += len;
        }
        var p0 = pts[0]; return (new Vector2((float)p0[0], (float)p0[2]), Vector2.UnitX, (float)p0[1]);
    }

    public static List<Placed> Apply(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                                     Dictionary<RoadEntry, Road> first, Dictionary<RoadEntry, Road> last)
    {
        var placed = new List<Placed>();
        var done = new HashSet<INode>();
        Networks = 0; Passes = null; AtEdge.Clear();
        var entryOf = new Dictionary<IMapItem, (RoadEntry E, bool AtStart)>();
        foreach (var r in roads)
        {
            if (first.TryGetValue(r, out var f1)) entryOf[f1] = (r, true);
            if (last.TryGetValue(r, out var l1)) entryOf.TryAdd(l1, (r, false));
        }
        var atPrefab = new List<(Prefab P, MapItem Item)>();
        if (!Enabled) return placed;
        // nur Kreuzungen, die der Spieler von der Autobahn aus erreicht: Netz ab allen Autobahn- und
        // Rampenstücken über Knoten und Prefabs durchlaufen (Straßen ohne Anschluss an die Autobahn
        // sind in L1 nur Sichtstücke)
        var reach = new HashSet<IMapItem>();
        var stack = new Stack<IMapItem>();
        foreach (var r in roads)
            if (r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") && first.TryGetValue(r, out var f0))
                stack.Push(f0);
        // Kommt man vom genannten Ende einer Straße (ohne sie selbst) über Straßen und Prefabs zu einer Autobahn?
        var byNodeE = new Dictionary<long, List<RoadEntry>>();
        foreach (var r0 in roads)
            foreach (var e0 in new[] { r0.Start, r0.End })
                if (e0?.OsmNode is long on0) (byNodeE.TryGetValue(on0, out var l0) ? l0 : byNodeE[on0] = []).Add(r0);
        bool BehindEscapes(RoadEntry r, bool atStart, bool walk = true)
        {
            var seen = new HashSet<RoadEntry> { r }; var seenP = new HashSet<Prefab>();
            var st = new Stack<(RoadEntry? E, Prefab? P, long? Node)>();
            void Push(RoadEntry e, bool s0)
            {
                var pf = s0 ? (first.TryGetValue(e, out var f) ? f.Node.BackwardItem as Prefab : null)
                            : (last.TryGetValue(e, out var l) ? l.ForwardNode.ForwardItem as Prefab : null);
                st.Push((null, pf, pf is null ? (s0 ? e.Start : e.End)?.OsmNode : null));
            }
            Push(r, atStart);
            int n = 0;
            while (st.Count > 0 && n++ < 3000)
            {
                var (_, pf, node) = st.Pop();
                var next = new List<RoadEntry>();
                if (pf is not null)
                {
                    if (!seenP.Add(pf)) continue;
                    foreach (var nd in pf.Nodes)
                        foreach (var it in new[] { nd.ForwardItem, nd.BackwardItem })
                            if (it is Road rd && entryOf.TryGetValue(rd, out var eo)) next.Add(eo.E);
                            else if (it is Prefab p2 && !ReferenceEquals(p2, pf)) st.Push((null, p2, null));
                }
                else if (node is long id && byNodeE.TryGetValue(id, out var l2)) next.AddRange(l2);
                foreach (var e in next)
                {
                    if (!seen.Add(e) || !walk && e.Runs.All(Headroom.Foot)) continue;
                    if (e.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")) return true;
                    Push(e, true); Push(e, false);
                }
            }
            return false;
        }
        Passes = r => first.ContainsKey(r) && last.ContainsKey(r) && !r.Runs.Any(Headroom.Foot)
            && (BehindEscapes(r, true, false) || StubAtMajor(roads, r.Points[0])) && (BehindEscapes(r, false, false) || StubAtMajor(roads, r.Points[^1]));
        if (SecretStubs)
            foreach (var r in roads)
                if (r.Runs.Any(x => x.Access is not null) && first.TryGetValue(r, out var fs) && last.TryGetValue(r, out var ls)
                    && (fs.Node.BackwardItem is null && StubAtMajor(roads, r.Points[0]) && BehindEscapes(r, false)
                        || ls.ForwardNode.ForwardItem is null && StubAtMajor(roads, r.Points[^1]) && BehindEscapes(r, true)))
                    stack.Push(fs);
        while (stack.Count > 0)
        {
            var it = stack.Pop();
            if (!reach.Add(it)) continue;
            IEnumerable<INode> nodes = it switch { Road rd => [rd.Node, rd.ForwardNode], Prefab pf => pf.Nodes, _ => [] };
            foreach (var nd in nodes)
                foreach (var o in new[] { nd.ForwardItem, nd.BackwardItem })
                    if (o is IMapItem oi && !reach.Contains(oi)) stack.Push(oi);
        }
        // Gesperrte Zufahrten (access=no|private) direkt an Autobahn/Rampe: Sperre am Anschluss,
        // damit der Stummel sichtbar, aber nicht befahrbar ist
        var major = new HashSet<IMapItem>();
        foreach (var r in roads)
            if (r.Runs.Any(x => x.Highway is "motorway" or "motorway_link") && first.TryGetValue(r, out var m0) && last.TryGetValue(r, out var m1))
            { major.Add(m0); major.Add(m1); }
        var majorSegs = new List<(Vector2, Vector2)>();
        var majorHw = new List<float>();
        foreach (var r in roads)
            if (r.Runs.Any(x => x.Highway is "motorway" or "motorway_link"))
                for (int i = 1; i < r.Points.Count; i++)
                {
                    majorSegs.Add((new((float)r.Points[i - 1][0], (float)r.Points[i - 1][2]), new((float)r.Points[i][0], (float)r.Points[i][2])));
                    var st = styles.TryGetValue(r, out var sa) ? sa[Math.Min(i - 1, sa.Length - 1)] : null;
                    majorHw.Add(st is null ? 0 : st.Width / 2 + MathF.Abs(st.ModelCenter));
                }
        // Abstand vom Punkt bis zum Modellrand der nächsten Autobahn/Rampe (negativ = darin) und deren Richtung
        (float, Vector2) EdgeInfo(Vector2 p)
        {
            float best = float.MaxValue; Vector2 tg = Vector2.Zero;
            for (int k = 0; k < majorSegs.Count; k++)
            {
                var (a, b) = majorSegs[k];
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
                float e = Vector2.Distance(p, a + ab * t) - majorHw[k];
                if (e < best) { best = e; tg = l2 > 0 ? ab / MathF.Sqrt(l2) : Vector2.Zero; }
            }
            return (best, tg);
        }
        bool NearMajor(Vector2 p, float tol)
        {
            foreach (var (a, b) in majorSegs)
            {
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
                if (Vector2.Distance(p, a + ab * t) <= tol) return true;
            }
            return false;
        }
        foreach (var r in roads)
        {
            if (!first.TryGetValue(r, out var fi) || !last.TryGetValue(r, out var la)) continue;
            if (Overlaps.Through.Contains(r)) continue;   // Verbindung zwischen zwei Fahrbahnen: keine Sperren
            foreach (var atStart in new[] { true, false })
            {
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                if (run.Access is null) continue;
                // Geheimweg, der am anderen Ende ins Netz führt: keine Sperre (führt ein gesperrter Stummel nur ins
                // Nichts, bleibt die Sperre an der Autobahn)
                if (SecretStubs && (BehindEscapes(r, !atStart) || BehindEscapes(r, atStart))) continue;
                var road = atStart ? fi : la;
                var node = atStart ? fi.Node : la.ForwardNode;
                var other = (IMapItem?)(atStart ? node.BackwardItem : node.ForwardItem);
                bool atMajor = other is not null && (major.Contains(other)
                    || other is Prefab pm && pm.Nodes.Any(n => (n.ForwardItem is IMapItem a && major.Contains(a)) || (n.BackwardItem is IMapItem b && major.Contains(b))));
                // Abzweig ohne Prefab, am Fahrbahnrand gekürzt: OSM-Endpunkt liegt auf der Autobahn
                // (Achse der Autobahn höchstens halbe Breite + Rand entfernt)
                if (!atMajor && other is null && NearMajor(new(node.Position.X, node.Position.Z), 25f)) atMajor = true;
                if (!atMajor || !done.Add(node)) continue;
                var p = node.Position;
                var q = atStart ? fi.ForwardNode.Position : la.Node.Position;
                var d = Vector2.Normalize(new Vector2(q.X - p.X, q.Z - p.Z));
                if (float.IsNaN(d.X)) continue;
                // an der Autobahn: Sperre am Rand der Autobahn, parallel zu ihr (die Zufahrt läuft
                // schräg auf den Randstreifen, ihr Ende ragt hinein)
                var at = new Vector2(p.X, p.Z);
                var nn = new Vector2(-d.Y, d.X);
                float half = styles[r][atStart ? 0 : ^1].Width / 2 + Extra;
                if (other is null)
                {
                    var (ed, tg) = EdgeInfo(at);
                    if (ed < EdgeGap) at += d * (EdgeGap - ed);
                    // längs zur Autobahn nur bei steil auftreffender Zufahrt; endet sie in einer
                    // Übergangsspur parallel zur Autobahn, steht die Sperre quer zu dieser
                    if (tg != Vector2.Zero && MathF.Abs(Vector2.Dot(d, tg)) < 0.7f)
                    {
                        float sin = MathF.Max(0.5f, MathF.Abs(d.X * tg.Y - d.Y * tg.X));
                        nn = tg; half /= sin;
                    }
                }
                var a2 = at + nn * half; var b2 = at - nn * half;
                var item = Buildings.Add(map, new Vector3(a2.X, p.Y, a2.Y), new Vector3(b2.X, p.Y, b2.Y), Scheme);
                item.Stretch = 1f;
                placed.Add(new Placed(item.Uid, r.Id, atStart ? "start" : "end", (atStart ? r.Start : r.End)?.OsmNode, run.OsmWays, p.X, p.Y, p.Z));
            }
        }
        foreach (var r in roads)
        {
            if (!first.TryGetValue(r, out var fi) || !last.TryGetValue(r, out var la)) continue;
            if (MapWriter.IsRail(r)) continue;   // Gleise: eigenes Netz, keine Sperrbaken
            foreach (var atStart in new[] { true, false })
            {
                var e = atStart ? r.Start : r.End;
                if (e is not { Open: true }) continue;
                // Knoten einer Kreuzung ohne Prefab (weitere Straßen enden hier, die Fahrbahnen überlappen): kein Ende
                // ins Nichts, auch wenn TruckLib nur zwei der Straßen verknüpfen konnte (v343: Sperre zwischen
                // Kreuzung und Stokes-Zufahrt)
                if (e.OsmNode is long eon && byNodeE.TryGetValue(eon, out var sharing) && sharing.Any(o => !ReferenceEquals(o, r))) continue;
                var node = atStart ? fi.Node : la.ForwardNode;
                // hängt am Knoten noch etwas anderes (Straße, Prefab), ist das Ende nicht offen
                var other = atStart ? node.BackwardItem : node.ForwardItem;
                if (other is not null) continue;
                var st = styles[r][atStart ? 0 : ^1];
                if (st.AiVehicles == false) continue;               // Wege ohne Verkehr: keine Sperre
                // Die Sperre gehört an die Kreuzung, an der die Sackgasse abzweigt (Issue #2): vom
                // offenen Ende die Straßenkette zurückgehen bis zum Prefab. Endet die Kette auch auf
                // der anderen Seite frei, ist das Stück nicht erreichbar – keine Sperre.
                IMapItem cur = atStart ? fi : la;
                var from = node;
                INode? junction = null; INode? inner = null; Prefab? junctionPrefab = null;
                for (int step = 0; step < 500; step++)
                {
                    if (cur is not Road rd) break;
                    var far = ReferenceEquals(rd.Node, from) ? rd.ForwardNode : rd.Node;
                    var next = (IMapItem?)(ReferenceEquals(far.BackwardItem, rd) ? far.ForwardItem : far.BackwardItem);
                    if (next is Prefab pfj) { if (reach.Contains(pfj)) { junction = far; inner = from; junctionPrefab = pfj; } break; }
                    if (next is null) break;
                    // dahinter die Straße eines Lkw-Parkplatzes (Ziel): Sperre schon hier, nicht erst vor dem Parkplatz
                    if (entryOf.TryGetValue(next, out var en) && ParkingTriggers.Roads.Contains(en.E)
                        && !(entryOf.TryGetValue(rd, out var ec) && ParkingTriggers.Roads.Contains(ec.E)))
                    { junction = far; inner = from; break; }
                    from = far; cur = (IMapItem)next;
                }
                if (junction is null || inner is null) continue;
                if (!done.Add(junction)) continue;
                var p = junction.Position;
                var q = (cur as Road)!.Node == junction ? (cur as Road)!.ForwardNode.Position : (cur as Road)!.Node.Position;
                var d = Vector2.Normalize(new Vector2(q.X - p.X, q.Z - p.Z));   // von der Kreuzung in die Sackgasse
                if (float.IsNaN(d.X)) continue;
                var n = new Vector2(-d.Y, d.X);
                // Breite und Modellmitte der Straße an der Kreuzung (nicht am fernen offenen Ende:
                // 2+1-Arm vor einer schmalen Sackgasse, Sperre war zu kurz und mittig)
                var cr = (Road)cur;
                var sj = entryOf.TryGetValue(cr, out var ej) ? styles[ej.E][ej.AtStart ? 0 : ^1] : st;
                float half = sj.Width / 2 + Extra;
                var at = new Vector2(p.X, p.Z) + d * Inset + n * (ReferenceEquals(cr.Node, junction) ? sj.ModelCenter : -sj.ModelCenter);
                // Straße an der Kreuzung läuft am Lkw-Parkplatz entlang: Sperre erst, wo sie ihn verlässt
                if (entryOf.TryGetValue(cr, out var ejp))
                {
                    bool s0p = ReferenceEquals(cr.Node, junction);
                    if (Environment.GetEnvironmentVariable("OSM2ETS_DEADDBG") is { } dd3 && dd3 == ejp.E.Id)
                        Console.Error.WriteLine($"DEADLEAVE {ejp.E.Id} s0p {s0p} atStart {ejp.AtStart} leave {ParkingTriggers.LeaveArc(ejp.E, s0p, 6f)} / {ParkingTriggers.LeaveArc(ejp.E, !s0p, 6f)} polys {ParkingTriggers.Polys.Count}");
                    if (ParkingTriggers.LeaveArc(ejp.E, s0p, 6f) is float lv && lv > Inset)
                    {
                        var (lp, ld, ly) = AtArc(ejp.E, s0p, lv + 2f);
                        d = ld; n = new Vector2(-d.Y, d.X); at = lp; p = new Vector3(lp.X, ly, lp.Y);
                    }
                }
                // Sperre nicht auf einer anderen Fahrbahn (kreuzende Straße ohne Prefab an der Kreuzung): entlang
                // der Sackgasse weiterschieben, bis die Barke frei von fremden Fahrbahnen steht (höchstens MaxPush)
                var own = entryOf.TryGetValue(cr, out var eown) ? eown.E : null;
                for (int k = 0; k < (int)MaxPush && OnOtherRoad(roads, styles, own, at, n, half); k++)
                {
                    at += d;
                    p = new Vector3(at.X, p.Y, at.Y);
                }
                var a = at + n * half; var b = at - n * half;
                var item = Buildings.Add(map, new Vector3(a.X, p.Y, a.Y), new Vector3(b.X, p.Y, b.Y), Scheme);
                item.Stretch = 1f;
                placed.Add(new Placed(item.Uid, r.Id, atStart ? "start" : "end", e.OsmNode, (atStart ? r.Runs[0] : r.Runs[^1]).OsmWays, p.X, p.Y, p.Z));
                if (junctionPrefab is not null) atPrefab.Add((junctionPrefab, item));
            }
        }
        // Sackgassen-Netze: Arm einer erreichbaren Kreuzung, hinter dem die Straßen (auch Sichtstücke
        // ohne Verkehr, z. B. Zufahrt zu einem Schnellrestaurant) – über weitere Kreuzungen hinweg –
        // keine Autobahn erreichen. Liegt eine Kreuzung ganz in einem solchen Netz (alle anderen Arme
        // enden im Nichts), gehört die Sperre vor sie an den Arm davor; ihre eigenen Sperren entfallen.
        if (UseNetworks)
        {
            var byNode = new Dictionary<long, List<RoadEntry>>();
            foreach (var r in roads)
                foreach (var e in new[] { r.Start, r.End })
                    if (e?.OsmNode is long on) (byNode.TryGetValue(on, out var l) ? l : byNode[on] = []).Add(r);
            Prefab? PrefabAt(RoadEntry r, bool atStart)
            {
                if (atStart) return first.TryGetValue(r, out var f) ? f.Node.BackwardItem as Prefab : null;
                return last.TryGetValue(r, out var l) ? l.ForwardNode.ForwardItem as Prefab : null;
            }
            IEnumerable<(INode Node, RoadEntry E, bool AtStart, long? Near)> Arms(Prefab q)
            {
                foreach (var nd in q.Nodes)
                {
                    var arm = (IMapItem?)(ReferenceEquals(nd.ForwardItem, q) ? nd.BackwardItem : nd.ForwardItem);
                    if (arm is Road && entryOf.TryGetValue(arm, out var ea))
                    {
                        // Straße aus einem Stück: an welchem Ende hängt das Prefab? (v348: Depot-Einmündung am Ende
                        // eines geteilten Stücks galt als dessen Anfang – Netzprüfung lief in die falsche Richtung)
                        bool atS = ea.AtStart;
                        if (first.TryGetValue(ea.E, out var fa) && last.TryGetValue(ea.E, out var la) && ReferenceEquals(fa, la))
                        {
                            var p0 = ea.E.Points[0]; var p1 = ea.E.Points[^1];
                            float d0 = (nd.Position.X - (float)p0[0]) * (nd.Position.X - (float)p0[0]) + (nd.Position.Z - (float)p0[2]) * (nd.Position.Z - (float)p0[2]);
                            float d1 = (nd.Position.X - (float)p1[0]) * (nd.Position.X - (float)p1[0]) + (nd.Position.Z - (float)p1[2]) * (nd.Position.Z - (float)p1[2]);
                            atS = d0 <= d1;
                        }
                        yield return (nd, ea.E, atS, atS ? ea.E.Start?.OsmNode : ea.E.End?.OsmNode);
                    }
                }
            }
            // Prefab direkt an Prefab (ohne Straße dazwischen)
            IEnumerable<Prefab> Snapped(Prefab q) => q.Nodes
                .Select(nd => (IMapItem?)(ReferenceEquals(nd.ForwardItem, q) ? nd.BackwardItem : nd.ForwardItem))
                .OfType<Prefab>().Where(x => !ReferenceEquals(x, q));
            var dead = new List<(Prefab P, INode Node, RoadEntry? E, bool AtStart, long? Near, HashSet<Prefab> Inner)>();
            var deadVis = new HashSet<RoadEntry>();
            // Netz hinter einem Arm von pf (Straße e0 oder direkt angesetztes Prefab q0) erreicht eine
            // Autobahn bzw. ein Ziel? Dazu die Prefabs im Netz.
            // Straße, an deren Stücken (zwischen erstem und letztem Item) ein Prefab mit Firma/Garage hängt –
            // auch über die T-Einmündung, die der Writer für die Zufahrt in die Straße setzt
            var depotRoad = new Dictionary<RoadEntry, bool>();
            bool IsDepot(IMapItem? it) => it is Prefab dp && dp.SlaveItems.Any(si => si is Company or Garage);
            bool NearDepot(INode nd) => new[] { nd.ForwardItem as IMapItem, nd.BackwardItem as IMapItem }
                .Any(it => IsDepot(it) || it is Prefab tp && tp.Nodes.Any(n2 => IsDepot(n2.ForwardItem as IMapItem) || IsDepot(n2.BackwardItem as IMapItem)));
            bool HasDepot(RoadEntry r)
            {
                if (depotRoad.TryGetValue(r, out var hd)) return hd;
                bool found = false;
                if (first.TryGetValue(r, out var f) && last.TryGetValue(r, out var l))
                {
                    // Straßenstücke vom ersten bis zum letzten Item ablaufen (Prefabs dazwischen: über den Knoten,
                    // an dem die Straße weitergeht); an jedem Knoten nach einem Depot sehen
                    IMapItem? cur = f; INode from = f.Node;
                    found = NearDepot(f.Node);
                    for (int i = 0; i < 2000 && cur is Road rd && !found; i++)
                    {
                        var far = ReferenceEquals(rd.Node, from) ? rd.ForwardNode : rd.Node;
                        if (NearDepot(far)) { found = true; break; }
                        if (ReferenceEquals(rd, l)) break;
                        var next = (IMapItem?)(ReferenceEquals(far.ForwardItem, rd) ? far.BackwardItem : far.ForwardItem);
                        if (next is Prefab tp)
                        {
                            var exit = tp.Nodes.FirstOrDefault(nd => !ReferenceEquals(nd, far) && (nd.ForwardItem is Road || nd.BackwardItem is Road));
                            if (exit is null) break;
                            next = (IMapItem?)(ReferenceEquals(exit.ForwardItem, tp) ? exit.BackwardItem : exit.ForwardItem);
                            far = exit;
                        }
                        from = far; cur = next;
                    }
                }
                return depotRoad[r] = found;
            }
            // Depot an der Straße erst hinter dem Arm-Knoten (vom Prefab weg)? Das Prefab selbst (z. B. die
            // Einmündung zur Firma) zählt nicht – der Rest der Straße dahinter kann trotzdem ins Nichts führen
            bool DepotBeyond(RoadEntry r, INode arm)
            {
                if (!first.TryGetValue(r, out var f) || !last.TryGetValue(r, out var l)) return false;
                var cur = (IMapItem?)(arm.ForwardItem is Road ? arm.ForwardItem : arm.BackwardItem);
                INode from = arm;
                for (int i = 0; i < 2000 && cur is Road rd; i++)
                {
                    var far = ReferenceEquals(rd.Node, from) ? rd.ForwardNode : rd.Node;
                    if (NearDepot(far)) return true;
                    if (i > 0 && (ReferenceEquals(rd, l) || ReferenceEquals(rd, f))) break;
                    if (i == 0 && (ReferenceEquals(rd, l) && ReferenceEquals(far, l.ForwardNode) || ReferenceEquals(rd, f) && ReferenceEquals(far, f.Node))) break;
                    var next = (IMapItem?)(ReferenceEquals(far.ForwardItem, rd) ? far.BackwardItem : far.ForwardItem);
                    if (next is Prefab tp)
                    {
                        var exit = tp.Nodes.FirstOrDefault(nd => !ReferenceEquals(nd, far) && (nd.ForwardItem is Road || nd.BackwardItem is Road));
                        if (exit is null) break;
                        next = (IMapItem?)(ReferenceEquals(exit.ForwardItem, tp) ? exit.BackwardItem : exit.ForwardItem);
                        far = exit;
                    }
                    from = far; cur = next;
                }
                return false;
            }
            (bool Escape, HashSet<Prefab> Inner) Explore(Prefab? pf, RoadEntry? e0, long? near, Prefab? q0, HashSet<RoadEntry>? visOut = null, INode? armNode = null)
            {
                bool escape = false; int seen = 0;
                // gesperrte Autobahn samt Rastplätzen (MapEnds): kein Ausweg, außer die Kreuzung liegt selbst dort
                bool closed = (pf is null || !MapEnds.GonePrefabs.Contains(pf)) && (e0 is null || !MapEnds.GoneRoads.Contains(e0));
                var inner = new HashSet<Prefab>();
                var vis = new HashSet<RoadEntry>(); var st2 = new Stack<RoadEntry>();
                var pst = new Stack<Prefab>();
                if (e0 is not null) st2.Push(e0);
                if (q0 is not null) pst.Push(q0);
                while ((st2.Count > 0 || pst.Count > 0) && !escape)
                {
                    if (pst.Count > 0)
                    {
                        var q = pst.Pop();
                        if (ReferenceEquals(q, pf) || closed && MapEnds.GonePrefabs.Contains(q) || !inner.Add(q)) continue;
                        if (Destinations.Contains(q.Model.ToString())) { escape = true; break; }   // Tankstelle: Ziel
                        // Firmen-Depot oder Garage: Ziel – keine Sperre vor der Zufahrt (v343: Sperre vor Stokes Unterbrücklein)
                        if (q.SlaveItems.Any(si => si is Company or Garage)) { escape = true; break; }
                        if (q.Nodes.Any(nd => ParkingTriggers.Near(new Vector2(nd.Position.X, nd.Position.Z), (float)ParkingTriggers.MaxRoadDist))) { escape = true; break; }   // Kreuzung am Lkw-Parkplatz
                        foreach (var (_, oe, _, _) in Arms(q)) st2.Push(oe);
                        foreach (var sp in Snapped(q)) pst.Push(sp);
                        continue;
                    }
                    var r = st2.Pop();
                    // Fuß-/Rad-/Reitwege sind für Lkw kein Ausweg (v347: Hofweg an der Stokes-Zufahrt galt über
                    // den Fußweg daneben als erreichbar, die Sperre landete auf der Anliegerstraße)
                    if (r != e0 && r.Runs.All(x => x.Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian" or "steps")) continue;
                    if (closed && MapEnds.GoneRoads.Contains(r)) continue;
                    if (!vis.Add(r)) continue;
                    if (++seen > 300 || r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link"))
                    {
                        if (Environment.GetEnvironmentVariable("OSM2ETS_DEADDBG") is { } ddb2 && ddb2 == e0?.Id) Console.Error.WriteLine($"DEAD {e0?.Id} escape via {r.Id} seen {seen}");
                        escape = true; break;
                    }
                    // Lkw-Parkplatz (Rastmöglichkeit): Ziel wie eine Tankstelle
                    if (ParkingTriggers.Roads.Contains(r)) { escape = true; break; }
                    // Zufahrt zu einem Firmenhof (Yards): Ziel – keine Sperre davor
                    if (Yards.AccessRoads.Contains(r)) { escape = true; break; }
                    // Einmündung zu Firmen-Depot oder Garage mitten in der Straße: Ziel
                    if (r == e0 && armNode is not null && pf is not null && pf.Nodes.Any(NearDepot) ? DepotBeyond(r, armNode) : HasDepot(r)) { escape = true; break; }
                    // Geheimweg bis an die Autobahn: darüber kommt man hinaus
                    if (SecretStubs && r.Runs.Any(x => x.Access is not null) && first.TryGetValue(r, out var f9) && last.TryGetValue(r, out var l9)
                        && (StubAtMajor(roads, r.Points[0]) || StubAtMajor(roads, r.Points[^1]))) { escape = true; break; }
                    foreach (var atS in new[] { true, false })
                    {
                        var e = atS ? r.Start : r.End;
                        var pa = PrefabAt(r, atS);
                        if (pa is not null) { pst.Push(pa); continue; }
                        if (e?.OsmNode is long on && on != near && byNode.TryGetValue(on, out var nb))
                            foreach (var o in nb) st2.Push(o);
                    }
                }
                visOut?.UnionWith(vis);
                if (Environment.GetEnvironmentVariable("OSM2ETS_DEADDBG") is { } ddb && ddb == e0?.Id) Console.Error.WriteLine($"DEAD {e0?.Id} at {pf?.Model} escape {escape} seen {seen} vis {string.Join(",", vis.Select(v => v.Id).Take(30))}");
                return (escape, inner);
            }
            foreach (var pf in reach.OfType<Prefab>())
            {
                foreach (var (nd, e0, s0, near) in Arms(pf))
                {
                    var tv = new HashSet<RoadEntry>();
                    var (esc, inner) = Explore(pf, e0, near, null, tv, nd);
                    if (!esc) { dead.Add((pf, nd, e0, s0, near, inner)); deadVis.UnionWith(tv); }
                }
                foreach (var nd in pf.Nodes)
                {
                    var other = (IMapItem?)(ReferenceEquals(nd.ForwardItem, pf) ? nd.BackwardItem : nd.ForwardItem);
                    if (other is not Prefab q0 || ReferenceEquals(q0, pf)) continue;
                    var (esc, inner) = Explore(pf, null, null, q0);
                    if (!esc) dead.Add((pf, nd, null, false, null, inner));
                }
            }
            // dasselbe an einfachen Knoten ohne Prefab (drei und mehr Straßen, z. B. hinter einem Geheimweg): Arme,
            // hinter denen nichts wieder hinausführt, bekommen eine Sperre am Knoten – nur der äußerste
            var plain = new List<(RoadEntry E, bool AtStart, HashSet<RoadEntry> Vis, RoadEntry? Main)>();
            foreach (var (on, list) in byNode)
            {
                var at = list.Select(e => (E: e, AtStart: e.Start?.OsmNode == on && e.Start?.Kind is "node" or "trimmed"))
                             .Where(x => (x.AtStart ? x.E.Start : x.E.End)?.Kind is "node" or "trimmed" && (x.AtStart ? x.E.Start : x.E.End)?.OsmNode == on).ToList();
                if (Environment.GetEnvironmentVariable("OSM2ETS_DEADNODE") == on.ToString())
                    Console.Error.WriteLine($"DEADNODE {on} at {string.Join(",", at.Select(x => x.E.Id + (x.AtStart ? "s" : "e") + (PrefabAt(x.E, x.AtStart) is null ? "" : "P") + ((x.AtStart ? first : last).TryGetValue(x.E, out var itd) && reach.Contains(itd) ? "R" : "")))}");
                if (at.Count < 3 || at.Any(x => PrefabAt(x.E, x.AtStart) is not null)) continue;
                if (!at.Any(x => (x.AtStart ? first : last).TryGetValue(x.E, out var it) && reach.Contains(it))) continue;
                foreach (var (e0, s0) in at)
                {
                    if ((s0 ? e0.Start : e0.End)?.Kind != "node") continue;
                    if (MapWriter.IsRail(e0) || e0.Runs.Any(x => x.Access is not null)) continue;
                    if (!(s0 ? first : last).ContainsKey(e0)) continue;
                    var vis = new HashSet<RoadEntry>();
                    var (esc, _) = Explore(null, e0, on, null, vis);
                    if (!esc) plain.Add((e0, s0, vis, null));
                }
            }
            // Abzweig von einer durchgehenden Straße (deren Stücke am Knoten zu einer Straße zusammengefasst sind,
            // der Knoten liegt in ihrer Mitte): Arm wie oben prüfen
            var midPts = new Dictionary<(int, int), List<RoadEntry>>();
            foreach (var r in roads)
                for (int i = 1; i + 1 < r.Points.Count; i++)
                {
                    var key = ((int)Math.Round(r.Points[i][0]), (int)Math.Round(r.Points[i][2]));
                    (midPts.TryGetValue(key, out var ml) ? ml : midPts[key] = []).Add(r);
                }
            foreach (var e0 in roads)
                foreach (var s0 in new[] { true, false })
                {
                    var en = s0 ? e0.Start : e0.End;
                    if (en?.Kind is not ("node" or "trimmed") || en.OsmNode is not long on) continue;
                    if (MapWriter.IsRail(e0) || e0.Runs.Any(x => x.Access is not null)) continue;
                    if (!(s0 ? first : last).ContainsKey(e0) || PrefabAt(e0, s0) is not null) continue;
                    var p0 = s0 ? e0.Points[0] : e0.Points[^1];
                    var key = ((int)Math.Round(p0[0]), (int)Math.Round(p0[2]));
                    if (Environment.GetEnvironmentVariable("OSM2ETS_DEADDBG") == e0.Id)
                        Console.Error.WriteLine($"DEADMID {e0.Id} ({p0[0]:0.0},{p0[2]:0.0}) near {string.Join(",", roads.Where(t => t != e0 && t.Points.Any(q => Math.Abs(q[0] - p0[0]) < 3 && Math.Abs(q[2] - p0[2]) < 3)).Select(t => t.Id + ":" + t.Points.FindIndex(q => Math.Abs(q[0] - p0[0]) < 3 && Math.Abs(q[2] - p0[2]) < 3) + "/" + t.Points.Count + (t.Start?.OsmNode == on || t.End?.OsmNode == on ? "end" : "")))}");
                    // Abzweig an einer Kreuzung ohne Prefab (TrimBranches): ohne gemeinsamen Knoten mit der anderen Fahrbahn
                    var main = en.Kind == "trimmed" ? Overlaps.RampLinks.Where(l => l.A == e0).Select(l => l.B).FirstOrDefault() : null;
                    if (main is null && midPts.TryGetValue(key, out var thr))
                        main = thr.FirstOrDefault(t => t != e0 && t.Points.Skip(1).SkipLast(1).Any(q => Math.Abs(q[0] - p0[0]) < 0.5 && Math.Abs(q[2] - p0[2]) < 0.5));
                    // frei gekürzter Abzweig (Lücke zur anderen Fahrbahn, über Gelände befahrbar): nächste Straße bis 8 m
                    if (main is null && en.Kind == "trimmed")
                        main = roads.Where(t => t != e0 && !MapWriter.IsRail(t))
                            .Select(t => (t, d: t.Points.Min(q => Math.Sqrt((q[0] - p0[0]) * (q[0] - p0[0]) + (q[2] - p0[2]) * (q[2] - p0[2])))))
                            .Where(x => x.d < 8).OrderBy(x => x.d).Select(x => x.t).FirstOrDefault();
                    if (main is null || !first.TryGetValue(main, out var mf) || !reach.Contains(mf) && !(last.TryGetValue(main, out var ml2) && reach.Contains(ml2))) continue;
                    if (plain.Any(x => x.E == e0)) continue;
                    var vis = new HashSet<RoadEntry>();
                    var (esc, _) = Explore(null, e0, on, null, vis);
                    if (!esc) plain.Add((e0, s0, vis, en.Kind == "trimmed" ? main : null));
                }
            foreach (var (e0, s0, _, main0) in plain)
            {
                if (deadVis.Contains(e0) || plain.Any(o => o.E != e0 && o.Vis.Contains(e0))) continue;   // liegt selbst im Sackgassen-Netz
                var nd = s0 ? first[e0].Node : last[e0].ForwardNode;
                if (!done.Add(nd)) continue;
                var rd0 = s0 ? first[e0] : last[e0];
                var p = nd.Position;
                var q = ReferenceEquals(rd0.Node, nd) ? rd0.ForwardNode.Position : rd0.Node.Position;
                var d = Vector2.Normalize(new Vector2(q.X - p.X, q.Z - p.Z));
                if (float.IsNaN(d.X)) continue;
                var sj = styles[e0][s0 ? 0 : ^1];
                float half = sj.Width / 2 + Extra;
                // Abzweig, der am Rand der anderen Straße endet: Sperre längs an ihrem Rand über die ganze Breite der Einfahrt
                if (main0 is not null && AlongEdge(e0, s0, sj, main0, styles[main0]) is var (ma, mb))
                {
                    var along = Buildings.Add(map, new Vector3(ma.X, p.Y, ma.Y), new Vector3(mb.X, p.Y, mb.Y), Scheme); along.Stretch = 1f;
                    placed.Add(new Placed(along.Uid, e0.Id, s0 ? "start" : "end", (s0 ? e0.Start : e0.End)?.OsmNode, (s0 ? e0.Runs[0] : e0.Runs[^1]).OsmWays, p.X, p.Y, p.Z));
                    AtEdge.Add(e0.Id); Networks++;
                    continue;
                }
                var at2 = new Vector2(p.X, p.Z) + d * Inset;   // dann hinter die anderen Fahrbahnen schieben (unten)
                // läuft der Abzweig am Lkw-Parkplatz entlang: Sperre erst, wo er ihn verlässt
                float leave = ParkingTriggers.LeaveArc(e0, s0, 6f);
                if (leave > PlainInset)
                {
                    var (lp, ld, ly) = AtArc(e0, s0, leave + 2f);
                    at2 = lp; d = ld; p = new Vector3(lp.X, ly, lp.Y);
                }
                var n = new Vector2(-d.Y, d.X);
                // Kreuzung ohne Prefab: die Fahrbahnen der anderen Straßen überlappen den Abzweig – Sperre erst
                // hinter ihnen (v343: Barke mitten auf der Kreuzung vor dem Strabag-Hofweg)
                for (int k = 0; k < (int)PlainInset + (int)MaxPush && OnOtherRoad(roads, styles, e0, at2, n, half); k++)
                {
                    at2 += d;
                    p = new Vector3(at2.X, p.Y, at2.Y);
                }
                var item = Buildings.Add(map, new Vector3(at2.X + n.X * half, p.Y, at2.Y + n.Y * half), new Vector3(at2.X - n.X * half, p.Y, at2.Y - n.Y * half), Scheme);
                item.Stretch = 1f;
                placed.Add(new Placed(item.Uid, e0.Id, s0 ? "start" : "end", (s0 ? e0.Start : e0.End)?.OsmNode, (s0 ? e0.Runs[0] : e0.Runs[^1]).OsmWays, p.X, p.Y, p.Z));
                Networks++;
            }
            var swallowed = new HashSet<Prefab>(dead.SelectMany(x => x.Inner));
            // Sperren an Kreuzungen, die selbst in einem Sackgassen-Netz liegen, entfernen
            foreach (var (pi, it) in atPrefab.ToList())
                if (swallowed.Contains(pi)) { map.Delete(it); placed.RemoveAll(x => x.Uid == it.Uid); }
            foreach (var (pf, nd, e0, s0, near, _) in dead)
            {
                if (e0 is not null && Driveways.Is(e0)) continue;      // endet am Haus oder Hof, nicht im Nichts
                if (swallowed.Contains(pf)) continue;
                if (!done.Add(nd)) continue;   // Sperre für ein offenes Ende steht dort schon
                var p = nd.Position;
                Vector2 d;
                float half, mc = 0;
                if (e0 is not null)
                {
                    var rd0 = (Road)(ReferenceEquals(nd.ForwardItem, pf) ? nd.BackwardItem : nd.ForwardItem)!;
                    var q = ReferenceEquals(rd0.Node, nd) ? rd0.ForwardNode.Position : rd0.Node.Position;
                    d = Vector2.Normalize(new Vector2(q.X - p.X, q.Z - p.Z));
                    var sj = styles[e0][s0 ? 0 : ^1];
                    half = sj.Width / 2 + Extra;
                    mc = ReferenceEquals(rd0.Node, nd) ? sj.ModelCenter : -sj.ModelCenter;
                }
                else
                {
                    // Prefab an Prefab: quer zur Knotenrichtung, vom Prefab weg; Breite wie ein Kreuzungsarm
                    var f = Vector3.Transform(-Vector3.UnitZ, nd.Rotation);
                    d = Vector2.Normalize(new Vector2(f.X, f.Z));
                    var c = pf.Nodes.Aggregate(Vector3.Zero, (acc, k) => acc + k.Position) / pf.Nodes.Count;
                    if (Vector2.Dot(d, new Vector2(p.X - c.X, p.Z - c.Z)) < 0) d = -d;
                    half = SnapHalf;
                }
                if (float.IsNaN(d.X)) continue;
                var at = new Vector2(p.X, p.Z) + d * Inset;
                // Arm läuft am Lkw-Parkplatz entlang: Sperre erst, wo er ihn verlässt
                if (e0 is not null && Environment.GetEnvironmentVariable("OSM2ETS_DEADDBG") is { } dd4 && dd4 == e0.Id)
                    Console.Error.WriteLine($"DEADLEAVE2 {e0.Id} s0 {s0} leave {ParkingTriggers.LeaveArc(e0, s0, 6f)} / {ParkingTriggers.LeaveArc(e0, !s0, 6f)} first ({e0.Points[0][0]:0.0},{e0.Points[0][2]:0.0}) last ({e0.Points[^1][0]:0.0},{e0.Points[^1][2]:0.0})");
                if (e0 is not null && ParkingTriggers.LeaveArc(e0, s0, 6f) is float lv && lv > Inset)
                {
                    var (lp, ld, ly) = AtArc(e0, s0, lv + 2f);
                    at = lp; d = ld; p = new Vector3(lp.X, ly, lp.Y);
                }
                var n = new Vector2(-d.Y, d.X);
                at += n * mc;
                var item = Buildings.Add(map, new Vector3(at.X + n.X * half, p.Y, at.Y + n.Y * half), new Vector3(at.X - n.X * half, p.Y, at.Y - n.Y * half), Scheme);
                item.Stretch = 1f;
                placed.Add(new Placed(item.Uid, e0?.Id ?? "", e0 is null ? "prefab" : s0 ? "start" : "end", near, e0 is null ? [] : (s0 ? e0.Runs[0] : e0.Runs[^1]).OsmWays, p.X, p.Y, p.Z));
                Networks++;
            }
        }
        return placed;
    }

    /// <summary>Sperre auch vor Sackgassen-Netzen (aus: OSM2ETS_DEAD_END_NO_NETWORK=1).</summary>
    public static bool UseNetworks = Environment.GetEnvironmentVariable("OSM2ETS_DEAD_END_NO_NETWORK") != "1";
    public static int Networks;
    /// <summary>Gesperrte Zufahrten sind Geheimwege (befahrbar, ohne Navi/KI): keine Sperre auf ihnen; das Netz dahinter
    /// gilt als erreichbar, seine Sackgassen bekommen ihre Sperren an der Kreuzung (aus: OSM2ETS_STUB_BARRIERS=1).</summary>
    public static bool SecretStubs = Environment.GetEnvironmentVariable("OSM2ETS_STUB_BARRIERS") != "1";
    /// <summary>Halbe Breite der Sperre zwischen zwei direkt aneinandergesetzten Prefabs (m).</summary>
    private const float SnapHalf = 5f;
    /// <summary>Sperre an einem einfachen Knoten: so weit in den Arm hinein (Platz für die Straße daneben).</summary>
    private const float PlainInset = 6f;
    /// <summary>Prefabs, die selbst ein Ziel sind (Tankstellen): ein Netz, das eine erreicht, ist keine Sackgasse.</summary>
    private static readonly HashSet<string> Destinations = [Junctions.GASR.Prefab.Unit, Junctions.GASB.Prefab.Unit, .. Junctions.DepotCatalog.Select(d => d.Prefab.Unit)];

    /// <summary>Straßen, deren Sperre längs am Rand der anderen Straße steht.</summary>
    public static readonly List<string> AtEdge = [];
    /// <summary>So weit (m) steht sie neben dem Fahrbahnrand; so weit vom Ende sucht sie ihn; so lang ist sie höchstens.</summary>
    public const float EdgeStand = 0.5f, EdgeSearch = 25, EdgeLong = 18;

    /// <summary>Anfang und Ende einer Sperre am Rand von <paramref name="main"/>: von da, wo die linke Kante der Einfahrt ihn kreuzt, bis zur rechten.
    /// null, wo sie ihn nicht beide kreuzen.</summary>
    internal static (Vector2 A, Vector2 B)? AlongEdge(RoadEntry r, bool atStart, ResolvedStyle own, RoadEntry main, ResolvedStyle[] st)
    {
        // Abstand vom Fahrbahnrand (negativ: auf der Straße)
        float Off(Vector2 q)
        {
            float best = float.MaxValue, off = 0;
            for (int i = 0; i + 1 < main.Points.Count; i++)
            {
                var a = new Vector2((float)main.Points[i][0], (float)main.Points[i][2]); var ab = new Vector2((float)main.Points[i + 1][0], (float)main.Points[i + 1][2]) - a; float l = ab.Length();
                if (l < 1e-3f) continue;
                float t = Math.Clamp(Vector2.Dot(q - a, ab) / (l * l), 0, 1), d = Vector2.Distance(q, a + ab * t); if (d >= best) continue;
                var (l0, r0) = TerrainClearance.Paved(st[Math.Min(i, st.Length - 1)]);   // Rand des Asphalts oder des Gehwegs daneben
                (best, off) = (d, d - (Vector2.Dot(q - a, new Vector2(-ab.Y, ab.X)) > 0 ? r0 : l0));
            }
            return off - EdgeStand;
        }
        Vector2? Cross(float side)
        {
            for (float s = 0; s <= MathF.Min(EdgeSearch, (float)Interchanges.ArcLengthOf(r)); s += 0.1f)
            {
                var (p, d, _) = AtArc(r, atStart, s); var q = p + new Vector2(-d.Y, d.X) * side * own.Width / 2;
                if (Off(q) >= 0) return s == 0 && Off(q) > 1.5f ? null : q;
            }
            return null;
        }
        if (Cross(1) is not { } a0 || Cross(-1) is not { } b0) return null;
        float len = Vector2.Distance(a0, b0); if (len < 1 || len + 2 * Extra > EdgeLong) return null;
        var u = (b0 - a0) / len;
        return (a0 - u * Extra, b0 + u * Extra);
    }

    /// <summary>Hängt das genannte Ende der Straße an einer anderen Straße oder einem Prefab?</summary>
    static bool Joined(RoadEntry r, bool atStart, Road first, Road last) =>
        atStart ? first.Node.BackwardItem is not null : last.ForwardNode.ForwardItem is not null;

    /// <summary>Endet ein Weg (bis 25 m) an einer Autobahn/Rampe?</summary>
    static bool StubAtMajor(List<RoadEntry> roads, double[] p)
    {
        var q = new Vector2((float)p[0], (float)p[2]);
        foreach (var r in roads)
        {
            if (!r.Runs.Any(x => x.Highway is "motorway" or "motorway_link")) continue;
            for (int i = 1; i < r.Points.Count; i++)
            {
                var a = new Vector2((float)r.Points[i - 1][0], (float)r.Points[i - 1][2]); var b = new Vector2((float)r.Points[i][0], (float)r.Points[i][2]);
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
                if (Vector2.Distance(q, a + ab * t) <= 25f) return true;
            }
        }
        return false;
    }

    public static void WriteSidecar(string path, List<Placed> placed)
    {
        var doc = new { format = "osm2ets/sidecar", version = 1, dead_ends = placed.Select(x => new {
            uid = x.Uid.ToString("X16"), scheme = x.Scheme, road = x.Road, end = x.End, osm_node = x.OsmNode, osm_ways = x.OsmWays, position = new[] { x.X, x.Y, x.Z } }) };
        File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
    }
}
