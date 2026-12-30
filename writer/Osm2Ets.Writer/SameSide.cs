// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

public static partial class Junctions
{
    /// <summary>Zufahrten dicht nebeneinander auf derselben Straßenseite zusammenlegen (aus: OSM2ETS_NO_SAMESIDE=1).</summary>
    public static bool UseSameSide = Environment.GetEnvironmentVariable("OSM2ETS_NO_SAMESIDE") != "1";
    /// <summary>So dicht (m, Linie zu Linie) nebeneinander sind zwei Zufahrten im Spiel eine.</summary>
    public const float SameWay = 8f;
    /// <summary>So weit (m) hinter der Einmündung darf die zweite Zufahrt frühestens abzweigen; kürzere Reste und Stichwege (m) entfallen.</summary>
    public const float SameFork = 20f, StubMin = 8f, RestMin = 12f;

    /// <summary>
    /// Vier Straßen an einem Knoten, zwei davon schmale Zufahrten auf derselben Seite: dafür gibt es kein Prefab. Meist sind es Ein- und Ausfahrt
    /// desselben Grundstücks, 5 bis 8 m auseinander (ihr Verbindungsstück ist kürzer als <see cref="CollapseMax"/>). So weit beide nebeneinander
    /// herlaufen, werden sie eine Zufahrt; wo sie auseinandergehen, zweigt die zweite ab. Laufen sie gleich auseinander, hängt die zweite hinter der
    /// Einmündung an der ersten (<see cref="MoveBranch"/>). Laufen beide auf ganzer Länge nebeneinander her, ohne eine Zufahrt zu sein, bekommt die
    /// längere die Einmündung, die andere endet daneben am Fahrbahnrand (<see cref="Loosen"/>). Auch Stichwege unter <see cref="StubMin"/> m, kürzer
    /// als der Arm jedes Prefabs, entfallen.
    /// Nach <see cref="CollapseShortLinks"/>, vor <see cref="Find"/>.
    /// </summary>
    public static int MergeSameSide(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        static bool Way((RoadEntry R, bool AtStart) e) => RunAt(e.R, e.AtStart) is { Oneway: false, Bridge: false, Tunnel: false } x && (x.Highway == "service" || x.Narrow) && !IsDirtTrack(x) && !e.R.Closed;
        bool Free((RoadEntry R, bool AtStart) e, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends) =>
            (e.AtStart ? e.R.End : e.R.Start) is not { Kind: "node", OsmNode: long id } || ends.GetValueOrDefault(id, []).Count < 2;
        var log = new List<string>();
        var nodes = EndsOf(roads).Keys.ToList();
        foreach (var node in nodes)
        {
            var ends = EndsOf(roads); var l = ends.GetValueOrDefault(node, []);
            if (l.Count is not (3 or 4) || l.Select(e => e.R).Distinct().Count() != l.Count) continue;
            foreach (var e in l.Where(e => Way(e) && RunAt(e.R, e.AtStart).Highway == "service" && Free(e, ends) && Interchanges.ArcLengthOf(e.R) < StubMin).ToList())
            { roads.Remove(e.R); l = [.. l.Where(x => x.R != e.R)]; log.Add($"{e.R.Id} ({Interchanges.ArcLengthOf(e.R):0} m) entfallen"); }
            if (l.Count != 4) continue;
            var side = l.Where(Way).ToList(); var main = l.Where(e => !Way(e)).ToList();
            if (side.Count != 2 || main.Count != 2 || main.Any(e => RunAt(e.R, e.AtStart).Oneway)) continue;
            Vector2 a = AwayWithin(main[0].R, main[0].AtStart, 20), b = AwayWithin(main[1].R, main[1].AtStart, 20);
            if (Vector2.Dot(a, b) > -0.7f) continue;
            var u = Vector2.Normalize(a - b); float S((RoadEntry R, bool AtStart) e) { var d = AwayWithin(e.R, e.AtStart, 20); return u.X * d.Y - u.Y * d.X; }
            if (S(side[0]) * S(side[1]) <= 0) continue;                       // auf verschiedenen Seiten: Kreuzung
            float l0 = (float)Interchanges.ArcLengthOf(side[0].R), l1 = (float)Interchanges.ArcLengthOf(side[1].R);
            var (keep, other) = l0 >= l1 ? (side[0], side[1]) : (side[1], side[0]); float len = MathF.Min(l0, l1), whole = MathF.Max(l0, l1);
            var line = Line(keep.R, keep.AtStart); float same = 0;
            for (float s = 2; s <= len; s = s < len && s + 2 > len ? len : s + 2) { if (DistLine(line, PointAlong(other.R, other.AtStart, s)) > SameWay) break; same = s; if (s >= len) break; }
            if (len - same < RestMin && Free(other, ends)) { roads.Remove(other.R); log.Add($"{other.R.Id} mit {keep.R.Id} eine Zufahrt"); continue; }
            // biegt sie dort steil genug ab, sitzt die Gabelung genau an der Stelle
            float past = MathF.Min(len, same + 12); Vector2 on = PointAlong(other.R, other.AtStart, past) - PointAlong(other.R, other.AtStart, same), along = PointAt(line, ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)) + 8) - PointAt(line, ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)));
            bool steep = on.LengthSquared() > 1 && along.LengthSquared() > 1 && MathF.Abs(Vector2.Dot(Vector2.Normalize(on), Vector2.Normalize(along))) < 0.75f;
            if (same >= SameFork - 2 && len - same > 4 && steep)
            {
                float at = MathF.Max(ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)), SameFork); long id = synthField--;
                if (at < whole - 6)
                {
                    if (!keep.AtStart) Connector.Reverse(keep.R);
                    if (SplitAtArc(keep.R, at, id) is { } rest)
                    {
                        rest.Id = keep.R.Id + "b"; roads.Add(rest);
                        Overlaps.CutEnd(other.R, other.AtStart, same); var info = new EndInfo { Kind = "node", OsmNode = id };
                        double[] q = [.. rest.Points[0]]; q[1] = rest.Points[0][1];
                        if (other.AtStart) { other.R.Points[0] = q; other.R.Start = info; } else { other.R.Points[^1] = q; other.R.End = info; }
                        other.R.LengthM = Interchanges.ArcLengthOf(other.R);
                        log.Add($"{other.R.Id} zweigt nach {at:0} m von {keep.R.Id} ab"); continue;
                    }
                }
            }
            if (MoveBranch(roads, keep, other, PavedArm, SameFork, BranchMax, PavedArm + MinTail, PavedArm + MinTail, out long tee, beside: true, radius: PavedRadius, natural: false)) { EaseNodes.Add(tee); log.Add($"{other.R.Id} hinter der Einmündung an {keep.R.Id}"); }
            else if (Loosen(other, [keep.R, main[0].R, main[1].R], node, halfWidth)) log.Add($"{other.R.Id} endet neben {keep.R.Id} am Fahrbahnrand");
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} Zufahrten neben einer anderen auf derselben Straßenseite oder zu kurz für eine Einmündung: {string.Join("; ", log)}");
        return log.Count;
    }

    /// <summary>Zufahrten dicht nebeneinander auseinanderrücken, statt eine zu kürzen (aus: OSM2ETS_NO_DRIVESPREAD=1).</summary>
    public static bool UseDriveSpread = Environment.GetEnvironmentVariable("OSM2ETS_NO_DRIVESPREAD") != "1";
    /// <summary>Halbe Länge (m) der Einmündung <see cref="TMINIM"/>; so weit rückt eine höchstens; liegen zwei Knoten dichter beisammen als DriveOne m, ist es eine Zufahrt; auf den ersten DriveBlend m kommt
    /// eine verlegte Zufahrt auf ihre Linie zurück; DriveStiff: Anteil der Zufahrt, bei der kurz dahinter eine Kreuzung kommt; so weit (m) darf diese danebenliegen.</summary>
    const float DriveHalf = 7.6f, DriveMost = 5.5f, DriveOne = 6.5f, DriveBlend = 25f, DriveStiff = 0.3f, DriveOff = 4f;

    /// <summary>
    /// Zwei Zufahrten zweigen so dicht nebeneinander auf derselben Seite ab, dass für die zweite Einmündung ein paar Meter fehlen. Läuft die Straße dort gerade und
    /// ist Platz, rücken die Knoten auseinander, bis die beiden Einmündungen aneinander passen: jede um die Hälfte; kommt nur bei einer gleich dahinter die nächste
    /// Kreuzung, rückt sie weniger als die andere, sonst läge auch diese Kreuzung weit neben ihrer Stelle.
    /// </summary>
    static bool SpreadDrives(Func<RoadEntry, bool, int> armsAtFarEnd, RoadEntry link, (RoadEntry R, bool AtStart) mainA, (RoadEntry R, bool AtStart) driveA, (RoadEntry R, bool AtStart) mainB, (RoadEntry R, bool AtStart) driveB)
    {
        float gap = (float)Interchanges.ArcLengthOf(link), need = 2 * DriveHalf - gap;
        if (!UseDriveSpread || gap < DriveOne || need <= 0 || mainA.R == mainB.R || driveA.R == driveB.R || new[] { driveA, driveB }.Any(d => d.R == mainA.R || d.R == mainB.R)) return false;
        var u = Vector2.Normalize(P(link.Points[^1]) - P(link.Points[0]));
        // Platz auf der Straße hinter der Einmündung; an deren anderem Ende braucht vielleicht noch eine Kreuzung ihren Arm
        float Room((RoadEntry R, bool AtStart) m, Vector2 on)
        {
            if (m.R.Closed || m.R.Runs.Any(x => x.Bridge || x.Tunnel || x.Oneway)) return 0;
            float len = (float)Interchanges.ArcLengthOf(m.R), s = 0;
            while (s < need + DriveHalf && s + 2 < len && Vector2.Dot(Vector2.Normalize(PointAlong(m.R, m.AtStart, s + 2) - PointAlong(m.R, m.AtStart, s)), on) > 0.985f) s += 0.5f;
            return Math.Clamp(MathF.Min(s - DriveHalf, len - DriveHalf - MinTail - (armsAtFarEnd(m.R, m.AtStart) > 2 ? DriveHalf : 0)), 0, MathF.Min(need, DriveMost));
        }
        float ra = Room(mainA, -u), rb = Room(mainB, u); if (ra + rb < need) return false;
        bool Stiff((RoadEntry R, bool AtStart) d) => Interchanges.ArcLengthOf(d.R) < DriveBlend && armsAtFarEnd(d.R, d.AtStart) > 2;
        bool sa = Stiff(driveA), sb = Stiff(driveB); float a = Math.Clamp(sa == sb ? need / 2 : need * (sa ? DriveStiff : 1 - DriveStiff), need - rb, ra), b = need - a;
        // der Arm des Prefabs muss auf die Zufahrt passen
        if (new[] { driveA, driveB }.Any(d => d.R.Closed || Interchanges.ArcLengthOf(d.R) < PavedArm + 3)) return false;
        Move(mainA, driveA, true, a); Move(mainB, driveB, false, b); link.LengthM = Interchanges.ArcLengthOf(link);
        return true;

        void Move((RoadEntry R, bool AtStart) m, (RoadEntry R, bool AtStart) d, bool start, float by)
        {
            if (by < 0.05f) return;
            Vector2 to = PointAlong(m.R, m.AtStart, by), off = to - P(link.Points[start ? 0 : ^1]); double[] q = [to.X, HeightAt(m.R, m.AtStart, by), to.Y];
            Overlaps.CutEnd(m.R, m.AtStart, by); m.R.LengthM = Interchanges.ArcLengthOf(m.R);
            Prepend(link, start, q);
            var r = d.R; if (!d.AtStart) Connector.Reverse(r);
            double len = Interchanges.ArcLengthOf(r), blend = Math.Min(DriveBlend, len), done = 0;
            if (blend < len - 1) InsertPoint(r, blend);
            for (int i = 0; i < r.Points.Count && done < blend - 0.01; i++)
            {
                var c = r.Points[i]; double left = 1 - done / blend;
                if (i + 1 < r.Points.Count) done += Dist(c, r.Points[i + 1]);
                r.Points[i] = [c[0] + off.X * left, i == 0 ? q[1] : c[1], c[2] + off.Y * left];
            }
            r.LengthM = Interchanges.ArcLengthOf(r); if (!d.AtStart) Connector.Reverse(r);
        }
    }

    /// <summary>Zwei parallele Zufahrten ohne Platz für zwei Einmündungen als eine bauen (aus: OSM2ETS_NO_ONEDRIVE=1).</summary>
    public static bool UseOneDrive = Environment.GetEnvironmentVariable("OSM2ETS_NO_ONEDRIVE") != "1";

    /// <summary>
    /// Zwei Zufahrten zweigen so dicht nebeneinander ab, dass nur eine Einmündung passt. Laufen sie nebeneinander her (höchstens <see cref="SameWay"/> m
    /// auseinander), wird daraus eine: <paramref name="other"/> entfällt so weit. Was an ihrem anderen Ende hängt, schließt dort an <paramref name="keep"/>
    /// an; läuft sie allein weiter, zweigt sie ab, wo beide auseinandergehen, frühestens <see cref="SameFork"/> m hinter der Straße.
    /// </summary>
    static bool OneDrive(List<RoadEntry> roads, (RoadEntry R, bool AtStart) keep, (RoadEntry R, bool AtStart) other)
    {
        if (!UseOneDrive || keep.R.Closed || other.R.Closed || keep.R == other.R || keep.R.Runs.Concat(other.R.Runs).Any(x => x.Oneway || x.Bridge || x.Tunnel)) return false;
        float len = (float)Interchanges.ArcLengthOf(other.R), whole = (float)Interchanges.ArcLengthOf(keep.R), same = 0;
        var line = Line(keep.R, keep.AtStart);
        for (float s = 0; ; s = MathF.Min(len, s + 2)) { if (DistLine(line, PointAlong(other.R, other.AtStart, s)) > SameWay) break; same = s; if (s >= len) break; }
        var ways = other.R.Runs.SelectMany(x => x.OsmWays).ToList();
        var far = other.AtStart ? other.R.End : other.R.Start; var keepFar = keep.AtStart ? keep.R.End : keep.R.Start;
        var next = far is { Kind: "node", OsmNode: long f } ? EndsOf(roads).GetValueOrDefault(f, []).Where(e => e.R != other.R).ToList() : [];
        bool all = len - same < RestMin;
        var old = Enumerable.Range(0, (int)same + 1).Select(s => PointAlong(other.R, other.AtStart, s)).ToList();
        if (all && (next.Count == 0 || next.Any(e => e.R == keep.R))) { Gone(); LotsTo(old, line); return true; }
        if (!all && (same < SameFork - 2 || len - same < PavedArm + MinTail)) return false;
        // Anschluss dort, wo beide auseinandergehen: an das Ende der bleibenden oder mitten hinein
        float at = MathF.Max(ArcAtNearest(line, PointAlong(other.R, other.AtStart, same)), SameFork); long id; double[] q;
        if (at > whole - 6)
        {
            if (keepFar is { Kind: "node", OsmNode: long kf } && EndsOf(roads).GetValueOrDefault(kf, []).Count > 1) return false;
            id = synthField--; q = [.. keep.R.Points[keep.AtStart ? ^1 : 0]]; var end = new EndInfo { Kind = "node", OsmNode = id };
            if (keep.AtStart) keep.R.End = end; else keep.R.Start = end;
        }
        else
        {
            if (!keep.AtStart) Connector.Reverse(keep.R);
            id = synthField--; if (SplitAtArc(keep.R, at, id) is not { } rest) return false;
            rest.Id = keep.R.Id + "b"; roads.Add(rest); q = [.. rest.Points[0]];
        }
        if (all) { Gone(); foreach (var e in next) Hang(e); }
        else { Overlaps.CutEnd(other.R, other.AtStart, same); Hang(other); }
        LotsTo(old, line);
        return true;

        void Gone() { roads.Remove(other.R); keep.R.Runs[keep.AtStart ? 0 : ^1].OsmWays.AddRange(ways); }
        void Hang((RoadEntry R, bool AtStart) e)
        {
            e.R.Points[e.AtStart ? 0 : ^1] = [.. q]; var info = new EndInfo { Kind = "node", OsmNode = id };
            if (e.AtStart) e.R.Start = info; else e.R.End = info;
            e.R.LengthM = Interchanges.ArcLengthOf(e.R);
        }
    }

    /// <summary>Parkplätze und ihre Fahrgassen, die an der entfallenen Zufahrt <paramref name="old"/> begannen, reichen bis an die bleibende: Ecken
    /// höchstens <see cref="LotTouch"/> m neben ihr rücken um den Abstand der beiden mit.</summary>
    static void LotsTo(List<Vector2> old, List<Vector2> line)
    {
        foreach (var q in CarParkAreas.SelectMany(c => c.Points.Concat(c.Aisles.SelectMany(a => a))))
        {
            var p = P2(q); var o = old.MinBy(x => Vector2.DistanceSquared(x, p)); float d = Vector2.Distance(o, p);
            if (d > LotTouch || DistLine(line, p) <= d) continue;           // schon an der bleibenden
            var by = PointAt(line, ArcAtNearest(line, o)) - o; q[0] += by.X; q[^1] += by.Y;
        }
        static Vector2 P2(double[] q) => new((float)q[0], (float)q[^1]);
    }
    const float LotTouch = 4f;

    /// <summary>Kürzer als <see cref="StubShort"/> m wird ein abgeschnittener Straßenrest an einer Kreuzung auf <see cref="StubLong"/> m verlängert.</summary>
    public const float StubShort = 15f, StubLong = 18f;

    /// <summary>
    /// Straße, die nur in Sichtweite liegt und wenige Meter hinter einer Kreuzung abgeschnitten ist: Ihr Rest ist kürzer als der Arm eines Prefabs,
    /// und die ganze Kreuzung bekäme keins. Er wird geradeaus verlängert, wenn dort kein Haus steht und kein Weg weiterführt.
    /// </summary>
    public static int ExtendStubs(List<RoadEntry> roads, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        var log = new List<string>();
        foreach (var (node, l) in EndsOf(roads))
        {
            if (l.Count is not (3 or 4) || l.Any(e => IsMinorWay(RunAt(e.R, e.AtStart)))) continue;
            foreach (var (r, st) in l)
            {
                float len = (float)Interchanges.ArcLengthOf(r); var x = RunAt(r, st); var far = st ? r.End : r.Start;
                if (far?.Kind == "trimmed") continue;       // endet am Fahrbahnrand einer Straße: Verlängert läge er quer über ihr
                if (r.Role != MappingConfig.VisibleRole || len is < 4 or >= StubShort || r.Runs.Any(q => q.Oneway || q.Bridge || q.Tunnel)) continue;
                Vector2 end = P(r.Points[st ? ^1 : 0]), d = end - P(r.Points[st ? ^2 : 1]); if (d.LengthSquared() < 0.01f) continue;
                d = Vector2.Normalize(d); var to = end + d * (StubLong - len);
                if (far is { Kind: "node", OsmNode: long id } && roads.SelectMany(o => new[] { (R: o, S: true), (R: o, S: false) }).Where(o => o.R != r && (o.S ? o.R.Start : o.R.End) is { Kind: "node" } e && e.OsmNode == id)
                        .Any(o => !IsMinorWay(RunAt(o.R, o.S)) || Vector2.Dot(AwayWithin(o.R, o.S, 15), d) > 0.6f)) continue;
                if (Driveways.HousesHit([[end.X, 0, end.Y], [to.X, 0, to.Y]], true, StubLong) > 0) continue;
                double y = r.Points[st ? ^1 : 0][1]; if (st) { r.Points.Add([to.X, y, to.Y]); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
                else { r.Points.Insert(0, [to.X, y, to.Y]); r.Runs = [.. r.Runs.Select((q, k) => q.Span(k == 0 ? 0 : q.From + 1, q.To + 1))]; }
                if (st) r.End = new EndInfo { Kind = "cut", Open = true }; else r.Start = new EndInfo { Kind = "cut", Open = true };
                r.LengthM = Interchanges.ArcLengthOf(r); log.Add($"{r.Id} an {node} ({len:0} m)");
            }
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} abgeschnittene Straßenreste an Kreuzungen auf {StubLong:0} m verlängert (Platz für den Arm des Prefabs): {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>Sichtstücke weichen den Kreuzungen befahrbarer Straßen (aus: OSM2ETS_NO_YIELD=1).</summary>
    public static bool UseYield = Environment.GetEnvironmentVariable("OSM2ETS_NO_YIELD") != "1";
    /// <summary>So nah (m) an einer Kreuzung aus drei befahrbaren Straßen kann eine Einmündung ihr den Platz nehmen.</summary>
    public const float YieldM = 30f;
    /// <summary>An diesen Knoten enden die Wege, die man nur sieht, am Fahrbahnrand (<see cref="YieldVisible"/>); aus dem Anlauf davor.</summary>
    public static readonly HashSet<long> Yielding = [];
    /// <summary>Darf die Planung mit weiteren <see cref="Yielding"/>-Knoten von vorn beginnen?</summary>
    public static bool MayReplan;
    /// <summary>Kreuzungen neu planen: An diesen Knoten sollen die Wege weichen, die man nur sieht.</summary>
    public sealed class Replan(HashSet<long> nodes) : Exception
    {
        public HashSet<long> Nodes => nodes;
    }
    static bool Way((RoadEntry R, bool AtStart) e) => !IsMinorWay(RunAt(e.R, e.AtStart));
    static bool Sight((RoadEntry R, bool AtStart) e) => RunAt(e.R, e.AtStart).Role == MappingConfig.VisibleRole;

    /// <summary>
    /// Je Kreuzung aus mindestens drei befahrbaren Straßen die Knoten, deren Sichtwege weichen könnten, wenn sie kein Prefab bekommt: sie selbst
    /// und Einmündungen von Sichtwegen höchstens <see cref="YieldM"/> m daneben. Vor <see cref="Find"/> aufrufen.
    /// </summary>
    public static Dictionary<long, List<long>> YieldCandidates(List<RoadEntry> roads)
    {
        var res = new Dictionary<long, List<long>>(); if (!UseYield) return res;
        var ends = EndsOf(roads);
        foreach (var (node, l) in ends)
        {
            if (l.Count(e => Way(e) && !Sight(e)) < 3) continue;
            var c = new List<long>(); if (l.Any(e => Way(e) && Sight(e))) c.Add(node);
            foreach (var (r, st) in l.Where(e => Way(e) && !Sight(e) && Interchanges.ArcLengthOf(e.R) < YieldM))
                if ((st ? r.End : r.Start) is { Kind: "node", OsmNode: long far } && far != node && ends.GetValueOrDefault(far) is { } o
                    && o.Count(e => Way(e) && !Sight(e)) == 2 && o.Any(e => Way(e) && Sight(e))) c.Add(far);
            if (c.Count > 0) res[node] = c;
        }
        return res;
    }

    /// <summary>
    /// Ein Weg, der nur zu sehen ist (gesperrt, Grundstück), teilt eine befahrbare Straße dicht neben einer Kreuzung oder hängt an ihr: Für alle
    /// ist kein Platz, und ohne das Prefab der Kreuzung ist das Straßennetz dort unterbrochen. An den Knoten <see cref="Yielding"/> enden solche Wege
    /// am Fahrbahnrand, die Straße läuft durch. Welche Knoten das sind, zeigt erst die Planung (<see cref="Replan"/>).
    /// </summary>
    public static int YieldVisible(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        var log = new List<string>(); YieldEnds.Clear();
        foreach (var node in Yielding.Order())
        {
            var l = EndsOf(roads).GetValueOrDefault(node, []); var through = l.Where(e => Way(e) && !Sight(e)).ToList();
            if (through.Count < 2 || through.Count == l.Count || l.Any(e => e.R.Closed)) continue;
            if (through.Count == 2)
            {
                // die erste endet, die zweite beginnt am Knoten (Einbahnstraßen lassen sich nicht umdrehen)
                through = [.. through.OrderBy(e => e.AtStart)];
                if (through[0].R == through[1].R || through.Any(e => e.R.Runs.Any(x => x.Oneway)) && (through[0].AtStart || !through[1].AtStart)) continue;
            }
            var both = through.Select(e => e.R).ToList();
            foreach (var (r, st) in l.Except(through))
            {
                float need = both.Max(o => Overlaps.TrimNeeded(r, st, o, halfWidth));
                if (need > Overlaps.MaxTrim || Interchanges.ArcLengthOf(r) < need + 10) { roads.Remove(r); Detached.RemoveAll(x => x.R == r); log.Add($"{r.Id} an {node} (kurz, entfallen)"); continue; }
                if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, st, need);
                var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (st) r.Start = cut; else r.End = cut;
                r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add((r, st)); YieldEnds.Add((r, st ? r.Start : r.End)); log.Add($"{r.Id} an {node}");
            }
            if (through.Count == 2) JoinPair(roads, through[0], through[1]);
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} Wege, die man nur sieht, enden an oder dicht neben einer Kreuzung befahrbarer Straßen am Fahrbahnrand (sonst dort kein Platz für das Prefab): {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>Die so beendeten Wege mit ihrem Ende dort (<see cref="YieldVisible"/>).</summary>
    public static readonly List<(RoadEntry R, EndInfo? End)> YieldEnds = [];

    /// <summary>Zweites Ende einer Parkplatzgasse dicht neben einer Kreuzung (service=parking_kerb): dort kein Platz für eine eigene Einmündung.</summary>
    static readonly HashSet<RoadEntry> Kerbs = [];
    /// <summary>Merkt sie sich; gebaut wird sie wie eine Parkplatzeinfahrt.</summary>
    public static void MarkKerbs(List<RoadEntry> roads)
    {
        Kerbs.Clear();
        foreach (var r in roads.Where(r => r.Runs.Any(x => x.Service == "parking_kerb"))) { Kerbs.Add(r); foreach (var x in r.Runs.Where(x => x.Service == "parking_kerb")) x.Service = "parking_entry"; }
    }
    /// <summary>Solche Gassen enden am Bordstein, die Straße läuft durch. Nach <see cref="DetachMinorWays"/>.</summary>
    public static int EndAtKerb(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        var log = new List<string>();
        foreach (var r in Kerbs.Where(roads.Contains).ToList())
            foreach (bool st in new[] { true, false })
            {
                if ((st ? r.Start : r.End) is not { Kind: "node", OsmNode: long node }) continue;
                var rest = EndsOf(roads).GetValueOrDefault(node, []).Where(e => e.R != r).ToList(); if (rest.Count == 0) continue;
                float need = rest.Max(e => Overlaps.TrimNeeded(r, st, e.R, halfWidth)); if (need > Overlaps.MaxTrim || Interchanges.ArcLengthOf(r) < need + 2) { roads.Remove(r); break; }
                if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, st, need);
                var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (st) r.Start = cut; else r.End = cut;
                r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add((r, st)); log.Add($"{r.Id} an {node}");
                if (rest.Count == 2) JoinAt(roads, node);
            }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} Parkplatzgassen dicht neben einer Kreuzung enden am Bordstein: {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>Abstand (m) der Mitte einer Spur im Kreuzungs-Prefab bis zum Bordstein.</summary>
    const float KerbLane = 2.75f;
    /// <summary>Gassen am Bordstein (<see cref="EndAtKerb"/>): zurück bis an die Fahrspuren des Prefabs (<paramref name="lanes"/>), das in der Kurve breiter ist als die
    /// Straße davor. Nach <see cref="ReachPrefabs"/>.</summary>
    public static int TrimKerbs(List<List<Vector2>> lanes, Func<RunEntry, float> halfWidth)
    {
        int n = 0;
        foreach (var (r, st) in Detached.Where(x => Kerbs.Contains(x.R)))
        {
            float half = halfWidth(st ? r.Runs[0] : r.Runs[^1]), len = (float)Interchanges.ArcLengthOf(r), s = 0;
            bool Free(float at)
            {
                var p = PointAlong(r, st, at); var d = PointAlong(r, st, at + 1) - p; if (d.LengthSquared() < 1e-6f) return true;
                d = Vector2.Normalize(d) * half; var q = new Vector2(-d.Y, d.X);
                return new[] { p - q, p, p + q }.All(c => lanes.All(l => Enumerable.Range(1, Math.Max(l.Count - 1, 0)).All(i => SegDist(c, l[i - 1], l[i]) >= KerbLane)));
            }
            while (s < len - 4 && !Free(s)) s += 0.25f;
            if (s > 0 && s < len - 4) { Overlaps.CutEnd(r, st, s); r.LengthM = Interchanges.ArcLengthOf(r); n++; }
            (st ? r.Points[0] : r.Points[^1])[1] -= TwinDriveSink;      // knapp unter dem Prefab, damit nichts flimmert
        }
        return n;
    }

    /// <summary>Einmündungen, vor denen die Straße statt eines freien Rechtsabbiegers eine Spur zum Abbiegen hat (<see cref="SlipsForYards"/>).</summary>
    public static readonly HashSet<long> RightTurns = [];
    /// <summary>Straße (m) von der Zufahrt bis zur Kreuzung für die zweite Spur: Platz für beide Einmündungen und ein Stück dazwischen; höchstens so weit beginnt sie davor.</summary>
    const float RightTurnLeast = 50f, RightTurnMost = 150f;

    /// <summary>
    /// Freier Rechtsabbieger, neben dem eine Grundstückszufahrt keine Einmündung bekäme (das Prefab des Abbiegers braucht die Stelle): Er entfällt, wenn man
    /// auch über die Kreuzung an sein Ende kommt. Statt seiner hat die Straße von der Zufahrt bis zur Kreuzung zwei Spuren, die rechte zum Abbiegen, wenn das Stück
    /// dafür lang genug ist und die Kreuzung eine Einmündung rechts. Vor <see cref="PrepareT12"/> und LaneCentering.
    /// </summary>
    public static int SlipsForYards(List<RoadEntry> roads, List<string> warnings)
    {
        RightTurns.Clear();
        if (!UseSameSide || !UseSlipJoints) return 0;
        var log = new List<string>(); var wide = new List<string>();
        foreach (var slip in roads.Where(r => !r.Closed && r.Runs.All(x => x.Oneway && x.Highway.EndsWith("_link") && x.Lanes is null or 1)).ToList())
        {
            if (slip.Start is not { Kind: "node", OsmNode: long from } || slip.End is not { Kind: "node", OsmNode: long to } || from == to) continue;
            var ends = EndsOf(roads); var yards = new List<long>();
            bool Yard((RoadEntry R, bool AtStart) main, float reach)
            {
                if (Interchanges.ArcLengthOf(main.R) >= reach || (main.AtStart ? main.R.End : main.R.Start) is not { Kind: "node", OsmNode: long yard } || yard == from || yard == to || ends[yard].Count != 3) return false;
                var others = ends[yard].Where(e => e.R != main.R).ToList();
                if (others.Count != 2 || others.Any(e => e.R.Closed) || others.Count(e => RunAt(e.R, e.AtStart) is { Highway: "service", Oneway: false, Bridge: false, Tunnel: false }) != 1) return false;
                yards.Add(yard); return true;
            }
            foreach (bool st in new[] { true, false })
            {
                var l = ends.GetValueOrDefault(st ? from : to, []); var mains = l.Where(e => e.R != slip).ToList();
                if (mains.Count != 2 || l.Count != 3 || mains[0].R == mains[1].R || mains.Any(e => e.R.Closed || RunAt(e.R, e.AtStart) is var x && (x.Oneway || Class21(x) != 1 || x.Highway == "service" || IsMinorWay(x)))) continue;
                var away = AwayWithin(slip, st, 15); var back = mains.MinBy(e => Vector2.Dot(away, AwayWithin(e.R, e.AtStart, 5)));
                Yard(back, UnForkLen); Yard(mains.First(e => e != back), UnForkShort);
            }
            if (yards.Count == 0 || Detour(roads, slip, from, to) > SlipDetour) continue;
            var turn = AwayWithin(slip, false, 15);
            roads.Remove(slip); JoinAt(roads, from); JoinAt(roads, to); log.Add($"{slip.Id} (Zufahrt an {string.Join(", ", yards.Distinct())})");
            // von der Zufahrt an der Straße, aus der er kam, zur nächsten Kreuzung
            ends = EndsOf(roads);
            foreach (var y in yards.Distinct())
                foreach (var (r, st) in ends[y].Where(e => RunAt(e.R, e.AtStart) is { Oneway: false } x && x.Highway != "service"))
                {
                    if ((st ? r.End : r.Start) is not { Kind: "node", OsmNode: long cross } || !ends.TryGetValue(cross, out var arms) || arms.Count != 3 || Interchanges.ArcLengthOf(r) is < RightTurnLeast or > RightTurnMost) continue;
                    if (r.Runs.Any(x => x.Bridge || x.Tunnel || Class21(x) != 1) || arms.Any(e => e.R.Closed || !PlainArm(RunAt(e.R, e.AtStart)) || RunAt(e.R, e.AtStart).Highway == "service" || IsMinorWay(RunAt(e.R, e.AtStart)))) continue;
                    var a = AwayWithin(r, !st, 15); var rest = arms.Where(e => e.R != r).ToList(); if (rest.Count != 2) continue;
                    var ahead = rest.MinBy(e => Vector2.Dot(a, AwayWithin(e.R, e.AtStart, 15))); var side = rest.First(e => e != ahead); var s = AwayWithin(side.R, side.AtStart, 15);
                    // rechts der Fahrt (x Ost, z Süd), und der Abbieger endete dort
                    if (Vector2.Dot(a, AwayWithin(ahead.R, ahead.AtStart, 15)) > -0.8f || Vector2.Dot(s, new Vector2(a.Y, -a.X)) < 0.3f || Vector2.Dot(s, turn) > -0.5f) continue;
                    foreach (var x in r.Runs) (x.Lanes, x.LanesForward, x.LanesBackward) = st ? (3, 2, 1) : (3, 1, 2);
                    RightTurns.Add(cross); wide.Add($"{r.Id} von {y} bis {cross}");
                }
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} freie Rechtsabbieger weggelassen, neben denen eine Zufahrt sonst keine Einmündung bekäme: {string.Join(", ", log)}");
        if (wide.Count > 0) warnings.Add($"Info: {wide.Count} Straßen stattdessen von der Zufahrt bis zur Kreuzung zweispurig: {string.Join(", ", wide)}");
        return log.Count;
    }

    /// <summary>
    /// Freier Rechtsabbieger, und auf dem Stück der Straße, das seine Einmündung braucht (<see cref="ATDIV"/>, 45 m), münden Grundstückszufahrten, die man
    /// nur sieht: Für alle ist kein Platz, er fiele weg oder liefe ohne Prefab in die Straße. Stattdessen enden die Zufahrten am Fahrbahnrand, und die
    /// Straße läuft dort durch. Vor <see cref="CollapseShortLinks"/>.
    /// </summary>
    public static int YardsBesideSlips(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseSameSide || !UseSlipJoints) return 0;
        var log = new List<string>(); var moved = new List<string>();
        foreach (var slip in roads.Where(r => !r.Closed && r.Runs.All(x => x.Oneway && x.Highway.EndsWith("_link"))).ToList())
            foreach (bool st in new[] { true, false })
            {
                if ((st ? slip.Start : slip.End) is not { Kind: "node", OsmNode: long node }) continue;
                // beide Seiten der Straße: hinter dem Rechtsabbieger die lange des Prefabs
                foreach (bool back in new[] { true, false })
                    for (int guard = 0; guard < 4; guard++)
                    {
                        var ends = EndsOf(roads); var l = ends.GetValueOrDefault(node, []); if (l.Count != 3) break;
                        var mains = l.Where(e => e.R != slip).ToList(); if (mains.Count != 2 || mains[0].R == mains[1].R || mains.Any(e => e.R.Closed || RunAt(e.R, e.AtStart) is var x && (x.Oneway || Class21(x) != 1 || x.Highway == "service" || IsMinorWay(x)))) break;
                        var away = AwayWithin(slip, st, 15); var main = mains.MinBy(e => (back ? 1 : -1) * Vector2.Dot(away, AwayWithin(e.R, e.AtStart, 5)));
                        if (Interchanges.ArcLengthOf(main.R) >= (back ? UnForkLen : UnForkShort)) break;
                        if ((main.AtStart ? main.R.End : main.R.Start) is not { Kind: "node", OsmNode: long yard } || yard == node || ends[yard].Count != 3) break;
                        var others = ends[yard].Where(e => e.R != main.R).ToList(); var way = others.Where(e => e.R.Role == MappingConfig.VisibleRole && RunAt(e.R, e.AtStart) is { Highway: "service", Oneway: false, Bridge: false, Tunnel: false }).ToList();
                        if (others.Count != 2 || way.Count != 1 || others.Any(e => e.R.Closed)) break;
                        var (r, rs) = way[0]; var on = others.Single(e => e != way[0]); if (on.R == r || RunAt(on.R, on.AtStart) is { Oneway: true } or { Highway: "service" } || l.Any(e => e.R == on.R)) break;
                        if (back && MoveYard(roads, ends, way[0], on, (main.R, !main.AtStart), UnForkLen - (float)Interchanges.ArcLengthOf(main.R)) is { } by) { moved.Add($"{r.Id} an {yard} ({by:0} m)"); break; }
                        float need = MathF.Max(Overlaps.TrimNeeded(r, rs, main.R, halfWidth), Overlaps.TrimNeeded(r, rs, on.R, halfWidth)); if (need > Overlaps.MaxTrim || Interchanges.ArcLengthOf(r) < need + StubMin) break;
                        if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, rs, need);
                        // das Prefab ist breiter als die Straße: ihr Ende knapp darunter, damit nichts flimmert
                        (rs ? r.Points[0] : r.Points[^1])[1] -= TwinDriveSink;
                        var cut = new EndInfo { Kind = "trimmed", OsmNode = yard }; if (rs) r.Start = cut; else r.End = cut;
                        r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add((r, rs)); SlipYards.Add(r); JoinPair(roads, on, (main.R, !main.AtStart)); log.Add($"{r.Id} an {yard}");
                    }
            }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} Zufahrten dicht neben einem freien Rechtsabbieger enden am Fahrbahnrand, er behält seine Einmündung: {string.Join(", ", log)}");
        if (moved.Count > 0) warnings.Add($"Info: {moved.Count} Zufahrten neben einem freien Rechtsabbieger hinter dessen Prefab verlegt: {string.Join(", ", moved)}");
        return log.Count + moved.Count;
    }

    /// <summary>Verlegte Zufahrt (<see cref="MoveYard"/>): so weit (m) hinter dem Prefab des Rechtsabbiegers liegt ihr Knoten mindestens, so weit höchstens neben dem
    /// alten; so lang ist sie mindestens (die Arme beider Einmündungen); so weit (m) laufen Hofweg und Straße dahinter noch weiter.</summary>
    const float YardBehind = 8f, YardMost = 40f, YardLink = 14f, YardOn = 20f;

    /// <summary>
    /// Kurze Zufahrt <paramref name="d"/> zu einem Hofweg, der neben der Straße herläuft, im Prefab eines freien Rechtsabbiegers: Sie rückt dahinter und trifft dort
    /// quer auf Straße (<paramref name="on"/>) und Hofweg, mit einer richtigen Einmündung. Die alte Stelle entfällt. Zurück: so weit (m), null = passt nicht.
    /// </summary>
    static float? MoveYard(List<RoadEntry> roads, Dictionary<long, List<(RoadEntry R, bool AtStart)>> ends, (RoadEntry R, bool AtStart) d, (RoadEntry R, bool AtStart) on, (RoadEntry R, bool AtStart) main, float inside)
    {
        if (d.R.Points.Count < 2 || Interchanges.ArcLengthOf(d.R) > DriveBlend || d.R.Runs.Count > 1 && d.R.Runs.Any(x => x.Highway != "service")) return null;
        if ((d.AtStart ? d.R.Start : d.R.End) is not { OsmNode: long street } || (d.AtStart ? d.R.End : d.R.Start) is not { Kind: "node", OsmNode: long yard } || yard == street || ends[yard].Count != 3) return null;
        var rest = ends[yard].Where(e => e.R != d.R).ToList();
        if (rest.Count != 2 || rest[0].R == rest[1].R || rest.Any(e => e.R.Closed || e.R == on.R || e.R == main.R || e.R.Role != MappingConfig.VisibleRole || RunAt(e.R, e.AtStart) is not { Highway: "service", Oneway: false, Bridge: false, Tunnel: false })) return null;
        var u = AwayWithin(on.R, on.AtStart, DriveBlend); var along = rest.MaxBy(e => Vector2.Dot(AwayWithin(e.R, e.AtStart, DriveBlend), u)); var other = rest.First(e => e != along);
        if (Vector2.Dot(AwayWithin(along.R, along.AtStart, DriveBlend), u) < 0.85f || on.R.Runs.Any(x => x.Bridge || x.Tunnel || x.Oneway)) return null;
        float road = (float)Interchanges.ArcLengthOf(on.R) - YardOn, way = (float)Interchanges.ArcLengthOf(along.R) - YardOn;
        for (float a = MathF.Max(inside, 0) + YardBehind; a <= MathF.Min(YardMost, road); a += 1)
        {
            var s = PointAlong(on.R, on.AtStart, a); float b = Enumerable.Range(0, (int)MathF.Max(MathF.Min(way, 2 * YardMost), 0) + 1).MinBy(k => Vector2.DistanceSquared(PointAlong(along.R, along.AtStart, k), s));
            var y = PointAlong(along.R, along.AtStart, b); float len = Vector2.Distance(s, y);
            if (b < 1 || b >= way || len < YardLink || len > DriveBlend + YardLink || MathF.Abs(Vector2.Dot((y - s) / len, u)) > 0.35f) continue;
            double hs = HeightAt(on.R, on.AtStart, a), hy = HeightAt(along.R, along.AtStart, b);
            if (Driveways.HousesHit([[s.X, hs, s.Y], [y.X, hy, y.Y]], true, len) > 0) continue;
            if (!on.AtStart) Connector.Reverse(on.R); if (!along.AtStart) Connector.Reverse(along.R);
            InsertPoint(on.R, a); InsertPoint(along.R, b);
            if (SplitAtArc(on.R, a, street) is not { } far) return null;
            if (SplitAtArc(along.R, b, yard) is not { } beyond) { JoinPair(roads, (on.R, false), (far, true)); return null; }
            roads.Add(far); roads.Add(beyond); JoinPair(roads, (on.R, true), main); JoinPair(roads, (along.R, true), other);
            var p = (S: far.Points[0], Y: beyond.Points[0]); d.R.Points = [[.. p.S], [.. p.Y]]; d.R.Runs = [d.R.Runs[0].Span(0, 1)];
            d.R.Start = new EndInfo { Kind = "node", OsmNode = street }; d.R.End = new EndInfo { Kind = "node", OsmNode = yard };
            foreach (var r in new[] { d.R, far, beyond }) r.LengthM = Interchanges.ArcLengthOf(r);
            return a;
        }
        return null;
    }

    /// <summary>
    /// Freier Rechtsabbieger, der spitz in eine Kreuzung mit drei anderen Straßen läuft: Für vier Arme in diesem Winkel gibt es kein
    /// Prefab, ebenso an einer 2+1-Straße. Er endet am Fahrbahnrand, die übrigen drei bekommen ihre Einmündung. Ein befahrbarer nur, wenn man ohne ihn auf den anderen Straßen
    /// an sein Ende kommt (höchstens <see cref="SlipDetour"/> m): Die Kreuzung daneben übernimmt das Abbiegen, er ist nur noch zu sehen.
    /// </summary>
    public static int FreeSlips(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseSameSide) return 0;
        var log = new List<string>(); var ended = new List<RoadEntry>();
        // zweimal: Ist er an einem Ende gelöst, taugt auch das andere nicht mehr als Einmündung
        foreach (var pass in new[] { 0, 1 })
        foreach (var (node, l) in EndsOf(roads))
        {
            if (l.Count is not (3 or 4) || l.Any(e => e.R.Closed)) continue;
            var slip = l.Where(e => RunAt(e.R, e.AtStart) is { Oneway: true } x && x.Highway.EndsWith("_link")).ToList(); var rest = l.Except(slip).ToList();
            if (slip.Count != 1 || rest.Any(e => RunAt(e.R, e.AtStart).Oneway)) continue;
            // an einer 2+1-Straße gibt es auch für ihn allein kein Prefab: Er läge bis zur Mitte quer über ihren Spuren
            if (rest.Count == 2 && (rest[0].R == rest[1].R || !rest.Any(e => Class21(RunAt(e.R, e.AtStart)) == 2) && !(pass == 1 && ended.Contains(slip[0].R)))) continue;
            var (r, st) = slip[0]; var d = AwayWithin(r, st, 15); bool sight = l.All(e => e.R.Role == MappingConfig.VisibleRole);
            if (!sight && !Detached.Any(x => x.R == r) && ((st ? r.End : r.Start) is not { Kind: "node", OsmNode: long far } || Detour(roads, r, node, far) > SlipDetour)) continue;
            if (rest.Max(e => Vector2.Dot(d, AwayWithin(e.R, e.AtStart, 15))) < 0.55f) continue;       // steiler als 57° zu jeder: ein richtiger Arm
            float need = rest.Max(e => Overlaps.TrimNeeded(r, st, e.R, halfWidth)); if (need > Overlaps.MaxTrim || Interchanges.ArcLengthOf(r) < need + 5) continue;
            if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, st, need);
            var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (st) r.Start = cut; else r.End = cut;
            if (!sight) { r.Role = MappingConfig.VisibleRole; foreach (var x in r.Runs) x.Role = MappingConfig.VisibleRole; }
            r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add((r, st)); ended.Add(r); log.Add($"{r.Id} an {node}");
            if (rest.Count == 2) JoinPair(roads, rest[0], rest[1]);
        }
        // an beiden Enden gekürzt: ein loses Stück neben der Kreuzung, sie übernimmt das Abbiegen
        var loose = ended.GroupBy(r => r).Where(g => g.Count() == 2).Select(g => g.Key).ToHashSet();
        if (loose.Count > 0)
        {
            roads.RemoveAll(loose.Contains); Detached.RemoveAll(x => loose.Contains(x.R));
            warnings.Add($"Info: {loose.Count} freie Rechtsabbieger ohne Anschluss an beiden Enden weggelassen: {string.Join(", ", loose.Select(r => r.Id))}");
        }
        if (log.Count > 0) warnings.Add($"Info: {log.Count} freie Rechtsabbieger vor einer Kreuzung am Fahrbahnrand beendet: {string.Join(", ", log)}");
        return log.Count;
    }

    /// <summary>Umweg (m), auf dem ein weggelassener Rechtsabbieger noch als Teil der Kreuzung daneben gilt.</summary>
    public const float SlipDetour = 300f;
    /// <summary>Kürzester Weg (m) auf den befahrbaren Straßen von Knoten zu Knoten ohne <paramref name="skip"/>; Einbahnstraßen in beide Richtungen.</summary>
    static double Detour(List<RoadEntry> roads, RoadEntry skip, long from, long to)
    {
        var next = new Dictionary<long, List<(long N, double L)>>();
        foreach (var r in roads)
            if (r != skip && !r.Closed && r.Role != MappingConfig.VisibleRole && r.Start is { Kind: "node", OsmNode: long a } && r.End is { Kind: "node", OsmNode: long b })
            { double len = Interchanges.ArcLengthOf(r); (next.TryGetValue(a, out var x) ? x : next[a] = []).Add((b, len)); (next.TryGetValue(b, out var y) ? y : next[b] = []).Add((a, len)); }
        var best = new Dictionary<long, double> { [from] = 0 }; var open = new PriorityQueue<long, double>(); open.Enqueue(from, 0);
        while (open.TryDequeue(out var n, out var d))
        {
            if (n == to) return d;
            if (d > best[n] || d > SlipDetour) continue;
            foreach (var (m, len) in next.GetValueOrDefault(n, []))
                if (d + len < best.GetValueOrDefault(m, double.MaxValue)) { best[m] = d + len; open.Enqueue(m, d + len); }
        }
        return double.MaxValue;
    }

    /// <summary>Freie Rechtsabbieger neben einer Kreuzung mit Abbiegespuren enden an der Straße, wo sie abzweigen; deren Arm ist am Prefab breiter und
    /// reicht über dieses Ende. Bis an seinen Rand kürzen. Nach dem Kürzen der Abzweige.</summary>
    public static int ClearSlipEnds(List<RoadEntry> roads, List<Plan> plans)
    {
        const float Edge = 8.5f; int n = 0;
        foreach (var p in plans.Where(p => p.Def == XTURN2))
        {
            var ends = p.Def.Through.Select(k => new Vector2(p.NodePos[k].X, p.NodePos[k].Z)).ToArray();
            foreach (var r in roads.Where(r => r.Role == MappingConfig.VisibleRole && !r.Closed && r.Runs.All(x => x.Oneway && x.Highway.EndsWith("_link"))))
                foreach (bool st in new[] { true, false })
                {
                    if ((st ? r.Start : r.End)?.Kind != "trimmed") continue;
                    float len = (float)Interchanges.ArcLengthOf(r), s = 0; while (s < len - 6 && SegDist(PointAlong(r, st, s), ends[0], ends[1]) < Edge) s += 0.5f;
                    if (s > 0 && s < len - 6) { Overlaps.CutEnd(r, st, s); r.LengthM = Interchanges.ArcLengthOf(r); n++; }
                }
        }
        return n;
    }

    /// <summary>
    /// Kurze Straße, die an einem Ende spitz (unter 35°) in eine andere läuft und am anderen in einer Einmündung endet: Für den Bogen bis zu einem
    /// rechtwinkligen Arm ist sie zu kurz. Sie führt stattdessen vom anderen Ende auf dem kürzesten Weg quer zu dieser Straße.
    /// </summary>
    static bool Straighten(List<RoadEntry> roads, long node, List<(RoadEntry R, bool AtStart)> l, int trunk, int branch)
    {
        var (m, ms) = l[trunk]; var (t, ts) = l[branch];
        if ((ts ? t.End : t.Start) is not { Kind: "node", OsmNode: long far } || far == node || t.Role != MappingConfig.VisibleRole || Interchanges.ArcLengthOf(t) > 60) return false;
        Vector2 to = P(t.Points[ts ? ^1 : 0]); float ml = (float)Interchanges.ArcLengthOf(m), at = 0, best = float.MaxValue;
        for (float x = 15; x <= MathF.Min(BranchMax, ml - 2 * PavedArm - MinTail); x += 0.5f)
        {
            Vector2 v = PointAlong(m, ms, x), w = Vector2.Normalize(to - v), side = new Vector2(-w.Y, w.X) * 3;
            // nicht durch ein Haus, aber vielleicht ein Stück weiter; streift die Straße nur eine Ecke, kann das Haus ihr noch ausweichen
            int Hit(float margin) => Driveways.HousesHit([[v.X, 0, v.Y], [to.X, 0, to.Y]], true, 40, margin);
            if (Hit(0.8f) > 0) continue;
            // mit Platz bis zu den Häusern daneben, notfalls ein paar Meter weiter
            float q = Vector2.Distance(v, to) + (new[] { -side, side }.Any(o => Driveways.HousesHit([[v.X + o.X, 0, v.Y + o.Y], [to.X + o.X, 0, to.Y + o.Y]], true, 40) > 0) ? 4 : 0) + (Hit(3) > 0 ? 4 : 0);
            if (q < best) (at, best) = (x, q);
        }
        if (best == float.MaxValue) return false;
        best = Vector2.Distance(PointAlong(m, ms, at), to);
        // Platz für beide Prefab-Arme, und wirklich quer (nicht am Rand des Suchbereichs)
        if (best is < 2 * PavedArm - 1.5f or > 32) return false;
        var p = PointAlong(m, ms, at); var u = Vector2.Normalize(PointAlong(m, ms, at + 4) - PointAlong(m, ms, at - 4)); if (MathF.Abs(Vector2.Dot(u, Vector2.Normalize(to - p))) > 0.5f) return false;
        if (roads.Any(o => o != m && o != t && Enumerable.Range(1, o.Points.Count - 1).Any(k => LinesMeet(p, Vector2.Lerp(p, to, 0.9f), P(o.Points[k - 1]), P(o.Points[k]), out _, out _)))) return false;
        long id = synthField--; if (!ms) Connector.Reverse(m);
        if (SplitAtArc(m, at, id) is not { } rest) return false;
        rest.Id = m.Id + "b"; roads.Add(rest);
        if (!ts) Connector.Reverse(t);
        var run = t.Runs[0].Span(0, 1); t.Points = [[.. rest.Points[0]], t.Points[^1]]; t.Runs = [run]; t.Start = new EndInfo { Kind = "node", OsmNode = id }; t.LengthM = Interchanges.ArcLengthOf(t);
        EaseNodes.Add(id); JoinAt(roads, node); return true;
    }

    /// <summary>Zufahrt vom Knoten lösen: gerade weiter bis zur Straße (ihr Ende war auf den gemeinsamen Knoten gezogen), dann am Rand gekürzt.</summary>
    static bool Loosen((RoadEntry R, bool AtStart) e, List<RoadEntry> others, long node, Func<RunEntry, float> halfWidth)
    {
        const float Bent = 6; var r = e.R; float len = (float)Interchanges.ArcLengthOf(r); if (len < 30) return false;
        Vector2 a = PointAlong(r, e.AtStart, Bent), u = Vector2.Normalize(a - PointAlong(r, e.AtStart, Bent + 8)); Vector2? hit = null; float best = 25;
        foreach (var o in others.Skip(1))
            for (int i = 0; i + 1 < o.Points.Count; i++)
            {
                Vector2 p = P(o.Points[i]), d = P(o.Points[i + 1]) - p; float x = u.X * d.Y - u.Y * d.X; if (MathF.Abs(x) < 1e-4f) continue;
                float t = ((p.X - a.X) * d.Y - (p.Y - a.Y) * d.X) / x, w = ((p.X - a.X) * u.Y - (p.Y - a.Y) * u.X) / x;
                if (t > 0 && t < best && w is >= -0.01f and <= 1.01f) { best = t; hit = a + u * t; }
            }
        if (hit is not { } q) return false;
        double y = (e.AtStart ? r.Points[0] : r.Points[^1])[1]; Overlaps.CutEnd(r, e.AtStart, Bent);
        double[] at = [q.X, y, q.Y]; if (e.AtStart) { r.Points.Insert(0, at); r.Runs = [.. r.Runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + 1, x.To + 1))]; } else { r.Points.Add(at); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
        float need = others.Max(o => Overlaps.TrimNeeded(r, e.AtStart, o, halfWidth)); if (need > Overlaps.Tolerance) Overlaps.CutEnd(r, e.AtStart, need);
        var cut = new EndInfo { Kind = "trimmed", OsmNode = node }; if (e.AtStart) r.Start = cut; else r.End = cut;
        r.LengthM = Interchanges.ArcLengthOf(r); Detached.Add(e); return true;
    }
}
