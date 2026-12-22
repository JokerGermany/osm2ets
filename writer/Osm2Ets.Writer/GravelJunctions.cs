// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Einmündungen von Schotterwegen abseits der Landstraßen: Gabelung dreier Schotterwege (<see cref="GravelT"/>), Schotterweg
/// seitlich an einer schmalen befestigten Straße (<see cref="DirtSide"/>), Runden, die an ihrem Anfangsknoten wieder enden
/// (<see cref="SplitLoops"/>), und zwei solcher Stellen dicht hintereinander (<see cref="GravelTransition"/>).
/// </summary>
public static partial class Junctions
{
    // Gabelung dreier Schotterwege: „blke road dirt t junction“ (Grundspiel, prefab.sii; einzige Variante clean, Looks
    // 1_balt…3_balt). Arme 7,5 m, gemessen ±2,4/±2,65 m breit wie der Feldweg blke27; Look 2_balt teilt sich das
    // Rand-Material mit blke27 2_blke (siehe mapping.jsonc). Knoten 0/1 durchgehend, 2 = Seitenarm.
    public static readonly Def GravelT = new(new("dlc_blke_173", "/prefab2/cross_temp/blke/blke_road_dirt_t_junction.ppd", "clean", "2_balt"), [0, 1], [2]);
    public static bool UseGravelT = Environment.GetEnvironmentVariable("OSM2ETS_NO_GRAVEL_T") != "1";
    /// <summary>Knoten, an denen nur Schotterwege zusammentreffen (drei) und <see cref="GravelT"/> sitzt.</summary>
    public static readonly HashSet<long> GravelForks = [];
    /// <summary>Knoten, an denen ein Schotterweg seitlich von einer schmalen befestigten Straße abzweigt (<see cref="DirtSide"/>).</summary>
    public static readonly HashSet<long> DirtSides = [];
    /// <summary>Armlänge von <see cref="GravelT"/> (m) und größte Abweichung (Grad) eines Schotterwegs von seinem Arm: der enge
    /// Anschlussbogen (<see cref="Driveways.Lead"/>) schafft mehr als der weite der Landstraßen (<see cref="MaxArmDeg"/>).</summary>
    public const float GravelArm = 7.5f, MaxGravelDeg = 70f;
    /// <summary>Nach dieser Strecke (m) richten sich die kleinen Prefabs an Schotterwegen (Landstraßen: 40 m).</summary>
    public const float SmallAway = 12f;
    /// <summary>Kleinster Radius (m) des Anschlussbogens eines Schotterwegs.</summary>
    public const float GravelRadius = 8f;
    /// <summary>So viel Fläche (m²) der drei Wege darf eine Gabelung zusätzlich in ein Gewässer schieben; sonst kein Prefab.</summary>
    public const float MaxWet = 30f;
    /// <summary>So stark (Grad) darf die durchgehende Straße vom Prefab abweichen, wenn es sich nach dem Schotterweg zu einer
    /// nahen Gabelung dreht (<see cref="TurnToFork"/>).</summary>
    public const float ForkTurnDeg = 10f;
    /// <summary>So weit (m) darf eine Schotter-Gabelung von ihrem OSM-Knoten rücken, um direkt an das Nachbar-Prefab zu passen.</summary>
    public const float GravelShift = 8f;
    /// <summary>Kürzester Rest Schotterweg (m) hinter dem Übergang, wenn am anderen Ende ein Prefab sitzt bzw. sonst.</summary>
    public const float TransRestPrefab = 5f, TransRest = 15f;
    /// <summary>Ab dieser Länge (m) bleibt eine schmale Zufahrt am breiten Seitenarm einer Einmündung in die 2+1-Straße schmal
    /// (<see cref="WidenSide"/>).</summary>
    public const float NarrowSideMin = 70f;

    /// <summary>Kreuzungen dreier Schotterwege mit einem schmalen befestigten Weg (<see cref="OnePaved"/>).</summary>
    public static readonly HashSet<long> OnePavedNodes = [];
    /// <summary>So viel Weg (m) bleibt an ihnen mindestens zwischen Prefab und Brücke (Landstraßen: <see cref="BridgeLead"/>).</summary>
    public const float SmallBridgeLead = 2.5f;

    static RunEntry RunAt(RoadEntry r, bool atStart) => atStart ? r.Runs[0] : r.Runs[^1];

    /// <summary>Schotterweg an einer Gabelung oder an einer schmalen Straße: enger Anschlussbogen (<see cref="Driveways.Lead"/>),
    /// damit er auf seiner Linie bleibt.</summary>
    public static bool TightGravel(Plan p, RoadEntry r) => p.Def == GravelT || IsSurfaceChange(p.Def) && r == p.Arms[1].Road || (DirtSides.Contains(p.OsmNode) || DirtCrossings.Contains(p.OsmNode)) && IsDirtTrack(RunAt(r, StartsAt(r, p.Anchor)));

    /// <summary>Seitenarm eines Prefabs, dessen Schotterweg so kurz ist, dass die Gabelung an seinem anderen Ende direkt angehängt
    /// wird (sonst −1): beide stehen dann in einer Linie, die Drehung des ersten bestimmt die des zweiten.</summary>
    static int TurnToFork(Plan p)
    {
        for (int i = 2; i < p.Arms.Length; i++)
        {
            var r = p.Arms[i].Road; bool st = StartsAt(r, p.Anchor);
            if (IsDirtTrack(RunAt(r, st)) && (st ? r.End : r.Start) is { Kind: "node", OsmNode: long f } && GravelForks.Contains(f)
                && Interchanges.ArcLengthOf(r) < 12 + FieldTransLength + GravelArm + MinTail) return i;
        }
        return -1;
    }

    /// <summary>Hängt an diesem Ende ein Schotterweg, der als Straßenarm zählt? Der Eintrag in <see cref="FieldArms"/> gilt für
    /// die ganze Straße – ihr anderes Ende kann asphaltiert sein.</summary>
    public static bool FieldArmAt(RoadEntry r, bool atStart) => FieldArms.Contains(r) && IsDirtTrack(RunAt(r, atStart));

    /// <summary>Übergang Schotter → Asphalt am Arm <paramref name="node"/> eines Kreuzungs-Prefabs mit seiner Länge; null, wenn
    /// der Arm selbst schon aus Schotter ist (und an Depots und Tankstellen).</summary>
    public static (Interchanges.PrefabDef T, float L)? GravelTransition(Def d, ushort node)
    {
        if (d == GravelT || IsSurfaceChange(d) || FieldT is not null && d == FieldT && d.Side.Contains(node) || IsDepot(d) || d == GASB || d == GASR) return null;
        bool minim = (d == XMINIM || d == XMM || d == TMINIM || d == TMM) && !WideArm(d, node);
        return minim ? (CrossTransMinim, CrossTransMinimLength) : (FieldT is not null ? CrossTrans : FieldTrans, FieldTransLength);
    }

    /// <summary>Schmale Teile neben Häusern: Übergänge (<see cref="MinimTrans"/>, Schotter → Asphalt) und Schotter-Gabelungen.</summary>
    public static bool IsNarrowPart(TruckLib.ScsMap.Prefab pf) =>
        new[] { MinimTrans, CrossTransMinim, CrossTrans, FieldTrans, GravelT.Prefab }.Any(d => (TruckLib.Token)d.Unit == pf.Model);

    /// <summary>Abstand (m) der beiden Knoten eines Übergangs-Prefabs.</summary>
    static float TransitionLength(Interchanges.PpdSource src, Interchanges.PrefabDef t)
    {
        var l = Interchanges.CalibrateNodes(src.Get(t.PpdPath), new TruckLib.Token(t.Unit), Quaternion.Identity);
        return Vector2.Distance(new(l[0].X, l[0].Z), new(l[1].X, l[1].Z));
    }

    // Wechsel Asphalt ↔ Schotter mitten auf einer Straße: die Übergänge der Kreuzungsarme als eigenes Prefab
    // (Knoten 1 = Asphalt, 0 = Schotter); breit für ger1/ger3 (10 m lang), schmal für ger4 (5 m)
    // erst beim ersten Aufruf: CrossTrans steht in einer anderen Datei der Klasse, die Reihenfolge der Felder ist dort nicht sicher
    static Def? surfaceWide, surfaceNarrow;
    static Def SurfaceWide => surfaceWide ??= new(CrossTrans, [1, 0], []);
    static Def SurfaceNarrow => surfaceNarrow ??= new(CrossTransMinim, [1, 0], []);
    public static bool IsSurfaceChange(Def d) => d.Prefab == CrossTrans || d.Prefab == CrossTransMinim;
    public static bool UseSurfaceChange = Environment.GetEnvironmentVariable("OSM2ETS_NO_SURFACE_TRANS") != "1";
    private const long SurfaceNode = -7_100_000_000_000;
    /// <summary>So weit (m) liegt der Wechsel mindestens von einer Brücke entfernt.</summary>
    public const float SurfaceBridge = 20f;
    /// <summary>So stark (Grad) darf der Schotterweg direkt hinter dem Übergang abbiegen.</summary>
    public const float MaxSurfaceDeg = 125f;
    /// <summary>So nah (m, Linie zu Linie) darf sein Bogen einer anderen Straße nicht kommen.</summary>
    public const float SurfaceClear = 8f;

    /// <summary>
    /// Wechselt eine Straße ohne Kreuzung zwischen Asphalt (ger1, ger3, ger4) und Schotter (blke27), kommt dort ein Übergang hin.
    /// Nach den Kreuzungen aufrufen: Sie brauchen ihre Arme in voller Länge. Die Straße wird am Wechsel geteilt; passt der
    /// Übergang nicht (zu kurz, Brücke, Knick), bleibt sie, wie sie war. Gibt die Zahl und die Stellen ohne Übergang zurück.
    /// </summary>
    public static (int Set, List<string> Skipped) SurfaceChanges(List<RoadEntry> roads, List<Plan> plans, Func<RunEntry, string> typeOf, Interchanges.PpdSource src)
    {
        int set = 0; var skipped = new List<string>();
        if (!UseGravelT || !UseSurfaceChange) return (0, skipped);
        for (int k = 0; k < roads.Count; k++)
        {
            var r = roads[k];
            if (r.Closed) continue;
            for (int i = 1; i < r.Runs.Count; i++)
            {
                RunEntry a = r.Runs[i - 1], b = r.Runs[i];
                string ta = typeOf(a), tb = typeOf(b);
                if ((ta == "blke27") == (tb == "blke27")) continue;
                string paved = ta == "blke27" ? tb : ta;
                if (paved is not ("ger1" or "ger3" or "ger4")) continue;
                int cut = b.From;
                if (cut <= 0 || cut >= r.Points.Count - 1) continue;
                var at = r.Points[cut];
                string where = $"({at[0]:0}, {at[2]:0})";
                if (a.Oneway || b.Oneway || a.Bridge || b.Bridge || a.Tunnel || b.Tunnel) { skipped.Add($"{where} Brücke, Tunnel oder Einbahn"); continue; }
                double d = 0;
                for (int j = 0; j < cut; j++) d += Math.Sqrt(Math.Pow(r.Points[j + 1][0] - r.Points[j][0], 2) + Math.Pow(r.Points[j + 1][2] - r.Points[j][2], 2));
                var (oldPts, oldRuns, oldStart, oldEnd, oldLen) = (r.Points.Select(q => (double[])q.Clone()).ToList(), r.Runs.Select(x => x.Span(x.From, x.To)).ToList(), r.Start, r.End, r.LengthM);
                bool wasFixed = Fixed.Contains(r); var wasPlaced = PlacedEnds.TryGetValue(r, out var pe) ? pe : default;
                long node = SurfaceNode - set;
                if (SplitAtArc(r, d, node) is not { } far) { skipped.Add($"{where} nicht teilbar"); continue; }
                far.Id = r.Id + "s";
                bool near = ta != "blke27";                          // vorderer Teil ist Asphalt
                Arm an = new(r, AwayWithin(r, false, SmallAway)), af = new(far, AwayWithin(far, true, SmallAway));
                var p = new Plan { OsmNode = node, Anchor = MapWriter.ToVector(far.Points[0]), Def = paved == "ger4" ? SurfaceNarrow : SurfaceWide,
                                   Arms = near ? [an, af] : [af, an], ForceNodes = [1, 0] };
                string? reason = null; bool ok = false;
                // kleinster Abstand (m) der Linie zu anderen Straßen im Umkreis von 40 m um den Wechsel, etwa gleich hoch
                float Clear(List<double[]> pts)
                {
                    float best = float.MaxValue;
                    foreach (var e in pts)
                    {
                        var v = MapWriter.ToVector(e); var v2 = P(e);
                        if (Vector2.Distance(v2, P(at)) > 40) continue;
                        foreach (var o in roads)
                            if (o != r && o != far)
                                for (int j = 1; j < o.Points.Count; j++)
                                {
                                    Vector2 s0 = P(o.Points[j - 1]), sd = P(o.Points[j]) - s0; float l2 = sd.LengthSquared();
                                    float t = l2 > 0 ? Math.Clamp(Vector2.Dot(v2 - s0, sd) / l2, 0, 1) : 0;
                                    if (MathF.Abs((float)(o.Points[j - 1][1] + (o.Points[j][1] - o.Points[j - 1][1]) * t) - v.Y) < 3) best = MathF.Min(best, Vector2.Distance(v2, s0 + sd * t));
                                }
                    }
                    return best;
                }
                float br = MathF.Min(DistToBridge(r, false) is >= 0 and var b0 ? b0 : float.MaxValue, DistToBridge(far, true) is >= 0 and var b1 ? b1 : float.MaxValue);
                if (br < SurfaceBridge) reason = "Brücke zu nah";
                else if (an.Away.LengthSquared() < 0.5f || af.Away.LengthSquared() < 0.5f) reason = "zu kurz";
                else
                {
                    if (Fixed.Contains(r)) Fixed.Add(far);
                    ok = Prepare(p, src, out reason);
                    // Schotterbogen in eine Nachbarstraße hinein (enger Knick dicht neben ihr): dann lieber wie bisher
                    if (ok && Clear(p.Arms[1].Road.Points) is var now && now < SurfaceClear && now < Clear(oldPts) - 0.5f) { ok = false; reason = "Bogen läuft in eine andere Straße"; }
                }
                if (!ok)
                {
                    Fixed.Remove(far); PlacedEnds.Remove(far); PlacedEnds.Remove(r);
                    if (!wasFixed) Fixed.Remove(r);
                    if (wasPlaced.Plan is not null) PlacedEnds[r] = wasPlaced;
                    (r.Points, r.Runs, r.Start, r.End, r.LengthM) = (oldPts, oldRuns, oldStart, oldEnd, oldLen);
                    skipped.Add($"{where} {reason}");
                    continue;
                }
                // Kreuzung am hinteren Ende hängt jetzt am hinteren Teil
                foreach (var q in plans)
                    for (int j = 0; j < q.Arms.Length; j++)
                        if (q.Arms[j].Road == r && q.NodePos.Length > q.NodeOf[j]
                            && new[] { far.Points[0], far.Points[^1] }.Any(e => Vector3.Distance(q.NodePos[q.NodeOf[j]], MapWriter.ToVector(e)) < 1f))
                            q.Arms[j] = q.Arms[j] with { Road = far };
                if (FieldArms.Contains(r)) FieldArms.Add(far);
                roads.Add(far); plans.Add(p); set++;
                break;                                               // der Rest liegt in far und kommt noch dran
            }
        }
        return (set, skipped);
    }

    /// <summary>Waagrechte Einheitsrichtung.</summary>
    static Vector3 Level(Vector3 v) { v.Y = 0; return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : Vector3.Zero; }

    /// <summary>
    /// Schmale Zufahrt am 9 m breiten Seitenarm einer Einmündung in die 2+1-Straße: Hinter der Einmündung sitzt der Übergang
    /// breit → schmal (<see cref="MinimTrans"/>), der Rest bleibt schmal. Kurze Zufahrten (kein Platz für den Übergang) und die
    /// Einfahrten von Parkplätzen werden ganz in der Breite des Arms gebaut.
    /// </summary>
    private static void WidenSide(RoadEntry r)
    {
        if (UseMinimTrans && r.Runs.All(x => x.Service is null) && Interchanges.ArcLengthOf(r) >= NarrowSideMin) return;
        foreach (var x in r.Runs) if ((x.Width ?? 0) < T21SideWidth) x.Width = T21SideWidth;
    }

    /// <summary>
    /// Kurze befestigte Zufahrt an einem breiten Seitenarm (Rastplatz), hinter der gleich Schotter beginnt oder die Straße endet: bis dorthin in
    /// der Breite des Arms. Der gerade, 20 m lange Übergang breit → schmal drängte Kurve und Steigung sonst auf die paar Meter dahinter.
    /// </summary>
    internal static void WidenPaved(RoadEntry r, bool atStart)
    {
        var paved = (atStart ? r.Runs : Enumerable.Reverse(r.Runs)).TakeWhile(x => !IsDirtTrack(x)).ToList();
        if (paved.Count == 0 || paved.Any(x => x.Bridge || x.Tunnel)) return;
        double len = 0;
        foreach (var x in paved)
            for (int k = x.From; k < x.To; k++) len += Math.Sqrt(Math.Pow(r.Points[k + 1][0] - r.Points[k][0], 2) + Math.Pow(r.Points[k + 1][2] - r.Points[k][2], 2));
        if (len > PavedMax) return;
        foreach (var x in paved) if ((x.Width ?? 0) < T21SideWidth) x.Width = T21SideWidth;
    }
    /// <summary>So lang (m) ist eine Zufahrt in <see cref="WidenPaved"/> höchstens.</summary>
    public const double PavedMax = 70;

    /// <summary>
    /// Straße, die an ihrem Anfangsknoten wieder endet (Runde um einen Teich, Ringstraße; keine Kreisverkehre): in der Mitte
    /// des längsten geraden Stücks teilen. Ein Kreuzungs-Prefab braucht je Arm eine eigene Straße; am neuen Knoten hängen
    /// beide Hälften wieder aneinander.
    /// </summary>
    public static int SplitLoops(List<RoadEntry> roads)
    {
        int n = 0;
        foreach (var r in roads.ToList())
        {
            if (r.Runs.Any(x => x.Oneway) || MapWriter.IsRail(r) || r.Start is not { Kind: "node", OsmNode: long a } || r.End is not { Kind: "node", OsmNode: long b } || a != b) continue;
            double len = Interchanges.ArcLengthOf(r), acc = 0, best = 0, at = 0;
            for (int i = 0; i + 1 < r.Points.Count; i++)
            {
                double d = Dist(r.Points[i], r.Points[i + 1]), mid = acc + d / 2;
                acc += d;
                if (mid > len * 0.3 && mid < len * 0.7 && d > best) { best = d; at = mid; }
            }
            if (best == 0 || SplitAtArc(r, at, LoopNode - n) is not { } far) continue;
            r.Closed = far.Closed = false;
            roads.Add(far); n++;
        }
        return n;
    }
    private const long LoopNode = -7_000_000_000_000;

    /// <summary>Knoten suchen, an denen genau drei Schotterwege zusammentreffen; Runden vorher teilen.</summary>
    public static int PrepareGravelForks(List<RoadEntry> roads)
    {
        GravelForks.Clear();
        if (!UseGravelT) return 0;
        SplitLoops(roads);
        foreach (var (node, l) in EndsOf(roads))
            if (l.Count == 3 && l.All(e => !e.R.Closed && RunAt(e.R, e.AtStart) is { Oneway: false, Bridge: false, Tunnel: false } x && IsDirtTrack(x))) GravelForks.Add(node);
        return GravelForks.Count;
    }

    static Dictionary<long, List<(RoadEntry R, bool AtStart)>> EndsOf(List<RoadEntry> roads)
    {
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        return ends;
    }

    /// <summary>Durchgehende Straße der Feldweg-Einmündungen von <see cref="PrepareFieldTees"/>.</summary>
    static bool PlainRoad(RunEntry x) => !x.Oneway && !x.Bridge && !x.Tunnel && x.Highway is "unclassified" or "tertiary" or "secondary"
        or "residential" or "primary" && (x.Lanes is null or <= 2);

    /// <summary>
    /// Vier Arme, davon drei Schotterwege und ein schmaler befestigter Weg (Service-Weg, asphaltierter Feldweg), der
    /// gegenüber (≥ 150°) als Schotterweg weiterläuft, die beiden anderen auf je einer Seite (steiler als 35°): kleine Kreuzung
    /// mit drei Übergängen – <see cref="XMM"/> an schmalen Wegen (ger4), sonst <see cref="XMINIM"/>: Dessen breiter Arm
    /// schließt ohne Breitensprung an den asphaltierten Feldweg (ger3) an.
    /// </summary>
    static bool OnePaved(List<(RoadEntry R, bool AtStart)> l)
    {
        if (!UseGravelT || !UseMinim || l.Select(e => e.R).Distinct().Count() != 4
            || l.Any(e => e.R.Closed || RunAt(e.R, e.AtStart) is { Oneway: true } or { Bridge: true } or { Tunnel: true })) return false;
        var dirt = l.Where(e => IsDirtTrack(RunAt(e.R, e.AtStart))).ToList();
        var paved = l.Where(e => Paved(RunAt(e.R, e.AtStart)) && RunAt(e.R, e.AtStart).Highway is "track" or "service").Except(dirt).ToList();
        if (dirt.Count != 3 || paved.Count != 1) return false;
        Vector2 D((RoadEntry R, bool AtStart) e) => AwayWithin(e.R, e.AtStart, SmallAway);
        var u = D(paved[0]); var opp = dirt.MinBy(e => Vector2.Dot(D(e), u));
        if (Vector2.Dot(D(opp), u) > -0.866f) return false;
        float lim = MathF.Cos(35 * MathF.PI / 180);
        var s = dirt.Where(e => e.R != opp.R).Select(D).Select(d => MathF.Abs(Vector2.Dot(d, u)) > lim ? 0 : u.X * d.Y - u.Y * d.X).ToList();
        if (s[0] * s[1] >= 0) return false;
        if (dirt.Any(e => Interchanges.ArcLengthOf(e.R) < 25 + FieldTransLength) || Interchanges.ArcLengthOf(paved[0].R) < 20) return false;
        foreach (var e in dirt) { var run = RunAt(e.R, e.AtStart); run.FieldArm = true; FieldRuns.Add(run); FieldArms.Add(e.R); }
        return true;
    }

    /// <summary>
    /// Schotterweg <paramref name="dirt"/> seitlich an einer durchgehenden schmalen befestigten Straße (Service-Weg, asphaltierter
    /// Feldweg): Einmündung mit dem Schotterweg als Seitenarm – <see cref="TMM"/> mit Übergang an schmalen Straßen (ger4), sonst
    /// <see cref="FieldT"/>. Landstraßen behandelt <see cref="PrepareFieldTees"/>. Flach abzweigende Wege (ab 20°) biegen direkt
    /// hinter dem Prefab auf ihre Linie ein.
    /// </summary>
    static bool DirtSide((RoadEntry R, bool AtStart) dirt, List<(RoadEntry R, bool AtStart)> m)
    {
        if (!UseGravelT || FieldT is null || m.All(e => PlainRoad(RunAt(e.R, e.AtStart)))) return false;
        Vector2 a = AwayWithin(m[0].R, m[0].AtStart, 12), b = AwayWithin(m[1].R, m[1].AtStart, 12);
        if (Vector2.Dot(a, b) > -MathF.Cos(40 * MathF.PI / 180)) return false;
        double len = Interchanges.ArcLengthOf(dirt.R);
        bool toFork = (dirt.AtStart ? dirt.R.End : dirt.R.Start) is { Kind: "node", OsmNode: long f } && GravelForks.Contains(f);
        if (len < (toFork ? 9 + CrossTransMinimLength + GravelArm - GravelShift / 2 : 25 + FieldTransLength) || m.Any(e => Interchanges.ArcLengthOf(e.R) < 16)) return false;
        return MathF.Abs(Vector2.Dot(AwayWithin(dirt.R, dirt.AtStart, 12), Vector2.Normalize(a - b))) <= MathF.Cos((90 - MaxGravelDeg) * MathF.PI / 180);
    }
}
