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
    /// <summary>Kreuzung zweier Schotterwege: „ger r1 dirt cross junction“ (Grundspiel), Arme 7,5 m wie <see cref="GravelT"/>. Die SCS-Karte
    /// setzt sie in Deutschland; die passende zu <see cref="GravelT"/> (dlc_blke_174) gehört zu einem DLC.</summary>
    public static readonly Def GravelX = new(new("ch_2y01k", "/prefab2/cross_temp/ger/ger_r1_dirt_cross_junction.ppd", "default", "ger_1"), [1, 3], [0, 2]);
    public static bool IsGravel(Def d) => d == GravelT || d == GravelX;
    public static bool UseGravelT = Environment.GetEnvironmentVariable("OSM2ETS_NO_GRAVEL_T") != "1";
    /// <summary>Knoten, an denen nur Schotterwege zusammentreffen und <see cref="GravelT"/> (drei) oder <see cref="GravelX"/> (vier) sitzt.</summary>
    public static readonly HashSet<long> GravelForks = [];
    /// <summary>Knoten, an denen ein Schotterweg seitlich von einer schmalen befestigten Straße abzweigt (<see cref="DirtSide"/>).</summary>
    public static readonly HashSet<long> DirtSides = [];
    /// <summary>Armlänge von <see cref="GravelT"/> (m) und größte Abweichung (Grad) eines Schotterwegs von seinem Arm: der enge
    /// Anschlussbogen (<see cref="Driveways.Lead"/>) schafft mehr als der weite der Landstraßen (<see cref="MaxArmDeg"/>).</summary>
    public const float GravelArm = 7.5f, MaxGravelDeg = 70f;
    /// <summary>Einmündungen dreier schmaler Straßen, die sich nach den ersten Metern (<see cref="SmallArm"/>) ihrer Arme richten.</summary>
    public static readonly HashSet<long> SmallNodes = [];
    public const float SmallArm = 10f;
    /// <summary>Aus: OSM2ETS_NO_SMALL_AWAY=1.</summary>
    public static bool UseSmallAway = Environment.GetEnvironmentVariable("OSM2ETS_NO_SMALL_AWAY") != "1";
    /// <summary>Nach dieser Strecke (m) richten sich die kleinen Prefabs an Schotterwegen (Landstraßen: 40 m).</summary>
    public const float SmallAway = 12f;
    /// <summary>Kleinster Radius (m) des Anschlussbogens eines Schotterwegs.</summary>
    public const float GravelRadius = 8f;
    /// <summary>So viel Fläche (m²) der drei Wege darf eine Gabelung zusätzlich in ein Gewässer schieben; sonst kein Prefab.</summary>
    public const float MaxWet = 55f;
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

    /// <summary>Schotterweg an einer Gabelung oder an einer schmalen Straße, schmale Straße an <see cref="SmallNodes"/>: enger Anschlussbogen (<see cref="Driveways.Lead"/>),
    /// damit er auf seiner Linie bleibt.</summary>
    public static bool TightGravel(Plan p, RoadEntry r) => IsGravel(p.Def) || SmallNodes.Contains(p.OsmNode) || IsSurfaceChange(p.Def) && r == p.Arms[1].Road || (DirtSides.Contains(p.OsmNode) || DirtCrossings.Contains(p.OsmNode) || NearTees.Contains(p.OsmNode)) && IsDirtTrack(RunAt(r, StartsAt(r, p.Anchor)));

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
        if (IsGravel(d) || IsSurfaceChange(d) || OwnJunctions.Is(d) || FieldT is not null && d == FieldT && d.Side.Contains(node) || IsDepot(d) || d == GASB || d == GASR) return null;
        bool minim = (d == XMINIM || d == XMM || d == TMINIM || d == TMM) && !WideArm(d, node);
        return minim ? (CrossTransMinim, CrossTransMinimLength) : (FieldT is not null ? CrossTrans : FieldTrans, FieldTransLength);
    }

    /// <summary>Schmale Teile neben Häusern: Übergänge (<see cref="MinimTrans"/>, Schotter → Asphalt) und Schotter-Gabelungen.</summary>
    public static bool IsNarrowPart(TruckLib.ScsMap.Prefab pf) =>
        new[] { MinimTrans, SmallRounds.TransSlim, CrossTransMinim, CrossTrans, FieldTrans, GravelT.Prefab, GravelX.Prefab }.Any(d => (TruckLib.Token)d.Unit == pf.Model)
        || OwnJunctions.Sites.Values.Any(o => o.P.Placed == pf && o.Kinds.All(k => k.Half < 3));

    /// <summary>Abstand (m) der beiden Knoten eines Übergangs-Prefabs.</summary>
    static float TransitionLength(Interchanges.PpdSource src, Interchanges.PrefabDef t)
    {
        var l = Interchanges.CalibrateNodes(src.Get(t.PpdPath), new TruckLib.Token(t.Unit), Quaternion.Identity);
        return Vector2.Distance(new(l[0].X, l[0].Z), new(l[1].X, l[1].Z));
    }

    // Wechsel Asphalt ↔ Schotter mitten auf einer Straße: die Übergänge der Kreuzungsarme als eigenes Prefab
    // (Knoten 1 = Asphalt, 0 = Schotter); breit für ger1/ger3 (10 m lang), schmal für ger4 (5 m)
    // erst beim ersten Aufruf: CrossTrans steht in einer anderen Datei der Klasse, die Reihenfolge der Felder ist dort nicht sicher
    static Def? surfaceWide, surfaceNarrow, widthChange;
    static Def SurfaceWide => surfaceWide ??= new(CrossTrans, [1, 0], []);
    static Def SurfaceNarrow => surfaceNarrow ??= new(CrossTransMinim, [1, 0], []);
    // Wechsel breite ↔ schmale Straße (ger1/ger3 ↔ ger4): der 20 m lange Übergang, Knoten 1 = breit, 0 = schmal
    static Def WidthChange => widthChange ??= new(MinimTrans, [1, 0], []);
    public static bool IsSurfaceChange(Def d) => d.Prefab == CrossTrans || d.Prefab == CrossTransMinim || d.Prefab == MinimTrans;
    public static bool UseSurfaceChange = Environment.GetEnvironmentVariable("OSM2ETS_NO_SURFACE_TRANS") != "1";
    private const long SurfaceNode = -7_100_000_000_000;
    /// <summary>So weit (m) liegt der Wechsel mindestens von einer Brücke entfernt.</summary>
    public const float SurfaceBridge = 20f;
    /// <summary>So stark (Grad) darf der Schotterweg direkt hinter dem Übergang abbiegen.</summary>
    public const float MaxSurfaceDeg = 125f;
    /// <summary>So nah (m, Linie zu Linie) darf sein Bogen einer anderen Straße nicht kommen.</summary>
    public const float SurfaceClear = 8f;

    /// <summary>
    /// Wechselt eine Straße ohne Kreuzung zwischen Asphalt (ger1, ger3, ger4) und Schotter (blke27) oder zwischen breit (ger1, ger3) und
    /// schmal (ger4), kommt dort ein Übergang hin.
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
                bool width = (ta, tb) is ("ger1" or "ger3", "ger4") or ("ger4", "ger1" or "ger3");
                if (!width && (ta == "blke27") == (tb == "blke27")) continue;
                string paved = width ? "ger1" : ta == "blke27" ? tb : ta;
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
                bool near = ta is not ("blke27" or "ger4") || !width && ta != "blke27";     // vorderer Teil ist Asphalt bzw. breit
                Arm an = new(r, AwayWithin(r, false, SmallAway)), af = new(far, AwayWithin(far, true, SmallAway));
                var p = new Plan { OsmNode = node, Anchor = MapWriter.ToVector(far.Points[0]), Def = width ? WidthChange : paved == "ger4" ? SurfaceNarrow : SurfaceWide, NoLines = a.Markings == false || b.Markings == false,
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
        GravelForks.Clear(); SmallNodes.Clear(); SlantForks.Clear();
        if (!UseGravelT) return 0;
        SplitLoops(roads);
        ForksMoved = 0;
        var seen = new HashSet<long>();
        while (UseForkMove && EndsOf(roads).Any(e => seen.Add(e.Key) && Steepen(roads, e.Value))) ForksMoved++;
        if (UseForkMove) ForksMoved += MoveAll(roads, (node, l) => MoveFlatFork(roads, node, l));
        foreach (var (node, l) in EndsOf(roads))
            if (OwnJunctions.Kept.Contains(node) || l.Count == 3 && l.Count(e => IsDirtTrack(RunAt(e.R, e.AtStart))) == 2 && OwnJunctions.Keeps(roads, l)) continue;
            else if (l.Count == 3 && l.All(e => !e.R.Closed && RunAt(e.R, e.AtStart) is { Oneway: false, Bridge: false, Tunnel: false } x && (IsDirtTrack(x) || GravelEnd(l, e.R)))
                || l.Count == 4 && Usable(l) && l.All(e => IsDirtTrack(RunAt(e.R, e.AtStart)))) GravelForks.Add(node);
        return GravelForks.Count;
    }

    /// <summary>Flacher (Grad) zweigt ein Weg nicht ab, ohne dass die Gabelung ihm entgegenrückt, höchstens so weit (m).</summary>
    public const float FlatFork = 45f, ForkMoveMax = 45f, SlantFork = 80f;
    /// <summary>Einem schräg abzweigenden befestigten Weg entgegengerückte Gabelungen: nur einmal.</summary>
    static readonly HashSet<long> SlantForks = [];
    /// <summary>So steil wird der Weg dabei höchstens, wo er auf einer anderen Höhe liegt als der Schotterweg.</summary>
    public const float ForkGrade = 0.08f;
    public static bool UseForkMove = Environment.GetEnvironmentVariable("OSM2ETS_NO_FORK_MOVE") != "1";
    /// <summary>So viele Gabelungen sind einem flach abzweigenden Weg entgegengerückt (<see cref="Steepen"/>).</summary>
    public static int ForksMoved;

    /// <summary>
    /// Zweigt ein Weg flach von einem Schotterweg ab, steht der Seitenarm der Gabelung quer dazu, und der Weg lief hinter dem
    /// Prefab in einer engen Schleife auf seine Linie zurück. Die Gabelung rückt deshalb den Schotterweg entlang, bis der quer
    /// stehende Arm und ein Bogen mit Radius <see cref="GravelRadius"/> genau auf den Weg treffen; das Stück davor entfällt.
    /// Ein befestigter Weg, der gleich hinter der Gabelung in Asphalt übergeht (<see cref="GravelEnd"/>), hat für eine Schleife keinen Platz:
    /// Dort rückt sie auch bei <see cref="FlatFork"/> bis <see cref="SlantFork"/> Grad, bis das Ende des Arms auf dem Weg liegt.
    /// </summary>
    static bool Steepen(List<RoadEntry> roads, List<(RoadEntry R, bool AtStart)> l)
    {
        if (l.Count != 3 || l.Select(e => e.R).Distinct().Count() != 3
            || l.Any(e => e.R.Closed || RunAt(e.R, e.AtStart) is { Oneway: true } or { Bridge: true } or { Tunnel: true })) return false;
        var d = l.Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToArray();
        int side = new[] { 0, 1, 2 }.MinBy(k => Vector2.Dot(d[(k + 1) % 3], d[(k + 2) % 3]));
        int near = new[] { (side + 1) % 3, (side + 2) % 3 }.MaxBy(k => Vector2.Dot(d[side], d[k])), far = 3 - side - near;
        if (Vector2.Dot(d[near], d[far]) > -0.866f || Vector2.Dot(d[side], d[near]) < MathF.Cos(SlantFork * MathF.PI / 180)) return false;
        bool slant = Vector2.Dot(d[side], d[near]) < MathF.Cos(FlatFork * MathF.PI / 180);
        var (m, t) = (l[near], l[side]);
        var run = RunAt(t.R, t.AtStart);
        bool paved = !IsDirtTrack(run);
        if (!IsDirtTrack(RunAt(m.R, m.AtStart)) || !IsDirtTrack(RunAt(l[far].R, l[far].AtStart)) || paved && !UseGravelEnds || slant && (!paved || SlantForks.Contains((m.AtStart ? m.R.Start : m.R.End)!.OsmNode!.Value))) return false;
        if (OwnJunctions.Keeps(roads, l)) return false;
        float ml = (float)Interchanges.ArcLengthOf(m.R), tl = (float)Interchanges.ArcLengthOf(t.R);
        float own = 0;                                       // Länge des ersten Abschnitts: nur in ihm ändert sich etwas
        for (int k = run.From; k < run.To; k++) own += (float)Dist(t.R.Points[k], t.R.Points[k + 1]);
        float mOwn = 0; var mr = RunAt(m.R, m.AtStart);
        for (int k = mr.From; k < mr.To; k++) mOwn += (float)Dist(m.R.Points[k], m.R.Points[k + 1]);
        var tp = t.R.Points.Select(P).ToList(); if (!t.AtStart) tp.Reverse();
        for (float x = slant ? 1 : 2; x <= MathF.Min(MathF.Min(ForkMoveMax, mOwn - 5), ml - 2 * GravelArm - MinTail); x += slant ? 0.25f : 1)
        {
            var p = PointAlong(m.R, m.AtStart, x); var u = Vector2.Normalize(PointAlong(m.R, m.AtStart, x + 5) - PointAlong(m.R, m.AtStart, MathF.Max(0, x - 5)));
            var nrm = new Vector2(-u.Y, u.X); if (Vector2.Dot(nrm, d[side]) < 0) nrm = -nrm;
            // Strahl quer zum Schotterweg trifft den abzweigenden Weg nach s m, dessen Stelle r
            float s = 0, r = -1, acc = 0;
            for (int k = 1; k < tp.Count && r < 0; k++)
            {
                float len = Vector2.Distance(tp[k - 1], tp[k]);
                if (LinesMeet(p, p + nrm * 40, tp[k - 1], tp[k], out var f, out var g)) { s = f * 40; r = acc + g * len; }
                acc += len;
            }
            if (r < 0) continue;
            var q = p + nrm * s; var v = Vector2.Normalize(PointAlong(t.R, t.AtStart, r + 6) - q);
            float turn = MathF.Acos(Math.Clamp(Vector2.Dot(nrm, v), -1, 1)), tan = GravelRadius * MathF.Tan(turn / 2);
            if (slant) { if (s < GravelArm) continue; tan = 1; }
            else if (s < GravelArm + tan + 0.5f) continue;
            if (r + tan + 1 > own || tl - r - tan < (paved ? 2 * EndGravelWide - GravelArm + EndPaved : 2 * GravelArm)) return false;
            if (roads.Any(o => o != m.R && o != t.R && Enumerable.Range(1, o.Points.Count - 1).Any(k => LinesMeet(p, q, P(o.Points[k - 1]), P(o.Points[k]), out _, out _)))) return false;
            // Schotterweg dort teilen
            long old = (m.AtStart ? m.R.Start : m.R.End)!.OsmNode!.Value, node = synthField--; float yp = HeightAt(m.R, m.AtStart, x), yq = HeightAt(t.R, t.AtStart, r + tan);
            if (!m.AtStart) Connector.Reverse(m.R);
            if (SplitAtArc(m.R, x, node) is not { } rest) { if (!m.AtStart) Connector.Reverse(m.R); return false; }
            rest.Id = m.R.Id + "g"; roads.Add(rest);
            if (FieldArms.Contains(m.R)) FieldArms.Add(rest);
            p = P(rest.Points[0]); yp = (float)rest.Points[0][1];
            // der Weg beginnt dort: quer hinaus, Bogen, weiter auf seiner Linie
            if (!t.AtStart) Connector.Reverse(t.R);
            var end = PointAlong(t.R, true, r + tan); var a = q - nrm * tan;
            var head = new List<Vector2> { p, a };
            for (int k = 1; k < 4; k++) { float w = k / 4f; head.Add((1 - w) * (1 - w) * a + 2 * w * (1 - w) * q + w * w * end); }
            head.Add(end);
            int cut = 0; double at = 0;
            while (cut < t.R.Points.Count - 2 && at + Dist(t.R.Points[cut], t.R.Points[cut + 1]) <= r + tan + 1) at += Dist(t.R.Points[cut], t.R.Points[++cut]);
            int shift = head.Count - (cut + 1);
            t.R.Points = [.. head.Select(h => new double[] { h.X, yq, h.Y }), .. t.R.Points.Skip(cut + 1)];
            foreach (var o in t.R.Runs) { if (o.From > 0) o.From += shift; o.To += shift; }
            // Höhenunterschied der beiden Wege dort auf ForkGrade verteilen
            double all = 0; for (int k = 1; k < head.Count; k++) all += Vector2.Distance(head[k - 1], head[k]);
            double blend = Math.Clamp(Math.Abs(yp - yq) / ForkGrade, all, Math.Max(all, Interchanges.ArcLengthOf(t.R) / 2)), done = 0;
            if (blend > all + 1) InsertPoint(t.R, blend);
            for (int k = 0; k < t.R.Points.Count && done < blend; k++)
            {
                var c = t.R.Points[k]; double left = 1 - done / blend;
                if (k + 1 < t.R.Points.Count) done += Dist(c, t.R.Points[k + 1]);
                t.R.Points[k] = [c[0], c[1] + (yp - yq) * left, c[2]];
            }
            t.R.Start = new EndInfo { Kind = "node", OsmNode = node };
            t.R.LengthM = Interchanges.ArcLengthOf(t.R);
            if (!t.AtStart) Connector.Reverse(t.R);
            if (slant) { SlantForks.Add(node); JoinAt(roads, old); }     // nur ein paar Meter bis zum alten Knoten: wieder ein Weg
            return true;
        }
        return false;
    }

    /// <summary>Punkt <paramref name="at"/> m hinter dem Anfang einfügen; gibt seine Stelle zurück.</summary>
    /// <summary>Punkt <paramref name="at"/> m nach dem Anfang einfügen, wenn dort nicht schon einer liegt (1,5 m).</summary>
    internal static void PointNear(RoadEntry r, double at)
    {
        double acc = 0;
        for (int i = 0; i < r.Points.Count; i++) { if (i > 0) acc += Dist(r.Points[i - 1], r.Points[i]); if (Math.Abs(acc - at) < 1.5) return; }
        if (at < acc) InsertPoint(r, at);
    }

    static int InsertPoint(RoadEntry r, double at)
    {
        double acc = 0; int i = 0;
        for (; i < r.Points.Count - 2; i++) { double d = Dist(r.Points[i], r.Points[i + 1]); if (acc + d >= at) break; acc += d; }
        double f = (at - acc) / Math.Max(Dist(r.Points[i], r.Points[i + 1]), 1e-3);
        r.Points.Insert(i + 1, [.. Enumerable.Range(0, 3).Select(k => r.Points[i][k] + (r.Points[i + 1][k] - r.Points[i][k]) * f)]);
        foreach (var x in r.Runs) { if (x.From > i) x.From++; if (x.To > i) x.To++; }
        return i + 1;
    }

    static bool LinesMeet(Vector2 a, Vector2 b, Vector2 c, Vector2 e, out float f, out float g)
    {
        var r = b - a; var s = e - c; float den = r.X * s.Y - r.Y * s.X; f = g = 0;
        if (MathF.Abs(den) < 1e-6f) return false;
        var w = c - a; f = (w.X * s.Y - w.Y * s.X) / den; g = (w.X * r.Y - w.Y * r.X) / den;
        return f is >= 0 and <= 1 && g is >= 0 and <= 1;
    }

    /// <summary>So lang (m) wird das Ende einer befestigten Straße an einer Schotter-Gabelung zu Schotter: Arm der Gabelung, Rest vor
    /// dem Übergang und dessen halbe Länge (ger4: 5 m, sonst 10 m); dahinter bleiben mindestens EndPaved m befestigt.</summary>
    public const float EndGravelNarrow = GravelArm + MinTail + 3.5f, EndGravelWide = GravelArm + MinTail + 6f, EndPaved = 10f;
    public static bool UseGravelEnds = Environment.GetEnvironmentVariable("OSM2ETS_NO_GRAVEL_ENDS") != "1";

    /// <summary>
    /// Trifft eine befestigte Straße auf zwei Schotterwege, stieß der Asphalt stumpf auf den Schotter. Ihr Ende wird deshalb auf
    /// den letzten Metern zu Schotter: Am Knoten sitzt die Gabelung (<see cref="GravelT"/>), davor der Übergang
    /// (<see cref="SurfaceChanges"/>). false, wenn das nicht passt (andere Arme, zu kurz, Brücke).
    /// </summary>
    static bool GravelEnd(List<(RoadEntry R, bool AtStart)> l, RoadEntry paved)
    {
        if (!UseGravelEnds || l.Select(e => e.R).Distinct().Count() != 3) return false;
        var (r, st) = l.First(e => e.R == paved); var run = RunAt(r, st);
        var dirt = l.Where(e => e.R != paved).Select(e => RunAt(e.R, e.AtStart)).ToList();
        if (!dirt.All(IsDirtTrack) || run.Highway is not ("track" or "service" or "unclassified" or "residential") || run.Service == "parking_entry" || run.Lanes > 2) return false;
        float len = run.Highway == "service" ? EndGravelNarrow : EndGravelWide;
        float all = (float)Interchanges.ArcLengthOf(r);
        if (all < 2 * len - GravelArm + EndPaved || DistToBridge(r, st) is >= 0 and var b && b < len + SurfaceBridge) return false;
        // Punkt am Wechsel einfügen, das Ende davor bekommt die Angaben des Schotterwegs (OSM-Weg und Rolle bleiben)
        double own = 0; for (int k = run.From; k < run.To; k++) own += Dist(r.Points[k], r.Points[k + 1]);
        if (own <= len) return false;
        int cut = InsertPoint(r, st ? len : all - len);
        var end = dirt[0].Span(st ? 0 : cut, st ? cut : run.To);
        (end.OsmWays, end.Role, end.Ref, end.FieldArm, end.Tag) = (run.OsmWays, run.Role, null, false, null);
        if (st) { run.From = cut; r.Runs.Insert(0, end); } else { run.To = cut; r.Runs.Add(end); }
        return true;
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
