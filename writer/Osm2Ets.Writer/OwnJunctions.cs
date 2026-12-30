// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;
using TruckLib.Models.Ppd;
using Mesh = Osm2Ets.Writer.HeightSignModel.Mesh;

namespace Osm2Ets.Writer;

/// <summary>
/// Eigene Kreuzungs-Prefabs nach dem Verlauf der Straßen. Die Kreuzungen des Spiels haben rechtwinklige, gerade Arme; treffen sich die Straßen anders, mussten
/// sie davor zu deren Knoten hinüberschwenken (im Testgebiet lagen diese an 172 Kreuzungen über 2 m neben ihrer Straße, an 245 war ein Arm über 10° verdreht). Passt das Prefab des Spiels nicht
/// (<see cref="MostOff"/>, <see cref="MostDeg"/>), entsteht hier eins, dessen Arme genau auf den Straßen liegen: Form <see cref="OwnShape"/>, Fahrspuren
/// <see cref="OwnLanes"/>, Aussehen über Verweise auf Materialien des Spiels. Aus: OSM2ETS_NO_OWN_JUNCTIONS=1.
/// </summary>
internal static class OwnJunctions
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_OWN_JUNCTIONS") != "1";
    /// <summary>So weit (m) darf ein Knoten des Spiel-Prefabs neben der Straße liegen, um so viel Grad darf sein Arm von ihrer Richtung abweichen.</summary>
    public const float MostOff = 0.75f, MostDeg = 5f;
    /// <summary>So viel Grad darf die Richtung der Straße auf den ersten 40 m von der des Arms abweichen; darüber führte sie der Anschluss an das Spiel-Prefab in
    /// einem weiten Bogen quer über ihre Ecken.</summary>
    public const float MostAway = 15f;
    /// <summary>So viel Straße (m) bleibt zwischen zwei Prefabs; notfalls so viel.</summary>
    public const float Rest = 5f, LeastRest = 2f;

    /// <summary>Eine Kreuzung, die ein eigenes Prefab bekommt.</summary>
    internal sealed class Site
    {
        public required Junctions.Plan P; public required OwnShape.Kind[] Kinds; public OwnShape? Shape; public string Name = "", Why = "";
        internal (float Full, float Least)[]? Need;
        /// <summary>Warum das Prefab des Spiels nicht passt: Abstand (m) und Winkel (Grad) seiner Arme.</summary>
        public float Off, Deg;
        public Vector2 Centre; public bool[] Walk = []; public PrefabDescriptor Ppd = new();
        /// <summary>Je Knoten die Variante (Linien) der Straße davor.</summary>
        public string?[] Lines = [];
        /// <summary>Bis so weit (m) von der Kreuzung gilt der Straßentyp des Stücks dahinter.</summary>
        public Dictionary<RoadEntry, float> Over = [];
        /// <summary>Reihenfolge der Arme, wie sie für das Prefab des Spiels war (durchgehend 0 und 1).</summary>
        (Junctions.Arm[] Arms, OwnShape.Kind[] Kinds)? was;
        public void Order(int[] order) { was ??= (P.Arms, Kinds); (P.Arms, Kinds, Need) = ([.. order.Select(i => P.Arms[i])], [.. order.Select(i => Kinds[i])], null); }
        public void Restore() { if (was is { } w) (P.Arms, Kinds, Need) = (w.Arms, w.Kinds, null); }
    }
    internal static readonly Dictionary<Junctions.Plan, Site> Sites = [];
    /// <summary>Kreuzungen, die noch auf ihr eigenes Prefab warten.</summary>
    static readonly Dictionary<long, Site> Waiting = [];
    internal static void Wait(Site s) => Waiting[s.P.OsmNode] = s;
    public static void Reset() { Sites.Clear(); Waiting.Clear(); Rails = []; }

    public static bool Is(Junctions.Def d) => d.Prefab.Unit.StartsWith("o2_");
    static readonly string[] Debug = (Environment.GetEnvironmentVariable("OSM2ETS_OWNDBG") ?? "").Split(',');
    static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);
    static Vector2 V(Vector3 p) => new(p.X, p.Z);
    static Vector2 Left(Vector2 d) => new(d.Y, -d.X);

    // ---- Einmündungen, die an ihrer Stelle bleiben -------------------------------------------------------------------

    /// <summary>Knoten, an denen Feldwege für die geraden, rechtwinkligen Arme der Spiel-Prefabs verlegt würden (bis 60 m die Straße entlang gerückt, auf den letzten 25 m
    /// quer herangeführt) oder gar kein Prefab bekämen. Passt ein eigenes auf ihren Verlauf, bleibt er, und sie bekommen es. Aus: OSM2ETS_NO_KEEP=1.</summary>
    public static readonly HashSet<long> Kept = [];
    static Func<RunEntry, string>? runType; static Interchanges.PpdSource? source;
    /// <summary>Vor den Schritten aufrufen, die Feldwege für Prefabs des Spiels verlegen.</summary>
    public static void Prepare(Func<RunEntry, string> typeOf, Interchanges.PpdSource src) { Kept.Clear(); source = src; runType = Enabled && OwnTees.Enabled && Environment.GetEnvironmentVariable("OSM2ETS_NO_KEEP") != "1" && (OwnTees.Materials is not null || OwnTees.Load(src)) ? typeOf : null; }

    /// <summary>Bleibt die Einmündung mit diesen Armen, wo und wie sie ist? Ja, wenn ein eigenes Prefab auf ihre Straßen passt; ihre Feldwege zählen dann als Arme.</summary>
    public static bool Keeps(List<RoadEntry> roads, IReadOnlyCollection<(RoadEntry R, bool AtStart)> l)
    {
        if (runType is null || l.Count is not (3 or 4) || l.Any(e => e.R.Closed || e.R.Points.Count < 2) || l.Select(e => (e.AtStart ? e.R.Start : e.R.End)?.OsmNode).Distinct().ToList() is not [long node]) return false;
        if (Kept.Contains(node)) return true; if (!l.Any(e => Junctions.IsDirtTrack(Run(e))) || PlanOf(node, l) is not { } p || Candidate(p, runType, source!, []) is not { } o) return false;
        // Platz je Arm: bis kurz vor die nächste Kreuzung mit deren Ecken
        var room = p.Arms.Select((a, i) => Ground(a.Road) - ((Junctions.StartsAt(a.Road, p.Anchor) ? a.Road.End : a.Road.Start) is { Kind: "node", OsmNode: long far } && roads.Sum(r => (r.Start is { Kind: "node" } x && x.OsmNode == far ? 1 : 0) + (r.End is { Kind: "node" } y && y.OsmNode == far ? 1 : 0)) > 2 ? o.Kinds[i].Half + 2.5f : LeastRest)).ToArray();
        if (Make(o, room, 2, out var no, out _) is not { } s) { if (Debug.Contains("keep")) Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"KEEP {node} ({p.Anchor.X:0}, {p.Anchor.Z:0}) {no}: {string.Join(" ", p.Arms.Select((a, i) => $"{a.Road.Id} {o.Kinds[i].Half} {room[i]:0.0}"))}")); return false; } for (int i = 0; i < p.Arms.Length; i++) { var b = ArmOf(s, o, i); b.A = b.Need; } if (s.Close() is not null) return false;
        foreach (var e in l.Where(e => Junctions.IsDirtTrack(Run(e)))) { var run = Run(e); run.FieldArm = true; Junctions.FieldRuns.Add(run); Junctions.FieldArms.Add(e.R); }
        return Kept.Add(node);
    }
    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];

    /// <summary>Plan für einen Knoten aus <see cref="Kept"/>; null, wenn er keiner ist.</summary>
    public static Junctions.Plan? PlanAt(long node, IReadOnlyCollection<(RoadEntry R, bool AtStart)> l) => Kept.Contains(node) && l.Count is 3 or 4 ? PlanOf(node, l) : null;

    /// <summary>Plan mit der durchgehenden Straße zuerst: das geradeste Paar, Asphalt vor Schotter und breite Straßen vor schmalen, solange sie nicht stark abknicken.</summary>
    static Junctions.Plan? PlanOf(long node, IReadOnlyCollection<(RoadEntry R, bool AtStart)> l)
    {
        var a = l.Select(e => new Junctions.Arm(e.R, Junctions.AwayWithin(e.R, e.AtStart, 12))).ToArray(); var k = l.Select(e => OwnShape.Of(runType!(Run(e)))).ToArray(); if (k.Any(x => x is null) || a.Any(x => x.Away.LengthSquared() < 0.5f)) return null;
        var (i, j) = (from x in Enumerable.Range(0, a.Length) from y in Enumerable.Range(x + 1, a.Length - x - 1) let least = MathF.Min(k[x]!.Half, k[y]!.Half) let dirt = k[x]!.Gravel || k[y]!.Gravel
                      orderby Vector2.Dot(a[x].Away, a[y].Away) - (dirt ? 0 : 0.4f) - (least > 3 ? 0.2f : 0) select (x, y)).First();
        var first = l.First(); return new() { OsmNode = node, Anchor = MapWriter.ToVector(first.AtStart ? first.R.Points[0] : first.R.Points[^1]), Def = l.Count == 3 ? Junctions.TMM : Junctions.XMM, Arms = [a[i], a[j], .. a.Where((_, q) => q != i && q != j)] };
    }

    /// <summary>Feldwege an Knoten, für die es kein Prefab des Spiels gibt; nach allen Schritten, die eins suchen. Rückgabe: Zahl der Knoten.</summary>
    public static int KeepRest(List<RoadEntry> roads)
    {
        int was = Kept.Count; if (runType is null) return 0;
        foreach (var g in roads.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: not null }).GroupBy(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode!.Value).ToList())
            if (!Junctions.FieldTees.Contains(g.Key) && !Junctions.GravelForks.Contains(g.Key) && !Junctions.DirtSides.Contains(g.Key) && !Junctions.DirtCrossings.Contains(g.Key) && !Junctions.DirtThrough.Contains(g.Key))
                Keeps(roads, [.. g.Where(e => !Junctions.IsMinorWay(Run(e)) || Junctions.IsDirtTrack(Run(e)))]);
        return Kept.Count - was;
    }

    // ---- Auswahl -----------------------------------------------------------------------------------------------------

    /// <summary>Welche Kreuzungen eigene Prefabs bekommen; sie werden aus <paramref name="pending"/> genommen.</summary>
    public static List<Site> Pick(List<Junctions.Plan> pending, Func<RunEntry, string> typeOf, Interchanges.PpdSource src, List<Vector2> signals)
    {
        Reset(); var res = new List<Site>(); if (!Enabled || !OwnTees.Enabled || !OwnTees.Load(src)) return res;
        // Straßen zwischen zwei Kreuzungen, auf denen die Arme beider Spiel-Prefabs keinen Platz haben: Eins rückte sonst an das andere heran
        var reach = new Dictionary<RoadEntry, float>(); foreach (var p in pending) for (int i = 0; i < p.Arms.Length; i++) reach[p.Arms[i].Road] = reach.GetValueOrDefault(p.Arms[i].Road, Junctions.MinTail) + Reach(p, i, src);
        foreach (var p in pending.ToList())
        {
            if (Candidate(p, typeOf, src, signals) is not { } s) continue; var k = s.Kinds; (s.Off, s.Deg) = Misfit(p, k, src);
            bool change = Enumerable.Range(0, p.Arms.Length).Any(i => !FitsWidth(p.Def, p.Arms.Length, i, k)), tight = p.Arms.Any(a => Junctions.OtherEndPending(a.Road, p.Anchor) && Ground(a.Road) < reach[a.Road]);
            if (s.Off <= MostOff && s.Deg <= MostDeg && !change && !tight && !Kept.Contains(p.OsmNode)) continue;
            Widest(s); res.Add(s); Wait(s); pending.Remove(p);
        }
        return res;
    }

    /// <summary>So weit (m) reicht der Arm des Spiel-Prefabs von der Mitte der Kreuzung.</summary>
    static float Reach(Junctions.Plan p, int i, Interchanges.PpdSource src)
    {
        if (!Known.Contains(p.Def.Prefab.Unit)) return 0; var local = Junctions.LocalNodes(p.Def, src); var c = (local[p.Def.Through[0]] + local[p.Def.Through[1]]) / 2;
        return Vector2.Distance(V(local[i < 2 ? p.Def.Through[i] : p.Def.Side[Math.Min(i - 2, p.Def.Side.Length - 1)]]), V(c));
    }

    /// <summary>Eine breite Straße, die in schmale übergeht, ist die durchgehende, wenn eine von ihnen sie etwa geradeaus fortsetzt.</summary>
    static void Widest(Site o)
    {
        var k = o.Kinds; int n = k.Length, w = Enumerable.Range(0, n).MaxBy(i => k[i].Half); if (w < 2 || k[w].Half <= k[0].Half || k[w].Half <= k[1].Half) return;
        var dir = o.P.Arms.Select(a => Start(a, o.P.Anchor)).ToArray(); int on = Enumerable.Range(0, n).Where(i => i != w).MinBy(i => Vector2.Dot(dir[i], dir[w])); if (Vector2.Dot(dir[on], dir[w]) > -0.77f) return;
        o.Order([w, on, .. Enumerable.Range(0, n).Where(i => i != w && i != on)]);
    }

    /// <summary>Richtung einer Straße auf den ersten 12 m.</summary>
    static Vector2 Start(Junctions.Arm a, Vector3 anchor) { var l = Course(a.Road, Junctions.StartsAt(a.Road, anchor), 12); return Vector2.Normalize(l.At(MathF.Min(12, l.Length)) - l.At(0)); }

    /// <summary>Kreuzungen, an denen das Prefab des Spiels keinen Platz fand, obwohl es gepasst hätte: auch sie bekommen ein eigenes, dann eben ohne Ampel.</summary>
    public static List<Site> Rescue(List<Junctions.Plan> pending, Func<RunEntry, string> typeOf, Interchanges.PpdSource src)
    {
        var res = new List<Site>(); if (!Enabled || !OwnTees.Enabled || OwnTees.Materials is null) return res;
        foreach (var p in pending.ToList()) if (Candidate(p, typeOf, src, []) is { } s) { res.Add(s); Wait(s); pending.Remove(p); }
        return res;
    }

    /// <summary>Hat das Prefab des Spiels an diesem Arm die Breite und den Belag der Straße? Sonst käme ein Übergang davor.</summary>
    static bool FitsWidth(Junctions.Def d, int arms, int i, OwnShape.Kind[] k)
    {
        if (d == Junctions.GravelT || d == Junctions.GravelX) return true; bool through = i < 2;
        if (d == Junctions.FieldT) return through ? !k[i].Gravel && k[i].Half > 3 : k[i].Gravel;
        bool narrow = d == Junctions.TMM || d == Junctions.XMM || (d == Junctions.TMINIM || d == Junctions.XMINIM) && !through; return !k[i].Gravel && k[i].Half < 3 == narrow;
    }

    static readonly HashSet<string> Known = [.. new[] { Junctions.TR1, Junctions.TENTER, Junctions.TMINIM, Junctions.TMM, Junctions.XR1, Junctions.XMINIM, Junctions.XMM, Junctions.XDIRT, Junctions.GravelT, Junctions.GravelX }.Select(d => d.Prefab.Unit),
        .. Junctions.FieldT is { } f ? new[] { f.Prefab.Unit } : []];

    /// <summary>Kann der Generator die Kreuzung bauen? Gewöhnliche Einmündungen und Kreuzungen aus Landstraßen, schmalen Straßen und Schotterwegen; nicht mit Ampel,
    /// Einbahnstraßen oder einer Straße, die mit beiden Enden an ihr hängt.</summary>
    static Site? Candidate(Junctions.Plan p, Func<RunEntry, string> typeOf, Interchanges.PpdSource src, List<Vector2> signals)
    {
        int n = p.Arms.Length; if (!Known.Contains(p.Def.Prefab.Unit) || p.ForceNodes is not null || n is not (3 or 4) || p.Arms.Select(a => a.Road).Distinct().Count() != n || Junctions.FuelTees.Contains(p.OsmNode)) return null;
        var k = new OwnShape.Kind[n]; var over = new float[n];
        for (int i = 0; i < n; i++)
        {
            var r = p.Arms[i].Road; bool st = Junctions.StartsAt(r, p.Anchor); var run = st ? r.Runs[0] : r.Runs[^1];
            if (run.Oneway || run.Bridge || run.Tunnel || r.Closed || OwnShape.Of(typeOf(run)) is not { } kind) return null; k[i] = kind;
            // Wechselt die Straße gleich dahinter Breite oder Belag, reicht der Platz für einen Übergang nicht: Dann beginnt sie so schon an der Kreuzung
            float s = 0;
            foreach (var x in st ? r.Runs : Enumerable.Reverse(r.Runs))
            {
                if (x.Oneway || x.Bridge || x.Tunnel || OwnShape.Of(typeOf(x)) is not { } then) break;
                if (then != k[i]) { if (s > Usual + (then.Half != k[i].Half ? WideChange : DirtChange)) break; k[i] = then; over[i] = s; }
                for (int j = x.From; j < x.To; j++) s += Vector2.Distance(V(r.Points[j]), V(r.Points[j + 1]));
            }
        }
        if (signals.Any(q => Vector2.Distance(q, V(p.Anchor)) < 32) && src.Get(p.Def.Prefab.PpdPath).Semaphores.Count > 0) return null;
        return new() { P = p, Kinds = k, Over = p.Arms.Select((a, i) => (a.Road, over[i])).ToDictionary(x => x.Road, x => x.Item2) };
    }
    /// <summary>So weit (m) reicht der Arm einer eigenen Kreuzung meist; so viel Straße brauchen dahinter ein Übergang zwischen breit und schmal und einer zwischen
    /// Asphalt und Schotter.</summary>
    const float Usual = 12, WideChange = 18, DirtChange = 11;

    /// <summary>Größter Abstand der Knoten des Spiel-Prefabs von den Straßen und größte Abweichung seiner Arme von ihrer Richtung.</summary>
    internal static (float Off, float Deg) Misfit(Junctions.Plan p, OwnShape.Kind[] kinds, Interchanges.PpdSource src)
    {
        var local = Junctions.LocalNodes(p.Def, src).Select(V).ToArray(); var dir = Junctions.LocalOut(p.Def, src); var c = (local[p.Def.Through[0]] + local[p.Def.Through[1]]) / 2;
        // Seitenarme mit dem Bogen, den sie fahrbar hätten: Biegt der Weg gleich hinter dem geraden Arm scharf ab, gehört der Bogen ins Prefab
        var line = p.Arms.Select((a, i) => Course(a.Road, Junctions.StartsAt(a.Road, p.Anchor), 40) is var c && i > 1 ? OwnShape.Smooth(c, kinds[i].Radius, 0, 20) : c).ToArray(); (float Off, float Deg) best = (99, 180); int n = p.Arms.Length;
        if (n - 2 > p.Def.Side.Length) return best;
        foreach (bool flip in new[] { false, true })
            foreach (bool swap in p.Def.Side.Length > 1 ? new[] { false, true } : [false])
            {
                int[] node = [p.Def.Through[flip ? 1 : 0], p.Def.Through[flip ? 0 : 1], .. (swap ? p.Def.Side.Reverse() : p.Def.Side).Take(n - 2).Select(x => (int)x)];
                // Drehung wie in Junctions.Prepare: nach der durchgehenden Straße, wenn sie gerade durchläuft, sonst nach allen Armen
                float sx = 0, sy = 0; int by = Vector2.Dot(p.Arms[0].Away, p.Arms[1].Away) < -MathF.Cos(Junctions.StraightThroughDeg * MathF.PI / 180) ? 2 : n;
                for (int i = 0; i < by; i++) { float d = Ang(p.Arms[i].Away) - Ang(dir[node[i]]); sx += MathF.Cos(d); sy += MathF.Sin(d); }
                float rot = MathF.Atan2(sy, sx); var (off, deg) = (0f, 0f);
                for (int i = 0; i < n; i++) { var q = V(p.Anchor) + Turn(local[node[i]] - c, rot); var (s, d) = line[i].Near(q); off = MathF.Max(off, d); deg = MathF.Max(deg, MathF.Max(Apart(line[i].Dir(s)), Apart(p.Arms[i].Away) * MostDeg / MostAway)); float Apart(Vector2 v) => MathF.Abs(MathF.IEEERemainder(Ang(v) - Ang(dir[node[i]]) - rot, MathF.Tau)) * 180 / MathF.PI; }
                if (off / MostOff + deg / MostDeg < best.Off / MostOff + best.Deg / MostDeg) best = (off, deg);
            }
        return best;
    }
    static float Ang(Vector2 v) => MathF.Atan2(v.Y, v.X);
    static Vector2 Turn(Vector2 v, float a) => new(v.X * MathF.Cos(a) - v.Y * MathF.Sin(a), v.X * MathF.Sin(a) + v.Y * MathF.Cos(a));

    // ---- Linien ------------------------------------------------------------------------------------------------------

    /// <summary>Verlauf einer Straße von einem Ende aus auf den ersten Metern: die Kurve durch ihre Punkte, wie das Spiel sie legt, alle 1 m.</summary>
    internal static OwnTees.Line Course(RoadEntry r, bool atStart, float reach) => Curve(Ahead(r, atStart, reach), null, null);

    static List<double[]> Ahead(RoadEntry r, bool atStart, float reach)
    {
        var res = new List<double[]>(); float s = 0; int n = r.Points.Count, more = 2;
        for (int i = 0; i < n; i++) { var q = r.Points[atStart ? i : n - 1 - i]; if (res.Count > 0) s += Vector2.Distance(V(res[^1]), V(q)); if (res.Count > 0 && Vector2.Distance(V(res[^1]), V(q)) < 0.05f) continue; res.Add(q); if (s > reach && more-- == 0) break; }
        return res;
    }

    /// <summary>Kurve durch die Punkte; <paramref name="first"/>, <paramref name="last"/>: vorgegebene Richtung am Anfang und am Ende.</summary>
    internal static OwnTees.Line Curve(List<double[]> q, Vector2? first, Vector2? last)
    {
        var p = new List<Vector2> { V(q[0]) }; var y = new List<double> { q[0][1] };
        Vector2 T(int i) => Vector2.Normalize(V(q[Math.Min(i + 1, q.Count - 1)]) - V(q[Math.Max(i - 1, 0)]));
        for (int i = 0; i + 1 < q.Count; i++)
        {
            Vector2 a = V(q[i]), b = V(q[i + 1]); float len = Vector2.Distance(a, b); int n = Math.Max(1, (int)MathF.Round(len));
            // freie Enden laufen aus, statt in Richtung der Sehne zu beginnen
            Vector2 ta = T(i), tb = T(i + 1); if (q.Count > 2) { if (i == 0) ta = Vector2.Normalize(2 * Vector2.Normalize(b - a) - tb); if (i + 2 == q.Count) tb = Vector2.Normalize(2 * Vector2.Normalize(b - a) - ta); }
            if (i == 0) ta = first ?? ta; if (i + 2 == q.Count) tb = last ?? tb;
            for (int k = 1; k <= n; k++) { p.Add(OwnTees.Hermite(a, ta, b, tb, len, (float)k / n)); y.Add(q[i][1] + (q[i + 1][1] - q[i][1]) * k / n); }
        }
        return new(p, y);
    }

    // ---- Bau ---------------------------------------------------------------------------------------------------------

    /// <summary>So viel Straße (m) braucht die wartende Kreuzung am anderen Ende: mit vollen Ecken und mindestens. null: dort wartet keine.</summary>
    static (float Full, float Least)? WantsAt(RoadEntry r, Vector3 anchor) => (Junctions.StartsAt(r, anchor) ? r.End : r.Start) is { Kind: "node", OsmNode: long id } && Waiting.TryGetValue(id, out var o)
        && Array.FindIndex(o.P.Arms, a => a.Road == r) is var i and >= 0 ? Needs(o, i) : null;
    static (float Full, float Least) Needs(Site o, int i)
    {
        if (o.Need is null) { o.Need = new (float, float)[o.P.Arms.Length]; for (int k = 0; k < o.Need.Length; k++) o.Need[k] = (o.Kinds[k].Half + 7, o.Kinds[k].Half + 3); if (Make(o, null, OwnShape.TightCorner, out _, out _) is { } s) for (int k = 0; k < o.Need.Length; k++) { var b = ArmOf(s, o, k); o.Need[k] = (b.Need, Tiny(s, b)); } }
        return o.Need[i];
        // kleinste Ecken: so viel näher rückt der Knoten
        static float Tiny(OwnShape s, OwnShape.Branch b) => b == s.A ? s.Sides.Max(d => s.Mid - d.Back.M) + OwnShape.TightCorner + OwnShape.TightBeyond : b == s.B ? s.Sides.Max(d => d.Fore.M - s.Mid) + OwnShape.TightCorner + OwnShape.TightBeyond
            : MathF.Max(b.Back.D, b.Fore.D) + OwnShape.TightCorner + OwnShape.TightBeyond;
    }
    /// <summary>Platz (m), den ein wartendes eigenes Prefab am anderen Ende der Straße mindestens braucht (0: dort wartet keins).</summary>
    public static float Wants(RoadEntry r, Vector3 anchor) => Waiting.Count == 0 || WantsAt(r, anchor) is not { } w ? 0 : (w.Full + w.Least) / 2;

    /// <summary>Stellen, an denen ein Gleis eine Straße in ihrer Höhe kreuzt (stillgelegt: letzter Wert); halbe Länge der Bahnübergänge des Spiels (m).</summary>
    public static List<(RoadEntry Road, Vector2 At, bool Old)> Rails = []; const float CrossingHalf = 7.5f;

    static OwnShape.Branch ArmOf(OwnShape s, Site o, int i) => i == 0 ? s.A : i == 1 ? s.B : s.Sides[i - 2];

    /// <summary>Form berechnen; <paramref name="room"/>: Platz je Arm. An einem Arm, der schon an einem Prefab endet, läuft die Linie in dessen Richtung aus.</summary>
    static OwnShape? Make(Site o, float[]? room, float least, out string why, out int tight)
    {
        var p = o.P; const float Reach = OwnShape.Farthest + 12; bool St(int i) => Junctions.StartsAt(p.Arms[i].Road, p.Anchor); tight = -1;
        Vector2? Into(int i) => Junctions.PlacedEnds.TryGetValue(p.Arms[i].Road, out var q) && q.Plan != p && (St(i) ? p.Arms[i].Road.End : p.Arms[i].Road.Start)?.Kind == "prefab" && Ground(p.Arms[i].Road) < Reach ? Vector2.Normalize(V(q.Plan.Inward[q.Plan.NodeOf[q.Arm]])) : null;
        List<double[]> a = Ahead(p.Arms[0].Road, St(0), Reach), b = Ahead(p.Arms[1].Road, St(1), Reach);
        var course = Curve([.. Enumerable.Reverse(a), .. b.Skip(1)], -Into(0), Into(1)); float mid = course.Near(V(a[0])).S;
        var m = OwnShape.Smooth(course, MathF.Min(o.Kinds[0].Radius, o.Kinds[1].Radius), mid - 15, mid + 15); mid = m.Near(V(a[0])).S;
        OwnShape.Branch Arm(int i, OwnTees.Line l) => new() { Line = l, K = o.Kinds[i], Room = room?[i] ?? OwnShape.Farthest };
        var sides = Enumerable.Range(2, p.Arms.Length - 2).Select(i => Arm(i, OwnShape.Smooth(Curve(Ahead(p.Arms[i].Road, St(i), Reach), null, Into(i)), o.Kinds[i].Radius, 0, 20))).ToList();
        // eine Zufahrt oder ein Feldweg an einer Straße mit Gehweg braucht Platz, damit dieser vor ihr durchlaufen kann
        if (Enumerable.Range(0, 2).Any(i => Run((p.Arms[i].Road, St(i))).Sidewalk is "both" or "left" or "right")) for (int i = 2; i < p.Arms.Length; i++) sides[i - 2].Yields = Entry(p.Arms[i].Road, St(i), o.Kinds[i]);
        OwnShape.Branch first = Arm(0, m), second = Arm(1, m); var s = OwnShape.Compute(first, second, sides, m, mid, least, out why, out var where); if (where is not null) tight = where == first ? 0 : where == second ? 1 : 2 + sides.IndexOf(where); return s;
    }

    /// <summary>Prefab berechnen, Straßen kürzen und den Plan füllen. false: passt nicht (<see cref="Site.Why"/>).</summary>
    public static bool Place(Site o, Interchanges.PpdSource src)
    {
        try
        {
            if (Lay(o, src)) return true;
            // mit einer anderen durchgehenden Straße: Eine kurze breite Straße, die als Seitenarm weit über den Rand der schmalen reichen müsste, passt geradeaus
            var (arms, why) = (o.P.Arms, o.Why); int n = arms.Length; var dir = arms.Select(a => Start(a, o.P.Anchor)).ToArray();
            foreach (var (a, b) in (from i in Enumerable.Range(0, n) from j in Enumerable.Range(i + 1, n - i - 1) let d = Vector2.Dot(dir[i], dir[j]) where (i, j) != (0, 1) && d < -0.5f orderby d select (arms[i], arms[j])).ToList())
            {
                int i = Array.IndexOf(o.P.Arms, a), j = Array.IndexOf(o.P.Arms, b); o.Order([i, j, .. Enumerable.Range(0, n).Where(k => k != i && k != j)]); if (Lay(o, src)) return true;
            }
            o.Restore(); o.Why = why; return false;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException) { o.Restore(); o.Why = $"{ex.GetType().Name}: {ex.Message}"; return false; }
    }
    static bool Lay(Site o, Interchanges.PpdSource src)
    {
        var p = o.P; int n = p.Arms.Length; Waiting.Remove(p.OsmNode); var placed = new (Junctions.Plan Plan, int Arm)?[n]; var steps = new float[n][]; string why = "";
        // Platz je Arm: erst mit einem Stück Straße bis zum nächsten Prefab, dann mit einem kürzeren, zuletzt ohne (direkt an dessen Knoten)
        for (int i = 0; i < n; i++)
        {
            var r = p.Arms[i].Road; bool st = Junctions.StartsAt(r, p.Anchor); float full = Ground(r), bridge = Junctions.DistToBridge(r, st); var l = new List<float>();
            if (Junctions.PlacedEnds.TryGetValue(r, out var q) && q.Plan != p && (st ? r.End : r.Start)?.Kind == "prefab")
            {
                placed[i] = q; float trans = Transition(r, st, q); l.Add(full - Rest - trans); if (trans == 0) l.Add(full - LeastRest); if (trans == 0 && Fits(q, o.Kinds[i])) l.Add(full);
            }
            else if (WantsAt(r, p.Anchor) is { } other)
            {
                // zwei eigene Kreuzungen teilen sich das Stück dazwischen, jede so viel, wie sie über das Nötigste hinaus gern hätte
                var mine = Needs(o, i); float Share(float rest) { float spare = full - rest - mine.Least - other.Least; return full - rest >= mine.Full + other.Full ? full - rest - other.Full : mine.Least + (spare > 0 ? spare * (mine.Full - mine.Least) / MathF.Max(mine.Full - mine.Least + other.Full - other.Least, 0.1f) : spare / 2); }
                l.Add(Share(Rest)); l.Add(Share(LeastRest)); l.Add(Share(0));
            }
            else l.Add(full - LeastRest);
            steps[i] = [.. l.Select(x => bridge >= 0 ? MathF.Min(x, bridge - 1) : x)];
            // vor einem Bahnübergang bleibt Platz für dessen Prefab, solange die Ecken dafür nicht zu klein werden
            foreach (var (_, rail, old) in Rails.Where(x => x.Road == r))
                if (Course(r, st, 60).Near(rail) is var (far, off) && off < 3 && far - CrossingHalf - (old ? OldRails.Tail : Junctions.MinTail) is var free && free < steps[i][0] && free > Needs(o, i).Least) steps[i] = [free, .. steps[i]];
        }
        OwnShape? best = null; var take = new int[n];
        foreach (var (least, direct) in new[] { (2f, false), (2f, true), (OwnShape.TightCorner, true) })
        {
            Array.Clear(take);
            while (true)
            {
                best = Make(o, [.. take.Select((k, i) => steps[i][k])], least, out why, out int tight); if (best is not null || tight < 0) break;
                if (take[tight] + 1 >= steps[tight].Length || !direct && placed[tight] is not null && steps[tight][take[tight] + 1] >= Ground(p.Arms[tight].Road) - 0.01f) { why += $" an {p.Arms[tight].Road.Id} ({Ground(p.Arms[tight].Road):0.0} m)"; break; }
                take[tight]++;
            }
            if (best is not null) break;
        }
        if (Debug.Contains(p.OsmNode.ToString(CultureInfo.InvariantCulture))) Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"OWN {p.OsmNode} {why} {string.Join(" | ", Enumerable.Range(0, n).Select(i => $"{p.Arms[i].Road.Id} {o.Kinds[i].Half} L {Ground(p.Arms[i].Road):0.0} braucht {Needs(o, i).Full:0.0}/{Needs(o, i).Least:0.0} drüben {WantsAt(p.Arms[i].Road, p.Anchor)?.Least ?? -1:0.0} Platz {string.Join("/", steps[i].Select(x => x.ToString("0.0", CultureInfo.InvariantCulture)))} genommen {take[i]} -> {(best is null ? -1 : ArmOf(best, o, i).Need):0.0}"))}"));
        if (best is null) { o.Why = why; return false; }
        var touch = Enumerable.Range(0, n).Select(i => placed[i] is not null && steps[i][take[i]] >= Ground(p.Arms[i].Road) - 0.01f).ToArray();
        for (int i = 0; i < n; i++)
        {
            var arm = ArmOf(best, o, i); arm.A = arm.Need; if (!touch[i]) continue;
            var node = V(placed[i]!.Value.Plan.NodePos[placed[i]!.Value.Plan.NodeOf[placed[i]!.Value.Arm]]); arm.A = i == 0 ? best.Mid - best.M.Near(node).S : i == 1 ? best.M.Near(node).S - best.Mid : arm.Line.Near(node).S;
        }
        if (best.Close() is { } bad) { o.Why = bad; return false; }
        o.Shape = best; return Fill(o, src, touch, placed);
    }

    /// <summary>Hat der Arm des Nachbar-Prefabs dieselbe Breite und denselben Belag?</summary>
    static bool Fits((Junctions.Plan Plan, int Arm) q, OwnShape.Kind k) => Sites.TryGetValue(q.Plan, out var o) ? o.Kinds[q.Arm] == k
        : Known.Contains(q.Plan.Def.Prefab.Unit) && q.Arm < q.Plan.Arms.Length && (q.Plan.Def == Junctions.GravelT || q.Plan.Def == Junctions.GravelX ? k.Gravel : !k.Gravel && k.Half < 3 == !Junctions.WideArm(q.Plan.Def, q.Plan.NodeOf[q.Arm]));

    /// <summary>Länge des Übergangs-Prefabs, das am anderen Ende der Straße noch vor das Prefab dort kommt (Schotter an einem Arm aus Asphalt).</summary>
    static float Transition(RoadEntry r, bool st, (Junctions.Plan Plan, int Arm) q) =>
        Junctions.IsDirtTrack(st ? r.Runs[^1] : r.Runs[0]) && !Is(q.Plan.Def) && Junctions.GravelTransition(q.Plan.Def, q.Plan.NodeOf[q.Arm]) is { } t ? t.L : 0;

    static float Ground(RoadEntry r) { float s = 0; for (int i = 1; i < r.Points.Count; i++) s += Vector2.Distance(V(r.Points[i - 1]), V(r.Points[i])); return s; }

    static bool Fill(Site o, Interchanges.PpdSource src, bool[] touch, (Junctions.Plan Plan, int Arm)?[] placed)
    {
        var p = o.P; var s = o.Shape!; int n = p.Arms.Length; var arm = Enumerable.Range(0, n).Select(i => ArmOf(s, o, i)).ToArray(); var pos = Enumerable.Range(0, n).Select(k => OwnLanes.NodePos(s, k)).ToArray(); var inn = Enumerable.Range(0, n).Select(k => OwnLanes.Inward(s, k)).ToArray();
        for (int i = 0; i < n; i++) if (touch[i])
            {
                // Knoten genau auf dem des Nachbarn, Richtung entgegengesetzt
                var q = placed[i]!.Value; int k = q.Plan.NodeOf[q.Arm]; if (Vector2.Distance(V(q.Plan.NodePos[k]), pos[arm[i].Node]) > 0.6f || Vector2.Dot(V(q.Plan.Inward[k]), -inn[arm[i].Node]) < 0.985f) { o.Why = $"Knoten des Nachbarn {q.Plan.OsmNode} liegt anders"; return false; }
                pos[arm[i].Node] = V(q.Plan.NodePos[k]); inn[arm[i].Node] = -Vector2.Normalize(V(q.Plan.Inward[k]));
            }
        // am Ursprungsknoten muss eine Straße mit ihrem Ende anschließen
        int origin = Enumerable.Range(0, n).FirstOrDefault(i => !touch[i] && !Junctions.StartsAt(p.Arms[i].Road, p.Anchor), -1);
        if (origin < 0) origin = Enumerable.Range(0, n).FirstOrDefault(i => !touch[i] && !Junctions.Fixed.Contains(p.Arms[i].Road) && p.Arms[i].Road.Runs.All(x => !x.Oneway), -1);
        if (origin < 0) origin = Enumerable.Range(0, n).FirstOrDefault(i => !touch[i] && Junctions.FreeDirection(p.Arms[i].Road, []), -1);
        if (origin < 0) origin = Enumerable.Range(0, n).FirstOrDefault(i => touch[i] && placed[i]!.Value is var q && q.Plan.Origin != q.Plan.NodeOf[q.Arm], -1);
        if (origin < 0) { o.Why = "alle Arme beginnen am Prefab und lassen sich nicht umdrehen"; return false; }
        o.Name = Name(p.OsmNode); var c = pos.Aggregate(Vector2.Zero, (a, b) => a + b) / n; o.Centre = c; Vector3 L(Vector2 q) => new(q.X - c.X, 0, q.Y - c.Y);
        for (int k = 0; k < n; k++) o.Ppd.Nodes.Add(new ControlNode { Position = L(pos[k]), Direction = new(inn[k].X, 0, inn[k].Y), InputLines = [.. Enumerable.Repeat(-1, 8)], OutputLines = [.. Enumerable.Repeat(-1, 8)] });
        OwnLanes.Write(o.Ppd, s, L); o.Walk = new bool[n]; Edges(o);
        var path = $"/{OwnTees.Folder}/{o.Name}.ppd"; src.Put(path, o.Ppd); var unit = (TruckLib.Token)$"o2_{o.Name}";
        var plain = Interchanges.CalibrateNodes(o.Ppd, unit, Quaternion.Identity); int far = Enumerable.Range(1, n - 1).MaxBy(k => Vector2.Distance(pos[0], pos[k])); Vector3 to = L(pos[far]) - L(pos[0]);
        var turn = Interchanges.YawTo(o.Ppd, unit, plain[far] - plain[0], to); var at = Interchanges.CalibrateNodes(o.Ppd, unit, turn);
        for (int i = 0; i < n; i++) if (Vector3.Distance(at[i] - at[0], L(pos[i]) - L(pos[0])) > 0.05f) throw new InvalidOperationException($"Knoten {i} von {o.Name} liegt falsch");
        // in der Ebene der Straßen, hängt es direkt an einem anderen Prefab, in dessen Ebene
        int hold = Array.FindIndex(touch, x => x); var (slope, y) = hold >= 0 ? (placed[hold]!.Value.Plan.Slope, 0) : Plane(o, arm, pos); if (slope.Length() > 0.002f) (turn, at) = Tilt(o.Ppd, unit, turn, slope); else slope = default;
        Vector3 shift = hold >= 0 ? placed[hold]!.Value is var h ? h.Plan.NodePos[h.Plan.NodeOf[h.Arm]] - at[arm[hold].Node] : default : new(c.X - at.Average(q => q.X), y - at.Average(q => q.Y), c.Y - at.Average(q => q.Z)); var world = at.Select(q => q + shift).ToArray();
        for (int i = 0; i < n; i++) if (touch[i] && Vector3.Distance(world[arm[i].Node], placed[i]!.Value.Plan.NodePos[placed[i]!.Value.Plan.NodeOf[placed[i]!.Value.Arm]]) > 0.08f) { o.Why = "zwei Nachbar-Prefabs in verschiedener Höhe"; return false; }
        p.Def = new(new($"o2_{o.Name}", path, "default", "default"), [(ushort)s.A.Node, (ushort)s.B.Node], [.. s.Sides.Select(d => (ushort)d.Node)]);
        p.NodeOf = [.. arm.Select(a => (ushort)a.Node)]; p.Bend = new float[n]; p.Origin = p.NodeOf[origin]; p.Rotation = turn; p.Position = world[0]; p.NodePos = world; p.Inward = [.. inn.Select(q => new Vector3(q.X, Vector2.Dot(slope, q), q.Y))]; p.Slope = slope; p.SnapArm = -1; p.Direct.Clear();
        for (int i = 0; i < n; i++)
        {
            var r = p.Arms[i].Road; if (touch[i]) { Junctions.Dropped.Add(r); p.Direct[i] = placed[i]!.Value; continue; }
            Junctions.PlacedEnds[r] = (p, i); if (i == origin) { if (Junctions.StartsAt(r, p.Anchor)) Connector.Reverse(r); Junctions.Fixed.Add(r); }
            bool st = Junctions.StartsAt(r, p.Anchor); var a = arm[i]; Cut(r, st, world[p.NodeOf[i]], x => a == s.A ? s.M.At(s.Mid - x) : a == s.B ? s.M.At(s.Mid + x) : a.Line.At(x), a.A, o.Over.GetValueOrDefault(r), -Vector2.Dot(slope, inn[p.NodeOf[i]])); if (st) r.Start = new EndInfo { Kind = "prefab" }; else r.End = new EndInfo { Kind = "prefab" };
        }
        PrefabFootprint.OwnReach[unit] = s.Nodes.Max(b => b.K.Half - b.K.Lane) + 0.2f; Sites[p] = o; return true;
    }

    /// <summary>Größtes Gefälle des Prefabs längs der durchgehenden Straße und quer dazu.</summary>
    const float MostAlong = 0.09f, MostCross = 0.04f;

    /// <summary>
    /// Ebene durch die Höhen der Straßen an den Knoten: längs nach der durchgehenden Straße, quer nach den Seitenarmen. Waagrecht gesetzt lagen am Hang die Knoten bis
    /// über einen Meter neben der Höhe ihrer Straßen, und davor und dahinter wurde es auf wenigen Metern steil. Rückgabe: Gefälle und Höhe im Mittel der Knoten.
    /// </summary>
    static (Vector2 Slope, float Y) Plane(Site o, OwnShape.Branch[] arm, Vector2[] pos)
    {
        int n = arm.Length; var h = new float[n]; for (int i = 0; i < n; i++) { var r = o.P.Arms[i].Road; h[i] = Junctions.HeightAt(r, Junctions.StartsAt(r, o.P.Anchor), arm[i].A); }
        Vector2 At(int i) => pos[arm[i].Node]; var u = At(1) - At(0); float len = u.Length(); u /= len; var q = new Vector2(-u.Y, u.X); float along = Math.Clamp((h[1] - h[0]) / len, -MostAlong, MostAlong), num = 0, den = 0;
        for (int i = 2; i < n; i++) { var d = At(i) - At(0); float side = Vector2.Dot(d, q); num += (h[i] - h[0] - (h[1] - h[0]) / len * Vector2.Dot(d, u)) * side; den += side * side; }
        var slope = u * along + q * (den > 1 ? Math.Clamp(num / den, -MostCross, MostCross) : 0); var c = pos.Aggregate(Vector2.Zero, (a, b) => a + b) / n; var rest = Enumerable.Range(0, n).Select(i => h[i] - Vector2.Dot(slope, At(i) - c)).ToArray(); return (slope, (rest.Max() + rest.Min()) / 2);
    }

    /// <summary>Drehung, die ein waagrecht gesetztes Prefab in die Ebene mit diesem Gefälle kippt, und seine Knoten darin.</summary>
    static (Quaternion Turn, Vector3[] At) Tilt(PrefabDescriptor ppd, TruckLib.Token unit, Quaternion turn, Vector2 slope)
    {
        // Nur die Lage der Knoten zählt hier: TruckLib rechnet Eigendrehung des Modells und Drehung in anderer Reihenfolge als das Spiel (dort erst die Eigendrehung, an 1108
        // gekippten Prefabs der Originalkarte gemessen). Die Drehung der Knoten in der Karte setzt danach PrefabFootprint.FixPitch passend zu ihrer Lage
        var up = Vector3.Normalize(new Vector3(-slope.X, 1, -slope.Y)); var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, up));
        var q = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(axis, -MathF.Acos(Math.Clamp(up.Y, -1, 1))), turn)); var p = Interchanges.CalibrateNodes(ppd, unit, q);
        if (p.Max(v => MathF.Abs(v.Y - p[0].Y - Vector2.Dot(slope, new Vector2(v.X - p[0].X, v.Z - p[0].Z)))) > 0.02f) throw new InvalidOperationException("Neigung nicht bestimmbar"); return (q, p);
    }

    /// <summary>
    /// Straße am Knoten beginnen lassen. Wo ihre Punktfolge dahinter noch einen Knick hat, den das Prefab schon als Bogen begonnen hat (<paramref name="course"/>, Weg
    /// ab der Mitte der Kreuzung), folgt sie erst diesem Bogen, sonst liefe sie zurück zu ihrem alten Punkt. <paramref name="over"/>: bis dahin gilt der Straßentyp des Stücks dahinter,
    /// <paramref name="grade"/>: Gefälle des Prefabs in Richtung der Straße. Die Höhen dahinter werden weich: osm2ets hält die Straßen um eine Kreuzung eben und lässt sie
    /// am Rand dieser Fläche mit einem Knick steigen oder fallen.
    /// </summary>
    internal static void Cut(RoadEntry r, bool atStart, Vector3 node, Func<float, Vector2> course, float from, float over, float grade = 0)
    {
        if (!atStart) Connector.Reverse(r); var p = r.Points.Select(V).ToList(); var at = new float[p.Count]; for (int i = 1; i < p.Count; i++) at[i] = at[i - 1] + Vector2.Distance(p[i - 1], p[i]);
        (float S, float D) Near(Vector2 q, float around)
        {
            float best = float.MaxValue, s = 0;
            for (int i = 0; i + 1 < p.Count; i++) { if (at[i] > around + 15 || at[i + 1] < around - 15) continue; var ab = p[i + 1] - p[i]; float t = Math.Clamp(Vector2.Dot(q - p[i], ab) / MathF.Max(ab.LengthSquared(), 1e-6f), 0, 1), d = Vector2.Distance(q, p[i] + ab * t); if (d < best) (best, s) = (d, at[i] + (at[i + 1] - at[i]) * t); }
            return (s, best);
        }
        int Seg(float s) { int i = 0; while (i + 2 < p.Count && at[i + 1] <= s) i++; return i; } double Height(float s) { int i = Seg(s); return r.Points[i][1] + (r.Points[i + 1][1] - r.Points[i][1]) * Math.Clamp((s - at[i]) / MathF.Max(at[i + 1] - at[i], 1e-5f), 0, 1); }
        RunEntry Run(int seg) => r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? r.Runs[^1];
        // der Lauf, der am Knoten gilt, und sein Ende
        float s0 = Near(V(node), from).S; var first = Run(Seg(MathF.Max(s0, over) + 0.01f)); float stop = at[first.To] - 1.5f, end = s0;
        for (float s = from; s < from + 35; s += 1) if (Near(course(s), s) is var (t, d) && t < stop - 3 && t < at[^1] - 3 && d > 0.12f) end = t;
        // Höhe hinter dem Knoten: der Unterschied zum Prefab läuft aus, Knicke werden über einige Meter gezogen; vor Bauwerken und am anderen Ende bleibt sie
        const float Fade = 15, Wide = 7, Far = 40; float gone = r.Runs.FirstOrDefault(x => (x.Bridge || x.Tunnel) && at[x.From] > s0) is { } built ? at[built.From] - 5 : at[^1]; double off = node.Y - Height(s0);
        double Raw(float s) => s < s0 ? node.Y + grade * (s - s0) : Height(MathF.Min(s, at[^1])) + off * Math.Max(0, 1 - (s - s0) / Fade);
        double Soft(float s) { double sum = 0, w = 0, raw = Raw(s); for (float k = -Wide + 1; k < Wide; k++) { double g = Wide - MathF.Abs(k); sum += g * Raw(s + k); w += g; } return raw + (sum / w - raw) * Math.Clamp(MathF.Min((Far - (s - s0)) / Fade, MathF.Min((s - s0) / 2, (gone - s) / Wide)), 0, 1); }
        List<(double[] P, float S)> l = [([node.X, node.Y, node.Z], s0)]; if (end > s0) for (float s = from + 4; Near(course(s), s).S is var t && t < MathF.Min(end + 4, MathF.Min(stop, at[^1]) - 2.5f); s += 4) { var q = course(s); l.Add(([q.X, Soft(t), q.Y], t)); }
        for (int i = 1; i < p.Count; i++) if (at[i] > l[^1].S + (i == p.Count - 1 ? 0 : LeastRest)) l.Add(([r.Points[i][0], Soft(at[i]), r.Points[i][2]], at[i]));
        if (l.Count < 2) l.Add((r.Points[^1], at[^1]));
        var of = Enumerable.Range(0, l.Count - 1).Select(i => (l[i].S + l[i + 1].S) / 2).Select(s => s < over ? first : Run(Seg(s))).ToList(); var runs = new List<RunEntry>();
        for (int i = 0; i < of.Count; i++) { int j = i; while (j + 1 < of.Count && of[j + 1] == of[i]) j++; runs.Add(of[i].Span(i, j + 1)); i = j; }
        r.Points = [.. l.Select(x => x.P)]; r.Runs = runs; r.LengthM = Interchanges.ArcLengthOf(r); if (!atStart) Connector.Reverse(r);
    }

    /// <summary>Name der Dateien aus der Nummer des OSM-Knotens, damit er in der nächsten Fassung derselbe ist (Prefab-Namen haben höchstens 12 Zeichen).</summary>
    internal static string Name(long node)
    {
        const string D = "0123456789abcdefghijklmnopqrstuvwxyz"; var sb = new StringBuilder(); ulong v = (ulong)Math.Abs(node); do { sb.Insert(0, D[(int)(v % 36)]); v /= 36; } while (v > 0);
        var id = sb.ToString(); return (node < 0 ? "n" : "k") + (id.Length > 8 ? id[^8..] : id);
    }

    // ---- Ränder und Gehwege ------------------------------------------------------------------------------------------

    /// <summary>Geländepunkte je Knoten: Rand der Fahrbahn oder, mit Gehweg, dessen Außenkante.</summary>
    static void Edges(Site o)
    {
        for (int k = 0; k < o.Ppd.Nodes.Count; k++)
        {
            o.Ppd.Nodes[k].TerrainPoints[0] = [.. o.Shape!.Rim(k, o.Walk[k]).Select(q => new TerrainPoint(new(q.P.X - o.Centre.X, q.Up, q.P.Y - o.Centre.Y), Vector3.UnitY))];
        }
    }

    /// <summary>Mündungen von Zufahrten und Feldwegen, über die der Gehweg läuft; solche, an denen der Platz dafür fehlt.</summary>
    public static int WalksOver, WalksRound;
    /// <summary>Ist dieser Seitenarm eine Zufahrt oder ein Feldweg ohne eigenen Gehweg?</summary>
    static bool Entry(Site o, OwnShape.Branch d)
    {
        var a = o.P.Arms[o.Shape!.Sides.IndexOf(d) + 2]; return Entry(a.Road, Junctions.StartsAt(a.Road, o.P.NodePos[d.Node]), d.K);
    }
    static bool Entry(RoadEntry r, bool atStart, OwnShape.Kind k) => (Driveways.Is(r) || k.Gravel || Run((r, atStart)).Highway is "service" or "track") && Run((r, atStart)).Sidewalk is null or "none" or "no" or "";

    /// <summary>Gehwege an den Ecken, an denen eine der beiden Straßen auf dieser Seite einen hat oder ein eigener Gehweg endet. Nach <see cref="Junctions.CutSidewalks"/>.</summary>
    public static int Walks()
    {
        int set = 0; WalksOver = WalksRound = 0;
        foreach (var o in Sites.Values)
        {
            var s = o.Shape!; int n = s.Nodes.Count; var ends = Junctions.SidewalkEnds.GetValueOrDefault(o.P, []);
            for (int k = 0; k < n; k++) if (Junctions.WalkAtCorner(o.P, k) || ends.Any(e => Enumerable.Range(0, n).MinBy(j => s.Border[j].Min(q => Vector2.DistanceSquared(q, e))) == k)) { o.Walk[k] = true; set++; }
            // an Zufahrten und Feldwegen läuft er durch, wenn er auf beiden Seiten der Mündung liegt
            foreach (var d in s.Sides) d.Over = o.Walk[d.Node] && o.Walk[(d.Node + 1) % n] && Entry(o, d) && d.Behind >= OwnShape.WalkWidth;
            WalksOver += s.Sides.Count(d => d.Over); WalksRound += s.Sides.Count(d => !d.Over && o.Walk[d.Node] && o.Walk[(d.Node + 1) % n] && Entry(o, d));
            Edges(o); if (o.Walk.Any(x => x)) PrefabFootprint.OwnReach[$"o2_{o.Name}"] = s.Nodes.Max(b => b.K.Half - b.K.Lane) + OwnShape.WalkWidth + 0.2f;
        }
        return set;
    }

    /// <summary>Liegt der Punkt auf oder höchstens so weit neben einer eigenen Kreuzung?</summary>
    public static bool Covers(Vector2 q, float margin) => Sites.Values.Any(o => Vector2.DistanceSquared(q, o.Centre) < 4 * OwnShape.Farthest * OwnShape.Farthest && Off(o, q) <= margin && !AtTrack(o, q));
    /// <summary>Mündet dieser Arm als Feldweg oder Zufahrt in eine befestigte Straße?</summary>
    public static bool IsTrackArm(Site o, int arm) => arm > 1 && !o.Kinds[0].Gravel && !o.Kinds[1].Gravel && Entry(o, o.Shape!.Sides[arm - 2]);
    /// <summary>Liegt der Punkt neben der Fahrbahn vor der Mündung eines Feldwegs oder einer Zufahrt? Dort läuft ein Gehweg durch.</summary>
    static bool AtTrack(Site o, Vector2 q)
    {
        var s = o.Shape!; if (!Enumerable.Range(2, s.Sides.Count).Any(i => IsTrackArm(o, i))) return false; var (m, off) = s.M.Near(q); if (off < s.Half(m) + Clear) return false;
        float hand = Vector2.Dot(q - s.M.At(m), Left(s.M.Dir(m))); var beside = s.Sides.Where(d => d.Hand * hand > 0).ToList(); return beside.Count > 0 && beside.All(d => Entry(o, d));
    }
    /// <summary>So weit (m) neben der durchgehenden Fahrbahn liegt die Mitte eines Wegs, der über eine Mündung läuft.</summary>
    const float Clear = 1f;
    /// <summary>Die Zufahrt oder der Feldweg, auf deren Fläche im Prefab der Punkt liegt, abseits der durchgehenden Straße.</summary>
    internal static OwnShape.Branch? EntryAt(Site o, Vector2 q, float half)
    {
        var s = o.Shape!; if (Off(o, q) > half || s.M.Near(q) is var (m, off) && off < s.Half(m) + Clear) return null;
        var d = s.Sides.MinBy(x => x.Line.Near(q).D)!; return Entry(o, d) ? d : null;
    }
    /// <summary>Abstand (m) eines Punkts vom Rand einer eigenen Kreuzung, 0 auf ihr.</summary>
    internal static float Off(Site o, Vector2 q) { var r = o.Shape!.Ring; return o.Shape.Inside(q) ? 0 : Enumerable.Range(0, r.Count).Min(i => SegDist(q, r[i], r[(i + 1) % r.Count])); }
    static float SegDist(Vector2 q, Vector2 a, Vector2 b) => Vector2.Distance(q, a + (b - a) * Math.Clamp(Vector2.Dot(q - a, b - a) / MathF.Max((b - a).LengthSquared(), 1e-6f), 0, 1));

    /// <summary>
    /// Ende eines gelösten Feld- oder Fußwegs genau an den Rand der Kreuzung legen: davor verlängern, darin kürzen (<paramref name="gap"/>: Abstand vom Rand).
    /// Schräg ankommend biegt er quer ein, sonst liegt seine ganze Stirnseite am Rand. null: Er führt nicht auf sie zu, false: Er lag schon richtig.
    /// </summary>
    internal static bool? Meet(Site o, RoadEntry r, bool atStart, float half, float gap)
    {
        Vector2 End(int i) => V(atStart ? r.Points[i] : r.Points[^(i + 1)]); Vector2 e = End(0), d = Vector2.Normalize(e - End(1));
        if (gap > 0.5f && gap - Off(o, e + d * 2) < MathF.Min(1, gap)) return null;
        // Schnitt der Mittellinie mit dem Rand: vom Ende aus zurück oder in seiner Richtung weiter
        float at = 0, len = (float)Interchanges.ArcLengthOf(r); Vector2 Back(float s) { for (int i = 0; ; i++) { float l = Vector2.Distance(End(i), End(i + 1)); if (s <= l || i + 2 >= r.Points.Count) return Vector2.Lerp(End(i), End(i + 1), MathF.Min(1, s / MathF.Max(l, 1e-4f))); s -= l; } }
        if (gap <= 0) { while (at < len - 4 && Off(o, Back(at)) <= 0) at += 0.1f; if (at >= len - 4) return null; at = -at; } else while (at < 25 && Off(o, e + d * at) > 0) at += 0.1f;
        if (at >= 25) return null; var q = at < 0 ? Back(-at) : e + d * at; if (at < 0) d = Vector2.Normalize(q - Back(1 - at)); double y = (atStart ? r.Points[0] : r.Points[^1])[1];
        var ring = o.Shape!.Ring; var edge = Enumerable.Range(0, ring.Count).Select(i => (A: ring[i], B: ring[(i + 1) % ring.Count])).MinBy(x => SegDist(q, x.A, x.B)); var u = Vector2.Normalize(edge.B - edge.A); var n = Left(u); if (o.Shape.Inside(q + n * 0.3f)) n = -n;
        float along = MathF.Abs(Vector2.Dot(u, d)), across = MathF.Sqrt(1 - along * along), deep = Junctions.Squares(r, along) ? 0 : half * along / MathF.Max(across, 0.5f);
        if (at < 0 && -at < deep + 0.6f && -at > deep - 0.2f) return false;
        if (at < 0) { Overlaps.CutEnd(r, atStart, -at); y = (atStart ? r.Points[0] : r.Points[^1])[1]; }
        if (Junctions.Squares(r, along)) Junctions.SquareEnd(r, atStart, q - n * 0.1f, n, y); else { q += d * (deep + 0.1f); var p = atStart ? r.Points[0] : r.Points[^1]; (p[0], p[2]) = (q.X, q.Y); }
        r.LengthM = Interchanges.ArcLengthOf(r); Junctions.BlendEnd(r, atStart, HeightAt(o, q) - y); return true;
    }
    /// <summary>Höhe der Fläche einer eigenen Kreuzung an diesem Punkt.</summary>
    static float HeightAt(Site o, Vector2 q) => o.P.NodePos[0].Y + Vector2.Dot(o.P.Slope, q - V(o.P.NodePos[0]));

    /// <summary>Linien der Straßen vor den Knoten merken (nach <see cref="Markings.Apply"/>). Hängt ein Arm direkt an einem anderen Prefab, gelten die der übrigen Arme.</summary>
    public static void Mark(Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        foreach (var o in Sites.Values)
        {
            int n = o.P.Arms.Length; o.Lines = new string?[n];
            for (int i = 0; i < n; i++) if (!o.P.Direct.ContainsKey(i) && styles.TryGetValue(o.P.Arms[i].Road, out var st) && st.Length > 0) o.Lines[o.P.NodeOf[i]] = (Junctions.StartsAt(o.P.Arms[i].Road, o.P.NodePos[o.P.NodeOf[i]]) ? st[0] : st[^1]).Right?.Variant;
            foreach (int i in o.P.Direct.Keys) if (o.Kinds[i].Half > 3) o.Lines[o.P.NodeOf[i]] = Enumerable.Range(0, n).Where(k => !o.P.Direct.ContainsKey(k) && o.Kinds[k] == o.Kinds[i]).Select(k => o.Lines[o.P.NodeOf[k]]).FirstOrDefault(v => v is not null);
        }
    }

    // ---- Modell ------------------------------------------------------------------------------------------------------

    /// <summary>Teile des Modells mit ihren Materialien. <paramref name="lines"/>: Linien je Arm (Variante der Straße davor).</summary>
    internal static List<(Mesh M, string Mat)> Parts(Site o, OwnTees.Look look, string?[] lines)
    {
        var s = o.Shape!; Vector3 At(Vector2 q) => new(q.X - o.Centre.X, 0, q.Y - o.Centre.Y); var res = new List<(Mesh, string)> { (s.Net(At), look.Net) }; var solid = new Mesh { Part = OwnTees.SolidPart }; var walk = new Mesh { Part = "vis" }; var gutter = new Mesh { Part = "vis" };
        static void Merge(Mesh to, Mesh from) { int f = to.V.Count; for (int i = 0; i < from.V.Count; i++) { var (p, n, t) = from.V[i]; to.Add(p, n, t, from.Tint.GetValueOrDefault(i, from.Colour)); } to.I.AddRange(from.I.Select(x => (ushort)(x + f))); }
        for (int k = 0; k < o.Walk.Length; k++) if (o.Walk[k]) { var (w, g, c) = OwnShape.Pavement(s.WalkLine(k).P, s.WalkLine(k).Up, At); Merge(walk, w); Merge(gutter, g); Merge(solid, c); }
        if (solid.V.Count > 0) res.Add((solid, look.Walk));
        var (paved, dirt) = s.Surfaces(At); if (paved is not null) res.Add((paved, look.Asphalt)); if (dirt is not null) res.Add((dirt, look.Dirt)); if (s.DirtEdge(At) is { } rim) res.Add((rim, look.DirtRim));
        if (walk.V.Count > 0) { res.Add((walk, look.Walk)); res.Add((gutter, look.Gutter)); }
        if (Lines(s, lines, At) is { } white) res.Add((white, look.Line)); return res;
    }

    /// <summary>Linien wie auf den Straßen davor: in der Ortschaft nur die Mitte, außerhalb auch die Ränder und eine unterbrochene Linie über jede Einmündung.</summary>
    static Mesh? Lines(OwnShape s, string?[] variant, Func<Vector2, Vector3> at)
    {
        const float Mid = 0.075f, Rim0 = 0.53f, Rim1 = 0.83f; var m = new Mesh { Part = "vis", Colour = 0xFF808080 };
        static bool Centre(string? v) => v is "city_de" or "broken_de" or "single_de" or "warn_de"; static bool Rims(string? v) => v is "broken_de" or "single_de" or "warn_de";
        // Streifen zwischen zwei Abständen links einer Linie, von a bis b
        void Strip(Func<float, float, Vector2> p, float a, float b, float d0, float d1)
        {
            if (b - a < 0.2f) return; int n = Math.Max(1, (int)MathF.Ceiling((b - a) / 1.5f)), f = m.V.Count;
            for (int i = 0; i <= n; i++) { float x = a + (b - a) * i / n; m.Add(at(p(x, d0)) + new Vector3(0, 0.01f, 0), Vector3.UnitY, new(0, (x - a) * OwnTees.LineV)); m.Add(at(p(x, d1)) + new Vector3(0, 0.01f, 0), Vector3.UnitY, new(OwnTees.LineU, (x - a) * OwnTees.LineV)); }
            for (int i = 0; i < n; i++) { int q = f + 2 * i; m.Tri(q, q + 1, q + 3); m.Tri(q, q + 3, q + 2); }
        }
        void Dashes(Func<float, float, Vector2> p, float a, float b, bool rural, float d0, float d1) { float len = rural ? 1.4f : 3, gap = rural ? 0.6f : 3; for (float x = a + 0.3f; x + len <= b + 0.01f; x += len + gap) Strip(p, x, x + len, d0, d1); }
        string? va = variant[s.A.Node], vb = variant[s.B.Node]; Vector2 Main(float x, float d) => s.M.At(x) + Left(s.M.Dir(x)) * d;
        if (Centre(va) || Centre(vb)) { float from = Centre(va) ? s.SA : s.Mid, to = Centre(vb) ? s.SB : s.Mid; Dashes(Main, from, to, Rims(va) || Rims(vb), -Mid, Mid); }
        if (Rims(va) || Rims(vb))
            foreach (int hand in new[] { 1, -1 })
            {
                float lo = Rims(va) ? s.SA : s.Mid, hi = Rims(vb) ? s.SB : s.Mid, x = lo; Vector2 Rim(float q, float d) => s.M.At(q) + Left(s.M.Dir(q)) * hand * (s.Half(q) - d);
                foreach (var d in s.Sides.Where(d => d.Hand == hand).OrderBy(d => d.Back.M))
                {
                    float a = d.Back.M - d.Back.T, b = d.Fore.M + d.Fore.T; if (a > x) Strip(Rim, x, MathF.Min(a, hi), Rim0, Rim1);
                    for (float q = MathF.Max(a, lo) + 0.5f; q + 1 <= MathF.Min(b, hi); q += 1.5f) Strip(Rim, q, q + 1, Rim0, Rim1); x = MathF.Max(x, b);
                }
                if (hi > x) Strip(Rim, x, hi, Rim0, Rim1);
            }
        foreach (var d in s.Sides)
        {
            var v = variant[d.Node]; if (!Centre(v)) continue; Vector2 Side(float x, float q) => d.Line.At(x) + Left(d.Line.Dir(x)) * q; float from = d.Mouth.D + 1;
            Dashes(Side, from, d.A, Rims(v), -Mid, Mid); if (!Rims(v)) continue;
            foreach (bool back in new[] { true, false }) { var c = back ? d.Back : d.Fore; float h = d.Hand * (back ? 1 : -1); Strip((x, q) => Side(x, h * (d.K.Half - q)), c.D + c.T, d.A, Rim0, Rim1); }
            if (!(Rims(va) || Rims(vb))) for (float q = d.Back.M - d.Back.T + 1; q + 1 <= d.Fore.M + d.Fore.T - 1; q += 1.5f) Strip((x, e) => s.M.At(x) + Left(s.M.Dir(x)) * d.Hand * (s.Half(x) - e), q, q + 1, Rim0, Rim1);
        }
        return m.V.Count > 0 ? m : null;
    }

    // ---- Prüfbild ----------------------------------------------------------------------------------------------------

    /// <summary>Alle Stellen als JSON (OSM2ETS_OWNDUMP=Datei), zum Ansehen ohne Karte. Auf stderr: PLAN je gesetzter Kreuzung, JFAIL je gescheiterter, OFFEN je Knoten mit
    /// mindestens drei Straßen ohne Prefab.</summary>
    public static void Dump(string file, IEnumerable<Site> all, List<RoadEntry> roads, List<Junctions.Plan> plans, Dictionary<Junctions.Plan, string> failed)
    {
        static void Say(FormattableString t) => Console.Error.WriteLine(FormattableString.Invariant(t));
        foreach (var p in plans) Say($"PLAN {p.OsmNode} {p.Def.Prefab.Unit} {p.Anchor.X:0} {p.Anchor.Z:0} {string.Join(' ', p.Arms.Select(a => a.Road.Id))}");
        foreach (var (p, why) in failed.Where(x => !plans.Contains(x.Key))) Say($"JFAIL {p.OsmNode} {p.Def.Prefab.Unit} {p.Anchor.X:0} {p.Anchor.Z:0} {why}");
        foreach (var g in roads.Where(r => !Junctions.Dropped.Contains(r)).SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: not null }).GroupBy(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode!.Value).Where(g => g.Count() > 2))
        { var (r, st) = g.First(); var at = r.Points[st ? 0 : ^1]; Say($"OFFEN {g.Key} {at[0]:0} {at[2]:0} {string.Join(' ', g.Select(e => $"{e.R.Id}:{Run(e).Highway}:{Ground(e.R):0}"))}"); }

        static object P(IEnumerable<Vector2> l) => l.Select(q => new[] { MathF.Round(q.X, 2), MathF.Round(q.Y, 2) }).ToArray();
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(all.Select(o => new
        {
            node = o.P.OsmNode, ok = Sites.ContainsKey(o.P), kept = Kept.Contains(o.P.OsmNode), name = o.Name, at = new[] { o.P.Anchor.X, o.P.Anchor.Z }, off = o.Off, deg = o.Deg, why = o.Why, def = o.P.Def.Prefab.Unit, ring = P(o.Shape?.Ring ?? []), centre = new[] { o.Centre.X, o.Centre.Y },
            nodes = P(o.P.NodePos.Select(V)), inward = P(o.P.Inward.Select(V)), kinds = o.Kinds.Select(k => $"{(k.Gravel ? "schotter" : "asphalt")}{k.Half.ToString(CultureInfo.InvariantCulture)}"), direct = o.P.Direct.Keys,
            arms = o.P.Arms.Select(a => new { id = a.Road.Id, pts = P(Ahead(a.Road, Junctions.StartsAt(a.Road, o.P.Anchor), 60).Select(V)) }), lanes = o.Shape is null || o.Name == "" ? [] : OwnLanes.Ways(o.Shape).Select(w => new { i = w.I, j = w.J, turn = w.Turn, pts = P(w.Parts.SelectMany(q => { float l = OwnTees.Bend(q.A, q.Da, q.B, q.Db); return Enumerable.Range(0, 13).Select(k => OwnTees.Hermite(q.A, q.Da, q.B, q.Db, l, k / 12f)); })) }),
        }), new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    }
}
