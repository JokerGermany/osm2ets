// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Schotterwege, deren Abzweig dort, wo er in OSM liegt, kein Prefab bekommt: Der Weg läuft neben der Straße her, zwei Wege
/// zweigen auf derselben Seite ab, oder bis zur nächsten Kreuzung ist zu wenig Platz. Die Einmündung rückt dann die Straße
/// entlang (<see cref="MoveBranch"/>); von dort führt der Weg quer hinaus und in einem Bogen auf seine Linie zurück.
/// Dazu die Einmündung aus einem befestigten und zwei Schotterwegen (<see cref="OnePavedTee"/>).
/// </summary>
public static partial class Junctions
{
    public static bool UseBranchMoves = Environment.GetEnvironmentVariable("OSM2ETS_NO_BRANCH_MOVE") != "1";
    public static bool UsePavedTee = Environment.GetEnvironmentVariable("OSM2ETS_NO_PAVED_T") != "1";
    /// <summary>So weit (m) rückt eine Einmündung höchstens, und so viel des Wegs verläuft höchstens neu.</summary>
    public const float BranchMax = 60f, BranchNew = 80f;
    /// <summary>Seitenarm (m) der Feldweg-Einmündung (<see cref="FieldT"/>) bzw. der kleinen (<see cref="TMM"/>) samt Übergang.</summary>
    public const float FieldArmLength = 11.8f, SmallArmLength = 8.9f + CrossTransMinimLength;
    /// <summary>Abstand (m, Linie zu Linie), den der neu verlaufende Weg von der Straße hält, von der er abzweigt, und von anderen.</summary>
    public const float BranchClear = 8f;
    /// <summary>Radius (m) der Bögen, in denen der Weg auf seine Linie zurückkehrt; etwas über <see cref="GravelRadius"/>.</summary>
    public const float BranchRadius = 9f;
    /// <summary>So viele Meter mehr neuen Weg ist ein Bogen von 57° (1 rad) weniger wert; für einen Weg, der ohnehin neben der Straße herlief,
    /// mehr: Er kommt erst weit hinter der neuen Einmündung auf seine Linie, auf dem Weg dorthin fällt jeder Schlenker auf.</summary>
    public const float BranchTurn = 12f, BranchTurnBeside = 22f;
    /// <summary>Zahl der verlegten Einmündungen: neben der Straße herlaufend, zweiter Weg auf derselben Seite, zu wenig Platz.</summary>
    public static int BranchesParallel, BranchesHung, BranchesRoom;
    /// <summary>Knoten, deren befestigte Arme dicht hinter dem Prefab enge Bögen haben können (<see cref="EaseArms"/>).</summary>
    public static readonly HashSet<long> EaseNodes = [];
    /// <summary>Feldweg-Einmündungen, an denen die Straße gleich dahinter weiter abbiegt: Sie richten sich nach den ersten Metern.</summary>
    public static readonly HashSet<long> NearTees = [];

    static readonly bool BranchDebug = Environment.GetEnvironmentVariable("OSM2ETS_BRANCHDBG") == "1";

    static float FirstRun(RoadEntry r, bool atStart)
    {
        var x = RunAt(r, atStart); double l = 0;
        for (int k = x.From; k < x.To; k++) l += Dist(r.Points[k], r.Points[k + 1]);
        return (float)l;
    }

    /// <summary>So weit (m) ab dem Ende bleibt es bei Asphalt oder Schotter, ohne Brücke, Tunnel und Einbahn.</summary>
    static float SameSurface(RoadEntry r, bool atStart)
    {
        var first = RunAt(r, atStart); double l = 0;
        foreach (var x in (atStart ? r.Runs : Enumerable.Reverse(r.Runs)).TakeWhile(x => IsDirtTrack(x) == IsDirtTrack(first) && !x.Bridge && !x.Tunnel && !x.Oneway))
            for (int k = x.From; k < x.To; k++) l += Dist(r.Points[k], r.Points[k + 1]);
        return (float)l;
    }

    /// <summary>Bleibt die Kreuzung an diesem Ende, wie sie ist, weil ein eigenes Prefab auf sie passt (<see cref="OwnJunctions.Keeps"/>)?</summary>
    static bool KeptAt(List<RoadEntry> roads, (RoadEntry R, bool AtStart) e) => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: long id } && OwnJunctions.Keeps(roads,
        [.. roads.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(x => (x.AtStart ? x.R.Start : x.R.End) is { Kind: "node" } i && i.OsmNode == id && (!IsMinorWay(RunAt(x.R, x.AtStart)) || IsDirtTrack(RunAt(x.R, x.AtStart))))]);

    /// <summary>
    /// Weg <paramref name="t"/> zweigt nicht mehr am gemeinsamen Knoten von <paramref name="m"/> ab, sondern <paramref name="from"/>
    /// bis <paramref name="to"/> m weiter: <paramref name="arm"/> m quer zur Straße hinaus (dort sitzt das Prefab), dann in Bögen mit
    /// <paramref name="radius"/> zurück auf die alte Linie. Gewählt wird die Lage, bei der wenig vom Weg neu verläuft und er wenig hin und her biegt.
    /// Dahinter bleiben <paramref name="mRest"/> m der Straße und <paramref name="tRest"/> m des Wegs. false, wenn nichts passt;
    /// sonst ist <paramref name="m"/> geteilt, <paramref name="node"/> der neue Knoten. Läuft der Weg erst neben der Straße her
    /// (<paramref name="beside"/>), zählt das Stück bis zur neuen Einmündung nicht als neu: Dort übernimmt ihn die Straße.
    /// </summary>
    static bool MoveBranch(List<RoadEntry> roads, (RoadEntry R, bool AtStart) m, (RoadEntry R, bool AtStart) t, float arm, float from, float to, float mRest, float tRest, out long node, bool beside = false, float radius = BranchRadius, bool natural = true)
    {
        node = 0;
        if (natural && KeptAt(roads, m)) return false;
        if (!UseBranchMoves || m.R == t.R || m.R.Closed || t.R.Closed || IsAccess(m.R) || IsAccess(t.R)) return false;
        float ml = (float)Interchanges.ArcLengthOf(m.R), tl = (float)Interchanges.ArcLengthOf(t.R), mOwn = SameSurface(m.R, m.AtStart), tOwn = FirstRun(t.R, t.AtStart);
        to = MathF.Min(to, MathF.Min(mOwn - 5, ml - mRest));
        float rMax = MathF.Min(BranchNew, MathF.Min(tOwn < tl - 0.5f ? tOwn - 1 : tl, tl - tRest));
        var why = new int[5];
        if (BranchDebug) Console.Error.WriteLine($"BRANCH {t.R.Id} an {m.R.Id}: x {from:0}…{to:0} (Straße {ml:0}, eigen {mOwn:0}), neu bis {rMax:0} (Weg {tl:0}, eigen {tOwn:0}), Arm {arm:0.0}");
        if (to < from || rMax < 6) return false;
        // Straßen der Umgebung (die eigene eigens)
        var c0 = PointAlong(m.R, m.AtStart, 0); float reach = to + rMax + 40;
        var segs = new List<(Vector2 A, Vector2 B)>(); var own = new List<(Vector2 A, Vector2 B)>();
        foreach (var o in roads)
            if (o != t.R)
                for (int k = 1; k < o.Points.Count; k++)
                {
                    Vector2 a = P(o.Points[k - 1]), b = P(o.Points[k]);
                    if (SegDist(c0, a, b) < reach) (o == m.R ? own : segs).Add((a, b));
                }
        (float Cost, float X, float R, List<Vector2> Head)? best = null;
        for (float x = from; x <= to; x += 1)
        {
            var p = PointAlong(m.R, m.AtStart, x); Vector2 back = p - PointAlong(m.R, m.AtStart, MathF.Max(0, x - 8)), fwd = PointAlong(m.R, m.AtStart, x + 8) - p;
            if (back.LengthSquared() < 1 || fwd.LengthSquared() < 1) continue;
            back = Vector2.Normalize(back); fwd = Vector2.Normalize(fwd);
            if (Vector2.Dot(back, fwd) < MathF.Cos(10 * MathF.PI / 180)) { why[0]++; continue; }           // die Straße biegt dort ab
            var u = Vector2.Normalize(back + fwd); var n = new Vector2(-u.Y, u.X);
            if (Vector2.Dot(n, PointAlong(t.R, t.AtStart, MathF.Max(x, 12)) - p) < 0) n = -n;   // Seite des Wegs
            var a = p + n * arm;
            for (float r = 5; r <= rMax; r += 0.5f)
            {
                float cost = (beside ? MathF.Max(0, r - x) : r) + 0.25f * x;
                if (best is { } bb && cost >= bb.Cost) break;            // schon ohne die Bögen teurer
                var q = PointAlong(t.R, t.AtStart, r); var d = PointAlong(t.R, t.AtStart, r + 5) - PointAlong(t.R, t.AtStart, MathF.Max(0, r - 1));
                if (Vector2.Distance(a, q) < 6 || d.LengthSquared() < 1) continue;
                if (ArcLine(a, n, q, Vector2.Normalize(d), radius) is not var (pts, turns)) { why[1]++; continue; }
                cost += (beside ? BranchTurnBeside : BranchTurn) * turns;
                if (best is { } b2 && cost >= b2.Cost) continue;
                if (pts.Skip(1).Any(v => own.Any(s => SegDist(v, s.A, s.B) < MathF.Min(BranchClear, arm - 1)))) { why[2]++; continue; }
                bool hit = false;
                for (int k = 0; k < pts.Count && !hit; k++)
                {
                    Vector2 v0 = k == 0 ? p : pts[k - 1], v1 = pts[k];
                    // kreuzt eine Straße oder kommt ihr nahe, wo der Weg selbst weiter weg lag
                    foreach (var (sa, sb) in segs)
                        if (LinesMeet(v0, v1, sa, sb, out _, out _) || k > 0 && SegDist(v1, sa, sb) is var now && now < BranchClear && now < MathF.Min(SegDist(q, sa, sb), SegDist(PointAlong(t.R, t.AtStart, r / 2), sa, sb)) - 0.5f)
                        { hit = true; break; }
                }
                if (hit) { why[3]++; continue; }
                best = (cost, x, r, [p, .. pts]);
                if (BranchDebug) Console.Error.WriteLine($"BRANCH   x {x:0} neu {r:0} Bögen {turns * 180 / MathF.PI:0}° Kosten {cost:0}");
            }
        }
        if (BranchDebug) Console.Error.WriteLine($"BRANCH   {(best is { } z ? $"x {z.X:0}, neu {z.R:0} m" : "nichts passt")}: Straße krumm {why[0]}, zu eng {why[1]}, zu nah an der Straße {why[2]}, anderer Weg im Weg {why[3]}");
        if (best is not { } h) return false;
        long id = synthField--;
        float yp = HeightAt(m.R, m.AtStart, h.X), yq = HeightAt(t.R, t.AtStart, h.R);
        if (!m.AtStart) Connector.Reverse(m.R);
        if (SplitAtArc(m.R, h.X, id) is not { } rest) { if (!m.AtStart) Connector.Reverse(m.R); return false; }
        rest.Id = m.R.Id + "b"; roads.Add(rest);
        if (FieldArms.Contains(m.R)) FieldArms.Add(rest);
        h.Head[0] = P(rest.Points[0]); yp = (float)rest.Points[0][1];
        if (!t.AtStart) Connector.Reverse(t.R);
        ReplaceHead(t.R, h.Head, h.R, yp, yq, id);
        if (!t.AtStart) Connector.Reverse(t.R);
        node = id;
        return true;
    }

    /// <summary>Die ersten <paramref name="r"/> m eines Wegs durch <paramref name="head"/> ersetzen; er beginnt danach am Knoten
    /// <paramref name="node"/>. Den Höhenunterschied der beiden Linien verteilt er auf <see cref="ForkGrade"/>.</summary>
    static void ReplaceHead(RoadEntry t, List<Vector2> head, double r, float yp, float yq, long node)
    {
        int cut = 0; double at = 0;
        while (cut < t.Points.Count - 2 && at + Dist(t.Points[cut], t.Points[cut + 1]) <= r + 1) at += Dist(t.Points[cut], t.Points[++cut]);
        int shift = head.Count - (cut + 1);
        t.Points = [.. head.Select(h => new double[] { h.X, yq, h.Y }), .. t.Points.Skip(cut + 1)];
        foreach (var o in t.Runs) { if (o.From > 0) o.From += shift; o.To += shift; }
        double all = 0; for (int k = 1; k < head.Count; k++) all += Vector2.Distance(head[k - 1], head[k]);
        double blend = Math.Clamp(Math.Abs(yp - yq) / ForkGrade, all, Math.Max(all, Interchanges.ArcLengthOf(t) / 2)), done = 0;
        if (blend > all + 1) InsertPoint(t, blend);
        for (int k = 0; k < t.Points.Count && done < blend; k++)
        {
            var c = t.Points[k]; double left = 1 - done / blend;
            if (k + 1 < t.Points.Count) done += Dist(c, t.Points[k + 1]);
            t.Points[k] = [c[0], c[1] + (yp - yq) * left, c[2]];
        }
        t.Start = new EndInfo { Kind = "node", OsmNode = node };
        t.LengthM = Interchanges.ArcLengthOf(t);
    }

    /// <summary>
    /// Kürzeste Linie aus Bogen – Gerade – Bogen (Radius <paramref name="r"/>), die in <paramref name="a"/> in Richtung <paramref name="u"/>
    /// beginnt und in <paramref name="b"/> in Richtung <paramref name="v"/> endet, als Punkte alle höchstens 30° bzw. an den Enden der
    /// Bögen, und die Summe der Bogenwinkel; null, wenn ein Bogen über 150° nötig wäre.
    /// </summary>
    internal static (List<Vector2> Line, float Turns)? ArcLine(Vector2 a, Vector2 u, Vector2 b, Vector2 v, float r)
    {
        const float step = MathF.PI / 90, most = 150 * MathF.PI / 180;
        static Vector2 Turn(Vector2 d, float w) => new(d.X * MathF.Cos(w) - d.Y * MathF.Sin(w), d.X * MathF.Sin(w) + d.Y * MathF.Cos(w));
        // Versatz eines Bogens mit dem Winkel w (Vorzeichen: Drehsinn), der in Richtung d beginnt
        Vector2 Arc(Vector2 d, float w) { var n = new Vector2(-d.Y, d.X) * MathF.Sign(w); float x = MathF.Abs(w); return r * (MathF.Sin(x) * d + (1 - MathF.Cos(x)) * n); }
        float total = MathF.Atan2(u.X * v.Y - u.Y * v.X, Vector2.Dot(u, v));
        (float Len, float W1, float S, float W2)? best = null;
        for (float w1 = -most; w1 <= most + 1e-3f; w1 += step)
        {
            var d = Turn(u, w1); float w2 = MathF.IEEERemainder(total - w1, 2 * MathF.PI);
            if (MathF.Abs(w2) > most) continue;
            var gap = b - Arc(d, w2) - (a + Arc(u, w1));
            float s = Vector2.Dot(gap, d), off = MathF.Abs(gap.X * d.Y - gap.Y * d.X);
            if (s < -0.05f || off > 0.02f * MathF.Max(s, 0) + 0.3f) continue;      // Gerade muss den zweiten Bogen treffen
            float len = r * (MathF.Abs(w1) + MathF.Abs(w2)) + s;
            if (best is null || len < best.Value.Len) best = (len, w1, s, w2);
        }
        if (best is not { } h) return null;
        var pts = new List<Vector2> { a };
        void Add(Vector2 from, Vector2 d, float w)
        {
            int n = (int)MathF.Ceiling(MathF.Abs(w) / (MathF.PI / 6) - 0.01f);
            for (int k = 1; k <= n; k++) pts.Add(from + Arc(d, w * k / n));
        }
        Add(a, u, h.W1);
        var mid = Turn(u, h.W1); var q = a + Arc(u, h.W1) + mid * MathF.Max(h.S, 0);
        if (h.S > 1.5f) pts.Add(q); else pts[^1] = pts.Count > 1 ? q : pts[^1];
        Add(q, mid, h.W2);
        pts[^1] = b;
        for (int k = pts.Count - 2; k > 0; k--) if (Vector2.Distance(pts[k], pts[k + 1]) < 1.5f) pts.RemoveAt(k);
        return (pts, MathF.Abs(h.W1) + MathF.Abs(h.W2));
    }

    /// <summary>
    /// Zwei Schotterwege zweigen auf derselben Seite von einer durchgehenden Straße ab: vier Arme, aber keine Kreuzung. Der flacher
    /// abzweigende hängt danach am anderen Weg (Gabelung <see cref="GravelT"/> hinter dessen Einmündung); am Knoten bleibt eine Einmündung.
    /// </summary>
    static int HangSameSide(List<RoadEntry> roads)
    {
        NearTees.Clear(); EaseNodes.Clear();
        if (!UseBranchMoves || !UseGravelT || FieldT is null) return 0;
        return MoveAll(roads, (_, l) =>
        {
            if (l.Count != 4 || !Usable(l)) return false;
            var tr = l.Where(e => IsDirtTrack(RunAt(e.R, e.AtStart))).ToList(); var m = l.Where(e => Paved(RunAt(e.R, e.AtStart))).ToList();
            if (tr.Count != 2 || m.Count != 2) return false;
            Vector2 a = AwayWithin(m[0].R, m[0].AtStart, SmallAway), b = AwayWithin(m[1].R, m[1].AtStart, SmallAway);
            if (Vector2.Dot(a, b) > -0.7f) return false;
            var u = Vector2.Normalize(a - b);
            var d = tr.Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToList();
            float s0 = u.X * d[0].Y - u.Y * d[0].X, s1 = u.X * d[1].Y - u.Y * d[1].X;
            if (s0 * s1 <= 0) return false;                                      // auf verschiedenen Seiten: Kreuzung
            int keep = MathF.Abs(s0) >= MathF.Abs(s1) ? 0 : 1;                   // der steilere bleibt an der Straße
            if (!MoveBranch(roads, tr[keep], tr[1 - keep], GravelArm, FieldArmLength + GravelArm, BranchMax, 2 * GravelArm, 2 * GravelArm, out _)) return false;
            return true;
        });
    }

    /// <summary>
    /// Zwei Schotterwege laufen von einem Knoten aus fast nebeneinander her (unter <see cref="FlatFork"/>), und <see cref="Steepen"/> hat keine
    /// Lage gefunden, weil der dritte Weg nicht gegenüberliegt, befestigt ist oder der abzweigende gleich endet. Die Gabelung rückt den Weg
    /// entlang, der den dritten geradeaus fortsetzt; am alten Knoten bleibt eine durchgehende Straße. Ebenso, wo drei schmale befestigte
    /// Straßen (<see cref="Small"/>) so zusammenlaufen: Dort bleibt die Straße durchgehend, nicht der Service-Weg.
    /// </summary>
    static bool MoveFlatFork(List<RoadEntry> roads, long node, List<(RoadEntry R, bool AtStart)> l)
    {
        if (UseBranchMoves && l.Count == 4 && Usable(l) && l.All(e => IsDirtTrack(RunAt(e.R, e.AtStart)))) return MoveFlatFourth(roads, l);
        if (!UseBranchMoves || l.Count != 3 || !Usable(l)) return false;
        var d = l.Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToArray();
        var (i, j) = new[] { (A: 0, B: 1), (A: 0, B: 2), (A: 1, B: 2) }.MaxBy(q => Vector2.Dot(d[q.A], d[q.B]));
        int k = 3 - i - j;
        bool paved = l.All(e => Small(RunAt(e.R, e.AtStart)));
        if (Vector2.Dot(d[i], d[j]) < MathF.Cos(FlatFork * MathF.PI / 180) || !paved && new[] { i, j }.Any(q => !IsDirtTrack(RunAt(l[q].R, l[q].AtStart)))) return false;
        if (OwnJunctions.Keeps(roads, l)) return false;
        var third = RunAt(l[k].R, l[k].AtStart);
        if (!IsDirtTrack(third) && !Paved(third)) return false;
        int trunk = Vector2.Dot(d[i], d[k]) <= Vector2.Dot(d[j], d[k]) ? i : j;
        if (paved && l.Count(e => RunAt(e.R, e.AtStart).Highway == "service") == 1 && third.Highway != "service") trunk = RunAt(l[i].R, l[i].AtStart).Highway == "service" ? j : i;
        int branch = i + j - trunk;
        float Rest((RoadEntry R, bool AtStart) e) => RestBehind(roads, e, paved);
        if (paved)
        {
            // wo der Platz für den Bogen nicht reicht, so eng wie im Prefab selbst
            bool Move(float radius, out long t) => MoveBranch(roads, l[trunk], l[branch], PavedArm, PavedArm + MinTail, BranchMax, Rest(l[trunk]), Rest(l[branch]) - PavedArm, out t, beside: true, radius: radius);
            if (!Move(PavedRadius, out long tee) && !Move(BranchRadius, out tee)) return Straighten(roads, node, l, trunk, branch);
            EaseNodes.Add(tee); JoinAt(roads, node);
            return true;
        }
        // vor der nächsten Einmündung möglichst noch ein Stück Weg, auf dem er Höhe und Richtung ausgleicht
        bool Fork(float more) => MoveBranch(roads, l[trunk], l[branch], GravelArm, GravelArm + MinTail + (IsDirtTrack(third) ? 0 : FieldTransLength), BranchMax, Rest(l[trunk]) + more, Rest(l[branch]), out _, beside: true);
        if (!Fork(ForkLead) && !Fork(0)) return false;
        JoinAt(roads, node);
        return true;
    }

    /// <summary>Vier Schotterwege, von denen zwei flacher als <see cref="FlatFork"/> nebeneinander abgehen: Der, der keinen der anderen geradeaus
    /// fortsetzt, zweigt erst hinter dem Prefab des Knotens ab, dort bleibt eine Einmündung.</summary>
    static bool MoveFlatFourth(List<RoadEntry> roads, List<(RoadEntry R, bool AtStart)> l)
    {
        var d = l.Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToArray();
        var pairs = from a in Enumerable.Range(0, 4) from b in Enumerable.Range(a + 1, 3 - a) select (A: a, B: b);
        var (i, j) = pairs.MaxBy(q => Vector2.Dot(d[q.A], d[q.B]));
        if (Vector2.Dot(d[i], d[j]) < MathF.Cos(FlatFork * MathF.PI / 180)) return false;
        // von zwei fast gleich geraden Wegen ist der längere der durchgehende
        float Straight(int q) => Enumerable.Range(0, 4).Where(o => o != i && o != j).Min(o => Vector2.Dot(d[q], d[o]));
        float si = Straight(i), sj = Straight(j);
        int trunk = MathF.Abs(si - sj) < 0.1f ? l[i].R.LengthM >= l[j].R.LengthM ? i : j : si < sj ? i : j;
        var (m, t) = (l[trunk], l[i + j - trunk]);
        return MoveBranch(roads, m, t, GravelArm, 2 * GravelArm + MinTail, BranchMax, RestBehind(roads, m, false), RestBehind(roads, t, false), out _, beside: true);
    }

    /// <summary>Hinter der Gabelung Platz für ein Prefab am anderen Ende (an befestigten Straßen mit Übergang), an einem offenen Ende
    /// genügt ein kurzes Stück.</summary>
    static float RestBehind(List<RoadEntry> roads, (RoadEntry R, bool AtStart) e, bool paved)
    {
        if ((e.AtStart ? e.R.End : e.R.Start) is not { Kind: "node", OsmNode: long far }) return MinTail;
        var at = roads.Where(o => o != e.R).SelectMany(o => new[] { (R: o, S: true), (R: o, S: false) }).Where(o => (o.S ? o.R.Start : o.R.End) is { Kind: "node" } x && x.OsmNode == far).ToList();
        return at.Count == 0 ? MinTail : paved ? 2 * PavedArm + MinTail : GravelArm + MinTail + (at.Any(o => !IsDirtTrack(RunAt(o.R, o.S))) ? SmallArmLength : GravelArm);
    }

    /// <summary>So viel Weg (m) soll zwischen einer weitergerückten Gabelung und der nächsten Kreuzung mehr bleiben, als die Prefabs brauchen.</summary>
    public const float ForkLead = 12f;
    /// <summary>Arm (m) der kleinen Einmündung (<see cref="TMM"/>), Radius (m) der Bögen dahinter.</summary>
    public const float PavedArm = 9f, PavedRadius = 12f;
    /// <summary>Schmal gebaute befestigte Straße (ger4)?</summary>
    static bool Small(RunEntry x) => x.Narrow || x is { Highway: "service", Oneway: false, Service: null or "driveway" or "alley" } && !(x.Width > 5.5);

    /// <summary>Drei oder vier verschiedene Straßen, am Knoten ohne Einbahn, Brücke und Tunnel?</summary>
    static bool Usable(List<(RoadEntry R, bool AtStart)> l) => l.Select(e => e.R).Distinct().Count() == l.Count
        && l.All(e => !e.R.Closed && RunAt(e.R, e.AtStart) is { Oneway: false, Bridge: false, Tunnel: false });

    /// <summary>Jeden Knoten einmal versuchen; nach jeder Änderung die Enden neu bestimmen, weil Straßen geteilt sind.</summary>
    static int MoveAll(List<RoadEntry> roads, Func<long, List<(RoadEntry R, bool AtStart)>, bool> move)
    {
        int n = 0; var seen = new HashSet<long>();
        while (EndsOf(roads).Any(e => seen.Add(e.Key) && move(e.Key, e.Value))) n++;
        return n;
    }

    /// <summary>
    /// Feldweg, der so flach (unter 15°) abzweigt, dass er neben der Landstraße herläuft: Einmündung an der Seite, neben der er
    /// läuft, weiterrücken. Am alten Knoten bleibt die Straße übrig. Ebenso der vierte Weg einer Einmündung, der flacher als
    /// <see cref="FlatFork"/> neben einem ihrer Arme abgeht: Ohne ihn passt dort wieder ein Prefab.
    /// </summary>
    static int MoveParallel(List<RoadEntry> roads) => !UseBranchMoves || FieldT is null ? 0 : MoveAll(roads, (node, l) =>
    {
        if (l.Count is not (3 or 4) || !Usable(l)) return false;
        var tr = l.Where(e => IsDirtTrack(RunAt(e.R, e.AtStart))).ToList(); var m = l.Where(e => PlainRoad(RunAt(e.R, e.AtStart))).ToList();
        if (l.Count == 4)
        {
            if (tr.Count != 1 || m.Count != 3) return false;
            var dir = AwayWithin(tr[0].R, tr[0].AtStart, SmallAway); var by = m.MaxBy(e => Vector2.Dot(dir, AwayWithin(e.R, e.AtStart, SmallAway)));
            if (Vector2.Dot(dir, AwayWithin(by.R, by.AtStart, SmallAway)) < MathF.Cos(FlatFork * MathF.PI / 180)
                || !MoveBranch(roads, by, tr[0], FieldArmLength, 2 * (float)FieldPairArm + MinTail, BranchMax, 25, 2 * GravelArm, out long off, beside: true)) return false;
            NearTees.Add(off); EaseNodes.Add(off);
            return true;
        }
        if (tr.Count != 1 || m.Count != 2) return false;
        Vector2 a = Away(m[0].R, m[0].AtStart), b = Away(m[1].R, m[1].AtStart), d = AwayWithin(tr[0].R, tr[0].AtStart, FlatBend);
        if (Vector2.Dot(a, b) > -0.7f || MathF.Max(Vector2.Dot(d, a), Vector2.Dot(d, b)) < MathF.Cos(15 * MathF.PI / 180)) return false;
        if (!MoveBranch(roads, Vector2.Dot(d, a) > Vector2.Dot(d, b) ? m[0] : m[1], tr[0], FieldArmLength, 15, BranchMax, 25, 2 * GravelArm, out long tee)) return false;
        NearTees.Add(tee); EaseNodes.Add(tee); JoinAt(roads, node);
        return true;
    });

    /// <summary>
    /// Schotterweg an einer schmalen befestigten Straße, der an seinem Knoten keine Einmündung bekommt, weil ein Arm der Straße zu
    /// kurz ist (die nächste Kreuzung liegt gleich daneben) oder er zu flach abzweigt: an der längeren Seite weiterrücken. Bleiben
    /// am alten Knoten nur die beiden Straßenstücke, werden sie eins.
    /// </summary>
    static int MoveDirtSides(List<RoadEntry> roads) => !UseBranchMoves || !UseGravelT || FieldT is null ? 0 : MoveAll(roads, (node, l) =>
    {
        if (GravelForks.Contains(node) || l.Count != 3 || !Usable(l)) return false;
        var dirt = l.Where(e => IsDirtTrack(RunAt(e.R, e.AtStart))).ToList(); var m = l.Where(e => Paved(RunAt(e.R, e.AtStart)) && (RunAt(e.R, e.AtStart).Lanes is null or <= 2)).ToList();
        if (dirt.Count != 1 || m.Count != 2 || RunAt(dirt[0].R, dirt[0].AtStart).FieldArm || m.All(e => PlainRoad(RunAt(e.R, e.AtStart)))) return false;
        Vector2 a = AwayWithin(m[0].R, m[0].AtStart, 12), b = AwayWithin(m[1].R, m[1].AtStart, 12), d = AwayWithin(dirt[0].R, dirt[0].AtStart, 12);
        if (Vector2.Dot(a, b) > -MathF.Cos(40 * MathF.PI / 180)) return false;
        float l0 = (float)Interchanges.ArcLengthOf(m[0].R), l1 = (float)Interchanges.ArcLengthOf(m[1].R);
        bool flat = MathF.Abs(Vector2.Dot(d, Vector2.Normalize(a - b))) > MathF.Cos((90 - MaxGravelDeg) * MathF.PI / 180);
        if (!flat && MathF.Min(l0, l1) >= 16) return false;
        // flach: an den Arm, neben dem er herläuft; sonst an den längeren
        int k = flat ? Vector2.Dot(d, a) > Vector2.Dot(d, b) ? 0 : 1 : l0 >= l1 ? 0 : 1;
        bool small = m.All(e => RunAt(e.R, e.AtStart).Highway == "service");
        // vor der Einmündung bleibt Platz für ein Prefab am anderen Ende des kurzen Arms (dessen Arm rund 10 m) und ein Reststück
        float half = small ? 8f : 10f, from = MathF.Max(12, 10 + MinTail + half - (k == 0 ? l1 : l0));
        if (!MoveBranch(roads, m[k], dirt[0], small ? SmallArmLength : FieldArmLength, from, BranchMax, half + MinTail, 2 * GravelArm, out long tee)) return false;
        EaseNodes.Add(tee); JoinAt(roads, node);
        return true;
    });

    /// <summary>
    /// Ein befestigter Weg und zwei Schotterwege, und der befestigte ist zu kurz für Gabelung und Übergang (<see cref="GravelEnd"/>):
    /// befestigte Einmündung, auf den Schotterwegen sitzt je ein Übergang. Durchgehend ist das geradere Paar (≥ 140°), der dritte
    /// Weg geht steiler als 35° ab.
    /// </summary>
    static bool OnePavedTee(List<(RoadEntry R, bool AtStart)> l)
    {
        if (!UsePavedTee || !UseGravelT || !UseMinim || l.Count != 3 || l.Select(e => e.R).Distinct().Count() != 3
            || l.Any(e => e.R.Closed || RunAt(e.R, e.AtStart) is { Oneway: true } or { Bridge: true } or { Tunnel: true })) return false;
        var dirt = l.Where(e => IsDirtTrack(RunAt(e.R, e.AtStart))).ToList(); var paved = l.Except(dirt).Where(e => Paved(RunAt(e.R, e.AtStart)) && (RunAt(e.R, e.AtStart).Lanes is null or <= 2)).ToList();
        if (dirt.Count != 2 || paved.Count != 1) return false;
        var d = l.Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToArray();
        var (i, j) = StraightPair(d); var u = Vector2.Normalize(d[i] - d[j]);
        if (Vector2.Dot(d[i], d[j]) > -MathF.Cos(40 * MathF.PI / 180) || MathF.Abs(Vector2.Dot(d[3 - i - j], u)) > MathF.Cos(35 * MathF.PI / 180)) return false;
        if (dirt.Any(e => Interchanges.ArcLengthOf(e.R) < 25 + FieldTransLength) || Interchanges.ArcLengthOf(paved[0].R) < 20) return false;
        foreach (var e in dirt) { var run = RunAt(e.R, e.AtStart); run.FieldArm = true; FieldRuns.Add(run); FieldArms.Add(e.R); }
        return true;
    }

    /// <summary>Engster Radius (m), den ein befestigter Arm an einer versetzten oder kleinen Einmündung dicht dahinter haben soll, so
    /// weit (m) wird er dafür neu gelegt, so weit (m) darf er dabei höchstens neben seiner Linie liegen.</summary>
    public const float EaseRadius = 16f, EaseReach = 45f, EaseShift = 4f;
    public static bool UseEase = Environment.GetEnvironmentVariable("OSM2ETS_NO_EASE") != "1";

    /// <summary>
    /// Befestigte Arme an <see cref="EaseNodes"/>: Biegt die Straße dicht hinter dem Prefab eng hin und her (kurze Verbindung zum
    /// nächsten Prefab, Versatz in OSM, Zufahrt an den Autobahnrand), ersetzt ein Bogen vom Prefab-Knoten in dessen Richtung die
    /// ersten Meter – so weit, dass der engste Radius am größten wird. Nach dem Wegschieben der Straßen aufrufen.
    /// </summary>
    /// <param name="stubs">Nur kurze Wege mit freiem Ende: gesperrte Zufahrten, nachdem sie an den Autobahnrand geführt sind.</param>
    public static int EaseArms(List<RoadEntry> roads, List<Plan> plans, bool stubs = false)
    {
        int n = 0;
        if (!UseEase) return 0;
        var ends = EndsOf(roads);
        foreach (var p in plans.Where(p => EaseNodes.Contains(p.OsmNode) && p.NodePos.Length > 0))
            for (int i = 0; i < p.Arms.Length; i++)
            {
                var r = p.Arms[i].Road; int k = p.NodeOf[i];
                if (i == p.SnapArm || !roads.Contains(r)) continue;
                if (stubs && (r.Start?.Kind is "node" || r.End?.Kind is "node" || r.Start?.Kind == "prefab" && r.End?.Kind == "prefab" || Interchanges.ArcLengthOf(r) > EaseReach)) continue;
                var at = P(V(p.NodePos[k])); bool st = Vector2.Distance(P(r.Points[0]), at) < Vector2.Distance(P(r.Points[^1]), at);
                if (Vector2.Distance(P(r.Points[st ? 0 : ^1]), at) > 0.5f || IsDirtTrack(RunAt(r, st))) continue;
                var o = Vector2.Normalize(-new Vector2(p.Inward[k].X, p.Inward[k].Z));
                // am anderen Ende ein Prefab: dort in dessen Richtung ankommen
                var q = plans.Where(x => x.NodePos.Length > 0).SelectMany(x => x.NodePos.Select((v, j) => (P: P(V(v)), In: x.Inward[j]))).Where(x => Vector2.Distance(x.P, P(r.Points[st ? ^1 : 0])) < 0.1f && Vector2.Distance(x.P, at) > 1).Select(x => (Vector2?)Vector2.Normalize(new Vector2(x.In.X, x.In.Z))).FirstOrDefault();
                // endet der Arm gleich wieder an einem einfachen Knoten (die Straße läuft dort nur weiter), zählt die nächste Straße mit
                if ((st ? r.End : r.Start) is { Kind: "node", OsmNode: long far } && r.Runs is [{ Bridge: false, Tunnel: false }] && ends.TryGetValue(far, out var fl) && fl.Count == 2 && fl.First(e => e.R != r || e.AtStart == st) is var next
                    && next.R != r && !next.R.Closed && Interchanges.ArcLengthOf(r) < EaseReach && RunAt(next.R, next.AtStart) is { Bridge: false, Tunnel: false } nr && !IsDirtTrack(nr))
                {
                    var a = (st ? r.Points : Enumerable.Reverse(r.Points)).ToList(); var b = (next.AtStart ? next.R.Points : Enumerable.Reverse(next.R.Points)).ToList();
                    double la = Interchanges.ArcLengthOf(r), lb = Interchanges.ArcLengthOf(next.R);
                    var chain = new RoadEntry { Id = r.Id, Points = [.. a, .. b.Skip(1)], Runs = [r.Runs[0].Span(0, a.Count + b.Count - 2)] };
                    if (!Ease(chain, true, o, null, roads, (float)la + FirstRun(next.R, next.AtStart), next.R, r)) continue;
                    // wieder teilen: der Knoten liegt danach am Punkt mit demselben Anteil der Länge
                    double want = la * Interchanges.ArcLengthOf(chain) / (la + lb), acc = 0; int cut = 1;
                    for (int j = 1; j < chain.Points.Count - 1; j++) { acc += Dist(chain.Points[j - 1], chain.Points[j]); if (Math.Abs(acc - want) <= Math.Abs(Along(cut) - want)) cut = j; }
                    double Along(int j) { double l = 0; for (int x = 1; x <= j; x++) l += Dist(chain.Points[x - 1], chain.Points[x]); return l; }
                    var na = chain.Points.Take(cut + 1).Select(v => (double[])v.Clone()).ToList(); var nb = chain.Points.Skip(cut).ToList();
                    int more = nb.Count - b.Count;
                    if (!next.AtStart) { nb.Reverse(); var l = next.R.Runs[^1]; l.To += more; }
                    else foreach (var x in next.R.Runs) { if (x.From > 0) x.From += more; x.To += more; }
                    next.R.Points = nb; next.R.LengthM = Interchanges.ArcLengthOf(next.R);
                    if (!st) na.Reverse();
                    r.Points = na; r.Runs[0].From = 0; r.Runs[0].To = na.Count - 1; r.LengthM = Interchanges.ArcLengthOf(r);
                    n++;
                }
                else if (r.Points.Count >= 3 && Ease(r, st, o, q, roads, FirstRun(r, st), r, r)) n++;
            }
        return n;
    }

    public static bool UseAvoidHouses = Environment.GetEnvironmentVariable("OSM2ETS_NO_AVOID_HOUSES") != "1";
    /// <summary>Kreuzungsarme, deren Anschlussbogen an Häusern vorbei enger gelegt ist (<see cref="AvoidHouses"/>).</summary>
    public static readonly List<string> HousesAvoided = [];

    /// <summary>
    /// Der weite Anschlussbogen eines schräg ankommenden Kreuzungsarms läuft durch Häuser, an denen die Straße in OSM vorbeiführt: Dann der
    /// Bogen, der die wenigsten Häuser trifft und dabei am nächsten an ihrer Linie bleibt, mit Radius ab <see cref="HouseRadius"/>,
    /// notfalls drei Viertel davon.
    /// </summary>
    internal static void AvoidHouses(RoadEntry r, bool atStart, (List<double[]> Points, List<RunEntry> Runs) was, Vector3 node, Vector3 dirOut, float bend)
    {
        if (!UseAvoidHouses || bend <= 0 || r.Runs.Any(x => x.Oneway || x.Highway is "motorway" or "trunk")) return;
        float reach = bend + Lead + 20;
        int now = Driveways.HousesHit(r.Points, atStart, reach);
        if (now == 0 || now <= Driveways.HousesHit(was.Points, atStart, reach)) return;
        var (pts, runs) = (r.Points, r.Runs);
        r.Points = was.Points.Select(q => (double[])q.Clone()).ToList(); r.Runs = was.Runs.Select(x => x.Span(x.From, x.To)).ToList();
        float own = FirstRun(r, atStart), total = (float)Interchanges.ArcLengthOf(r); Vector2 a = new(node.X, node.Z), dir = Vector2.Normalize(new Vector2(dirOut.X, dirOut.Z));
        var line = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList();
        (int Hit, float Off, float S, List<Vector2> C)? best = null;
        // zuerst mit dem größeren Radius; trifft dabei jeder Bogen ein Haus, auch enger
        foreach (float radius in new[] { HouseRadius, HouseRadius * 0.75f })
        for (float s = 14; s <= MathF.Min(reach, own < total - 0.1f ? own - 1 : total - MinTail) && !(radius < HouseRadius && best is { Hit: 0 }); s += 3)
        {
            var q = PointAlong(r, atStart, s); var d = PointAlong(r, atStart, MathF.Min(total, s + 5)) - PointAlong(r, atStart, MathF.Max(0, s - 1)); float len = Vector2.Distance(a, q);
            if (len < 8 || d.LengthSquared() < 1) continue;
            d = Vector2.Normalize(d);
            for (float g = 0.2f; g <= 0.71f; g += 0.1f)
                for (float h = 0.2f; h <= 0.71f; h += 0.1f)
                {
                    Vector2 c1 = a + dir * len * g, c2 = q - d * len * h;
                    var c = Enumerable.Range(0, 25).Select(i => { float t = i / 24f, u = 1 - t; return u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * q; }).ToList();
                    if (Bend3(c) < radius) continue;
                    float off = c.Max(v => Enumerable.Range(1, line.Count - 1).Min(k => SegDist(v, line[k - 1], line[k])));
                    if (best is { } b0 && b0.Hit == 0 && off >= b0.Off) continue;
                    int hit = Driveways.HousesHit([.. c.Select(v => new double[] { v.X, 0, v.Y })], true, 1e4f);
                    if (best is { } b && (hit, off).CompareTo((b.Hit, b.Off)) >= 0) continue;
                    best = (hit, off, s, c);
                }
        }
        if (BranchDebug) Console.Error.WriteLine($"HAUS {r.Id} ({node.X:0},{node.Z:0}) Bogen {bend:0} trifft {now}: {(best is { } z ? $"neuer Bogen {z.Hit}, {z.Off:0} m neben der Linie, trifft sie nach {z.S:0} m" : "kein anderer")}");
        if (best is not { } w || w.Hit >= now) { (r.Points, r.Runs) = (pts, runs); return; }
        LayCurve(r, atStart, w.C, w.S, node.Y);
        HousesAvoided.Add(r.Id);
    }
    public const float HouseRadius = 12f;

    /// <summary>Die ersten <paramref name="s"/> m einer Straße durch den Bogen <paramref name="c"/> ersetzen, Punkte alle rund 5 m; Höhen
    /// nach dem Anteil der Länge wie bisher, ab <paramref name="y"/>, wenn angegeben. Der Bogen liegt im ersten Abschnitt der Straße.</summary>
    static void LayCurve(RoadEntry r, bool atStart, List<Vector2> c, float s, float? y = null)
    {
        var line = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList();
        var arc = new float[line.Count]; for (int k = 1; k < line.Count; k++) arc[k] = arc[k - 1] + Vector2.Distance(line[k - 1], line[k]);
        int m = Math.Max(2, (int)MathF.Round(s / 5));
        var acc = new float[c.Count]; for (int k = 1; k < c.Count; k++) acc[k] = acc[k - 1] + Vector2.Distance(c[k - 1], c[k]);
        float shiftY = y is { } y0 ? y0 - HeightAt(r, atStart, 0) : 0;
        var np = new List<double[]>();
        for (int k = 0; k <= m; k++)
        {
            float x = acc[^1] * k / m; int i = 1; while (i < acc.Length - 1 && acc[i] < x) i++;
            var v = c[i - 1] + (c[i] - c[i - 1]) * Math.Clamp((x - acc[i - 1]) / MathF.Max(acc[i] - acc[i - 1], 1e-6f), 0, 1);
            np.Add([v.X, HeightAt(r, atStart, s * k / m) + shiftY * (1 - k / (float)m), v.Y]);
        }
        int cut = 0; while (cut < line.Count && arc[cut] <= s + 0.5f) cut++;          // Punkte bis dorthin entfallen
        var rest = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Skip(cut).ToList();
        int cnt = r.Points.Count, shift = np.Count - cut;
        var runs = atStart ? r.Runs : r.Runs.Select(x => x.Span(cnt - 1 - x.To, cnt - 1 - x.From)).Reverse().ToList();
        r.Points = [.. np, .. rest]; cnt = r.Points.Count;
        runs = runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + shift, x.To + shift)).ToList();
        if (!atStart) { r.Points.Reverse(); runs = runs.Select(x => x.Span(cnt - 1 - x.To, cnt - 1 - x.From)).Reverse().ToList(); }
        r.Runs = runs; r.LengthM = Interchanges.ArcLengthOf(r);
    }

    static bool Ease(RoadEntry r, bool atStart, Vector2 dir, Vector2? endDir, List<RoadEntry> roads, float own, RoadEntry self1, RoadEntry self2)
    {
        float total = (float)Interchanges.ArcLengthOf(r); bool whole = own >= total - 0.1f;
        var line = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList();
        var arc = new float[line.Count]; for (int k = 1; k < line.Count; k++) arc[k] = arc[k - 1] + Vector2.Distance(line[k - 1], line[k]);
        // engster Radius der Punktfolge ab der Stelle from bis EaseReach: Bogen durch gleich lange Sehnen
        float Radius(float from)
        {
            float best = float.MaxValue;
            for (int k = 0; k < line.Count && arc[k] <= EaseReach; k++)
            {
                if (arc[k] < from - 0.1f) continue;
                Vector2 b = k == 0 ? dir : Vector2.Normalize(line[k] - line[k - 1]), f;
                if (k + 1 < line.Count) f = Vector2.Normalize(line[k + 1] - line[k]); else if (endDir is { } e) f = e; else break;
                float w = MathF.Acos(Math.Clamp(Vector2.Dot(b, f), -1, 1));
                float len = k == 0 ? arc[1] : k + 1 == line.Count ? arc[k] - arc[k - 1] : MathF.Min(arc[k] - arc[k - 1], arc[k + 1] - arc[k]);
                float half = k == 0 || k + 1 == line.Count ? w : w / 2;
                if (half > 0.01f) best = MathF.Min(best, len / (2 * MathF.Sin(MathF.Min(half, MathF.PI / 2))));
            }
            return best;
        }
        float now = Radius(0);
        if (now >= EaseRadius) return false;
        var others = roads.Where(o => o != self1 && o != self2).SelectMany(o => Enumerable.Range(1, o.Points.Count - 1).Select(k => (A: P(o.Points[k - 1]), B: P(o.Points[k])))).Where(s => SegDist(line[0], s.A, s.B) < EaseReach + 20).ToList();
        (float R, float S, List<Vector2> C)? best = null;
        float last = MathF.Min(whole ? total : own - 1, EaseReach);
        for (float s = MathF.Min(12, last); s <= last + 0.01f; s = s < last && s + 2 > last ? last : s + 2)
        {
            bool end = s >= total - 0.05f;
            var q = PointAlong(r, atStart, s); var d = end && endDir is { } e ? e : PointAlong(r, atStart, MathF.Min(total, s + 4)) - PointAlong(r, atStart, MathF.Max(0, s - 4));
            float len = Vector2.Distance(line[0], q);
            if (len > 3 && d.LengthSquared() > 0.01f)
            {
                d = Vector2.Normalize(d);
                for (float g = 0.2f; g <= 0.71f; g += 0.1f)
                    for (float h = 0.2f; h <= 0.71f; h += 0.1f)
                    {
                        Vector2 c1 = line[0] + dir * len * g, c2 = q - d * len * h;
                        var c = Enumerable.Range(0, 25).Select(i => { float t = i / 24f, u = 1 - t; return u * u * u * line[0] + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * q; }).ToList();
                        float rad = MathF.Min(Bend3(c), Radius(s + 0.5f));
                        if (best is { } b && MathF.Min(rad, EaseRadius) <= MathF.Min(b.R, EaseRadius) + 0.2f) continue;
                        if (c.Any(v => Enumerable.Range(1, line.Count - 1).Min(k => SegDist(v, line[k - 1], line[k])) > EaseShift)) continue;
                        if (c.Any(v => others.Any(x => SegDist(v, x.A, x.B) is var now2 && now2 < 7 && now2 < line.Min(w => SegDist(w, x.A, x.B)) - 0.3f))) continue;
                        best = (rad, s, c);
                    }
            }
            if (s >= last) break;
        }
        if (best is not { } z || z.R < now * 1.25f) return false;
        LayCurve(r, atStart, z.C, z.S);
        return true;
    }

    /// <summary>Kleinster Radius (m) einer dicht abgetasteten Linie.</summary>
    static float Bend3(List<Vector2> c)
    {
        float best = float.MaxValue;
        for (int i = 1; i + 1 < c.Count; i++)
        {
            float a = Vector2.Distance(c[i - 1], c[i]), b = Vector2.Distance(c[i], c[i + 1]), d = Vector2.Distance(c[i - 1], c[i + 1]);
            float x = MathF.Abs((c[i].X - c[i - 1].X) * (c[i + 1].Y - c[i - 1].Y) - (c[i].Y - c[i - 1].Y) * (c[i + 1].X - c[i - 1].X)) * 2;
            if (x > 1e-6f) best = MathF.Min(best, a * b * d / x);
        }
        return best;
    }

    /// <summary>So steil darf sie höchstens werden; sonst rückt die Einmündung weiter.</summary>
    public const float LinkGradeMax = 0.13f;

    /// <summary>
    /// Steigung der kurzen Straße, die zwischen einer <paramref name="d"/> m auf <paramref name="arm"/> gerückten Einmündung und der
    /// Kreuzung am anderen Ende von <paramref name="other"/> übrig bleibt: Beide Prefabs liegen waagrecht, der ganze
    /// Höhenunterschied fällt auf das Stück dazwischen. 0, wenn dort keine Kreuzung oder genug Platz ist.
    /// </summary>
    static float LinkGrade((RoadEntry R, bool AtStart) arm, (RoadEntry R, bool AtStart) other, float d, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends)
    {
        float len = (float)Interchanges.ArcLengthOf(other.R);
        if (len > MoveMax || (other.AtStart ? other.R.End : other.R.Start) is not { Kind: "node", OsmNode: long far } || !ends.TryGetValue(far, out var l) || l.Count < 3) return 0;
        // Prefab-Arme rund 10 und 18 m; der Bogen dazwischen kürzt den Knick ab
        float link = MathF.Max(1, Vector2.Distance(PointAlong(arm.R, arm.AtStart, d), PointAlong(other.R, other.AtStart, len)) - 28);
        return MathF.Abs(HeightAt(arm.R, arm.AtStart, d) - HeightAt(other.R, other.AtStart, len)) / link;
    }

    /// <summary>Durchgehender befestigter Arm einer Einmündung mit zwei Schotterwegen, der kürzer als <see cref="EaseReach"/> ist (sonst −1).</summary>
    static int ShortPaved(Plan p) => p.Arms.Length != 3 || !OnePavedNodes.Contains(p.OsmNode) ? -1
        : Array.FindIndex(p.Arms, 0, 2, a => !IsDirtTrack(RunAt(a.Road, StartsAt(a.Road, p.Anchor))) && Interchanges.ArcLengthOf(a.Road) < EaseReach);

    static (int A, int B) StraightPair(Vector2[] d) => new[] { (A: 0, B: 1), (A: 0, B: 2), (A: 1, B: 2) }.MinBy(q => Vector2.Dot(d[q.A], d[q.B]));
}
