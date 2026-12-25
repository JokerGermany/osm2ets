// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Getrennte Fahrbahnen einer Landes- oder Kreisstraße, zwischen denen nur eine schmale Insel liegt, dort zu einer Straße zusammenfassen, wo andere
/// Straßen einmünden. In OSM sind es zwei Einbahnstraßen, 6 bis 8 m auseinander, mit einem kurzen Querstück an jeder Kreuzung. Für so eine
/// Kreuzung gibt es kein Prefab (die der SCS-Karte brauchen zwischen den Fahrbahnen 11 m und mehr), sie blieb ohne Verbindung: Man konnte dort nicht
/// abbiegen, Navi und KI-Verkehr auch nicht. Als vierspurige Straße (ger29) bekommt sie eine gewöhnliche Einmündung.
/// An einem Kreisverkehr oder einer Gabelung bleiben die Fahrbahnen getrennt; dazwischen sitzt die Teilung ch_4201a (15 m). Brücken bleiben
/// ebenfalls getrennt (für eine vierspurige gibt es keinen vermessenen Brückenkörper) und werden, wenn die Einmündung dicht dahinter liegt, bis an
/// den Weg darunter gekürzt; die Einmündung rückt dafür ein paar Meter weiter, die Seitenstraße folgt in einem Bogen.
/// Aus: OSM2ETS_NO_TWINMERGE=1.
/// </summary>
public static class TwinMerge
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TWINMERGE") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null;

    /// <summary>Teilung vierspurig ↔ zwei Richtungsfahrbahnen: Knoten 0 hinein, 1 heraus (9,5 m auseinander), 2 die vierspurige Straße.</summary>
    public static readonly Junctions.Def Split = new(new("ch_4201a", "/prefab2/fork_temp/ger/ger_r2_no_offset_fork_straight_tmpl.ppd", "no_lines", "ger_1"), [0, 1], [2]);
    /// <summary>Übergang vierspurig (Knoten 1) ↔ zweispurig (Knoten 0), 77 m.</summary>
    public static readonly Junctions.Def Narrowing = new(new("2i03b", "/prefab2/fork_temp/ger/ger_fork_r2_no_offset_x_r1_short_tmpl.ppd", "no_lines", "ger_1"), [0, 1], []);
    /// <summary>Markierungsteile, die SCS an diesen Modellen einschaltet.</summary>
    public static string[] Parts(Junctions.Def d) => d == Split ? ["_lines"] : d == Narrowing ? ["_single_ger", "_broken_ger"] : [];
    /// <summary>Kurze Einmündung (20 m) in die vierspurige Straße, wo die gewöhnliche (36 m, <see cref="Junctions.TR2"/>) keinen Platz hat.</summary>
    public static readonly Junctions.Def Short = new(new("un_1409t", "/prefab2/cross_temp/un/un_cross_2-2_t_1-1_enter.ppd", "default", "asp_rough_05"), [0, 2], [1]);
    public const float SplitLength = 15f, ShortHalf = 10.1f, WideHalf = 18f;

    /// <summary>Größter Abstand (m) der beiden Linien, kleinste Länge (m) des gemeinsamen Stücks.</summary>
    public const float MaxApart = 9.5f, MinLength = 60f;
    /// <summary>So weit (m) hinter einer Gabelung der einzelnen Fahrbahnen beginnt die Teilung frühestens.</summary>
    public const float Stub = 22f;
    /// <summary>Kreuzungsknoten beider Fahrbahnen, die höchstens so weit (m) versetzt liegen, werden einer.</summary>
    public const float Pair = 12f;
    /// <summary>So weit (m) darf eine Einmündung höchstens rücken; auf dieser Strecke (m) schwingt die Seitenstraße zurück auf ihre Linie.</summary>
    public const float MaxMove = 14f, DragReach = 80f;

    /// <summary>Knoten mit der Teilung und Einmündungen, an denen nur die kurze passt.</summary>
    public static readonly HashSet<long> Splits = [], Tight = [];
    /// <summary>Knoten, an denen das vierspurige Stück in eine zweispurige Straße übergeht.</summary>
    public static readonly HashSet<long> Changes = [];
    static long next;

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
    static bool Candidate(RoadEntry r) => r.Points.Count >= 2 && !r.Closed && r.Runs.All(x => x.Oneway && x.Roundabout != true && x.Highway is "primary" or "secondary" or "tertiary");

    /// <summary>Aufeinanderfolgende Einbahnstraßen einer Richtung als eine Linie.</summary>
    sealed class Chain
    {
        public readonly List<RoadEntry> Roads = []; public readonly List<float> From = [];
        public readonly List<Vector2> Pt = []; readonly List<double> y = []; readonly List<float> arc = []; readonly List<RunEntry> seg = [];
        public float Length => arc[^1];
        public void Add(RoadEntry r)
        {
            Roads.Add(r); From.Add(arc.Count == 0 ? 0 : arc[^1]);
            for (int i = 0; i < r.Points.Count; i++)
            {
                if (i == 0 && Pt.Count > 0) continue;
                if (i > 0) seg.Add(r.Runs.FirstOrDefault(x => x.From <= i - 1 && i - 1 < x.To) ?? r.Runs[^1]);
                arc.Add(Pt.Count == 0 ? 0 : arc[^1] + Vector2.Distance(Pt[^1], P(r.Points[i]))); Pt.Add(P(r.Points[i])); y.Add(r.Points[i][1]);
            }
        }
        int Seg(float s) { int i = 0; while (i + 2 < arc.Count && arc[i + 1] < s) i++; return i; }
        float Part(int i, float s) => arc[i + 1] - arc[i] < 1e-4f ? 0 : Math.Clamp((s - arc[i]) / (arc[i + 1] - arc[i]), 0, 1);
        public Vector2 At(float s) { int i = Seg(s); return Vector2.Lerp(Pt[i], Pt[i + 1], Part(i, s)); }
        public double YAt(float s) { int i = Seg(s); return y[i] + (y[i + 1] - y[i]) * Part(i, s); }
        public Vector2 Dir(float s) { int i = Seg(s); return Vector2.Normalize(Pt[i + 1] - Pt[i]); }
        public RunEntry RunAt(float s) => seg[Seg(s)];
        public (float S, float D) Nearest(Vector2 q)
        {
            (float S, float D) best = (0, float.MaxValue);
            for (int i = 0; i + 1 < Pt.Count; i++)
            {
                var d = Pt[i + 1] - Pt[i]; float l2 = d.LengthSquared(); float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(q - Pt[i], d) / l2, 0, 1); float e = Vector2.Distance(q, Pt[i] + d * t);
                if (e < best.D) best = (arc[i] + t * MathF.Sqrt(l2), e);
            }
            return best;
        }
        /// <summary>Knoten entlang der Kette: Anfang, Übergänge, Ende.</summary>
        public IEnumerable<(float S, long Id)> Nodes()
        {
            if (Roads[0].Start is { Kind: "node", OsmNode: long a }) yield return (0, a);
            for (int i = 0; i < Roads.Count; i++) if (Roads[i].End is { Kind: "node", OsmNode: long b }) yield return (i + 1 < Roads.Count ? From[i + 1] : Length, b);
        }
        public IEnumerable<(float A, float B)> Bridges()
        {
            for (int i = 0; i < seg.Count; i++)
                if (seg[i].Bridge || seg[i].Tunnel) { int j = i; while (j + 1 < seg.Count && (seg[j + 1].Bridge || seg[j + 1].Tunnel)) j++; yield return (arc[i], arc[j + 1]); i = j; }
        }
    }

    static List<Chain> Chains(List<RoadEntry> roads)
    {
        var cand = roads.Where(Candidate).ToList(); var used = new HashSet<RoadEntry>(); var res = new List<Chain>();
        RoadEntry? Next(RoadEntry r) => r.End is not { Kind: "node", OsmNode: long id } ? null
            : cand.Where(o => o != r && !used.Contains(o) && o.Start is { Kind: "node" } s && s.OsmNode == id && Vector2.Dot(Junctions.AwayWithin(o, true, 15), -Junctions.AwayWithin(r, false, 15)) > 0.7f)
                  .OrderByDescending(o => Vector2.Dot(Junctions.AwayWithin(o, true, 15), -Junctions.AwayWithin(r, false, 15))).FirstOrDefault();
        bool HasPrev(RoadEntry r) => r.Start is { Kind: "node", OsmNode: long id } && cand.Any(o => o != r && o.End is { Kind: "node" } e && e.OsmNode == id && Vector2.Dot(Junctions.AwayWithin(r, true, 15), -Junctions.AwayWithin(o, false, 15)) > 0.7f);
        foreach (var r in cand.OrderBy(r => HasPrev(r) ? 1 : 0))
        {
            if (!used.Add(r)) continue;
            var c = new Chain(); c.Add(r);
            for (var q = Next(r); q is not null; q = Next(q)) { used.Add(q); c.Add(q); }
            res.Add(c);
        }
        return res;
    }

    sealed class Stop { public float S; public List<long> Ids = []; public List<(RoadEntry R, bool AtStart)> Roads = []; public bool Fork; public float Move; public long Node; }

    /// <summary>Vor <see cref="OneWayForks.Prepare"/> aufrufen.</summary>
    public static int Apply(List<RoadEntry> roads, List<string> warnings)
    {
        Splits.Clear(); Tight.Clear(); Changes.Clear(); next = -2100000;
        if (!Enabled) return 0;
        var chains = Chains(roads); int n = 0; var gone = new HashSet<Chain>();
        for (int i = 0; i < chains.Count; i++)
            for (int j = 0; j < chains.Count; j++)
                if (i != j && !gone.Contains(chains[i]) && !gone.Contains(chains[j]) && Merge(chains[i], chains[j], roads, warnings)) { gone.Add(chains[i]); gone.Add(chains[j]); n++; }
        return n;
    }

    static bool Merge(Chain a, Chain b, List<RoadEntry> roads, List<string> warnings)
    {
        // längstes Stück, auf dem beide Fahrbahnen dicht nebeneinander in Gegenrichtung laufen
        const float D = 4; float lo = 0, hi = -1, from = -1;
        for (float s = 0; ; s = MathF.Min(s + D, a.Length))
        {
            var (t, d) = b.Nearest(a.At(s)); bool ok = d <= MaxApart && Vector2.Dot(a.Dir(s), b.Dir(t)) < -0.9f;
            if (ok && from < 0) from = s;
            if (from >= 0 && (!ok || s >= a.Length)) { float e = ok ? s : s - D; if (e - from > hi - lo) (lo, hi) = (from, e); from = -1; }
            if (s >= a.Length) break;
        }
        if (hi - lo < MinLength || a.Roads[0].Id.CompareTo(b.Roads[0].Id) > 0) return false;      // jedes Paar nur einmal
        var own = a.Roads.Concat(b.Roads).ToHashSet();
        var ends = roads.Where(r => r.Points.Count >= 2).SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: not null })
            .GroupBy(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode!.Value).ToDictionary(g => g.Key, g => g.ToList());
        // Knoten beider Fahrbahnen, der Länge nach auf der ersten; gegenüberliegende zusammen
        var stops = new List<Stop>();
        foreach (var (s, id) in a.Nodes().Concat(b.Nodes().Select(q => (a.Nearest(b.At(q.S)).S, q.Id))).Where(q => q.Item1 >= lo - 2 && q.Item1 <= hi + 2).OrderBy(q => q.Item1))
        {
            var others = ends.GetValueOrDefault(id, []).Where(e => !own.Contains(e.R)).ToList(); bool fork = others.Any(e => Run(e).Oneway);
            if (stops.FirstOrDefault(q => !q.Fork && !fork && MathF.Abs(q.S - s) <= Pair) is { } same) { if (!same.Ids.Contains(id)) { same.Ids.Add(id); same.S = (same.S * (same.Ids.Count - 1) + s) / same.Ids.Count; same.Roads.AddRange(others); } continue; }
            stops.Add(new() { S = s, Ids = [id], Roads = others, Fork = fork });
        }
        var links = stops.SelectMany(q => q.Roads.Where(e => (e.R.Start?.OsmNode is long x && q.Ids.Contains(x)) && (e.R.End?.OsmNode is long y && q.Ids.Contains(y)))).Select(e => e.R).ToHashSet();
        foreach (var q in stops) { q.Roads.RemoveAll(e => links.Contains(e.R)); q.Node = q.Ids[0]; }
        bool Crossing(Stop q) => !q.Fork && q.Roads.Any(e => !Junctions.IsMinorWay(Run(e)));
        var cross = stops.Where(Crossing).ToList();
        if (cross.Count == 0) return false;
        string Name() => string.Join("+", a.Roads.Take(3).Select(r => r.Id));
        bool No(string why) { if (Debug) Console.Error.WriteLine($"ZWILLING {Name()} / {string.Join("+", b.Roads.Take(3).Select(r => r.Id))} {lo:0}–{hi:0} m: nicht zusammengefasst, {why}"); return false; }
        // Straßen, die unter einer Brücke hindurchführen: wie weit reicht sie mindestens (m auf der ersten Fahrbahn)?
        (float Min, float Max) Under(float s0, float s1)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var c in new[] { a, b })
                for (int i = 0; i + 1 < c.Pt.Count; i++)
                    foreach (var r in roads.Where(r => !own.Contains(r)))
                        for (int k = 0; k + 1 < r.Points.Count; k++)
                            if (Cut(c.Pt[i], c.Pt[i + 1], P(r.Points[k]), P(r.Points[k + 1])) is { } x && a.Nearest(x).S is var s && s >= s0 && s <= s1 && Vector2.Distance(a.At(s), x) < MaxApart + 1)
                            { float w = Overlaps.IsFoot(r.Runs[0]) ? 1.5f : 5f; min = MathF.Min(min, s - w); max = MathF.Max(max, s + w); }
            return (min, max);
        }
        var bridges = a.Bridges().Concat(b.Bridges().Select(q => (A: a.Nearest(b.At(q.B)).S, B: a.Nearest(b.At(q.A)).S))).ToList();
        // Ende: gemeinsamer Knoten mit einer Straße in beide Richtungen, Kartenrand oder Teilung
        bool SharedStart = a.Roads[0].Start?.OsmNode is long i0 && b.Roads[^1].End?.OsmNode == i0 && cross.Any(q => q.Ids.Contains(i0));
        bool SharedEnd = a.Roads[^1].End?.OsmNode is long i1 && b.Roads[0].Start?.OsmNode == i1 && cross.Any(q => q.Ids.Contains(i1));
        bool Loose(RoadEntry r, bool atStart) => (atStart ? r.Start : r.End) is not { Kind: "node", OsmNode: long id } || ends.GetValueOrDefault(id, []).Count < 2;
        // … nur, wenn bis zur ersten Kreuzung keine Gabelung mehr liegt
        bool deadStart = !SharedStart && !stops.Any(q => q.Fork && q.S <= cross[0].S) && (lo < 6 && Loose(a.Roads[0], true) || Loose(b.Roads[^1], false) && a.Nearest(b.At(b.Length)).S > lo - 6 && a.Nearest(b.At(b.Length)).S < cross[0].S);
        bool deadEnd = !SharedEnd && !stops.Any(q => q.Fork && q.S >= cross[^1].S) && (a.Length - hi < 6 && Loose(a.Roads[^1], false) || Loose(b.Roads[0], true) && a.Nearest(b.At(0)).S < hi + 6 && a.Nearest(b.At(0)).S > cross[^1].S);
        bool splitStart = !SharedStart && !deadStart, splitEnd = !SharedEnd && !deadEnd;
        float s0 = SharedStart ? 0 : lo, s1 = SharedEnd ? a.Length : hi;
        var cutBridges = new List<(float From, float To)>();                                       // stehen bleibende Brücken: neue Enden
        if (splitStart)
        {
            var first = cross.First(q => !SharedEnd || q != cross[^1] || cross.Count == 1);
            foreach (var f in stops.Where(q => q.Fork && q.S <= first.S)) s0 = MathF.Max(s0, f.S + Stub);
            foreach (var g in bridges.Where(g => g.B > s0 && g.A < first.S)) { var (_, x) = Under(g.A, g.B); if (x < g.A) continue; float to = MathF.Min(g.B, x + 1); cutBridges.Add((g.A, to)); s0 = MathF.Max(s0, to + 2.5f); }
            bool node = SharedEnd && first == cross[^1]; float wide = s0 + SplitLength + WideHalf - first.S, tight = s0 + SplitLength + ShortHalf - first.S;
            if (node) { if (s0 + SplitLength + 10 > first.S) return No("kein Platz für die Teilung"); }
            else if (wide <= 3) { first.Move = MathF.Max(0, wide); if (wide is > -8 and < 0) s0 -= wide; }
            else if (tight <= MaxMove) { first.Move = MathF.Max(0, tight); if (tight < 0) s0 -= tight; Tight.Add(first.Node); }
            else return No($"Einmündung müsste {tight:0} m weiterrücken");
        }
        if (splitEnd)
        {
            var last = cross.Last(q => !SharedStart || q != cross[0] || cross.Count == 1);
            foreach (var f in stops.Where(q => q.Fork && q.S >= last.S)) s1 = MathF.Min(s1, f.S - Stub);
            foreach (var g in bridges.Where(g => g.A < s1 && g.B > last.S)) { var (x, _) = Under(g.A, g.B); if (x > g.B) continue; float to = MathF.Max(g.A, x - 1); cutBridges.Add((to, g.B)); s1 = MathF.Min(s1, to - 2.5f); }
            bool node = SharedStart && last == cross[0]; float wide = last.S - (s1 - SplitLength - WideHalf), tight = last.S - (s1 - SplitLength - ShortHalf);
            if (node) { if (s1 - SplitLength - 10 < last.S) return No("kein Platz für die Teilung"); }
            else if (last.Move > 0 && wide > 0) return No("zwei Teilungen an einer Einmündung");
            else if (wide <= 3) { last.Move = -MathF.Max(0, wide); if (wide is > -8 and < 0) s1 += wide; }
            else if (tight <= MaxMove) { last.Move = -MathF.Max(0, tight); if (tight < 0) s1 += tight; Tight.Add(last.Node); }
            else return No($"Einmündung müsste {tight:0} m weiterrücken");
        }
        if (deadStart) s0 = MathF.Max(lo, a.Nearest(b.At(b.Length)).S); if (deadEnd) s1 = MathF.Min(hi, a.Nearest(b.At(0)).S);
        if (bridges.Any(g => MathF.Min(g.B, s1) - MathF.Max(g.A, s0) > 0.1f && !cutBridges.Any(c => c.To <= s0 + 0.1f && MathF.Abs(c.From - g.A) < 0.1f || c.From >= s1 - 0.1f && MathF.Abs(c.To - g.B) < 0.1f)))
        { foreach (var q in cross) Tight.Remove(q.Node); return No("eine Brücke läge im vierspurigen Stück"); }

        if (Debug) Console.Error.WriteLine(FormattableString.Invariant($"ZWILLING {Name()} {lo:0}–{hi:0} m → {s0:0.0} ({a.At(s0).X:0},{a.At(s0).Y:0}) bis {s1:0.0} ({a.At(s1).X:0},{a.At(s1).Y:0}); ") + string.Join(" ", stops.Select(q => FormattableString.Invariant($"{q.Node}@{q.S:0}{(q.Fork ? "G" : Crossing(q) ? "X" : "")}{q.Move:+0.0;-0.0;}"))) + " Brücken " + string.Join(" ", bridges.Select(g => FormattableString.Invariant($"{g.A:0.0}–{g.B:0.0}"))) + " → " + string.Join(" ", cutBridges.Select(g => FormattableString.Invariant($"{g.From:0.0}–{g.To:0.0}"))));
        // Mittellinie zwischen beiden Fahrbahnen
        (Vector2 P, double Y) Mid(float s) { var p = a.At(s); var t = b.Nearest(p).S; return ((p + b.At(t)) / 2, (a.YAt(s) + b.YAt(t)) / 2); }
        double[] M(float s) { var (p, y) = Mid(s); return [p.X, y, p.Y]; }
        var marks = new List<(float S, EndInfo Info, Stop? At)>();
        EndInfo Node(long id) => new() { Kind = "node", OsmNode = id };
        long split0 = 0, split1 = 0;
        if (splitStart) { split0 = next--; Splits.Add(split0); }
        if (splitEnd) { split1 = next--; Splits.Add(split1); }
        marks.Add((s0, splitStart ? Node(split0) : SharedStart ? Node(a.Roads[0].Start!.OsmNode!.Value) : a.Roads[0].Start ?? new() { Kind = "end" }, SharedStart ? cross[0] : null));
        foreach (var q in stops.Where(q => !q.Fork && q.Roads.Count > 0 && q.S + q.Move > s0 + 5 && q.S + q.Move < s1 - 5)) marks.Add((q.S + q.Move, Node(q.Node), q));
        marks.Add((s1, splitEnd ? Node(split1) : SharedEnd ? Node(a.Roads[^1].End!.OsmNode!.Value) : a.Roads[^1].End ?? new() { Kind = "end" }, SharedEnd ? cross[^1] : null));
        var made = new List<RoadEntry>();
        for (int k = 1; k < marks.Count; k++)
        {
            var (f, fi, _) = marks[k - 1]; var (t, ti, _) = marks[k]; int m = Math.Max(1, (int)MathF.Ceiling((t - f) / 8));
            var pts = Enumerable.Range(0, m + 1).Select(i => M(f + (t - f) * i / m)).ToList();
            if (k == 1 && SharedStart) pts[0] = [.. a.Roads[0].Points[0]]; if (k == marks.Count - 1 && SharedEnd) pts[^1] = [.. a.Roads[^1].Points[^1]];
            var src = a.RunAt((f + t) / 2); var back = b.RunAt(b.Nearest(a.At((f + t) / 2)).S); var run = src.Span(0, m);
            run.Oneway = false; run.Lanes = 4; run.OsmLanes = 4; run.LanesForward = 2; run.LanesBackward = 2; run.Bridge = false; run.Tunnel = false; run.Layer = 0; run.SpeedBackward = back.SpeedForward;
            if (back.Role != MappingConfig.VisibleRole) run.Role = back.Role; run.OsmWays = [.. src.OsmWays.Union(back.OsmWays)];
            var e = new RoadEntry { Id = $"{a.Roads[0].Id}m{k}", Role = run.Role, Start = new() { Kind = fi.Kind, OsmNode = fi.OsmNode }, End = new() { Kind = ti.Kind, OsmNode = ti.OsmNode }, Points = pts, Runs = [run] };
            e.LengthM = Interchanges.ArcLengthOf(e); made.Add(e);
        }
        foreach (var q in new[] { SharedStart ? cross[0] : null, SharedEnd ? cross[^1] : null }) if (q is { Roads.Count: 1 }) Changes.Add(q.Node);
        // einmündende Straßen an die Mitte führen; wo die Einmündung gerückt ist, schwingen sie langsam zurück
        foreach (var (s, _, q) in marks)
            if (q is not null)
            {
                var to = M(s);
                foreach (var e in q.Roads)
                {
                    var was = P(e.R.Points[e.AtStart ? 0 : ^1]); var v = new Vector2((float)to[0], (float)to[2]) - was;
                    if (Junctions.IsMinorWay(Run(e))) { var pt = e.R.Points[e.AtStart ? 0 : ^1]; pt[0] = to[0]; pt[2] = to[2]; }
                    else Drag(e, v, v.Length() < 6 ? 15 : DragReach, ends, own, []);
                    if (e.AtStart) e.R.Start = Node(q.Node); else e.R.End = Node(q.Node);
                    e.R.LengthM = Interchanges.ArcLengthOf(e.R);
                    Plain(e, ends, own);
                }
            }
        // was von den einzelnen Fahrbahnen bleibt: vor und hinter dem vierspurigen Stück
        float bs0 = b.Nearest(a.At(s1)).S, bs1 = b.Nearest(a.At(s0)).S;                               // auf der Gegenfahrbahn von … bis zusammengefasst
        Keep(a, s0, s1, splitStart ? split0 : null, splitEnd ? split1 : null, roads); Keep(b, bs0, bs1, splitEnd ? split1 : null, splitStart ? split0 : null, roads);
        foreach (var c in cutBridges)
        {
            Shorten(a, c.From, c.To); var x = b.Nearest(a.At(c.To)).S; var y = b.Nearest(a.At(c.From)).S; Shorten(b, x, y);
        }
        roads.RemoveAll(links.Contains); roads.AddRange(made);
        warnings.Add($"Info: getrennte Fahrbahnen {Name()} und {string.Join("+", b.Roads.Take(3).Select(r => r.Id))} auf {s1 - s0:0} m zu einer vierspurigen Straße zusammengefasst, {cross.Count} Kreuzungen" +
                     (cross.Any(q => q.Move != 0) ? $" ({string.Join(", ", cross.Where(q => q.Move != 0).Select(q => $"{q.Node} {MathF.Abs(q.Move):0} m gerückt"))})" : ""));
        return true;
    }

    static Vector2? Cut(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        var u = b - a; var v = d - c; float den = u.X * v.Y - u.Y * v.X; if (MathF.Abs(den) < 1e-6f) return null;
        var w = c - a; float t = (w.X * v.Y - w.Y * v.X) / den, s = (w.X * u.Y - w.Y * u.X) / den;
        return t is >= 0 and <= 1 && s is >= 0 and <= 1 ? a + u * t : null;
    }

    /// <summary>Von einer Fahrbahn bleiben die Teile vor <paramref name="s0"/> und hinter <paramref name="s1"/>, wenn dort eine Teilung sitzt.</summary>
    static void Keep(Chain c, float s0, float s1, long? before, long? after, List<RoadEntry> roads)
    {
        for (int i = 0; i < c.Roads.Count; i++)
        {
            var r = c.Roads[i]; float f = c.From[i], t = i + 1 < c.Roads.Count ? c.From[i + 1] : c.Length;
            bool head = before is not null && f < s0 - 1, tail = after is not null && t > s1 + 1;
            if (!head && !tail) { roads.Remove(r); continue; }
            if (head && t <= s0 + 1 || tail && f >= s1 - 1)
            {
                if (head && t > s0 - 1) r.End = new() { Kind = "node", OsmNode = before }; if (tail && f < s1 + 1) r.Start = new() { Kind = "node", OsmNode = after };
                continue;
            }
            if (head && tail)
            {
                // reicht über das ganze Stück: hinteren Teil als eigene Straße
                var q = new RoadEntry { Id = r.Id + "z", Role = r.Role, Chain = r.Chain, Piece = r.Piece, Start = r.Start, End = r.End, Points = [.. r.Points.Select(p => (double[])p.Clone())], Runs = [.. r.Runs.Select(x => x.Span(x.From, x.To))] };
                Overlaps.CutEnd(q, true, s1 - f); q.Start = new() { Kind = "node", OsmNode = after }; q.LengthM = Interchanges.ArcLengthOf(q); roads.Add(q); tail = false;
            }
            if (head) { Overlaps.CutEnd(r, false, t - s0); r.End = new() { Kind = "node", OsmNode = before }; }
            else { Overlaps.CutEnd(r, true, s1 - f); r.Start = new() { Kind = "node", OsmNode = after }; }
            foreach (var x in r.Runs) if (x.Lanes is null or < 2 && r.Runs.Count > 1 && (head ? x == r.Runs[^1] : x == r.Runs[0])) x.Lanes = 2;
            r.LengthM = Interchanges.ArcLengthOf(r);
        }
    }

    /// <summary>Brücken einer Fahrbahn auf dem verbliebenen Stück enden bei <paramref name="s0"/> und <paramref name="s1"/>.</summary>
    static void Shorten(Chain c, float s0, float s1)
    {
        Vector2 p0 = c.At(s0), p1 = c.At(s1);
        foreach (var r in c.Roads.Where(r => r.Points.Count >= 2))
            foreach (var x in r.Runs.Where(x => x.Bridge).ToList())
            {
                float L(int i) { float s = 0; for (int k = 1; k <= i; k++) s += Vector2.Distance(P(r.Points[k - 1]), P(r.Points[k])); return s; }
                (float S, float D) Near(Vector2 q) { (float S, float D) best = (0, 1e9f); for (int k = 1; k < r.Points.Count; k++) { var a = P(r.Points[k - 1]); var d = P(r.Points[k]) - a; float t = Math.Clamp(Vector2.Dot(q - a, d) / MathF.Max(d.LengthSquared(), 1e-6f), 0, 1), e = Vector2.Distance(q, a + d * t); if (e < best.D) best = (L(k - 1) + t * d.Length(), e); } return best; }
                float f = L(x.From), t = L(x.To); var n0 = Near(p0); var n1 = Near(p1);
                float nf = n0.D < 3 ? MathF.Max(f, n0.S) : f, nt = n1.D < 3 ? MathF.Min(t, n1.S) : t;
                if (nt - nf < 1 || nf - f < 0.3f && t - nt < 0.3f) continue;
                int Insert(float s)
                {
                    float acc = 0; for (int k = 1; k < r.Points.Count; k++)
                    {
                        float d = Vector2.Distance(P(r.Points[k - 1]), P(r.Points[k])); if (acc + d < s - 0.05f) { acc += d; continue; }
                        if (s - acc < 0.6f) return k - 1; if (acc + d - s < 0.6f) return k;
                        double u = (s - acc) / d; var a = r.Points[k - 1]; var b = r.Points[k]; r.Points.Insert(k, [a[0] + (b[0] - a[0]) * u, a[1] + (b[1] - a[1]) * u, a[2] + (b[2] - a[2]) * u]);
                        foreach (var y in r.Runs) { if (y.From >= k) y.From++; if (y.To >= k) y.To++; }
                        return k;
                    }
                    return r.Points.Count - 1;
                }
                Insert(nt); int i0 = Insert(nf), i1 = Enumerable.Range(i0 + 1, Math.Max(1, x.To - i0)).MinBy(k => MathF.Abs(L(Math.Min(k, r.Points.Count - 1)) - nt));
                var land = x.Span(i1, x.To); land.Bridge = false; land.Layer = 0; var fore = x.Span(x.From, i0); fore.Bridge = false; fore.Layer = 0;
                int at = r.Runs.IndexOf(x); if (land.To > land.From) r.Runs.Insert(at + 1, land); if (fore.To > fore.From) r.Runs.Insert(at, fore); x.From = i0; x.To = i1;
            }
    }

    /// <summary>Ende einer Straße um <paramref name="v"/> verschieben, weich ausgeglichen über <paramref name="reach"/> m; reicht sie dafür nicht, geht
    /// es an ihrem anderen Knoten in den dort anschließenden Straßen weiter.</summary>
    static void Drag((RoadEntry R, bool AtStart) e, Vector2 v, float reach, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends, HashSet<RoadEntry> own, HashSet<RoadEntry> seen)
    {
        if (!seen.Add(e.R)) return;
        const float span = DragReach; float total = (float)Interchanges.ArcLengthOf(e.R), start = span - reach;
        static float Smooth(float u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }
        var far = e.AtStart ? e.R.End : e.R.Start; bool on = far is { Kind: "node", OsmNode: not null } && ends.GetValueOrDefault(far.OsmNode!.Value, []).Count > 1;
        // reicht die Straße nicht und hängt am anderen Ende nichts, wandert ihr freies Ende mit
        if (v.Length() > 2) Junctions.Densify(e.R, 8);
        float acc = 0; int n = e.R.Points.Count; float w0 = 1 - Smooth(start / span); float last = 1;
        for (int k = 0; k < n; k++)
        {
            int i = e.AtStart ? k : n - 1 - k; var p = e.R.Points[i];
            if (k > 0) acc += Vector2.Distance(P(e.R.Points[e.AtStart ? i - 1 : i + 1]) - v * last * (k > 0 ? 1 : 0), P(p));
            float w = (1 - Smooth((start + acc) / span)) / MathF.Max(w0, 1e-3f); last = w;
            p[0] += v.X * w; p[2] += v.Y * w;
        }
        e.R.LengthM = Interchanges.ArcLengthOf(e.R);
        if (!on || last < 0.02f) return;
        // am anderen Knoten: alle Straßen mitnehmen – die Fortsetzung über den Rest der Strecke, abzweigende ebenso
        foreach (var o in ends[far!.OsmNode!.Value].Where(o => o.R != e.R && !own.Contains(o.R)).ToList()) Drag(o, v * last, MathF.Max(reach - total, 20), ends, own, seen);
    }

    /// <summary>Dreispurige Stücke einer einmündenden Straße (Abbiegespur) bis zu 100 m weit zweispurig: der Arm der Einmündung ist es auch.</summary>
    static void Plain((RoadEntry R, bool AtStart) e, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends, HashSet<RoadEntry> own)
    {
        float acc = 0; var seen = new HashSet<RoadEntry>();
        while (acc < 100 && seen.Add(e.R))
        {
            foreach (var x in e.AtStart ? e.R.Runs : Enumerable.Reverse(e.R.Runs)) { if (x.Oneway || x.Lanes is null or <= 2) return; x.Lanes = 2; x.LanesForward = null; x.LanesBackward = null; }
            acc += (float)Interchanges.ArcLengthOf(e.R);
            if ((e.AtStart ? e.R.End : e.R.Start) is not { Kind: "node", OsmNode: long id }) return;
            var dir = -Junctions.AwayWithin(e.R, !e.AtStart, 10);
            var on = ends.GetValueOrDefault(id, []).Where(o => o.R != e.R && !own.Contains(o.R) && !Run(o).Oneway && Vector2.Dot(Junctions.AwayWithin(o.R, o.AtStart, 10), dir) > 0.7f).ToList();
            if (on.Count == 0) return;
            e = on.MaxBy(o => Run(o).Lanes ?? 0);
        }
    }

    /// <summary>Teilung an einem solchen Knoten, sonst null; wo die vierspurige Straße in eine zweispurige übergeht, der Übergang.</summary>
    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list)
    {
        if (Changes.Contains(node) && list.Count == 2)
        {
            int wide = list.FindIndex(e => Run(e).Lanes is >= 4 && !Run(e).Oneway); if (wide < 0 || Run(list[1 - wide]) is not { Oneway: false, Lanes: null or <= 3 }) return null;
            Junctions.Arm B(int i) => new(list[i].R, Junctions.AwayWithin(list[i].R, list[i].AtStart, 40));
            var at = list[1 - wide].AtStart ? list[1 - wide].R.Points[0] : list[1 - wide].R.Points[^1];
            return new() { OsmNode = node, Anchor = MapWriter.ToVector(at), Def = Narrowing, Arms = [B(1 - wide), B(wide)], ForceNodes = [0, 1] };
        }
        if (!Splits.Contains(node) || list.Count != 3) return null;
        int two = list.FindIndex(e => !Run(e).Oneway), into = list.FindIndex(e => Run(e).Oneway && !e.AtStart), outOf = list.FindIndex(e => Run(e).Oneway && e.AtStart);
        if (two < 0 || into < 0 || outOf < 0) return null;
        Junctions.Arm A(int i) => new(list[i].R, Junctions.AwayWithin(list[i].R, list[i].AtStart, 15));
        var p = list[two].AtStart ? list[two].R.Points[0] : list[two].R.Points[^1];
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(p), Def = Split, Arms = [A(into), A(outOf), A(two)], ForceNodes = [0, 1, 2] };
    }
}
