// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;
using BlinkerType = TruckLib.Models.Ppd.BlinkerType;

namespace Osm2Ets.Writer;

/// <summary>
/// Eigene Einmündungs-Prefabs, wo keins des Spiels passt: Ein Weg trifft die Straße spitz und so dicht neben einer Kreuzung, dass
/// er bisher nur an ihrem Rand endete (<see cref="Junctions.YieldEnds"/>). Form und Fahrspuren sind hier gerechnet; das Aussehen
/// kommt über Verweise auf Materialien des Spiels (<see cref="Pattern"/>). Im Mod liegen je Stelle prefab2/osm2ets/tee_N.ppd/.pmd/.pmg und die Definition def/world/prefab.osm2ets.sii.
/// Editor und Spiel nehmen solche Prefabs an, der Verkehr fährt darüber, und die Fläche trägt den eigenen Lkw. Kreuzungen nach dem Verlauf ihrer Straßen: <see cref="OwnJunctions"/>.
/// Aus: OSM2ETS_NO_OWN_TEES=1.
/// </summary>
public static class OwnTees
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_OWN_TEES") != "1";
    public const string Folder = "prefab2/osm2ets", DefFile = "prefab.osm2ets.sii";
    /// <summary>Halbe Breite (m) des Asphalts wie bei den Prefabs des Spiels: Landstraße, schmale Straße (ger4); Abstand der Spuren von der Mitte.</summary>
    public const float MainHalf = 5.25f, SideHalf = 2.4f, MainLane = 2.25f, SideLane = 1.25f;
    /// <summary>Flacher als so (Grad); so viel Gras (m) liegt am Knoten des Wegs schon neben der Straße; so weit (m) reicht das Prefab über die Ecken
    /// hinaus; so viel Straße (m) bleibt vor der Kreuzung und dahinter; Halbmesser (m) der stumpfen und der spitzen Ecke.</summary>
    public const float MostDeg = 40, Apart = 1f, Beyond = 1.5f, LeastBefore = 2.5f, LeastAfter = 10, WideRound = 12, TightRound = 0.5f;
    /// <summary>Höchster Höhenunterschied (m) der drei Knoten: Das Prefab ist eben.</summary>
    public const float MostRise = 0.25f;

    internal sealed record Shape(string Name, PrefabDescriptor Ppd, List<Vector2> Outline, List<Vector2[]> Dashes, HeightSignModel.Mesh Road);
    /// <summary>Vorbild fürs Aussehen: die Kreuzung des Spiels aus denselben beiden Straßen (mod_ger_63). Ihre .pmd nennt acht Materialien: 0 Linien, 4 das
    /// Netz ohne Bild unter der ganzen Fahrbahn, 6 der Asphalt wie auf ger1. Das Modell verweist nur auf diese Pfade; ins Mod kommt keine Datei des Spiels.</summary>
    internal const string Pattern = "/prefab2/cross_temp/ger/ger_r1_x_r1_narrow_tmpl.pmd", PatternLook = "ger_1";
    internal static string[]? GameMaterials; internal const string SolidPart = "coll_base";
    /// <summary>Materialien des Spiels für <see cref="OwnJunctions"/>: Netz, Asphalt und Linien aus <see cref="Pattern"/>, Schotter und sein weicher Rand aus der
    /// Feldweg-Einmündung (at_2i02y), Gehweg und Rinnstein aus einer Gehweg-Ecke.</summary>
    internal sealed record Look(string Net, string Asphalt, string Line, string Dirt, string DirtRim, string Walk, string Gutter);
    internal static Look? Materials;
    internal const string DirtPattern = "/prefab2/cross_temp/at/at_r1_x_r1_t_minim_field_tmpl.pmd", WalkPattern = "/prefab2/corners/ger/ger_r1_minim_x_r1_t_minim_tmpl_sw_a_narrow.pmd";
    /// <summary>Materialien nachschlagen; false, wenn ein Modell des Spiels fehlt oder anders aufgebaut ist.</summary>
    internal static bool Load(Interchanges.PpdSource src)
    {
        GameMaterials = src.MaterialsOf(Pattern, PatternLook) is { Count: 8 } mats ? [mats[4], mats[6], mats[0]] : null;
        Materials = GameMaterials is { } g && src.MaterialsOf(DirtPattern, PatternLook) is { Count: >= 8 } dirt && src.MaterialsOf(WalkPattern, PatternLook) is { Count: 3 } walk ? new(g[0], g[1], g[2], dirt[6], dirt[7], walk[1], walk[0]) : null;
        return Materials is not null;
    }
    /// <summary>Lage des Asphalts im Bild, an der Kreuzung gemessen: quer von der Straßenmitte zum Rand auf beiden Hälften gleich, längs 18 m je Kachel.</summary>
    internal const float MidU = 0.32f, EdgeU = 0.678f, TileV = 18f, LineU = 0.0625f, LineV = 0.2125f;
    static float U(float d) => MidU + (EdgeU - MidU) * MathF.Min(d / MainHalf, 1);
    internal static readonly List<Shape> Shapes = [];

    static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);
    static Vector2 Left(Vector2 d) => new(d.Y, -d.X);       // x Ost, z Süd

    /// <summary>Linie mit Bogenlängen; vor dem Anfang und hinter dem Ende gerade verlängert.</summary>
    internal sealed class Line
    {
        public readonly List<Vector2> P; public readonly List<double> Y; public readonly List<float> S = [0];
        public Line(IEnumerable<double[]> pts) { var l = pts.ToList(); P = [.. l.Select(V)]; Y = [.. l.Select(q => q[1])]; for (int i = 1; i < P.Count; i++) S.Add(S[^1] + Vector2.Distance(P[i - 1], P[i])); }
        public Line(IEnumerable<Vector2> pts, IEnumerable<double> heights) { P = [.. pts]; Y = [.. heights]; for (int i = 1; i < P.Count; i++) S.Add(S[^1] + Vector2.Distance(P[i - 1], P[i])); }
        public float Length => S[^1];
        (int I, float T) Find(float s) { int i = Math.Clamp(S.BinarySearch(s) is var k && k < 0 ? ~k - 1 : k - 1, 0, P.Count - 2); return (i, (s - S[i]) / MathF.Max(S[i + 1] - S[i], 1e-5f)); }
        public Vector2 At(float s) { var (i, t) = Find(s); return P[i] + (P[i + 1] - P[i]) * t; }
        public double Height(float s) { var (i, t) = Find(s); return Y[i] + (Y[i + 1] - Y[i]) * Math.Clamp(t, 0, 1); }
        public Vector2 Dir(float s) { s = Math.Clamp(s, 0, Length); return Vector2.Normalize(At(MathF.Min(s + 0.5f, Length)) - At(MathF.Max(s - 0.5f, 0))); }
        public (float S, float D) Near(Vector2 q)
        {
            float best = float.MaxValue, at = 0;
            for (int i = 0; i + 1 < P.Count; i++)
            {
                var ab = P[i + 1] - P[i]; float t = Math.Clamp(Vector2.Dot(q - P[i], ab) / MathF.Max(ab.LengthSquared(), 1e-6f), 0, 1), d = Vector2.Distance(q, P[i] + ab * t);
                if (d < best) (best, at) = (d, S[i] + t * ab.Length());
            }
            return (at, best);
        }
        /// <summary>Punkte von a bis b im Abstand off links der Laufrichtung.</summary>
        public List<Vector2> Offset(float a, float b, float off)
        {
            int n = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(b - a) / 1f));
            return [.. Enumerable.Range(0, n + 1).Select(k => a + (b - a) * k / n).Select(s => At(s) + Left(Dir(s)) * off)];
        }
    }

    public static void Clear() { Shapes.Clear(); Made.Clear(); }

    /// <summary>Stellen suchen, Straßen dort teilen und Pläne anhängen; nach dem Kürzen der Abzweige, vor <see cref="Overlaps.TuckYields"/>.</summary>
    public static int Apply(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs, List<Junctions.Plan> plans, Func<RunEntry, ResolvedStyle> resolve, Interchanges.PpdSource src, List<string> notes)
    {
        Clear(); if (!Enabled) return 0;
        Load(src);
        foreach (var (side, end) in Junctions.YieldEnds.ToList())
        {
            if (end is null || !roads.Contains(side)) continue;
            bool st = ReferenceEquals(side.Start, end); if (!st && !ReferenceEquals(side.End, end)) continue;
            if (resolve(st ? side.Runs[0] : side.Runs[^1]).RoadType != "ger4") continue;
            var tip = V(st ? side.Points[0] : side.Points[^1]);
            var main = roads.Where(o => o != side && o.Role != MappingConfig.VisibleRole && !MapWriter.IsRail(o) && !o.Closed && o.Points.Count >= 2).Select(o => (O: o, D: new Line(o.Points).Near(tip).D))
                .Where(x => x.D < MainHalf + SideHalf + 1).OrderBy(x => x.D).Select(x => x.O).FirstOrDefault();
            if (main is null || RunNear(main, tip).Oneway || resolve(RunNear(main, tip)).RoadType != "ger1" || main.Runs.Where(x => x.Bridge || x.Tunnel).Any(x => Enumerable.Range(x.From, x.To - x.From + 1).Any(k => Vector2.Distance(V(main.Points[k]), tip) < 50))) continue;
            if (One(side, st, main, roads, pairs, plans, src) is { } why) notes.Add($"{side.Id}: {why}");
        }
        return Shapes.Count;
    }

    static RunEntry RunNear(RoadEntry r, Vector2 p) { int k = Enumerable.Range(0, r.Points.Count - 1).MinBy(i => Vector2.Distance((V(r.Points[i]) + V(r.Points[i + 1])) / 2, p)); return r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1]; }

    static string? One(RoadEntry side, bool st, RoadEntry main, List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs, List<Junctions.Plan> plans, Interchanges.PpdSource src)
    {
        // Weg von seiner Spitze aus, Hauptstraße so gerichtet, dass er vorwärts neben ihr herläuft
        var d = new Line(st ? side.Points : Enumerable.Reverse(side.Points)); var fwd = new Line(main.Points); float a0 = fwd.Near(d.P[0]).S;
        bool along = Vector2.Dot(d.Dir(1), fwd.Dir(a0)) > 0; var m = along ? fwd : new Line(Enumerable.Reverse(main.Points)); a0 = m.Near(d.P[0]).S;
        var u = m.Dir(a0); if (Vector2.Dot(d.Dir(1), u) < MathF.Cos(MostDeg * MathF.PI / 180)) return "trifft die Straße zu steil";
        float hand = MathF.Sign(Vector2.Dot(d.At(4) - m.At(a0), Left(u)));       // 1: links von m
        // Knoten des Wegs: wo er ganz neben der Straße liegt
        float s0 = -1; for (float s = 0.5f; s < MathF.Min(30, d.Length - LeastAfter); s += 0.25f) if (m.Near(d.At(s)).D >= MainHalf + SideHalf + Apart) { s0 = s; break; }
        if (s0 < 0) return "läuft zu dicht neben der Straße";
        // Weg bis zur Mitte der Straße verlängern: seine Kanten schneiden ihren Rand
        var ext = new List<Vector2> { d.P[0] - d.Dir(0.5f) * 14 }; ext.AddRange(d.P); var dx = new Line(ext.Select(q => new double[] { q.X, 0, q.Y })); float shift = 14;
        (float M, float D)? Cross(float edge)   // Rand der Straße (links/rechts) × Kante des Wegs im Abstand edge links seiner Laufrichtung
        {
            var a = m.Offset(0, MathF.Min(m.Length, a0 + 45), hand * MainHalf); var b = dx.Offset(0, s0 + shift, edge); float la = MathF.Min(m.Length, a0 + 45) / (a.Count - 1), lb = (s0 + shift) / (b.Count - 1);
            for (int j = b.Count - 2; j >= 0; j--) for (int i = 0; i + 1 < a.Count; i++)
                {
                    Vector2 r = a[i + 1] - a[i], q = b[j + 1] - b[j]; float den = r.X * q.Y - r.Y * q.X; if (MathF.Abs(den) < 1e-6f) continue;
                    var w = b[j] - a[i]; float t = (w.X * q.Y - w.Y * q.X) / den, v = (w.X * r.Y - w.Y * r.X) / den;
                    if (t is >= 0 and <= 1 && v is >= 0 and <= 1) return ((i + t) * la, (j + v) * lb);
                }
            return null;
        }
        // stumpfe Ecke: Außenkante (von der Straße weg), spitze Ecke: Kante zur Straße hin
        if (Cross(hand * SideHalf) is not { } wide || Cross(-hand * SideHalf) is not { } tight) return "Kanten schneiden sich nicht";
        float Tangent(float round, (float M, float D) x, bool sharp) { float g = MathF.Acos(Math.Clamp(Vector2.Dot(m.Dir(x.M), dx.Dir(x.D)), -1, 1)); return round * (sharp ? 1 / MathF.Tan(g / 2) : MathF.Tan(g / 2)); }
        float tw = MathF.Min(Tangent(WideRound, wide, false), MathF.Min(wide.M - LeastBefore - 0.2f, s0 + shift - wide.D - 0.5f)), tt = MathF.Min(Tangent(TightRound, tight, true), s0 + shift - tight.D - 0.5f);
        if (tw < 0.3f || tt < 0.1f) return "kein Platz für die Ecken";
        float aE = MathF.Max(LeastBefore, wide.M - tw - Beyond), aW = MathF.Max(tight.M + tt, m.Near(d.At(s0)).S) + Beyond;
        if (aW > m.Length - LeastAfter) return "Straße zu kurz";
        double[] h = [d.Height(s0), m.Height(aE), m.Height(aW)]; if (h.Max() - h.Min() > MostRise) return $"Höhen {h.Max() - h.Min():0.00} m verschieden";
        double y = h.Average();
        // Umriss: von der Kreuzung aus an der Seite des Wegs entlang, um ihn herum und auf der anderen Straßenseite zurück
        static List<Vector2> Arc(Vector2 p, Vector2 c, Vector2 q) => [.. Enumerable.Range(1, 5).Select(k => k / 6f).Select(t => (1 - t) * (1 - t) * p + 2 * t * (1 - t) * c + t * t * q)];
        var ring = new List<Vector2>(); int[] mark = new int[2];
        var e1 = m.Offset(aE, wide.M - tw, hand * MainHalf); var o1 = dx.Offset(wide.D + tw, s0 + shift, hand * SideHalf);
        var i1 = dx.Offset(s0 + shift, tight.D + tt, -hand * SideHalf); var e2 = m.Offset(tight.M + tt, aW, hand * MainHalf); var far = m.Offset(aW, aE, -hand * MainHalf);
        ring.AddRange(e1); ring.AddRange(Arc(e1[^1], m.At(wide.M) + Left(m.Dir(wide.M)) * hand * MainHalf, o1[0])); ring.AddRange(o1); mark[0] = ring.Count - 1;
        ring.AddRange(i1); ring.AddRange(Arc(i1[^1], m.At(tight.M) + Left(m.Dir(tight.M)) * hand * MainHalf, e2[0])); ring.AddRange(e2); mark[1] = ring.Count - 1; ring.AddRange(far);
        // Knoten im Kreis: rechts der Fahrt hinein folgt der nächste
        var pos = new[] { d.At(s0), m.At(aE), m.At(aW) }; var inn = new[] { -d.Dir(s0), m.Dir(aE), -m.Dir(aW) };
        var c0 = (m.At((aE + aW) / 2) + pos[0]) / 2;
        // beide Umlaufrichtungen: welches Stück rechts von Knoten k beginnt, zeigt die Lage seines Anfangs
        List<Vector2> RightOf(int k)
        {
            float half = k == 0 ? SideHalf : MainHalf; var from = pos[k] - Left(inn[k]) * half;
            var parts = new[] { ring.GetRange(0, mark[0] + 1), ring.GetRange(mark[0] + 1, mark[1] - mark[0]), far };
            return parts.SelectMany(p => new[] { p, p.AsEnumerable().Reverse().ToList() }).MinBy(p => Vector2.Distance(p[0], from))!;
        }
        Vector3 L(Vector2 q) => new(q.X - c0.X, 0, q.Y - c0.Y);
        var ppd = new PrefabDescriptor();
        for (int k = 0; k < 3; k++)
        {
            var nd = new ControlNode { Position = L(pos[k]), Direction = new(inn[k].X, 0, inn[k].Y), InputLines = [.. Enumerable.Repeat(-1, 8)], OutputLines = [.. Enumerable.Repeat(-1, 8)] };
            nd.TerrainPoints[0] = [.. Thin(RightOf(k)).Select(q => new TerrainPoint(L(q), Vector3.UnitY))]; ppd.Nodes.Add(nd);
        }
        Lanes(ppd, pos, inn, [SideLane, MainLane, MainLane], L);
        // Mittellinie wie auf der Straße davor (Warnlinie vor einer Kreuzung)
        var dashes = new List<Vector2[]>(); const float Dash = 1.4f, Period = 2f, Wide = 0.06f;
        for (float s = aE + 0.3f; s + Dash <= aW; s += Period) { var (a, b) = (m.At(s), m.At(s + Dash)); var n = Left(Vector2.Normalize(b - a)) * Wide; dashes.Add([.. new[] { a + n, b + n, b - n, a - n }.Select(q => q - c0)]); }
        // sichtbare Fläche: zwei Hälften der Straße, zwei des Wegs, jede mit dem Bild von ihrer Mitte zum Rand
        var top = new HeightSignModel.Mesh { Colour = 0x00808080, Part = "vis" }; float sW = wide.M - tw, sT = tight.M + tt; var mouth = Cross(0) is { } x0 && x0.M > sW + 0.1f && x0.M < sT - 0.1f ? x0 : ((sW + sT) / 2, shift);
        var stops = new[] { aE, sW, mouth.Item1, sT, aW };
        foreach (float half in new[] { MainHalf, -MainHalf })
            for (int k = 0; k < 4; k++)
            {
                var (mid2, edge) = (m.Offset(stops[k], stops[k + 1], 0), m.Offset(stops[k], stops[k + 1], hand * half)); int f = top.V.Count, n = mid2.Count;
                for (int i = 0; i < n; i++) { float v = (stops[k] + (stops[k + 1] - stops[k]) * i / (n - 1) - aE) / TileV; top.Add(L(mid2[i]), Vector3.UnitY, new(MidU, v)); top.Add(L(edge[i]), Vector3.UnitY, new(EdgeU, v)); }
                for (int i = 0; i + 1 < n; i++) { int q = f + 2 * i; top.Tri(q, q + 1, q + 3); top.Tri(q, q + 3, q + 2); }
            }
        var spine = dx.Offset(s0 + shift, mouth.Item2, 0); spine[^1] = m.At(mouth.Item1) + Left(m.Dir(mouth.Item1)) * hand * MainHalf;
        var outer = m.Offset(mouth.Item1, sW, hand * MainHalf); outer.AddRange(Arc(e1[^1], m.At(wide.M) + Left(m.Dir(wide.M)) * hand * MainHalf, o1[0])); outer.AddRange(o1);
        var inner = i1.ToList(); inner.AddRange(Arc(i1[^1], m.At(tight.M) + Left(m.Dir(tight.M)) * hand * MainHalf, e2[0])); inner.AddRange(m.Offset(sT, mouth.Item1, hand * MainHalf));
        outer.AddRange(spine.SkipLast(1)); inner.AddRange(Enumerable.Reverse(spine).Skip(1));
        foreach (var poly in new[] { outer, inner })
        {
            int f = top.V.Count; foreach (var q in poly) { var (s, off) = dx.Near(q); top.Add(L(q), Vector3.UnitY, new(U(off), (s0 + shift - s) / TileV)); }
            foreach (var (a, b, c) in Triangles(poly)) top.Tri(f + a, f + b, f + c);
        }
        var name = $"tee_{Shapes.Count + 1}"; var path = $"/{Folder}/{name}.ppd"; src.Put(path, ppd); Shapes.Add(new(name, ppd, [.. ring.Select(q => q - c0)], dashes, top));
        // Straßen teilen: das Stück zur Kreuzung, der Rest und der Weg enden am Prefab
        var near = Cut(main, m, 0, aE, y, along, false); var rest = Cut(main, m, aW, m.Length, y, along, true);
        var lane = Cut(side, d, s0, d.Length, y, st, true);
        near.Id = main.Id + "n"; var prefab = new EndInfo { Kind = "prefab" };
        if (along) { near.Start = main.Start; near.End = prefab; rest.Start = new EndInfo { Kind = "prefab" }; rest.End = main.End; }
        else { near.End = main.End; near.Start = prefab; rest.End = new EndInfo { Kind = "prefab" }; rest.Start = main.Start; }
        foreach (var p in plans) for (int i = 0; i < p.Arms.Length; i++)
                if (p.Arms[i].Road == main && p.NodePos.Length > 0 && Vector2.Distance(new(p.NodePos[p.NodeOf[i]].X, p.NodePos[p.NodeOf[i]].Z), m.P[0]) < 1) { p.Arms[i] = p.Arms[i] with { Road = near }; Junctions.PlacedEnds[near] = (p, i); }
        for (int i = 0; i < pairs.Count; i++)
            if (along && pairs[i].To == main) pairs[i] = (pairs[i].From, near); else if (!along && pairs[i].From == main) pairs[i] = (near, pairs[i].To);
        (main.Points, main.Runs, main.Start, main.End, main.LengthM) = (rest.Points, rest.Runs, rest.Start, rest.End, rest.LengthM);
        (side.Points, side.Runs, side.LengthM) = (lane.Points, lane.Runs, lane.LengthM); if (st) side.Start = new EndInfo { Kind = "prefab" }; else side.End = new EndInfo { Kind = "prefab" };
        roads.Insert(roads.IndexOf(main) + 1, near);
        var arms = new Junctions.Arm[] { new(side, -inn[0]), new(near, -inn[1]), new(main, -inn[2]) };
        var world = pos.Select(q => new Vector3(q.X, (float)y, q.Y)).ToArray(); var mid = new Vector3(c0.X, (float)y, c0.Y);
        int origin = Enumerable.Range(0, 3).FirstOrDefault(i => !Junctions.StartsAt(arms[i].Road, mid), -1); if (origin < 0) { Connector.Reverse(side); origin = 0; }
        // TruckLib dreht das Prefab beim Einsetzen: die Drehung suchen, bei der seine Knoten auf ihren Plätzen liegen
        var unit = (TruckLib.Token)$"o2_{name}"; var plainPos = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
        var turnBy = Interchanges.YawTo(ppd, unit, plainPos[1] - plainPos[0], world[1] - world[0]); var placed = Interchanges.CalibrateNodes(ppd, unit, turnBy);
        for (int i = 0; i < 3; i++) if (Vector3.Distance(placed[i] - placed[0], world[i] - world[0]) > 0.05f) throw new InvalidOperationException($"Knoten {i} von {name} liegt falsch");
        var plan = new Junctions.Plan { OsmNode = Junctions.YieldEnds.First(q => q.R == side).End!.OsmNode ?? 0, Anchor = mid, Def = new(new($"o2_{name}", path, "default", "default"), [2, 1], [0]), Arms = arms,
            NodeOf = [0, 1, 2], Bend = new float[3], Origin = (ushort)origin, Rotation = turnBy, Position = world[0], NodePos = world, Inward = [.. inn.Select(q => new Vector3(q.X, 0, q.Y))] };
        plans.Add(plan); Made.Add(plan); for (int i = 0; i < 3; i++) { Junctions.PlacedEnds[arms[i].Road] = (plan, i); Junctions.Fixed.Add(arms[i].Road); }
        PrefabFootprint.OwnReach[$"o2_{name}"] = MainHalf - MainLane + 0.2f;
        return null;
    }

    /// <summary>Nur Punkte, an denen der Rand sichtbar abknickt.</summary>
    internal static List<Vector2> Thin(List<Vector2> l)
    {
        var res = new List<Vector2> { l[0] };
        for (int i = 1; i + 1 < l.Count; i++)
            if (Vector2.Distance(res[^1], l[i]) > 0.3f && Vector2.Dot(Vector2.Normalize(l[i] - res[^1]), Vector2.Normalize(l[i + 1] - l[i])) < 0.9995f) res.Add(l[i]);
        res.Add(l[^1]); return res;
    }

    /// <summary>Teil der Straße von a bis b (Bogenlänge von m), in ihrer eigenen Punktfolge; das Ende am Prefab auf Höhe y, 12 m weiter wie vorher.</summary>
    static RoadEntry Cut(RoadEntry r, Line m, float a, float b, double y, bool same, bool prefabFirst)
    {
        var s = new List<float> { a }; s.AddRange(m.S.Where(x => x > a + 1f && x < b - 1f)); s.Add(b);
        float at = prefabFirst ? a : b; double off = y - m.Height(at); const float Ease = 12;
        double Y(float x) { float t = Math.Clamp(1 - MathF.Abs(x - at) / MathF.Min(Ease, b - a), 0, 1); return m.Height(x) + off * t * t * (3 - 2 * t); }
        var pts = s.Select(x => new[] { (double)m.At(x).X, Y(x), m.At(x).Y }).ToList();
        // Abschnitt je Stück: der, in dem seine Mitte lag
        int last = m.P.Count - 1; var of = new List<RunEntry>();
        for (int i = 0; i + 1 < s.Count; i++)
        {
            float c = (s[i] + s[i + 1]) / 2; int k = 0; while (k + 2 < m.S.Count && m.S[k + 1] < c) k++; if (!same) k = last - 1 - k;
            of.Add(r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1]);
        }
        if (!same) { pts.Reverse(); of.Reverse(); }
        var runs = new List<RunEntry>();
        for (int i = 0; i < of.Count; i++) { int j = i; while (j + 1 < of.Count && of[j + 1] == of[i]) j++; runs.Add(of[i].Span(i, j + 1)); i = j; }
        var e = new RoadEntry { Id = r.Id, Chain = r.Chain, Piece = r.Piece, Role = r.Role, Points = pts, Runs = runs }; e.LengthM = Interchanges.ArcLengthOf(e); return e;
    }

    /// <summary>Fahrspuren: je Knoten ein Stück hinein und hinaus, dazwischen die Wege mit höchstens 100° Richtungsänderung. Aufbau (Verweise, Gabel-, Einmündungs-
    /// und Kreuzungspunkte, Netz fürs Navi) wie bei den Einmündungen des Spiels.</summary>
    static void Lanes(PrefabDescriptor ppd, Vector2[] pos, Vector2[] inn, float[] lane, Func<Vector2, Vector3> local)
    {
        const float Stub = 1f; int n = pos.Length; var curves = ppd.NavCurves;
        static Quaternion Q(Vector2 d) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-d.X, -d.Y));
        int Add(Vector2 a, Vector2 da, Vector2 b, Vector2 db, float len, int ends, int starts, int nav, BlinkerType blink, int prio)
        {
            var c = new NavCurve { Name = $"o2_{curves.Count}", LeadsToNodes = ((byte)ends, 1, (byte)starts, 1), StartPosition = local(a), EndPosition = local(b), StartRotation = Q(da), EndRotation = Q(db), Length = len, SemaphoreId = -1,
                NavNodeIndex = (uint)nav, AllowedVehicles = AllowedVehicles.AllVehicles, Blinker = blink, PriorityModifier = (TruckLib.Nibble)(byte)prio };
            curves.Add(c); return curves.Count - 1;
        }
        var moves = (from i in Enumerable.Range(0, n) from j in Enumerable.Range(0, n) where i != j && Vector2.Dot(inn[i], -inn[j]) > MathF.Cos(100 * MathF.PI / 180) select (I: i, J: j)).ToList();
        Vector2 In(int k) => pos[k] - Left(inn[k]) * lane[k]; Vector2 Out(int k) => pos[k] + Left(inn[k]) * lane[k];
        var input = new int[n]; var output = new int[n];
        for (int k = 0; k < n; k++)
        {
            input[k] = Add(In(k), inn[k], In(k) + inn[k] * Stub, inn[k], Stub, moves.Where(x => x.I == k).Sum(x => 1 << x.J), 1 << k, n + k, BlinkerType.NoBlinker, 0);
            output[k] = Add(Out(k) + inn[k] * Stub, -inn[k], Out(k), -inn[k], Stub, 1 << k, moves.Where(x => x.J == k).Sum(x => 1 << x.I), k, BlinkerType.NoBlinker, 0);
            ppd.Nodes[k].InputLines[0] = input[k]; ppd.Nodes[k].OutputLines[0] = output[k];
        }
        var turn = new List<(int C, int I, int J)>();
        foreach (var (i, j) in moves)
        {
            Vector2 a = In(i) + inn[i] * Stub, b = Out(j) + inn[j] * Stub; bool main = i > 0 && j > 0;
            float bend = inn[i].X * -inn[j].Y - inn[i].Y * -inn[j].X;                       // > 0: rechts (x Ost, z Süd)
            int c = Add(a, inn[i], b, -inn[j], Bend(a, inn[i], b, -inn[j]), 1 << j, 1 << i, j, main || MathF.Abs(bend) < 0.17f ? BlinkerType.NoBlinker : bend > 0 ? BlinkerType.RightBlinker : BlinkerType.LeftBlinker, main ? 12 : i > 0 ? 11 : 4);
            curves[input[i]].NextLines.Add(c); curves[c].PreviousLines.Add(input[i]); curves[c].NextLines.Add(output[j]); curves[output[j]].PreviousLines.Add(c); turn.Add((c, i, j));
        }
        // Punkte, an denen sich Wege teilen, treffen oder kreuzen
        void Meet(IEnumerable<(int C, float At)> l, int kind) { bool first = true; foreach (var (c, at) in l) { ppd.Intersections.Add(Cross(c, at, 6, first ? 0x20u | (uint)kind : 0u)); first = false; } }
        foreach (var g in turn.GroupBy(x => x.I).Where(g => g.Count() > 1)) Meet(g.Select(x => (x.C, 0f)), 0x10000);
        foreach (var g in turn.GroupBy(x => x.J).Where(g => g.Count() > 1)) Meet(g.Select(x => (x.C, curves[x.C].Length)), 0x20000);
        for (int x = 0; x < turn.Count; x++) for (int z = x + 1; z < turn.Count; z++)
                if (turn[x].I != turn[z].I && turn[x].J != turn[z].J)
                {
                    var (p, q) = (Points(curves[turn[x].C]), Points(curves[turn[z].C])); float best = 0.6f; (float A, float B)? hit = null;
                    foreach (var (pa, sa) in p) foreach (var (pb, sb) in q) if (Vector3.Distance(pa, pb) is var dd && dd < best) (best, hit) = (dd, (sa, sb));
                    if (hit is { } w) Meet([(turn[x].C, w.A), (turn[z].C, w.B)], 0);
                }
        // Netz: ein Knoten je Arm und einer je Einfahrt
        for (int k = 0; k < n; k++) { var nn = new NavNode { Type = NavNodeType.PhysicalNode, Index = (ushort)k }; nn.Connections.Add(Link(n + k, Stub, input[k])); ppd.NavNodes.Add(nn); }
        for (int k = 0; k < n; k++)
        {
            var nn = new NavNode { Type = NavNodeType.AiNode, Index = (ushort)input[k] };
            foreach (var (c, _, j) in turn.Where(x => x.I == k)) nn.Connections.Add(Link(j, curves[c].Length + Stub, c, output[j]));
            ppd.NavNodes.Add(nn);
        }
        // Übersichtskarte: Mitte mit allen Armen
        for (int k = 0; k < n; k++) ppd.MapPoints.Add(Point(local(pos[k]), 0x300u | 1u << k, 0, n)); ppd.MapPoints.Add(Point(local((pos[1] + pos[2]) / 2), 0x200u | (1u << n) - 1, 254, [.. Enumerable.Range(0, n)]));
    }
    /// <summary>Kartenpunkt: Größe „Auto“; das Navi-Feld (an welchem Knoten er liegt) hat TruckLib nicht als Eigenschaft, darum über die Bytes.</summary>
    internal static MapPoint Point(Vector3 p, uint nav, byte ext, params int[] neighbours)
    {
        using var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write((uint)RoadSize.Auto << 8 | ext); w.Write(nav); w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
        for (int k = 0; k < 6; k++) w.Write(k < neighbours.Length ? neighbours[k] : -1); w.Write(neighbours.Length); ms.Position = 0;
        var m = new MapPoint(); m.Deserialize(new BinaryReader(ms)); return m;
    }
    internal static Intersection Cross(int c, float at, float radius, uint flags)
    {
        using var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write((uint)c); w.Write(at); w.Write(radius); w.Write(flags); ms.Position = 0;
        var i = new Intersection(); i.Deserialize(new BinaryReader(ms)); return i;
    }
    internal static NavNodeConnectionInfo Link(int to, float len, params int[] curves) { var c = new NavNodeConnectionInfo { TargetNodeIndex = (ushort)to, Length = len }; foreach (int x in curves) c.CurveIndices.Add((ushort)x); return c; }

    /// <summary>Hermite-Kurve wie im Spiel: Tangenten so lang wie die Kurve.</summary>
    internal static Vector2 Hermite(Vector2 a, Vector2 da, Vector2 b, Vector2 db, float len, float t)
    { float t2 = t * t, t3 = t2 * t; return (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * len * da + (3 * t2 - 2 * t3) * b + (t3 - t2) * len * db; }
    internal static float Bend(Vector2 a, Vector2 da, Vector2 b, Vector2 db)
    {
        float len = Vector2.Distance(a, b);
        for (int k = 0; k < 8; k++) { float l = len; len = Enumerable.Range(0, 32).Sum(i => Vector2.Distance(Hermite(a, da, b, db, l, i / 32f), Hermite(a, da, b, db, l, (i + 1) / 32f))); }
        return len;
    }
    internal static List<(Vector3 P, float S)> Points(NavCurve c)
    {
        static Vector2 D(Quaternion q) { var v = Vector3.Transform(-Vector3.UnitZ, q); return new(v.X, v.Z); }
        Vector2 a = new(c.StartPosition.X, c.StartPosition.Z), b = new(c.EndPosition.X, c.EndPosition.Z);
        return [.. Enumerable.Range(0, 41).Select(i => i / 40f).Select(t => (Hermite(a, D(c.StartRotation), b, D(c.EndRotation), c.Length, t), t)).Select(x => (new Vector3(x.Item1.X, 0, x.Item1.Y), x.t * c.Length))];
    }

    static readonly List<Junctions.Plan> Made = [];

    /// <summary>Geländestreifen von Fußwegen neben den geteilten Straßen höchstens bis an deren Asphalt: Die Straße endet jetzt am Prefab, der lange Abschnitt des
    /// Wegs daneben bekam die Breite von weiter weg, und Gras lag auf dem Fahrbahnrand. Vor dem Setzen der Straßen.</summary>
    public static void KeepOff(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        foreach (var p in Made)
        {
            var near = p.Arms.Skip(1).Select(a => a.Road).Where(r => r.Points.Count >= 2).Select(r => new Line(r.Points)).ToList();
            foreach (var r in roads.Where(r => r.Points.Count >= 2 && Overlaps.IsFoot(r.Runs[0]) && styles.ContainsKey(r)))
                for (int i = 0; i + 1 < r.Points.Count; i++)
                {
                    Vector2 a = V(r.Points[i]), b = V(r.Points[i + 1]), c = new(p.Anchor.X, p.Anchor.Z); if (Vector2.Distance(a, c) > 60 || a == b || i >= styles[r].Length) continue;
                    var st = styles[r][i]; var (el, er) = TerrainClearance.Edges(st); var left = Left(Vector2.Normalize(b - a)); float l = st.TerrainLeft, rr = st.TerrainRight;
                    for (int k = 0; k <= 8; k++)
                        foreach (var m in near)
                        {
                            var q = a + (b - a) * k / 8f; var (s, d) = m.Near(q); if (s <= 0.01f || s >= m.Length - 0.01f || d > 25) continue;
                            bool onLeft = Vector2.Dot(m.At(s) - q, left) > 0; float free = MathF.Max(0, MathF.Floor((d - MainHalf - (onLeft ? el : er)) * 2) / 2); if (onLeft) l = MathF.Min(l, free); else rr = MathF.Min(rr, free);
                        }
                    if (l < st.TerrainLeft || rr < st.TerrainRight) styles[r][i] = st with { TerrainLeft = l, TerrainRight = rr };
                }
        }
    }

    // ---- Modell ------------------------------------------------------------------------------------------------------

    /// <summary>Dreiecke eines einfachen Vielecks (Ohren abschneiden).</summary>
    internal static List<(int A, int B, int C)> Triangles(List<Vector2> ring)
    {
        static float X(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        var idx = Enumerable.Range(0, ring.Count).ToList(); float area = 0; for (int i = 0; i < ring.Count; i++) { var (p, q) = (ring[i], ring[(i + 1) % ring.Count]); area += p.X * q.Y - q.X * p.Y; }
        float sign = MathF.Sign(area); var res = new List<(int, int, int)>();
        while (idx.Count > 3)
        {
            int best = -1; float score = float.MinValue;
            for (int i = 0; i < idx.Count; i++)
            {
                int a = idx[(i + idx.Count - 1) % idx.Count], b = idx[i], c = idx[(i + 1) % idx.Count]; float x = X(ring[a], ring[b], ring[c]) * sign; if (x <= 1e-7f) continue;
                if (idx.Any(k => k != a && k != b && k != c && X(ring[a], ring[b], ring[k]) * sign >= 0 && X(ring[b], ring[c], ring[k]) * sign >= 0 && X(ring[c], ring[a], ring[k]) * sign >= 0)) continue;
                float longest = MathF.Max(Vector2.Distance(ring[a], ring[b]), MathF.Max(Vector2.Distance(ring[b], ring[c]), Vector2.Distance(ring[a], ring[c]))), q = x / (longest * longest);
                if (q > score) (score, best) = (q, i);
            }
            if (best < 0) { best = Enumerable.Range(0, idx.Count).MinBy(i => MathF.Abs(X(ring[idx[(i + idx.Count - 1) % idx.Count]], ring[idx[i]], ring[idx[(i + 1) % idx.Count]]))); }   // nur noch entartete Ecken
            else res.Add((idx[(best + idx.Count - 1) % idx.Count], idx[best], idx[(best + 1) % idx.Count]));
            idx.RemoveAt(best);
        }
        res.Add((idx[0], idx[1], idx[2])); return res;
    }

    /// <summary>Asphalt, Netz und Linien mit den Materialien des Spiels, aufgebaut wie <see cref="Pattern"/>. Das Netz deckt sich dort mit der ganzen Fahrbahn und hat
    /// kein Bild. Es ist die Fläche, auf der die Räder stehen, und muss dafür in einem Teil liegen, dessen Name mit „coll“ beginnt: Im Teil „defaultpart“ sank der Lkw
    /// ein; alle 155 Kreuzungen unter cross_temp/ger haben solch einen Teil.</summary>
    internal static HeightSignModel.Mesh[] GameParts(Shape s)
    {
        var net = new HeightSignModel.Mesh { Plain = true, Colour = 0xFF000000, Part = SolidPart }; foreach (var p in s.Outline) net.Add(new(p.X, 0, p.Y), Vector3.UnitY, default); foreach (var (a, b, c) in Triangles(s.Outline)) net.Tri(a, b, c);
        var line = new HeightSignModel.Mesh { Colour = 0xFF808080, Part = "vis" };
        foreach (var q in s.Dashes)
        {
            int f = line.V.Count; float v = Vector2.Distance(q[0], q[1]) * LineV; Vector2[] uv = [new(0, 0), new(0, v), new(LineU, v), new(LineU, 0)];
            for (int i = 0; i < 4; i++) line.Add(new(q[i].X, 0.01f, q[i].Y), Vector3.UnitY, uv[i]); line.Tri(f, f + 1, f + 2); line.Tri(f, f + 2, f + 3);
        }
        return s.Dashes.Count > 0 ? [net, s.Road, line] : [net, s.Road];
    }

    /// <summary>Ersatz ohne die Materialien des Spiels: Asphalt und Linien mit eigenen Bildern; der Asphalt in Weltmaßen (4 m je Kachel).</summary>
    static HeightSignModel.Mesh[] Parts(Shape s)
    {
        var road = new HeightSignModel.Mesh { Part = SolidPart }; foreach (var p in s.Outline) road.Add(new(p.X, 0, p.Y), Vector3.UnitY, p / 4f); foreach (var (a, b, c) in Triangles(s.Outline)) road.Tri(a, b, c);
        var white = new HeightSignModel.Mesh { Part = "vis" };
        foreach (var q in s.Dashes) { int f = white.V.Count; foreach (var p in q) white.Add(new(p.X, 0.012f, p.Y), Vector3.UnitY, new(0.5f)); white.Tri(f, f + 1, f + 2); white.Tri(f, f + 2, f + 3); }
        return s.Dashes.Count > 0 ? [road, white] : [road];
    }

    /// <summary>Graues Rauschen mit einer helleren und dunkleren Körnung. Der Ton ist aus Bildern des Spiels zurückgerechnet: Mit 118/112/107 war die Fläche
    /// (linear) etwa 2,5- bis 3-mal so hell wie die Straße daneben und zu rötlich.</summary>
    static byte[] Asphalt(int size)
    {
        var rnd = new Random(7); var res = new byte[size * size * 4];
        float[] coarse = [.. Enumerable.Range(0, 32 * 32).Select(_ => (float)rnd.NextDouble() - 0.5f)];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float fx = x * 32f / size, fy = y * 32f / size; int ix = (int)fx, iy = (int)fy; float tx = fx - ix, ty = fy - iy; float C(int a, int b) => coarse[(b & 31) * 32 + (a & 31)];
                float n = (C(ix, iy) * (1 - tx) + C(ix + 1, iy) * tx) * (1 - ty) + (C(ix, iy + 1) * (1 - tx) + C(ix + 1, iy + 1) * tx) * ty, g = ((float)rnd.NextDouble() - 0.5f) * 18 + n * 9; int o = (y * size + x) * 4;
                res[o] = (byte)(70 + g); res[o + 1] = (byte)(72 + g); res[o + 2] = (byte)(73 + g); res[o + 3] = 255;
            }
        return res;
    }
    /// <summary>Material. Der physikalische Stoff „road“ macht die Fläche befahrbar: Ohne ihn sank der Lkw bis aufs Gelände darunter ein (im Spiel gesehen).
    /// Name und Schreibweise wie in den Beispiel-Materialien der SCS Blender Tools.</summary>
    internal static string Mat(string name, bool drive) => HeightSignModel.Mat(name).Replace($"/{HeightSignModel.Folder}/", $"/{Folder}/").Replace("clamp", "repeat")
        .Replace("\tadditional_ambient", (drive ? "\tsubstance : \"road\"\n" : "") + "\tadditional_ambient");

    /// <summary>Dateien ins Mod schreiben; ohne Prefab die eines früheren Laufs entfernen.</summary>
    public static int Write(string modRoot, string defDir)
    {
        var dir = Path.Combine([modRoot, .. Folder.Split('/')]); var def = Path.Combine(defDir, "world", DefFile);
        if (Directory.Exists(dir)) Directory.Delete(dir, true); if (File.Exists(def)) File.Delete(def); if (Shapes.Count + OwnJunctions.Sites.Count == 0) return 0;
        Directory.CreateDirectory(dir); Directory.CreateDirectory(Path.GetDirectoryName(def)!);
        if (GameMaterials is null) foreach (var (name, size, rgba) in new[] { ("asphalt", 256, Asphalt(256)), ("white", 8, Enumerable.Repeat(new byte[] { 200, 196, 190, 255 }, 64).SelectMany(x => x).ToArray()) })
        {
            File.WriteAllBytes(Path.Combine(dir, name + ".dds"), Logos.Dds(size, size, rgba, mips: true)); File.WriteAllBytes(Path.Combine(dir, name + ".tobj"), Logos.Tobj($"/{Folder}/{name}.dds", mips: true));
            File.WriteAllText(Path.Combine(dir, name + ".mat"), Mat(name, name == "asphalt"), new UTF8Encoding(false));
        }
        var sb = new StringBuilder("SiiNunit\n{\n# Eigene Kreuzungen und Einmündungen, erzeugt von osm2ets\n");
        void Save(string name, PrefabDescriptor ppd, HeightSignModel.Mesh[] parts, IEnumerable<string> mats)
        {
            ppd.Save(Path.Combine(dir, name + ".ppd")); File.WriteAllBytes(Path.Combine(dir, name + ".pmg"), HeightSignModel.Pmg(parts));
            File.WriteAllBytes(Path.Combine(dir, name + ".pmd"), HeightSignModel.Pmd(parts.Select(x => x.Part).Distinct().Count(), [.. mats]));
            sb.Append($"prefab_model : prefab.o2_{name}\n{{\n\tname: \"osm2ets {name}\"\n\tmodel_desc: \"/{Folder}/{name}.pmd\"\n\tprefab_desc: \"/{Folder}/{name}.ppd\"\n\tcategory: \"osm2ets\"\n}}\n\n");
        }
        foreach (var s in Shapes) { var parts = GameMaterials is null ? Parts(s) : GameParts(s); Save(s.Name, s.Ppd, parts, (GameMaterials ?? [$"/{Folder}/asphalt.mat", $"/{Folder}/white.mat"]).Take(parts.Length)); }
        foreach (var o in OwnJunctions.Sites.Values.OrderBy(o => o.Name, StringComparer.Ordinal)) { var parts = OwnJunctions.Parts(o, Materials!, o.Lines); Save(o.Name, o.Ppd, [.. parts.Select(x => x.M)], parts.Select(x => x.Mat)); }
        File.WriteAllText(def, sb.Append("}\n").ToString(), new UTF8Encoding(false)); return Shapes.Count + OwnJunctions.Sites.Count;
    }
}
