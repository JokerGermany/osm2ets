// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Kartenende an Autobahnen und Schnellstraßen: Eine Fahrbahn, die aus der Karte hinausführt, wird schon dort gesperrt, wo man zuletzt
/// noch anders weiterkommt – nicht erst am Rand, wo man nicht mehr wenden kann. Bauweise wie in der SCS-Karte (ETS2 1.61, gemessen an
/// 119 Gabelungen und 113 Einfädelungen mit gesperrter Fahrbahn):
/// <list type="bullet">
/// <item>Gabelung: Richtungssperre („direction blocker“) von der Trenninsel schräg nach vorn zum äußeren Rand der gesperrten Fahrbahn</item>
/// <item>Auffahrt ins Nichts: Sackgasse („dead end“) quer über ihren Anfang an der Kreuzung</item>
/// <item>Gegenrichtung: Wo eine Fahrbahn vom Kartenrand her in die Karte kommt, dieselbe Sperre an ihrem Ende (gegen Falschfahrer)</item>
/// <item>dazwischen unsichtbare Wände: neben der Rampe, auf der es weitergeht, bis zur nächsten Sperre, und im Mittelstreifen</item>
/// <item>Alles dahinter steht nicht auf der Karte; der KI-Verkehr fährt weiter (die Sperren halten nur den Spieler auf)</item>
/// </list>
/// Gesperrt wird nach dem gerichteten Netz: Es geht weiter, wo man in den Kern der Karte kommt – den größten Teil, in dem man über eine
/// Autobahn im Kreis fahren kann – oder zu einer Firma oder Garage. Ohne einen solchen Kern (Autobahn ohne Runde) bleibt alles offen.
/// Einfache Straßen ins Nichts sperrt <see cref="DeadEnds"/>. Aus: OSM2ETS_NO_MAP_ENDS=1.
/// </summary>
internal static class MapEnds
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_MAP_ENDS") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_MAPENDDBG") == "1";
    /// <summary>Baupläne des Spiels: Richtungssperre und unsichtbare Wand (Sackgasse: <see cref="DeadEnds.Scheme"/>).</summary>
    public const string Blocker = "scheme30", Wall = "scheme29";
    /// <summary>Weitere Teile, in denen man im Kreis fahren kann, zählen ab diesem Anteil an der Länge des größten zum Kern.</summary>
    public const double CoreShare = 0.2;
    /// <summary>Richtungssperre: Fuß an der Trenninsel so weit vor dem Ende der Gabel (m); Kopf am äußeren Rand der gesperrten Fahrbahn,
    /// um das 1,4-Fache ihrer Breite weiter vorn (zwischen UpMin und UpMax).</summary>
    public const float Foot = 2.5f, UpFactor = 1.4f, UpMin = 12f, UpMax = 24f;
    /// <summary>So weit reichen Sperren über den Modellrand (m; der Kopf einer Richtungssperre rechts weiter, dort ist kein Mittelstreifen),
    /// so weit daneben stehen Wände.</summary>
    public const float Over = 0.3f, OverRight = 1.5f, WallGap = 1.5f;
    /// <summary>Gerade Sperren rücken höchstens so weit (m) von der Kreuzung weg, bis sie nicht mehr in eine andere Fahrbahn ragen;
    /// ohne Prefab beginnen sie erst NoPrefab hinter dem Knoten.</summary>
    public const float PushMax = 10f, NoPrefab = 6f, PushNoPrefab = 40f;
    /// <summary>Wand neben der Fahrbahn, auf der es weitergeht: höchstens so lang (m) und nur, solange die gesperrte höchstens GoreMax
    /// entfernt ist; bis zu WallToJunction, wenn dort an der Kreuzung die nächste Sperre steht (höchstens WallJoin daneben).</summary>
    public const float WallMax = 60f, WallToJunction = 160f, WallJoin = 40f, WallStep = 12f, GoreMax = 20f;
    /// <summary>Wand im Mittelstreifen: zur Sperre der Gegenfahrbahn, wenn sie höchstens so weit entfernt ist (m), sonst MedianWall weit
    /// am äußeren Rand der gesperrten Fahrbahn entlang.</summary>
    public const float MedianMax = 60f, MedianWall = 30f;

    /// <summary>Art: „gabel“ (Richtungssperre), „auffahrt“ (Straße ins Nichts beginnt an einer Kreuzung), „gegen“ (Fahrbahn vom Kartenrand
    /// her). Km: bis zum weitesten Ende dahinter bzw. Länge der Fahrbahn.</summary>
    public sealed record Closure(string Kind, RoadEntry Road, Vector3 A, Vector3 B, double Km);
    public static readonly List<Closure> Closures = [];
    /// <summary>Straßenstücke und Prefabs, zu denen man mit den Sperren nicht mehr kommt.</summary>
    static readonly List<IMapItem> behind = [];

    /// <summary>Nimmt von der Karte, wohin man nicht mehr kommt; KI-Verkehr fährt weiter. Erst nach den Städten: Ein Ort neben der gesperrten
    /// Autobahn bleibt Stadt (seine Firmen und Garagen brauchen sie). Rückgabe: Anzahl.</summary>
    public static int Hide()
    {
        foreach (var it in behind)
            if (it is Road r) { r.ShowInUiMap = false; r.Secret = false; } else if (it is Prefab p) { p.ShowInUiMap = false; p.Secret = false; }
        int n = behind.Count; behind.Clear(); return n;
    }

    static bool Major(RoadEntry r) => r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link");
    static bool OneWay(RoadEntry r) => r.Runs.Any(x => x.Oneway);
    /// <summary>Straße, über die der Spieler weiterkommt: keine Sichtstücke, gesperrten Wege, Feld- und Fußwege.</summary>
    static bool Usable(RoadEntry r) => !MapWriter.IsRail(r) && r.Runs.Count > 0 && r.Role != MappingConfig.VisibleRole
        && r.Runs.All(x => x.Access is null && x.Role != MappingConfig.VisibleRole && x.Highway is not ("track" or "path" or "footway" or "cycleway" or "bridleway" or "pedestrian" or "steps"));

    static int IndexOf(Prefab p, INode nd) { for (int k = 0; k < p.Nodes.Count; k++) if (ReferenceEquals(p.Nodes[k], nd)) return k; return -1; }

    /// <summary>
    /// Gerichtetes Netz der Karte. Ecken: jede Einbahnstraße; jedes zusammenhängende Netz aus Straßen mit Gegenverkehr und ihren
    /// Kreuzungen („Ort“, dort kommt man überall hin); an den übrigen Prefabs (Gabelungen, Einfädelungen) je Knoten ein Ein- und ein
    /// Ausgang, verbunden nach den Navigationskurven.
    /// </summary>
    sealed class Net
    {
        public readonly Dictionary<RoadEntry, int> Of = [];                        // Einbahnstraße → Ecke
        public readonly Dictionary<RoadEntry, int> Place = [];                     // Straße mit Gegenverkehr → Ort (über Find)
        public readonly Dictionary<(Prefab P, int K), (RoadEntry R, bool AtStart)> Arms = [];
        public readonly Dictionary<Prefab, int> Local = new(ReferenceEqualityComparer.Instance);   // Kreuzung mit Gegenverkehr → Ort
        public readonly Dictionary<(Prefab P, int K), int> In = [], Out = [];
        public readonly List<Prefab> Prefabs;
        readonly List<List<int>> next = [];
        readonly List<double> length = [];
        readonly List<int> parent = [];                                            // Orte: zusammengefasste Ecken
        readonly Dictionary<int, List<int>> before = [];

        int Add(double len = 0) { next.Add([]); length.Add(len); parent.Add(parent.Count); return parent.Count - 1; }
        public int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a == b) return; parent[b] = a; length[a] += length[b]; next[a].AddRange(next[b]); }
        void Link(int a, int b) => next[Find(a)].Add(b);
        public IEnumerable<int> Next(int v) => next[v].Select(Find).Where(w => w != v).Distinct();
        public IEnumerable<int> Before(int v) => before.TryGetValue(v, out var l) ? l : [];
        public double Length(int v) => length[v];
        public IEnumerable<int> All => Enumerable.Range(0, parent.Count).Where(i => parent[i] == i);

        public static HashSet<int> Reach(IEnumerable<int> from, Func<int, IEnumerable<int>> next)
        {
            var seen = new HashSet<int>(from); var st = new Stack<int>(seen);
            while (st.Count > 0) foreach (int w in next(st.Pop())) if (seen.Add(w)) st.Push(w);
            return seen;
        }

        /// <summary>Prefab, das ohne Straße dazwischen an Knoten k hängt.</summary>
        public static (Prefab P, int K)? Neighbour(Prefab p, int k)
        {
            var nd = p.Nodes[k];
            return (ReferenceEquals(nd.ForwardItem, p) ? nd.BackwardItem : nd.ForwardItem) is Prefab q && !ReferenceEquals(q, p) && IndexOf(q, nd) is >= 0 and int j ? (q, j) : null;
        }

        /// <summary>Straße, die am Ausgang k beginnt, auch hinter weiteren Prefabs.</summary>
        public RoadEntry? After(Prefab p, int k)
        {
            var seen = new HashSet<(Prefab, int)>(); var q = new Queue<(Prefab P, int K)>([(p, k)]);
            while (q.TryDequeue(out var x))
            {
                if (!seen.Add(x)) continue;
                if (Arms.TryGetValue(x, out var a)) { if (a.AtStart) return a.R; continue; }
                if (Neighbour(x.P, x.K) is { } nb) foreach (int e in Junctions.NavExits(nb.P, nb.K)) q.Enqueue((nb.P, e));
            }
            return null;
        }

        public Net(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, Road> first, Dictionary<RoadEntry, Road> last)
        {
            foreach (var r in roads)
            {
                if (!Usable(r) || !first.ContainsKey(r) || !last.ContainsKey(r)) continue;
                double len = Interchanges.ArcLengthOf(r);
                if (OneWay(r)) Of[r] = Add(len); else Place[r] = Add(len);
            }
            var all = Of.Keys.Concat(Place.Keys).ToList();
            INode End(RoadEntry r, bool s) => s ? first[r].Node : last[r].ForwardNode;
            Prefab? At(RoadEntry r, bool s) => (s ? End(r, s).BackwardItem : End(r, s).ForwardItem) as Prefab;
            foreach (var r in all)
                foreach (bool s in new[] { true, false })
                    if (At(r, s) is { } p && IndexOf(p, End(r, s)) is >= 0 and int k) Arms[(p, k)] = (r, s);
            Prefabs = map.MapItems.Values.OfType<Prefab>().ToList();
            foreach (var p in Prefabs)
            {
                var two = Enumerable.Range(0, p.Nodes.Count).Where(k => Arms.TryGetValue((p, k), out var a) && Place.ContainsKey(a.R)).ToList();
                if (two.Count == 0) continue;
                int v = Local[p] = Add();
                foreach (int k in two) Union(v, Place[Arms[(p, k)].R]);
            }
            foreach (var p in Prefabs)
                for (int k = 0; k < p.Nodes.Count; k++)
                    if (Local.TryGetValue(p, out int v)) In[(p, k)] = Out[(p, k)] = v;
                    else { In[(p, k)] = Add(); Out[(p, k)] = Add(); }
            foreach (var p in Prefabs)
                for (int k = 0; k < p.Nodes.Count; k++)
                {
                    if (!Local.ContainsKey(p))
                        foreach (int b in Junctions.NavExits(p, k))
                        {
                            Link(In[(p, k)], Out[(p, b)]);
                            length[Out[(p, b)]] = Math.Max(length[Out[(p, b)]], Vector3.Distance(p.Nodes[k].Position, p.Nodes[b].Position));   // Weg durch das Prefab
                        }
                    if (Arms.TryGetValue((p, k), out var a))
                    {
                        if (Of.TryGetValue(a.R, out int e)) { if (a.AtStart) Link(Out[(p, k)], e); else Link(e, In[(p, k)]); }
                    }
                    else if (Neighbour(p, k) is { } nb)
                    {
                        Link(Out[(p, k)], In[nb]);
                        if (Local.TryGetValue(p, out int lp) && Local.TryGetValue(nb.P, out int lq)) Union(lp, lq);
                    }
                }
            // Knoten ohne Prefab: gemeinsamer OSM-Knoten, Abzweig am Rand einer anderen Straße, Punkt in ihrer Mitte
            void Join(IReadOnlyList<(RoadEntry R, bool AtStart, bool Mid)> at)
            {
                var two = at.Where(x => Place.ContainsKey(x.R)).ToList(); int v = -1;
                if (two.Count > 0) { v = Place[two[0].R]; foreach (var t in two.Skip(1)) Union(v, Place[t.R]); }
                var ins = at.Where(x => Of.ContainsKey(x.R) && (x.Mid || !x.AtStart)).Select(x => Of[x.R]).ToList();
                var outs = at.Where(x => Of.ContainsKey(x.R) && (x.Mid || x.AtStart)).Select(x => Of[x.R]).ToList();
                if (v >= 0) { foreach (int i in ins) Link(i, v); foreach (int o in outs) Link(v, o); }
                foreach (int i in ins) foreach (int o in outs) if (i != o) Link(i, o);
            }
            var byNode = new Dictionary<long, List<(RoadEntry, bool, bool)>>();
            foreach (var r in all)
                foreach (bool s in new[] { true, false })
                    if ((s ? r.Start : r.End) is { OsmNode: long id }) (byNode.TryGetValue(id, out var l) ? l : byNode[id] = []).Add((r, s, false));
            foreach (var l in byNode.Values) if (l.Count > 1) Join(l);
            var mid = new Dictionary<(long, long), List<(RoadEntry R, double[] P)>>();
            foreach (var r in all)
                foreach (var q in r.Points.Skip(1).SkipLast(1)) (mid.TryGetValue(Cell(q), out var l) ? l : mid[Cell(q)] = []).Add((r, q));
            static (long, long) Cell(double[] q) => ((long)Math.Floor(q[0]), (long)Math.Floor(q[2]));
            foreach (var r in all)
                foreach (bool s in new[] { true, false })
                {
                    if (At(r, s) is not null) continue;
                    var p = s ? r.Points[0] : r.Points[^1]; var (cx, cz) = Cell(p);
                    var near = Overlaps.RampLinks.Where(x => x.A == r).Select(x => x.B).Where(b => Of.ContainsKey(b) || Place.ContainsKey(b)).ToHashSet();
                    for (long x = cx - 1; x <= cx + 1; x++)
                        for (long z = cz - 1; z <= cz + 1; z++)
                            if (mid.TryGetValue((x, z), out var l))
                                foreach (var (o, q) in l) if (o != r && Math.Abs(q[0] - p[0]) < 0.5 && Math.Abs(q[2] - p[2]) < 0.5) near.Add(o);
                    foreach (var o in near) Join([(r, s, false), (o, false, true)]);
                }
            foreach (int v in All) foreach (int w in Next(v)) (before.TryGetValue(w, out var l) ? l : before[w] = []).Add(v);
        }

        /// <summary>Teile, in denen man im Kreis fahren kann (starke Zusammenhangskomponenten, Tarjan ohne Rekursion).</summary>
        public List<List<int>> Loops()
        {
            var index = new Dictionary<int, int>(); var low = new Dictionary<int, int>(); var res = new List<List<int>>();
            var stack = new Stack<int>(); var on = new HashSet<int>(); int n = 0;
            foreach (int root in All)
            {
                if (index.ContainsKey(root)) continue;
                var work = new Stack<(int V, IEnumerator<int> It)>();
                void Open(int v) { index[v] = low[v] = n++; stack.Push(v); on.Add(v); work.Push((v, Next(v).ToList().GetEnumerator())); }
                Open(root);
                while (work.Count > 0)
                {
                    var (v, it) = work.Peek();
                    if (it.MoveNext())
                    {
                        int w = it.Current;
                        if (!index.ContainsKey(w)) Open(w); else if (on.Contains(w)) low[v] = Math.Min(low[v], index[w]);
                        continue;
                    }
                    work.Pop();
                    if (work.Count > 0) low[work.Peek().V] = Math.Min(low[work.Peek().V], low[v]);
                    if (low[v] != index[v]) continue;
                    var part = new List<int>(); int x; do { x = stack.Pop(); on.Remove(x); part.Add(x); } while (x != v);
                    if (part.Count > 1) res.Add(part);
                }
            }
            return res;
        }
    }

    static Vector2 V2(Vector3 v) => new(v.X, v.Z);
    static Vector3 V3(Vector2 p, float y) => new(p.X, y, p.Y);
    static Vector2 Right(Vector2 d) => new(-d.Y, d.X);
    static float ToLine(Vector2 q, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.LengthSquared(); float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
        return Vector2.Distance(q, a + ab * t);
    }

    /// <summary>Setzt die Sperren. Rückgabe wie <see cref="DeadEnds.Apply"/>, für die Begleitdatei.</summary>
    public static List<DeadEnds.Placed> Apply(Map map, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                                              Dictionary<RoadEntry, Road> first, Dictionary<RoadEntry, Road> last,
                                              List<MotorwayExitEntry>? exits = null, List<string>? warnings = null)
    {
        var placed = new List<DeadEnds.Placed>();
        Closures.Clear(); behind.Clear();
        if (!Enabled || !roads.Any(Major)) return placed;
        var net = new Net(map, roads, first, last);

        // ---- Wo geht es weiter?
        var major = net.Of.Where(o => Major(o.Key)).Select(o => o.Value).ToHashSet();
        var loops = net.Loops().Where(l => l.Any(major.Contains)).Select(l => (V: l, L: l.Sum(net.Length))).ToList();
        if (loops.Count == 0) { warnings?.Add("Info: Kartenende: keine Runde über eine Autobahn in der Karte, keine Sperren"); return placed; }
        double most = loops.Max(l => l.L);
        if (Debug) Console.Error.WriteLine($"MAPEND Runden: {string.Join(", ", loops.OrderByDescending(l => l.L).Select(l => $"{l.L / 1000:0.0} km"))}");
        var home = loops.Where(l => l.L >= CoreShare * most).SelectMany(l => l.V).ToHashSet();
        // Firmen und Garagen: Aufträge dorthin muss man fahren können, auch ohne Rückweg
        home.UnionWith(net.Prefabs.Where(p => net.Local.ContainsKey(p) && p.SlaveItems.Any(x => x is Company or Garage)).Select(p => net.Find(net.Local[p])));
        var alive = Net.Reach(home, net.Before);                                          // von hier geht es weiter
        var from = home.Concat(net.Place.Values.Select(net.Find).Where(alive.Contains)).ToHashSet();
        var open = Net.Reach(from, net.Next);                                             // hierher kommt man ohne Sperren

        // ---- Was wird gesperrt?
        var forks = new List<(Prefab P, int In, int Dead, int Live, RoadEntry Road)>(); var starts = new List<(RoadEntry R, Prefab? P)>();
        var closed = new HashSet<int>();
        foreach (var p in net.Prefabs.Where(p => !net.Local.ContainsKey(p)))
            for (int i = 0; i < p.Nodes.Count; i++)
            {
                if (!alive.Contains(net.In[(p, i)]) || !open.Contains(net.In[(p, i)])) continue;
                var to = Junctions.NavExits(p, i).Where(b => b != i).ToList();
                foreach (int b in to)
                {
                    if (alive.Contains(net.Out[(p, b)]) || closed.Contains(net.Out[(p, b)]) || net.After(p, b) is not { } dead) continue;
                    if (!Major(dead) && !(net.Arms.TryGetValue((p, i), out var a) && Major(a.R))) continue;
                    var live = to.Where(x => alive.Contains(net.Out[(p, x)])).OrderBy(x => Vector3.Distance(p.Nodes[x].Position, p.Nodes[b].Position)).ToList();
                    if (live.Count == 0) continue;
                    forks.Add((p, i, b, live[0], dead)); closed.Add(net.Out[(p, b)]);
                }
            }
        foreach (var (r, v) in net.Of)
        {
            if (alive.Contains(v) || !Major(r)) continue;
            var p = first[r].Node.BackwardItem as Prefab;
            if ((p is null || net.Local.ContainsKey(p)) && net.Before(v).Any(w => alive.Contains(w) && open.Contains(w))) { starts.Add((r, p)); closed.Add(v); }
        }
        var after = Net.Reach(from, v => net.Next(v).Where(w => !closed.Contains(w)));     // hierher kommt man mit Sperren
        // Fahrbahnen vom Kartenrand: enden an einer Stelle, an die man kommt (auch hinter einem Übergangs-Prefab)
        var ports = net.In.Values.Concat(net.Out.Values).ToHashSet();
        ports.ExceptWith(net.Local.Values.Select(net.Find));
        var ends = net.Of.Where(o => Major(o.Key) && !after.Contains(o.Value)
                                     && Net.Reach([o.Value], v => v == o.Value || ports.Contains(v) && !after.Contains(v) ? net.Next(v) : []).Any(after.Contains)).Select(o => o.Key).ToList();

        // ---- Bausteine
        (float L, float R) Edges(RoadEntry r, bool atStart) => TerrainClearance.Edges(styles[r][atStart ? 0 : ^1]);
        // Punkte einer Straße (Bogenlänge, Lage, Richtung), vom Anfang bzw. vom Ende aus gelaufen
        List<(float S, Vector3 P, Vector2 D)> Track(RoadEntry r, bool fromStart)
        {
            var res = new List<(float, Vector3, Vector2)>(); Road? it = fromStart ? first[r] : last[r]; float s = 0; var stop = fromStart ? last[r] : first[r];
            for (int k = 0; k < 5000 && it is not null; k++)
            {
                foreach (var x in SpeedLimits.Samples(it, fromStart, s)) { res.Add((x.S, x.P, x.D)); s = x.S; }
                if (ReferenceEquals(it, stop)) break;
                it = (fromStart ? it.ForwardNode.ForwardItem : it.Node.BackwardItem) as Road;
            }
            return res;
        }
        double ToEdge(int v)
        {
            // weitestes Ende dahinter (kürzester Weg)
            var dist = new Dictionary<int, double> { [v] = net.Length(v) }; var pq = new PriorityQueue<int, double>(); pq.Enqueue(v, dist[v]); double far = 0;
            while (pq.TryDequeue(out int u, out double d))
            {
                if (d > dist[u]) continue;
                far = Math.Max(far, d);
                foreach (int w in net.Next(u))
                    if (!alive.Contains(w) && d + net.Length(w) < dist.GetValueOrDefault(w, double.MaxValue)) { dist[w] = d + net.Length(w); pq.Enqueue(w, dist[w]); }
            }
            return far / 1000;
        }
        void Record(Buildings it, RoadEntry r, bool atStart, Vector3 m) =>
            placed.Add(new(it.Uid, r.Id, atStart ? "start" : "end", (atStart ? r.Start : r.End)?.OsmNode, (atStart ? r.Runs[0] : r.Runs[^1]).OsmWays, m.X, m.Y, m.Z, it.Name.ToString()));
        void Put(string scheme, RoadEntry r, bool atStart, Vector3 a, Vector3 b)
        {
            var it = Buildings.Add(map, a, b, scheme); it.Stretch = 1f;
            Record(it, r, atStart, (a + b) / 2);
        }
        var lines = roads.Where(r => !MapWriter.IsRail(r)).Select(r => (R: r, P: r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList())).ToList();
        // schneidet die Strecke eine Straße (außer den genannten)?
        bool Crosses(Vector2 a, Vector2 b, params RoadEntry[] but)
        {
            foreach (var (r, p) in lines)
            {
                if (but.Contains(r)) continue;
                for (int i = 1; i < p.Count; i++)
                {
                    var u = b - a; var v = p[i] - p[i - 1]; float den = u.X * v.Y - u.Y * v.X;
                    if (MathF.Abs(den) < 1e-6f) continue;
                    var w = p[i - 1] - a; float s = (w.X * v.Y - w.Y * v.X) / den, t = (w.X * u.Y - w.Y * u.X) / den;
                    if (s is >= 0 and <= 1 && t is >= 0 and <= 1) return true;
                }
            }
            return false;
        }
        // liegt der Punkt auf dem Modell einer Straße (außer den genannten)?
        bool OnRoad(Vector2 q, params RoadEntry[] but)
        {
            foreach (var (r, p) in lines)
            {
                if (but.Contains(r) || !styles.TryGetValue(r, out var st)) continue;
                for (int i = 1; i < p.Count; i++)
                {
                    var ab = p[i] - p[i - 1]; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                    float t = Vector2.Dot(q - p[i - 1], ab) / l2; if (t is < 0 or > 1) continue;
                    var (l, rr) = TerrainClearance.Edges(st[Math.Min(i - 1, st.Length - 1)]);
                    float off = Vector2.Dot(q - (p[i - 1] + ab * t), Right(ab / MathF.Sqrt(l2)));
                    if (off > -l && off < rr) return true;
                }
            }
            return false;
        }
        bool Clear(Vector2 a, Vector2 b) => !Crosses(a, b) && !Enumerable.Range(1, 19).Any(j => OnRoad(Vector2.Lerp(a, b, j / 20f)));
        void PutWall(RoadEntry r, bool atStart, List<Vector3> pts, params RoadEntry[] but)
        {
            // enden, bevor die Wand eine andere Straße kreuzt (auch eine Unterführung)
            int n = 1; while (n < pts.Count && !Crosses(V2(pts[n - 1]), V2(pts[n]), but)) n++;
            if (n < 2 || Vector2.Distance(V2(pts[0]), V2(pts[n - 1])) < 2) return;
            Buildings? w = null;
            for (int i = 1; i < n; i++)
            {
                if (w is null) { w = Buildings.Add(map, pts[0], pts[1], Wall); w.Stretch = 1f; } else w = w.Append(pts[i]);
                Record(w, r, atStart, pts[i]);
            }
        }

        // ---- gerade Sperren: an Auffahrten ins Nichts und an den Fahrbahnen vom Kartenrand
        var straight = new List<(RoadEntry R, bool AtStart, Prefab? P, Vector3 A, Vector3 B)>();
        void Straight(RoadEntry r, bool atStart, Prefab? p)
        {
            var t = Track(r, atStart); if (t.Count < 2) return;
            var (l, rr) = Edges(r, atStart); if (!atStart) (l, rr) = (rr, l);
            // von der Kreuzung aus gesehen: rechtes und linkes Ende
            (Vector3 A, Vector3 B) At(float s)
            {
                var x = t.FirstOrDefault(q => q.S >= s, t[^1]); var side = Right(x.D);
                return (V3(V2(x.P) + side * (rr + Over), x.P.Y), V3(V2(x.P) - side * (l + Over), x.P.Y));
            }
            float s0 = p is null ? NoPrefab : DeadEnds.Inset; var at = At(s0);
            for (float s = s0; s <= MathF.Min(p is null ? PushNoPrefab : PushMax, t[^1].S / 2); s += 1)
            {
                var x = At(s); if (OnRoad(V2(x.A), r) || OnRoad(V2(x.B), r)) continue;
                at = x; break;
            }
            Put(DeadEnds.Scheme, r, atStart, at.A, at.B);
            straight.Add((r, atStart, p, at.A, at.B));
            Closures.Add(new(atStart ? "auffahrt" : "gegen", r, at.A, at.B, atStart ? ToEdge(net.Of[r]) : net.Length(net.Of[r]) / 1000));
        }
        foreach (var (r, p) in starts) Straight(r, true, p);
        foreach (var r in ends) Straight(r, false, last[r].ForwardNode.ForwardItem as Prefab);

        // ---- Richtungssperren
        var blocks = new List<(Vector3 Foot, Vector3 Head, int Side)>();
        foreach (var (p, i, k, b, dead) in forks)
        {
            Vector2 n = V2(p.Nodes[k].Position), inn = V2(p.Nodes[i].Position);
            var into = net.Arms.TryGetValue((p, i), out var ia) && !ia.AtStart ? ia.R : null; var back = into is null ? [] : Track(into, false);
            bool own = net.Arms.TryGetValue((p, k), out var ka) && ka.AtStart;
            Vector2 Along(INode nd) { var f = Vector3.Transform(-Vector3.UnitZ, nd.Rotation); var d = Vector2.Normalize(new Vector2(f.X, f.Z)); return Vector2.Dot(d, n - inn) < 0 ? -d : d; }
            Vector2 d1 = own && Track(dead, true) is { Count: > 0 } dt ? dt[0].D : Along(p.Nodes[k]), d0 = back.Count > 0 ? -back[0].D : Along(p.Nodes[i]);
            var e1 = Edges(dead, true); var e0 = into is null ? e1 : Edges(into, false);
            int s = Vector2.Dot(n - V2(p.Nodes[b].Position), Right(d1)) > 0 ? 1 : -1;               // +1: die gesperrte Fahrbahn liegt rechts
            // Weg durch das Prefab, vom Ausgang zurück; davor weiter auf der Straße
            float chord = Vector2.Distance(inn, n); var way = new List<(float S, Vector2 P, Vector2 D, float Y, float L, float R)>(); float arc = 0;
            for (int j = 40; j >= 0; j--)
            {
                float t = j / 40f, t2 = t * t, t3 = t2 * t;
                var q = (2 * t3 - 3 * t2 + 1) * inn + (t3 - 2 * t2 + t) * chord * d0 + (-2 * t3 + 3 * t2) * n + (t3 - t2) * chord * d1;
                var g = (6 * t2 - 6 * t) * inn + (3 * t2 - 4 * t + 1) * chord * d0 + (6 * t - 6 * t2) * n + (3 * t2 - 2 * t) * chord * d1;
                if (way.Count > 0) arc += Vector2.Distance(q, way[^1].P);
                way.Add((arc, q, Vector2.Normalize(g), float.Lerp(p.Nodes[i].Position.Y, p.Nodes[k].Position.Y, t), float.Lerp(e0.L, e1.L, t), float.Lerp(e0.R, e1.R, t)));
            }
            way.AddRange(back.Where(x => x.S > 0).Select(x => (arc + x.S, V2(x.P), -x.D, x.P.Y, e0.L, e0.R)));
            var f = way.MinBy(x => MathF.Abs(x.S - Foot)); float up = Math.Clamp(UpFactor * (e1.L + e1.R), UpMin, UpMax); var h = way.MinBy(x => MathF.Abs(x.S - up));
            var foot = V3(f.P - Right(f.D) * (s * ((s > 0 ? e1.L : e1.R) + Over)), f.Y);
            var head = V3(h.P + Right(h.D) * (s * (s > 0 ? h.R + OverRight : h.L + Over)), h.Y);
            Put(Blocker, dead, true, foot, head);
            blocks.Add((foot, head, s));
            Closures.Add(new("gabel", dead, foot, head, ToEdge(net.Out[(p, k)])));
        }

        // ---- Wände
        // neben einer Straße, auf der es weitergeht, auf der Seite der gesperrten
        void Beside(Vector3 at, RoadEntry live, bool fromStart, int side, RoadEntry dead)
        {
            var t = Track(live, fromStart); if (t.Count < 2) return;
            float len = t[^1].S; var (l, rr) = Edges(live, fromStart); float edge = side > 0 == fromStart ? rr : l;
            var end = (fromStart ? last[live].ForwardNode.ForwardItem : first[live].Node.BackwardItem) as Prefab;
            var next = end is null || len > WallToJunction ? [] : straight.Where(x => ReferenceEquals(x.P, end)).SelectMany(x => new[] { (At: x.A, x.R), (At: x.B, x.R) })
                .Where(q => Vector2.Distance(V2(q.At), V2(t[^1].P)) < WallJoin).OrderBy(q => Vector2.Distance(V2(q.At), V2(t[^1].P))).Take(1).ToList();
            var pts = new List<Vector3> { at }; float want = WallStep; var dl = lines.First(x => x.R == dead).P;
            foreach (var x in t)
            {
                bool lastOne = x.S >= len - 1;
                if (x.S < want && !lastOne) continue;
                if (next.Count == 0 && x.S > WallMax) break;
                var q = V2(x.P) + Right(x.D) * (side * (edge + WallGap));
                if (next.Count == 0 && dl.Zip(dl.Skip(1), (u, v) => ToLine(q, u, v)).Min() > GoreMax) break;
                if (OnRoad(q, live)) { want += 2; continue; }        // noch auf der Trennfläche
                pts.Add(V3(q, x.P.Y)); want = x.S + WallStep;
                if (lastOne) break;
            }
            if (next.Count > 0) pts.Add(next[0].At);
            PutWall(live, fromStart, pts, [live, dead, .. next.Select(x => x.R)]);
        }
        for (int c = 0; c < forks.Count; c++)
        {
            var (p, _, k, b, dead) = forks[c]; var (foot, head, s) = blocks[c];
            if (net.Arms.TryGetValue((p, b), out var lv) && lv.AtStart) Beside(foot, lv.R, true, s, dead);
            if (s > 0) continue;
            // Mittelstreifen: zur Sperre der Gegenfahrbahn; stehen sich zwei Richtungssperren gegenüber, eine Wand für beide
            var over = straight.Where(x => !x.AtStart).SelectMany(x => new[] { x.A, x.B }).Select(q => (Q: q, C: -1))
                .Concat(blocks.Select((x, j) => (Q: x.Head, C: j)).Where(x => x.C != c && blocks[x.C].Side < 0))
                .Where(x => Vector2.Distance(V2(x.Q), V2(head)) < MedianMax && Clear(V2(head), V2(x.Q))).OrderBy(x => Vector2.Distance(V2(x.Q), V2(head))).Take(1).ToList();
            if (over.Count > 0) { if (over[0].C < c) PutWall(dead, true, [head, over[0].Q]); continue; }
            var pts = new List<Vector3> { head }; var t = Track(dead, true); var (l, _) = Edges(dead, true);
            foreach (float x in new[] { 0f, MedianWall / 2, MedianWall })
            {
                var q = t.FirstOrDefault(y => y.S >= x, t[^1]); var w = V2(q.P) - Right(q.D) * (l + Over);
                if (OnRoad(w, dead)) break;
                pts.Add(V3(w, q.P.Y));
            }
            PutWall(dead, true, pts, dead);
        }
        // Gegenfahrbahn an einer Einfädelung: neben der Auffahrt, auf der man kommt
        foreach (var x in straight.Where(x => !x.AtStart && x.P is not null && !net.Local.ContainsKey(x.P)).ToList())
        {
            var p = x.P!; int k = IndexOf(p, last[x.R].ForwardNode);
            var on = Enumerable.Range(0, p.Nodes.Count).Where(j => j != k && net.Arms.TryGetValue((p, j), out var a) && !a.AtStart && net.Of.TryGetValue(a.R, out int v) && after.Contains(v))
                .OrderBy(j => Vector3.Distance(p.Nodes[j].Position, p.Nodes[k].Position)).Select(j => net.Arms[(p, j)].R).FirstOrDefault();
            if (on is null || Track(on, false) is not { Count: > 1 } t) continue;
            int side = Vector2.Dot(V2(p.Nodes[k].Position) - V2(t[0].P), Right(t[0].D)) > 0 ? 1 : -1;
            Beside(Vector2.Distance(V2(x.A), V2(t[0].P)) < Vector2.Distance(V2(x.B), V2(t[0].P)) ? x.A : x.B, on, false, side, x.R);
        }

        // ---- wohin man nicht mehr kommt (für Hide)
        var gone = Net.Reach(closed, net.Next); gone.UnionWith(Net.Reach(ends.Select(r => net.Of[r]), net.Before)); gone.ExceptWith(after);
        foreach (var (r, v) in net.Of.Concat(net.Place))
        {
            if (!gone.Contains(net.Find(v))) continue;
            Road? it = first[r];
            for (int k = 0; k < 5000 && it is not null; k++)
            {
                if (it.ShowInUiMap || it.Secret) behind.Add(it);
                if (ReferenceEquals(it, last[r])) break;
                it = it.ForwardNode.ForwardItem as Road;
            }
        }
        foreach (var p in net.Prefabs)
        {
            var at = Enumerable.Range(0, p.Nodes.Count).SelectMany(k => new[] { net.Find(net.In[(p, k)]), net.Find(net.Out[(p, k)]) }).ToList();
            if (at.Any(gone.Contains) && !at.Any(after.Contains) && (p.ShowInUiMap || p.Secret)) behind.Add(p);
        }

        // ---- Meldung
        string Name(RoadEntry r)
        {
            var beyond = Net.Reach([net.Of.TryGetValue(r, out int v) ? v : net.Find(net.Place[r])], u => net.Next(u).Where(w => !alive.Contains(w)));
            var ways = net.Of.Where(o => beyond.Contains(o.Value) && o.Key.Runs[0].Highway is "motorway" or "trunk").Select(o => o.Key).ToList();
            string rf = ways.SelectMany(x => x.Runs).Select(x => x.Ref).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "Autobahn";
            var at = r.Points[0]; double Far(double[] q) => Math.Pow(q[0] - at[0], 2) + Math.Pow(q[2] - at[2], 2);
            var far = ways.Count > 0 ? ways.Select(x => x.Points[^1]).MaxBy(Far)! : r.Points[^1];
            double dx = far[0] - at[0], dz = far[2] - at[2];
            string way = Math.Abs(dx) > Math.Abs(dz) ? dx > 0 ? "Osten" : "Westen" : dz > 0 ? "Süden" : "Norden";
            var ex = exits?.Where(e => e.Name.Count > 0).Select(e => (E: e, D: Far([e.Position[0], 0, e.Position[1]]))).Where(e => e.D < 400 * 400).OrderBy(e => e.D).Select(e => e.E).FirstOrDefault();
            return $"{rf} Richtung {way}" + (ex is null ? "" : $" ab {string.Join("/", ex.Name)}");
        }
        if (Closures.Count > 0)
            warnings?.Add("Info: Kartenende: " + string.Join("; ", Closures.Where(c => c.Kind != "gegen").Select(c => string.Create(CultureInfo.InvariantCulture,
                $"{(c.Kind == "auffahrt" ? "Auffahrt zur " : "")}{Name(c.Road)} gesperrt bei ({c.A.X:0},{c.A.Z:0}), {c.Km:0.0} km bis zum Ende")))
                + $"; {Closures.Count(c => c.Kind == "gegen")} Fahrbahnen vom Kartenrand her an ihrem Ende gesperrt; {behind.Count} Straßenstücke und Prefabs dahinter nicht auf der Karte");
        if (Debug)
            foreach (var c in Closures) Console.Error.WriteLine($"MAPEND {c.Kind,-9} {c.Road.Id,-16} ({c.A.X:0.0},{c.A.Y:0.0},{c.A.Z:0.0})→({c.B.X:0.0},{c.B.Y:0.0},{c.B.Z:0.0}) {Vector3.Distance(c.A, c.B):0.0} m, {c.Km:0.0} km");
        return placed;
    }
}
