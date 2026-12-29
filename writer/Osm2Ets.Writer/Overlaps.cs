// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Osm2Ets.Writer;

/// <summary>
/// Regel: Fahrbahnflächen dürfen sich in der Draufsicht nur überlagern, wenn
/// mindestens eine davon Brücke oder Tunnel ist (und dann mit Höhenabstand).
/// Fläche = Mittellinie ± halbe Breite aus mapping.jsonc; Prefabs als Fläche um
/// ihre Knoten.
///
/// TrimBranches: Straßenenden an Knoten ohne Prefab und ohne durchgehende
/// Verbindung (Abzweige) werden so weit gekürzt, dass sie die andere Fahrbahn
/// nicht mehr überdecken. Sie enden dann am Fahrbahnrand – ohne Prefab bleiben sie
/// unverbunden, aber sie liegen nicht mehr übereinander.
///
/// Report: listet alle verbleibenden Verstöße (für den Bericht und als GeoJSON).
/// </summary>
public static class Overlaps
{
    public const float Tolerance = 0.3f;      // m, Berührung an Fahrbahnrändern ist erlaubt
    public const float MinClearance = 4.5f;   // m, Höhenabstand bei Brücke/Tunnel
    /// <summary>So weit (m) reicht ein Fußweg am Ende unter den Fahrbahnrand.</summary>
    public const float FootReach = 0.5f;
    /// <summary>So weit (m) ragt die Stirnseite eines Abzweigs ohne Prefab über den Fahrbahnrand.</summary>
    public const float FaceReach = 0.2f;
    /// <summary>So viel (m) tiefer als die Straße endet er: Seine Oberfläche liegt über seinem Knoten, im Editor schien er noch durch
    /// den Feldweg, wo der Knoten 9 cm tiefer lag (am Bild abgeschätzt, Modell nicht vermessen).</summary>
    public const float FootDrop = 0.12f;
    /// <summary>Kürzere Reste (m) zwischen zwei Straßen entfallen; kürzere Berührungen bleiben.</summary>
    public const float FootPiece = 3f, FootTouch = 0.5f;
    public static int FootEnds;
    public static bool FootToEdge = Environment.GetEnvironmentVariable("OSM2ETS_FOOT_EDGE") != "0";
    internal static bool IsFoot(RunEntry x) => x.Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian";
    public const float MaxTrim = 60f;          // m, weiter wird ein Abzweig nicht gekürzt

    public sealed record Violation(string A, string B, Vector3 At, float Overlap, float HeightDiff, string Kind);

    private readonly record struct Seg(RoadEntry? Road, int Index, Vector3 A, Vector3 B, float HalfWidth, bool Structure);

    // ------------------------------------------------------------------ Abzweige kürzen

    /// <summary>Ab dieser Stufe (m) zwischen einem freien Straßenende und der Straße daneben braucht es eine Böschung; ab
    /// <see cref="StepBridge"/> m führt eine über die andere. Höchstens <see cref="StepReach"/> m werden weggenommen.</summary>
    public const float StepMin = 0.5f, StepBridge = 4.5f, StepReach = 40f, StepSlope = 1.5f;

    /// <summary>
    /// Freie Straßenenden (Sackgasse in OSM, Ende der Stufe), die auf oder dicht neben einer anderen Straße liegen, aber höher oder
    /// tiefer: so weit zurücknehmen, dass eine Böschung 1 : 1,5 dazwischenpasst. Sonst hängt das Ende als offene Stufe über ihr
    /// (die neue Rampe der B 2 hört in OSM 4 m neben einem Feldweg auf, 1,8 m über ihm). Aus: OSM2ETS_NO_STEP_ENDS=1.
    /// </summary>
    public static int StepEnds(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_STEP_ENDS") == "1") return 0;
        var use = roads.SelectMany(r => new[] { r.Start, r.End }).Where(e => e is { Kind: "node", OsmNode: not null }).GroupBy(e => e!.OsmNode!.Value).ToDictionary(g => g.Key, g => g.Count());
        int n = 0;
        foreach (var r in roads)
        {
            if (r.Closed || r.Points.Count < 2 || MapWriter.IsRail(r)) continue;
            foreach (bool atStart in new[] { true, false })
            {
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                if ((atStart ? r.Start : r.End) is not ({ Kind: "cut" } or { Kind: "node" }) || (atStart ? r.Start : r.End) is { OsmNode: long id } && use.GetValueOrDefault(id) > 1
                    || run.Bridge || run.Tunnel || IsFoot(run)) continue;
                var pts = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(MapWriter.ToVector).ToList();
                float hw = halfWidth(run), reach = MathF.Min(StepReach, ArcLength(r) - 15);
                var near = roads.Where(o => o != r && !IsFoot(o.Runs[0])).SelectMany(o => Enumerable.Range(0, o.Points.Count - 1).Select(k => (A: MapWriter.ToVector(o.Points[k]), B: MapWriter.ToVector(o.Points[k + 1]), O: o, K: k)))
                    .Where(q => DistSeg(new(pts[0].X, pts[0].Z), q.A, q.B).D < StepReach + 30).GroupBy(q => q.O).Select(g => g.ToList()).ToList();
                // je Straße zählt ihr nächster Punkt: Ein Stück weiter liegt sie im Gefälle ohnehin höher oder tiefer
                bool Clear(Vector3 p) => near.All(l =>
                {
                    var q = l.MinBy(x => DistSeg(new(p.X, p.Z), x.A, x.B).D);
                    var (d, t) = DistSeg(new(p.X, p.Z), q.A, q.B);
                    float dh = MathF.Abs(p.Y - (q.A.Y + (q.B.Y - q.A.Y) * t));
                    if (dh < StepMin || dh > StepBridge) return true;
                    var x = q.O.Runs.FirstOrDefault(u => u.From <= q.K && q.K < u.To) ?? q.O.Runs[^1];
                    return x.Bridge || x.Tunnel || d >= hw + halfWidth(x) + MathF.Abs(CenterOf(x)) + StepSlope * dh;
                });
                float s = 0, acc = 0; int i = 0; bool ok = Clear(pts[0]);
                while (!ok && s < reach)
                {
                    s += 0.5f;
                    while (i + 2 < pts.Count && acc + Vector3.Distance(pts[i], pts[i + 1]) < s) { acc += Vector3.Distance(pts[i], pts[i + 1]); i++; }
                    float len = Vector3.Distance(pts[i], pts[i + 1]);
                    ok = Clear(Vector3.Lerp(pts[i], pts[i + 1], len > 0 ? Math.Clamp((s - acc) / len, 0, 1) : 1));
                }
                if (!ok || s == 0) continue;
                CutEnd(r, atStart, s); r.LengthM = ArcLength(r); n++;
            }
        }
        return n;

        static (float D, float T) DistSeg(Vector2 p, Vector3 a3, Vector3 b3)
        {
            var a = new Vector2(a3.X, a3.Z); var ab = new Vector2(b3.X, b3.Z) - a; float l2 = ab.LengthSquared();
            float t = l2 < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
            return (Vector2.Distance(p, a + ab * t), t);
        }
    }

    /// <summary>Modellmitte rechts der Straßenlinie je Lauf (für asymmetrische Modelle).</summary>
    public static Func<RunEntry, float> CenterOf = _ => 0f;

    private static Vector2 Right(Vector2 a, Vector2 b)
    {
        var d = b - a;
        return d.LengthSquared() > 1e-8f ? Vector2.Normalize(new Vector2(-d.Y, d.X)) : Vector2.Zero;
    }

    static readonly bool CornerDebug = Environment.GetEnvironmentVariable("OSM2ETS_CORNERDBG") == "1";
    public static int TrimBranches(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs,
                                   Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        // An einem Knoten darf nur ein durchgehendes Paar bleiben (ohne Prefab kreuzen
        // sich sonst zwei Fahrbahnen ebenerdig). Das wichtigere Paar bleibt.
        float Rank(RoadEntry r) => (r.Role == "core" ? 100 : r.Role == "link" ? 50 : 0)
                                   + halfWidth(r.Runs[r.Runs.Count / 2]);
        long? NodeOf(RoadEntry a) => a.End?.Kind == "node" ? a.End.OsmNode : null;
        foreach (var grp in pairs.Where(p => NodeOf(p.From) is not null).GroupBy(p => NodeOf(p.From)!.Value).ToList())
        {
            if (grp.Count() < 2) continue;
            var keep = grp.MaxBy(p => Rank(p.From) + Rank(p.To));
            foreach (var p in grp.Where(p => p != keep).ToList())
            {
                pairs.Remove(p);
                warnings.Add($"Knoten {grp.Key}: zweite durchgehende Verbindung {p.From.Id} → {p.To.Id} gelöst (ebenerdige Kreuzung ohne Prefab)");
            }
        }
        var connected = new HashSet<(RoadEntry, bool)>();
        foreach (var (a, b) in pairs) { connected.Add((a, false)); connected.Add((b, true)); }
        // geradeaus aneinanderstoßende, aber nicht verbindbare Enden bleiben liegen – außer ein anderes Paar läuft schon durch
        var through = pairs.Select(p => NodeOf(p.From)).OfType<long>().ToHashSet();
        connected.UnionWith(Connector.Aligned.Where(e => (e.Item2 ? e.Item1.Start : e.Item1.End) is not { Kind: "node", OsmNode: long id } || !through.Contains(id)));

        var byNode = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var atStart in new[] { true, false })
            {
                var e = atStart ? r.Start : r.End;
                if (e?.Kind == "node" && e.OsmNode is long id)
                {
                    if (!byNode.TryGetValue(id, out var l)) byNode[id] = l = [];
                    l.Add((r, atStart));
                }
            }

        int trimmed = 0;
        foreach (var (node, ends) in byNode)
        {
            if (ends.Count < 2) continue;
            if (CornerDebug && ends.Any(e => !connected.Contains((e.R, e.AtStart))) && ends.Count(e => !IsFoot(e.AtStart ? e.R.Runs[0] : e.R.Runs[^1])) == 2)
            {
                var c = P(ends[0].AtStart ? ends[0].R.Points[0] : ends[0].R.Points[^1]);
                Console.Error.WriteLine($"CORNER {node} ({c.X:0},{c.Y:0}) " + string.Join(" ", ends.Select(e => $"{e.R.Id}{(e.AtStart ? "^" : "$")}{(connected.Contains((e.R, e.AtStart)) ? "+" : "")} {(e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).Highway} {ArcLength(e.R):0}m {(e.AtStart ? e.R.End : e.R.Start)?.Kind}")));
            }
            // Rang: Kern vor Anschluss, dann breiter vor schmaler; Abzweige = nicht durchgehend verbundene Enden
            foreach (var br in ends.Where(e => !connected.Contains((e.R, e.AtStart))))
            {
                var run = br.AtStart ? br.R.Runs[0] : br.R.Runs[^1];
                // eine Straße wird nicht wegen eines Fußwegs gekürzt, der an ihrem Ende beginnt: Der Weg weicht
                var others = ends.Where(e => e.R != br.R && (!FootToEdge || IsFoot(run) || !IsFoot(e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]))).Select(e => e.R).Distinct().ToList();
                if (others.Count == 0) continue;
                if (run.Bridge || run.Tunnel) continue;
                float hw = halfWidth(run);
                // so lange Punkte am Ende entfernen bzw. das Endstück verkürzen, bis der
                // Endpunkt (mit halber Breite) die anderen Fahrbahnen nicht mehr berührt
                float need = 0;
                // Kreuzung ohne Prefab (Stichweg zu kurz für einen Arm): der Abzweig ist nur über diesen
                // Knoten erreichbar – nicht frei kürzen (sonst Lücke, nicht befahrbar), sondern bis knapp in
                // den Modellrand der anderen Fahrbahn führen und auf deren Höhe bringen
                bool noPrefab = NoPrefabNodes.Contains(node);
                // Fuß-/Radweg an einer Straße: bis an den Fahrbahnrand führen (knapp darunter) statt um die eigene
                // halbe Breite davor zu enden – sonst bleibt ein Streifen Gelände zwischen Weg und Straße
                // (zweigt er von einem anderen Weg ab, bis an dessen Rand)
                if (!noPrefab && FootToEdge && IsFoot(run))
                {
                    var streets = others.Where(o => !IsFoot(o.Runs[0])).ToList();
                    if (streets.Count == 0 && WaysToEdge && ArcLength(br.R) >= WayBranchMin) streets = others.Where(o => !MapWriter.IsRail(o)).ToList();
                    foreach (var o in streets)
                        need = MathF.Max(need, NeededTrim(br.R, br.AtStart, o, Tolerance - FootReach, halfWidth, step: 0.1f));
                    if (need > Tolerance && need <= MaxTrim && ArcLength(br.R) >= need + 3)
                    {
                        CutEnd(br.R, br.AtStart, need);
                        var main = streets.MinBy(o => DistToRoad(o, P(br.AtStart ? br.R.Points[0] : br.R.Points[^1])))!;
                        SquareEndReach(br.R, br.AtStart, main, halfWidth);
                        LiftEnd(br.R, br.AtStart, streets, perpendicular: false, lift: -FootDrop);
                        var cutF = new EndInfo { Kind = "trimmed", OsmNode = node };
                        if (br.AtStart) br.R.Start = cutF; else br.R.End = cutF;
                        FootEnds++;
                        trimmed++;
                        continue;
                    }
                    // schmaler anderer Weg (Trampelpfad): bis zu seiner Mitte statt davor zu enden
                    if (need <= Tolerance && streets.Count > 0 && streets.All(o => IsFoot(o.Runs[0])))
                    {
                        LiftEnd(br.R, br.AtStart, streets, perpendicular: false, lift: WayOnWay);      // darüber: Darunter verschwände er schon unter dessen weichem Rand
                        var onWay = new EndInfo { Kind = "trimmed", OsmNode = node };
                        if (br.AtStart) br.R.Start = onWay; else br.R.End = onWay;
                        FootEnds++; trimmed++;
                        continue;
                    }
                    need = 0;
                }
                // Abzweig neben einem durchgehenden Paar bzw. dritten Weg (zwei Enden allein sind eine Straße mit Knick)
                bool face = !noPrefab && RoadsToEdge && ends.Count > 2 && !IsFoot(run) && !MapWriter.IsRail(br.R);
                foreach (var o in others)
                    need = MathF.Max(need, face ? FaceTrim(br.R, br.AtStart, o, hw, halfWidth) : NeededTrim(br.R, br.AtStart, o, noPrefab ? -SteepOverlapLink : hw, halfWidth, step: noPrefab ? 0.1f : 1f));
                if (noPrefab)
                {
                    if (need > Tolerance && ArcLength(br.R) >= need + 3) CutEnd(br.R, br.AtStart, need);
                    LiftEnd(br.R, br.AtStart, others, perpendicular: true, lift: RampLift);
                    DropShortSegments(br.R, 1.28);
                    var main = others.MinBy(o => DistToRoad(o, P(br.AtStart ? br.R.Points[0] : br.R.Points[^1])))!;
                    SquareEndReach(br.R, br.AtStart, main, halfWidth);
                    SplitAtEdge(br.R, br.AtStart, main, halfWidth, RampLift);
                    // Höhe festhalten: die Anpassung am anderen Ende (TrimStubs) reicht bei kurzen Wegen bis hierher
                    Pin(br.R, br.AtStart);
                    Ramps[br.R] = br.AtStart;
                    // Knotenlage (Mitte der anderen Fahrbahnen) für das Freihalten von deren Straßengelände
                    {
                        var ep = P(br.AtStart ? br.R.Points[0] : br.R.Points[^1]);
                        var nodePt = others.SelectMany(o => new[] { o.Points[0], o.Points[^1] }).Select(P).MinBy(q => Vector2.Distance(q, ep));
                        RampJoins.Add((br.R, br.AtStart, nodePt, others));
                        foreach (var o in others) RampLinks.Add((br.R, o));
                    }
                    var cutN = new EndInfo { Kind = "trimmed", OsmNode = node };
                    if (br.AtStart) br.R.Start = cutN; else br.R.End = cutN;
                    warnings.Add($"Info: Abzweig {br.R.Id} an Knoten {node} (ohne Prefab) bis an den Fahrbahnrand geführt");
                    trimmed++;
                    continue;
                }
                if (need <= Tolerance) continue;
                if (face && MergeFlat(br.R, br.AtStart, others, need, hw, halfWidth))
                {
                    var under = new EndInfo { Kind = "trimmed", OsmNode = node };
                    if (br.AtStart) br.R.Start = under; else br.R.End = under;
                    FlatMerges.Add(node); trimmed++;
                    continue;
                }
                if (need > MaxTrim || ArcLength(br.R) < need + 10)
                {
                    warnings.Add($"Knoten {node}: Abzweig {br.R.Id} müsste um {need:0} m gekürzt werden – zu kurz, bleibt überlagert");
                    continue;
                }
                if (Environment.GetEnvironmentVariable("OSM2ETS_CONNDBG") is { } dbg && dbg.Split(',').Contains(br.R.Id))
                    Console.Error.WriteLine($"TRIM {node} {br.R.Id} {(br.AtStart ? "^" : "$")} need {need:0.0} others {string.Join(",", others.Select(o => o.Id))} pairs {string.Join(",", pairs.Where(pp => pp.From == br.R || pp.To == br.R).Select(pp => pp.From.Id + ">" + pp.To.Id))}");
                CutEnd(br.R, br.AtStart, need);
                if (face) LiftEnd(br.R, br.AtStart, others.Where(o => !IsFoot(o.Runs[0])).DefaultIfEmpty(others[0]).ToList(), perpendicular: false);
                // Ende ist jetzt frei: nicht mehr als Knotenende behandeln
                var cut = new EndInfo { Kind = "trimmed", OsmNode = node };
                if (br.AtStart) br.R.Start = cut; else br.R.End = cut;
                trimmed++;
            }
        }
        return trimmed;
    }

    /// <summary>So viel (m) höher endet ein Weg auf einem Trampelpfad. Dessen Rand geht auf 1 m weich ins Gras über.</summary>
    public const float WayOnWay = 0.03f;
    /// <summary>Kürzere (m) sind meist nur der Übergang vom Weg zur Straße daneben und liegen ganz auf ihr.</summary>
    public const float WayBranchMin = 8f;
    /// <summary>Fuß- und Radwege enden auch an einem anderen Weg erst an dessen Rand statt eine halbe Wegbreite davor.</summary>
    public static bool WaysToEdge = Environment.GetEnvironmentVariable("OSM2ETS_NO_WAYS_TO_EDGE") != "1";

    /// <summary>Flacher als so (Grad) läuft ein Abzweig ohne Prefab unter die andere Straße, so viel (m) tiefer als sie.</summary>
    public const float FlatMerge = 40f, MergeDrop = 0.05f;
    public static bool UseFlatMerge = Environment.GetEnvironmentVariable("OSM2ETS_NO_FLAT_MERGE") != "1";
    /// <summary>Knoten, an denen ein Abzweig so ausläuft.</summary>
    public static readonly List<long> FlatMerges = [];

    /// <summary>
    /// Abzweig ohne Prefab, der flach neben einer anderen Straße ausläuft: Quer abgeschnitten, wo seine nähere Ecke ihren Rand trifft, bliebe davor ein
    /// langer Keil Gelände. Er läuft stattdessen unter sie, bis seine Stirnseite ganz unter ihr liegt, und dort auf ihrer Höhe
    /// (<see cref="MergeDrop"/> m tiefer, damit sich die Flächen nicht durchdringen): Beide Fahrbahnen gehen ineinander über.
    /// </summary>
    /// <param name="need">Bis hierher (m) berührt er die andere Straße.</param>
    private static bool MergeFlat(RoadEntry r, bool atStart, List<RoadEntry> others, float need, float hw, Func<RunEntry, float> halfWidth, float drop = MergeDrop)
    {
        var streets = others.Where(o => !IsFoot(o.Runs[0]) && !MapWriter.IsRail(o)).ToList(); float len = ArcLength(r);
        if (!UseFlatMerge || streets.Count == 0 || len < need + 12) return false;
        // Lage und Richtung s m vom Ende
        (Vector2 P, float Y, Vector2 D) At(float s)
        {
            int n = r.Points.Count; float acc = 0;
            for (int k = 0; k + 1 < n; k++)
            {
                var (a, b) = atStart ? (r.Points[k], r.Points[k + 1]) : (r.Points[n - 1 - k], r.Points[n - 2 - k]); float l = Vector2.Distance(P(a), P(b));
                if (acc + l >= s || k + 2 == n) { float t = l > 0 ? Math.Clamp((s - acc) / l, 0, 1) : 0; return (Vector2.Lerp(P(a), P(b), t), (float)(a[1] + (b[1] - a[1]) * t), l > 0 ? (P(b) - P(a)) / l : Vector2.Zero); }
                acc += l;
            }
            return default;
        }
        var edge = At(need); var main = streets.MinBy(o => DistToRoad(o, edge.P))!;
        if (MathF.Abs(Vector2.Dot(NearestDir(main, edge.P), edge.D)) < MathF.Cos(FlatMerge * MathF.PI / 180)) return false;
        // Stirnseite ganz auf den anderen Straßen, so weit wie möglich vom Knoten weg
        bool Under(float s) { var (p, y, d) = At(s); var n = new Vector2(-d.Y, d.X) * (hw - 0.05f); return new[] { p + n, p, p - n }.All(q => streets.Any(o => OnRoad(new(q.X, RoadHeight(o, q), q.Y), o, halfWidth, 0))); }
        float cut = -1;
        for (float s = 0; s <= need; s += 0.25f) if (Under(s)) cut = s; else if (cut >= 0) break;
        if (cut < 0) return false;
        if (cut > 0.1f) { CutEnd(r, atStart, cut); need -= cut; len = ArcLength(r); }
        // dichte Punkte, wo er unter ihr liegt: Er folgt dort ihrer Höhe. Dafür kurz ab diesem Ende gezählt
        if (!atStart) Connector.Reverse(r);
        for (float at = 4; at < need + 4; at += 4) Junctions.PointNear(r, MathF.Min(at, need));
        double off = 0, back = 0, done = 0;
        for (int k = 0; k < r.Points.Count; k++)
        {
            if (k > 0) done += Vector2.Distance(P(r.Points[k - 1]), P(r.Points[k]));
            var q = r.Points[k]; var by = streets.MinBy(o => DistToRoad(o, P(q)))!;
            if (done <= need + 0.1) { double y = RoadHeight(by, P(q)) - drop; off = y - q[1]; q[1] = y; back = Math.Max(15, Math.Abs(off) / LiftGrade); }
            else if (done < need + back) q[1] += off * (1 - (done - need) / back);
            else break;
        }
        if (!atStart) Connector.Reverse(r);
        return true;
    }

    /// <summary>
    /// Wege, die neben einer Kreuzung am Fahrbahnrand enden (<see cref="Junctions.YieldEnds"/>): Trifft einer die Straße spitz, ragte eine Ecke seiner
    /// Stirnseite in deren Spur. Er taucht stattdessen unter sie, sichtbar bleibt er bis genau an ihren Rand. Nach <see cref="TrimBranches"/>.
    /// </summary>
    public static int TuckYields(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        int n = 0;
        foreach (var (r, end) in Junctions.YieldEnds)
        {
            if (!roads.Contains(r) || end is null || IsFoot(r.Runs[0]) || !ReferenceEquals(r.Start, end) && !ReferenceEquals(r.End, end)) continue;
            bool st = ReferenceEquals(r.Start, end); var p = P(st ? r.Points[0] : r.Points[^1]); float hw = halfWidth(st ? r.Runs[0] : r.Runs[^1]);
            var near = roads.Where(o => o != r && !IsFoot(o.Runs[0]) && !MapWriter.IsRail(o) && o.Role != MappingConfig.VisibleRole && DistToRoad(o, p) < halfWidth(o.Runs[0]) + hw + 1).ToList();
            if (near.Count == 0) continue;
            float need = near.Max(o => NeededTrim(r, st, o, hw, halfWidth, step: 0.25f));
            if (need <= Tolerance || need > MaxTrim) continue;
            // reicht seine Stirnseite noch nicht ganz auf die Straße: geradeaus verlängern
            var tip = st ? r.Points[0] : r.Points[^1]; var was = (X: tip[0], Z: tip[2]); var d = Vector2.Normalize(p - P(st ? r.Points[1] : r.Points[^2]));
            for (float s = 0; s <= TuckMore; s += 0.25f)
            {
                var q = p + d * s; var side = new Vector2(-d.Y, d.X) * (hw - 0.05f);
                if (!new[] { q + side, q, q - side }.All(c => near.Any(o => OnRoad(new(c.X, RoadHeight(o, c), c.Y), o, halfWidth, 0)))) continue;
                (tip[0], tip[2]) = (q.X, q.Y); if (MergeFlat(r, st, near, need + s, hw, halfWidth, TuckDrop)) n++; else (tip[0], tip[2]) = (was.X, was.Z);
                break;
            }
        }
        return n;
    }
    /// <summary>So viel (m) tiefer als die Straße liegen sie unter ihr.</summary>
    public const float TuckDrop = 0.1f;
    /// <summary>So weit (m) werden sie dafür höchstens verlängert.</summary>
    public const float TuckMore = 4f;

    /// <summary>Liegt p zwischen den Rändern von o, mindestens <paramref name="inside"/> m vom Rand? Ohne Rundung an den Enden
    /// (ein Weg, der die Straße geradeaus fortsetzt, liegt nicht auf ihr).</summary>
    /// <summary>So weit (m) neben der Linie liegt sicher keine Fahrbahn mehr (breiteste Vorlage samt Versatz).</summary>
    private const float WidestReach = 40f;
    private static bool OnRoad(Vector3 p, RoadEntry o, Func<RunEntry, float> halfWidth, float inside)
    {
        var q = new Vector2(p.X, p.Z);
        for (int i = 0; i + 1 < o.Points.Count; i++)
        {
            Vector2 a = P(o.Points[i]), b = P(o.Points[i + 1]), ab = b - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
            if (Vector2.DistanceSquared(q, a + ab * Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1)) > WidestReach * WidestReach) continue;
            var run = o.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? o.Runs[^1];
            var sh = Right(a, b) * CenterOf(run); float reach = halfWidth(run) - inside;
            float t = Vector2.Dot(q - a - sh, ab) / l2;
            if (t < 0 && i == 0 || t > 1 && i + 2 == o.Points.Count) continue;
            t = Math.Clamp(t, 0, 1);
            if (Vector2.Distance(q, a + sh + ab * t) >= reach) continue;
            if (MathF.Abs((float)(o.Points[i][1] + t * (o.Points[i + 1][1] - o.Points[i][1])) - p.Y) < 3f) return true;
        }
        return false;
    }

    /// <summary>Liegt ein Ende von <paramref name="o"/> auf dem Weg oder höchstens 1 m dahinter?</summary>
    private static bool EndsOn(RoadEntry o, RoadEntry way, Func<RunEntry, float> halfWidth) =>
        new[] { o.Points[0], o.Points[^1] }.Any(e => OnRoad(MapWriter.ToVector(e), way, halfWidth, -1));

    /// <summary>Senkt den Weg von a bis b (Laufmeter) unter die Straßen <paramref name="on"/>, beiderseits über 10 m auslaufend.</summary>
    private static void Dip(RoadEntry r, float a, float b, List<RoadEntry> on)
    {
        const float taper = 10f;
        foreach (float at in new[] { a - taper, a, b, b + taper })
        {
            double s = 0;
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                double l = Dist(r.Points[i], r.Points[i + 1]);
                if (at > s + 1.5 && at < s + l - 1.5)      // sonst liegt schon ein Punkt nah genug
                {
                    double t = (at - s) / l; var (p, q) = (r.Points[i], r.Points[i + 1]);
                    r.Points.Insert(i + 1, [p[0] + t * (q[0] - p[0]), p[1] + t * (q[1] - p[1]), p[2] + t * (q[2] - p[2])]);
                    foreach (var x in r.Runs) { if (x.From > i) x.From++; if (x.To > i) x.To++; }
                    break;
                }
                s += l;
            }
        }
        // nötige Senkung in der Stelle (die größte), daneben auslaufend
        float drop = 0, arc = 0; var pos = new float[r.Points.Count];
        for (int i = 0; i < pos.Length; i++)
        {
            if (i > 0) arc += Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
            pos[i] = arc;
            if (arc < a - 1.5f || arc > b + 1.5f) continue;
            foreach (var o in on) drop = MathF.Max(drop, (float)r.Points[i][1] - RoadHeight(o, P(r.Points[i])) + FootDrop);
        }
        for (int i = 0; i < pos.Length; i++)
        {
            float away = MathF.Max(0, MathF.Max(a - 1.5f - pos[i], pos[i] - b - 1.5f));
            r.Points[i][1] -= drop * MathF.Max(0, 1 - away / taper);
        }
    }

    private static float RoadHeight(RoadEntry o, Vector2 p)
    {
        float best = float.MaxValue, y = 0;
        for (int i = 0; i + 1 < o.Points.Count; i++)
        {
            Vector2 a = P(o.Points[i]), ab = P(o.Points[i + 1]) - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
            float t = Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1), d = Vector2.Distance(p, a + ab * t);
            if (d < best) { best = d; y = (float)(o.Points[i][1] + t * (o.Points[i + 1][1] - o.Points[i][1])); }
        }
        return y;
    }

    /// <summary>Fuß- und Radwege auf der Fläche eines Kreuzungs-Prefabs unter sie senken (sein Rand liegt nur ungefähr fest: herausgeschnitten
    /// bliebe davor leicht eine Lücke). <paramref name="lanes"/>: Spurmitten der Kreuzungen mit dem Abstand bis zum Fahrbahnrand.</summary>
    public static int FootUnderPrefabs(List<RoadEntry> roads, List<JunctionLane> lanes)
    {
        if (!FootToEdge) return 0;
        const float step = 0.5f, body = 1.3f;                  // halbe Wegbreite, knapp: Eine Berührung am Rand stört nicht
        int places = 0;
        foreach (var r in roads.Where(x => !x.Closed && x.Points.Count >= 2 && x.Runs.Any(IsFoot)))
        {
            const float pad = 6f;
            Vector2 lo = new((float)r.Points.Min(p => p[0]) - pad, (float)r.Points.Min(p => p[2]) - pad), hi = new((float)r.Points.Max(p => p[0]) + pad, (float)r.Points.Max(p => p[2]) + pad);
            var near = lanes.Where(o => o.Lane.Points.Min(p => p[0]) < hi.X && o.Lane.Points.Max(p => p[0]) > lo.X && o.Lane.Points.Min(p => p[2]) < hi.Y && o.Lane.Points.Max(p => p[2]) > lo.Y).ToList();
            if (near.Count == 0) continue;
            var spans = new List<(float A, float B, HashSet<RoadEntry> On)>(); float s0 = 0;
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                var a = MapWriter.ToVector(r.Points[i]); var b = MapWriter.ToVector(r.Points[i + 1]); float l = Vector2.Distance(P(r.Points[i]), P(r.Points[i + 1]));
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
                for (float t = 0; t < l && IsFoot(run) && !run.Bridge && !run.Tunnel; t += step)
                {
                    var p = Vector3.Lerp(a, b, t / l); var q = new Vector2(p.X, p.Z); float s = s0 + t;
                    foreach (var (o, edge, _) in near)
                    {
                        if (DistToRoad(o, q) >= edge + body || MathF.Abs(RoadHeight(o, q) - p.Y) >= 3) continue;
                        if (spans.Count > 0 && s - spans[^1].B < 8) { spans[^1].On.Add(o); spans[^1] = (spans[^1].A, s, spans[^1].On); }
                        else spans.Add((s, s, [o]));
                    }
                }
                s0 += l;
            }
            // Gehwege reichen an den Rand der Kreuzung heran: Dort nur, wo sie einen Arm queren
            foreach (var x in spans.Where(x => x.B - x.A >= (r.Runs.All(u => u.Service == "sidewalk") ? FootPiece : FootTouch))) { Dip(r, x.A, x.B, [.. x.On]); places++; }
        }
        return places;
    }

    /// <summary>Höchstens so weit (m) läuft ein Fußweg weiter, der vor einer Fahrbahn aufhört.</summary>
    public const float FootGap = 8f;

    /// <summary>
    /// Fuß- und Radwege, die in OSM an einer Straße oder Kreuzung enden, hören in der Karte mitunter ein paar Meter davor auf: Die Straße liegt
    /// dort neben ihrer Linie, oder der Weg ist ihr ausgewichen. Sie laufen geradeaus weiter bis unter den Fahrbahnrand, sonst zur nächsten
    /// Fahrbahn, wenn die höchstens 60° neben ihrer Richtung liegt. Eigene Gehwege ebenso, aber nur geradeaus bis an den Arm einer Kreuzung.
    /// Enden an einem durchgehenden Weg und offene Enden bleiben; hören mehrere Wege am selben Punkt auf, läuft der weiter, der am ehesten
    /// auf die Fahrbahn zuführt.
    /// </summary>
    /// <returns>Zahl der verlängerten Enden.</returns>
    public static int CloseFootGaps(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs, List<JunctionLane> lanes, Func<RunEntry, float> halfWidth)
    {
        if (!FootToEdge) return 0;
        // Fahrbahnen mit ihrem Rand neben der Linie, Fußwege
        var edges = new List<(Vector3 A, Vector3 B, float Half, bool Lane)>(); var ways = new List<(RoadEntry R, Vector2 A, Vector2 B)>();
        foreach (var o in roads.Where(o => !MapWriter.IsRail(o)))
            for (int i = 0; i + 1 < o.Points.Count; i++)
            {
                var a = MapWriter.ToVector(o.Points[i]); var b = MapWriter.ToVector(o.Points[i + 1]); var run = o.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? o.Runs[^1];
                if (IsFoot(run)) { ways.Add((o, new(a.X, a.Z), new(b.X, b.Z))); continue; }
                var sh = Right(new(a.X, a.Z), new(b.X, b.Z)) * CenterOf(run); edges.Add((a + new Vector3(sh.X, 0, sh.Y), b + new Vector3(sh.X, 0, sh.Y), halfWidth(run), false));
            }
        // bis 1,8 m neben der Spurmitte liegt sicher Asphalt (der Rand eines schmalen Arms ist näher als der eines breiten)
        foreach (var (l, edge, _) in lanes)
            for (int i = 0; i + 1 < l.Points.Count; i++) edges.Add((MapWriter.ToVector(l.Points[i]), MapWriter.ToVector(l.Points[i + 1]), MathF.Min(edge, 1.8f), true));
        var linked = pairs.SelectMany(p => new[] { (p.From, false), (p.To, true) }).ToHashSet();
        static float T(Vector2 p, Vector2 a, Vector2 b) { var ab = b - a; float l2 = ab.LengthSquared(); return l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1); }
        var found = new List<(RoadEntry R, bool AtStart, Vector2 P, Vector2 To, float Y, float Aim)>();
        foreach (var r in roads.Where(x => !x.Closed && x.Points.Count >= 2 && x.Runs.All(IsFoot)))
        {
            bool walk = r.Runs.All(u => u.Service == "sidewalk");
            foreach (bool atStart in new[] { true, false })
            {
                if (!walk && (atStart ? r.Start : r.End) is not { Kind: "node" or "trimmed" } || (atStart ? r.Runs[0] : r.Runs[^1]) is { Bridge: true } or { Tunnel: true }
                    || linked.Contains((r, atStart))) continue;
                var end = atStart ? r.Points[0] : r.Points[^1]; var p = P(end); float half = halfWidth(atStart ? r.Runs[0] : r.Runs[^1]);
                if (ways.Any(w => w.R != r && Vector2.Lerp(w.A, w.B, T(p, w.A, w.B)) is var f && Vector2.Distance(p, f) < 2 * half
                                  && (Vector2.Distance(f, P(w.R.Points[0])) > 0.5f || linked.Contains((w.R, true))) && (Vector2.Distance(f, P(w.R.Points[^1])) > 0.5f || linked.Contains((w.R, false))))) continue;
                const float pad = 20;
                var near = edges.Where(e => (e.Lane || !walk) && p.X > MathF.Min(e.A.X, e.B.X) - pad && p.X < MathF.Max(e.A.X, e.B.X) + pad && p.Y > MathF.Min(e.A.Z, e.B.Z) - pad && p.Y < MathF.Max(e.A.Z, e.B.Z) + pad).ToList();
                // nächster Fahrbahnrand: Abstand, Punkt auf der Linie, Höhe
                (float Gap, Vector2 To, float Y) Nearest(Vector2 q) => near.Select(e =>
                {
                    Vector2 a = new(e.A.X, e.A.Z), b = new(e.B.X, e.B.Z); float t = T(q, a, b); var f = Vector2.Lerp(a, b, t);
                    return (Vector2.Distance(q, f) - e.Half, f, e.A.Y + (e.B.Y - e.A.Y) * t);
                }).Where(x => MathF.Abs(x.Item3 - (float)end[1]) < 1.5f).DefaultIfEmpty((float.MaxValue, default, 0)).MinBy(x => x.Item1);
                var best = Nearest(p); var d = Vector2.Normalize(p - PointBack(r, atStart, 3));
                if (best.Gap is < 0.2f or > FootGap || float.IsNaN(d.X)) continue;
                Vector2? to = null; float y = 0;
                for (float s = 0.25f; s <= FootGap && to is null; s += 0.25f)
                    if (Nearest(p + d * s) is { } h && h.Gap <= -FootReach + 0.01f) (to, y) = (p + d * s, h.Y);
                if (to is null && !walk && Vector2.Normalize(best.To - p) is var u && Vector2.Dot(d, u) >= 0.5f) (to, y) = (p + u * (best.Gap + FootReach), best.Y);
                if (to is { } q) found.Add((r, atStart, p, q, y, Vector2.Dot(d, Vector2.Normalize(best.To - p))));
            }
        }
        var done = new List<Vector2>();
        foreach (var (r, atStart, p, q, y, _) in found.OrderByDescending(f => f.Aim))
        {
            if (done.Any(o => Vector2.Distance(o, p) < 3)) continue;
            done.Add(p);
            double[] point = [q.X, y - FootDrop, q.Y];
            if (Vector2.Distance(p, q) < 1.5f) { if (atStart) r.Points[0] = point; else r.Points[^1] = point; }
            else if (atStart) { r.Points.Insert(0, point); for (int i = 0; i < r.Runs.Count; i++) { if (i > 0) r.Runs[i].From++; r.Runs[i].To++; } }
            else { r.Points.Add(point); r.Runs[^1].To = r.Points.Count - 1; }
            r.LengthM = ArcLength(r);
        }
        return done.Count;
    }

    /// <summary>Ein Weg, der am Ende einer Straße seitlich abgeht, beginnt so weit (m) vor diesem Ende an ihrem Seitenrand (halbe Breite eines
    /// Trampelpfads samt weichem Rand), und so weit (m) reicht er unter ihren Rand.</summary>
    public const float SideStart = 1.2f, EndReach = 0.25f;

    /// <summary>Fuß- und Radwege, die am Ende einer Straße oder eines Feldwegs beginnen (eigener Knoten an derselben Stelle): Seitlich abgehende beginnen
    /// an ihrem Seitenrand, sonst lägen sie auf ihrer Ecke und stünden über das Ende hinaus; geradeaus führende genau an ihrem Ende. Auf Höhe der
    /// Straßenmitte: Der Rand der Fahrbahn und ihr Geländestreifen liegen etwas tiefer, unter ihnen verschwände der Weg stückweise.</summary>
    public static int FootFromRoadEnds(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        if (!FootToEdge) return 0;
        int n = 0;
        var ends = roads.Where(o => !o.Closed && o.Points.Count >= 2 && !o.Runs.All(IsFoot) && !MapWriter.IsRail(o))
                        .SelectMany(o => new[] { (Run: o.Runs[0], P: o.Points[0], Q: o.Points[1]), (Run: o.Runs[^1], P: o.Points[^1], Q: o.Points[^2]) }).ToList();
        foreach (var r in roads.Where(x => !x.Closed && x.Points.Count >= 2 && x.Runs.All(IsFoot)))
            foreach (bool atStart in new[] { true, false })
            {
                if ((atStart ? r.Start : r.End)?.Kind != "cut" || (atStart ? r.Runs[0] : r.Runs[^1]) is { Bridge: true } or { Tunnel: true }) continue;
                var p = atStart ? r.Points[0] : r.Points[^1]; var next = P(atStart ? r.Points[1] : r.Points[^2]);
                var at = ends.Where(e => Vector2.Distance(P(e.P), P(p)) < 0.3f && Math.Abs(e.P[1] - p[1]) < 1).ToList();
                if (at.Count != 1) continue;       // zwei Enden: die Straße läuft weiter, dort gilt FootUnderRoads
                var (run, end, before) = at[0]; float length = Vector2.Distance(P(before), P(end)), half = halfWidth(run);
                if (length < 2 * SideStart) continue;
                var inward = (P(before) - P(end)) / length; var away = Vector2.Normalize(next - P(end));
                var side = new Vector2(-inward.Y, inward.X); if (Vector2.Dot(side, away) < 0) side = -side;
                bool aside = Vector2.Dot(side, away) > 0.7f && Vector2.Dot(next - P(end), side) > half + 2;
                float back = aside ? SideStart : 0; var q = P(end) + inward * back;
                if (aside) q += side * (half - EndReach);
                double y = end[1] + (before[1] - end[1]) * back / length;
                double[] point = [q.X, y, q.Y];
                if (atStart) r.Points[0] = point; else r.Points[^1] = point;
                r.LengthM = ArcLength(r); n++;
            }
        return n;
    }

    /// <summary>Punkt des Wegs <paramref name="d"/> m vor seinem Ende (kürzer: das andere Ende).</summary>
    private static Vector2 PointBack(RoadEntry r, bool atStart, float d)
    {
        var pts = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList();
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            float l = Vector2.Distance(pts[i], pts[i + 1]);
            if (l >= d) return Vector2.Lerp(pts[i], pts[i + 1], d / l);
            d -= l;
        }
        return pts[^1];
    }

    public static int FootTeesPlaced;

    /// <summary>Fuß- und Radwege liegen nie auf einer Straße: Wo einer auf ihr endet oder sie quert (in OSM ein Punkt mitten in der Straße,
    /// kein Straßenende), wird er zwischen den Rändern herausgeschnitten; die Enden reichen <see cref="FootReach"/> m und
    /// <see cref="FootDrop"/> m tiefer unter den Rand. Sonst schienen er und sein Geländestreifen durch die Fahrbahn.</summary>
    /// <returns>Zahl der Stellen.</returns>
    public static int FootUnderRoads(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs, Func<RunEntry, float> halfWidth)
    {
        if (!FootToEdge) return 0;
        const float step = 0.1f;
        int places = 0;
        // Straßen, die an einem Weg enden, reichen nur unter dessen Rand
        var tees = FootTees.Apply(roads, halfWidth); FootTeesPlaced = tees.Count;
        var streets = roads.Where(o => !o.Runs.All(IsFoot) && !MapWriter.IsRail(o)).Select(o => (R: o,
            Lo: new Vector2((float)o.Points.Min(p => p[0]) - 12, (float)o.Points.Min(p => p[2]) - 12), Hi: new Vector2((float)o.Points.Max(p => p[0]) + 12, (float)o.Points.Max(p => p[2]) + 12))).ToList();
        foreach (var r in roads.Where(x => !x.Closed && x.Points.Count >= 2 && x.Runs.All(IsFoot)).ToList())
        {
            Vector2 lo = new((float)r.Points.Min(p => p[0]), (float)r.Points.Min(p => p[2])), hi = new((float)r.Points.Max(p => p[0]), (float)r.Points.Max(p => p[2]));
            var near = streets.Where(o => o.Lo.X < hi.X && o.Hi.X > lo.X && o.Lo.Y < hi.Y && o.Hi.Y > lo.Y
                                          && !pairs.Any(p => p.From == r && p.To == o.R || p.From == o.R && p.To == r)
                                          && !tees.Any(t => t.Street == o.R && t.Way == r)).Select(o => o.R).ToList();
            if (near.Count == 0) continue;
            float len = ArcLength(r), s0 = 0;
            var spans = new List<(float A, float B, HashSet<RoadEntry> On)>();
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                var a = MapWriter.ToVector(r.Points[i]); var b = MapWriter.ToVector(r.Points[i + 1]);
                float sl = Vector2.Distance(P(r.Points[i]), P(r.Points[i + 1]));
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
                for (float t = 0; t < sl && !run.Bridge && !run.Tunnel; t += step)
                {
                    var p = Vector3.Lerp(a, b, t / sl);
                    foreach (var o in near.Where(o => OnRoad(p, o, halfWidth, FootReach)))
                    {
                        float s = s0 + t;
                        // zwei Straßen mit weniger als einem Reststück dazwischen: eine Stelle
                        if (spans.Count > 0 && s - spans[^1].B < FootPiece) { spans[^1].On.Add(o); spans[^1] = (spans[^1].A, s, spans[^1].On); }
                        else spans.Add((s, s, [o]));
                    }
                }
                s0 += sl;
            }
            // Enden, die schon am Fahrbahnrand liegen, und kurze Berührungen bleiben
            spans.RemoveAll(x => x.B - x.A < FootTouch || x.A < FootPiece && r.Start?.Kind == "trimmed" || x.B > len - FootPiece && r.End?.Kind == "trimmed");
            places += spans.Count;
            // Endet die Straße selbst auf dem Weg, läuft er durch und taucht nur unter ihr Ende (herausgeschnitten bliebe hinter ihr eine Lücke)
            foreach (var x in spans.Where(x => x.A > FootPiece && x.B < len - FootPiece && x.On.All(o => EndsOn(o, r, halfWidth))).ToList())
            {
                Dip(r, x.A - 2, x.B + 2, x.On.ToList());   // samt halber Wegbreite an schrägen Rändern
                spans.Remove(x);
            }
            if (spans.Count == 0) continue;
            var keep = new List<(float A, float B, List<RoadEntry>? At, List<RoadEntry>? To)>();
            float from = 0; List<RoadEntry>? prev = null;
            foreach (var x in spans)
            {
                if (x.A - from >= FootPiece) keep.Add((from, x.A, prev, x.On.ToList()));
                from = x.B; prev = x.On.ToList();
            }
            if (len - from >= FootPiece) keep.Add((from, len, prev, null));
            var pieces = keep.Select((k, n) =>
            {
                var e = new RoadEntry
                {
                    Id = n == 0 ? r.Id : $"{r.Id}u{n}", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Start = r.Start, End = r.End,
                    Points = r.Points.Select(p => (double[])p.Clone()).ToList(), Runs = r.Runs.Select(x => x.Span(x.From, x.To)).ToList(),
                };
                foreach (var (atStart, cut, on) in new[] { (true, k.A, k.At), (false, len - k.B, k.To) })
                {
                    if (on is null) continue;
                    CutEnd(e, atStart, cut);
                    var main = on.MinBy(o => DistToRoad(o, P(atStart ? e.Points[0] : e.Points[^1])))!;
                    SquareEndReach(e, atStart, main, halfWidth);
                    LiftEnd(e, atStart, on, perpendicular: false, lift: -FootDrop);
                    if (atStart) e.Start = new EndInfo { Kind = "trimmed" }; else e.End = new EndInfo { Kind = "trimmed" };
                }
                e.LengthM = ArcLength(e);
                return e;
            }).ToList();
            // Verbindungen zu anderen Wegen an den Enden, die geblieben sind
            var first = keep.Count > 0 && keep[0].At is null ? pieces[0] : null; var last = keep.Count > 0 && keep[^1].To is null ? pieces[^1] : null;
            for (int i = pairs.Count - 1; i >= 0; i--)
            {
                var (f, t) = pairs[i]; if (f != r && t != r) continue;
                f = f == r ? last! : f; t = t == r ? first! : t;
                if (f is null || t is null) pairs.RemoveAt(i); else pairs[i] = (f, t);
            }
            int at = roads.IndexOf(r); roads.RemoveAt(at); roads.InsertRange(at, pieces);
        }
        return places;
    }

    /// <summary>Vor der Planung der Kreuzungen: gesperrte bzw. abgeschnittene Stichwege, die frei auf einer
    /// Autobahn/Rampe enden und zum Kürzen bis an den Fahrbahnrand zu kurz sind (wie in <see cref="TrimStubs"/>,
    /// mit <see cref="PreDropMargin"/> m Spielraum für das spätere Auseinanderrücken), weglassen – sonst
    /// bekäme die Kreuzung an ihrem anderen Ende einen Arm, der in die Autobahn ragt.</summary>
    public static int PreDropStubs(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        NoPrefabNodes.Clear();
        RampLinks.Clear();
        var ends = new Dictionary<long, int>();
        foreach (var r0 in roads)
            foreach (var e0 in new[] { r0.Start, r0.End })
                if (e0?.Kind == "node" && e0.OsmNode is long id) ends[id] = ends.GetValueOrDefault(id) + 1;
        var major = roads.Where(r => r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")).ToList();
        var drop = new List<RoadEntry>();
        foreach (var r in roads)
        {
            if (major.Contains(r)) continue;
            foreach (var atStart in new[] { true, false })
            {
                var end = atStart ? r.Start : r.End;
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                if (run.Access is null && end?.Kind != "cut") continue;
                if (end?.Kind == "node" && end.OsmNode is long en && ends.GetValueOrDefault(en) > 1) continue;
                var pt = atStart ? r.Points[0] : r.Points[^1];
                var p = P(pt);
                float hw = halfWidth(run);
                var near = major.Where(o => Touches(p, hw + 2f, o, halfWidth) && SameLevelNear(p, (float)pt[1], o)).ToList();
                if (near.Count == 0) continue;
                float need = near.Max(o => NeededTrim(r, atStart, o, -(o.Runs.All(x => x.Highway is "motorway_link" or "trunk_link") ? SteepOverlapLink : SteepOverlap), halfWidth, step: 0.1f, crossing: end?.Kind == "cut"));
                if (Environment.GetEnvironmentVariable("OSM2ETS_STUBDBG") is not null)
                    Console.Error.WriteLine($"STUB {r.Id} at ({p.X:0},{p.Y:0}) need {need:0.0} arc {ArcLength(r):0}");
                // am anderen Ende eine Kreuzung (≥ 3 Wegenden): ihr Prefab-Arm braucht selbst Platz
                var other = atStart ? r.End : r.Start;
                bool junction = other?.Kind == "node" && other.OsmNode is long on && ends.GetValueOrDefault(on) >= 3;
                // kleine Einmündung (Arm knapp 9 m) statt eines Landstraßen-Prefabs
                float arm = junction && Junctions.OnePavedNodes.Contains(other!.OsmNode!.Value) ? PreDropSmallArm : PreDropArm;
                if (junction && need <= MaxTrim && ArcLength(r) >= need + 3 + PreDropMargin && ArcLength(r) < need + 3 + arm)
                {
                    // reicht für den Weg, nicht für einen Prefab-Arm: Kreuzung ohne Prefab, Weg bleibt
                    NoPrefabNodes.Add(((atStart ? r.End : r.Start)!.OsmNode)!.Value);
                    warnings.Add($"Info: Stichweg {r.Id} bei ({p.X:0},{p.Y:0}) zu kurz für einen Kreuzungsarm – Kreuzung ohne Prefab");
                    break;
                }
                if (need > MaxTrim || ArcLength(r) < need + 3 + (junction ? arm : PreDropMargin))
                {
                    drop.Add(r);
                    warnings.Add($"Info: Stichweg {r.Id} weggelassen bei ({p.X:0},{p.Y:0}) – endet auf der Autobahn, zu kurz zum Kürzen");
                    break;
                }
            }
        }
        roads.RemoveAll(drop.Contains);
        return drop.Count;
    }

    /// <summary>Kreuzungen, die kein Prefab bekommen (Stichweg zu kurz für einen Arm, aber lang genug für sich).</summary>
    public static readonly HashSet<long> NoPrefabNodes = [];
    /// <summary>Spielraum (m) beim Weglassen vor der Kreuzungsplanung; mit einer Kreuzung am anderen Ende
    /// (Prefab-Arm) mehr – reicht nur der kleinere, bleibt der Weg und die Kreuzung bekommt kein Prefab.</summary>
    public const float PreDropMargin = 2f, PreDropArm = 17f, PreDropSmallArm = 9f;

    /// <summary>Gesperrte Zufahrten an Autobahn/Rampe kürzen bzw. mit Übergangsspur versehen. Läuft erst
    /// nach dem Auseinanderrücken der Richtungsfahrbahnen (CarriagewaySeparation), damit die Lage der
    /// Autobahn stimmt (vorher verschob sich die Autobahn danach noch um bis zu ~2 m zur Zufahrt hin).</summary>
    public static int TrimStubs(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs,
                                Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        int trimmed = 0;
        var byNode = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r0 in roads)
            foreach (var st in new[] { true, false })
            {
                var e0 = st ? r0.Start : r0.End;
                if (e0?.Kind is "node" or "trimmed" && e0.OsmNode is long id)
                {
                    if (!byNode.TryGetValue(id, out var l)) byNode[id] = l = [];
                    l.Add((r0, st));
                }
            }
        // Gesperrte Zufahrten (access=no|private) und abgeschnittene Wege, die frei an einer Autobahn/Rampe
        // enden (keine Kreuzung, Fahrbahn bleibt ungeteilt): bis an den Fahrbahnrand zurücknehmen
        var major = roads.Where(r => r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")).ToList();
        var drop = new HashSet<RoadEntry>();
        foreach (var r in roads)
            foreach (var atStart in new[] { true, false })
            {
                var end = atStart ? r.Start : r.End;
                var run = atStart ? r.Runs[0] : r.Runs[^1];
                // auch Wege, die in OSM weiterführen, in der Karte aber hier abgeschnitten sind ("cut"): sie
                // haben keine Einmündung und dürfen höchstens bis an den Rand (Standstreifen) reichen
                if (major.Contains(r) || run.Access is null && end?.Kind != "cut") continue;
                // an einem Knoten, an dem auch eine andere Straße endet: echte Einmündung, bleibt
                if (end?.Kind == "node" && end.OsmNode is long en && byNode.TryGetValue(en, out var at) && at.Count > 1) continue;
                var p = P(atStart ? r.Points[0] : r.Points[^1]);
                float hw = halfWidth(run);
                // nur Fahrbahnen auf gleicher Höhe (nicht die Brücke darüber / den Tunnel darunter)
                float py = (float)(atStart ? r.Points[0] : r.Points[^1])[1];
                var near = roads.Where(o => o != r && !drop.Contains(o) && Touches(p, hw + 2f, o, halfWidth) && SameLevelNear(p, py, o)).ToList();
                // nur an Autobahn/Kraftstraße kürzen; ein Ende an einem Feldweg o. Ä. (gemeinsamer
                // OSM-Knoten mitten im Weg) bleibt, wie es ist
                if (near.Count == 0 || !near.Any(major.Contains)) continue;
                near = near.Where(major.Contains).ToList();
                float need = 0;
                // Winkel der Zufahrt zur Autobahn: steil (≥ 45°) → rechtwinklig 0,3 m in den Modellrand;
                // flach → dort abschneiden, wo sie weit genug von der Autobahn weg ist, und mit einem
                // geraden Stück unter ShallowTurnDeg bis an den Rand führen (wie eine Einmündung auf den
                // Standstreifen, ohne Spur entlang der Autobahn)
                var dirEnd = EndDirFar(r, atStart, 15f);
                var tgM = NearestDir(near[0], p);
                bool shallow = dirEnd != Vector2.Zero && tgM != Vector2.Zero && MathF.Abs(Vector2.Dot(dirEnd, tgM)) > 0.7f;
                if (shallow)
                {
                    var target = near.Where(major.Contains).DefaultIfEmpty(near[0]).MinBy(x => DistToRoad(x, p))!;
                    // an Rampen (schmaler Seitenstreifen): im Bogen rechtwinklig an die Randlinie, kein Stück der Zufahrt auf der Fahrspur
                    bool ramp = near.All(o => o.Runs.All(x => x.Highway is "motorway_link" or "trunk_link" && LaneHalf(x) > 0));
                    if (ramp && RampEnd(r, atStart, target, halfWidth, out float bent))
                    {
                        LiftEnd(r, atStart, near, perpendicular: false, lift: StubLift);
                        SplitAtEdge(r, atStart, target, halfWidth, StubLift);
                        Pin(r, atStart);
                        fitted.Add((r, atStart));
                        warnings.Add($"Info: gesperrte Zufahrt {r.Id} im Bogen an die Randlinie der Rampe geführt ({bent:0} m gekürzt) bei ({p.X:0},{p.Y:0})");
                        trimmed++;
                        continue;
                    }
                    if (!ramp && ShallowEnd(r, atStart, target, halfWidth, out float cut))
                    {
                        LiftEnd(r, atStart, near, perpendicular: false, lift: StubLift);
                        SplitAtEdge(r, atStart, target, halfWidth, StubLift);
                        Pin(r, atStart);
                        fitted.Add((r, atStart));
                        warnings.Add($"Info: gesperrte Zufahrt {r.Id} schräg an den Autobahnrand geführt ({cut:0} m gekürzt) bei ({p.X:0},{p.Y:0})");
                        trimmed++;
                        continue;
                    }
                }
                // an Rampen bis an die Randlinie (weiße Linie) der Fahrspuren: beide Ecken des Endes außerhalb der Spuren
                // (Autobahn: wie bisher in den Seitenstreifen)
                bool toLine = near.All(o => o.Runs.All(x => x.Highway is "motorway_link" or "trunk_link" && LaneHalf(x) > 0));
                foreach (var o in near)
                    need = MathF.Max(need, toLine
                        ? NeededTrimToLine(r, atStart, o, hw, end?.Kind == "cut")
                        : NeededTrim(r, atStart, o, -(o.Runs.All(x => x.Highway is "motorway_link" or "trunk_link") ? SteepOverlapLink : SteepOverlap), halfWidth, step: 0.1f, crossing: end?.Kind == "cut"));
                if (need > MaxTrim || ArcLength(r) < need + 3)
                {
                    // zu kurz: ganz weglassen statt auf der Fahrbahn liegen lassen – nur wenn das
                    // andere Ende frei ist (sonst hinge eine Kreuzung daran)
                    { drop.Add(r); warnings.Add($"Gesperrte Zufahrt {r.Id} weggelassen bei ({p.X:0},{p.Y:0}) – zu kurz zum Kürzen"); }
                    continue;
                }
                CutEnd(r, atStart, need);
                LiftEnd(r, atStart, near, perpendicular: !shallow, lift: StubLift);
                DropShortSegments(r, 1.28);
                if (!toLine) SquareEndReach(r, atStart, near[0], halfWidth);
                SplitAtEdge(r, atStart, near[0], halfWidth, StubLift);
                Pin(r, atStart);
                fitted.Add((r, atStart));
                warnings.Add($"Info: gesperrte Zufahrt {r.Id} am Fahrbahnrand um {need:0} m gekürzt bei ({p.X:0},{p.Y:0})");
                trimmed++;
            }
        // Höhen fertiger Enden wiederherstellen (die Angleichung am anderen Ende einer kurzen Zufahrt
        // reicht bis hierher und hob/senkte sie wieder)
        foreach (var (pt, y) in pinned) pt[1] = y;
        pinned.Clear();
        // an einer Kreuzung ohne Prefab angeschlossene Abzweige: Höhe zwischen den beiden Enden
        // gleichmäßig führen (sonst Stufe dort, wo die Anpassungen beider Enden aufeinandertreffen)
        foreach (var (r, joinAtStart) in Ramps)
        {
            if (r.Points.Count < 3 || r.Runs.Any(x => x.Bridge || x.Tunnel)) continue;
            double total = 0; var acc = new double[r.Points.Count];
            for (int i = 1; i < r.Points.Count; i++) acc[i] = total += Dist(r.Points[i - 1], r.Points[i]);
            if (total < 1) continue;
            double y0 = r.Points[0][1], y1 = r.Points[^1][1];
            // am Anschluss eben auf Höhe der Straße, zum anderen Ende hin steiler (Böschung zur Autobahn):
            // quadratisch, unten doppelte mittlere Steigung
            double yJ = joinAtStart ? y0 : y1, yO = joinAtStart ? y1 : y0;
            // mit der Autobahn verbunden (anderes Ende an ihren Rand geführt) und die Straße am Knoten höher:
            // das Höhenmodell (30 m) verschmiert Böschungen/Hügel zwischen den Fahrbahnen und hebt die
            // Straße an – Straße am Knoten auf Autobahnhöhe senken, über BlendLength auslaufend
            if (fitted.Any(f => f.Road == r && f.AtStart != joinAtStart)
                && RampJoins.FirstOrDefault(j => j.Road == r) is { Road: not null } join)
            {
                double lower = yJ - RampLift - yO;
                if (lower > MinDrop && lower <= MaxDrop)
                {
                    foreach (var o in join.Others)
                    {
                        if (o.Runs.Any(x => x.Bridge || x.Tunnel) || o.Points.Count < 2) continue;
                        bool st = Vector2.Distance(P(o.Points[0]), join.Node) <= Vector2.Distance(P(o.Points[^1]), join.Node);
                        var pts = st ? o.Points : Enumerable.Reverse(o.Points).ToList();
                        double len = 0; for (int i = 1; i < pts.Count; i++) len += Dist(pts[i - 1], pts[i]);
                        double blend = Math.Min(BlendLength, len);
                        double s0 = 0;
                        for (int i = 0; i < pts.Count; i++)
                        {
                            if (i > 0) s0 += Dist(pts[i - 1], pts[i]);
                            if (s0 >= blend) break;
                            double w = 1 - s0 / blend; w = w * w * (3 - 2 * w);
                            pts[i][1] -= lower * w;
                        }
                        LoweredRoads++;
                    }
                    yJ -= lower;
                    if (joinAtStart) r.Points[0][1] = yJ; else r.Points[^1][1] = yJ;
                }
            }
            for (int i = 1; i < r.Points.Count - 1; i++)
            {
                double u = joinAtStart ? acc[i] / total : 1 - acc[i] / total;
                r.Points[i][1] = yJ + (yO - yJ) * (u * u);
            }
        }
        Ramps.Clear();
        // Punkte gesperrter Zufahrten auf der Autobahnfahrbahn (Ende, Randpunkt) höchstens StubLift über
        // deren Oberfläche (linear zwischen den Stützpunkten der Autobahn); vorher übernahm der Randpunkt die
        // Höhe des Zufahrtsverlaufs und lag einige Zentimeter über der Fahrbahn
        foreach (var (r, fAtStart) in fitted)
            foreach (var pt in r.Points)
            {
                bool isEnd = pt == (fAtStart ? r.Points[0] : r.Points[^1]);
                if (Environment.GetEnvironmentVariable("OSM2ETS_CLAMPDBG") == r.Id) Console.Error.WriteLine($"CLAMP {r.Id} ({pt[0]:0.0},{pt[2]:0.0}) y {pt[1]:0.00} end {isEnd}");
                var p = P(pt);
                foreach (var o in major)
                {
                    if (o == r) continue;
                    // nur der nächste Abschnitt (sonst liefert ein Nachbarabschnitt mit t = 0/1 eine falsche Höhe)
                    int bi = -1; float bd = float.MaxValue, bt = 0;
                    for (int i = 0; i + 1 < o.Points.Count; i++)
                    {
                        var a = P(o.Points[i]); var b = P(o.Points[i + 1]);
                        var ab = b - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                        float t = Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
                        float dd = Vector2.Distance(p, a + ab * t);
                        if (dd < bd) { bd = dd; bi = i; bt = t; }
                    }
                    if (bi < 0) continue;
                    var run = o.Runs.FirstOrDefault(x => x.From <= bi && bi < x.To) ?? o.Runs[0];
                    if (bd > halfWidth(run) + MathF.Abs(CenterOf(run)) + 1f) continue;
                    double h = o.Points[bi][1] + (o.Points[bi + 1][1] - o.Points[bi][1]) * bt;
                    if (Math.Abs(pt[1] - h) > 1.5) continue;       // Brücke/Tunnel
                    // das Ende selbst genau auf StubLift (auch anheben: an der Randlinie liegt es im Seitenstreifen)
                    if (pt[1] > h + StubLift || isEnd && pt[1] < h + StubLift) { pt[1] = h + StubLift; StubPointsLowered++; }
                }
            }
        // an beiden Enden an Autobahn/Rampe angepasst: Verbindung zwischen zwei Fahrbahnen des Netzes –
        // befahrbar (keine Sperren), als Geheimstraße
        Through.Clear();
        foreach (var g in fitted.GroupBy(f => f.Road)) if (g.Select(f => f.AtStart).Distinct().Count() == 2) Through.Add(g.Key);
        fitted.Clear();
        if (drop.Count > 0)
        {
            roads.RemoveAll(drop.Contains);
            pairs.RemoveAll(p => drop.Contains(p.From) || drop.Contains(p.To));
            warnings.Add($"Info: {drop.Count} gesperrte Zufahrten an der Autobahn zu kurz zum Kürzen – weggelassen");
        }
        return trimmed;
    }

    /// <summary>Offene Enden (Sichtstück, das mitten im Weg aufhört), die längs auf einer anderen Fahrbahn liegen: zurücknehmen, bis zwischen
    /// den Rändern <see cref="LooseGap"/> m frei sind. Zwei Feldwege dicht nebeneinander, von denen der eine dort nur ein Stück gezeigt wird,
    /// lagen sonst bis zum Schnitt übereinander. Höchstens <see cref="LooseMax"/> m, mindestens <see cref="LooseKeep"/> m bleiben. Nach allen
    /// Änderungen der Lage, vor dem Schreiben.</summary>
    public static int TrimLooseEnds(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        int n = 0;
        foreach (var r in roads)
            foreach (bool st in new[] { true, false })
            {
                if ((st ? r.Start : r.End)?.Kind != "cut" || r.Closed || r.Role != MappingConfig.VisibleRole || !styles.TryGetValue(r, out var own) || own.Length != r.Points.Count - 1) continue;
                float total = (float)ArcLength(r), half = own[st ? 0 : ^1].Width / 2 + MathF.Abs(own[st ? 0 : ^1].Offset);
                var e = P(st ? r.Points[0] : r.Points[^1]);
                var near = roads.Where(o => o != r && !o.Closed && styles.ContainsKey(o) && DistToRoad(o, e) < LooseMax + 15).ToList();
                // überlappt an der Stelle s (m vom Ende) eine Fahrbahn, die etwa in dieselbe Richtung läuft (Kosinus mindestens along)?
                bool Covered(float s, float along)
                {
                    var p = Junctions.PointAlong(r, st, s); var d = Junctions.PointAlong(r, st, MathF.Min(total, s + 2)) - Junctions.PointAlong(r, st, MathF.Max(0, s - 2));
                    if (d.LengthSquared() < 0.01f) return false;
                    d = Vector2.Normalize(d); double y = Junctions.HeightAt(r, st, s);
                    foreach (var o in near)
                    {
                        var os = styles[o];
                        for (int i = 0; i + 1 < o.Points.Count && i < os.Length; i++)
                        {
                            var a = P(o.Points[i]); var b = P(o.Points[i + 1]); var ab = b - a; float l2 = ab.LengthSquared();
                            if (l2 < 1e-4f || MathF.Abs(Vector2.Dot(ab / MathF.Sqrt(l2), d)) < along) continue;
                            float t = Vector2.Dot(p - a, ab) / l2;
                            if (t is < 0 or > 1 || Vector2.Distance(p, a + ab * t) >= half + os[i].Width / 2 + MathF.Abs(os[i].Offset) + LooseGap) continue;
                            if (Math.Abs(o.Points[i][1] + (o.Points[i + 1][1] - o.Points[i][1]) * t - y) < 2) return true;
                        }
                    }
                    return false;
                }
                if (!Enumerable.Range(0, 6).Any(k => Covered(k, 0.94f))) continue;
                float cut = 0;
                for (float s = 0; s <= LooseMax && s < total; s += 0.5f) if (Covered(s, 0.5f)) cut = s + 0.5f; else if (s > cut + 5) break;
                // Punkt an Punkt mit dem Ende der anderen, nichts darüber hinaus: Er setzt sie fort, gekürzt bliebe ein Streifen Gelände
                if (cut <= 0.5f && near.Any(o => Vector2.Distance(e, P(o.Points[0])) < 0.1f || Vector2.Distance(e, P(o.Points[^1])) < 0.1f)) continue;
                if (cut <= 0 || cut >= LooseMax || total - cut < LooseKeep) continue;
                // Punkte und Stile gemeinsam kürzen
                var pts = st ? r.Points : Enumerable.Reverse(r.Points).ToList(); var sty = st ? own : Enumerable.Reverse(own).ToArray();
                double acc = 0; int seg = 0;
                while (acc + Dist(pts[seg], pts[seg + 1]) < cut) { acc += Dist(pts[seg], pts[seg + 1]); seg++; }
                double len = Dist(pts[seg], pts[seg + 1]), f = (cut - acc) / Math.Max(1e-6, len);
                if (len * (1 - f) < 1.5 && seg + 2 < pts.Count) { seg++; f = 0; }
                var rest = new List<double[]> { pts[seg].Zip(pts[seg + 1], (a, b) => a + (b - a) * f).ToArray() };
                rest.AddRange(pts.Skip(seg + 1));
                int gone = r.Points.Count - rest.Count, last = rest.Count - 1;
                var ks = sty.Skip(seg).ToArray();
                if (st) r.Runs = [.. r.Runs.Where(x => x.To > gone).Select(x => x.Span(Math.Max(0, x.From - gone), x.To - gone))];
                else { rest.Reverse(); Array.Reverse(ks); r.Runs = [.. r.Runs.Where(x => x.From < last).Select(x => x.Span(x.From, Math.Min(x.To, last)))]; }
                r.Points = rest; styles[r] = ks; r.LengthM = ArcLength(r);
                n++;
            }
        return n;
    }
    public const float LooseGap = 0.3f, LooseMax = 70f, LooseKeep = 20f;

    /// <summary>So weit (m) ragt eine steil auftreffende gesperrte Zufahrt in den Modellrand der Autobahn.</summary>
    public const float SteepOverlap = 2.6f;
    /// <summary>An Rampen (schmalerer Randstreifen): so weit in den Modellrand.</summary>
    public const float SteepOverlapLink = 0.5f;   // so weit ragt eine steile Zufahrt in den Modellrand (Kiesstreifen bis zum Asphalt)
    /// <summary>Flache Zufahrt: Winkel (Grad) des geraden Endstücks zur Autobahn.</summary>
    public const float ShallowTurnDeg = 50f;
    /// <summary>Flache Zufahrt: Länge (m) des geraden Endstücks.</summary>
    public const float ShallowTurnLen = 10f;
    /// <summary>Flache Zufahrt: Mitte ihres Endes so weit (m) innerhalb des Modellrands der Autobahn.</summary>
    public const float ShallowOverlap = 0.3f;
    /// <summary>Höchstens so viel (m) der Zufahrt wird für das Endstück weggenommen.</summary>
    public const float ShallowMaxCut = 90f;
    /// <summary>Endstück flacher Zufahrten so viel (m) über der Autobahn (sonst scheint Gelände durch).</summary>
    public const float TransitionLift = 0.005f;
    /// <summary>Gesperrte Zufahrten enden so hoch (m) relativ zur Autobahnfahrbahn (negativ: knapp darunter, ragt nicht heraus).</summary>
    public const float StubLift = 0.02f;
    /// <summary>Randlinien der Fahrspuren links/rechts der ETS2-Linie (m, nach LaneCentering), (0,0) unbekannt.</summary>
    public static Func<RunEntry, (float L, float R)> LaneExt = _ => (0, 0);
    public static float LaneHalf(RunEntry run) { var (l, r) = LaneExt(run); return (l + r) / 2; }
    /// <summary>Gemessen an den Vorlagenmodellen (ETS2 1.61, siehe mapping.jsonc), x des Modells: −L … +R.</summary>
    public static (float L, float R) LaneExtOf(string roadType) => roadType switch
    {
        "ger2" => (4.65f, 0.25f), "ger10" => (4.65f, 0.15f), "ger13" => (4.45f, 4.65f), "ger16" or "ger17" => (8.94f, 4.66f), "ger18" => (8.95f, 9.15f), _ => (0f, 0f),
    };

    /// <summary>
    /// Kürzung, bis beide Ecken des quer abgeschnittenen Endes (halbe Breite <paramref name="hw"/>) außerhalb der
    /// Fahrspuren von <paramref name="o"/> liegen (an der Randlinie). Bei „cut“-Enden jenseits der Fahrbahn
    /// auch bis hinter eine Querung.
    /// </summary>
    private static float NeededTrimToLine(RoadEntry r, bool atStart, RoadEntry o, float hw, bool crossing)
    {
        var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        bool In(Vector2 p)
        {
            for (int i = 0; i + 1 < o.Points.Count; i++)
            {
                var run = o.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? o.Runs[0];
                var a = P(o.Points[i]); var b = P(o.Points[i + 1]);
                var ab = b - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                float t = Vector2.Dot(p - a, ab) / l2;
                if (t < -0.02f || t > 1.02f) continue;
                float side = Vector2.Dot(p - (a + ab * Math.Clamp(t, 0, 1)), Right(a, b));
                var (l, r) = LaneExt(run);
                if (side > -l + Tolerance && side < r - Tolerance) return true;
            }
            return false;
        }
        float acc = 0; bool touched = false;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var a = P(pts[i]); var b = P(pts[i + 1]);
            float len = Vector2.Distance(a, b);
            if (len < 1e-4f) continue;
            var d = (b - a) / len; var n = new Vector2(-d.Y, d.X);
            for (float t = 0; t < len; t += 0.1f)
            {
                var p = a + d * t;
                bool tc = In(p + n * hw) || In(p - n * hw) || In(p);
                if (tc) touched = true;
                else if (touched || !crossing) return acc + t;
                else if (acc + t > CrossLook) return 0;
            }
            acc += len;
            if (acc > MaxTrim + 1) return acc;
        }
        return touched ? acc : 0;
    }
    public static int StubPointsLowered;
    /// <summary>Höchste Steigung (Anteil) beim Angleichen eines Zufahrtsendes an die Autobahnhöhe.</summary>
    public const double LiftGrade = 0.05;
    public static int Transitions;

    private static float DistToRoad(RoadEntry o, Vector2 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i < o.Points.Count - 1; i++) best = MathF.Min(best, DistPointSeg(p, P(o.Points[i]), P(o.Points[i + 1])));
        return best;
    }

    /// <summary>Lage eines Punkts zur Achse der Straße o: Abstand, Abstand des Modellrands auf seiner
    /// Seite (halbe Breite ± Modellversatz), Fußpunkt, Richtung und Höhe der Achse dort.</summary>
    private static (float Dist, float Edge, Vector2 Foot, Vector2 Tg, float Y) AxisRel(RoadEntry o, Vector2 q, Func<RunEntry, float> halfWidth)
    {
        (float, float, Vector2, Vector2, float) res = (float.MaxValue, 0, q, Vector2.Zero, 0);
        for (int i = 0; i < o.Points.Count - 1; i++)
        {
            var a = P(o.Points[i]); var b = P(o.Points[i + 1]);
            var ab = b - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
            float t = Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1);
            var f = a + ab * t; float d = Vector2.Distance(q, f);
            if (d >= res.Item1) continue;
            var run = o.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? o.Runs[0];
            float side = Vector2.Dot(q - f, Right(a, b)) >= 0 ? 1 : -1;
            res = (d, halfWidth(run) + side * CenterOf(run), f, ab / MathF.Sqrt(l2),
                   (float)(o.Points[i][1] + (o.Points[i + 1][1] - o.Points[i][1]) * t));
        }
        return res;
    }

    /// <summary>Flach auftreffende gesperrte Zufahrt (Annäherung unter 45°): an der Stelle abschneiden,
    /// an der sie ShallowTurnLen·sin(ShallowTurnDeg) außerhalb des Modellrands der Autobahn liegt, und von
    /// dort mit einem geraden Stück unter ShallowTurnDeg in Fahrtrichtung bis an den Rand führen (Mitte
    /// ShallowOverlap m innerhalb). Ergebnis: Einmündung schräg auf den Standstreifen, keine Spur entlang
    /// der Autobahn. false, wenn die Zufahrt dafür nicht weit genug von der Autobahn wegführt.</summary>
    private static bool ShallowEnd(RoadEntry r, bool atStart, RoadEntry o, Func<RunEntry, float> halfWidth, out float cut)
    {
        cut = 0;
        float sinA = MathF.Sin(ShallowTurnDeg * MathF.PI / 180f), cosA = MathF.Cos(ShallowTurnDeg * MathF.PI / 180f);
        // stumpfe Ecke des quer abgeschnittenen Endes soll den Rand erreichen: keine Erdlücke
        float ov = halfWidth(atStart ? r.Runs[0] : r.Runs[^1]) * cosA + ShallowOverlap;
        float needOut = ShallowTurnLen * sinA - ov;   // Abstand außerhalb des Rands am Knickpunkt
        int n = r.Points.Count;
        Vector2 Pt(int k) => P(atStart ? r.Points[k] : r.Points[n - 1 - k]);
        float Out(Vector2 q) { var a = AxisRel(o, q, halfWidth); return a.Dist - a.Edge; }
        float acc = 0, prevOut = Out(Pt(0));
        float? arc = null;
        for (int k = 1; k < n; k++)
        {
            var q0 = Pt(k - 1); var q1 = Pt(k);
            float seg = Vector2.Distance(q0, q1);
            float o1 = Out(q1);
            if (o1 >= needOut)
            {
                float t = o1 - prevOut > 1e-3f ? Math.Clamp((needOut - prevOut) / (o1 - prevOut), 0, 1) : 1;
                arc = acc + seg * t;
                break;
            }
            acc += seg; prevOut = o1;
            if (acc > ShallowMaxCut) break;
        }
        if (arc is not float a1 || a1 > ShallowMaxCut || ArcLength(r) < a1 + 5) return false;
        CutEnd(r, atStart, a1);
        // Knickpunkt (neues Ende) und Fahrtrichtung dorthin
        var e = atStart ? r.Points[0] : r.Points[^1];
        var p1 = P(e);
        var prev = P(atStart ? r.Points[1] : r.Points[^2]);
        var rel = AxisRel(o, p1, halfWidth);
        var nOut = p1 - rel.Foot; if (nOut.LengthSquared() < 1e-4f || rel.Tg == Vector2.Zero) return false;
        nOut = Vector2.Normalize(nOut);
        float sg = Vector2.Dot(p1 - prev, rel.Tg) >= 0 ? 1 : -1;
        var u = rel.Tg * (sg * cosA) - nOut * sinA;
        var end = p1 + u * ShallowTurnLen;
        // auf den Rand nachführen (Autobahn kann gebogen sein)
        var re = AxisRel(o, end, halfWidth);
        var ne = end - re.Foot;
        if (ne.LengthSquared() > 1e-4f) end += Vector2.Normalize(ne) * ((re.Edge - ov) - re.Dist);
        var add = new double[] { end.X, e[1], end.Y };   // Höhe setzt LiftEnd
        if (atStart)
        {
            r.Points.Insert(0, add);
            foreach (var run in r.Runs) { if (run != r.Runs[0]) run.From += 1; run.To += 1; }
        }
        else
        {
            r.Points.Add(add);
            r.Runs[^1].To += 1;
        }
        cut = a1;
        Transitions++;
        return true;
    }

    /// <summary>Bogen einer flach auf eine Rampe treffenden gesperrten Zufahrt: Halbmesser (m), gerades Stück dahinter (m), Abstand des Endes
    /// von der Randlinie (m), höchstens so viel (m) wird dafür weggenommen.</summary>
    public const float RampBend = 8f, RampStraight = 1.5f, RampLineGap = 0.45f, RampMaxCut = 45f;

    /// <summary>Flach auf eine Rampe treffende gesperrte Zufahrt: so weit zurücknehmen, dass sie in einem Bogen rechtwinklig vor die Rampe
    /// schwenkt und gerade an deren Randlinie endet. Die Endkante liegt dann längs der Linie, keine Ecke ragt auf die Fahrspur. false, wenn sie
    /// dafür nicht weit genug von der Rampe wegführt.</summary>
    private static bool RampEnd(RoadEntry r, bool atStart, RoadEntry o, Func<RunEntry, float> halfWidth, out float cut)
    {
        cut = 0;
        int n = r.Points.Count; float total = (float)ArcLength(r);
        Vector2 At(float s) => Junctions.PointAlong(r, atStart, s);
        // Abstand eines Punkts bis zur Randlinie auf seiner Seite und Richtung dorthin
        (float Gap, Vector2 In) ToLine(Vector2 q)
        {
            var a = AxisRel(o, q, halfWidth);
            if (a.Tg == Vector2.Zero || a.Dist < 0.1f) return (float.NegativeInfinity, Vector2.Zero);
            int seg = 0; float bd = float.MaxValue;
            for (int i = 0; i + 1 < o.Points.Count; i++) if (DistPointSeg(q, P(o.Points[i]), P(o.Points[i + 1])) is var d && d < bd) (bd, seg) = (d, i);
            var (l, rt) = LaneExt(o.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? o.Runs[0]);
            bool right = Vector2.Dot(q - a.Foot, new Vector2(-a.Tg.Y, a.Tg.X)) >= 0;
            return (a.Dist - (right ? rt : l), Vector2.Normalize(a.Foot - q));
        }
        for (float s = 0; s <= RampMaxCut && total >= s + 5; s += 0.5f)
        {
            var from = At(s); var dir = At(MathF.Max(0, s - 2)) - At(MathF.Min(total, s + 2));
            if (dir.LengthSquared() < 0.01f) continue;
            dir = Vector2.Normalize(dir);
            var (gap, aim) = ToLine(from);
            if (gap < RampStraight) continue;
            // Richtung quer zur Rampe dort, wo der Bogen endet: zweimal nachführen, die Rampe ist gebogen
            var pts = new List<Vector2>(); Vector2 b = from;
            for (int it = 0; it < 3; it++)
            {
                float turn = MathF.Acos(Math.Clamp(Vector2.Dot(dir, aim), -1, 1));
                if (turn > 0.6f * MathF.PI) { pts.Clear(); break; }
                var side = aim - dir * Vector2.Dot(aim, dir); side = side.LengthSquared() < 1e-6f ? Vector2.Zero : Vector2.Normalize(side);
                Vector2 Arc(float w) => from + dir * (RampBend * MathF.Sin(w)) + side * (RampBend * (1 - MathF.Cos(w)));
                int parts = Math.Max(1, (int)MathF.Ceiling(turn / 0.45f));
                pts = [.. Enumerable.Range(0, parts + 1).Select(k => Arc(turn * k / parts))];
                b = pts[^1]; aim = ToLine(b).In;
                if (aim == Vector2.Zero) { pts.Clear(); break; }
            }
            if (pts.Count == 0 || ToLine(b).Gap is var left && left < RampStraight + RampLineGap) continue;
            pts.Add(b + aim * (ToLine(b).Gap - RampLineGap));
            if (Vector2.Distance(pts[0], pts[1]) < 1.3f) pts.RemoveAt(1);
            CutEnd(r, atStart, s);
            double y = (atStart ? r.Points[0] : r.Points[^1])[1];
            var add = pts.Skip(1).Select(q => new double[] { q.X, y, q.Y }).ToList();     // Höhe setzt LiftEnd
            if (atStart)
            {
                add.Reverse(); r.Points.InsertRange(0, add);
                foreach (var run in r.Runs) { if (run != r.Runs[0]) run.From += add.Count; run.To += add.Count; }
            }
            else { r.Points.AddRange(add); r.Runs[^1].To += add.Count; }
            cut = s; Transitions++;
            return true;
        }
        return false;
    }

    /// <summary>Freies Ende einer gesperrten Zufahrt auf die Höhe der Fahrbahn heben, in die es ragt
    /// (sonst Stufe am Autobahnrand); über 15 m davor angleichen.</summary>
    private static void LiftEnd(RoadEntry r, bool atStart, List<RoadEntry> near, bool perpendicular = true, float lift = 0.02f)
    {
        var e = atStart ? r.Points[0] : r.Points[^1];
        var p = P(e);
        float best = float.MaxValue, oy = float.NaN; Vector2 foot = p;
        foreach (var o in near)
            for (int i = 0; i < o.Points.Count - 1; i++)
            {
                var a = P(o.Points[i]); var b = P(o.Points[i + 1]);
                float d = DistPointSeg(p, a, b);
                if (d < best)
                {
                    best = d;
                    var ab = b - a; float l2 = ab.LengthSquared();
                    float tf = l2 > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
                    foot = a + ab * tf;
                    // Höhe am Lotfußpunkt (nicht Mittel des Abschnitts: bei Gefälle cm daneben)
                    oy = (float)(o.Points[i][1] + tf * (o.Points[i + 1][1] - o.Points[i][1]));
                }
            }
        if (float.IsNaN(oy)) return;
        // steil auftreffende Zufahrt (≥ 37°): letzte 10 m gerade und rechtwinklig auf die Autobahn;
        // flach auftreffende (Einfädelstreifen-artig) behält ihre OSM-Linie
        bool steep = false;
        {
            int nb0 = atStart ? 1 : r.Points.Count - 2;
            var dl = p - P(r.Points[nb0]); var tgv = foot - p;
            if (dl.LengthSquared() > 1e-4f && best > 1e-3f)
            {
                // Winkel zwischen Zufahrt und Autobahn: Anteil der Annäherung senkrecht zur Autobahn
                float c = MathF.Abs(Vector2.Dot(Vector2.Normalize(dl), Vector2.Normalize(tgv)));
                steep = perpendicular && c >= 0.6f;
            }
        }
        if (steep)
        {
            // letztes Stück gerade: Zwischenpunkte innerhalb von 10 m vor dem Ende entfernen (sonst ein
            // spitzer Knick direkt an der Sperre, das Straßenstück wird zum verdrehten Keil)
            const float straight = 10f;
            while (r.Points.Count > 2)
            {
                int k = atStart ? 1 : r.Points.Count - 2;
                if (Vector2.Distance(P(r.Points[k]), p) >= straight) break;
                r.Points.RemoveAt(k);
                foreach (var run in r.Runs)
                {
                    if (run.From > k) run.From--;
                    if (run.To >= k && run.To > 0) run.To--;
                }
            }
            // rechtwinklig auf die Autobahn zulaufen: Endkante parallel zum Fahrbahnrand, kein Keil
            // (eine schräge Endkante ragte auf einer Seite aus dem Randstreifen heraus)
            var outN = p - foot;
            if (outN.LengthSquared() > 1e-4f && r.Points.Count >= 2)
            {
                outN = Vector2.Normalize(outN);
                int nb = atStart ? 1 : r.Points.Count - 2;
                var q = p + outN * straight;
                // nur wenn der Nachbarpunkt dadurch nicht hinter dem neuen Punkt liegt (Haken)
                if (Vector2.Dot(P(r.Points[nb]) - q, outN) > 0)
                {
                    int at = atStart ? 1 : r.Points.Count - 1;
                    r.Points.Insert(at, new double[] { q.X, e[1], q.Y });   // Höhe hebt die Angleichung unten
                    foreach (var run in r.Runs)
                    {
                        if (run.From >= at && !(atStart && run.From == 0)) run.From++;
                        if (run.To >= at) run.To++;
                    }
                    // Punkte direkt hinter dem neuen Punkt (< 6 m) entfernen: sonst ein kurzes Reststück
                    // mit hartem Knick statt einer sanften Kurve
                    while (r.Points.Count > 3)
                    {
                        int k = atStart ? 2 : r.Points.Count - 3;
                        if (Vector2.Distance(P(r.Points[k]), q) >= 6f) break;
                        r.Points.RemoveAt(k);
                        foreach (var run in r.Runs)
                        {
                            if (run.From > k) run.From--;
                            if (run.To >= k && run.To > 0) run.To--;
                        }
                    }
                }
            }
        }
        double dy = oy + lift - e[1];
        if (Math.Abs(dy) < 0.002) return;
        // volle Höhe schon 10 m vor dem Ende, angeglichen über die 20 m davor – bei großem Höhenunterschied
        // länger, höchstens LiftGrade Steigung (sonst eine steile Rampe zum Autobahndamm hinauf)
        const double full = 10;
        double blend = Math.Max(20, Math.Abs(dy) / LiftGrade);
        int n = r.Points.Count; double acc = 0;
        for (int k = 0; k < n; k++)
        {
            int i = atStart ? k : n - 1 - k;
            if (k > 0) { int j = atStart ? i - 1 : i + 1; acc += Vector2.Distance(P(r.Points[i]), P(r.Points[j])); }
            if (acc >= full + blend) break;
            r.Points[i][1] += dy * (acc <= full ? 1 : 1 - (acc - full) / blend);
        }
    }

    private static Vector2 EndDir(RoadEntry r, bool atStart)
    {
        var a = P(atStart ? r.Points[0] : r.Points[^1]);
        var b = P(atStart ? r.Points[Math.Min(1, r.Points.Count - 1)] : r.Points[Math.Max(0, r.Points.Count - 2)]);
        var d = a - b; return d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.Zero;
    }

    /// <summary>Richtung zum Ende, gemittelt über die letzten <paramref name="dist"/> m.</summary>
    private static Vector2 EndDirFar(RoadEntry r, bool atStart, float dist)
    {
        var a = P(atStart ? r.Points[0] : r.Points[^1]);
        int n = r.Points.Count; float acc = 0; Vector2 b = a;
        for (int k = 1; k < n; k++)
        {
            var q = P(atStart ? r.Points[k] : r.Points[n - 1 - k]);
            acc += Vector2.Distance(q, b); b = q;
            if (acc >= dist) break;
        }
        var d = a - b; return d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : Vector2.Zero;
    }

    private static Vector2 NearestDir(RoadEntry o, Vector2 p)
    {
        float best = float.MaxValue; Vector2 t = Vector2.Zero;
        for (int i = 0; i < o.Points.Count - 1; i++)
        {
            var a = P(o.Points[i]); var b = P(o.Points[i + 1]);
            float d = DistPointSeg(p, a, b);
            if (d < best && (b - a).LengthSquared() > 1e-6f) { best = d; t = Vector2.Normalize(b - a); }
        }
        return t;
    }

    private static bool SameLevelNear(Vector2 p, float py, RoadEntry o)
    {
        int best = -1; float bd = float.MaxValue;
        for (int i = 0; i < o.Points.Count - 1; i++)
        {
            float d = DistPointSeg(p, P(o.Points[i]), P(o.Points[i + 1]));
            if (d < bd) { bd = d; best = i; }
        }
        if (best < 0) return false;
        var run = o.Runs.FirstOrDefault(x => x.From <= best && best < x.To) ?? o.Runs[0];
        // Brücke/Tunnel nur über die Höhe ausschließen (eine Brücke auf gleicher Höhe zählt)
        float oy = (float)((o.Points[best][1] + o.Points[best + 1][1]) / 2);
        return MathF.Abs(oy - py) < 3f;
    }

    /// <summary>Wie weit (Bogenlänge) das Ende von r gekürzt werden muss, damit es o nicht überdeckt.</summary>
    /// <summary>So weit (m) muss das Ende von <paramref name="r"/> gekürzt werden, bis es (mit seiner halben Breite)
    /// die Fahrbahn von <paramref name="o"/> nicht mehr berührt.</summary>
    public static float TrimNeeded(RoadEntry r, bool atStart, RoadEntry o, Func<RunEntry, float> halfWidth)
        => r == o ? 0 : NeededTrim(r, atStart, o, halfWidth(atStart ? r.Runs[0] : r.Runs[^1]), halfWidth);

    private static float NeededTrim(RoadEntry r, bool atStart, RoadEntry o, float hw, Func<RunEntry, float> halfWidth, bool symmetric = false, float step = 1f, bool crossing = false)
    {
        var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        float acc = 0;
        bool touched = false;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var a = P(pts[i]); var b = P(pts[i + 1]);
            float len = Vector2.Distance(a, b);
            // in 1-m-Schritten prüfen
            for (float t = 0; t < len; t += step)
            {
                var p = Vector2.Lerp(a, b, len > 0 ? t / len : 0);
                // Richtung am Ende: von r weg zum Knoten hin egal – rechts bezogen auf Fahrtrichtung von r
                var dirA = atStart ? a : b; var dirB = atStart ? b : a;
                var pc = symmetric ? p : p + Right(dirA, dirB) * CenterOf(atStart ? r.Runs[0] : r.Runs[^1]);
                bool tc = Touches(pc, hw, o, halfWidth, symmetric);
                if (tc) touched = true;
                else if (touched || !crossing) return acc + t;
                // Ende knapp jenseits der Fahrbahn (Weg quert sie, z. B. „cut“ hinter dem Rand): bis hinter
                // die Querung kürzen
                else if (acc + t > CrossLook) return 0;
            }
            acc += len;
            if (acc > MaxTrim + 1) return acc;
        }
        return touched ? acc : 0;
    }
    /// <summary>So weit (m) vom Ende wird nach einer Querung der Fahrbahn gesucht, wenn das Ende selbst frei liegt.</summary>
    private const float CrossLook = 12f;

    /// <summary>Abzweige ohne Prefab bis an den Rand der anderen Straße führen; sonst enden sie um ihre halbe Breite davor
    /// (aus: OSM2ETS_ROAD_EDGE=0).</summary>
    public static bool RoadsToEdge = Environment.GetEnvironmentVariable("OSM2ETS_ROAD_EDGE") != "0";
    /// <summary>Ab diesem Winkel (Sinus; 60°) stößt die Mitte der Stirnseite an den Rand, flacher schon ihre nähere Ecke.</summary>
    public const float FaceSteep = 0.866f;

    /// <summary>So weit (m) muss ein Abzweig gekürzt werden, bis seine Stirnseite am Rand der anderen Straße liegt.</summary>
    private static float FaceTrim(RoadEntry r, bool atStart, RoadEntry o, float hw, Func<RunEntry, float> halfWidth)
    {
        var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        float acc = 0, shift = CenterOf(atStart ? r.Runs[0] : r.Runs[^1]) * (atStart ? 1 : -1); bool touched = false;
        for (int i = 0; i + 1 < pts.Count && acc <= MaxTrim + 1; i++)
        {
            Vector2 a = P(pts[i]), b = P(pts[i + 1]), n = Right(a, b); float len = Vector2.Distance(a, b);
            for (float t = 0; t < len; t += 0.25f)
            {
                var c = Vector2.Lerp(a, b, t / len) + n * shift; var tg = NearestDir(o, c);
                bool steep = MathF.Abs(Vector2.Dot(tg, n)) >= FaceSteep;          // n steht quer zum Abzweig
                if (!Touches(c, Tolerance - FaceReach, o, halfWidth) && (steep || !Touches(c + n * hw, Tolerance, o, halfWidth) && !Touches(c - n * hw, Tolerance, o, halfWidth))) return touched ? acc + t : 0;
                touched = true;
            }
            acc += len;
        }
        return touched ? acc : 0;
    }

    private static bool Touches(Vector2 p, float hw, RoadEntry o, Func<RunEntry, float> halfWidth, bool symmetric = false)
    {
        for (int i = 0; i < o.Points.Count - 1; i++)
        {
            var run = o.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? o.Runs[0];
            var oa = P(o.Points[i]); var ob = P(o.Points[i + 1]);
            // symmetric: Modellrand beidseitig mit dem größeren Abstand (halbe Breite + |Versatz|) –
            // für gesperrte Zufahrten, die nicht auf den Randstreifen ragen dürfen
            var sh = symmetric ? Vector2.Zero : Right(oa, ob) * CenterOf(run);
            float d = DistPointSeg(p, oa + sh, ob + sh);
            float hwo = halfWidth(run) + (symmetric ? 2 * MathF.Abs(CenterOf(run)) : 0);   // + Verschiebung durch LaneCentering danach
            if (d < hw + hwo - Tolerance) return true;
        }
        return false;
    }

    /// <summary>Innere Punkte entfernen, die Abschnitte unter <paramref name="min"/> m erzeugen (Spielminimum 1,25 m).</summary>
    /// <summary>
    /// Ein Straßenende ist quer zur eigenen Richtung abgeschnitten. Trifft die Zufahrt nicht genau
    /// rechtwinklig auf die Autobahn, bleibt an der stumpfen Ecke ein Erdkeil: Ende so weit
    /// verlängern, dass auch diese Ecke so tief im Rand liegt wie die Mitte vorher (höchstens 3 m).
    /// </summary>
    private static void SquareEndReach(RoadEntry r, bool atStart, RoadEntry o, Func<RunEntry, float> halfWidth)
    {
        if (r.Points.Count < 2) return;
        var e = atStart ? r.Points[0] : r.Points[^1];
        var pr = atStart ? r.Points[1] : r.Points[^2];
        var d = P(e) - P(pr); if (d.LengthSquared() < 1e-4f) return; d = Vector2.Normalize(d);
        var tg = NearestDir(o, P(e)); if (tg == Vector2.Zero) return;
        float cos = MathF.Abs(Vector2.Dot(d, tg)); float sin = MathF.Sqrt(MathF.Max(0, 1 - cos * cos));
        if (cos < 0.05f || sin < 0.3f) return;
        float hw = halfWidth(atStart ? r.Runs[0] : r.Runs[^1]);
        bool link = o.Runs.All(x => x.Highway is "motorway_link" or "trunk_link");
        float ext = MathF.Min(link ? 1f : 3f, hw * cos / sin);
        e[0] += d.X * ext; e[2] += d.Y * ext;
    }

    /// <summary>
    /// Knoten dort einfügen, wo das Ende der Zufahrt den Modellrand der Autobahn kreuzt: das letzte
    /// Stück liegt dann ganz im Autobahnmodell und bekommt über die Geländefreihaltung kein
    /// Straßengelände (sonst deckt dessen Seitenstreifen den Standstreifen ab).
    /// </summary>
    private static void SplitAtEdge(RoadEntry r, bool atStart, RoadEntry o, Func<RunEntry, float> halfWidth, float lift)
    {
        if (r.Points.Count < 2) return;
        var e = atStart ? r.Points[0] : r.Points[^1];
        var pr = atStart ? r.Points[1] : r.Points[^2];
        float Out(double[] q) { var a = AxisRel(o, P(q), halfWidth); return a.Dist - a.Edge; }
        float oe = Out(e), op = Out(pr);
        if (Environment.GetEnvironmentVariable("OSM2ETS_SPLITDBG") is not null) Console.Error.WriteLine($"SPLIT {r.Id} {atStart} oe {oe:0.00} op {op:0.00} y {e[1]:0.00} o {o.Id}");
        if (oe >= 0) return;
        double t = op > 0 ? op / (op - oe) : 0;   // von pr nach e
        double seg = Dist(pr, e);
        // Stück im Modell kürzer als ein Spielabschnitt: Knoten 1,3 m vor dem Ende (knapp außerhalb)
        if (op > 0 && seg * (1 - t) < 1.3 && seg >= 2.6) t = 1 - 1.3 / seg;
        if (op <= 0 || seg * t < 1.3 || seg * (1 - t) < 1.29)
        {
            // kein eigener Knoten am Rand möglich: das Ende selbst über das Bankett heben
            float yo = AxisRel(o, P(e), halfWidth).Y;
            e[1] = Math.Max(e[1], yo + EdgeBandLift);
            if (Environment.GetEnvironmentVariable("OSM2ETS_SPLITDBG") is not null) Console.Error.WriteLine($"  raise {r.Id} yo {yo:0.00} -> {e[1]:0.00}");
            return;
        }
        var np = new[] { pr[0] + t * (e[0] - pr[0]), pr[1] + t * (e[1] - pr[1]), pr[2] + t * (e[2] - pr[2]) };
        // Randmodell der Autobahn (Bankett außerhalb des Modellrands) liegt über der Fahrbahnhöhe und
        // deckte die Zufahrt dort ab: am Rand EdgeBandLift über der Autobahn, zum Ende hin wieder lift
        np[1] = Math.Max(np[1], e[1] + (SplitLift - lift));
        if (atStart)
        {
            r.Points.Insert(1, np);
            foreach (var x in r.Runs) { if (x.From >= 1) x.From++; x.To++; }
            r.Runs[0].From = 0;
        }
        else
        {
            r.Points.Insert(r.Points.Count - 1, np);
            r.Runs[^1].To++;
        }
        EdgeSplits++;
        InsideEnds.Add((r, atStart));
    }
    public static int EdgeSplits;
    /// <summary>Abzweige an Kreuzungen ohne Prefab, deren Höhe nach TrimStubs gleichmäßig geführt wird.</summary>
    private static readonly Dictionary<RoadEntry, bool> Ramps = [];
    /// <summary>Straße am Abzweig zur Autobahn höchstens so viel (m) senken; darüber gilt der Höhenunterschied als echt.</summary>
    public const double MaxDrop = 3.0, MinDrop = 0.2;
    /// <summary>Über so viele Meter läuft die Absenkung der Straße aus.</summary>
    public const double BlendLength = 60.0;
    public static int LoweredRoads;
    /// <summary>So hoch (m) relativ zur anderen Fahrbahn endet ein Abzweig (negativ: knapp darunter) an einer Kreuzung ohne Prefab.</summary>
    public const float RampLift = -0.01f;
    /// <summary>An Kreuzungen ohne Prefab angeschlossene Abzweige: Ende, Knoten, andere Fahrbahnen.</summary>
    public static readonly List<(RoadEntry Road, bool AtStart, Vector2 Node, List<RoadEntry> Others)> RampJoins = [];
    /// <summary>Abzweig und andere Fahrbahn an Kreuzungen ohne Prefab: ohne gemeinsamen Knoten, aber befahrbar verbunden.</summary>
    public static readonly List<(RoadEntry A, RoadEntry B)> RampLinks = [];
    private static readonly List<(RoadEntry Road, bool AtStart)> fitted = [];
    /// <summary>Gesperrte Wege, die an beiden Enden an Autobahn/Rampe anschließen.</summary>
    public static readonly HashSet<RoadEntry> Through = [];
    private static readonly List<(double[] Pt, double Y)> pinned = [];
    private static void Pin(RoadEntry r, bool atStart)
    {
        int n = r.Points.Count;
        for (int k = 0; k < Math.Min(2, n); k++) { var q = atStart ? r.Points[k] : r.Points[n - 1 - k]; pinned.Add((q, q[1])); }
    }
    /// <summary>So hoch über der Autobahn kreuzt eine Zufahrt deren Randmodell (Bankett).</summary>
    /// <summary>So hoch (m) über der Autobahn liegt der Knoten am Modellrand: Das Randmodell (Bankett) deckte sonst
    /// das Straßengelände der Zufahrt daneben ab (v365, Betriebsweg an der A 9 bei Harsdorf).</summary>
    public static float SplitLift = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_SPLIT_LIFT"), System.Globalization.CultureInfo.InvariantCulture, out var sl) ? sl : 0.35f;
    public static float EdgeBandLift = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_BAND_LIFT"), System.Globalization.CultureInfo.InvariantCulture, out var bl) ? bl : 0.08f;
    /// <summary>Zufahrtsenden, deren letztes Stück im Autobahnmodell liegt: dort kein Straßengelände.</summary>
    public static readonly List<(RoadEntry Road, bool AtStart)> InsideEnds = [];

    internal static void DropShortSegments(RoadEntry r, double min)
    {
        for (int j = 0; j < r.Points.Count - 1 && r.Points.Count > 2; )
        {
            if (Dist(r.Points[j], r.Points[j + 1]) >= min) { j++; continue; }
            int q = j + 1 < r.Points.Count - 1 ? j + 1 : j;   // Endpunkte bleiben
            if (q == 0) { j++; continue; }
            r.Points.RemoveAt(q);
            foreach (var x in r.Runs) { if (x.From >= q) x.From--; if (x.To >= q) x.To--; }
            r.Runs = r.Runs.Where(x => x.To > x.From).ToList();
            r.Runs[0].From = 0; r.Runs[^1].To = r.Points.Count - 1;
        }
    }

    /// <summary>Läufe lückenlos machen (nach Kürzungen): sortiert, jeder beginnt am Ende des vorigen, der letzte
    /// endet am letzten Abschnitt; leere entfallen.</summary>
    internal static void CloseRunGaps(RoadEntry r)
    {
        int segs = r.Points.Count - 1;
        if (segs < 1 || r.Runs.Count == 0) return;
        var runs = r.Runs.OrderBy(x => x.From).ToList();
        runs[0].From = 0;
        for (int i = 1; i < runs.Count; i++) runs[i].From = Math.Min(Math.Max(runs[i].From, runs[i - 1].From), segs);
        for (int i = 0; i < runs.Count - 1; i++) runs[i].To = runs[i + 1].From;
        runs[^1].To = segs;
        r.Runs = runs.Where(x => x.To > x.From).ToList();
        if (r.Runs.Count == 0) { runs[^1].From = 0; runs[^1].To = segs; r.Runs = [runs[^1]]; }
    }

    internal static void CutEnd(RoadEntry r, bool atStart, float dist)
    {
        if (!atStart) Connector.Reverse(r);
        // jetzt am Anfang kürzen: neuen Startpunkt auf dem Segment einsetzen
        double acc = 0;
        int k = 0;
        while (k < r.Points.Count - 1)
        {
            double s = Dist(r.Points[k], r.Points[k + 1]);
            if (acc + s > dist) break;
            acc += s; k++;
        }
        var a = r.Points[k]; var b = r.Points[Math.Min(k + 1, r.Points.Count - 1)];
        double seg = Dist(a, b);
        double t = seg > 0 ? (dist - acc) / seg : 0;
        var np = new[] { a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2]) };
        var rest = r.Points.Skip(k + 1).ToList();
        // zu kurzes erstes Stück vermeiden (Spielminimum 1,25 m)
        if (rest.Count > 1 && Dist(np, rest[0]) < 2.0) rest.RemoveAt(0);
        int removed = r.Points.Count - 1 - rest.Count;   // weggefallene Abschnitte vor dem neuen ersten
        r.Points = new List<double[]> { np }.Concat(rest).ToList();
        int segs = r.Points.Count - 1;
        r.Runs = r.Runs.Select(x => { x.From = Math.Max(0, x.From - removed); x.To = Math.Min(segs, x.To - removed); return x; })
                       .Where(x => x.To > x.From).ToList();
        r.Runs[0].From = 0;
        r.Runs[^1].To = segs;
        if (!atStart) Connector.Reverse(r);
    }

    // ------------------------------------------------------------------ Prüfung

    public static List<Violation> Report(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                                         List<(RoadEntry From, RoadEntry To)> pairs,
                                         List<(Vector3[] Nodes, float HalfWidth)> prefabs)
    {
        var segs = new List<Seg>();
        var arcs = new Dictionary<RoadEntry, float[]>();
        foreach (var r in roads)
        {
            var arc = new float[r.Points.Count];
            for (int i = 1; i < r.Points.Count; i++) arc[i] = arc[i - 1] + Vector2.Distance(P2(MapWriter.ToVector(r.Points[i - 1])), P2(MapWriter.ToVector(r.Points[i])));
            arcs[r] = arc;
        }
        foreach (var r in roads)
            for (int i = 0; i < r.Points.Count - 1; i++)
            {
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[0];
                var pa = MapWriter.ToVector(r.Points[i]); var pb = MapWriter.ToVector(r.Points[i + 1]);
                var dd = pb - pa; dd.Y = 0;
                if (dd.LengthSquared() > 1e-6f && styles[r][i].ModelCenter != 0)
                {
                    dd = Vector3.Normalize(dd);
                    var sh = new Vector3(-dd.Z, 0, dd.X) * styles[r][i].ModelCenter;   // rechts in Fahrtrichtung
                    pa += sh; pb += sh;
                }
                segs.Add(new Seg(r, i, pa, pb, styles[r][i].Width / 2, run.Bridge || run.Tunnel));
            }
        foreach (var (nodes, hw) in prefabs)
        {
            var c = nodes.Aggregate(Vector3.Zero, (a, b) => a + b) / nodes.Length;
            foreach (var n in nodes) segs.Add(new Seg(null, -1, n, c, hw, false));
        }

        // Nachbarn: verbundene Paare, Stücke derselben Straße nebeneinander
        var pairSet = new HashSet<(RoadEntry, RoadEntry)>();
        foreach (var (a, b) in pairs) { pairSet.Add((a, b)); pairSet.Add((b, a)); }

        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int k = 0; k < segs.Count; k++)
        {
            var s = segs[k];
            float pad = s.HalfWidth + 10;
            int x0 = (int)MathF.Floor((MathF.Min(s.A.X, s.B.X) - pad) / cell), x1 = (int)MathF.Floor((MathF.Max(s.A.X, s.B.X) + pad) / cell);
            int z0 = (int)MathF.Floor((MathF.Min(s.A.Z, s.B.Z) - pad) / cell), z1 = (int)MathF.Floor((MathF.Max(s.A.Z, s.B.Z) + pad) / cell);
            for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
            {
                if (!grid.TryGetValue((x, z), out var l)) grid[(x, z)] = l = [];
                l.Add(k);
            }
        }

        var found = new Dictionary<(string, string), Violation>();
        var seen = new HashSet<(int, int)>();
        foreach (var l in grid.Values)
            for (int i = 0; i < l.Count; i++)
            for (int j = i + 1; j < l.Count; j++)
            {
                int a = Math.Min(l[i], l[j]), b = Math.Max(l[i], l[j]);
                if (!seen.Add((a, b))) continue;
                var s = segs[a]; var o = segs[b];
                if (s.Road is null && o.Road is null) continue;
                if (s.Road is not null && s.Road == o.Road && Math.Abs(s.Index - o.Index) <= 1) continue;
                // dieselbe Straße: Stücke, die entlang der Straße näher beieinander liegen als ihre Breite, sind
                // Nachbarn (dicht gesetzte Punkte in Bögen) – nur ein echtes Zurückfalten zählt
                if (s.Road is not null && s.Road == o.Road && ArcGap(arcs[s.Road], s.Index, o.Index) < s.HalfWidth + o.HalfWidth) continue;
                if (s.Road is not null && o.Road is not null && pairSet.Contains((s.Road, o.Road))
                    && SharesEnd(s, o)) continue;
                // Straße und Prefab, an das sie angeschlossen ist
                if ((s.Road is null || o.Road is null) && SharesEndPoint(s, o, arcs)) continue;
                var (d, pa, pb) = SegSeg(P2(s.A), P2(s.B), P2(o.A), P2(o.B));
                float overlap = Reach(s, pa, pb) + Reach(o, pb, pa) - d;
                if (overlap <= Tolerance) continue;
                float hs = HeightAt(s, pa), ho = HeightAt(o, pb);
                float dz = MathF.Abs(hs - ho);
                bool structure = s.Structure || o.Structure;
                if (structure && dz >= MinClearance) continue;
                string kind = structure ? "Brücke/Tunnel mit zu wenig Höhenabstand"
                            : dz >= MinClearance ? "höhenfrei, aber nicht als Brücke/Tunnel markiert"
                            : "Fahrbahnen überlagern sich";
                string na = s.Road?.Id ?? "Prefab", nb = o.Road?.Id ?? "Prefab";
                var key = string.CompareOrdinal(na, nb) < 0 ? (na, nb) : (nb, na);
                var v = new Violation(key.Item1, key.Item2, new Vector3(pa.X, hs, pa.Y), overlap, dz, kind);
                if (!found.TryGetValue(key, out var old) || old.Overlap < overlap) found[key] = v;
            }
        return found.Values.OrderByDescending(v => v.Overlap).ToList();
    }

    /// <summary>So weit reicht die Fläche eines Stücks von seinem Punkt <paramref name="at"/> zu einem Punkt daneben: die halbe Breite,
    /// an einem Straßenende nur die Ecke der geraden Stirnseite.</summary>
    private static float Reach(Seg s, Vector2 at, Vector2 to)
    {
        if (s.Road is null || Vector2.DistanceSquared(at, to) < 1e-6f) return s.HalfWidth;
        Vector2 a = P2(s.A), b = P2(s.B), v = Vector2.Normalize(to - at), d = b - a;
        if (d.LengthSquared() < 1e-6f) return s.HalfWidth;
        d = Vector2.Normalize(d);
        bool first = s.Index == 0 && Vector2.DistanceSquared(at, a) < 1e-4f && Vector2.Dot(v, d) < 0;
        bool last = s.Index == s.Road.Points.Count - 2 && Vector2.DistanceSquared(at, b) < 1e-4f && Vector2.Dot(v, d) > 0;
        return first || last ? s.HalfWidth * MathF.Abs(d.X * v.Y - d.Y * v.X) : s.HalfWidth;
    }

    /// <summary>Länge entlang der Straße zwischen zwei Stücken (Ende des vorderen bis Anfang des hinteren).</summary>
    private static float ArcGap(float[] arc, int i, int j) => i < j ? arc[j] - arc[i + 1] : arc[i] - arc[j + 1];

    /// <summary>Straßen mit genauen Modellrändern (zugewandte Seite, bis kurz vor den fremden Rand), siehe MapWriter.</summary>
    public static bool ExactRoads;

    /// <summary>
    /// Geländestreifen dürfen keine fremde Fahrbahn auf anderer Höhe überdecken (Regel wie
    /// bei Fahrbahnen; auch Brücken/Tunnel bekommen darüber/darunter kein Gelände).
    /// Kürzt das Gelände der betroffenen Seite bis zum Rand der fremden Fahrbahn.
    /// Gibt die Zahl der gekürzten Abschnitte zurück.
    /// </summary>
    public static int EnforceTerrain(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
                                     List<(Vector3[] Nodes, float HalfWidth)> prefabs, float minDz = 0.3f)
    {
        var segs = new List<Seg>();
        foreach (var r in roads)
            for (int i = 0; i < r.Points.Count - 1; i++)
                segs.Add(new Seg(r, i, MapWriter.ToVector(r.Points[i]), MapWriter.ToVector(r.Points[i + 1]),
                                 styles[r][i].Width / 2, false));
        foreach (var (nodes, hw) in prefabs)
        {
            var c = nodes.Aggregate(Vector3.Zero, (a, b) => a + b) / nodes.Length;
            foreach (var n in nodes) segs.Add(new Seg(null, -1, n, c, hw, false));
        }
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int k = 0; k < segs.Count; k++)
        {
            var sg = segs[k];
            float pad = sg.HalfWidth + (sg.Road is null ? 0 : MathF.Max(styles[sg.Road][sg.Index].TerrainLeft, styles[sg.Road][sg.Index].TerrainRight));
            int x0 = (int)MathF.Floor((MathF.Min(sg.A.X, sg.B.X) - pad) / cell), x1 = (int)MathF.Floor((MathF.Max(sg.A.X, sg.B.X) + pad) / cell);
            int z0 = (int)MathF.Floor((MathF.Min(sg.A.Z, sg.B.Z) - pad) / cell), z1 = (int)MathF.Floor((MathF.Max(sg.A.Z, sg.B.Z) + pad) / cell);
            for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++)
            {
                if (!grid.TryGetValue((x, z), out var l)) grid[(x, z)] = l = [];
                l.Add(k);
            }
        }
        int changed = 0;
        for (int a = 0; a < segs.Count; a++)
        {
            var sg = segs[a];
            if (sg.Road is null) continue;
            var st = styles[sg.Road][sg.Index];
            float left = st.TerrainLeft, right = st.TerrainRight;
            if (left <= 0 && right <= 0) continue;
            var dir = P2(sg.B) - P2(sg.A);
            if (dir.LengthSquared() < 1e-6f) continue;
            dir = Vector2.Normalize(dir);
            var cand = new HashSet<int>();
            foreach (var t in new[] { 0f, 0.5f, 1f })
            {
                var q = Vector2.Lerp(P2(sg.A), P2(sg.B), t);
                if (grid.TryGetValue(((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell)), out var l))
                    foreach (var k in l) cand.Add(k);
            }
            foreach (var b in cand)
            {
                if (b == a) continue;
                var o = segs[b];
                if (o.Road is not null && o.Road == sg.Road && Math.Abs(o.Index - sg.Index) <= 1) continue;
                var (d, pa, pb) = SegSeg(P2(sg.A), P2(sg.B), P2(o.A), P2(o.B));
                // je Spalte gekürzt (TerrainFill.ClampColumns): Straßen und Prefab-Spuren regelt das
                // Straßengelände selbst (die groben Prefab-Strecken Knoten → Mitte kürzten ganze Stücke)
                if (ExactRoads && TerrainFill.ClampColumns) continue;
                if (o.Road is not null && ExactRoads)
                {
                    // Mit genauen Modellrändern: nur die zugewandte Seite und nur bis knapp vor den
                    // fremden Modellrand kürzen. Früher (halbe Breiten, 1 m Rand, bei Überdeckung beide
                    // Seiten auf 0) blieb zwischen zwei unterschiedlich hohen Fahrbahnen ein Streifen
                    // ohne Straßengelände – das tiefere Füllgelände wurde sichtbar (Wand am Fahrbahnrand).
                    if (d < 0.01f) continue;   // Stoß an Stoß (gemeinsamer Knoten)
                    var odv = P2(o.B) - P2(o.A);
                    if (odv.LengthSquared() < 1e-6f) continue;
                    var oRight = Vector2.Normalize(new Vector2(-odv.Y, odv.X));
                    var sideV = pb - pa;
                    bool onRight = (-dir.Y * sideV.X + dir.X * sideV.Y) >= 0;
                    var (eLs, eRs) = TerrainClearance.Edges(st);
                    var (eLo, eRo) = TerrainClearance.Edges(styles[o.Road][o.Index]);
                    float ownE = onRight ? eRs : eLs;
                    float othE = Vector2.Dot(pa - pb, oRight) >= 0 ? eRo : eLo;
                    if (d >= ownE + MathF.Min(onRight ? right : left, 40f) + othE) continue;
                    if (MathF.Abs(HeightAt(sg, pa) - HeightAt(o, pb)) < minDz) continue;
                    float freeE = MathF.Max(0, d - ownE - othE - TerrainClearance.EdgeClear);
                    if (onRight) right = MathF.Min(right, freeE); else left = MathF.Min(left, freeE);
                    continue;
                }
                // weiter entfernte Straßen begrenzt schon TerrainClearance (Gelände endet dort)
                float reach = sg.HalfWidth + MathF.Min(MathF.Max(left, right), 40f) + o.HalfWidth;
                if (d >= reach) continue;
                // parallele Nachbarfahrbahn (Mittelstreifen): Abstand regelt TerrainClearance
                if (o.Road is not null)
                {
                    var od = P2(o.B) - P2(o.A);
                    if (od.LengthSquared() > 1e-6f && MathF.Abs(Vector2.Dot(Vector2.Normalize(od), dir)) >= 0.9f && d >= sg.HalfWidth + o.HalfWidth) continue;
                }
                float dz = MathF.Abs(HeightAt(sg, pa) - HeightAt(o, pb));
                if (dz < minDz) continue;   // gleiche Höhe: Gelände darf anschließen
                var side = pb - pa;
                bool isRight = side.LengthSquared() < 1e-6f || (-dir.Y * side.X + dir.X * side.Y) >= 0;
                float free = MathF.Max(0, d - sg.HalfWidth - o.HalfWidth - 1f);
                if (d < sg.HalfWidth + o.HalfWidth) { left = 0; right = 0; continue; } // überdeckt direkt
                if (isRight) right = MathF.Min(right, free); else left = MathF.Min(left, free);
            }
            if (left < st.TerrainLeft - 0.01f || right < st.TerrainRight - 0.01f)
            {
                styles[sg.Road][sg.Index] = st with { TerrainLeft = MathF.Round(left, 1), TerrainRight = MathF.Round(right, 1) };
                changed++;
            }
        }
        return changed;
    }

    public static void WriteGeoJson(string path, List<Violation> vs)
    {
        var sb = new StringBuilder("{\"type\":\"FeatureCollection\",\"features\":[\n");
        for (int i = 0; i < vs.Count; i++)
        {
            var v = vs[i];
            sb.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"Feature\",\"properties\":{{\"a\":\"{v.A}\",\"b\":\"{v.B}\",\"kind\":\"{v.Kind}\",\"overlap_m\":{v.Overlap:0.0},\"dz_m\":{v.HeightDiff:0.0}}},");
            // Spielkoordinaten (x, -z) – zum Vergleich mit roads.geojson im selben System gedacht
            sb.Append(CultureInfo.InvariantCulture, $"\"geometry\":{{\"type\":\"Point\",\"coordinates\":[{v.At.X:0.0},{-v.At.Z:0.0}]}}}}");
            sb.Append(i + 1 < vs.Count ? ",\n" : "\n");
        }
        sb.Append("]}\n");
        File.WriteAllText(path, sb.ToString());
    }

    // ------------------------------------------------------------------ Geometrie

    private static bool SharesEnd(Seg s, Seg o) =>
        new[] { s.A, s.B }.Any(p => new[] { o.A, o.B }.Any(q => Vector2.Distance(P2(p), P2(q)) < 0.5f))
        || IsEndSeg(s) || IsEndSeg(o);

    private static bool IsEndSeg(Seg s) => s.Road is not null && (s.Index == 0 || s.Index == s.Road.Points.Count - 2);

    private static bool SharesEndPoint(Seg s, Seg o, Dictionary<RoadEntry, float[]> arcs)
    {
        var road = s.Road is not null ? s : o;
        var pf = s.Road is null ? s : o;
        // angeschlossene Straße: ihre ersten/letzten beiden Stücke (Knoten + gerader
        // Einlauf) liegen zwangsläufig im groben Prefab-Umriss
        var r = road.Road!;
        int n = r.Points.Count - 1;
        var first = new Vector2((float)r.Points[0][0], (float)r.Points[0][2]);
        var last = new Vector2((float)r.Points[^1][0], (float)r.Points[^1][2]);
        if (road.Index <= 1 && Vector2.Distance(P2(pf.A), first) < 1f) return true;
        if (road.Index >= n - 2 && Vector2.Distance(P2(pf.A), last) < 1f) return true;
        // ebenso jedes Stück, das entlang der Straße noch im groben Umriss beginnt und vor dem Knoten liegt
        // (vom Prefab weg; ohne geraden Einlauf sind die ersten Stücke kurz)
        if (arcs.TryGetValue(r, out var arc))
        {
            float reach = pf.HalfWidth + road.HalfWidth;
            var mid = (P2(road.A) + P2(road.B)) / 2; var outward = P2(pf.A) - P2(pf.B);
            bool beyond = Vector2.Dot(mid - P2(pf.A), outward) >= 0;
            if (beyond && Vector2.Distance(P2(pf.A), first) < 1f && arc[road.Index] < reach) return true;
            if (beyond && Vector2.Distance(P2(pf.A), last) < 1f && arc[^1] - arc[road.Index + 1] < reach) return true;
        }
        if (!IsEndSeg(road)) return false;
        return Vector2.Distance(P2(pf.A), P2(road.A)) < 1f || Vector2.Distance(P2(pf.A), P2(road.B)) < 1f;
    }

    private static float HeightAt(Seg s, Vector2 p)
    {
        var a = P2(s.A); var b = P2(s.B);
        float l2 = Vector2.DistanceSquared(a, b);
        float t = l2 > 0 ? Math.Clamp(Vector2.Dot(p - a, b - a) / l2, 0, 1) : 0;
        return s.A.Y + t * (s.B.Y - s.A.Y);
    }

    private static (float D, Vector2 Pa, Vector2 Pb) SegSeg(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        if (Intersect(a, b, c, d, out var x)) return (0, x, x);
        var cands = new[]
        {
            (DistPointSeg(a, c, d), a, Closest(c, d, a)),
            (DistPointSeg(b, c, d), b, Closest(c, d, b)),
            (DistPointSeg(c, a, b), Closest(a, b, c), c),
            (DistPointSeg(d, a, b), Closest(a, b, d), d),
        };
        var m = cands.MinBy(t => t.Item1);
        return (m.Item1, m.Item2, m.Item3);
    }

    private static bool Intersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out Vector2 x)
    {
        x = default;
        var r = b - a; var s = d - c;
        float den = r.X * s.Y - r.Y * s.X;
        if (MathF.Abs(den) < 1e-9f) return false;
        var w = c - a;
        float t = (w.X * s.Y - w.Y * s.X) / den;
        float u = (w.X * r.Y - w.Y * r.X) / den;
        if (t < 0 || t > 1 || u < 0 || u > 1) return false;
        x = a + t * r;
        return true;
    }

    private static Vector2 Closest(Vector2 a, Vector2 b, Vector2 p)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        if (l2 == 0) return a;
        return a + Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) * ab;
    }

    private static float DistPointSeg(Vector2 p, Vector2 a, Vector2 b) => Vector2.Distance(p, Closest(a, b, p));
    private static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
    private static Vector2 P2(Vector3 v) => new(v.X, v.Z);
    private static double Dist(double[] a, double[] b) =>
        Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[1] - a[1], 2) + Math.Pow(b[2] - a[2], 2));
    private static float ArcLength(RoadEntry r)
    {
        double acc = 0;
        for (int i = 0; i < r.Points.Count - 1; i++) acc += Dist(r.Points[i], r.Points[i + 1]);
        return (float)acc;
    }
}
