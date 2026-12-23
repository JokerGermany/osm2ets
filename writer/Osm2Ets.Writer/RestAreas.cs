// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen auf Rastplätzen (Autobahn-Parkplätze, Raststätten): einspurige Einbahn-Service-Wege zwischen einer Aus- und
/// einer Auffahrtsrampe. SCS baut sie an deutschen Raststätten aus „ger gas road 1“ (ger10) und einem eigenen Satz Gabeln;
/// Knoten, Fahrbahnränder und Spuren passen dort genau aneinander (aus den .ppd/.pmg gemessen: Fahrbahn −5,5…1,0 m neben der
/// Knotenlinie, Spurmitte −2,25 m, Seitenstreifen 1 m):
///   Teilung   mod_ger_14 (Abzweig 45° links), mod_ger_13 (45° rechts)
///   Einmündung mod_ger_11 (45° von rechts), ch_42039 (45° von links, in der Originalkarte nicht verwendet)
///   Übergang  mod_ger_10 (Rampe ger2 → Fahrgasse), mod_ger_9 (Fahrgasse → Rampe), je 8 m
/// Mündet eine Zufahrt mit Gegenverkehr in eine Fahrgasse, kommt dort die universelle Einmündung un_1407z bzw. un_14080 hin
/// (eine deutsche gibt es nicht).
/// Aus: OSM2ETS_NO_REST=1.
/// </summary>
public static class RestAreas
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_REST") != "1";

    /// <summary>Kennung der Fahrgassen in <see cref="RunEntry.Service"/> (Zuordnung in mapping.jsonc).</summary>
    public const string Lane = "rest_area";

    public static readonly Junctions.Def SplitL = new(new("mod_ger_14", "/prefab2/fork_temp/ger/ger_gas1_joint2_tmpl.ppd", "shoulder_a", "ger_1"), [0, 2], [1]);
    public static readonly Junctions.Def SplitR = new(new("mod_ger_13", "/prefab2/fork_temp/ger/ger_gas1_joint2_mirrored_tmpl.ppd", "shoulder_a", "ger_1"), [0, 1], [2]);
    public static readonly Junctions.Def JoinR = new(new("mod_ger_11", "/prefab2/fork_temp/ger/ger_gas1_joint_tmpl.ppd", "shoulder_a", "ger_1"), [1, 0], [2]);
    public static readonly Junctions.Def JoinL = new(new("ch_42039", "/prefab2/fork_temp/ger/ger_gas1_joint_mirrored_tmpl_v02.ppd", "default", "ger_1"), [2, 0], [1]);
    public static readonly Junctions.Def Off = new(new("mod_ger_10", "/prefab2/fork_temp/ger/ger_gas1_fork_tmpl.ppd", "default", "ger_1"), [0, 1], []);
    public static readonly Junctions.Def On = new(new("mod_ger_9", "/prefab2/fork_temp/ger/ger_gas1_fork_mirrored_tmpl.ppd", "default", "ger_1"), [0, 1], []);
    public static readonly Junctions.Def TeeR = new(new("un_1407z", "/prefab2/cross_temp/un/un_cross_0-1_t_1-1_enter_mirrored.ppd", "default", "asp_rough_04"), [0, 1], [2]);
    public static readonly Junctions.Def TeeL = new(new("un_14080", "/prefab2/cross_temp/un/un_cross_0-1_t_1-1_enter.ppd", "default", "asp_rough_04"), [0, 2], [1]);

    /// <summary>Schnittpunkt der drei Spurmitten einer Gabel ↔ Stammknoten bzw. ↔ die beiden anderen Knoten (m).</summary>
    public const float StemArm = 4.73f, ForkArm = 10.27f;
    /// <summary>Halbe Länge der Einmündung und des Übergangs (m).</summary>
    public const float TeeArm = 10.06f, TransHalf = 4f;
    /// <summary>Straße zwischen zwei Prefabs mindestens (m); ist weniger übrig, schließen sie direkt aneinander.</summary>
    public const float MinLink = 2.5f;
    /// <summary>Ein Übergang schließt immer direkt an die Gabel oder Einmündung daneben an (Restlänge bis zu so viel m).</summary>
    public const float TransSnap = 30f;
    /// <summary>Bogen einer Fahrgasse ab dem Prefab-Knoten: so lang (m) plus 10 m; länger zöge er Kurven dahinter glatt.</summary>
    public const float Lead = 14f;
    /// <summary>Kurvenradius an den Ecken der Fahrgassen (m).</summary>
    public const float LaneRadius = 25f;
    /// <summary>Reichweite einer Fahrgasse gegen die Autobahn daneben (<see cref="ParallelClearance"/>): sie liegt immer rechts der
    /// Richtungsfahrbahn. Linker Rand 5,5 m neben der Knotenlinie, weniger 1,75 m, die die Rechnung bei der Autobahn zu viel nimmt.</summary>
    public const float LaneReach = 3.75f;
    /// <summary>So viel Rampe muss vor bzw. hinter dem Übergang bleiben (m).</summary>
    public const float MinRamp = 40f;

    public static bool IsFork(Junctions.Def d) => d == SplitL || d == SplitR || d == JoinR || d == JoinL || OneWayForks.Is(d);
    public static bool IsTrans(Junctions.Def d) => d == Off || d == On;
    public static bool IsTee(Junctions.Def d) => d == TeeR || d == TeeL;
    public static bool Is(Junctions.Def d) => IsFork(d) || IsTrans(d) || IsTee(d);

    /// <summary>Einmündungen von Zufahrten mit Gegenverkehr in eine Fahrgasse (OSM-Knoten).</summary>
    public static readonly HashSet<long> Tees = [];
    /// <summary>Übergänge Rampe ↔ Fahrgasse: neuer Knoten → Straße davor, Straße danach, Ausfahrt?</summary>
    public static readonly Dictionary<long, (RoadEntry Before, RoadEntry After, bool Exit)> Transitions = [];
    private const long TransNode = -5_000_000;

    private static bool LaneLike(RoadEntry r) => !r.Closed && r.Points.Count >= 2
        && r.Runs.All(x => x.Highway == "service" && x.Oneway && x.Lanes is null or 1 && !x.Bridge && !x.Tunnel
                           && x.Surface is null or "asphalt" or "paved" or "concrete");
    private static bool Link(RunEntry x) => x.Oneway && x.Highway is "motorway_link" or "trunk_link";
    /// <summary>Rampe; an ihrem Ende darf ein Stück Service-Weg hängen.</summary>
    private static bool Ramp(RoadEntry r) => r.Runs.Any(Link) && r.Runs.All(x => x.Oneway && (Link(x) || x.Highway == "service") && x.Lanes is null or 1);

    private static Dictionary<long, List<(RoadEntry R, bool AtStart)>> Ends(List<RoadEntry> roads)
    {
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        return ends;
    }

    /// <summary>Fahrgassen erkennen (zusammenhängende einspurige Einbahn-Service-Wege, in die eine Rampe mündet und aus denen
    /// eine Rampe hinausführt) und die Rampenenden für die Übergänge teilen. Vor <see cref="LaneCentering"/> aufrufen.</summary>
    public static int Prepare(List<RoadEntry> roads)
    {
        Tees.Clear(); Transitions.Clear();
        if (!Enabled) return 0;
        var ends = Ends(roads);
        var seen = new HashSet<RoadEntry>();
        int marked = 0;
        foreach (var first in roads.Where(LaneLike).ToList())
        {
            if (!seen.Add(first)) continue;
            // zusammenhängendes Netz
            var net = new List<RoadEntry> { first }; var nodes = new HashSet<long>();
            for (int i = 0; i < net.Count; i++)
                foreach (var e in new[] { net[i].Start, net[i].End })
                    if (e is { Kind: "node", OsmNode: long id } && nodes.Add(id))
                        foreach (var (o, _) in ends[id]) if (LaneLike(o) && seen.Add(o)) net.Add(o);
            var into = nodes.SelectMany(id => ends[id].Where(e => !e.AtStart && Ramp(e.R)).Select(e => (Node: id, e.R))).ToList();
            var from = nodes.SelectMany(id => ends[id].Where(e => e.AtStart && Ramp(e.R)).Select(e => (Node: id, e.R))).ToList();
            if (into.Count == 0 || from.Count == 0) continue;
            foreach (var r in net)
            {
                foreach (var x in r.Runs) x.Service = Lane;
                // wenige OSM-Punkte mit langen Geraden dazwischen: Ecken innen ausrunden, sonst schwänge die Kurve durch die
                // Punkte nach außen (bis 5 m) und nähme dem Parkplatz daneben die Fläche
                CornerRounding.Round(r, LaneRadius, 3); Junctions.Densify(r, 8);
                marked++;
            }
            foreach (var id in nodes)
                if (ends[id] is { Count: 3 } l && l.Count(e => !RunAt(e).Oneway) == 1 && l.Count(e => RunAt(e).Oneway && !e.AtStart) == 1) Tees.Add(id);
            // Rampenenden: Stück Fahrgasse bis zum Übergang
            foreach (var (node, ramp) in into)
            {
                float arm = Arm(ends[node], node);
                double len = Interchanges.ArcLengthOf(ramp), d = arm + TransHalf;
                if (len < d + MinRamp) continue;
                long id = TransNode - Transitions.Count;
                Junctions.Densify(ramp, 20);
                if (Junctions.SplitAtArc(ramp, len - d, id) is not { } lane) continue;
                Mark(lane); roads.Add(lane); Transitions[id] = (ramp, lane, true);
            }
            foreach (var (node, ramp) in from)
            {
                float arm = Arm(ends[node], node);
                double len = Interchanges.ArcLengthOf(ramp), d = arm + TransHalf;
                if (len < d + MinRamp) continue;
                long id = TransNode - Transitions.Count;
                Junctions.Densify(ramp, 20);
                // die Rampe selbst behält ihr hinteres Ende (Auffahrt): vorn abgeteiltes Stück als neue Straße
                if (Junctions.SplitAtArc(ramp, d, id) is not { } rest) continue;
                var lane = new RoadEntry { Id = ramp.Id + "g", Chain = ramp.Chain, Piece = ramp.Piece, Role = ramp.Role, Start = ramp.Start, End = ramp.End,
                                           Points = ramp.Points, Runs = ramp.Runs, LengthM = ramp.LengthM };
                ramp.Start = rest.Start; ramp.End = rest.End; ramp.Points = rest.Points; ramp.Runs = rest.Runs; ramp.LengthM = rest.LengthM;
                Mark(lane); roads.Add(lane); Transitions[id] = (lane, ramp, false);
            }
        }
        return marked;
    }

    private static void Mark(RoadEntry r)
    {
        foreach (var x in r.Runs) { x.Highway = "service"; x.Service = Lane; x.Lanes = 1; }
    }

    private static RunEntry RunAt((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];

    /// <summary>So weit reicht das Prefab an diesem Knoten in den Stamm (Gabel, Einmündung) hinein.</summary>
    private static float Arm(List<(RoadEntry R, bool AtStart)> l, long node) =>
        Tees.Contains(node) ? TeeArm : l.Count == 3 && l.All(e => RunAt(e).Oneway) ? StemArm : 0;

    /// <summary>Bestimmt an einem Knoten mit drei Enden Gabel oder Einmündung der Fahrgassen, sonst null.</summary>
    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list)
    {
        if (!Enabled || list.Count != 3) return null;
        var runs = list.Select(RunAt).ToList();
        if (runs.Count(x => x.Service == Lane) < 2) return null;
        Junctions.Arm A(int i) => new(list[i].R, Junctions.AwayWithin(list[i].R, list[i].AtStart, DirReach));
        Vector3 End(int i) => MapWriter.ToVector(list[i].AtStart ? list[i].R.Points[0] : list[i].R.Points[^1]);
        if (Tees.Contains(node))
        {
            int i0 = Enumerable.Range(0, 3).First(i => runs[i].Oneway && !list[i].AtStart), i1 = Enumerable.Range(0, 3).First(i => runs[i].Oneway && list[i].AtStart), s = 3 - i0 - i1;
            var a = new[] { A(i0), A(i1), A(s) };
            if (a.Any(x => x.Away.LengthSquared() < 0.5f) || Vector2.Dot(a[0].Away, a[1].Away) > -MathF.Cos(45 * MathF.PI / 180)) return null;
            Junctions.WidenPaved(list[s].R, list[s].AtStart);
            var h = Vector2.Normalize(a[1].Away - a[0].Away);
            var def = Vector2.Dot(a[2].Away, new Vector2(-h.Y, h.X)) > 0 ? TeeR : TeeL;
            return new() { OsmNode = node, Anchor = End(i0), Def = def, Arms = a, ForceNodes = [def.Through[0], def.Through[1], def.Side[0]] };
        }
        if (runs.Any(x => !x.Oneway)) return null;
        int into = list.Count(e => !e.AtStart);
        if (into is not (1 or 2)) return null;
        bool split = into == 1;
        int stem = list.FindIndex(e => split ? !e.AtStart : e.AtStart);
        var br = Enumerable.Range(0, 3).Where(i => i != stem).ToArray();
        var sa = A(stem);
        if (sa.Away.LengthSquared() < 0.5f) return null;
        // Winkel der Äste gegen die Verlängerung des Stamms, von oben gesehen im Uhrzeigersinn
        float Dev(int i) { var v = A(i).Away; var f = -sa.Away; return MathF.Atan2(f.X * v.Y - f.Y * v.X, Vector2.Dot(f, v)) * 180 / MathF.PI; }
        float d0 = Dev(br[0]), d1 = Dev(br[1]);
        if (d0 > d1) { (d0, d1) = (d1, d0); br = [br[1], br[0]]; }
        // Seitenast rechts herum (45°) oder links herum: kleinere Abweichung nach bester Drehung
        static float Spread(float a, float b) { float m = (a + b) / 3; return m * m + (a - m) * (a - m) + (b - m) * (b - m); }
        bool cw = Spread(d0, d1 - 45) <= Spread(d1, d0 + 45);
        int main = cw ? br[0] : br[1], side = cw ? br[1] : br[0];
        // von der Einmündung aus rückwärts gesehen liegt „im Uhrzeigersinn“ links in Fahrtrichtung
        var fd = split ? (cw ? SplitR : SplitL) : (cw ? JoinL : JoinR);
        return new() { OsmNode = node, Anchor = End(stem), Def = fd, Arms = [sa, A(main), A(side)], ForceNodes = [fd.Through[0], fd.Through[1], fd.Side[0]] };
    }
    /// <summary>Richtung eines Arms über so viele Meter.</summary>
    public const float DirReach = 15f;

    /// <summary>Übergänge zwischen Rampen und Fahrgassen.</summary>
    public static IEnumerable<Junctions.Plan> TransitionPlans(List<RoadEntry> roads)
    {
        foreach (var (node, (a, b, exit)) in Transitions)
        {
            if (!roads.Contains(a) || !roads.Contains(b) || a.End?.OsmNode != node || b.Start?.OsmNode != node) continue;
            yield return new() { OsmNode = node, Anchor = MapWriter.ToVector(a.Points[^1]), Def = exit ? Off : On,
                                 Arms = [new(a, Junctions.AwayWithin(a, false, DirReach)), new(b, Junctions.AwayWithin(b, true, DirReach))], ForceNodes = [0, 1] };
        }
    }

    /// <summary>Reihenfolge beim Setzen: Gabeln, die in OSM gut zum Prefab passen, zuerst – an ihnen richten sich direkt
    /// anschließende Nachbarn aus; Einmündungen und Übergänge zuletzt.</summary>
    public static float Order(Junctions.Plan p, Interchanges.PpdSource src) => !Is(p.Def) ? 0 : IsFork(p.Def) ? 1 + FitCost(p, src) / 1000 : IsTee(p.Def) ? 1e6f : 2e6f;
    private static float FitCost(Junctions.Plan p, Interchanges.PpdSource src) =>
        Fit(p, src).Cost;

    /// <summary>Bezugspunkt einer Gabel: auf der Knotenlinie des Stamms neben dem Schnittpunkt der Spurmitten.</summary>
    public static Vector3 Center(Junctions.Def d, IReadOnlyList<Vector3> pos)
    {
        if (!IsFork(d)) return (pos[d.Through[0]] + pos[d.Through[1]]) / 2;
        var s = pos[d.Through[0]]; var m = pos[d.Through[1]] - s; m.Y = 0;
        return s + Vector3.Normalize(m) * (OneWayForks.KindOf(d)?.Stem ?? StemArm);
    }

    /// <summary>Steilste Prefab-Ebene längs und quer zur Fahrgasse (Anteil); quer in der Originalkarte bis 8 %, aber so dicht hintereinander
    /// fährt sich mehr als eine übliche Querneigung unruhig.</summary>
    public const float MaxSlope = 0.08f, MaxCross = 0.035f;

    /// <summary>Gewünschte Höhe je Arm: die Fahrgasse neben dem Prefab-Knoten; am direkt angehängten Nachbarn dessen Knoten.</summary>
    public static float[] Heights(Junctions.Plan p, Vector3[] pos)
    {
        var h = new float[p.Arms.Length];
        for (int i = 0; i < h.Length; i++)
        {
            var q = pos[p.NodeOf[i]];
            if (i == p.SnapArm) { h[i] = q.Y; continue; }
            // nächster Punkt der Straße (nur auf den ersten Metern ab diesem Ende)
            var pts = p.Arms[i].Road.Points; var a = new Vector2(p.Anchor.X, p.Anchor.Z); var v = new Vector2(q.X, q.Z);
            bool st = Vector2.DistanceSquared(new((float)pts[0][0], (float)pts[0][2]), a) <= Vector2.DistanceSquared(new((float)pts[^1][0], (float)pts[^1][2]), a);
            float best = float.MaxValue, arc = 0; h[i] = p.Anchor.Y;
            for (int k = 0; k + 1 < pts.Count && arc < 40; k++)
            {
                var c = MapWriter.ToVector(st ? pts[k] : pts[^(k + 1)]); var e = MapWriter.ToVector(st ? pts[k + 1] : pts[^(k + 2)]);
                var c2 = new Vector2(c.X, c.Z); var d = new Vector2(e.X, e.Z) - c2; float l2 = d.LengthSquared();
                float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(v - c2, d) / l2, 0, 1), dist = Vector2.Distance(v, c2 + d * t);
                if (dist < best) { best = dist; h[i] = c.Y + (e.Y - c.Y) * t; }
                arc += MathF.Sqrt(l2);
            }
        }
        return h;
    }

    /// <summary>Gefälle der Ebene durch die gewünschten Höhen der Knoten; ein Übergang (zwei Knoten) neigt sich nur längs, an einer Gabel
    /// hängend dazu quer wie sie.</summary>
    public static Vector2 PlaneOf(Junctions.Plan p, Vector3[] placed, float[] want)
    {
        Vector2 At(int i) => new(placed[p.NodeOf[i]].X, placed[p.NodeOf[i]].Z);
        var a = At(1) - At(0); Vector2 g;
        if (p.Arms.Length == 2)
        {
            g = a * ((want[1] - want[0]) / a.LengthSquared());
            if (p.SnapArm >= 0) { var n = Vector2.Normalize(new Vector2(-a.Y, a.X)); g += n * Vector2.Dot(n, p.SnapTo.Plan.Slope); }
        }
        else
        {
            var b = At(2) - At(0); float det = a.X * b.Y - a.Y * b.X, h1 = want[1] - want[0], h2 = want[2] - want[0];
            if (MathF.Abs(det) < 1) return Vector2.Zero;
            g = new Vector2((h1 * b.Y - h2 * a.Y) / det, (h2 * a.X - h1 * b.X) / det);
            var n = Vector2.Normalize(new Vector2(-a.Y, a.X)); float cross = Vector2.Dot(g, n);
            g += n * (Math.Clamp(cross, -MaxCross, MaxCross) - cross);
        }
        return g.Length() > MaxSlope ? Vector2.Normalize(g) * MaxSlope : g;
    }

    /// <summary>Gewicht der Richtung: 1 rad Abweichung zählt wie so viele Meter seitlicher Versatz.</summary>
    public const float AngleArm = 10f;
    private const float Along = 12f, Aside = 3f, Turn = 25f;

    /// <summary>Beste Lage einer Gabel oder Einmündung: Drehung und Ort, bei denen ihre Knoten am besten auf den Fahrgassen
    /// liegen (seitlicher Abstand und Richtung). Ein kurzes Stück bis zu einem schon gesetzten Prefab zählt nach der Enge
    /// seines Bogens.
    /// Zurück: Drehung (rad), Ort des ersten Knotens, Restfehler.</summary>
    public static (float Rot, Vector2 Stem, float Cost) Fit(Junctions.Plan p, Interchanges.PpdSource src)
    {
        var A = new Site(p, src);
        // Nachbargabel so nah, dass keine Straße dazwischen passt: beide Prefabs hängen direkt aneinander und werden zusammen eingepasst
        int ja = Array.FindIndex(p.Arms, a => Direct.Contains(a.Road)), jb = -1; Site? B = null;
        if (ja >= 0 && Plans.Values.FirstOrDefault(q => q != p && q.Arms.Any(a => a.Road == p.Arms[ja].Road)) is { } nb && Junctions.PendingNodes.Contains(nb.OsmNode))
        { B = new Site(nb, src); jb = Array.FindIndex(nb.Arms, a => a.Road == p.Arms[ja].Road); }
        var a0 = new Vector2(p.Anchor.X, p.Anchor.Z);
        var stemDir = -p.Arms[0].Away;                                   // vom Stamm in die Gabel
        float rot0 = Ang(p.Arms[0].Away) - Ang(A.Out[0]);
        (float Rot, Vector2 Stem, float Cost) best = (rot0, a0, float.MaxValue);
        float along = OneWayForks.KindOf(p.Def) is { Length: > 20 } ? OneWayForks.LongAlong : Along;
        void Search(float rc, float sc, float qc, float dr, float ds, float dq, int m, ref (float R, float S, float Q) at)
        {
            for (int ir = -m; ir <= m; ir++)
            {
                float rot = rc + ir * dr;
                if (MathF.Abs(rot - rot0) > Turn * MathF.PI / 180 + 1e-4f) continue;
                for (int ia = -m; ia <= m; ia++)
                {
                    float s = sc + ia * ds; if (MathF.Abs(s) > along + 1e-3f) continue;
                    for (int iq = -m; iq <= m; iq++)
                    {
                        float q = qc + iq * dq; if (MathF.Abs(q) > Aside) continue;
                        var t = a0 + stemDir * s + new Vector2(-stemDir.Y, stemDir.X) * q;
                        float cost = A.Cost(rot, t, B is null ? -1 : ja, 0.002f * (s * s + q * q), best.Cost);
                        if (B is not null && cost < best.Cost)
                        {
                            // Lage der Nachbargabel: gemeinsamer Knoten, Richtungen entgegengesetzt
                            float rb = Ang(-Rot(A.Out[ja], rot)) - Ang(B.Out[jb]);
                            cost = B.Cost(rb, t + Rot(A.At[ja], rot) - Rot(B.At[jb], rb), jb, cost, best.Cost);
                        }
                        if (cost < best.Cost) { at = (rot, s, q); best = (rot, t + Rot(A.At[0], rot), cost); }
                    }
                }
            }
        }
        var x = (R: rot0, S: 0f, Q: 0f);
        Search(rot0, 0, 0, 2.5f * MathF.PI / 180, along / 10, 0.3f, 10, ref x);
        if (along > Along) Search(x.R, x.S, x.Q, 1.25f * MathF.PI / 180, along / 50, 0.2f, 5, ref x);
        Search(x.R, x.S, x.Q, 0.5f * MathF.PI / 180, 0.3f, 0.1f, 5, ref x);
        if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
            Console.Error.WriteLine($"RESTFIT {p.OsmNode} {p.Def.Prefab.Unit}{(B is null ? "" : " mit " + B.Plan.OsmNode)} gedreht {(x.R - rot0) * 180 / MathF.PI:0.0}° längs {x.S:0.0} quer {x.Q:0.0} Fehler {best.Cost:0.00}");
        return best;
    }

    /// <summary>Ein Prefab mit den Wegen, an denen es liegen soll. Knoten in der Reihenfolge der Arme, Ursprung ist der
    /// Bezugspunkt (<see cref="Center"/>).</summary>
    private sealed class Site
    {
        public readonly Junctions.Plan Plan;
        public readonly Vector2[] At, Out;
        readonly List<(Vector2 A, Vector2 B, (float Left, float Right) E)> beside = []; readonly (float Left, float Right)[]? edge;
        readonly List<Vector2>[] lines; readonly float[] need, arcs; readonly (Vector2 At, Vector2 Dir)?[] link; readonly bool tee; readonly float side = 1;

        public Site(Junctions.Plan p, Interchanges.PpdSource src)
        {
            Plan = p; tee = IsTee(p.Def);
            var local = Junctions.LocalNodes(p.Def, src); var outw = Junctions.LocalOut(p.Def, src);
            var nodeOf = p.ForceNodes!; int n = p.Arms.Length;
            var c = Center(p.Def, local);
            if (OneWayForks.KindOf(p.Def) is { } kind)
                side = kind.Length > 20 ? SideWeight : p.Arms.Count(a => RunAt((a.Road, Junctions.StartsAt(a.Road, p.Anchor))).Roundabout == true) == 2 ? OneWayForks.RingSide : 1;
            At = nodeOf.Select(k => new Vector2(local[k].X - c.X, local[k].Z - c.Z)).ToArray(); Out = nodeOf.Select(k => outw[k]).ToArray();
            lines = new List<Vector2>[n]; need = new float[n]; arcs = new float[n]; link = new (Vector2, Vector2)?[n];
            if (OneWayForks.Is(p.Def))
            {
                // die Gegenrichtung und andere Einbahnstraßen daneben: kein Arm soll auf ihrer Fahrbahn landen
                edge = [.. p.Arms.Select(a => RunAt((a.Road, Junctions.StartsAt(a.Road, p.Anchor)))).Select((x, i) => OneWayForks.Edges(x) is var e && Junctions.StartsAt(p.Arms[i].Road, p.Anchor) ? e : (e.Right, e.Left))];
                var a0 = new Vector2(p.Anchor.X, p.Anchor.Z); var arms = p.Arms.Select(a => a.Road).ToHashSet();
                foreach (var r in Junctions.AllRoads.Where(r => !arms.Contains(r) && r.Points.Count > 1 && r.Runs.All(x => x.Oneway) && !Overlaps.IsFoot(r.Runs[0])))
                    for (int k = 0; k + 1 < r.Points.Count; k++)
                    {
                        Vector2 a = new((float)r.Points[k][0], (float)r.Points[k][2]), b = new((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                        var d = b - a; float l2 = d.LengthSquared(); if (l2 < 1e-4f) continue;
                        if (Vector2.Distance(a0, a + d * Math.Clamp(Vector2.Dot(a0 - a, d) / l2, 0, 1)) < OneWayForks.BesideReach) beside.Add((a, b, OneWayForks.Edges(r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1])));
                    }
            }
            for (int i = 0; i < n; i++)
            {
                var r = p.Arms[i].Road; bool st = Junctions.StartsAt(r, p.Anchor);
                var l = Line(r, st);
                var far = st ? r.End : r.Start;
                if (far is { Kind: "node", OsmNode: long id } && id != p.OsmNode)
                {
                    // hinter einem Übergang geht es auf der Rampe weiter
                    if (Transitions.TryGetValue(id, out var tr)) { var o = tr.Before == r ? tr.After : tr.Before; l.AddRange(Line(o, o.Start?.OsmNode == id).Skip(1)); need[i] = 2 * TransHalf; }
                    else if (Junctions.PendingNodes.Contains(id)) need[i] = Tees.Contains(id) ? TeeArm : Plans.TryGetValue(id, out var np) ? ArmLength(np, r, src) : ForkArm;
                }
                else if (Interchanges.ArcLengthOf(r) < (OneWayForks.Is(p.Def) ? OneWayForks.LinkMax : LinkMax) && Junctions.PlacedEnds.TryGetValue(r, out var q) && q.Plan != p && q.Plan.NodePos.Length > 0 && Is(q.Plan.Def))
                {
                    int k = q.Plan.NodeOf[q.Arm]; var at = q.Plan.NodePos[k]; var dr = q.Plan.Inward[k];
                    link[i] = (new(at.X, at.Z), Vector2.Normalize(new Vector2(dr.X, dr.Z)));
                }
                need[i] += MinLink + (OneWayForks.Is(p.Def) ? 1 : 0);        // etwas mehr, als Prepare verlangt: das lange rückt sonst genau bis an die Grenze
                l.Insert(0, l[0] - AlongDir(l, 0, 3) * (OneWayForks.KindOf(p.Def) is { Length: > 20 } ? OneWayForks.LongAlong : Along) * 1.5f);
                lines[i] = l; for (int k = 1; k < l.Count; k++) arcs[i] += Vector2.Distance(l[k - 1], l[k]);
            }
        }

        /// <summary>Fehler dieser Lage (Bezugspunkt t, Drehung rot) ohne den Arm skip, zu cost addiert; bricht ab limit ab.</summary>
        public float Cost(float rot, Vector2 t, int skip, float cost, float limit)
        {
            for (int i = 0; i < At.Length && cost < limit; i++)
                if (i != skip) cost += Arm(i, t + Rot(At[i], rot), Rot(Out[i], rot));
            return cost;
        }

        float Arm(int i, Vector2 w, Vector2 o)
        {
            bool ow = OneWayForks.Is(Plan.Def);
            if (link[i] is { } k && !ow)
            {
                // Bogen zwischen den beiden Prefabs: Richtungsänderung je Meter, LinkRadius zählt 1
                var ch = k.At - w; float len = MathF.Max(ch.Length(), 0.3f);
                float bend = (MathF.Abs(Turned(o, ch)) + MathF.Abs(Turned(ch, k.Dir))) * LinkRadius / len, room = MinLink - len;
                return bend * bend + (room > 0 ? 4 * room * room : 0);
            }
            var (arc, dist) = Nearest(lines[i], w);
            float an = Turned(o, AlongDir(lines[i], arc, DirReach / 2)) * AngleArm * (ow && i == 0 ? OneWayForks.StemTurn : 1), rm = need[i] - (arcs[i] - arc);
            float weight = tee && i == 2 ? SideWeight : i == 2 ? side : 1;                  // Zufahrt: folgt mit einem Bogen
            float tight = ow && link[i] is { } n ? LinkRadius * Relax.Tightest(w, o, n.At, n.Dir) : 0;       // … und nach der Enge des Bogens bis zum Nachbarn
            float over = 0;
            if (edge is not null) foreach (var (a, b, e) in beside) over = MathF.Max(over, OneWayForks.ClearGap - Relax.Gap(w, o, edge[i], a, b, e));
            return weight * (dist * dist + an * an) + (rm > 0 ? 4 * rm * rm : 0) + tight * tight * OneWayForks.LinkWeight + 4 * over * over;
        }
    }

    /// <summary>Geplante Gabeln und Einmündungen (OSM-Knoten) und die Wege dazwischen, die für zwei Prefabs zu kurz sind.</summary>
    public static readonly Dictionary<long, Junctions.Plan> Plans = [];
    public static readonly HashSet<RoadEntry> Direct = [];
    /// <summary>Vor dem Setzen: Nachbarn merken, die direkt aneinander anschließen müssen.</summary>
    public static void SetPlans(IEnumerable<Junctions.Plan> plans, Interchanges.PpdSource src)
    {
        Plans.Clear(); Direct.Clear();
        foreach (var p in plans) if (IsFork(p.Def)) Plans[p.OsmNode] = p;
        foreach (var p in Plans.Values)
            foreach (var a in p.Arms)
                if (a.Road.Start?.OsmNode is long s && a.Road.End?.OsmNode is long e && s != e && Plans.ContainsKey(s) && Plans.ContainsKey(e)
                    && Interchanges.ArcLengthOf(a.Road) < ArmLength(Plans[s], a.Road, src) + ArmLength(Plans[e], a.Road, src) + MinLink) Direct.Add(a.Road);
    }

    /// <summary>So weit (m) reicht die geplante Gabel auf dieser Straße.</summary>
    private static float ArmLength(Junctions.Plan p, RoadEntry r, Interchanges.PpdSource src)
    {
        if (OneWayForks.KindOf(p.Def) is not { } k) return ForkArm;
        int i = Array.FindIndex(p.Arms, a => a.Road == r);
        if (i <= 0) return k.Stem;
        var local = Junctions.LocalNodes(p.Def, src); var c = Center(p.Def, local); var q = local[p.ForceNodes![i]];
        return Vector2.Distance(new(c.X, c.Z), new(q.X, q.Z));
    }

    private static Vector2 Rot(Vector2 v, float a) { float c = MathF.Cos(a), s = MathF.Sin(a); return new(v.X * c - v.Y * s, v.X * s + v.Y * c); }
    /// <summary>Bogen zwischen zwei Prefabs: dieser Radius (m) zählt so viel wie 1 m Versatz; Stücke bis zu dieser Länge (m)
    /// zählen als kurz (längere folgen wieder der OSM-Linie).</summary>
    public const float LinkRadius = 30f, LinkMax = 35f;
    /// <summary>Gewicht der Zufahrt an einer Einmündung gegenüber der Fahrgasse.</summary>
    public const float SideWeight = 0.15f;

    private static List<Vector2> Line(RoadEntry r, bool fromStart) =>
        (fromStart ? r.Points : Enumerable.Reverse(r.Points)).Select(q => new Vector2((float)q[0], (float)q[2])).ToList();

    /// <summary>Drehung (rad) von a nach b.</summary>
    private static float Turned(Vector2 a, Vector2 b) => MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));

    private static float Ang(Vector2 v) => MathF.Atan2(v.Y, v.X);

    private static (float Arc, float Dist) Nearest(List<Vector2> l, Vector2 q)
    {
        float best = float.MaxValue, at = 0, acc = 0;
        for (int i = 1; i < l.Count; i++)
        {
            var ab = l[i] - l[i - 1]; float len = ab.Length();
            float t = len > 1e-4f ? Math.Clamp(Vector2.Dot(q - l[i - 1], ab) / (len * len), 0, 1) : 0;
            float d = Vector2.Distance(q, l[i - 1] + ab * t);
            if (d < best) { best = d; at = acc + t * len; }
            acc += len;
        }
        return (at, best);
    }

    /// <summary>Richtung der Linie ab Bogenlänge s über reach m.</summary>
    private static Vector2 AlongDir(List<Vector2> l, float s, float reach)
    {
        Vector2 At(float d)
        {
            for (int i = 1; i < l.Count; i++) { float len = Vector2.Distance(l[i - 1], l[i]); if (d <= len || i == l.Count - 1) return l[i - 1] + (l[i] - l[i - 1]) * (len > 1e-4f ? Math.Clamp(d / len, 0, 1) : 0); d -= len; }
            return l[^1];
        }
        float total = 0; for (int i = 1; i < l.Count; i++) total += Vector2.Distance(l[i - 1], l[i]);
        float a = MathF.Min(s, MathF.Max(0, total - 1)), b = MathF.Min(a + reach, total);
        var v = At(b) - At(a);
        return v.LengthSquared() > 1e-8f ? Vector2.Normalize(v) : Vector2.UnitX;
    }
}
