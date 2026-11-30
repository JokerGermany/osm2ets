using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen und Kreuzungs-Prefabs (auch geheime), die der Spieler nicht erreichen kann, erscheinen gar nicht auf
/// der Karte: man kann sie nie befahren (Sichtstücke). Erreichbar =
/// über Knoten und Prefabs verbunden mit einem Autobahn-/Kraftstraßenstück. Straßen hinter einer
/// Sperrbake (gesperrte Zufahrt, Ende ins Nichts) hängen nicht an diesem Netz und fallen damit heraus.
/// Ohne Autobahn in der Karte: Teil mit den meisten sichtbaren, nicht geheimen Straßen. Außerdem jedes Netz ab
/// <see cref="MinNetwork"/> sichtbaren Straßenstücken.
/// </summary>
public static class Reachability
{
    /// <summary>Netze mit so vielen sichtbaren Straßenstücken gelten auch ohne Autobahnanschluss als erreichbar.</summary>
    public const int MinNetwork = 30;

    public static int Apply(Map map, IEnumerable<IMapItem>? seeds = null, IEnumerable<(IMapItem A, IMapItem B)>? links = null)
    {
        var items = map.MapItems.Values.Where(i => i is Road or Prefab).ToList();
        var parent = new Dictionary<ulong, ulong>();
        ulong Find(ulong x) { while (parent.TryGetValue(x, out var p) && p != x) { parent[x] = parent.GetValueOrDefault(p, p); x = p; } return x; }
        void Union(ulong a, ulong b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        IEnumerable<INode> NodesOf(IMapItem it) => it switch
        {
            Road r => new[] { r.Node, r.ForwardNode },
            Prefab p => p.Nodes,
            _ => Array.Empty<INode>(),
        };
        foreach (var it in items)
        {
            parent.TryAdd(it.Uid, it.Uid);
            foreach (var n in NodesOf(it))
            {
                parent.TryAdd(n.Uid, n.Uid);
                Union(it.Uid, n.Uid);
            }
        }
        // ohne gemeinsamen Knoten befahrbar verbunden (Abzweig an Kreuzung ohne Prefab)
        if (links != null) foreach (var (a, b) in links) if (parent.ContainsKey(a.Uid) && parent.ContainsKey(b.Uid)) Union(a.Uid, b.Uid);
        var mains = new HashSet<ulong>();
        if (seeds != null) foreach (var s0 in seeds) if (parent.ContainsKey(s0.Uid)) mains.Add(Find(s0.Uid));
        // Größere Netze ohne Verbindung zur Autobahn (in L2–L4 enden Landstraßen oft an Kreuzungen ohne Prefab
        // oder an Rampen außerhalb der Karte) bleiben ebenfalls: ab MinNetwork sichtbaren, nicht geheimen
        // Straßenstücken. Bis v273 fiel in L4 so fast das ganze Netz von Karte und Navi.
        var score = new Dictionary<ulong, int>();
        foreach (var r in items.OfType<Road>().Where(r => !r.Secret && r.ShowInUiMap))
        { var k = Find(r.Uid); score[k] = score.GetValueOrDefault(k) + 1; }
        if (score.Count == 0 && mains.Count == 0) return 0;
        if (mains.Count == 0) mains.Add(score.MaxBy(kv => kv.Value).Key);
        foreach (var (k, n) in score) if (n >= MinNetwork) mains.Add(k);
        int n2 = 0;
        foreach (var r in items.OfType<Road>().Where(r => (r.Secret || r.ShowInUiMap) && !mains.Contains(Find(r.Uid))))
        { r.Secret = false; r.ShowInUiMap = false; n2++; }
        foreach (var pf in items.OfType<Prefab>().Where(p => (p.Secret || p.ShowInUiMap) && !mains.Contains(Find(p.Uid))))
        { pf.Secret = false; pf.ShowInUiMap = false; n2++; }
        return n2;
    }
}

/// <summary>
/// Geheimwege, deren Anschluss an das Kartennetz über reine Sichtstraßen (nicht auf der Karte, nicht geheim)
/// läuft: der kürzeste solche Anschluss wird ebenfalls Geheimstraße (nach dem Befahren auf der Karte), sonst
/// erscheint nur ein Bruchstück des Geheimwegs.
/// </summary>
public static class SecretLinks
{
    /// <summary>Höchstens so lang (m) darf der Anschluss über Sichtstraßen sein.</summary>
    public const float MaxLength = 600f;

    public static int Apply(Map map, IEnumerable<(IMapItem A, IMapItem B)>? links = null)
    {
        var items = map.MapItems.Values.Where(i => i is Road or Prefab).ToList();
        var byNode = new Dictionary<ulong, List<IMapItem>>();
        IEnumerable<INode> NodesOf(IMapItem it) => it switch
        {
            Road r => new[] { r.Node, r.ForwardNode },
            Prefab p => p.Nodes,
            _ => Array.Empty<INode>(),
        };
        foreach (var it in items)
            foreach (var n in NodesOf(it))
            {
                if (!byNode.TryGetValue(n.Uid, out var l)) byNode[n.Uid] = l = [];
                l.Add(it);
            }
        var extra = new Dictionary<ulong, List<IMapItem>>();
        if (links != null)
            foreach (var (a, b) in links)
            {
                if (!extra.TryGetValue(a.Uid, out var la)) extra[a.Uid] = la = [];
                if (!extra.TryGetValue(b.Uid, out var lb)) extra[b.Uid] = lb = [];
                la.Add(b); lb.Add(a);
            }
        IEnumerable<IMapItem> Next(IMapItem it) =>
            NodesOf(it).SelectMany(n => byNode.GetValueOrDefault(n.Uid) ?? []).Concat(extra.GetValueOrDefault(it.Uid) ?? []).Where(o => o != it);
        bool Secret(IMapItem it) => it switch { Road r => r.Secret && r.ShowInUiMap, Prefab p => p.Secret && p.ShowInUiMap, _ => false };
        bool Hidden(IMapItem it) => it switch { Road r => !r.Secret && !r.ShowInUiMap, Prefab p => !p.Secret && !p.ShowInUiMap, _ => false };
        bool Shown(IMapItem it) => it switch { Road r => !r.Secret && r.ShowInUiMap, Prefab p => !p.Secret && p.ShowInUiMap, _ => false };
        float Len(IMapItem it) => it switch
        {
            Road r => System.Numerics.Vector3.Distance(r.Node.Position, r.ForwardNode.Position),
            _ => 10f,
        };
        var done = new HashSet<ulong>();
        int marked = 0;
        foreach (var s0 in items.Where(Secret))
        {
            if (done.Contains(s0.Uid)) continue;
            // Cluster zusammenhängender Geheimstücke
            var cluster = new List<IMapItem>();
            var q = new Queue<IMapItem>(); q.Enqueue(s0); done.Add(s0.Uid);
            while (q.Count > 0)
            {
                var it = q.Dequeue(); cluster.Add(it);
                foreach (var o in Next(it)) if (Secret(o) && done.Add(o.Uid)) q.Enqueue(o);
            }
            // schon am Kartennetz: nichts zu tun
            bool dbg = Environment.GetEnvironmentVariable("OSM2ETS_SLDBG") is not null;
            if (dbg) Console.Error.WriteLine($"SL cluster {cluster.Count} {string.Join(",", cluster.Select(c => c.Uid.ToString("X")))} next {string.Join(",", cluster.SelectMany(Next).Select(o => o.Uid.ToString("X") + (Shown(o) ? "S" : Hidden(o) ? "H" : "?")))}");
            if (cluster.SelectMany(Next).Any(Shown)) continue;
            // kürzester Weg über Sichtstraßen bis zu einem Stück auf der Karte
            var dist = new Dictionary<ulong, float>(); var prev = new Dictionary<ulong, IMapItem>();
            var pq = new PriorityQueue<IMapItem, float>();
            foreach (var c in cluster) foreach (var o in Next(c)) if (Hidden(o) && Len(o) < dist.GetValueOrDefault(o.Uid, float.MaxValue))
                    { dist[o.Uid] = Len(o); pq.Enqueue(o, Len(o)); }
            IMapItem? hit = null;
            while (pq.TryDequeue(out var it, out var d))
            {
                if (d > dist.GetValueOrDefault(it.Uid, float.MaxValue) || d > MaxLength) continue;
                if (Next(it).Any(Shown)) { hit = it; break; }
                foreach (var o in Next(it))
                {
                    if (!Hidden(o)) continue;
                    float nd = d + Len(o);
                    if (nd < dist.GetValueOrDefault(o.Uid, float.MaxValue)) { dist[o.Uid] = nd; prev[o.Uid] = it; pq.Enqueue(o, nd); }
                }
            }
            for (var it = hit; it != null; it = prev.GetValueOrDefault(it.Uid))
            {
                switch (it) { case Road r: r.Secret = true; r.ShowInUiMap = true; r.GpsAvoid = false; break; case Prefab p: p.Secret = true; p.ShowInUiMap = true; break; }
                marked++;
            }
        }
        return marked;
    }
}
