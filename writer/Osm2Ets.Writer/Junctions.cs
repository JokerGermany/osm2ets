// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Ebenerdige Kreuzungen (T und X) normaler Zweirichtungsstraßen mit SCS-Prefabs.
/// Prefabs und Knotengeometrie aus den .ppd-Dateien von ETS2 1.61 (cross_temp/ger):
///   T  r1: ger_r1_x_r1_t_narrow_tmpl            Knoten 0 = Seitenarm, 1/2 = durchgehend
///   X  r1: ger_r1_x_r1_narrow_tmpl              Knoten 0..3 im Abstand von 90°
///   T  r2: ger_r2_no_offset_x_r1_narrow_t_tmpl  Knoten 0 = Seitenarm (r1), 1/2 = r2
///   X  r2: ger_r2_no_offset_x_r1_narrow_tmpl    Knoten 1/3 = r2, 0/2 = r1
/// Variantennamen aus den .pmd-Dateien (r1: "clean", r2: "default"), Look "ger_1".
/// </summary>
public static partial class Junctions
{
    public sealed record Def(Interchanges.PrefabDef Prefab, ushort[] Through, ushort[] Side);

    public static readonly Def TR1 = new(new("mod_ger_67", "/prefab2/cross_temp/ger/ger_r1_x_r1_t_narrow_tmpl.ppd", "clean", "ger_1"), [1, 2], [0]);
    // T-Einmündung einer kleinen Zufahrt (Service-Weg, Depot): schmale Ecken, Arm 8 m statt 18 m
    public static readonly Def TENTER = new(new("mod_ger_47", "/prefab2/cross_temp/ger/ger_r1_narrow_x_r1_t_enter_tmpl.ppd", "clean", "ger_1"), [1, 2], [0]);
    public static bool UseEnterT = Environment.GetEnvironmentVariable("OSM2ETS_ENTER_T") != "0";
    // Zufahrten als "ger road 1 minim" (ger4): Landstraße × minim (T, Kreuzung versetzt) und minim × minim
    public static readonly Def TMINIM = new(new("mod_ger_45", "/prefab2/cross_temp/ger/ger_r1_narrow_x_r1_minim_t_tmpl.ppd", "clean", "ger_1"), [1, 2], [0]);
    public static readonly Def XMINIM = new(new("mod_ger_46", "/prefab2/cross_temp/ger/ger_r1_narrow_x_r1_minim_tmpl.ppd", "clean", "ger_1"), [1, 3], [0, 2]);
    public static readonly Def TMM = new(new("mod_ger_42", "/prefab2/cross_temp/ger/ger_r1_minim_x_r1_t_minim_tmpl.ppd", "clean", "ger_1"), [1, 2], [0]);
    public static readonly Def XMM = new(new("ger_14006", "/prefab2/cross_temp/ger/ger_r1_minim_x_r1_minim_tmpl.ppd", "default", "ger_1"), [1, 3], [0, 2]);
    public static bool UseMinim = Environment.GetEnvironmentVariable("OSM2ETS_MINIM_X") != "0";
    public static readonly Def XR1 = new(new("mod_ger_63", "/prefab2/cross_temp/ger/ger_r1_x_r1_narrow_tmpl.ppd", "clean", "ger_1"), [1, 3], [0, 2]);
    public static readonly Def TR2 = new(new("2i03c", "/prefab2/cross_temp/ger/ger_r2_no_offset_x_r1_narrow_t_tmpl.ppd", "default", "ger_1"), [1, 2], [0]);
    public static readonly Def XR2 = new(new("ger_2i03f", "/prefab2/cross_temp/ger/ger_r2_no_offset_x_r1_narrow_tmpl.ppd", "default", "ger_1"), [1, 3], [0, 2]);

    // Gabelungen einspuriger Einbahnstraßen (Rampen, „ger road 1 one way“): Teilung Knoten 0 = Stamm,
    // 1/2 = Äste; Zusammenführung Knoten 0/1 = Äste, 2 = Stamm (±30°). Bis v246 standen hier
    // ger_1lane_road_joint_short(_mirrored)_tmpl_v02 (ch_4202n/o): Deren Stamm und ein Ast haben zwei
    // Spuren – im Spiel „Unable to determine output road lane 2 … Failed to register Prefab item“, kein
    // KI-Verkehr über die Gabelung. OSM2ETS_FORK_2LANE=1: die alten Prefabs.
    public static bool UseOneLaneForks = Environment.GetEnvironmentVariable("OSM2ETS_FORK_2LANE") != "1";
    public static readonly Def FSPLIT = UseOneLaneForks
        ? new(new("ch_4201v", "/prefab2/fork_temp/ger/ger_road_1_one_way_joint_short.ppd", "default", "ger_1"), [1, 2], [0])
        : new(new("ch_4202n", "/prefab2/fork_temp/ger/ger_1lane_road_joint_short_tmpl_v02.ppd", "default", "ger_1"), [1, 2], [0]);
    public static readonly Def FJOIN = UseOneLaneForks
        ? new(new("ch_4201u", "/prefab2/fork_temp/ger/ger_road_1_one_way_joint_short_mirrored.ppd", "default", "ger_1"), [0, 1], [2])
        : new(new("ch_4202o", "/prefab2/fork_temp/ger/ger_1lane_road_joint_short_mirrored_tmpl_v02.ppd", "default", "ger_1"), [1, 2], [0]);

    // Zweirichtungsstraße teilt sich in zwei Einbahnstraßen (z. B. Rampe, die zur
    // getrennten Fahrbahn wird): Knoten 0 = beide Richtungen, 1 = Einbahn hinein, 2 = Einbahn heraus (±15°).
    /// <summary>Knoten ohne Prefab wegen 2+1-Arm (Lage).</summary>
    public static readonly Dictionary<long, Vector3> Skip21 = [];
    /// <summary>Weggelassene freie Rechtsabbieger (vom Aufrufer aus der Straßenliste zu entfernen).</summary>
    public static readonly HashSet<RoadEntry> BypassDrops = [];
    /// <summary>So weit (m) dürfen beide Enden eines freien Rechtsabbiegers von der Kreuzung entfernt sein.</summary>
    public const float BypassReach = 90f;
    public static readonly Def SPLIT2 = new(new("ch_42029", "/prefab2/fork_temp/ger/ger_r1_split_short.ppd", "default", "ger_1"), [1, 2], [0]);

    // Kreuzung mit Abbiegespur an allen vier Armen (ch_42010 „ger r1 turn x r1 turn tmpl“,
    // prefab.mod_switzerland_reskin.sii; Varianten laut .pmd: default, no_lines; Looks ger_1…ger_5):
    // jeder Arm 2+1 mit zwei Spuren zur Kreuzung hin (ger24 vom Prefab weg), Knoten 0/2 und 1/3 gegenüber.
    public static readonly Def XTURN4 = new(new("ch_42010", "/prefab2/cross_temp/ger/ger_r1_turn_x_r1_turn_tmpl.ppd", "default", "ger_1"), [0, 2], [1, 3]);
    /// <summary>Abbiegespuren nur in der durchgehenden Straße, die Seitenstraßen einspurig je Richtung (ger r1 turn x r1).</summary>
    // Looks dieses Modells heißen ger_01 … ger_05 statt ger_1 …
    public static readonly Def XTURN2 = new(new("14bv0", "/prefab2/cross_temp/ger/ger_r1_turn_x_r1_tmpl.ppd", "default", "ger_01"), [0, 2], [1, 3]);
    public static bool UseTurnCross = Environment.GetEnvironmentVariable("OSM2ETS_NO_TURNCROSS") != "1";
    // Einmündung mit Linksabbiegespur (ch_14001 „ger r1 turn x r1 t tmpl“, Looks ger_1…ger_5, Varianten
    // default/no_lines): Knoten 0 = Arm mit Abbiegespur (2 hinein, 1 hinaus), Knoten 2 = gegenüberliegender
    // Arm 1+1, Knoten 1 = Nebenstraße 1+1 links der Fahrtrichtung auf Arm 0. Lkw dürfen links abbiegen.
    public static readonly Def TTURN = new(new("ch_14001", "/prefab2/cross_temp/ger/ger_r1_turn_x_r1_t_tmpl.ppd", "default", "ger_1"), [0, 2], [1]);
    public static bool UseTurnT = Environment.GetEnvironmentVariable("OSM2ETS_NO_TURNT") != "1";
    // Gegenüberliegender Arm der Einmündung mit Abbiegespur (TTURN, Knoten 2): Fahrstreifen 4,5 m neben der
    // Mittellinie – gebaut für „ger road 1 plus 1 tmpl“ (ger26, 1+1 mit Sperrfläche in der Mitte). Übergang
    // zur normalen Landstraße: mod_ger_99 „ger fork road 1 x 1 plus 1 tmpl“ (60 m, Varianten clean/no_lines):
    // Knoten 0 = Sperrflächen-Seite (Spuren ±4,5 m), Knoten 1 = Landstraße (±2,25 m).
    // Tankstellen (Kategorie mod_germany/gas_parking, Varianten ger/ger_asp, Looks ger_1…5):
    // gas_small_road_01_ger – Landstraße 1+1 läuft gerade durch (Knoten 0/1 bei x ±69,05, z −13,75,
    // Spuren ±2,25 m), die Anlage liegt links der Fahrt von Knoten 1 nach Knoten 0 (bis 31,5 m hinter
    // der Straßenmitte), 2 Tankpunkte.
    public static readonly Def GASR = new(new("mod_ger_84", "/prefab2/gas_parking/gas_small_road_01_ger.ppd", "ger", "ger_1"), [0, 1], []);
    // Ersatz mit nur einer Zufahrt (Kategorie dlc_balt, Looks default…, Variante default): Knoten 0 =
    // Zufahrt (Hin- und Rückspur ±2,25 m), Knoten 1 ohne Spuren; Anlage 61 × 55 m, links der Einfahrt
    // bis 43 m, rechts 12 m. OSM2ETS_NO_FUEL_BALT=1 schaltet ihn ab.
    public static readonly Def GASB = new(new("dlc_balt_149", "/prefab2/gas_station/gas_universal_03_balt.ppd", "default", "default"), [0, 1], []);
    public static bool UseFuel = Environment.GetEnvironmentVariable("OSM2ETS_NO_FUEL") is null;
    public static bool UseFuelBalt = Environment.GetEnvironmentVariable("OSM2ETS_NO_FUEL_BALT") is null;
    /// <summary>Tankstellen (Umriss, Art) aus dem Zwischenformat, gesetzt vom Aufrufer.</summary>
    public static List<AreaEntry> Stations = [];
    private static readonly List<(long Node, RoadEntry A0, RoadEntry A1)> PendingGasR = [];
    private static readonly List<(long Node, RoadEntry Access)> PendingGasB = [];
    /// <summary>Knoten der Einmündungen von Tankstellen-Zufahrten: ihre Lage ist auf die Tankstelle
    /// abgestimmt, sie werden vor den übrigen Kreuzungen gesetzt (Nachbarn schließen an sie an).</summary>
    public static readonly HashSet<long> FuelTees = [];
    /// <summary>Tankstellen (OSM-Weg, Punkte negativ), die als ganze Anlage gesetzt sind; die übrigen bekommen ein Dach (<see cref="FuelRoofs"/>).</summary>
    public static readonly HashSet<long> FuelPlaced = [];
    private static long synthGas = -1_500_000;
    private const float GasHalf = 69.05f, GasTail = 25f, GasStraight = 1.5f, GasAccess = 20f, GasNeedPrefab = 45f, GasNeedChange = 26f, GasNeedFree = 20f;
    public static readonly Def HATCH11 = new(new("mod_ger_99", "/prefab2/fork_temp/ger/ger_fork_road_1_x_1_plus_1_tmpl.ppd", "clean", "ger_1"), [0, 1], []);
    private const float TTurnPlainArm = 18.1f;       // Abstand Knoten 2 ↔ Prefab-Mitte (ch_14001)
    private const float HatchTransition = 60f;       // Länge von mod_ger_99
    // Sperrflächen-Straße zwischen Einmündung und Übergang: lang genug, dass sie den Richtungsunterschied
    // zwischen dem geraden Einmündungsarm und dem (nach der Straße ausgerichteten) Übergang sanft ausgleicht
    private const float HatchGap = 20f;
    /// <summary>Straßenlänge ab der Einmündung, die Sperrfläche + Übergang brauchen.</summary>
    public static float HatchNeed => TTurnPlainArm + HatchGap + HatchTransition + MinTail;
    // Universal-Gabelungen (prefab.mod_universal_roads.sii, Looks asph_new_*/asp_rough_*, für „un 2-1“
    // gebaut; Spurraster 4,5 m wie die ger-Prefabs). Nur zum Test (OSM2ETS_UN_SLIP=1): Rechtsabbieger an
    // 2+1-Straßen anschließen statt weglassen.
    // Ausfädeln aus der zweispurigen Richtung: Knoten 0 = zuführender Arm (2 hinein), 1 = weiterführend, 2 = Abzweig.
    public static readonly Def UNDIV = new(new("un_1412a", "/prefab2/fork_temp/un/un_fork_1-2_divide_0-1_45m.ppd", "default", "asp_rough_05"), [0, 1], [2]);
    // Einfädeln in die einspurige Richtung: Knoten 2 = zuführender Arm (1 hinein), 0 = weiterführend, 1 = Einfädler.
    public static readonly Def UNMRG = new(new("un_1412d", "/prefab2/fork_temp/un/un_fork_1-2_merge_0-1_45m.ppd", "default", "asp_rough_05"), [2, 0], [1]);
    // Flache Abzweigung/Einmündung einer einspurigen Einbahnstraße an einer Landstraße 1+1 (Grundspiel,
    // base.scs; Kategorie dlc_at, Looks ger_1…5, Variante lines_de mit deutscher Markierung; 15°, ~44 m):
    // at_r1_r1_joint_mirrored: Knoten 0 = zuführend, 1 = weiterführend, 2 = Abzweig (rechts).
    public static readonly Def ATDIV = new(new("at_23006", "/prefab2/fork_temp/at/at_r1_r1_joint_mirrored.ppd", "lines_de", "ger_1"), [0, 1], [2]);
    // at_r1_r1_joint: Knoten 2 = zuführend, 0 = weiterführend, 1 = Einfädler (von rechts).
    public static readonly Def ATMRG = new(new("at_2i02j", "/prefab2/fork_temp/at/at_r1_r1_joint.ppd", "lines_de", "ger_1"), [2, 0], [1]);
    public static bool UseSlipJoints = Environment.GetEnvironmentVariable("OSM2ETS_NO_SLIPJOINT") != "1";
    public static bool UseSlipDrop = Environment.GetEnvironmentVariable("OSM2ETS_NO_SLIPDROP") != "1";
    // Universal-Einmündung, an deren einem durchgehenden Arm die zweite Spur einer 2+1-Straße beginnt
    // (un_14023 „un cross 1-1 / 2-1 t 1-1 mirrored“: Nebenstraße links; un_14022 rechts). Variante im Editor
    // gewählt, die Linien sind Zusatzteile (PrefabParts). Test: OSM2ETS_UN_T=1.
    public static readonly Def UNTL = new(new("un_14023", "/prefab2/cross_temp/un/un_cross_1-1_2-1_t_1-1_mirrored.ppd", "default", "asp_rough_05"), [0, 2], [1]);
    public static readonly Def UNTR = new(new("un_14022", "/prefab2/cross_temp/un/un_cross_1-1_2-1_t_1-1.ppd", "default", "asp_rough_05"), [0, 1], [2]);
    // Einmündung in eine durchgehende 2+1-Straße (un_14079 „un cross 1-2 t 1-1“, un_1407n gespiegelt; 37,5 m, alle drei
    // Spuren laufen durch, Raster 4,5 m wie ger24/ger25): Knoten 0 = Arm, aus dem zwei Spuren ins Prefab laufen. Nebenstraße
    // links der Fahrt von dort (Seite mit einer Spur) bzw. gespiegelt rechts (Seite mit zwei Spuren).
    // Look und Variante im Editor gewählt, Markierungsteile in PrefabParts. Aus: OSM2ETS_NO_T21=1.
    public static readonly Def T21L = new(new("un_14079", "/prefab2/cross_temp/un/un_cross_1-2_t_1-1.ppd", "default", "asp_rough_05"), [0, 2], [1]);
    public static readonly Def T21R = new(new("un_1407n", "/prefab2/cross_temp/un/un_cross_1-2_t_1-1_mirrored.ppd", "default", "asp_rough_05"), [0, 1], [2]);
    // Einmündung, vor der die Straße eine Spur für das Rechtsabbiegen bekommt (un_14025 „un cross 1-1 / 2-1 t 1-1 mirrored“, 36 m; das Gegenstück zu
    // TTURN): Knoten 2 = Arm mit zwei Spuren hinein (innen geradeaus, außen rechts ab), 0 = gegenüber (1+1), 1 = Nebenstraße rechts der Fahrt.
    public static readonly Def TRIGHT = new(new("un_14025", "/prefab2/cross_temp/un/un_cross_1-1_1-2_t_1-1_mirrored.ppd", "default", "asp_rough_05"), [2, 0], [1]);
    // Übergang 1+1 → 2+1 in 50 m, symmetrisch zur Achse (un_14032 „1-1 trans 1-2 alt“: zweite Spur beginnt in Fahrtrichtung
    // zur 2+1-Straße; un_14033 „1-1 trans 2-1 alt“: zwei Spuren kommen von dort und werden eine). Knoten 0 = Landstraße,
    // Knoten 1 = 2+1. Liegt ganz auf der Landstraße, mit dem breiten Ende am OSM-Knoten – für kurze
    // 2+1-Abschnitte (Abbiegespur vor einer Kreuzung), von denen FORK21/DROP21 (60 m, mittig) die Hälfte wegnähmen. Aus: OSM2ETS_NO_SIDE50=1.
    public static readonly Def WID50 = new(new("un_14032", "/prefab2/fork_temp/un/un_fork_1-1_trans_1-2_50m_alt.ppd", "default", "asp_rough_05"), [1, 0], []);
    public static readonly Def NAR50 = new(new("un_14033", "/prefab2/fork_temp/un/un_fork_1-1_trans_2-1_50m_alt.ppd", "default", "asp_rough_05"), [1, 0], []);
    public static bool UseSide50 = Environment.GetEnvironmentVariable("OSM2ETS_NO_SIDE50") != "1";
    /// <summary>Länge des Teils (m); so lang darf der 2+1-Abschnitt dafür höchstens sein.</summary>
    public const float Side50 = 50f, Side50Wide = 90f;
    /// <summary>Bis zu dieser Länge (m) gleicht das Reststück der Landstraße bis zur nächsten Kreuzung nur noch die Neigung
    /// des Übergangs aus; auf der anderen Seite läuft sie über <see cref="Side50Ease"/> m in die 2+1-Straße aus.</summary>
    public const float Side50Rest = 15f, Side50Ease = 16f;
    /// <summary>Knoten, an denen <see cref="WID50"/>/<see cref="NAR50"/> statt des 60-m-Übergangs sitzt.</summary>
    public static readonly HashSet<long> Side50Nodes = [];
    /// <summary>Wechsel 1+1 ↔ 2+1 mit kurzem 2+1-Abschnitt und genug Platz auf der Landstraße suchen. Vor LaneCentering
    /// aufrufen: die 2+1-Straße liegt dort schon am Knoten in ihrer versetzten Lage.</summary>
    public static int PrepareSide50(List<RoadEntry> roads)
    {
        Side50Nodes.Clear();
        if (!UseSide50 || !UseLaneChange21) return 0;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        foreach (var (node, list) in ends)
        {
            if (list.Count != 2 || list.Any(e => e.R.Closed) || list[0].R == list[1].R || Plain21.Contains(node) || PendingFork21.Any(f => f.Node == node)) continue;
            int c0 = Class21(Run(list[0])), c1 = Class21(Run(list[1]));
            if (c0 == 0 || c1 == 0 || c0 == c1) continue;
            var (w, n) = c0 == 2 ? (list[0], list[1]) : (list[1], list[0]);
            if (list.Any(e => DistToBridge(e.R, e.AtStart) is >= 0 and <= 60)) continue;
            // die 2+1-Straße muss an einer Kreuzung enden (Abbiegespur), nicht an einem weiteren Wechsel
            var wf = w.AtStart ? w.R.End : w.R.Start;
            if (Interchanges.ArcLengthOf(w.R) >= Side50Wide || w.R.Runs.Any(x => Class21(x) != 2)
                || wf is not { Kind: "node", OsmNode: long wn } || !ends.TryGetValue(wn, out var we) || we.Count < 3) continue;
            float free = (float)Interchanges.ArcLengthOf(n.R);
            var nf = n.AtStart ? n.R.End : n.R.Start;
            if (nf is { Kind: "node", OsmNode: long nn } && ends.TryGetValue(nn, out var ne) && ne.Count(e => !IsMinorWay(Run(e))) >= 3) free -= PlainJunctionReach;
            if (free < Side50 + MinShortTail) continue;
            var a = AwayWithin(n.R, n.AtStart, Side50); var b = Away(w.R, w.AtStart);
            if (a.LengthSquared() < 0.5f || b.LengthSquared() < 0.5f || Vector2.Dot(Vector2.Normalize(a), Vector2.Normalize(b)) > -0.97f) continue;
            Side50Nodes.Add(node);
        }
        return Side50Nodes.Count;
    }
    private static bool IsSide50(Def d) => d == WID50 || d == NAR50;
    /// <summary>50 m lange Prefabs im Zug der Bundesstraße: das Füllgelände daneben braucht feine Reihen wie an den
    /// Anschluss-Prefabs (<see cref="PrefabFootprint.KitLanes"/>), sonst bis 0,8 m Absatz am Rand.</summary>
    public static bool LongMain(Token model) => UseLongFine && new[] { WID50, NAR50, B2BX }.Any(d => (Token)d.Prefab.Unit == model);
    public static bool UseLongFine = Environment.GetEnvironmentVariable("OSM2ETS_NO_LONGFINE") != "1";
    /// <summary>
    /// Zwei Einmündungen dicht hintereinander, zwischen denen die mittlere Spur die Richtung wechselt (Linksabbiegespuren Rücken
    /// an Rücken): eine gerade Kette aus Einmündung mit Linksabbiegespur (<see cref="B2BT"/>), Richtungswechsel
    /// (<see cref="B2BX"/>, 50 m) und Einmündung in die 2+1-Straße (<see cref="T21L"/>). Fehlt dafür Platz, rückt die zweite
    /// Einmündung auf der Straße weiter (höchstens <see cref="B2BTol"/>). Aus: OSM2ETS_BACK2BACK=0.
    /// </summary>
    public static bool UseBack2Back = Environment.GetEnvironmentVariable("OSM2ETS_BACK2BACK") != "0";
    /// <summary>Zweite Einmündung als kurzes Teil ohne ausgerundete Ecken (<see cref="B2BS"/>) statt <see cref="T21L"/>:
    /// kaum verschoben, aber eckig (OSM2ETS_BACK2BACK=short).</summary>
    public static bool B2BShort = Environment.GetEnvironmentVariable("OSM2ETS_BACK2BACK") == "short";
    public static readonly Def B2BT = new(new("un_14024", "/prefab2/cross_temp/un/un_cross_1-1_1-2_t_1-1.ppd", "default", "asp_rough_05"), [0, 1], [2]);
    public static readonly Def B2BX = new(new("un_1402w", "/prefab2/fork_temp/un/un_fork_2-1_trans_1-2_50m.ppd", "default", "asp_rough_05"), [0, 1], []);
    public static readonly Def B2BS = new(new("un_14138", "/prefab2/cross_temp/un/un_cross_2-1_t_1-1_invis_enter.ppd", "default", "asp_rough_05"), [1, 0], [2]);
    public const float B2BTol = 15f, B2BBend = 45f;
    /// <summary>2+1-Straßen, deren mittlere Spur vor <see cref="AlignShort21"/> die Richtung wechselte.</summary>
    private static readonly HashSet<RoadEntry> Flipped21 = [];

    /// <summary>Passende Paare von Einmündungen auf die Kette umstellen; die Teile stehen in B2BNext bereit.</summary>
    private static void PlanBack2Back(List<Plan> plans, List<string> warnings)
    {
        B2BNext.Clear();
        if (!UseBack2Back) return;
        foreach (var a in plans.Where(p => p.Def == UNTR).ToList())
        {
            var road = a.Arms[1].Road;
            var b = plans.FirstOrDefault(p => p.Def == T21L && p.Arms[0].Road == road);
            if (b is null || !Flipped21.Contains(road)) continue;
            var ab = new Vector2(b.Anchor.X - a.Anchor.X, b.Anchor.Z - a.Anchor.Z);
            float len = 18f + 50f + (B2BShort ? 7.5f : 18.75f), move = len - ab.Length();
            if (MathF.Abs(move) > (B2BShort ? 4 : B2BTol)) continue;
            // neue Lage der zweiten Einmündung: auf der Straße dahinter, Entfernung len vom ersten Knoten
            var pa = new Vector2(a.Anchor.X, a.Anchor.Z); var target = pa + Vector2.Normalize(ab) * len;
            bool os = StartsAt(b.Arms[1].Road, b.Anchor);
            if (!B2BShort)
                for (float s = 0; s <= 2 * B2BTol; s += 0.25f)
                {
                    var q = PointAlong(b.Arms[1].Road, os, s);
                    if (Vector2.Distance(q, pa) >= len) { target = q; break; }
                }
            var u = Vector2.Normalize(target - pa);
            // gerade Kette entlang der Sehne zwischen den beiden Knoten
            a.Def = B2BT; a.ForceNodes = [0, 1, 2];
            a.Arms = [new Arm(a.Arms[0].Road, -u), new Arm(road, u), a.Arms[2]];
            if (B2BShort) { b.Def = B2BS; b.ForceNodes = [1, 0, 2]; }
            B2BNext[a] = b;
            warnings.Add($"Info: Knoten {a.OsmNode} und {b.OsmNode}: Linksabbiegespuren Rücken an Rücken – Kette aus drei Prefabs, Einmündung {b.OsmNode} um {move:0.0} m verschoben");
        }
    }
    public static readonly Dictionary<Plan, Plan> B2BNext = [];

    /// <summary>Kurzes Straßenstück zwischen zwei Prefabs der Bundesstraße – hinter der Kette Rücken an Rücken und zwischen einem
    /// 50-m-Übergang (<see cref="WID50"/>/<see cref="NAR50"/>) und der Kreuzung dahinter: ein glatter Bogen zwischen beiden
    /// Prefab-Knoten in deren Richtungen, statt den Winkel hinter dem Prefab auf wenigen Metern aufzuholen. Höhen und Abschnitte
    /// (Tempolimit, OSM-Weg) wie bisher längs der Straße. Nur bis <see cref="PlainSmoothMax"/> m Länge und wenn der Bogen
    /// höchstens <see cref="ShortEndShift"/> m neben der bisherigen Linie liegt. Nach dem Setzen aller Kreuzungen.</summary>
    public const float ShortEndShift = 3f;
    public static int SmoothShortEnds(List<Plan> plans)
    {
        int n = 0;
        foreach (var p in plans)
        {
            int arm = p.SnapArm == 0 && p.SnapTo.Plan?.Def == B2BX ? 1 : IsSide50(p.Def) && p.SnapArm != 0 ? 0 : -1;
            if (arm < 0) continue;
            var r = p.Arms[arm].Road; int node = p.NodeOf[arm];
            float old = (float)Interchanges.ArcLengthOf(r);
            if (r.Start?.Kind != "prefab" || r.End?.Kind != "prefab" || r.Points.Count < 3 || old > PlainSmoothMax) continue;
            var x0 = r.Runs[0];
            if (r.Runs.Any(x => x.Bridge || x.Tunnel || (x.Lanes, x.LanesForward, x.LanesBackward) != (x0.Lanes, x0.LanesForward, x0.LanesBackward))) continue;
            bool st = StartsAt(r, p.NodePos[node]);
            var o = Vector2.Normalize(-new Vector2(p.Inward[node].X, p.Inward[node].Z));
            var a = P(r.Points[0]); var b = P(r.Points[^1]); float len = Vector2.Distance(a, b);
            var ta = st ? o : Vector2.Normalize(P(r.Points[1]) - a);
            var tb = st ? Vector2.Normalize(b - P(r.Points[^2])) : -o;
            int m = Math.Max(3, (int)MathF.Round(len / 5));
            RunEntry RunAt(float s)
            {
                for (int i = 0; i + 1 < r.Points.Count; i++)
                {
                    float d = (float)Dist(r.Points[i], r.Points[i + 1]);
                    if (s <= d) return r.Runs.First(x => x.From <= i && i < x.To);
                    s -= d;
                }
                return r.Runs[^1];
            }
            // Neigung des Übergangs weich auslaufen lassen (p.Grade: vom breiten zum schmalen Ende)
            float Ease(float s)
            {
                if (!IsSide50(p.Def)) return 0;
                float e = st ? s : old - s, reach = MathF.Min(Side50Ease, old / 2);
                return e < reach ? -p.Grade * e * (1 - e / reach) * (1 - e / reach) : 0;
            }
            var pts = new List<double[]>(); var runs = new List<RunEntry>(); RunEntry? src = null;
            for (int k = 0; k <= m; k++)
            {
                if (k is 0 || k == m) pts.Add(r.Points[k == 0 ? 0 : ^1]);
                else
                {
                    float t = k / (float)m, t2 = t * t, t3 = t2 * t;
                    var q = (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * len * ta + (3 * t2 - 2 * t3) * b + (t3 - t2) * len * tb;
                    pts.Add([q.X, HeightAt(r, true, old * t) + Ease(old * t), q.Y]);
                }
                if (k == m) break;
                var x = RunAt(old * (k + 0.5f) / m);
                if (ReferenceEquals(x, src)) runs[^1] = runs[^1].Span(runs[^1].From, k + 1);
                else runs.Add(x.Span(k, k + 1));
                src = x;
            }
            var line = Line(r, true);
            if (pts.Any(q => DistLine(line, P(q)) > ShortEndShift)) continue;   // Kurve in OSM: Verlauf behalten
            r.Points = pts; r.Runs = runs; r.LengthM = Interchanges.ArcLengthOf(r);
            n++;
        }
        return n;
    }

    /// <summary>Nach dem Setzen der ersten Einmündung: Richtungswechsel direkt anhängen, geneigt auf die Höhe der zweiten.</summary>
    public static Plan? Back2BackMiddle(Plan a, Interchanges.PpdSource src)
    {
        if (!B2BNext.Remove(a, out var b)) return null;
        var ppd = src.Get(B2BX.Prefab.PpdPath); var unit = new Token(B2BX.Prefab.Unit);
        var road = a.Arms[1].Road;
        var at = a.NodePos[a.NodeOf[1]]; var inA = a.Inward[a.NodeOf[1]];
        var l0 = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
        var d0 = Interchanges.WorldDirectionsOf(ppd, l0);
        // Knoten 0 schaut ins Teil hinein, also vom ersten Prefab weg
        var rot = Interchanges.YawTo(ppd, unit, d0[0], -inA);
        var pl = Interchanges.CalibrateNodes(ppd, unit, rot);
        var run = pl[1] - pl[0]; run.Y = 0;
        float grade = Math.Clamp((b.Anchor.Y - at.Y) / run.Length(), -MaxTransGrade, MaxTransGrade);
        if (MathF.Abs(grade) > 0.002f)
        {
            var axis = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(-inA), Vector3.UnitY));
            foreach (var sgn in new[] { 1f, -1f })
            {
                var q = Quaternion.Normalize(Quaternion.Concatenate(rot, Quaternion.CreateFromAxisAngle(axis, sgn * MathF.Atan(grade))));
                var t = Interchanges.CalibrateNodes(ppd, unit, q);
                if (MathF.Sign(t[1].Y - t[0].Y) == MathF.Sign(grade)) { rot = q; pl = t; break; }
            }
        }
        var shift = at - pl[0];
        var x = new Plan { OsmNode = a.OsmNode, Anchor = at, Def = B2BX, Arms = [], NodeOf = [0, 1], Rotation = rot, Grade = grade, SnapArm = 0, SnapTo = (a, 1), Bend = [0, 0] };
        x.NodePos = pl.Select(v => v + shift).ToArray(); x.Position = x.NodePos[0]; x.Inward = Interchanges.WorldDirectionsOf(ppd, pl);
        var end = x.NodePos[1];
        // Platzhalter zwischen Richtungswechsel und zweiter Einmündung: Prepare setzt diese dann direkt an
        var rest = new RoadEntry { Id = road.Id + "x", Points = [[end.X, end.Y, end.Z], [b.Anchor.X, b.Anchor.Y, b.Anchor.Z]], Runs = [road.Runs[^1].Span(0, 1)],
                                   Start = new EndInfo { Kind = "prefab" }, End = new EndInfo { Kind = "node", OsmNode = b.OsmNode } };
        var u = -b.Arms[0].Away; var ua = new Vector2(-inA.X, -inA.Z); u = Vector2.Normalize(ua);
        x.Arms = [new Arm(road, -u), new Arm(rest, u)];
        b.Arms = [new Arm(rest, -u), b.Arms[1], b.Arms[2]];
        Dropped.Add(road); Dropped.Add(rest);
        PlacedEnds[rest] = (x, 1);
        return x;
    }

    public static bool UseT21 = Environment.GetEnvironmentVariable("OSM2ETS_NO_T21") != "1";
    /// <summary>Breite (m) einer Zufahrt an diesen Einmündungen (deren Seitenarm ist 9 m breit), siehe <see cref="WidenSide"/>.</summary>
    public const double T21SideWidth = 6;
    public static bool UseUnT = Environment.GetEnvironmentVariable("OSM2ETS_UN_T") == "1";
    /// <summary>Abstand des Seitenknotens von der durchgehenden Achse: Universal-Einmündung bzw. T-Prefab (m).</summary>
    private const float UnSideArm = 22.46f, TrSideArm = 18f;
    /// <summary>Einmündungen, an denen <see cref="PrepareUnT"/> die 2+1-Straße beginnen lässt.</summary>
    public static readonly HashSet<long> UnTNodes = [];
    /// <summary>2+1-Straßen ab einer Universal-Einmündung: LaneCentering versetzt sie nicht (die Einmündung
    /// bleibt auf der Linie der Landstraße).</summary>
    public static readonly HashSet<RoadEntry> UnTRoads = [];

    /// <summary>
    /// Wechsel 1+1 → 2+1 kurz hinter einer Einmündung (Landstraßenstück unter 50 m, kein Platz für den
    /// Übergang): Die 2+1-Straße beginnt schon an der Einmündung, dort sitzt die Universal-Einmündung
    /// <see cref="UNTL"/>/<see cref="UNTR"/>. Kein Vorlagenwechsel mehr auf der Straße. Vor
    /// <see cref="PlainLaneChanges"/> aufrufen.
    /// </summary>
    public static int PrepareUnT(List<RoadEntry> roads, List<string> warnings)
    {
        UnTNodes.Clear(); UnTRoads.Clear();
        if (!UseUnT) return 0;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        int n = 0;
        foreach (var (node, list) in ends.ToList())
        {
            if (list.Count != 2 || list[0].R == list[1].R || list.Any(e => e.R.Closed)) continue;
            var rr = list.Select(e => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).ToList();
            int c0 = Class21(rr[0]), c1 = Class21(rr[1]);
            if (c0 == 0 || c1 == 0 || c0 == c1) continue;
            var (a, aStart) = c0 == 1 ? list[0] : list[1];
            var (b, bStart) = c0 == 1 ? list[1] : list[0];
            if (a.Runs.Any(x => Class21(x) != 1) || Interchanges.ArcLengthOf(a) >= LaneCentering.Ramp) continue;
            // 2+1 mit zwei Spuren vom Wechsel weg (von der Einmündung aus gesehen weiterführend)
            var xb = bStart ? b.Runs[0] : b.Runs[^1];
            int? away = bStart ? xb.LanesForward : xb.LanesBackward;
            if (away is not >= 2) continue;
            var far = aStart ? a.End : a.Start;
            if (far is not { Kind: "node", OsmNode: long t } || !ends.TryGetValue(t, out var tl) || tl.Count != 3) continue;
            if (tl.Any(e => e.R.Closed || e.R.Runs.Any(x => x.Oneway || Class21(x) != 1))) continue;
            // Landstraßenstück bekommt die Spuren der 2+1-Straße (in seiner Richtung), dann verbinden
            bool same = aStart != bStart;   // a endet am Knoten, b beginnt dort (oder umgekehrt): gleiche Richtung
            foreach (var x in a.Runs)
            {
                x.Lanes = xb.Lanes;
                (x.LanesForward, x.LanesBackward) = same ? (xb.LanesForward, xb.LanesBackward) : (xb.LanesBackward, xb.LanesForward);
                x.OsmLanes = x.Lanes;
            }
            JoinAt(roads, node);
            UnTRoads.Add(roads.Contains(a) ? a : b);
            // Tankstellen- und Depot-Zufahrt: Seitenknoten der Universal-Einmündung 22,46 m von der Achse (T-Prefab 18 m) –
            // Zufahrt so viel länger, sonst rückte die Einmündung beim Anschluss an die Tankstelle von der Straße weg
            foreach (var acc in PendingGasB.Select(g => g.Access).Concat(DepotPlans.Where(d => d.Tee).Select(d => d.Access).OfType<RoadEntry>()))
                if (acc.Start?.OsmNode == t && acc.Points.Count >= 2)
                {
                    var a0 = acc.Points[0]; var a1 = acc.Points[^1];
                    double dx = a1[0] - a0[0], dz = a1[2] - a0[2], l0 = Math.Sqrt(dx * dx + dz * dz);
                    if (l0 < 1) continue;
                    double l1 = l0 + UnSideArm - TrSideArm;
                    acc.Points = [a0, [a0[0] + dx / l0 * l1 / 2, a0[1], a0[2] + dz / l0 * l1 / 2], [a0[0] + dx / l0 * l1, a1[1], a0[2] + dz / l0 * l1]];
                    acc.LengthM = l1;
                }
            ends.Remove(node);
            UnTNodes.Add(t);
            warnings.Add($"Info: Knoten {node}: 2+1-Straße beginnt schon an der Einmündung {t} (Universal-Einmündung ohne Markierung, Test)");
            n++;
        }
        return n;
    }

    /// <summary>Einmündungen, an denen laut OSM die 2+1-Straße beginnt (<see cref="PrepareT12"/>).</summary>
    public static readonly HashSet<long> T12Nodes = [];
    /// <summary>
    /// Einmündung (drei Wege), an der eine Landstraße in eine 2+1-Straße mit zwei Spuren vom Knoten weg übergeht: dort sitzt
    /// ebenfalls die Universal-Einmündung <see cref="UNTL"/>/<see cref="UNTR"/>, in der die zusätzliche Spur beginnt.
    /// Nach <see cref="PrepareUnT"/> aufrufen.
    /// </summary>
    public static int PrepareT12(List<RoadEntry> roads)
    {
        T12Nodes.Clear();
        if (!UseT21) return 0;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        foreach (var (node, list) in ends)
        {
            if (list.Count != 3 || UnTNodes.Contains(node) || list.Any(e => e.R.Closed)) continue;
            RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
            if (list.Any(e => Run(e).Oneway)) continue;
            var wide = list.Where(e => Class21(Run(e)) == 2).ToList();
            var plain = list.Where(e => Class21(Run(e)) == 1 && RunRank(Run(e)) >= (wide.Count == 1 ? RunRank(Run(wide[0])) : 0)).ToList();
            if (wide.Count != 1 || plain.Count != 1 || TurnArm(Run(wide[0]), wide[0].AtStart)) continue;
            var a0 = Away(wide[0].R, wide[0].AtStart); var a1 = Away(plain[0].R, plain[0].AtStart);
            if (a0.LengthSquared() < 0.5f || a1.LengthSquared() < 0.5f || Vector2.Dot(a0, a1) > -0.85f) continue;
            T12Nodes.Add(node); UnTNodes.Add(node);
        }
        return T12Nodes.Count;
    }

    public static bool UseUnSlip = Environment.GetEnvironmentVariable("OSM2ETS_UN_SLIP") == "1";
    private const float UnForkLen = 40, UnForkShort = 10;
    private static bool PlainArm(RunEntry x) => !x.Oneway && (x.Lanes is null or <= 2)
        && (x.LanesForward is null or 1) && (x.LanesBackward is null or 1);

    /// <summary>Zweirichtungs-Arm mit zwei (oder mehr) Spuren zum Knoten hin und einer weg.</summary>
    private static bool TurnArm(RunEntry x, bool atStart)
    {
        int? toward = atStart ? x.LanesBackward : x.LanesForward;
        int? away = atStart ? x.LanesForward : x.LanesBackward;
        return !x.Oneway && toward >= 2 && away == 1;
    }

    // Übergang Landstraße 1+1 ↔ 2+1 (ch_42001 „ger fork road 1 x 2 plus 1 tmpl“, 60 m): Knoten 0 = 2+1
    // (zwei Spuren laufen aus dem Prefab heraus), Knoten 1 = Landstraße. Variante/Look ungeprüft (keine
    // .pmd vorhanden) – "default"/"ger_1" wie bei den übrigen Gabelungen.
    public static readonly Def FORK21 = new(new("ch_42001", "/prefab2/fork_temp/ger/ger_fork_road_1_x_2_plus_1_tmpl_v02.ppd", "default", "ger_1"), [0, 1], []);
    public static bool UseFork21 = Environment.GetEnvironmentVariable("OSM2ETS_NO_FORK21") != "1";
    /// <summary>So weit (m) vom Teilungsknoten wird die 2+1-Straße geteilt; davor liegt die Landstraße.</summary>
    public const double Fork21Near = 45;
    /// <summary>So viel 2+1-Straße (m) muss hinter dem Übergang mindestens bleiben.</summary>
    public const double Fork21Far = 40;
    // Spurende 2+1 → Landstraße (mod_ger_101 „ger fork road 1 x 1 plus 2 tmpl“, 60 m, Variante clean):
    // Knoten 0 = 2+1 (zwei Spuren laufen ins Prefab hinein), Knoten 1 = Landstraße.
    public static readonly Def DROP21 = new(new("mod_ger_101", "/prefab2/fork_temp/ger/ger_fork_road_1_x_1_plus_2_tmpl.ppd", "clean", "ger_1"), [0, 1], []);
    public static bool UseLaneChange21 = Environment.GetEnvironmentVariable("OSM2ETS_NO_LANECHANGE21") != "1";
    private static readonly List<(long Node, RoadEntry Wide, RoadEntry Narrow)> PendingFork21 = [];

    /// <summary>Zweirichtungsabschnitt: 1 = Landstraße 1+1, 2 = 2+1/3+1, 0 = anderes.</summary>
    internal static int Class21(RunEntry x)
    {
        if (x.Oneway || IsMinorWay(x)) return 0;
        int f = x.LanesForward ?? 0, b = x.LanesBackward ?? 0;
        if ((f >= 2 && b == 1) || (b >= 2 && f == 1)) return 2;
        // lanes=3 ohne Aufteilung je Richtung (auch nach LaneSplit) baut die Zuordnung als Landstraße
        if (x.LanesForward is null or 1 && x.LanesBackward is null or 1 && x.Lanes is null or <= 2 || x is { Lanes: 3, LanesForward: null, LanesBackward: null }) return 1;
        return 0;
    }

    /// <summary>Fügt an künstlichen Teilungsknoten wieder zusammen, was nach dem Entfernen von
    /// Einfädelspuren auf beiden Seiten gleich ist (sonst bliebe dort ein Stoß ohne Übergang, an dem
    /// ein kurzes Reststück abknickt).</summary>
    private static void JoinPlainSplits21(List<RoadEntry> roads)
    {
        bool again = true;
        while (again)
        {
            again = false;
            foreach (var r in roads)
            {
                // nur eigene Teilungsknoten (synth21) – auch die Pipeline vergibt negative Nummern (ab −1 000 000 000, Übergang zum Sichtstück)
                if (r.End?.OsmNode is not (<= -2_000_000 and > -3_000_000) || r.End.OsmNode is not long node || PendingFork21.Any(f => f.Node == node)) continue;
                var others = roads.Where(o => o != r && (o.Start?.OsmNode == node || o.End?.OsmNode == node)).ToList();
                if (others.Count != 1 || others[0].Start?.OsmNode != node || others[0].End?.OsmNode == node) continue;
                var f = others[0];
                if (Ring(r.Start, f.End)) continue;
                if (Class21(r.Runs[^1]) != Class21(f.Runs[0]) || Class21(r.Runs[^1]) == 0) continue;
                int off = r.Points.Count - 1;
                r.Points = r.Points.Concat(f.Points.Skip(1)).ToList();
                r.Runs = r.Runs.Concat(f.Runs.Select(x => x.Span(x.From + off, x.To + off))).ToList();
                r.End = f.End;
                r.LengthM = Interchanges.ArcLengthOf(r);
                roads.Remove(f);
                again = true;
                break;
            }
        }
    }

    /// <summary>
    /// Freie Rechtsabbieger (einspurige Einbahnstraße, die nahe einer Kreuzung/Einmündung flach von einer
    /// Zweirichtungsstraße abzweigt und flach in eine andere einmündet). Lassen sich beide Enden nicht mit
    /// den Abzweig-/Einmündungs-Prefabs (<see cref="ATDIV"/>/<see cref="ATMRG"/>, nur an 1+1) anschließen,
    /// entfällt der Abbieger – die Kreuzung übernimmt das Abbiegen – samt seiner Ausfädelspur (endet am
    /// Abzweig) und Einfädelspur (beginnt an der Einmündung). Die beiden übrigen Straßen an seinen Enden
    /// werden zu einer verbunden. Vor LaneCentering aufrufen (Spurzahlen bestimmen den Versatz).
    /// </summary>
    public static int PrepareSlips(List<RoadEntry> roads, List<string> warnings)
    {
        if (!UseSlipDrop) return 0;
        Dictionary<long, List<(RoadEntry R, bool AtStart)>> Ends()
        {
            var d = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (d.TryGetValue(id, out var l) ? l : d[id] = []).Add((r, st));
            return d;
        }
        var ends = Ends();
        RunEntry RunAt(RoadEntry r, bool st) => st ? r.Runs[0] : r.Runs[^1];
        // Kreuzungsknoten: mindestens drei Zweirichtungsstraßen
        var junctions = ends.Where(kv => kv.Value.Count(e => !RunAt(e.R, e.AtStart).Oneway && !IsMinorWay(RunAt(e.R, e.AtStart))) >= 3)
                            .Select(kv => (kv.Key, P: P(kv.Value[0].AtStart ? kv.Value[0].R.Points[0] : kv.Value[0].R.Points[^1]))).ToList();
        // Ende eines Abbiegers: genau zwei weitere Straßen, beide zweirichtungs und gegenüber, Abbieger flach
        (RoadEntry A, bool AS, RoadEntry B, bool BS)? Main(RoadEntry slip, long node, bool atStart)
        {
            if (!ends.TryGetValue(node, out var l) || l.Count != 3) return null;
            var m = l.Where(e => e.R != slip).ToList();
            if (m.Count != 2 || m.Any(e => e.R.Closed || RunAt(e.R, e.AtStart).Oneway || IsMinorWay(RunAt(e.R, e.AtStart)))) return null;
            var a0 = Away(m[0].R, m[0].AtStart); var a1 = Away(m[1].R, m[1].AtStart); var sa = AwayWithin(slip, atStart, 12);   // Abbieger biegen ab: Richtung am Knoten
            if (a0.LengthSquared() < 0.5f || a1.LengthSquared() < 0.5f || sa.LengthSquared() < 0.5f) return null;
            if (Vector2.Dot(a0, a1) > -0.8f) return null;
            if (MathF.Max(Vector2.Dot(sa, a0), Vector2.Dot(sa, a1)) < MathF.Cos(50 * MathF.PI / 180)) return null;   // flach
            return (m[0].R, m[0].AtStart, m[1].R, m[1].AtStart);
        }
        bool Joinable((RoadEntry A, bool AS, RoadEntry B, bool BS) m) =>
            UseSlipJoints && Class21(RunAt(m.A, m.AS)) == 1 && Class21(RunAt(m.B, m.BS)) == 1;
        // Einmündungen mit Abbiegespur (wie TTURN in Find): Der gegenüberliegende Arm bekommt Sperrfläche und
        // Übergang (HatchNeed); Abzweige/Einmündungen von Abbiegern in diesem Bereich lassen sich nicht anschließen.
        var hatchBlocked = new HashSet<long>();
        if (UseTurnT)
            foreach (var (node, l) in ends)
            {
                if (l.Count != 3 || l.Any(e => e.R.Closed || RunAt(e.R, e.AtStart).Oneway || IsMinorWay(RunAt(e.R, e.AtStart)))) continue;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        if (i == j) continue;
                        var x = l[i]; var y = l[j]; var sd = l[3 - i - j];
                        if (!TurnArm(RunAt(x.R, x.AtStart), x.AtStart) || !PlainArm(RunAt(y.R, y.AtStart)) || !PlainArm(RunAt(sd.R, sd.AtStart))) continue;
                        var ax = Away(x.R, x.AtStart); var ay = Away(y.R, y.AtStart); var asd = Away(sd.R, sd.AtStart);
                        if (ax.LengthSquared() < 0.5f || ay.LengthSquared() < 0.5f || Vector2.Dot(Vector2.Normalize(ax), Vector2.Normalize(ay)) > -0.8f) continue;
                        var h = -ax; var left = new Vector2(h.Y, -h.X);
                        if (Vector2.Dot(asd, left) <= 0.3f) continue;
                        float dist = 0; var (road, st) = (y.R, y.AtStart);
                        for (int guard = 0; guard < 20; guard++)
                        {
                            dist += (float)Interchanges.ArcLengthOf(road);
                            long? far = st ? road.End?.OsmNode : road.Start?.OsmNode;
                            if (far is not long f || dist >= HatchNeed) break;
                            hatchBlocked.Add(f);
                            if (!ends.TryGetValue(f, out var lf)) break;
                            var next = lf.Where(e => e.R != road && !RunAt(e.R, e.AtStart).Oneway).ToList();
                            if (next.Count != 1) break;
                            (road, st) = (next[0].R, next[0].AtStart);
                        }
                    }
            }
        int dropped = 0, lanes = 0;
        foreach (var r in roads.ToList())
        {
            if (r.Closed || !r.Runs.All(x => x.Oneway && x.Lanes is null or 1)) continue;
            if (Interchanges.ArcLengthOf(r) > 150) continue;
            if (r.Start?.OsmNode is not long a || r.End?.OsmNode is not long b) continue;
            var ma = Main(r, a, true); var mb = Main(r, b, false);
            if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 slip {r.Id} a {a} {(ma is null ? "-" : "ok")} b {b} {(mb is null ? "-" : "ok")} ends {ends.GetValueOrDefault(a)?.Count}/{ends.GetValueOrDefault(b)?.Count}");
            if (ma is null || mb is null) continue;
            var pa = P(r.Points[0]); var pb = P(r.Points[^1]);
            if (!junctions.Any(j => j.Key != a && j.Key != b && Vector2.Distance(j.P, pa) < BypassReach && Vector2.Distance(j.P, pb) < BypassReach)) continue;
            bool blocked = hatchBlocked.Contains(a) || hatchBlocked.Contains(b);
            if (Joinable(ma.Value) && Joinable(mb.Value) && !blocked) continue;      // wird mit Prefabs angeschlossen
            roads.Remove(r); dropped++;
            var sa = Away(r, true); var arrive = -Away(r, false);
            // Ausfädelspur: Straße, aus der der Abbieger kommt, verliert zum Abzweig hin eine Spur,
            // wenn die weiterführende Straße in dieser Richtung weniger Spuren hat
            foreach (var (node, m, outward) in new[] { (a, ma.Value, false), (b, mb.Value, true) })
            {
                var dir = outward ? arrive : sa;
                // Straße auf der Seite, aus der der Verkehr kommt (Abzweig) bzw. in die er weiterfährt (Einmündung)
                var cand = new[] { (m.A, m.AS), (m.B, m.BS) };
                var (rr, st) = cand.OrderBy(c => outward ? -Vector2.Dot(Away(c.Item1, c.Item2), dir) : Vector2.Dot(Away(c.Item1, c.Item2), dir)).First();
                var (or, ost) = cand.First(c => c.Item1 != rr || c.Item2 != st);
                var x0 = RunAt(rr, st); var y0 = RunAt(or, ost);
                // Abzweig: rr = zuführend (Spuren zum Knoten), or = weiterführend (Spuren weg)
                // Einmündung: rr = weiterführend (Spuren weg), or = zuführend (Spuren zum Knoten)
                int? Toward(RunEntry x, bool s0) => s0 ? x.LanesBackward : x.LanesForward;
                int? AwayL(RunEntry x, bool s0) => s0 ? x.LanesForward : x.LanesBackward;
                int extra = outward ? (AwayL(x0, st) ?? 1) - (Toward(y0, ost) ?? 1) : (Toward(x0, st) ?? 1) - (AwayL(y0, ost) ?? 1);
                if (extra <= 0) continue;
                var seq = st ? rr.Runs : Enumerable.Reverse(rr.Runs).ToList();
                foreach (var x in seq)
                {
                    bool fwd = outward ? st : !st;           // Richtung des betroffenen Verkehrs relativ zur Straße
                    int? l = fwd ? x.LanesForward : x.LanesBackward;
                    if (l is not >= 2) break;
                    if (fwd) x.LanesForward--; else x.LanesBackward--;
                    if (x.Lanes is int ln) x.Lanes = ln - 1;
                    lanes++;
                }
            }
            warnings.Add(blocked
                ? $"Info: freier Rechtsabbieger {r.Id} weggelassen (Anschluss läge in Sperrfläche/Übergang vor einer Einmündung mit Abbiegespur, die Einmündung übernimmt das Abbiegen)"
                : $"Info: freier Rechtsabbieger {r.Id} weggelassen (kein Prefab zum Anschließen, die Kreuzung übernimmt das Abbiegen)");
            ends = Ends();
            foreach (var node in new[] { a, b }) JoinAt(roads, node);
            ends = Ends();
        }
        if (lanes > 0) warnings.Add($"Info: Aus-/Einfädelspuren weggelassener Rechtsabbieger entfallen ({lanes} Abschnitte)");
        return dropped;
    }

    /// <summary>
    /// Tankstellen (amenity=fuel): Die Wege auf dem Gelände (OSM-Service-Wege, die der Generator als
    /// Zufahrt aufnimmt) werden durch ein Tankstellen-Prefab ersetzt – sonst kann man dort nicht tanken
    /// (Tankpunkte gibt es nur in Prefabs). Vorrang hat <see cref="GASR"/> an einer geraden Landstraße 1+1
    /// (138 m ohne Abzweig, je 25 m Rest) neben der Tankstelle; passt das nicht, <see cref="GASB"/> mit
    /// einer kurzen Zufahrt von einer der bisherigen Anschlussstellen. Sonst bleibt alles wie in OSM.
    /// </summary>
    public static int PrepareFuel(List<RoadEntry> roads, List<string> warnings)
    {
        PendingGasR.Clear(); PendingGasB.Clear(); FuelTees.Clear(); FuelPlaced.Clear();
        if (!UseFuel) return 0;
        int placed = 0;
        foreach (var st in Stations.Where(a => a.Kind == "fuel"))
        {
            var poly = st.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
            if (poly.Count < 3) continue;
            var c = poly.Aggregate(Vector2.Zero, (a, b) => a + b) / poly.Count;
            // Gelände: Rastanlagen-/Servicefläche um die Tankstelle, sonst ihr Umriss
            var site = Stations.Where(a => a.Kind is "services" or "rest_area")
                .Select(a => a.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList())
                .FirstOrDefault(q => q.Count >= 3 && Inside(c, q)) ?? poly;
            // nur Wege, die man fahren kann: Die übrigen gehören zu einer Tankstelle mit Zapfsäulen-Dach (fuel_lanes im Generator)
            bool OnSite(RoadEntry r) => r.Runs.Any(x => x.Role != MappingConfig.VisibleRole) && r.Runs.All(x => x.Highway == "service" || IsMinorWay(x))
                && r.Points.Count(p => Inside(new((float)p[0], (float)p[2]), site) || DistToPoly(new((float)p[0], (float)p[2]), site) < 8) * 2 >= r.Points.Count;
            var inner = roads.Where(OnSite).ToList();
            string name = $"Tankstelle {(st.OsmWay > 0 ? "w" : "n")}{Math.Abs(st.OsmWay)}";
            if (inner.Count == 0) { warnings.Add($"Info: {name}: keine Wege auf dem Gelände in der Karte, kein Tankstellen-Prefab"); continue; }
            foreach (var r in inner) roads.Remove(r);
            JoinFreed(roads, inner);
            // 1. Durchfahrt an einer geraden Landstraße
            RoadEntry? best = null; double bestS = 0, bestCost = double.MaxValue;
            foreach (var r in roads)
            {
                if (r.Closed || !r.Runs.All(PlainRun)) continue;
                double len = Interchanges.ArcLengthOf(r);
                if (len < 2 * (GasHalf + GasTail)) continue;
                var (sc, lat) = Project(r, c);
                if (MathF.Abs(lat) > 80) continue;
                for (double sx = GasHalf + GasTail; sx <= len - GasHalf - GasTail; sx += 2)
                {
                    double cost = Math.Abs(sx - sc);
                    if (cost >= bestCost || cost > 60) continue;
                    if (!Straight(r, sx - GasHalf - 5, sx + GasHalf + 5)) continue;
                    best = r; bestS = sx; bestCost = cost;
                }
            }
            if (best is not null)
            {
                var pa = PointAlong(best, true, (float)bestS); var pb = PointAlong(best, true, (float)bestS + 2);
                var d = Vector2.Normalize(pb - pa); var left = new Vector2(d.Y, -d.X);
                bool stationLeft = Vector2.Dot(c - pa, left) > 0;
                long node = synthGas--;
                var far = SplitAtArc(best, bestS, node);
                if (far is not null)
                {
                    far.Id = best.Id + "g"; roads.Add(far);
                    // Anlage links der Fahrt von Knoten 1 nach Knoten 0: Arm 0 in Fahrtrichtung, wenn sie links liegt
                    PendingGasR.Add(stationLeft ? (node, far, best) : (node, best, far));
                    warnings.Add($"Info: {name}: Prefab gas_small_road_01_ger an {best.Id} ({bestCost:0} m längs von der OSM-Lage), {inner.Count} Wege des Geländes ersetzt");
                    FuelPlaced.Add(st.OsmWay); placed++;
                    continue;
                }
            }
            // 2. Prefab mit einer Zufahrt: Einmündung irgendwo an der Straße vor dem Gelände, wo das
            //    Kreuzungs-Prefab (TR1, Arme 18 m) Platz hat – die OSM-Anschlüsse liegen oft zu nah an
            //    der nächsten Kreuzung oder an einem Spurwechsel (Aral-Autohof an der B 85: 13 m)
            var acc = UseFuelBalt ? BestAccess(roads, site, c, inner[0]) : null;
            if (acc is null)
            {
                // Gelände wie in OSM: verbundene Anschlussknoten wieder teilen, Wege zurück
                foreach (var r in inner)
                    foreach (var (e, q) in new[] { (r.Start, r.Points[0]), (r.End, r.Points[^1]) })
                        if (e?.OsmNode is long k) Resplit(roads, k, new((float)q[0], (float)q[2]));
                roads.AddRange(inner);
                warnings.Add($"Info: {name}: kein Tankstellen-Prefab (keine gerade Landstraße 1+1 mit 188 m daneben, kein Platz für eine Einmündung vor dem Gelände), Gelände wie in OSM ohne Tankfunktion");
                continue;
            }
            {
                var (host, sAt, dir, via) = acc.Value;
                long at = synthGas--;
                FuelTees.Add(at);
                var p = PointAlong(host, true, (float)sAt);
                double y = HeightAt(host, true, (float)sAt);
                var far = SplitAtArc(host, sAt, at);
                if (far is null) continue;
                far.Id = host.Id + "a"; roads.Add(far);
                long node = synthGas--;
                var run = via.Runs[0].Span(0, 2);
                run.Oneway = false;
                var access = new RoadEntry
                {
                    Id = $"gas{Math.Abs(st.OsmWay)}", Chain = via.Chain, Piece = 0, Role = via.Role,
                    Start = new EndInfo { Kind = "node", OsmNode = at }, End = new EndInfo { Kind = "node", OsmNode = node },
                    Points = [[p.X, y, p.Y], [p.X + dir.X * GasAccess / 2, y, p.Y + dir.Y * GasAccess / 2], [p.X + dir.X * GasAccess, y, p.Y + dir.Y * GasAccess]],
                    Runs = [run],
                };
                access.LengthM = GasAccess;
                roads.Add(access);
                PendingGasB.Add((node, access));
                warnings.Add($"Info: {name}: Prefab gas_universal_03_balt mit Einmündung an {host.Id} und {GasAccess:0} m Zufahrt (keine gerade Landstraße für gas_small_road_01_ger), {inner.Count} Wege des Geländes ersetzt");
                FuelPlaced.Add(st.OsmWay); placed++;
            }
        }
        return placed;

        static bool PlainRun(RunEntry x) => !x.Oneway && !x.Bridge && !x.Tunnel && !IsMinorWay(x) && x.Highway != "service"
            && (x.Lanes is null or <= 2) && (x.LanesForward is null or 1) && (x.LanesBackward is null or 1)
            && x.Highway is not ("motorway" or "motorway_link" or "trunk_link");
    }

    /// <summary>
    /// Stelle für die Einmündung der Tankstellen-Zufahrt: an einer Zweirichtungsstraße 1+1 vor dem
    /// Gelände (höchstens 25 m entfernt), mit Platz für das Kreuzungs-Prefab nach beiden Seiten – bis
    /// zu einer Kreuzung mit Prefab 45 m, bis zu einem Spurwechsel 26 m, sonst 20 m. Unter den
    /// möglichen Stellen die, bei der die Anlage (links der Einfahrt) am besten auf dem Gelände liegt.
    /// </summary>
    private static (RoadEntry Host, double S, Vector2 Dir, RoadEntry Via)? BestAccess(List<RoadEntry> roads, List<Vector2> site, Vector2 c, RoadEntry via)
    {
        var ends = new Dictionary<long, List<RoadEntry>>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e?.OsmNode is long id) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add(r);
        float Need(EndInfo? e)
        {
            if (e?.OsmNode is not long id || !ends.TryGetValue(id, out var l)) return GasNeedFree;
            int full = l.Count(r => r.Runs.All(x => !IsMinorWay(x)));
            return l.Count >= 3 && full >= 3 ? GasNeedPrefab : GasNeedFree;
        }
        (RoadEntry, double, Vector2, RoadEntry)? best = null; double bestD = double.MaxValue;
        foreach (var r in roads)
        {
            if (r.Closed || r.Runs.Any(x => x.Oneway || x.Bridge || x.Tunnel || IsMinorWay(x))) continue;
            double len = Interchanges.ArcLengthOf(r);
            // Bogenlängen der Laufgrenzen (für Spurwechsel 2+1 ↔ 1+1)
            var cum = new double[r.Points.Count];
            for (int i = 1; i < r.Points.Count; i++)
                cum[i] = cum[i - 1] + Math.Sqrt(Math.Pow(r.Points[i][0] - r.Points[i - 1][0], 2) + Math.Pow(r.Points[i][2] - r.Points[i - 1][2], 2));
            float needA = Need(r.Start), needB = Need(r.End);
            for (double sx = needA; sx <= len - needB; sx += 1)
            {
                var run = r.Runs.FirstOrDefault(x => cum[x.From] <= sx && sx <= cum[x.To]);
                if (run is null || Class21(run) != 1 || run.Highway == "service") continue;
                // Abstand zum nächsten Laufwechsel mit anderer Spuraufteilung
                bool ok = true;
                foreach (var x in r.Runs)
                {
                    if (Class21(x) == 1) continue;
                    double d = sx < cum[x.From] ? cum[x.From] - sx : sx > cum[x.To] ? sx - cum[x.To] : 0;
                    if (d < GasNeedChange) { ok = false; break; }
                }
                if (!ok) continue;
                var p = PointAlong(r, true, (float)sx);
                if (DistToPoly(p, site) > 25 && !Inside(p, site)) continue;
                var q = PointAlong(r, true, (float)Math.Min(len, sx + 2)) - PointAlong(r, true, (float)Math.Max(0, sx - 2));
                if (q.LengthSquared() < 1) continue;
                var n = Vector2.Normalize(new Vector2(-q.Y, q.X));
                var dir = Vector2.Dot(c - p, n) >= 0 ? n : -n;
                if (Inside(p + dir * GasAccess, site) == false && DistToPoly(p + dir * GasAccess, site) > 5) continue;
                // Mitte der Anlage: 29 m hinter dem Ende der Zufahrt, 15 m links davon
                var body = p + dir * (GasAccess + 29.3f) + new Vector2(dir.Y, -dir.X) * 15.4f;
                double dist = Vector2.Distance(body, c);
                if (dist < bestD) { bestD = dist; best = (r, sx, dir, via); }
            }
        }
        return best;
    }

    /// <summary>Eine Straße, durch deren Inneres der Knoten (Lage p) läuft, dort wieder teilen.</summary>
    private static void Resplit(List<RoadEntry> roads, long node, Vector2 p)
    {
        if (roads.Any(r => r.Start?.OsmNode == node || r.End?.OsmNode == node)) return;
        foreach (var r in roads.ToList())
        {
            if (r.Closed) continue;
            var (sp, _) = Project(r, p);
            if (Vector2.Distance(PointAlong(r, true, (float)sp), p) > 0.5f || sp < 0.5 || sp > Interchanges.ArcLengthOf(r) - 0.5) continue;
            var far = SplitAtArc(r, sp, node);
            if (far is not null) { far.Id = r.Id + "a"; roads.Add(far); }
            return;
        }
    }

    /// <summary>Knoten, an denen nach dem Entfernen der Geländewege nur noch zwei Straßen hängen, verbinden.</summary>
    private static void JoinFreed(List<RoadEntry> roads, List<RoadEntry> removed, long keep = long.MinValue)
    {
        var nodes = removed.SelectMany(r => new[] { r.Start?.OsmNode, r.End?.OsmNode }).OfType<long>().Distinct().ToList();
        foreach (var n in nodes) if (n != keep) JoinAt(roads, n);
    }

    /// <summary>Lage eines Punkts zur Straße: Bogenlänge des Lotfußpunkts und seitlicher Abstand (links +).</summary>
    private static (double S, float Lat) Project(RoadEntry r, Vector2 p)
    {
        double s = 0, bestS = 0; float bestD = float.MaxValue, lat = 0;
        for (int i = 0; i + 1 < r.Points.Count; i++)
        {
            var a = new Vector2((float)r.Points[i][0], (float)r.Points[i][2]); var b = new Vector2((float)r.Points[i + 1][0], (float)r.Points[i + 1][2]);
            var ab = b - a; float l = ab.Length();
            if (l < 1e-3f) continue;
            float u = Math.Clamp(Vector2.Dot(p - a, ab) / (l * l), 0, 1);
            float d = Vector2.Distance(p, a + ab * u);
            if (d < bestD) { bestD = d; bestS = s + u * l; var dir = ab / l; lat = Vector2.Dot(p - a, new Vector2(dir.Y, -dir.X)); }
            s += l;
        }
        return (bestS, lat);
    }

    /// <summary>Straße zwischen den Bogenlängen s0 und s1 höchstens GasStraight m neben ihrer Sehne.</summary>
    private static bool Straight(RoadEntry r, double s0, double s1)
    {
        var a = PointAlong(r, true, (float)s0); var b = PointAlong(r, true, (float)s1);
        var ab = b - a; float l = ab.Length();
        if (l < 1) return false;
        var n = new Vector2(-ab.Y, ab.X) / l;
        for (double s = s0; s <= s1; s += 2)
            if (MathF.Abs(Vector2.Dot(PointAlong(r, true, (float)s) - a, n)) > GasStraight) return false;
        return true;
    }

    private static bool Inside(Vector2 p, List<Vector2> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-9f) + poly[i].X)
                inside = !inside;
        return inside;
    }

    private static float DistToPoly(Vector2 p, List<Vector2> poly)
    {
        float best = float.MaxValue;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[j]; var ab = poly[i] - a; float l2 = ab.LengthSquared();
            float u = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
            best = MathF.Min(best, Vector2.Distance(p, a + ab * u));
        }
        return best;
    }

    /// <summary>Feld-/Fußwege an Kreuzungen lösen (aus: OSM2ETS_KEEP_MINOR_NODES=1 – dann wie bisher kein Prefab).</summary>
    public static bool UseMinorDetach = Environment.GetEnvironmentVariable("OSM2ETS_KEEP_MINOR_NODES") != "1";
    /// <summary>Kreuzungsarm bis zu dieser Länge (m) wird über einen Knoten mit nur Feld-/Fußwegen hinweg verbunden.</summary>
    public const float MinorJoinShort = 30f;

    /// <summary>
    /// Feld- und Fußwege (<see cref="IsMinorWay"/>) verhinderten an einer Kreuzung jedes Prefab – die übrigen
    /// Straßen blieben dann unverbunden (Zufahrt westlich des Autohofs an der B 85: Service-Weg nach Norden
    /// endete vor der Straße). Hier werden solche Wege vom Knoten gelöst und am Fahrbahnrand gekürzt, wie
    /// sonst bei Abzweigen ohne Prefab; danach setzt <see cref="Find"/> das Prefab für die übrigen Straßen.
    /// Endet ein kurzer Kreuzungsarm (unter <see cref="MinorJoinShort"/> m) an einem Knoten, an dem außer
    /// seiner Fortsetzung nur Feld-/Fußwege hängen, werden beide verbunden – sonst wäre der Arm zu kurz.
    /// Ein Weg, von dem gekürzt kaum etwas bliebe (kürzer als nötig + 10 m, z. B. ein Feldweg-Stummel bis zum
    /// nächsten Wegeknoten), entfällt ganz, statt das Prefab zu verhindern.
    /// Nur an Kreuzungen mit mindestens drei Straßen, die keine Sichtstücke sind, nicht an Autobahnen und
    /// Rampen. Nach PrepareFuel, vor LaneCentering aufrufen.
    /// </summary>
    /// <summary>Von Kreuzungen gelöste Feld-/Fußwege (Ende am Knoten), für <see cref="ReachPrefabs"/>.</summary>
    public static readonly List<(RoadEntry R, bool AtStart)> Detached = [];
    /// <summary>Zufahrten, die neben einem freien Rechtsabbieger am Fahrbahnrand enden (<see cref="YardsBesideSlips"/>).</summary>
    static readonly HashSet<RoadEntry> SlipYards = [];
    static Vector2 P2(Vector3 v) => new(v.X, v.Z);
    /// <summary>Halbe Breite der Prefab-Fahrbahn der schmalen T-/X-Prefabs bis zum Rand (m).</summary>
    private const float PrefabRoadHalf = 4.5f;
    /// <summary>So weit (m) läuft der Höhenunterschied zwischen dem Ende eines gelösten Wegs und dem Prefab aus.</summary>
    private const float LevelBlend = 20f;
    /// <summary>Bis zu dieser Schräge (Kosinus zum Straßenrand) biegt ein gelöster Weg vor dem Prefab quer ein: seine letzten <see cref="SquareCut"/> m weg, dafür
    /// <see cref="SquareRun"/> m gerade auf den Rand zu.</summary>
    private const float SquareMin = 0.8f, SquareCut = 6f, SquareRun = 2.5f;
    /// <summary>Platz (m) für Straßengelände zwischen dem Ende eines gelösten Wegs und einem anderen gelösten Weg.</summary>
    private const float MinorGap = 2f;

    /// <summary>
    /// Gelöste Feld-/Fußwege wurden an der OSM-Lage der Straßen gekürzt; das Prefab liegt danach oft
    /// anders (an ein Nachbar-Prefab gerückt), dann endete der Weg meterweit davor. Hier wird das Ende
    /// in seiner Richtung bis an den Rand der Prefab-Fahrbahn verlängert (höchstens 25 m).
    /// Nach dem Setzen der Kreuzungs-Prefabs aufrufen.
    /// </summary>
    public static int ReachPrefabs(List<Plan> plans, Func<RunEntry, float> halfWidth)
    {
        List<(Vector2 A, Vector2 B, float Ya, float Yb)> star = [], axes = []; var own = new List<OwnJunctions.Site>();
        foreach (var p in plans)
        {
            if (p.NodePos is not { Length: > 0 } np) continue;
            if (OwnJunctions.Sites.TryGetValue(p, out var o)) { own.Add(o); continue; }
            if (p.Def.Through is { Length: 2 } th && th.All(t => t < np.Length)) axes.Add((P2(np[th[0]]), P2(np[th[1]]), np[th[0]].Y, np[th[1]].Y));
            var c = np.Aggregate(Vector3.Zero, (a, b) => a + b) / np.Length;
            foreach (var n in np) star.Add((new(c.X, c.Z), new(n.X, n.Z), c.Y, n.Y));
        }
        static float Dist(Vector2 q, Vector2 a, Vector2 b) { var ab = b - a; float l2 = ab.LengthSquared(); float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1); return Vector2.Distance(q, a + ab * t); }
        int n0 = 0;
        var reached = new HashSet<RoadEntry>();
        foreach (var (r, atStart) in Detached)
        {
            if (r.Points.Count < 2) continue;
            var e = atStart ? r.Points[0] : r.Points[^1]; var f = atStart ? r.Points[1] : r.Points[^2];
            var end = new Vector2((float)e[0], (float)e[2]); var d = end - new Vector2((float)f[0], (float)f[2]);
            if (d.LengthSquared() < 1e-6f) continue;
            d = Vector2.Normalize(d);
            float half = halfWidth(atStart ? r.Runs[0] : r.Runs[^1]);
            // an einer eigenen Kreuzung ist der Rand genau bekannt
            if (!SlipYards.Contains(r) && own.Count > 0 && own.MinBy(o => Vector2.Distance(end, o.Centre) - o.Shape!.Farther)! is var near && OwnJunctions.Off(near, end) is var gap && gap < 25
                && (star.Count == 0 || gap < star.Min(sg => Dist(end, sg.A, sg.B)) - PrefabRoadHalf)) { if (OwnJunctions.Meet(near, r, atStart, half, gap) is { } moved) { reached.Add(r); if (moved) n0++; } continue; }
            if (star.Count == 0) continue;
            // Zufahrt neben einem Rechtsabbieger: bis an seine durchgehende Fahrbahn. Die Striche von der Mitte des Prefabs zu seinen Knoten liegen auf der anderen Seite
            var segs = SlipYards.Contains(r) ? axes : star;
            if (segs.Count == 0) continue;
            float D(Vector2 q) => segs.Min(sg => Dist(q, sg.A, sg.B));
            if (D(end) > PrefabRoadHalf + half + 25) continue;   // kein Prefab in der Nähe
            // nur Wege, die auf das Prefab zulaufen (mindestens 30° zum Rand): ein am Rand entlang laufender
            // Weg würde sonst verlängert und kreuzte andere Wege (Fußweg über den Feldweg westlich des Autohofs)
            if (D(end) - D(end + d * 2) < 1f) continue;
            // schräg ankommend biegt er auf den letzten Metern quer zur Straße ein, sonst bliebe an einer Ecke ein Keil Gelände; flacher als
            // SquareMin liegt nur die nähere Ecke seiner Stirnseite am Rand
            (Vector2 N, float Along, float Y) Side(Vector2 q)
            {
                var sg = segs.MinBy(x => Dist(q, x.A, x.B)); var ab = sg.B - sg.A; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) return (-d, 0, sg.Ya);
                float w = Math.Clamp(Vector2.Dot(q - sg.A, ab) / l2, 0, 1); var n = q - (sg.A + ab * w); return (n.LengthSquared() < 1e-4f ? -d : Vector2.Normalize(n), MathF.Abs(Vector2.Dot(Vector2.Normalize(ab), d)), sg.Ya + (sg.Yb - sg.Ya) * w);
            }
            // am breiten Ende eines 50-m-Übergangs führt TuckAtSide50 ihn danach unter den Rand
            bool tuck = plans.Any(p => IsSide50(p.Def) && p.OsmNode == (atStart ? r.Start : r.End)?.OsmNode);
            for (float t = 0; t <= 25; t += 0.25f)
            {
                var q = end + d * t; var side = Side(q); bool square = !tuck && Squares(r, side.Along);
                if (D(q) > PrefabRoadHalf + (tuck ? half : side.Along < SquareMin ? 0 : half * side.Along) - Overlaps.Tolerance) continue;
                if (t > 0.1f || square)
                {
                    double y = e[1];
                    if (square) SquareEnd(r, atStart, q, side.N, y);
                    else { e[0] = q.X; e[2] = q.Y; }
                    r.LengthM = Interchanges.ArcLengthOf(r); n0++;
                    if (!tuck) BlendEnd(r, atStart, side.Y - y);
                }
                reached.Add(r);
                break;
            }
        }
        // Ende eines gelösten Wegs dicht an einem anderen gelösten Weg (Fußweg am Feldweg westlich des
        // Autohofs): kürzen, bis Platz für das Straßengelände dazwischen ist – sonst fehlte dem anderen Weg
        // dort das Gelände (Strahl trifft sofort), und man sah unter seinen Rand. Der Weg zum Prefab bleibt.
        foreach (var (r, atStart) in Detached)
            foreach (var (o, _) in Detached)
            {
                if (o == r || reached.Contains(r)) continue;
                float need = Overlaps.TrimNeeded(r, atStart, o, run => halfWidth(run) + MinorGap);
                if (need <= Overlaps.Tolerance || need > 20 || Interchanges.ArcLengthOf(r) < need + 10) continue;
                Overlaps.CutEnd(r, atStart, need);
                r.LengthM = Interchanges.ArcLengthOf(r);
            }
        return n0;
    }

    /// <summary>Letzte Meter eines schräg ankommenden Wegs quer auf den Rand zu führen (<paramref name="n"/>: vom Rand weg), sein Ende liegt dann bei <paramref name="q"/>.</summary>
    internal static void SquareEnd(RoadEntry r, bool atStart, Vector2 q, Vector2 n, double y)
    {
        Overlaps.CutEnd(r, atStart, SquareCut); var bend = q + n * SquareRun;
        foreach (var pt in new[] { bend, q })
            if (atStart) { r.Points.Insert(0, [pt.X, y, pt.Y]); r.Runs = [.. r.Runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + 1, x.To + 1))]; }
            else { r.Points.Add([pt.X, y, pt.Y]); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
    }
    /// <summary>Lohnt es sich, einen Weg quer einbiegen zu lassen, der den Rand in dieser Schräge trifft (Kosinus)?</summary>
    internal static bool Squares(RoadEntry r, float along) => along is > 0.1f and < SquareMin && Interchanges.ArcLengthOf(r) > 2 * SquareCut + 4;

    /// <summary>Ende eines Wegs auf die Höhe des Prefabs, über <see cref="LevelBlend"/> m auslaufend.</summary>
    internal static void BlendEnd(RoadEntry r, bool atStart, double dy)
    {
        if (Math.Abs(dy) >= 3) return; float s = 0;
        for (int i = 0; i < r.Points.Count; i++)
        {
            int k = atStart ? i : r.Points.Count - 1 - i; if (i > 0) s += Vector2.Distance(P(r.Points[k]), P(r.Points[atStart ? k - 1 : k + 1])); if (s >= LevelBlend) break;
            var pt = (double[])r.Points[k].Clone(); pt[1] += dy * (1 - s / LevelBlend); r.Points[k] = pt;
        }
    }

    /// <summary>Gelöste Feld-/Fußwege am breiten Ende eines 50-m-Übergangs: bis unter den Fahrbahnrand führen, sodass die
    /// ganze Wegbreite den Rand erreicht; der Teil unter dem Asphalt liegt etwas tiefer (kein Flackern, keine Lücke).</summary>
    public static int TuckAtSide50(List<Plan> plans, Func<RunEntry, float> halfWidth)
    {
        int n = 0;
        foreach (var p in plans.Where(q => IsSide50(q.Def) && q.NodePos.Length == 2))
        {
            var n1 = p.NodePos[1]; var n0 = p.NodePos[0];
            var u = Vector2.Normalize(-new Vector2(p.Inward[1].X, p.Inward[1].Z));      // vom Prefab weg, entlang der 2+1-Straße
            var right = new Vector2(-u.Y, u.X);                                         // rechts in dieser Richtung (x Ost, z Süd)
            float wide = p.Def == WID50 ? 9.25f : 4.75f, narrow = p.Def == WID50 ? 4.75f : 9.25f;
            float slope = (n1.Y - n0.Y) / MathF.Max(1, Vector2.Distance(new(n0.X, n0.Z), new(n1.X, n1.Z)));
            foreach (var (r, atStart) in Detached)
            {
                if ((atStart ? r.Start : r.End)?.OsmNode != p.OsmNode || r.Points.Count < 2) continue;
                var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
                var o = new Vector2(n1.X, n1.Z);
                float side = Vector2.Dot(P(pts[1]) - o, right) >= 0 ? 1 : -1, edge = side > 0 ? wide : narrow;
                float Lat(Vector2 q) => Vector2.Dot(q - o, right) * side - edge;         // Abstand vom Rand nach außen
                var a = P(pts[1]); var d = P(pts[0]) - a;
                if (d.LengthSquared() < 1) continue;
                d = Vector2.Normalize(d);
                float fall = -Vector2.Dot(d, right) * side;                              // Annäherung je Meter
                if (fall < 0.4f || Lat(a) < 1) continue;                                 // läuft am Rand entlang oder schon darüber
                float half = halfWidth(atStart ? r.Runs[0] : r.Runs[^1]);
                float tEdge = Lat(a) / fall, tEnd = tEdge + half * MathF.Sqrt(MathF.Max(0, 1 - fall * fall)) / fall + 0.3f;
                double[] At(float t, float below)
                {
                    var q = a + d * t; float s = Vector2.Dot(q - o, u);
                    return [q.X, n1.Y + (s < 0 ? s * slope : 0) - below, q.Y];
                }
                var end = At(tEnd, 0.12f); var rim = At(MathF.Max(tEdge - half * 0.5f, 0.5f), 0.03f);
                if (atStart)
                {
                    r.Points[0] = end; r.Points.Insert(1, rim);
                    r.Runs = r.Runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + 1, x.To + 1)).ToList();
                }
                else
                {
                    r.Points[^1] = end; r.Points.Insert(r.Points.Count - 1, rim);
                    r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Runs[^1].To + 1);
                }
                r.LengthM = Interchanges.ArcLengthOf(r);
                n++;
            }
        }
        return n;
    }

    /// <summary>Feld- und Fußwege auch von Kreuzungen lösen, deren Straßen nur in Sichtweite liegen (aus: OSM2ETS_NO_VISIBLEDETACH=1).</summary>
    static readonly bool UseVisibleDetach = Environment.GetEnvironmentVariable("OSM2ETS_NO_VISIBLEDETACH") != "1";
    /// <summary>Straßen, die an einer Ecke aneinanderstoßen, verbinden (aus: OSM2ETS_NO_CORNERJOIN=1).</summary>
    public static bool UseCornerJoin = Environment.GetEnvironmentVariable("OSM2ETS_NO_CORNERJOIN") != "1";

    /// <summary>So nah (m) beieinander passen zwei Einmündungen auf derselben Straßenseite nicht mehr.</summary>
    const float TwinDriveGap = 10f, StubGone = 10f, TwinDriveSink = 0.03f;

    /// <summary>Knickt die Straße höchstens <see cref="CornerReach"/> m hinter diesem Ende um mehr als 60° ab?</summary>
    static bool CornerNear(RoadEntry r, bool atStart)
    {
        var l = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(q => P(q)).ToList(); float at = 0;
        for (int i = 1; i + 1 < l.Count; i++)
        {
            if ((at += Vector2.Distance(l[i - 1], l[i])) > CornerReach) return false;
            Vector2 a = l[i] - l[i - 1], b = l[i + 1] - l[i];
            if (a.Length() > 0.1f && b.Length() > 0.1f && Vector2.Dot(a, b) / (a.Length() * b.Length()) < 0.5f) return true;
        }
        return false;
    }
    const float CornerReach = 15f;

    /// <summary>Liegt die Ecke einer sichtbaren Straße kurz neben einem Knoten, an dem nur Feld- oder Fußwege queren, fehlt ihr dort der Platz für
    /// einen Bogen, und eine breite Straße liefe in sich selbst. Beide Stücke werden vor dem Runden der Ecken (<see cref="CornerRounding.Corners"/>)
    /// eine Straße, die Wege hören vor der Fahrbahn auf.</summary>
    public static int JoinNearCorners(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        if (!UseCornerJoin) return 0;
        int n = 0;
        var nodes = roads.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node", OsmNode: not null })
            .GroupBy(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode!.Value).Where(g => g.Count() is > 2 and < 6).Select(g => g.Key).ToList();
        foreach (long node in nodes)
        {
            var list = roads.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End) is { Kind: "node" } i && i.OsmNode == node).ToList();
            var major = list.Where(e => !IsMinorWay(RunAt(e.R, e.AtStart))).ToList(); var minor = list.Where(e => IsMinorWay(RunAt(e.R, e.AtStart))).ToList();
            if (major.Count != 2 || minor.Count == 0 || major[0].R == major[1].R || major.Any(e => e.R.Closed || e.R.Role != MappingConfig.VisibleRole || e.R.Runs.Any(x => x.Oneway || x.Bridge || x.Tunnel) || RunAt(e.R, e.AtStart).Lanes is not >= 3)
                || Vector2.Dot(AwayWithin(major[0].R, major[0].AtStart, 4), AwayWithin(major[1].R, major[1].AtStart, 4)) > -0.94f || !major.Any(e => CornerNear(e.R, e.AtStart))
                || Ring(major[0].AtStart ? major[0].R.End : major[0].R.Start, major[1].AtStart ? major[1].R.End : major[1].R.Start)) continue;
            float half = major.Max(e => halfWidth(RunAt(e.R, e.AtStart)));
            if (minor.Any(m => Interchanges.ArcLengthOf(m.R) < half + 10)) continue;
            foreach (var m in minor)
            {
                Overlaps.CutEnd(m.R, m.AtStart, half + 1);
                var cut = new EndInfo { Kind = "trimmed", OsmNode = node };
                if (m.AtStart) m.R.Start = cut; else m.R.End = cut;
            }
            var road = major[0].R; int k = JoinPair(roads, major[0], major[1]); n++;
            // beide Abschnitte am Knoten sind derselbe Weg: einer daraus, der Punkt in der Geraden entfällt
            int i = road.Runs.FindIndex(x => x.To == k);
            if (i >= 0 && i + 1 < road.Runs.Count && road.Runs[i] is var p && road.Runs[i + 1] is var q && p.OsmWays.Intersect(q.OsmWays).Any() && p.Highway == q.Highway && p.Lanes == q.Lanes && p.LanesForward == q.LanesForward)
            {
                p.To = q.To; road.Runs.RemoveAt(i + 1); road.Points.RemoveAt(k);
                foreach (var x in road.Runs) { if (x.From > k) x.From--; if (x.To > k) x.To--; }
            }
        }
        return n;
    }

    public static int DetachMinorWays(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, List<string> warnings)
    {
        if (!UseMinorDetach) return 0;
        Dictionary<long, List<(RoadEntry R, bool AtStart)>> Ends()
        {
            var d = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (d.TryGetValue(id, out var l) ? l : d[id] = []).Add((r, st));
            return d;
        }
        static RunEntry RunAt((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        static bool Minor((RoadEntry R, bool AtStart) e) => IsMinorWay(RunAt(e));
        static bool Fast((RoadEntry R, bool AtStart) e) => RunAt(e).Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link";
        // auch Kreuzungen aus Sichtstücken: Die kleinen Prefabs passen dort, und ein Fußweg am Knoten soll sie nicht verhindern
        static bool Real(List<(RoadEntry R, bool AtStart)> major) => major.Count(e => UseVisibleDetach || RunAt(e).Role != MappingConfig.VisibleRole) >= 3;
        int detached = 0, joined = 0, removed = 0; var corners = new List<long>(); var apart = new List<string>(); var single = new List<string>();
        Detached.Clear(); SlipYards.Clear();
        bool Detach((RoadEntry R, bool AtStart) m, List<RoadEntry> others, long node)
        {
            if (!roads.Contains(m.R)) return true;   // als kurzes Stück schon entfernt (an seinem anderen Ende)
            float need = others.Max(o => Overlaps.TrimNeeded(m.R, m.AtStart, o, halfWidth));
            double len = Interchanges.ArcLengthOf(m.R);
            if (need > Overlaps.MaxTrim)
            {
                warnings.Add($"Info: Knoten {node}: Weg {m.R.Id} lässt sich nicht vom Knoten lösen ({len:0} m, nötig {need + 10:0} m) – dort kein Kreuzungs-Prefab");
                return false;
            }
            if (len < need + (Platforms.Ways.Contains(m.R) ? 2 : 10))
            {
                // kurzes Stück (Feldweg-Stummel bis zum nächsten Wegeknoten): gekürzt bliebe kaum etwas – ganz weg. Sonst
                // gäbe es an der Kreuzung kein Prefab, die Straßen dort hingen nicht zusammen (Navi-Weg unterbrochen).
                roads.Remove(m.R);
                Detached.RemoveAll(x => x.R == m.R);
                warnings.Add($"Info: Knoten {node}: kurzer Weg {m.R.Id} ({len:0} m, Lösen braucht {need + 10:0} m) entfernt – Vorrang für das Kreuzungs-Prefab");
                removed++;
                return true;
            }
            if (need > Overlaps.Tolerance) Overlaps.CutEnd(m.R, m.AtStart, need);
            var cut = new EndInfo { Kind = "trimmed", OsmNode = node };
            if (m.AtStart) m.R.Start = cut; else m.R.End = cut;
            Detached.Add((m.R, m.AtStart));
            detached++;
            return true;
        }
        // Gleich hinter einer gerückten Einmündung die nächste Kreuzung von Zufahrten: Deren Prefab hinge direkt an der Einmündung und übernähme ihre Richtung. Geht die
        // Zufahrt schräg ab oder ist sie zu kurz für beide, läge die Kreuzung mehr als DriveOff m neben ihrer Stelle und schöbe die Straße dahinter durch Häuser – dann läuft die Zufahrt dort im Bogen
        // durch, und der dritte Weg endet an ihrem Rand
        void GoOn((RoadEntry R, bool AtStart) d, RoadEntry main)
        {
            if ((d.AtStart ? d.R.End : d.R.Start) is not { Kind: "node", OsmNode: long f } || Interchanges.ArcLengthOf(d.R) >= DriveBlend) return;
            var l = Ends()[f]; var back = l.FirstOrDefault(e => e.R == d.R); var rest = l.Where(e => e.R != d.R).ToList();
            if (rest.Count != 2 || rest[0].R == rest[1].R || l.Any(e => e.R.Closed || e.R.Role != MappingConfig.VisibleRole || RunAt(e) is not { Highway: "service", Oneway: false, Bridge: false, Tunnel: false })) return;
            Vector2 mouth = P(d.R.Points[d.AtStart ? 0 : ^1]), node = P(d.R.Points[d.AtStart ? ^1 : 0]), u = Vector2.Normalize(P(main.Points[^1]) - P(main.Points[0])), n = new(-u.Y, u.X);
            if (Vector2.Dot(n, node - mouth) < 0) n = -n;
            var into = AwayWithin(back.R, back.AtStart, SmallAway); rest = [.. rest.OrderBy(e => Vector2.Dot(AwayWithin(e.R, e.AtStart, SmallAway), into))];
            if (Vector2.Distance(mouth + n * (2 * PavedArm), node) < DriveOff || Vector2.Dot(AwayWithin(rest[0].R, rest[0].AtStart, SmallAway), into) > -0.8f) return;
            if (Detach(rest[1], [back.R, rest[0].R], f)) JoinPair(roads, back, rest[0]);
        }
        // 0. zwei Zufahrten dicht nebeneinander auf derselben Seite einer Straße: Für beide gibt es kein Prefab, die kürzere hört am Fahrbahnrand auf
        {
            // bis zu 10 m Straße bis zum Fußweg: zu kurz für einen Kreuzungsarm
            var all = Ends();
            foreach (var r in roads.Where(r => r.Role == MappingConfig.VisibleRole && !r.Closed && r.Runs[0].Highway == "service" && Interchanges.ArcLengthOf(r) < StubGone).ToList())
            {
                int At(EndInfo? e) => e is { Kind: "node", OsmNode: long n } ? all[n].Count(x => x.R != r && !Minor(x)) : 0;
                int a = At(r.Start), b = At(r.End);
                if (Math.Min(a, b) == 0 && Math.Max(a, b) >= 2) { roads.Remove(r); removed++; }
            }
            bool Street(RoadEntry r) => r.Role == MappingConfig.VisibleRole || !MapWriter.IsRail(r) && r.Runs.All(x => !x.Oneway && x.Highway is not ("motorway" or "motorway_link" or "trunk" or "trunk_link"));
            foreach (var k in roads.Where(r => Street(r) && !r.Closed && !IsMinorWay(r.Runs[0]) && Interchanges.ArcLengthOf(r) < TwinDriveGap).ToList())
            {
                if (!roads.Contains(k)) continue;
                var ends = Ends();
                if (k.Start is not { Kind: "node", OsmNode: long na } || k.End is not { Kind: "node", OsmNode: long nb } || na == nb) continue;
                List<(RoadEntry R, bool AtStart)> Rest(long n) => ends[n].Where(e => e.R != k && roads.Contains(e.R) && !Minor(e)).ToList();
                var la = Rest(na); var lb = Rest(nb);
                if (la.Count != 2 || lb.Count != 2) continue;
                bool Drive((RoadEntry R, bool AtStart) e) => e.R.Role == MappingConfig.VisibleRole && RunAt(e) is { Highway: "service", Bridge: false, Tunnel: false };
                var pairs = la.Where(Drive).SelectMany(a => lb.Where(Drive).Select(b => (A: a, B: b)))
                    .Where(q => q.A.R != q.B.R && Vector2.Dot(AwayWithin(q.A.R, q.A.AtStart, SmallAway), AwayWithin(q.B.R, q.B.AtStart, SmallAway)) > 0.87f).ToList();
                if (pairs.Count != 1) continue;
                var (a1, b1) = pairs[0]; bool first = Interchanges.ArcLengthOf(a1.R) < Interchanges.ArcLengthOf(b1.R);
                if (SpreadDrives((r, st) => (st ? r.End : r.Start) is { Kind: "node", OsmNode: long f } ? ends[f].Count(x => !Minor(x)) : 0, k, la.First(e => e != a1), a1, lb.First(e => e != b1), b1))
                {
                    apart.Add($"{na}/{nb}"); GoOn(a1, k); GoOn(b1, k);
                    continue;
                }
                var gone = first ? a1 : b1; long at = first ? na : nb;
                if (OneDrive(roads, first ? b1 : a1, gone))
                {
                    single.Add($"{gone.R.Id} mit {(first ? b1 : a1).R.Id}"); var past = (first ? la : lb).First(e => e != gone);
                    if (roads.Contains(k) && past.R != k && !RunAt(past).Oneway && !k.Runs.Any(x => x.Oneway)) JoinPair(roads, past, (k, first));
                    continue;
                }
                Detach(gone, [.. (first ? la : lb).Where(e => e != gone).Select(e => e.R), k], at);
                // Sie reicht bis an den Fahrbahnrand. Die Einmündung daneben ist breiter als die Fahrbahn: ihr Ende knapp darunter, damit nichts flimmert
                if (roads.Contains(gone.R)) (gone.AtStart ? gone.R.Points[0] : gone.R.Points[^1])[1] -= TwinDriveSink;
                // die Straße läuft dort jetzt durch
                var other = (first ? la : lb).First(e => e != gone);
                if (roads.Contains(k) && other.R != k && !RunAt(other).Oneway && !k.Runs.Any(x => x.Oneway)) JoinPair(roads, other, (k, first));
            }
        }
        // 1. kurzer Kreuzungsarm über einen Knoten mit nur Feld-/Fußwegen hinweg
        bool again = true;
        while (again)
        {
            again = false;
            var ends = Ends();
            foreach (var (node, list) in ends)
            {
                var major = list.Where(e => !Minor(e)).ToList(); var minor = list.Where(Minor).ToList();
                if (major.Count != 2 || major[0].R == major[1].R) continue;
                if (major.Any(e => e.R.Closed || Fast(e)) || major.Any(e => e.R.Runs.Any(x => x.Oneway)) && major.Any(e => e.R.Role != MappingConfig.VisibleRole)) continue;
                // zwei Straßen stoßen an einer Ecke aneinander: eine Straße mit engem Bogen. Schärfer als Connector verbindet, endete sonst jede für
                // sich – mit Lücke, oder ein Fußweg setzte die eine geradeaus fort
                float turn = 180 - MathF.Acos(Math.Clamp(Vector2.Dot(AwayWithin(major[0].R, major[0].AtStart, 4), AwayWithin(major[1].R, major[1].AtStart, 4)), -1, 1)) * 180 / MathF.PI;
                if (UseCornerJoin && turn > (minor.Count == 0 ? Connector.MaxTurnDeg2 : Connector.MaxTurnDeg) && turn < 150 && !major.Any(e => RunAt(e).Bridge || RunAt(e).Tunnel || IsDirtTrack(RunAt(e)))
                    && !Ring(major[0].AtStart ? major[0].R.End : major[0].R.Start, major[1].AtStart ? major[1].R.End : major[1].R.Start))
                {
                    var both = major.Select(e => e.R).ToList();
                    if (!minor.All(m => Detach(m, both, node))) continue;
                    // schmal gebaute Straße und Service-Weg haben dasselbe Modell: als eine gelten beide als schmal
                    var runs = both.SelectMany(r => r.Runs).ToList();
                    if (runs.Any(x => x.Narrow) && runs.All(x => x.Narrow || x.Highway == "service")) foreach (var x in runs) x.Narrow = true;
                    JoinPair(roads, major[0], major[1]);
                    corners.Add(node); again = true;
                    break;
                }
                // zwei Einbahnstraßen gegeneinander verbindet sonst niemand; bei Sichtstücken zählt die Richtung nicht
                if (minor.Count == 0 && !(major[0].AtStart == major[1].AtStart && major.All(e => e.R.Role == MappingConfig.VisibleRole && RunAt(e).Oneway))) continue;
                // eine der beiden setzt sich im Feldweg gerade fort: Dort mündet die andere nur ein, sie sind keine durchgehende Straße
                float Turn((RoadEntry R, bool AtStart) p, (RoadEntry R, bool AtStart) q) =>
                    180 - MathF.Acos(Math.Clamp(Vector2.Dot(AwayWithin(p.R, p.AtStart, 4), AwayWithin(q.R, q.AtStart, 4)), -1, 1)) * 180 / MathF.PI;
                if (turn > 45 && minor.Any(m => major.Any(e => Turn(m, e) < turn - 30))) continue;
                bool toJunction = major.Any(e => Interchanges.ArcLengthOf(e.R) < MinorJoinShort
                    && (e.AtStart ? e.R.End : e.R.Start) is { Kind: "node", OsmNode: long f } && f != node
                    && ends.TryGetValue(f, out var fl) && fl.Where(x => !Minor(x)).ToList() is { Count: 3 or 4 } fm && Real(fm) && !fl.Any(Fast));
                if (!toJunction || major.Any(e => e.R.Runs.Any(x => x.Oneway)) && Ring(major[0].AtStart ? major[0].R.End : major[0].R.Start, major[1].AtStart ? major[1].R.End : major[1].R.Start)) continue;
                var majorRoads = major.Select(e => e.R).ToList();
                if (!minor.All(m => Detach(m, majorRoads, node))) continue;
                JoinPair(roads, major[0], major[1]);
                warnings.Add($"Info: Knoten {node}: nur Feld-/Fußwege zweigen ab – kurzer Kreuzungsarm mit seiner Fortsetzung verbunden");
                joined++;
                again = true;
                break;
            }
        }
        // 2. Kreuzung mit drei oder vier Straßen und Feld-/Fußwegen: Wege lösen
        foreach (var (node, list) in Ends())
        {
            var major = list.Where(e => !Minor(e)).ToList(); var minor = list.Where(Minor).ToList();
            if (minor.Count == 0 || major.Count is not (3 or 4) || list.Any(Fast) || !Real(major)) continue;
            var majorRoads = major.Select(e => e.R).Distinct().ToList();
            foreach (var m in minor) Detach(m, majorRoads, node);
        }
        // 3. Wechsel Landstraße ↔ 2+1 an einem Knoten mit Feld-/Fußweg: Weg lösen, sonst zählt der Knoten als Kreuzung und
        // bekommt keinen Übergang
        if (UseSide50)
            foreach (var (node, list) in Ends())
            {
                var major = list.Where(e => !Minor(e)).ToList(); var minor = list.Where(Minor).ToList();
                if (minor.Count == 0 || major.Count != 2 || major[0].R == major[1].R || major.Any(e => e.R.Closed || Fast(e))) continue;
                int k0 = Class21(RunAt(major[0])), k1 = Class21(RunAt(major[1]));
                if (k0 == 0 || k1 == 0 || k0 == k1) continue;
                var majorRoads = major.Select(e => e.R).ToList();
                if (minor.Select(m => Detach(m, majorRoads, node)).ToList().All(x => x))
                    warnings.Add($"Info: Knoten {node}: Feld-/Fußweg am Wechsel 2+1 ↔ Landstraße gelöst (Platz für den Übergang)");
            }
        if (single.Count > 0) warnings.Add($"Info: {single.Count} parallele Zufahrten ohne Platz für zwei Einmündungen als eine gebaut: {string.Join(", ", single)}");
        if (apart.Count > 0) warnings.Add($"Info: {apart.Count} Paare dicht benachbarter Zufahrten auseinandergerückt (Platz für zwei Einmündungen): Knoten {string.Join(", ", apart)}");
        if (corners.Count > 0) warnings.Add($"Info: an {corners.Count} Ecken zwei Straßen zu einer mit engem Bogen verbunden: Knoten {string.Join(", ", corners)}");
        if (detached + joined + removed > 0)
            warnings.Add($"Info: {detached} Feld-/Fußwege an Kreuzungen vom Knoten gelöst (am Fahrbahnrand gekürzt), {removed} kurze ganz entfernt, " +
                         $"{joined} kurze Kreuzungsarme über solche Knoten verbunden");
        return detached;
    }

    /// <summary>Verbunden endeten die beiden Straßen dort, wo sie beginnen: zwei Hälften einer geteilten Runde (<see cref="SplitLoops"/>). Ihre
    /// Kreuzung braucht sie als zwei Arme.</summary>
    private static bool Ring(EndInfo? a, EndInfo? b) => a is { Kind: "node", OsmNode: long x } && b is { Kind: "node", OsmNode: long y } && x == y;

    /// <summary>Verbindet die beiden Zweirichtungsstraßen an einem Knoten zu einer.</summary>
    private static void JoinAt(List<RoadEntry> roads, long node)
    {
        var l = new List<(RoadEntry R, bool AtStart)>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node" } e && e.OsmNode == node) l.Add((r, st));
        if (l.Count != 2 || l[0].R == l[1].R || l.Any(e => e.R.Closed || e.R.Runs.Any(x => x.Oneway))) return;
        if (Ring(l[0].AtStart ? l[0].R.End : l[0].R.Start, l[1].AtStart ? l[1].R.End : l[1].R.Start)) return;
        JoinPair(roads, l[0], l[1]);
    }

    /// <summary>Geht eine befahrbare Straße als Sichtstück weiter, teilt die Pipeline sie am Übergang (Garage und Depots kommen nur an
    /// befahrbare Straßen). Danach wieder eine Straße: Der Übergang liegt oft 50 m hinter einer Kreuzung – deren Arm hätte keinen Platz
    /// für seinen Bogen, und ein Wechsel Asphalt ↔ Schotter dort bekäme keinen Übergang. Jeder Abschnitt behält seine Rolle.</summary>
    public static int JoinSight(List<RoadEntry> roads)
    {
        static RunEntry At((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        static bool Seen((RoadEntry R, bool AtStart) e) => At(e).Role == MappingConfig.VisibleRole;
        int n = 0;
        for (bool again = true; again;)
        {
            again = false;
            foreach (var l in EndsOf(roads).Values)
            {
                if (l.Count != 2 || l[0].R == l[1].R || l.Any(e => e.R.Closed || MapWriter.IsRail(e.R)) || l.Count(Seen) != 1 || l.Count(e => Overlaps.IsFoot(At(e))) == 1
                    || Ring(l[0].AtStart ? l[0].R.End : l[0].R.Start, l[1].AtStart ? l[1].R.End : l[1].R.Start)) continue;
                var (a, b) = Seen(l[0]) ? (l[1], l[0]) : (l[0], l[1]);
                var (id, role) = (a.R.Id, a.R.Role);
                if (l.Any(e => e.R.Runs.Any(x => x.Oneway)))
                {
                    // Einbahnstraßen nicht umdrehen: Die eine muss dort enden, wo die andere beginnt
                    if (a.AtStart == b.AtStart) continue;
                    if (a.AtStart) (a, b) = (b, a);
                }
                DropJoint(a.R, JoinPair(roads, a, b));
                (a.R.Id, a.R.Role) = (id, role);
                n++; again = true;
                break;
            }
        }
        return n;
    }

    /// <summary>Benachbarte Abschnitte mit denselben Eigenschaften zusammenfassen: Bögen an Kreuzungen reichen nur bis zum Ende des ersten.</summary>
    static void MergeRuns(RoadEntry r)
    {
        static string Key(RunEntry x) { var c = x.Span(0, 0); c.OsmWays = []; return System.Text.Json.JsonSerializer.Serialize(c); }
        for (int i = r.Runs.Count - 2; i >= 0; i--)
        {
            if (Key(r.Runs[i]) != Key(r.Runs[i + 1])) continue;
            r.Runs[i].To = r.Runs[i + 1].To; r.Runs[i].OsmWays = [.. r.Runs[i].OsmWays.Union(r.Runs[i + 1].OsmWays)];
            r.Runs.RemoveAt(i + 1);
        }
    }

    /// <summary>Kürzer als das (m) zählt eine Straße zwischen Fußweg und Kreuzung als zu kurzer Arm.</summary>
    public const float FootSplitMax = 40;

    /// <summary>Ein Fuß- oder Radweg, der eine Nebenstraße dicht vor ihrer Einmündung quert, teilt sie in OSM: Übrig bliebe ein Arm von
    /// wenigen Metern, für den kein Kreuzungs-Prefab passt. Beide Teile werden wieder eine Straße, der Weg endet am Fahrbahnrand.</summary>
    public static int JoinAcrossFoot(List<RoadEntry> roads)
    {
        static RunEntry At((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        static bool Foot((RoadEntry R, bool AtStart) e) => Overlaps.IsFoot(At(e)) || At(e).Highway == "steps";
        int n = 0;
        for (bool again = true; again;)
        {
            again = false;
            foreach (var all in EndsOf(roads).Values)
            {
                var l = all.Where(e => !Foot(e)).ToList();
                if (l.Count != 2 || all.Count == 2 || l[0].R == l[1].R || l.Any(e => e.R.Closed || MapWriter.IsRail(e.R)) || l.All(e => Interchanges.ArcLengthOf(e.R) >= FootSplitMax)
                    || (At(l[0]).Highway == "track") != (At(l[1]).Highway == "track") || Ring(l[0].AtStart ? l[0].R.End : l[0].R.Start, l[1].AtStart ? l[1].R.End : l[1].R.Start)) continue;
                var (a, b) = l[0].R.Role != MappingConfig.VisibleRole ? (l[0], l[1]) : (l[1], l[0]);
                var (id, role) = (a.R.Id, a.R.Role);
                if (l.Any(e => e.R.Runs.Any(x => x.Oneway)))
                {
                    if (a.AtStart == b.AtStart) continue;
                    if (a.AtStart) (a, b) = (b, a);
                }
                // das kurze Stück übernimmt die Eigenschaften der Straße dahinter: Sein Abschnitt verschwindet meist ganz im Prefab
                var (tiny, rest) = Interchanges.ArcLengthOf(a.R) < Interchanges.ArcLengthOf(b.R) ? (a, b) : (b, a);
                if (Interchanges.ArcLengthOf(tiny.R) < 24 && tiny.R.Runs is [{ Bridge: false, Tunnel: false, Oneway: false } own] && At(rest) is { Bridge: false, Tunnel: false, Oneway: false } next && next.Highway == own.Highway)
                {
                    var x = next.Span(own.From, own.To); x.OsmWays = own.OsmWays; x.Role = own.Role;
                    if (tiny.AtStart != rest.AtStart || x is { LanesForward: null, LanesBackward: null, SpeedForward: null, SpeedBackward: null, Sidewalk: null, Shoulder: null }) tiny.R.Runs = [x];
                }
                DropJoint(a.R, JoinPair(roads, a, b));
                MergeRuns(a.R);
                (a.R.Id, a.R.Role) = (id, role);
                n++; again = true;
                break;
            }
        }
        // Der Weg selbst läuft an solchen Knoten durch: Als zwei Stücke bliebe er dort festgehalten, während er daneben von der Straße
        // wegrückt, an der er entlangläuft – er schlängelte sich
        for (bool again = true; again;)
        {
            again = false;
            foreach (var all in EndsOf(roads).Values)
            {
                var l = all.Where(Foot).ToList();
                if (l.Count != 2 || all.Count is not (2 or 4) || l[0].R == l[1].R || At(l[0]).Highway != At(l[1]).Highway || l.Any(e => e.R.Closed || e.R.Runs.Any(x => x.Oneway || x.Service == "sidewalk"))
                    || Ring(l[0].AtStart ? l[0].R.End : l[0].R.Start, l[1].AtStart ? l[1].R.End : l[1].R.Start)) continue;
                JoinPair(roads, l[0], l[1]);
                MergeRuns(l[0].R);
                again = true;
                break;
            }
        }
        return n;
    }

    /// <summary>
    /// Wo die Stufe eine Straße abschneidet, liegt der gemeinsame Punkt meist mitten in einer Geraden der OSM-Linie. Bliebe er nach dem Verbinden
    /// stehen, liefe die Kurve dort auf der Sehne und böge danach enger ab, auch in der Höhe (Zufahrt am Bindlacher Berg). Deshalb entfällt er,
    /// wenn er höchstens 0,3 m seitlich und 1 m in der Höhe von der Geraden zwischen seinen Nachbarn abweicht; die Grenze zwischen befahrbar und
    /// nur sichtbar rückt zum näheren Nachbarn.
    /// </summary>
    private static void DropJoint(RoadEntry r, int k)
    {
        int i = r.Runs.FindIndex(x => x.To == k);
        if (k < 1 || k > r.Points.Count - 2 || i < 0 || i + 1 >= r.Runs.Count || r.Runs[i + 1].From != k || !r.Runs[i].OsmWays.Intersect(r.Runs[i + 1].OsmWays).Any()) return;
        var (a, p, b) = (MapWriter.ToVector(r.Points[k - 1]), MapWriter.ToVector(r.Points[k]), MapWriter.ToVector(r.Points[k + 1]));
        Vector2 ab = new(b.X - a.X, b.Z - a.Z), ap = new(p.X - a.X, p.Z - a.Z);
        float t = ab.LengthSquared() > 0 ? Vector2.Dot(ap, ab) / ab.LengthSquared() : 0;
        if (t is <= 0 or >= 1 || Vector2.Distance(ap, ab * t) > 0.3f || MathF.Abs(a.Y + (b.Y - a.Y) * t - p.Y) > 1) return;
        bool Room(int to) => to < k ? r.Runs[i].From < to : r.Runs[i + 1].To > to;      // beiden bleibt mindestens ein Stück
        int edge = t < 0.5f ? k - 1 : k + 1;
        if (!Room(edge)) edge = 2 * k - edge;
        if (!Room(edge)) return;
        r.Runs[i].To = r.Runs[i + 1].From = edge;
        r.Points.RemoveAt(k);
        foreach (var x in r.Runs) { if (x.From > k) x.From--; if (x.To > k) x.To--; }
    }

    /// <summary>Zwei Zweirichtungsstraßen, die an einem Knoten enden, zu einer verbinden (die erste bleibt). Rückgabe: Nummer des gemeinsamen Punkts.</summary>
    internal static int JoinPair(List<RoadEntry> roads, (RoadEntry R, bool AtStart) a, (RoadEntry R, bool AtStart) b)
    {
        var (r1, s1) = a; var (r2, s2) = b;
        if (s1) Connector.Reverse(r1);           // r1 endet jetzt am Knoten
        if (!s2) Connector.Reverse(r2);          // r2 beginnt jetzt am Knoten
        int off = r1.Points.Count - 1;
        r1.Points = r1.Points.Concat(r2.Points.Skip(1)).ToList();
        r1.Runs = r1.Runs.Concat(r2.Runs.Select(x => x.Span(x.From + off, x.To + off))).ToList();
        r1.End = r2.End;
        r1.LengthM = Interchanges.ArcLengthOf(r1);
        roads.Remove(r2);
        foreach (var d in DepotPlans) if (d.Access == r2) d.Access = r1;   // Zufahrt eines Depots: gehört jetzt zur ersten Straße
        return off;
    }

    /// <summary>Kürzer als das (m) gilt ein 2+1-Abschnitt mit umgekehrter mittlerer Spur nicht als eigener Abschnitt.</summary>
    public const double Flip21Max = 60;
    /// <summary>
    /// Die mittlere Spur einer dreispurigen Straße wechselt auf einem kurzen Stück neben der Landstraße die Richtung
    /// (Abbiege- bzw. Einfädelspuren Rücken an Rücken): Das Stück bekommt die Aufteilung des folgenden Abschnitts. Sonst
    /// richtete sich der Übergang (<see cref="FORK21"/>/<see cref="DROP21"/>, 60 m) nach dem kurzen Stück, passte nicht zu
    /// den Spuren dahinter, und die Fahrbahn sprang im S-Bogen zur Seite. Vor LaneCentering aufrufen.
    /// </summary>
    public static int AlignShort21(List<RoadEntry> roads)
    {
        Flipped21.Clear();
        int n = 0;
        bool EndsAtPlain(RoadEntry r, bool atStart)
        {
            if ((atStart ? r.Start : r.End) is not { Kind: "node", OsmNode: long id }) return false;
            var own = AwayWithin(r, atStart, 30);
            return roads.Any(o => o != r && new[] { true, false }.Any(st => (st ? o.Start : o.End) is { Kind: "node" } e && e.OsmNode == id
                && Class21(st ? o.Runs[0] : o.Runs[^1]) == 1 && RunRank(st ? o.Runs[0] : o.Runs[^1]) >= RunRank(atStart ? r.Runs[0] : r.Runs[^1])
                && Vector2.Dot(AwayWithin(o, st, 30), own) < -0.85f));
        }
        foreach (var r in roads)
        {
            if (r.Closed) continue;
            for (int i = 0; i < r.Runs.Count; i++)
            {
                var x = r.Runs[i];
                if (Class21(x) != 2) continue;
                foreach (int d in new[] { 1, -1 })
                {
                    if (i + d < 0 || i + d >= r.Runs.Count) continue;
                    var next = r.Runs[i + d];
                    // auf der anderen Seite die Landstraße: im selben Weg oder hinter dem Knoten am Ende
                    bool plainBehind = i - d >= 0 && i - d < r.Runs.Count ? Class21(r.Runs[i - d]) == 1 : EndsAtPlain(r, d > 0);
                    if (Class21(next) != 2 || !plainBehind) continue;
                    if ((next.LanesForward > next.LanesBackward) == (x.LanesForward > x.LanesBackward)) continue;
                    Flipped21.Add(r);
                    double len = 0;
                    for (int k = x.From; k < x.To; k++) len += Vector2.Distance(P(r.Points[k]), P(r.Points[k + 1]));
                    if (len > Flip21Max) continue;
                    (x.Lanes, x.LanesForward, x.LanesBackward) = (next.Lanes, next.LanesForward, next.LanesBackward);
                    n++;
                    break;
                }
            }
        }
        return n;
    }

    /// <summary>Teilt Zweirichtungsstraßen dort, wo sie innerhalb einer OSM-Linie zwischen 2+1 und
    /// 1+1 wechseln; am neuen Knoten setzt <see cref="Find"/> den Übergang (FORK21 bzw. DROP21).</summary>
    public static int SplitLaneChanges21(List<RoadEntry> roads, bool shift = false)
    {
        if (!UseLaneChange21) return 0;
        int n = 0;
        for (int k = 0; k < roads.Count; k++)
        {
            var r = roads[k];
            if (r.Closed) continue;
            for (int i = 1; i < r.Runs.Count; i++)
            {
                int a = Class21(r.Runs[i - 1]), b = Class21(r.Runs[i]);
                if (a == 0 || b == 0 || a == b) continue;
                double d = 0; var pts = r.Points;
                for (int j = 0; j < r.Runs[i].From && j < pts.Count - 1; j++)
                    d += Math.Sqrt(Math.Pow(pts[j + 1][0] - pts[j][0], 2) + Math.Pow(pts[j + 1][2] - pts[j][2], 2));
                double d0 = d;
                var ra = r.Runs[i - 1]; var rb = r.Runs[i];
                (int? L, int? F, int? B) la = (ra.Lanes, ra.LanesForward, ra.LanesBackward), lb = (rb.Lanes, rb.LanesForward, rb.LanesBackward);
                if (shift)
                {
                    // nur innerhalb der beiden beteiligten Abschnitte verschieben
                    double Arc(int idx) { double acc = 0; for (int j = 0; j < idx && j < pts.Count - 1; j++) acc += Math.Sqrt(Math.Pow(pts[j + 1][0] - pts[j][0], 2) + Math.Pow(pts[j + 1][2] - pts[j][2], 2)); return acc; }
                    d = StraightestSpot(r, d0, Arc(ra.From) + 10, Arc(rb.To) - 10);
                }
                var far = SplitAtArc(r, d, synth21);
                if (far is null) continue;
                far.Id = r.Id + "l";
                // verschobene Wechselstelle: das Stück zwischen alter und neuer Stelle bekommt die Spuren der anderen Seite
                if (d > d0 + 1) foreach (var x in r.Runs.Where(x => Class21(x) == b)) (x.Lanes, x.LanesForward, x.LanesBackward) = la;
                if (d < d0 - 1) foreach (var x in far.Runs.Where(x => Class21(x) == a)) (x.Lanes, x.LanesForward, x.LanesBackward) = lb;
                if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 split {r.Id} at {d:0.0} m: near {Interchanges.ArcLengthOf(r):0.0} m [{string.Join(",", r.Runs.Select(q => $"{q.Lanes}/{q.LanesForward}/{q.LanesBackward}"))}] far {Interchanges.ArcLengthOf(far):0.0} m [{string.Join(",", far.Runs.Select(q => $"{q.Lanes}/{q.LanesForward}/{q.LanesBackward}"))}]");
                roads.Add(far); synth21--; n++;
                break;   // der Rest liegt in far und wird später geprüft
            }
        }
        return n;
    }
    private static long synth21 = -2_000_000;

    /// <summary>Wechsel 1+1 ↔ 2+1 ohne Übergang (aus: OSM2ETS_NO_PLAIN21=1 – dann wie bisher).</summary>
    public static bool UsePlain21 = Environment.GetEnvironmentVariable("OSM2ETS_NO_PLAIN21") != "1";
    /// <summary>So viel (m) nimmt ein Kreuzungs-Prefab am anderen Ende eines Stücks mindestens weg
    /// (Knoten–Mitte der kleinsten T-/X-Prefabs, eher zu knapp geschätzt).</summary>
    private const float PlainJunctionReach = 18f;
    /// <summary>Ergebnis von <see cref="PlainLaneChanges"/>: dort setzt <see cref="Find"/> keinen Übergang
    /// (LaneCentering hat die Lage schon darauf eingestellt).</summary>
    public static readonly HashSet<long> Plain21 = [];

    /// <summary>
    /// Knoten mit genau zwei Straßen, an denen 1+1 und 2+1 wechseln und der gerade 60-m-Übergang
    /// (<see cref="FORK21"/>/<see cref="DROP21"/>) sicher nicht gesetzt wird: kein gerader Durchgang, Brückenende
    /// dicht dahinter oder zu wenig Platz bis zu den Prefabs an den anderen Enden (zusammen weniger als
    /// das Prefab mit je einem kurzen Rest). Dort wechselt nur die Straßenvorlage;
    /// <see cref="LaneCentering"/> verschiebt die Linie dort nicht (sonst S-Bogen auf wenigen Metern).
    /// Vor LaneCentering aufrufen; eher zu wenige Knoten melden als einen möglichen Übergang verhindern.
    /// </summary>
    public static HashSet<long> PlainLaneChanges(List<RoadEntry> roads, List<string>? warnings = null)
    {
        var plain = Plain21;
        plain.Clear();
        if (!UsePlain21 || !UseLaneChange21) return plain;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        const float half = 30f;   // halbe Länge der Übergänge (60 m)
        foreach (var (node, list) in ends)
        {
            if (list.Count != 2 || list.Any(e => e.R.Closed) || list[0].R == list[1].R || PendingFork21.Any(f => f.Node == node)) continue;
            var rr = list.Select(e => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).ToList();
            int c0 = Class21(rr[0]), c1 = Class21(rr[1]);
            if (c0 == 0 || c1 == 0 || c0 == c1) continue;
            var a0 = Away(list[0].R, list[0].AtStart); var a1 = Away(list[1].R, list[1].AtStart);
            bool straight = a0.LengthSquared() > 0.5f && a1.LengthSquared() > 0.5f
                            && Vector2.Dot(Vector2.Normalize(a0), Vector2.Normalize(a1)) < -0.85f;
            bool bridge = list.Any(e => DistToBridge(e.R, e.AtStart) is >= 0 and <= 40);
            float Free((RoadEntry R, bool AtStart) e)
            {
                float len = (float)Interchanges.ArcLengthOf(e.R);
                var far = e.AtStart ? e.R.End : e.R.Start;
                if (far is { Kind: "node", OsmNode: long f } && ends.TryGetValue(f, out var fl) && fl.Count >= 3) len -= PlainJunctionReach;
                return len;
            }
            float f0 = Free(list[0]), f1 = Free(list[1]);
            bool room = f0 + f1 >= 2 * (half + MinShortTail);
            if (straight && !bridge && room) continue;
            plain.Add(node);
            string why = !straight ? "kein gerader Durchgang" : bridge ? "Brückenende dicht dahinter"
                : $"Platz bis zu den Nachbar-Prefabs {Math.Max(f0, 0):0} + {Math.Max(f1, 0):0} m, nötig zusammen {2 * (half + MinShortTail):0} m";
            warnings?.Add($"Info: Knoten {node}: Wechsel 2+1 ↔ Landstraße ohne Übergangs-Prefab ({why})");
        }
        return plain;
    }

    /// <summary>Glatter Bogen über kurze Ketten (aus: OSM2ETS_NO_PLAINSMOOTH=1).</summary>
    public static bool UsePlainSmooth = Environment.GetEnvironmentVariable("OSM2ETS_NO_PLAINSMOOTH") != "1";
    /// <summary>Höchstlänge (m) einer Kette Prefab – Wechsel ohne Übergang – Prefab, die neu gelegt wird.</summary>
    public const float PlainSmoothMax = 70f;

    /// <summary>
    /// Kurze Verbindung zweier Prefabs über einen Wechsel 2+1 ↔ 1+1 ohne Übergang (<see cref="Plain21"/>):
    /// Beide Stücke enden sonst mit kurzem Einlauf am Prefab und biegen dazwischen auf wenigen Metern
    /// zur OSM-Linie und zurück (S mit Knick am Prefab, Zufahrt Autohof an der B 85). Hier wird die ganze
    /// Kette als ein glatter kubischer Bogen zwischen den beiden Prefab-Knoten in deren Richtungen gelegt
    /// (Griffe so gewählt, dass die stärkste Krümmung am kleinsten ist); der Wechselknoten bleibt an
    /// seinem Anteil der Länge. Nach dem Anschließen der Prefabs aufrufen. Dasselbe, wo eine Straße dicht hinter einem Prefab
    /// scharf abknickt (über <see cref="Connector.MaxTurnDeg2"/>, die Enden blieben sonst unverbunden aufeinander liegen) und gleich
    /// das nächste Prefab folgt.
    /// </summary>
    public static int SmoothPlainChains(List<RoadEntry> roads)
    {
        if (!UsePlainSmooth) return 0;
        int n = 0;
        static Vector2 Q(double[] p) => new((float)p[0], (float)p[2]);
        var bends = EndsOf(roads).Where(e => e.Value.Count == 2 && !Plain21.Contains(e.Key) && e.Value[0].R != e.Value[1].R
            && e.Value.All(x => !x.R.Closed && !MapWriter.IsRail(x.R) && x.R.Runs is [{ Oneway: false, Bridge: false, Tunnel: false }] && (x.AtStart ? x.R.End : x.R.Start)?.Kind == "prefab")
            && Vector2.Dot(AwayWithin(e.Value[0].R, e.Value[0].AtStart, 1), AwayWithin(e.Value[1].R, e.Value[1].AtStart, 1)) > -MathF.Cos((float)Connector.MaxTurnDeg2 * MathF.PI / 180)).Select(e => e.Key).ToList();
        foreach (var node in Plain21.Concat(bends))
        {
            var at = roads.Where(r => r.Start?.OsmNode == node && r.Start.Kind == "node" || r.End?.OsmNode == node && r.End.Kind == "node").ToList();
            if (at.Count != 2 || at[0] == at[1]) continue;
            // Punktfolgen vom Prefab zum Knoten (a) und vom Knoten zum Prefab (b)
            List<double[]>? Side(RoadEntry r, bool toNode)
            {
                bool startsAtNode = r.Start?.OsmNode == node;
                var far = startsAtNode ? r.End : r.Start;
                if (far?.Kind != "prefab" || r.Points.Count < 2) return null;
                var pts = r.Points.ToList();
                if (startsAtNode == toNode) pts.Reverse();
                return pts;
            }
            var pa = Side(at[0], true); var pb = Side(at[1], false);
            if (pa is null || pb is null) continue;
            double La = Interchanges.ArcLengthOf(at[0]), Lb = Interchanges.ArcLengthOf(at[1]);
            if (La + Lb > PlainSmoothMax || La < 1 || Lb < 1) continue;
            var p0 = Q(pa[0]); var p3 = Q(pb[^1]);
            var d0 = Q(pa[1]) - p0; var d3 = p3 - Q(pb[^2]);
            if (d0.LengthSquared() < 1e-4f || d3.LengthSquared() < 1e-4f) continue;
            // am Prefab in dessen Richtung (das Stück bis zum Knick kann kürzer sein als sein gerader Einlauf)
            if (bends.Contains(node))
            {
                if (PlacedEnds.TryGetValue(at[0], out var e0) && e0.Plan.Inward.Length > 0) { var v = e0.Plan.Inward[e0.Plan.NodeOf[e0.Arm]]; d0 = new(-v.X, -v.Z); }
                if (PlacedEnds.TryGetValue(at[1], out var e1) && e1.Plan.Inward.Length > 0) { var v = e1.Plan.Inward[e1.Plan.NodeOf[e1.Arm]]; d3 = new(v.X, v.Z); }
            }
            d0 = Vector2.Normalize(d0); d3 = Vector2.Normalize(d3);
            float L = Vector2.Distance(p0, p3);
            Vector2 B(float t, float k0, float k1)
            {
                var c1 = p0 + d0 * k0; var c2 = p3 - d3 * k1; float u = 1 - t;
                return u * u * u * p0 + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * p3;
            }
            float MaxCurv(float k0, float k1)
            {
                float worst = 0; var prev = B(0, k0, k1); var prevDir = d0;
                for (int i = 1; i <= 60; i++)
                {
                    var q = B(i / 60f, k0, k1); var seg = q - prev; float sl = seg.Length();
                    if (sl < 1e-4f) continue;
                    var dir = seg / sl;
                    float ang = MathF.Abs(MathF.Atan2(prevDir.X * dir.Y - prevDir.Y * dir.X, Vector2.Dot(prevDir, dir)));
                    worst = MathF.Max(worst, ang / sl); prev = q; prevDir = dir;
                }
                return worst;
            }
            float bk0 = L / 3, bk1 = L / 3, best = float.MaxValue;
            for (float f0 = 0.15f; f0 <= 0.8f; f0 += 0.05f)
                for (float f1 = 0.15f; f1 <= 0.8f; f1 += 0.05f)
                {
                    float c = MaxCurv(f0 * L, f1 * L);
                    if (c < best) { best = c; bk0 = f0 * L; bk1 = f1 * L; }
                }
            // dicht abtasten, nach Bogenlänge auf die beiden Stücke verteilen
            var dense = Enumerable.Range(0, 401).Select(i => B(i / 400f, bk0, bk1)).ToList();
            var s = new float[dense.Count];
            for (int i = 1; i < dense.Count; i++) s[i] = s[i - 1] + Vector2.Distance(dense[i - 1], dense[i]);
            float total = s[^1], split = total * (float)(La / (La + Lb));
            Vector2 At(float x) { int i = 1; while (i < s.Length - 1 && s[i] < x) i++; float f = (x - s[i - 1]) / MathF.Max(s[i] - s[i - 1], 1e-6f); return dense[i - 1] + (dense[i] - dense[i - 1]) * Math.Clamp(f, 0, 1); }
            double y0 = pa[0][1], yN = pa[^1][1], y3 = pb[^1][1];
            List<double[]> Lay(float from, float to, double ya, double yb)
            {
                int m = Math.Max(2, (int)MathF.Ceiling((to - from) / 4f));
                return Enumerable.Range(0, m + 1).Select(i => { float x = from + (to - from) * i / m; var q = At(x); return new[] { q.X, ya + (yb - ya) * i / m, (double)q.Y }; }).ToList();
            }
            var na = Lay(0, split, y0, yN); var nb = Lay(split, total, yN, y3);
            void Put(RoadEntry r, List<double[]> pts, bool toNode)
            {
                bool startsAtNode = r.Start?.OsmNode == node;
                if (startsAtNode == toNode) pts.Reverse();
                var run = r.Runs[r.Runs.Count / 2].Span(0, pts.Count - 1);
                r.Points = pts; r.Runs = [run]; r.LengthM = Interchanges.ArcLengthOf(r);
            }
            Put(at[0], na, true); Put(at[1], nb, false);
            n++;
        }
        // 2+1-Straße ab der Universal-Einmündung bis zum nächsten Prefab: ebenso als ein Bogen
        foreach (var r in UnTRoads)
        {
            if (!roads.Contains(r) || r.Start?.Kind != "prefab" || r.End?.Kind != "prefab" || r.Points.Count < 2) continue;
            if (Interchanges.ArcLengthOf(r) > PlainSmoothMax) continue;
            var p0 = Q(r.Points[0]); var p3 = Q(r.Points[^1]);
            var d0 = Q(r.Points[1]) - p0; var d3 = p3 - Q(r.Points[^2]);
            if (d0.LengthSquared() < 1e-4f || d3.LengthSquared() < 1e-4f) continue;
            d0 = Vector2.Normalize(d0); d3 = Vector2.Normalize(d3);
            float L = Vector2.Distance(p0, p3);
            Vector2 B(float t, float k0, float k1) { var c1 = p0 + d0 * k0; var c2 = p3 - d3 * k1; float u = 1 - t; return u * u * u * p0 + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * p3; }
            float best = float.MaxValue, bk0 = L / 3, bk1 = L / 3;
            for (float f0 = 0.15f; f0 <= 0.8f; f0 += 0.05f)
                for (float f1 = 0.15f; f1 <= 0.8f; f1 += 0.05f)
                {
                    float worst = 0; var prev = B(0, f0 * L, f1 * L); var pd = d0;
                    for (int i = 1; i <= 60; i++)
                    {
                        var q = B(i / 60f, f0 * L, f1 * L); var sg = q - prev; float sl = sg.Length(); if (sl < 1e-4f) continue;
                        var dir = sg / sl; worst = MathF.Max(worst, MathF.Abs(MathF.Atan2(pd.X * dir.Y - pd.Y * dir.X, Vector2.Dot(pd, dir))) / sl); prev = q; pd = dir;
                    }
                    if (worst < best) { best = worst; bk0 = f0 * L; bk1 = f1 * L; }
                }
            int m = Math.Max(2, (int)MathF.Ceiling(L / 4f));
            double ya = r.Points[0][1], yb = r.Points[^1][1];
            var pts = Enumerable.Range(0, m + 1).Select(i => { var q = B(i / (float)m, bk0, bk1); return new[] { q.X, ya + (yb - ya) * i / m, (double)q.Y }; }).ToList();
            var run = r.Runs[r.Runs.Count / 2].Span(0, pts.Count - 1);
            r.Points = pts; r.Runs = [run]; r.LengthM = Interchanges.ArcLengthOf(r);
            n++;
        }
        return n;
    }

    /// <summary>Der 60-m-Übergang ist gerade: Wechselstelle bis 40 m verschieben, wo die Straße 30 m
    /// zu beiden Seiten am geradesten läuft (Richtung dahinter weicht am wenigsten von der Sehne ab).</summary>
    private static double StraightestSpot(RoadEntry r, double d0, double lo, double hi)
    {
        var l = r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList();
        float total = 0; for (int i = 1; i < l.Count; i++) total += Vector2.Distance(l[i - 1], l[i]);
        Vector2 At(float s)
        {
            float acc = 0;
            for (int i = 1; i < l.Count; i++)
            {
                float dd = Vector2.Distance(l[i - 1], l[i]);
                if (acc + dd >= s) return l[i - 1] + (l[i] - l[i - 1]) * ((s - acc) / Math.Max(dd, 1e-3f));
                acc += dd;
            }
            return l[^1];
        }
        float Dev(Vector2 a, Vector2 b) => MathF.Abs(Wrap(Ang(a) - Ang(b))) * 180 / MathF.PI;
        double best = d0; float bestScore = float.MaxValue;
        for (int t = -40; t <= 40; t += 5)
        {
            float d = (float)d0 + t;
            if (d - 30 < 8 || d + 30 > total - 8 || (t != 0 && (d < lo || d > hi))) continue;
            var chord = At(d + 30) - At(d - 30);
            float sc = 0.05f * Math.Abs(t);
            if (d + 50 <= total) sc += Dev(At(d + 50) - At(d + 30), chord);
            if (d - 50 >= 0) sc += Dev(At(d - 30) - At(d - 50), chord);
            if (sc < bestScore) { bestScore = sc; best = d; }
        }
        return best;
    }

    /// <summary>
    /// Zweirichtungsstraße mit 2+1 oder 3+1 Spuren (zwei oder mehr vom Knoten weg, eine darauf zu), die
    /// sich an einem Knoten in eine einspurige Einbahnstraße hinein und eine heraus teilt: Für 2+1 gibt
    /// es kein Teilungs-Prefab. Die Straße wird deshalb <see cref="Fork21Near"/> m vom Knoten geteilt;
    /// das Stück am Knoten wird zur Landstraße 1+1 (dort die Teilung <see cref="SPLIT2"/>), am neuen
    /// Knoten sitzt der Übergang <see cref="FORK21"/>. Vor LaneCentering aufrufen (Versätze je Stück).
    /// </summary>
    public static int PrepareFork21(List<RoadEntry> roads, List<string> warnings)
    {
        PendingFork21.Clear();
        if (!UseFork21) return 0;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var atStart in new[] { true, false })
            {
                var info = atStart ? r.Start : r.End;
                if (info?.Kind == "node" && info.OsmNode is long id)
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, atStart));
            }
        foreach (var (node, list) in ends)
        {
            if (list.Count != 3 || list.Any(e => e.R.Closed)) continue;
            var runs = list.Select(e => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).ToList();
            if (runs.Count(x => x.Oneway) != 2 || runs.Any(IsMinorWay)) continue;
            int two = runs.FindIndex(x => !x.Oneway);
            int inc = Enumerable.Range(0, 3).FirstOrDefault(i => i != two && !list[i].AtStart, -1);
            int outg = Enumerable.Range(0, 3).FirstOrDefault(i => i != two && list[i].AtStart, -1);
            if (inc < 0 || outg < 0 || runs[inc].Lanes is not (null or 1) || runs[outg].Lanes is not (null or 1)) continue;
            var (t, tStart) = list[two];
            var tr = runs[two];
            int? away = tStart ? tr.LanesForward : tr.LanesBackward;
            int? toward = tStart ? tr.LanesBackward : tr.LanesForward;
            if (away is not >= 2 || toward != 1) continue;
            if (t.Runs.Any(x => x.Oneway)) continue;
            double len = Interchanges.ArcLengthOf(t);
            double d = len >= Fork21Near + Fork21Far ? Fork21Near : len - Fork21Far;
            if (d < 20)
            {
                warnings.Add($"Knoten {node}: {t.Id} ({len:0} m) zu kurz für Teilung und Übergang 2+1 → Landstraße");
                continue;
            }
            if (!tStart) Connector.Reverse(t);
            var far = SplitAtArc(t, d, synth21);
            if (far is null) continue;
            // Stück am Knoten: Landstraße mit je einer Spur
            foreach (var x in t.Runs) { x.Lanes = 2; x.LanesForward = 1; x.LanesBackward = 1; }
            roads.Add(far);
            PendingFork21.Add((synth21, far, t));
            synth21--;
        }
        if (PendingFork21.Count > 0)
            warnings.Add($"Info: {PendingFork21.Count} Teilungen von 2+1-Straßen in zwei Einbahnstraßen: Landstraßen-Stück ({Fork21Near:0} m) und Übergang 2+1");
        return PendingFork21.Count;
    }

    /// <summary>
    /// Gegenüberliegender Arm der Einmündung mit Abbiegespur: Straße mit Sperrfläche (
    /// <see cref="RunEntry.Hatched"/>, Zuordnung "hatched" → ger26) ab der Einmündung, nach <see cref="TTurnPlainArm"/> +
    /// <see cref="HatchGap"/> der Übergang <see cref="HATCH11"/> zur normalen Landstraße. Ist die Straße
    /// dafür zu kurz, bekommt sie ganz die Sperrfläche (Stufe dann an ihrem anderen Ende).
    /// </summary>
    private static void HatchedPlainArm(Plan p, List<RoadEntry> roads, List<Plan> plans, List<string> warnings)
    {
        var arm = p.Arms[1];
        var y = arm.Road;
        bool atStart = y.Start?.OsmNode == p.OsmNode;
        if (!atStart && y.End?.OsmNode != p.OsmNode) return;
        float len = (float)Interchanges.ArcLengthOf(y);
        float split = TTurnPlainArm + HatchGap + HatchTransition / 2;
        RoadEntry hatched = y;
        if (len >= HatchNeed && !y.Closed)
        {
            var far = SplitAtArc(y, atStart ? split : len - split, synth21);
            if (far is not null)
            {
                synth21--;
                far.Id = y.Id + (atStart ? "n" : "h");   // h = Stück mit Sperrfläche, n = Landstraße dahinter
                roads.Add(far);
                // Bezüge anderer Prefabs auf das Ende, das jetzt am neuen Stück hängt
                foreach (var q in plans)
                    for (int i = 0; i < q.Arms.Length; i++)
                        if (q != p && q.Arms[i].Road == y && (far.Start?.OsmNode == q.OsmNode || far.End?.OsmNode == q.OsmNode))
                            q.Arms[i] = new Arm(far, q.Arms[i].Away);
                RoadEntry narrow;
                if (atStart) { hatched = y; narrow = far; }
                else { hatched = far; narrow = y; p.Arms[1] = new Arm(far, arm.Away); }
                long node = (long)far.Start!.OsmNode!;
                bool hStart = hatched.Start?.OsmNode == node, nStart = narrow.Start?.OsmNode == node;
                var aw = new Arm(hatched, Away(hatched, hStart));
                var an = new Arm(narrow, Away(narrow, nStart));
                var anc = MapWriter.ToVector(nStart ? narrow.Points[0] : narrow.Points[^1]);
                var hp = new Plan { OsmNode = node, Anchor = anc, Def = HATCH11, Arms = [aw, an], ForceNodes = [0, 1] };
                plans.Add(hp);
                HatchParent[hp] = p;
            }
        }
        else
            warnings.Add($"Knoten {p.OsmNode}: Arm {y.Id} gegenüber der Abbiegespur zu kurz für Sperrfläche + Übergang ({len:0} m, nötig {HatchNeed:0} m) – ganz mit Sperrfläche");
        foreach (var x in hatched.Runs) x.Hatched = true;
    }

    /// <summary>Teilt <paramref name="r"/> <paramref name="d"/> m nach ihrem Anfang; r behält den
    /// vorderen Teil, zurück kommt der hintere (null, wenn kein sinnvoller Teilungspunkt).</summary>
    internal static RoadEntry? SplitAtArc(RoadEntry r, double d, long node)
    {
        var pts = r.Points;
        double acc = 0;
        int i = 0;
        for (; i < pts.Count - 1; i++)
        {
            double sg = Math.Sqrt(Math.Pow(pts[i + 1][0] - pts[i][0], 2) + Math.Pow(pts[i + 1][2] - pts[i][2], 2));
            if (acc + sg >= d) break;
            acc += sg;
        }
        if (i >= pts.Count - 1) return null;
        double seg = Math.Sqrt(Math.Pow(pts[i + 1][0] - pts[i][0], 2) + Math.Pow(pts[i + 1][2] - pts[i][2], 2));
        double t = seg > 0 ? (d - acc) / seg : 0;
        int cut;                        // Index des Teilungspunkts in der neuen Punktliste
        var p = new List<double[]>(pts);
        if (t * seg < 1.5 && i > 0) cut = i;                       // vorhandener Punkt davor
        else if ((1 - t) * seg < 1.5 && i + 1 < pts.Count - 1) cut = i + 1;   // vorhandener Punkt danach
        else
        {
            p.Insert(i + 1, [pts[i][0] + t * (pts[i + 1][0] - pts[i][0]), pts[i][1] + t * (pts[i + 1][1] - pts[i][1]), pts[i][2] + t * (pts[i + 1][2] - pts[i][2])]);
            foreach (var x in r.Runs) { if (x.From > i) x.From++; if (x.To > i) x.To++; }
            cut = i + 1;
        }
        if (cut <= 0 || cut >= p.Count - 1) return null;
        var nearRuns = r.Runs.Where(x => x.From < cut).Select(x => x.Span(x.From, Math.Min(x.To, cut))).ToList();
        var farRuns = r.Runs.Where(x => x.To > cut).Select(x => x.Span(Math.Max(x.From, cut) - cut, x.To - cut)).ToList();
        var far = new RoadEntry
        {
            Id = r.Id + "w", Chain = r.Chain, Piece = r.Piece, Role = r.Role,
            Start = new EndInfo { Kind = "node", OsmNode = node }, End = r.End,
            Points = p.Skip(cut).ToList(), Runs = farRuns,
        };
        r.Points = p.Take(cut + 1).ToList();
        r.Runs = nearRuns;
        r.End = new EndInfo { Kind = "node", OsmNode = node };
        far.LengthM = Interchanges.ArcLengthOf(far);
        r.LengthM = Interchanges.ArcLengthOf(r);
        return far;
    }

    /// <summary>Eigene Gehwege (Pipeline: service "sidewalk") dort entfernen, wo sie über Kreuzungs-Prefabs laufen:
    /// je Arm ein Streifen von der Prefab-Mitte bis zum Knoten, <see cref="SidewalkArmHalf"/> m zu jeder Seite und um
    /// den Knoten herum – so endet der Gehweg am Rand des Arms („angedockt“, wie im Editor von Hand gesetzt), nicht
    /// in einem Kreis um das ganze Prefab. Reststücke unter 5 m entfallen; die neuen Enden sind offen ("cut").</summary>
    public static int CutSidewalks(List<RoadEntry> roads, List<Plan> plans)
    {
        const float OwnWalkGap = 0.5f;      // so weit (m) neben dem Rand einer eigenen Kreuzung endet er
        // Feldweg-Arme: der Gehweg läuft über die Einmündung des Feldwegs hinweg (wie Fußwege über Feldwege)
        bool TrackArm(Plan p, int k)
        {
            int a = Array.IndexOf(p.NodeOf, (ushort)k); if (OwnJunctions.Sites.TryGetValue(p, out var own)) return OwnJunctions.IsTrackArm(own, a);
            if (FieldT is null || p.Def != FieldT) return false;   // nur Feldweg-Einmündungen (Arm aus Schotter)
            return a >= 0 && p.Arms[a].Road is { } ar && ar.Runs.Count > 0 && ar.Runs.All(IsDirtTrack);
        }
        var caps = plans.Where(p => p.NodePos.Length > 0 && !OwnJunctions.Is(p.Def)).SelectMany(p =>
        {
            // Mitte: zwischen den Knoten der durchgehenden Straße (nicht zur Seite eines Arms verschoben)
            var th = p.Def.Through.Where(t => t < p.NodePos.Length).Select(t => p.NodePos[t]).ToList();
            var c = th.Count >= 2 ? new Vector2(th.Average(n => n.X), th.Average(n => n.Z))
                                  : new Vector2(p.NodePos.Average(n => n.X), p.NodePos.Average(n => n.Z));
            // durchgehende Arme (Landstraße mit Bankett) breiter als Seitenarme
            // Seitenarme beginnen am Fußpunkt auf der durchgehenden Straße und gelten nur auf ihrer Straßenseite
            // (sonst schnitte der Streifen des Arms auf der Gegenseite in einen Gehweg dort)
            Vector2? tdir = th.Count >= 2 ? Vector2.Normalize(new Vector2(th[1].X - th[0].X, th[1].Z - th[0].Z)) : null;
            return p.NodePos.Select((n, k) =>
            {
                var b = new Vector2(n.X, n.Z);
                bool through = p.Def.Through.Contains((ushort)k);
                var a = c;
                Vector2? side = null;
                if (!through && tdir is { } td)
                {
                    a = c + td * Vector2.Dot(b - c, td);
                    side = b - a;
                }
                return (A: a, B: b, H: TrackArm(p, k) ? 0f : through ? SidewalkThroughHalf : SidewalkArmHalf, Side: side);
            });
        }).ToList();
        // dazu die Fläche zwischen den Armen (konvexe Hülle der Knoten, 1 m Rand): dort liegen die Eckausrundungen
        var hulls = plans.Where(p => p.NodePos.Length >= 3 && !Enumerable.Range(0, p.NodePos.Length).Any(k => TrackArm(p, k))).Select(p => Hull(p.NodePos.Select(n => new Vector2(n.X, n.Z)).ToList())).ToList();
        bool InHull(Vector2 q) => hulls.Any(h =>
        {
            bool inside = true;
            float dmin = float.MaxValue;
            for (int i = 0; i < h.Count; i++)
            {
                var a = h[i]; var b = h[(i + 1) % h.Count]; var ab = b - a;
                if (ab.X * (q.Y - a.Y) - ab.Y * (q.X - a.X) < 0) inside = false;
                float t = Math.Clamp(Vector2.Dot(q - a, ab) / Math.Max(1e-6f, ab.LengthSquared()), 0, 1);
                dmin = MathF.Min(dmin, Vector2.Distance(q, a + ab * t));
            }
            return inside || dmin < 1f;
        });
        // Fläche zwischen den Armen nur mit OSM2ETS_SIDEWALK_HULL=1: sonst führt der Gehweg bis an den Arm heran
        // (über die Eckausrundung hinweg, angehoben), wie ein Fußweg, der an die Straße anschließt
        bool useHull = Environment.GetEnvironmentVariable("OSM2ETS_SIDEWALK_HULL") == "1";
        bool InCap(Vector2 q) => (useHull && InHull(q)) || OwnJunctions.Covers(q, OwnWalkGap) || caps.Any(k =>
        {
            if (k.Side is { } sd && Vector2.Dot(q - k.A, sd) < 0) return false;
            var ab = k.B - k.A; float l2 = ab.LengthSquared();
            // flaches Ende am Arm-Knoten: hinter dem Knoten liegt die angeschlossene Straße, dort darf der Gehweg bleiben
            float t = l2 < 1e-6f ? 0 : Vector2.Dot(q - k.A, ab) / l2;
            if (t > 1) return false;
            t = Math.Max(t, 0);
            return Vector2.Distance(q, k.A + ab * t) < k.H;
        });
        if (Environment.GetEnvironmentVariable("OSM2ETS_SWDBG") is { } swd)
        {
            var q0 = new Vector2(float.Parse(swd.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(swd.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture));
            foreach (var p in plans.Where(p => p.NodePos.Length > 0 && p.NodePos.Any(n => Vector2.Distance(new Vector2(n.X, n.Z), q0) < 40)))
                Console.Error.WriteLine($"SWDBG {p.OsmNode} {p.Def.Prefab.Unit} through [{string.Join(",", p.Def.Through)}] nodes {string.Join(" ", p.NodePos.Select(n => $"({n.X:0.0},{n.Z:0.0})"))} hull {InHull(q0)} cap {InCap(q0)}");
        }
        LiftedIds.Clear();
        // Gehwege, die über eine Feldweg-Einmündung laufen, etwas anheben – sonst verdeckt sie das Prefab
        // (die Flächen eigener Kreuzungen queren sie auf deren Höhe: WalkJoins.Level)
        var trackMouths = plans.Where(p => p.NodePos.Length > 0 && !OwnJunctions.Is(p.Def)).SelectMany(p =>
            Enumerable.Range(0, p.NodePos.Length).Where(k => TrackArm(p, k)).Select(k => new Vector2(p.NodePos[k].X, p.NodePos[k].Z))).ToList();
        foreach (var r in roads.Where(r => !r.Closed && r.Runs.All(x => x.Service == "sidewalk")))
        {
            double len0 = Interchanges.ArcLengthOf(r);
            bool over = false;
            for (double s0 = 0; s0 <= len0 && !over; s0 += 1)
            {
                var q = PointAlong(r, true, (float)s0);
                over = trackMouths.Any(m => Vector2.Distance(m, q) < 14);
            }
            if (!over) continue;
            foreach (var pt in r.Points) pt[1] += SidewalkLift;
            LiftedIds.Add(r.Id);
            SidewalksLifted++;
        }
        // offene Gehweg-Enden (in der Pipeline abgeschnitten) bis an einen nahen Kreuzungsarm verlängern:
        // geradeaus bis höchstens SidewalkReach m, endet dort, wo der Arm beginnt
        int extended = 0;
        foreach (var r in roads.Where(r => !r.Closed && r.Points.Count >= 2 && r.Runs.All(x => x.Service == "sidewalk")))
            foreach (var atStart in new[] { true, false })
            {
                var e = atStart ? r.Start : r.End;
                if (e is { Kind: "node" }) continue;
                var p0 = atStart ? r.Points[0] : r.Points[^1];
                var p1 = atStart ? r.Points[1] : r.Points[^2];
                var a = new Vector2((float)p0[0], (float)p0[2]);
                var d = a - new Vector2((float)p1[0], (float)p1[2]);
                if (d.LengthSquared() < 1e-4f || InCap(a)) continue;
                d = Vector2.Normalize(d);
                float hit = -1;
                for (float t = 0.5f; t <= SidewalkReach; t += 0.5f) if (InCap(a + d * t)) { hit = t; break; }
                if (hit < 1.5f) continue;
                var q = a + d * (hit - 0.5f);
                var np = new double[] { q.X, p0[1], q.Y };
                if (atStart)
                {
                    r.Points.Insert(0, np);
                    foreach (var x in r.Runs) { if (x.From > 0) x.From++; x.To++; }
                    r.Runs[0].From = 0;
                }
                else { r.Points.Add(np); r.Runs[^1].To = r.Points.Count - 1; }
                r.LengthM = Interchanges.ArcLengthOf(r);
                extended++;
            }
        SidewalksExtended = extended;
        int cuts = 0;
        LiftedEnds.Clear();
        AllPlans = plans.Where(p => p.NodePos.Length >= 3).ToList(); SidewalksLedIn = 0; LedIn.Clear();
        foreach (var r0 in roads.Where(r => !r.Closed && r.Runs.All(x => x.Service == "sidewalk")).ToList())
        {
            double len = Interchanges.ArcLengthOf(r0);
            bool In(double s) => InCap(PointAlong(r0, true, (float)s));
            var spans = new List<(double A, double B)>();
            double? a = null;
            for (double s = 0; s <= len; s += 0.5)
            {
                bool inside = In(s);
                if (inside && a is null) a = s;
                if (!inside && a is not null) { spans.Add((a.Value, s)); a = null; }
            }
            if (a is not null) spans.Add((a.Value, len));
            if (spans.Count == 0) continue;
            if (Environment.GetEnvironmentVariable("OSM2ETS_SWDBG2") == r0.Id)
                Console.Error.WriteLine($"SWDBG2 {r0.Id} len {len:0.0} spans {string.Join(" ", spans.Select(x => $"{x.A:0.0}-{x.B:0.0}"))} pts {string.Join(" ", r0.Points.Select(q => $"({q[0]:0.0},{q[2]:0.0})"))}");
            var pieces = new List<RoadEntry>();
            var cur = r0;
            double offset = 0;
            foreach (var (sa, sb) in spans)
            {
                // cur beginnt bei offset: bis sa behalten, sa…sb entfernen
                RoadEntry? rest = sb - offset < Interchanges.ArcLengthOf(cur) - 0.1 ? SplitAtArc(cur, sb - offset, synthField--) : null;
                RoadEntry? mid = sa - offset > 0.1 ? SplitAtArc(cur, sa - offset, synthField--) : null;
                if (sa - offset > 0.1) { if (Interchanges.ArcLengthOf(cur) >= 5) { cur.End = new EndInfo { Kind = "cut" }; pieces.Add(cur); } }
                if (rest is null) { cur = null!; break; }
                rest.Start = new EndInfo { Kind = "cut" };
                rest.Id = r0.Id + "g" + cuts;
                cur = rest; offset = sb;
                cuts++;
            }
            if (cur is not null && Interchanges.ArcLengthOf(cur) >= 5) pieces.Add(cur);
            // Gehweg endete in OSM an einem Seitenarm, lief aber zuletzt in den Streifen der durchgehenden Straße:
            // parallel zur Straße (am Rand ihres Streifens) bis an den Seitenarm weiterführen
            if (spans[0].A < 0.1 && pieces.Count > 0 && pieces[0].Start?.Kind == "cut") LeadIn(pieces[0], true, PointAlong(r0, true, 0));
            if (spans[^1].B > len - 0.1 && pieces.Count > 0 && pieces[^1].End?.Kind == "cut") LeadIn(pieces[^1], false, PointAlong(r0, true, (float)len));
            roads.Remove(r0);
            roads.AddRange(pieces.Distinct());
            cuts++;
            // offene Enden an Kreuzungen merken: dort bekommt das Prefab eine Gehweg-Ecke
            foreach (var pc in pieces.Distinct())
                foreach (var (e, pt, st) in new[] { (pc.Start, pc.Points[0], true), (pc.End, pc.Points[^1], false) })
                {
                    if (e?.Kind != "cut" || LedIn.Contains((pc, st))) continue;
                    var q = new Vector2((float)pt[0], (float)pt[2]);
                    var near = plans.Where(pl => pl.NodePos.Length >= 3)
                        .Select(pl => (pl, d: Vector2.Distance(q, new Vector2(pl.NodePos.Average(n => n.X), pl.NodePos.Average(n => n.Z)))))
                        .Where(x => x.d < 30).OrderBy(x => x.d).FirstOrDefault();
                    if (near.pl is not null)
                    {
                        (SidewalkEnds.TryGetValue(near.pl, out var l) ? l : SidewalkEnds[near.pl] = []).Add(q);
                        // Ende über dem Prefab-Rand: etwas anheben (nur einmal je Stück)
                        // (an einer eigenen Kreuzung schließt es bündig an ihre Gehweg-Ecke an: WalkJoins)
                        if (!OwnJunctions.Is(near.pl.Def) && !LiftedIds.Any(id => pc.Id.StartsWith(id)) && LiftedEnds.Add(pc)) { foreach (var p2 in pc.Points) p2[1] += SidewalkLift; SidewalksLifted++; }
                    }
                }
        }
        return cuts;
    }
    /// <summary>Feldweg mit unbefestigter Oberfläche (asphaltierte Feldwege bekommen normale Einmündungen).</summary>
    public static bool IsDirtTrack(RunEntry r) => r.Highway == "track" && r.Surface is not ("asphalt" or "concrete" or "paved");
    /// <summary>Prefabs, deren Seitenarm eine wichtigere Straße ist als die durchgehende.</summary>
    public static readonly HashSet<Prefab> SidePriority = new(ReferenceEqualityComparer.Instance);
    /// <summary>Wie RoadRank; Parkplatzeinfahrten (Pipeline: service=parking_entry) unter gewöhnlichen Service-Wegen.</summary>
    public static int RunRank(RunEntry r) => r.Service == "parking_entry" ? 2 : RoadRank(r.Highway);
    public static int RoadRank(string hw) => hw switch
    {
        "motorway" or "trunk" => 9, "motorway_link" or "trunk_link" => 8, "primary" or "primary_link" => 7,
        "secondary" or "secondary_link" => 6, "tertiary" or "tertiary_link" => 5,
        "unclassified" or "residential" or "living_street" or "road" => 4, "service" => 3, "track" => 2, _ => 1,
    };
    /// <summary>Kürzeste Verbindung (m) zwischen zwei Kreuzungsknoten, die zu einem Knoten zusammengefasst werden.</summary>
    public const float CollapseMax = 9f;
    /// <summary>Zwei Kreuzungen, die nur eine sehr kurze Straße verbindet (z. B. Drive-in-Ausfahrt 6 m neben einer
    /// Parkplatzeinfahrt), passen nicht mit zwei Prefabs: die Verbindung entfällt, die Straßen des einen Knotens
    /// enden am anderen – eine Kreuzung mit höchstens vier Armen. OSM2ETS_NO_COLLAPSE=1 schaltet ab.</summary>
    public static int CollapseShortLinks(List<RoadEntry> roads)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_COLLAPSE") == "1") return 0;
        int n = 0;
        for (bool again = true; again;)
        {
            again = false;
            var deg = new Dictionary<long, int>();
            foreach (var r in roads)
                foreach (var e in new[] { r.Start, r.End })
                    if (e?.Kind == "node" && e.OsmNode is long id) deg[id] = deg.GetValueOrDefault(id) + 1;
            foreach (var link in roads.ToList())
            {
                if (link.Start?.OsmNode is not long a || link.End?.OsmNode is not long b || a == b) continue;
                if (link.Start.Kind != "node" || link.End.Kind != "node") continue;
                // eine Einbahnstraße nur, wenn man sie bloß sieht (Fahrgasse, die sich 5 m hinter der Straße teilt)
                if (Interchanges.ArcLengthOf(link) >= CollapseMax || link.Runs.Any(x => x.Oneway && x.Role != MappingConfig.VisibleRole)) continue;
                int da = deg.GetValueOrDefault(a), db = deg.GetValueOrDefault(b);
                if (da < 3 || db < 3 || da + db - 2 > 4) continue;
                if (link.Runs.Any(x => x.Highway is "motorway" or "trunk" or "motorway_link" or "trunk_link")) continue;
                var pa = link.Points[0];
                roads.Remove(link);
                foreach (var r in roads)
                {
                    if (r.Start?.Kind == "node" && r.Start.OsmNode == b) { r.Start.OsmNode = a; r.Points[0] = (double[])pa.Clone(); r.LengthM = Interchanges.ArcLengthOf(r); }
                    if (r.End?.Kind == "node" && r.End.OsmNode == b) { r.End.OsmNode = a; r.Points[^1] = (double[])pa.Clone(); r.LengthM = Interchanges.ArcLengthOf(r); }
                }
                n++; again = true;
                break;
            }
        }
        return n;
    }
    /// <summary>So lang (m) muss die Straße zwischen einer Kreuzung und einer Einmündung schmaler Service-Wege sein, damit beide Prefabs passen.</summary>
    public const float SpreadTo = 18.5f; const float SpreadMax = 8f;
    /// <summary>Kurz hinter einer Kreuzung aus vier sichtbaren Service-Wegen mündet noch einer ein: die Einmündung rückt auf der geradeaus
    /// weiterführenden Straße um das fehlende Stück weg. Nach <see cref="CollapseShortLinks"/>.</summary>
    public static int SpreadShortLinks(List<RoadEntry> roads)
    {
        SpreadTees.Clear();
        int n = 0; var at = new Dictionary<long, List<(RoadEntry R, bool Start)>>();
        foreach (var r in roads)
            foreach (bool s in new[] { true, false })
                if ((s ? r.Start : r.End) is { Kind: "node", OsmNode: long id }) (at.TryGetValue(id, out var l) ? l : at[id] = []).Add((r, s));
        static bool Lane(RoadEntry r) => r.Runs.All(x => x.Highway == "service" && x.Role == MappingConfig.VisibleRole);
        static Vector2 Pt(RoadEntry r, int i) => new((float)r.Points[i][0], (float)r.Points[i][2]);
        static Vector2 Away(RoadEntry r, bool s) => Vector2.Normalize(s ? Pt(r, 1) - Pt(r, 0) : Pt(r, r.Points.Count - 2) - Pt(r, r.Points.Count - 1));
        foreach (var link in roads)
            foreach (bool s in new[] { true, false })       // s: dieses Ende ist die Einmündung
            {
                if ((s ? link.Start : link.End)?.OsmNode is not long tee || (s ? link.End : link.Start)?.OsmNode is not long cross) continue;
                if (!at.TryGetValue(tee, out var arms) || arms.Count != 3 || !at.TryGetValue(cross, out var four) || four.Count != 4) continue;
                float gap = SpreadTo - (float)Interchanges.ArcLengthOf(link);
                if (gap is <= 0 or > SpreadMax || !arms.Concat(four).All(a => Lane(a.R)) || arms.Select(a => a.R).Distinct().Count() < 2) continue;
                var others = arms.Where(a => a.R != link).ToList(); if (others.Count != 2) continue;
                var on = others.MinBy(a => Vector2.Dot(Away(a.R, a.Start), Away(link, s))); var side = others.First(a => a != on);
                if (Vector2.Dot(Away(on.R, on.Start), Away(link, s)) > -0.9f) continue;
                int i = on.Start ? 0 : on.R.Points.Count - 1, j = on.Start ? 1 : i - 1; float len = Vector2.Distance(Pt(on.R, i), Pt(on.R, j));
                if (len < gap + 10 || side.R.Points.Count == 2 && Interchanges.ArcLengthOf(side.R) < 20) continue;
                double[] p = [.. on.R.Points[i].Zip(on.R.Points[j], (a, b) => a + (b - a) * gap / len)];
                foreach (var (r, st) in arms) { r.Points[st ? 0 : ^1] = (double[])p.Clone(); r.LengthM = Interchanges.ArcLengthOf(r); }
                SpreadTees.Add(tee); n++;
                // Die übrigen Arme der Kreuzung: Münden sie in die Verlängerung eines Wegs, dann geradeaus – sonst stünde das Prefab dort schräg und der Weg wiche aus
                foreach (var (r, st) in four.Where(a => a.R != link))
                {
                    if ((st ? r.End : r.Start)?.OsmNode is not long end || !at.TryGetValue(end, out var there) || there.Count != 3 || !there.All(a => Lane(a.R))) continue;
                    var u = Away(r, !st); var back = there.Where(a => a.R != r).Select(a => -Away(a.R, a.Start)).MaxBy(q => Vector2.Dot(q, u));
                    if (Vector2.Dot(back, u) is < 0.7f or > 0.99f || Interchanges.ArcLengthOf(r) < 25) continue;
                    int e = st ? r.Points.Count - 1 : 0, k = st ? e : 1; var q = Pt(r, e) + back * 9;
                    r.Points.Insert(k, [q.X, r.Points[e][1], q.Y]);
                    foreach (var x in r.Runs) { if (x.From >= k) x.From++; if (x.To >= k) x.To++; }
                    r.LengthM = Interchanges.ArcLengthOf(r);
                }
            }
        return n;
    }
    /// <summary>Weggerückte Einmündungen: erst nach ihrer Kreuzung setzen, dann schließen sie notfalls direkt an deren Prefab an.</summary>
    public static readonly HashSet<long> SpreadTees = [];
    public static int SidewalksLedIn;
    private static void LeadIn(RoadEntry pc, bool atStart, Vector2 orig)
    {
        var pt = atStart ? pc.Points[0] : pc.Points[^1];
        var e = new Vector2((float)pt[0], (float)pt[2]);
        foreach (var p in AllPlans)
        {
            var th = p.Def.Through.Where(t => t < p.NodePos.Length).Select(t => new Vector2(p.NodePos[t].X, p.NodePos[t].Z)).ToList();
            if (th.Count < 2) continue;
            var c = (th[0] + th[1]) / 2; var td = Vector2.Normalize(th[1] - th[0]); var nr = new Vector2(-td.Y, td.X);
            float off = Vector2.Dot(e - c, nr), se = Vector2.Dot(e - c, td);
            if (MathF.Abs(off) > SidewalkThroughHalf + 2 || MathF.Abs(se) > 30) continue;
            for (int k = 0; k < p.NodePos.Length; k++)
            {
                if (p.Def.Through.Contains((ushort)k)) continue;
                var b = new Vector2(p.NodePos[k].X, p.NodePos[k].Z);
                if (MathF.Sign(Vector2.Dot(b - c, nr)) != MathF.Sign(off) || Vector2.Distance(orig, b) > 12) continue;
                // Achse des Seitenarms (Fußpunkt → Knoten, darüber hinaus die angeschlossene Straße)
                var fa = c + td * Vector2.Dot(b - c, td); var ad = Vector2.Normalize(b - fa);
                float DistAxis(Vector2 x) => MathF.Abs(Vector2.Dot(x - fa, new Vector2(-ad.Y, ad.X)));
                if (DistAxis(e) <= SidewalkArmHalf + 0.5f) continue;
                // von der Schnittstelle in Richtung des OSM-Endes bis an den Rand des Seitenarms
                var dir = orig - e; float L = dir.Length();
                if (L < 1) continue;
                dir /= L;
                float tt = -1;
                for (float t = 0.25f; t <= L; t += 0.25f) if (DistAxis(e + dir * t) <= SidewalkArmHalf + 0.5f) { tt = t; break; }
                if (tt < 1) continue;
                var q = e + dir * tt;
                var np = new double[] { q.X, pt[1], q.Y };
                if (atStart)
                {
                    pc.Points.Insert(0, np);
                    foreach (var x in pc.Runs) { if (x.From > 0) x.From++; x.To++; }
                    pc.Runs[0].From = 0;
                }
                else { pc.Points.Add(np); pc.Runs[^1].To = pc.Points.Count - 1; }
                pc.LengthM = Interchanges.ArcLengthOf(pc);
                SidewalksLedIn++;
                LedIn.Add((pc, atStart));
                return;
            }
        }
    }
    private static List<Plan> AllPlans = [];
    // an einen Seitenarm herangeführte Enden: dort hat die Straße keinen Gehweg, also keine Gehweg-Ecke
    private static readonly HashSet<(RoadEntry, bool)> LedIn = [];
    public static readonly Dictionary<Plan, List<Vector2>> SidewalkEnds = [];
    private static readonly HashSet<RoadEntry> LiftedEnds = [];
    private static readonly HashSet<string> LiftedIds = [];

    /// <summary>Gehweg-Ecken: Für jeden an der Kreuzung endenden eigenen Gehweg die Ecke des Prefabs zwischen den
    /// beiden Armen, in deren Winkel er endet, als Gehweg-Ecke „sw_c“ (prefab_corner, falls das Prefab sie hat).
    /// Welche Ecke zwischen welchen Knoten liegt: <see cref="CornerNodes"/>.</summary>
    private static int SidewalkCorners(Plan p, Prefab pf, Interchanges.PpdSource src)
    {
        if (!SidewalkEnds.TryGetValue(p, out var ends) || pf.PrefabNodes is not { } pn) return 0;
        int n = p.NodePos.Length, set = 0;
        var c = new Vector2(p.NodePos.Average(q => q.X), p.NodePos.Average(q => q.Z));
        float Ang(Vector2 v) => MathF.Atan2(v.Y - c.Y, v.X - c.X);
        foreach (var e in ends)
        {
            float ae = Ang(e);
            // Ecke: Knotenpaar, dessen Winkelbereich (ohne andere Knoten darin) den Gehweg enthält
            for (int k = 0; k < Math.Min(n, pn.Length); k++)
            {
                var (from, to) = CornerNodes(k, n);
                float a0 = Ang(new Vector2(p.NodePos[from].X, p.NodePos[from].Z)), a1 = Ang(new Vector2(p.NodePos[to].X, p.NodePos[to].Z));
                bool Between(float x, float lo, float hi) { float span = Norm(hi - lo), off = Norm(x - lo); return off > 0 && off < span; }
                static float Norm(float a) { while (a < 0) a += 2 * MathF.PI; while (a >= 2 * MathF.PI) a -= 2 * MathF.PI; return a; }
                // Richtung so wählen, dass kein anderer Knoten im Bereich liegt
                bool fwd = !Enumerable.Range(0, n).Where(j => j != from && j != to)
                    .Any(j => Between(Ang(new Vector2(p.NodePos[j].X, p.NodePos[j].Z)), a0, a1));
                bool hit = fwd ? Between(ae, a0, a1) : Between(ae, a1, a0);
                if (!hit) continue;
                if (src.CornerToken(p.Def.Prefab.Unit, k, "sw_c") is not { } tok) break;
                pn[k].Model = tok; pn[k].Look = "ger_1"; pn[k].Variant = src.CornerVariant(tok) ?? "default";
                set++;
                break;
            }
        }
        return set;
    }
    public static int SidewalkCornersSet, RoadSidewalkCorners;

    /// <summary>.ppd-Knoten, zwischen denen die Ecke <paramref name="corner"/> (Liste corner<c>k</c>[] der Prefab-Definition) liegt: k−1 und k. Abzulesen
    /// an den Einmündungen des Grundspiels: Das gerade Randstück gegenüber dem Seitenarm (z. B. sw_a_narrow) steht immer in dieser Liste.</summary>
    internal static (int From, int To) CornerNodes(int corner, int nodes) => ((corner + nodes - 1) % nodes, corner);

    /// <summary>Gehweg am Fahrbahnrand (OSM sidewalk=both/left/right) geht an der Kreuzung weiter: Ecke k, an der ein Arm auf der ihr
    /// zugewandten Seite einen Gehweg hat, wird „sw_a“ (der 3-m-Gehweg der Straßen, im Editor gewählt), falls das Prefab sie hat und dort
    /// nicht schon die Ecke eines eigenen Gehwegs sitzt. Bei der Einmündung ist auch die gerade Seite gegenüber eine Ecke.</summary>
    private static int CornersOfRoadSidewalks(Plan p, Prefab pf, Interchanges.PpdSource src)
    {
        if (!UseRoadSidewalkCorners || pf.PrefabNodes is not { } pn || p.NodePos.Length < 3) return 0;
        int set = 0;
        for (int k = 0; k < Math.Min(p.NodePos.Length, pn.Length); k++)
        {
            if (!string.IsNullOrEmpty(pn[k].Model.ToString()) || !WalkAtCorner(p, k)) continue;
            if (src.CornerToken(p.Def.Prefab.Unit, k, "sw_a") is not { } tok) continue;
            pn[k].Model = tok; pn[k].Look = "ger_1"; pn[k].Variant = src.CornerVariant(tok) ?? "default";
            set++;
        }
        return set;
    }

    /// <summary>Hat an der Ecke <paramref name="k"/> des Prefabs einer der beiden Arme auf der ihr zugewandten Seite einen Gehweg am Fahrbahnrand?</summary>
    internal static bool WalkAtCorner(Plan p, int k)
    {
        int n = p.NodePos.Length; var (a, m) = CornerNodes(k, n);
        var c = new Vector2(p.NodePos.Average(q => q.X), p.NodePos.Average(q => q.Z));
        var ang = p.NodePos.Select(q => MathF.Atan2(q.Z - c.Y, q.X - c.X)).ToArray();
        // im Uhrzeigersinn (x nach rechts, z nach unten) von a nach m, wenn dazwischen kein anderer Knoten liegt
        bool cw = !Enumerable.Range(0, n).Any(j => j != a && j != m && Turn(ang[j] - ang[a]) < Turn(ang[m] - ang[a]));
        return SidewalkAt(p, a, cw) || SidewalkAt(p, m, !cw);
        static float Turn(float a) { while (a < 0) a += 2 * MathF.PI; while (a >= 2 * MathF.PI) a -= 2 * MathF.PI; return a; }
    }
    public static bool UseRoadSidewalkCorners = Environment.GetEnvironmentVariable("OSM2ETS_NO_SW_CORNERS") is null;

    /// <summary>Hat der Arm am .ppd-Knoten <paramref name="node"/> rechts bzw. links (von der Kreuzung weg gesehen) einen Gehweg am
    /// Fahrbahnrand?</summary>
    internal static bool SidewalkAt(Plan p, int node, bool right)
    {
        int arm = Array.IndexOf(p.NodeOf, (ushort)node);
        if (arm < 0 || p.Arms[arm].Road is not { Runs.Count: > 0 } r) return false;
        bool away = StartsAt(r, p.NodePos[node]);
        var side = (away ? r.Runs[0] : r.Runs[^1]).Sidewalk;
        return side == "both" || side == (right == away ? "right" : "left");
    }
    /// <summary>Universal-Einmündungen, die an Armen mit Gehweg selbst einen Gehwegrand bekommen (ungsdw…).</summary>
    internal static bool OwnWalks(Def d) => d == UNTL || d == UNTR || d == TRIGHT || d == T21L || d == T21R || d == B2BT || d == B2BS || d == B2BX;
    public const float SidewalkArmHalf = 5f, SidewalkThroughHalf = 6f;
    /// <summary>Anhebung (m) eines Gehwegs, der über eine Feldweg-Einmündung läuft (OSM2ETS_SIDEWALK_LIFT).</summary>
    public static float SidewalkLift = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_SIDEWALK_LIFT"), System.Globalization.CultureInfo.InvariantCulture, out var swl) ? swl : 0.2f;
    public static int SidewalksLifted, SidewalksExtended;
    public const float SidewalkReach = 15f;

    /// <summary>Konvexe Hülle (gegen den Uhrzeigersinn, Andrew).</summary>
    private static List<Vector2> Hull(List<Vector2> pts)
    {
        var p = pts.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
        if (p.Count < 3) return p;
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var h = new List<Vector2>();
        foreach (var v in p) { while (h.Count >= 2 && Cross(h[^2], h[^1], v) <= 0) h.RemoveAt(h.Count - 1); h.Add(v); }
        int lower = h.Count + 1;
        for (int i = p.Count - 2; i >= 0; i--) { var v = p[i]; while (h.Count >= lower && Cross(h[^2], h[^1], v) <= 0) h.RemoveAt(h.Count - 1); h.Add(v); }
        h.RemoveAt(h.Count - 1);
        return h;
    }

    /// <summary>Größte erlaubte Abweichung eines Arms von der Prefab-Richtung (Grad).</summary>
    public const float MaxDeviation = 40f;

    /// <summary>
    /// Arme, die bis zu so viel (Grad) von der Prefab-Richtung abweichen, werden auf einem
    /// Bogen in die Prefab-Richtung umgelegt (spitzwinklige OSM-Einmündungen, Y-Formen).
    /// Sonst liegen die Fahrbahnen auf den ersten Metern übereinander.
    /// </summary>
    public const float MaxBend = 75f;
    /// <summary>So viel Straße (m) muss zwischen Prefab-Knoten und Brückenanfang bleiben.</summary>
    public const float BridgeLead = 14f;
    public const float MaxBridgeShift = 15f;
    public static int BridgeShifted;

    /// <summary>Brücke bis zu dieser Länge (m) über einen Bach oder Graben, höchstens so weit (m) von einer Kreuzung: Durchlass – die
    /// Straße liegt dort auf dem Boden, der Bach läuft unter ihr durch. Als Brücke schob sie das Kreuzungs-Prefab bis 15 m zur
    /// Seite, die Straßen daran mit. Aus: OSM2ETS_NO_CULVERTS=1.</summary>
    public const float CulvertMax = 15f, CulvertReach = 30f;

    public static int Culverts(List<RoadEntry> roads)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_CULVERTS") == "1") return 0;
        var deg = roads.SelectMany(r => new[] { r.Start, r.End }).Where(e => e is { Kind: "node", OsmNode: not null }).GroupBy(e => e!.OsmNode!.Value).ToDictionary(g => g.Key, g => g.Count());
        int n = 0;
        foreach (var r in roads.Where(r => r.Points.Count > 1 && !MapWriter.IsRail(r)))
            foreach (bool atStart in new[] { true, false })
            {
                if ((atStart ? r.Start : r.End) is not { Kind: "node", OsmNode: long id } || deg.GetValueOrDefault(id) < 3) continue;
                if (DistToBridge(r, atStart) is not (>= 0 and <= CulvertReach)) continue;
                var run = (atStart ? r.Runs : Enumerable.Reverse(r.Runs)).First(x => x.Bridge);
                var pts = r.Points.GetRange(run.From, run.To - run.From + 1).Select(P).ToList();
                if (Enumerable.Range(1, pts.Count - 1).Sum(i => Vector2.Distance(pts[i - 1], pts[i])) > CulvertMax) continue;
                // führt eine Straße oder ein Gleis der Karte darunter hindurch, bleibt sie Brücke
                bool over = roads.Any(o => o != r && Enumerable.Range(1, o.Points.Count - 1).Any(j =>
                    Enumerable.Range(1, pts.Count - 1).Any(i => Cross(pts[i - 1], pts[i], P(o.Points[j - 1]), P(o.Points[j])))));
                if (over) continue;
                run.Bridge = false; run.Layer = 0; n++;
            }
        return n;

        static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            // nur echte Kreuzungen: gemeinsame Endpunkte (die Kreuzung selbst) zählen nicht
            static float Side(Vector2 p, Vector2 q, Vector2 x) => (q.X - p.X) * (x.Y - p.Y) - (q.Y - p.Y) * (x.X - p.X);
            if (Vector2.DistanceSquared(a, c) < 0.25f || Vector2.DistanceSquared(a, d) < 0.25f || Vector2.DistanceSquared(b, c) < 0.25f || Vector2.DistanceSquared(b, d) < 0.25f) return false;
            return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
        }
    }

    /// <summary>Bogenlänge vom Straßenende bis zum ersten Brückenpunkt (−1 ohne Brücke in 60 m).</summary>
    internal static float DistToBridge(RoadEntry r, bool atStart)
    {
        int n = r.Points.Count; float acc = 0;
        for (int k = 0; k < n - 1; k++)
        {
            int i = atStart ? k : n - 1 - k;
            int seg = atStart ? i : i - 1;
            var run = r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To);
            if (run is { Bridge: true }) return acc;
            int j = atStart ? i + 1 : i - 1;
            acc += Vector2.Distance(P(r.Points[i]), P(r.Points[j]));
            if (acc > 60) break;
        }
        return -1;
    }
    /// <summary>Durchgehende Straße gilt als gerade, wenn ihre Arme höchstens so weit (Grad) von
    /// 180° abweichen; nur dann richtet sich das Prefab allein nach ihr (sonst Mittel aller Arme –
    /// eine abknickende Hauptstraße bog sonst die anschließende Brücke über die Autobahn).</summary>
    public const float StraightThroughDeg = 25f;

    /// <summary>Länge des Bogens je nach Abweichung (m); 0 = gerader Einlauf genügt.</summary>
    /// <summary>Größte Abweichung eines Arms von der Prefab-Knotenrichtung (Grad); sonst ohne Prefab.
    /// OSM2ETS_JUNCTION_MAXDEG überschreibt.</summary>
    /// <summary>Ein Service-Weg hat dasselbe schmale Modell, sein Bogen hinter dem Prefab ist etwas weiter (Grad).</summary>
    public const float MaxServiceDeg = 55f;
    public static float MaxArmDeg = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_JUNCTION_MAXDEG"),
        System.Globalization.CultureInfo.InvariantCulture, out var md) ? md : 45f;

    /// <summary>Dasselbe für schmal gebaute Straßen: Ihr Anschlussbogen (<see cref="Driveways.Lead"/>) ist enger.</summary>
    public const float MaxNarrowDeg = 60f;

    public static float BendLength(float deg) => deg < 20 ? 0 : MathF.Min(25 + 1.2f * deg, 110);

    /// <summary>Gerader Einlauf in den Prefab-Knoten (m); kürzer als an Anschlussstellen.</summary>
    public const float Lead = 8f;

    /// <summary>So viel Straße muss hinter dem Prefab-Knoten mindestens übrig bleiben (m).</summary>
    public const float MinTail = 6f;

    public sealed record Arm(RoadEntry Road, Vector2 Away, Vector2? Loop = null);

    /// <summary>Kürzester Rest (m) zwischen zwei Prefabs, die sich wegen ihrer Winkel nicht direkt verbinden lassen.</summary>
    public const float LooseTail = 3f;

    /// <summary>Kürzester Rest (m) eines Arms, dessen anderes Ende frei ist (kein Prefab).</summary>
    public const float MinShortTail = 1.5f;

    private static bool EndsAtPrefab(RoadEntry r, Vector3 anchor)
    {
        var other = StartsAt(r, anchor) ? r.End : r.Start;
        return other?.Kind == "prefab";
    }

    /// <summary>Straßen, deren Richtung wegen Knoten 0 eines Prefabs festliegt (nicht mehr umdrehen).</summary>
    public static readonly HashSet<RoadEntry> Fixed = [];

    /// <summary>Straßenende → bereits vorbereitete Kreuzung und Arm (für direkt verbundene Prefabs).</summary>
    public static readonly Dictionary<RoadEntry, (Plan Plan, int Arm)> PlacedEnds = [];

    /// <summary>Zu kurze Verbindungsstraßen zwischen zwei Kreuzungs-Prefabs; die Prefabs werden direkt verbunden.</summary>
    public static readonly HashSet<RoadEntry> Dropped = [];

    /// <summary>OSM-Knoten mit noch nicht gesetzter Kreuzung (dürfen kurze Arme „übernehmen“).</summary>
    public static readonly HashSet<long> PendingNodes = [];

    public static void Reset() { Fixed.Clear(); PlacedEnds.Clear(); Dropped.Clear(); PendingNodes.Clear(); ShiftedForks.Clear(); ForksShifted = 0; HatchParent.Clear(); Dragged = 0; DraggedOn = 0; HousesAvoided.Clear(); PairFitted.Clear(); KeptOnLine.Clear(); }

    /// <summary>Übergang HATCH11 → Einmündung mit Abbiegespur, an deren gegenüberliegendem Arm er liegt.</summary>
    public static readonly Dictionary<Plan, Plan> HatchParent = [];
    /// <summary>Größtes Gefälle (Anteil), nach dem ein Übergang geneigt wird.</summary>
    public const float MaxTransGrade = 0.10f;
    public static bool UseTransPitch = Environment.GetEnvironmentVariable("OSM2ETS_NO_TRANSPITCH") != "1";

    internal static bool OtherEndPending(RoadEntry r, Vector3 anchor)
    {
        var other = StartsAt(r, anchor) ? r.End : r.Start;
        return other?.Kind == "node" && other.OsmNode is long id && PendingNodes.Contains(id);
    }

    /// <summary>Liegt der Anfang (statt des Endes) der Straße an <paramref name="pos"/>?</summary>
    public static bool StartsAt(RoadEntry r, Vector3 pos) =>
        Vector2.Distance(P(r.Points[0]), new Vector2(pos.X, pos.Z)) < Vector2.Distance(P(r.Points[^1]), new Vector2(pos.X, pos.Z));

    public sealed class Plan
    {
        public required long OsmNode;
        public required Vector3 Anchor;
        public required Def Def;
        public required Arm[] Arms;           // Arms[i] gehört zu Prefab-Knoten NodeOf[i]
        public ushort[] NodeOf = [];
        public float[] Bend = [];
        public ushort Origin;
        public int SnapArm = -1;                // Arm, der direkt an ein anderes Prefab anschließt
        public (Plan Plan, int Arm) SnapTo;                  // ppd-Knoten, der Ursprung des Prefabs wird              // Bogenlänge je Arm (m)
        /// <summary>Arme eines eigenen Prefabs (<see cref="OwnJunctions"/>), die ohne Straße dazwischen am Prefab daneben hängen.</summary>
        public readonly Dictionary<int, (Plan Plan, int Arm)> Direct = [];
        public ushort[]? ForceNodes;           // feste Zuordnung Arm → Knoten (Einbahn-Rollen)
        public bool Near;                      // Richtung der Arme nach den ersten Metern (letzter Versuch)
        public bool Looped;                    // Richtung der Schleifen nach ihrem Anfang (zweiter Versuch)
        public Quaternion Rotation;
        public Vector3 Position;               // Lage von Knoten 0 (für Prefab.Add)
        public Vector3[] NodePos = [];
        public Vector3[] Inward = [];
        public Interchanges.PrefabDef? SnapTrans; // Übergang Schotter → Asphalt zwischen SnapTo und diesem Prefab
        public Prefab? Placed;
        public float Grade;                    // Neigung eines Übergangs längs (Anteil, 0 = eben)
        /// <summary>Gefälle der Prefab-Ebene (Rastplatz, <see cref="RestAreas.PlaneOf"/>), sonst null.</summary>
        public Vector2 Slope;
        /// <summary>Feldwegkreuzung: nur Feld- und Service-Wege, mindestens ein Feldweg (<see cref="PrefabParts"/>).</summary>
        public bool TrackOnly;
        /// <summary>Nur Feld- und Service-Wege: Variante ohne Fahrbahnmarkierung, wenn das Modell sie hat (<see cref="Plain"/>).</summary>
        public bool NoLines;
        /// <summary>Bahnübergang: crossing:barrier aus OSM.</summary>
        public string? Barrier { get; init; }
        public Vector3 Displace;               // Prefab-Mitte gegenüber dem OSM-Knoten verschoben (waagrecht)
    }

    public static List<Plan> Find(List<RoadEntry> roads, Func<RoadEntry, bool, string> roadTypeAt, List<string> warnings)
    {
        Skip21.Clear(); BypassDrops.Clear();
        AllRoads = roads;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var atStart in new[] { true, false })
            {
                var info = atStart ? r.Start : r.End;
                if (info?.Kind == "node" && info.OsmNode is long id)
                {
                    if (!ends.TryGetValue(id, out var l)) ends[id] = l = [];
                    l.Add((r, atStart));
                }
            }

        // Feldweg an einer schmal gebauten Straße: kleine Einmündung mit Übergang wie an einem Service-Weg – das Feldweg-Prefab hat Arme in
        // Landstraßenbreite, davor und dahinter spränge die Breite
        if (UseMinim && UseGravelT)
            foreach (var (node, l) in ends)
                if (FieldTees.Contains(node) && l.Count == 3 && l.Count(e => IsDirtTrack(RunAt(e.R, e.AtStart))) == 1 && l.All(e => IsDirtTrack(RunAt(e.R, e.AtStart)) || roadTypeAt(e.R, e.AtStart) == "ger4"))
                    DirtSides.Add(node);

        if (Environment.GetEnvironmentVariable("OSM2ETS_NODEDBG") is not null)
            foreach (var (node, l) in ends)
                if (l.Count > 2)
                    Console.Error.WriteLine($"JEND {node} {(l[0].AtStart ? l[0].R.Points[0] : l[0].R.Points[^1])[0]:0} {(l[0].AtStart ? l[0].R.Points[0] : l[0].R.Points[^1])[2]:0} " + string.Join(" ", l.Select(e => AwayWithin(e.R, e.AtStart, 12) is var aw ? $"{RunAt(e.R, e.AtStart).Highway}:{roadTypeAt(e.R, e.AtStart)}:{(MathF.Atan2(aw.X, -aw.Y) * 180 / MathF.PI + 360) % 360:0}:{Interchanges.ArcLengthOf(e.R):0}:{e.R.Id}" : "")));
        var plans = new List<Plan>();
        foreach (var (node, list) in ends)
        {
            if (TwinMerge.PlanAt(node, list) is { } twin) { plans.Add(twin); continue; }     // vierspurig ↔ zwei Richtungsfahrbahnen oder zweispurig
            if (list.Count is not (3 or 4)) continue;
            var runs = list.Select(e => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).ToList();
            if (runs.Any(x => x.Highway is "motorway" or "trunk" && x.Oneway)) continue; // Autobahnknoten
            if (RestAreas.PlanAt(node, list) is { } rest) { plans.Add(rest); continue; }   // Rastplatz
            if (OneWayForks.PlanAt(node, list) is { } fork) { plans.Add(fork); continue; }   // mehrspurige Einbahnstraßen
            if (SmallRounds.PlanAt(node, list) is { } round) { plans.Add(round); continue; }
            if (TurnRules.PlanAt(node, list, roads) is { } oneWayTee) { plans.Add(oneWayTee); continue; }   // Einbahnstraße mit Abbiege-Relation
            if (OwnJunctions.PlanAt(node, list) is { } kept) { plans.Add(kept); continue; }   // Feldweg-Einmündung nach ihrem Verlauf
            bool gravelFork = GravelForks.Contains(node);
            if (runs.Any(IsMinorWay) && !gravelFork) continue;   // Feld-/Fußwege usw.: kein Kreuzungs-Prefab
            if (runs.Any(x => x.Highway == MapWriter.RailClass)) continue;   // Gleise: Weichen noch ohne Prefab
            if (list.Any(e => e.R.Closed)) continue;
            int oneway = runs.Count(x => x.Oneway);
            // Einbahnstraße nur in Sichtweite, die geradeaus durchläuft, mit einem Seitenweg: eine gewöhnliche Einmündung, keine Teilung der Fahrbahn
            bool sightOneway = oneway == 2 && list.Count == 3 && list.All(e => e.R.Role == MappingConfig.VisibleRole)
                && list.Where((_, i) => runs[i].Oneway).Select(e => AwayWithin(e.R, e.AtStart, SmallAway)).ToArray() is var ow && Vector2.Dot(ow[0], ow[1]) < -0.8f;
            if (sightOneway) oneway = 0;
            if (list.Count == 3 && oneway == 2)
            {
                int two = runs.FindIndex(x => !x.Oneway);
                int inc = Enumerable.Range(0, 3).FirstOrDefault(i => i != two && !list[i].AtStart, -1);   // endet hier = fährt hinein
                int outg = Enumerable.Range(0, 3).FirstOrDefault(i => i != two && list[i].AtStart, -1);
                bool twoWayNarrow = runs[two].Lanes is null or <= 2;
                if (inc >= 0 && outg >= 0 && twoWayNarrow
                    && runs[inc].Lanes is null or 1 && runs[outg].Lanes is null or 1)
                {
                    var fa = list.Select(e => new Arm(e.R, Away(e.R, e.AtStart))).ToArray();
                    if (fa.All(a => a.Away.LengthSquared() > 0.5f))
                    {
                        var anc = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                        plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = SPLIT2,
                                             Arms = [fa[inc], fa[outg], fa[two]], ForceNodes = [1, 2, 0] });
                        continue;
                    }
                }
            }
            if (list.Count == 3 && oneway == 3 && runs.All(x => x.Lanes is null or 1))
            {
                // Gabelung: ein Stamm, zwei Äste
                int incoming = list.Count(e => !e.AtStart);
                if (incoming is 1 or 2)
                {
                    bool split = incoming == 1;
                    int stem = list.FindIndex(e => split ? !e.AtStart : e.AtStart);
                    var fa = list.Select(e => new Arm(e.R, Away(e.R, e.AtStart))).ToArray();
                    if (fa.Any(a => a.Away.LengthSquared() < 0.5f)) continue;
                    var ord = Enumerable.Range(0, 3).Where(i => i != stem).Append(stem).ToList();
                    var anc = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                    plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = split ? FSPLIT : FJOIN,
                                         Arms = ord.Select(i => fa[i]).ToArray() });
                }
                continue;
            }
            if (UseSlipJoints && list.Count == 3 && oneway == 1)
            {
                int si = runs.FindIndex(x => x.Oneway);
                var slip = list[si].R;
                if (slip.Runs.All(x => x.Oneway && x.Lanes is null or 1))
                {
                    var jp = SlipPlan(roads, slip, node, list[si].AtStart, true);
                    if (jp is not null) { plans.Add(jp); continue; }
                }
            }
            if (oneway > list.Count - 2) continue;  // Rampengabelung o. Ä.

            // kleine Prefabs an Schotterwegen (Arme unter 10 m): Richtung der ersten Meter, sonst machen kurvige Wege daneben ein S
            bool near = gravelFork || DirtSides.Contains(node) || DirtCrossings.Contains(node) || NearTees.Contains(node);
            var arms = list.Select(e => new Arm(e.R, near ? AwayWithin(e.R, e.AtStart, SmallAway) : Laybys.Contains(e.R) ? AwayWithin(e.R, e.AtStart, LaybyRound) : Away(e.R, e.AtStart), LoopAway(e.R, e.AtStart))).ToArray();
            if (arms.Any(a => a.Away.LengthSquared() < 0.5f)) continue;
            // durchgehendes Paar: zweispurig in beide Richtungen, möglichst gegenüberliegend
            (int A, int B) best = (-1, -1);
            float bestDot = 1;
            int bestRank = -1;
            // unter den fast gegenüberliegenden Paaren (≥ 150°) das der wichtigsten Straßen, dann das geradeste;
            // stärker geknickt passt der Arm nicht mehr ans Prefab (höchstens MaxArmDeg)
            float lim = -MathF.Cos(30 * MathF.PI / 180);
            for (int i = 0; i < arms.Length; i++)
                for (int j = i + 1; j < arms.Length; j++)
                {
                    if (!sightOneway && (runs[i].Oneway || runs[j].Oneway) || sightOneway && !(runs[i].Oneway && runs[j].Oneway)) continue;
                    float d = Vector2.Dot(arms[i].Away, arms[j].Away);
                    int rk = d <= lim ? Math.Min(RunRank(runs[i]), RunRank(runs[j])) : -1;
                    // kleine Kreuzung mit Schotterweg: durchgehend ist das befestigte Paar, auch wenn das andere gerader liegt
                    if (rk > 0 && DirtCrossings.Contains(node) && (IsDirtTrack(runs[i]) || IsDirtTrack(runs[j]))) rk = 0;
                    if (rk > bestRank || rk == bestRank && d < bestDot) { bestDot = d; best = (i, j); bestRank = rk; }
                }
            // Drei schmale Straßen (kleines Prefab): Zeigen die ersten Meter klar ein anderes gegenüberliegendes Paar als die Richtung
            // über 40 m (Straßen, die gleich hinter der Einmündung abbiegen), gelten sie; an Gabelungen von Zufahrten nur, wenn es sonst
            // kein gegenüberliegendes Paar gäbe oder die Zufahrt sonst als Fortsetzung einer Straße gälte, von der sie abzweigt
            bool aside = list.Count(e => Driveways.Is(e.R)) == 1 && best.A >= 0 && (Driveways.Is(list[best.A].R) || Driveways.Is(list[best.B].R));
            if (UseSmallAway && !near && (node > 0 || aside || bestDot > -MathF.Cos(60 * MathF.PI / 180)) && arms.Length == 3 && best.A >= 0 && list.All(e => roadTypeAt(e.R, e.AtStart) == "ger4" && !RunAt(e.R, e.AtStart).Oneway))
            {
                var dir = list.Select(e => Vector2.Normalize(PointAlong(e.R, e.AtStart, SmallArm) - PointAlong(e.R, e.AtStart, 0))).ToArray();
                float D((int A, int B) q) => Vector2.Dot(dir[q.A], dir[q.B]);
                var pair = new[] { (A: 0, B: 1), (A: 0, B: 2), (A: 1, B: 2) }.MinBy(D);
                if (pair != best && D(pair) < D(best) - 0.15f || bestDot > -MathF.Cos(60 * MathF.PI / 180) && D(pair) <= -MathF.Cos(60 * MathF.PI / 180))
                {
                    (best, bestDot) = (pair, D(pair)); SmallNodes.Add(node);
                    arms = arms.Select((a, i) => a with { Away = dir[i] }).ToArray();
                }
            }
            // Schotterweg seitlich an einer schmalen Straße: durchgehend ist die Straße
            if (DirtSides.Contains(node) && runs.FindIndex(IsDirtTrack) is >= 0 and int gi && list.Count == 3)
            {
                best = gi == 0 ? (1, 2) : gi == 1 ? (0, 2) : (0, 1);
                bestDot = Vector2.Dot(arms[best.A].Away, arms[best.B].Away);
            }
            // Schotterweg setzt eine Straße geradeaus fort, die andere biegt ab und läuft bald neben ihm her: Nach ihrer Richtung über 40 m wäre sie die
            // Fortsetzung, und der Schotterweg ginge spitz neben ihr ab. Es zählen die ersten Meter
            if (DirtThrough.Contains(node) && list.Count == 3 && runs.FindIndex(IsDirtTrack) is >= 0 and int dg && best.A != dg && best.B != dg)
            {
                arms = [.. list.Select(e => new Arm(e.R, AwayWithin(e.R, e.AtStart, 12)))];
                best = (dg, Enumerable.Range(0, 3).Where(i => i != dg).MinBy(i => Vector2.Dot(arms[i].Away, arms[dg].Away))); bestDot = Vector2.Dot(arms[best.A].Away, arms[best.B].Away);
            }
            // drei Schotterwege und ein befestigter: durchgehend ist der befestigte mit dem Schotterweg gegenüber
            if (list.Count == 4 && OnePavedNodes.Contains(node) && runs.FindIndex(x => !IsDirtTrack(x)) is >= 0 and int pv)
            {
                best = (pv, Enumerable.Range(0, 4).Where(i => i != pv).MinBy(i => Vector2.Dot(arms[i].Away, arms[pv].Away)));
                bestDot = Vector2.Dot(arms[best.A].Away, arms[best.B].Away);
            }
            if (best.A < 0 || bestDot > -MathF.Cos(60 * MathF.PI / 180))
            {
                warnings.Add($"Knoten {node}: Kreuzung ohne gegenüberliegende Arme – kein Prefab");
                continue;
            }
            bool r2 = roadTypeAt(list[best.A].R, list[best.A].AtStart) == "ger29"
                   && roadTypeAt(list[best.B].R, list[best.B].AtStart) == "ger29";
            // vierspurig: die kleine Einmündung, wo die große keinen Platz hat, und für Zufahrten (deren Arm reichte 40 m weit)
            var def = list.Count == 3 ? (r2 ? TwinMerge.Tight.Contains(node) || runs[3 - best.A - best.B].Highway == "service" ? TwinMerge.Short : TR2 : TR1) : (r2 ? XR2 : XR1);
            if (def == XR1 && UseDirtCross && Enumerable.Range(0, 4).Where(i => i != best.A && i != best.B)
                    .All(i => runs[i].Highway is "service" or "track" || list[i].R.Id.StartsWith("depot"))) def = XDIRT;
            bool Minim(int i) => roadTypeAt(list[i].R, list[i].AtStart) is "ger4" or "ger5";   // minim, einspurige Einbahn (Drive-in)
            if (UseMinim && def == XDIRT && Enumerable.Range(0, 4).Where(i => i != best.A && i != best.B).All(i => Minim(i) || IsDirtTrack(runs[i])))   // asphaltierter Feldweg (ger3): XDIRT, dessen Seitenarme passen in der Breite
                def = Minim(best.A) && Minim(best.B) ? XMM : XMINIM;
            else if (UseMinim && def == XR1 && Enumerable.Range(0, 4).All(Minim)) def = XMM;
            // schmale Straße gegenüber einem Schotterweg: Der bekommt seinen Übergang auch am kleinen Prefab
            else if (UseMinim && def == XR1 && Enumerable.Range(0, 4).Where(i => i != best.A && i != best.B).All(i => Minim(i) || IsDirtTrack(runs[i]))) def = Minim(best.A) && Minim(best.B) ? XMM : XMINIM;
            if (list.Count == 4 && OnePavedNodes.Contains(node)) def = Enumerable.Range(0, 4).Any(i => !IsDirtTrack(runs[i]) && Minim(i)) ? XMM : XMINIM;   // Arm so breit wie der befestigte Weg
            if (def == TR1 && UseEnterT)
            {
                int side = 3 - best.A - best.B;
                // ger3 (asphaltierter Feldweg) ist das Straßenmodell zu diesem Arm („ger road 1 enter“)
                if (runs[side].Highway == "service" || list[side].R.Id.StartsWith("depot") || UseGravelT && roadTypeAt(list[side].R, list[side].AtStart) == "ger3") def = TENTER;
                if (UseMinim && Minim(side)) def = Minim(best.A) && Minim(best.B) ? TMM : TMINIM;
                if (Environment.GetEnvironmentVariable("OSM2ETS_ENTERDBG") == "1") Console.Error.WriteLine($"ENTERDBG {node} side {runs[side].Highway} {list[side].R.Id} thru {runs[best.A].Highway}/{runs[best.B].Highway} -> {def.Prefab.Unit}");
            }
            // Feldweg-Einmündung als eigenes T-Prefab (OSM2ETS_FIELD_T=fr): fr_r1_x_ger_r1_minim_dirt_t
            if (OnePavedNodes.Contains(node) && list.Count == 3)
            {
                // ein befestigter, zwei Schotterwege: Der befestigte bestimmt die Breite der Arme (ger4 schmal, sonst wie eine Landstraße)
                best = StraightPair(arms.Select(a => a.Away).ToArray()); int pi = runs.FindIndex(x => !IsDirtTrack(x));
                def = Minim(pi) ? TMM : pi == best.A || pi == best.B ? TMINIM : TENTER;
            }
            else if (DirtThrough.Contains(node) && list.Count == 3)
            {
                // ist auch die befestigte Straße, die der Schotterweg fortsetzt, schmal, sind es alle Arme (sonst eine Fläche in Landstraßenbreite dazwischen)
                int side = 3 - best.A - best.B, paved = IsDirtTrack(runs[best.A]) ? best.B : best.A;
                def = !Minim(side) ? TENTER : Minim(paved) ? TMM : TMINIM;
            }
            else if (gravelFork) def = list.Count == 4 ? GravelX : GravelT;
            else if (list.Count == 3 && !r2 && FieldT is not null && list.Any(e => FieldArmAt(e.R, e.AtStart)))
                def = DirtSides.Contains(node) && Minim(best.A) && Minim(best.B) ? TMM : FieldT;
            if (UnTNodes.Contains(node) && list.Count == 3)
            {
                int wide = Enumerable.Range(0, 3).FirstOrDefault(i => Class21(runs[i]) == 2, -1);
                int plain = wide == best.A ? best.B : wide == best.B ? best.A : -1;
                if (wide >= 0 && plain >= 0)
                {
                    int side = 3 - wide - plain;
                    if (T12Nodes.Contains(node) && runs[side].Highway == "service") WidenSide(list[side].R);
                    var h = -arms[plain].Away;                        // Fahrt vom Landstraßenarm durch die Einmündung
                    bool left = Vector2.Dot(arms[side].Away, new Vector2(h.Y, -h.X)) > 0;
                    var anc = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                    plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = left ? UNTL : UNTR,
                                         Arms = [arms[plain], arms[wide], arms[side]], ForceNodes = left ? [0, 2, 1] : [0, 1, 2] });
                    continue;
                }
            }
            if (UseTurnCross && list.Count == 4 && Enumerable.Range(0, 4).All(i => TurnArm(runs[i], list[i].AtStart)))
                def = XTURN4;
            else if (UseTurnCross && list.Count == 4 && Enumerable.Range(0, 4).All(i => i == best.A || i == best.B ? TurnArm(runs[i], list[i].AtStart) : PlainArm(runs[i])))
                def = XTURN2;
            if (UseTurnT && list.Count == 3)
            {
                int side = 3 - best.A - best.B;
                int turn = -1, plain = -1;
                if (TurnArm(runs[best.A], list[best.A].AtStart) && PlainArm(runs[best.B])) (turn, plain) = (best.A, best.B);
                else if (TurnArm(runs[best.B], list[best.B].AtStart) && PlainArm(runs[best.A])) (turn, plain) = (best.B, best.A);
                if (turn >= 0 && PlainArm(runs[side]))
                {
                    var h = -arms[turn].Away;                       // Fahrtrichtung auf dem Abbiegearm zum Knoten
                    var left = new Vector2(h.Y, -h.X);               // x Ost, z Süd
                    if (Vector2.Dot(arms[side].Away, left) > 0.3f)
                    {
                        var anc = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                        plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = TTURN,
                                             Arms = [arms[turn], arms[plain], arms[side]], ForceNodes = [0, 2, 1] });
                        continue;
                    }
                    if (RightTurns.Contains(node) && Vector2.Dot(arms[side].Away, left) < -0.3f)
                    {
                        plans.Add(new Plan { OsmNode = node, Anchor = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]), Def = TRIGHT,
                                             Arms = [arms[turn], arms[plain], arms[side]], ForceNodes = [2, 0, 1] });
                        continue;
                    }
                }
            }
            // Einmündung in eine durchgehende 2+1-Straße
            if (UseT21 && list.Count == 3 && Class21(runs[best.A]) == 2 && Class21(runs[best.B]) == 2)
            {
                int side = 3 - best.A - best.B;
                int into = TurnArm(runs[best.A], list[best.A].AtStart) ? best.A : TurnArm(runs[best.B], list[best.B].AtStart) ? best.B : -1;
                int other = into < 0 ? -1 : best.A + best.B - into;
                if (into >= 0 && !TurnArm(runs[other], list[other].AtStart) && !runs[side].Oneway)
                {
                    var h = -arms[into].Away;
                    bool left = Vector2.Dot(arms[side].Away, new Vector2(h.Y, -h.X)) > 0;
                    var anc = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                    if (runs[side].Highway == "service") WidenSide(list[side].R);
                    plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = left ? T21L : T21R,
                                         Arms = [arms[into], arms[other], arms[side]], ForceNodes = left ? [0, 2, 1] : [0, 1, 2] });
                    continue;
                }
            }
            // 2+1-Arme passen nicht an die schmalen Landstraßen-Prefabs (1+1): dort kein Prefab – die
            // Zweirichtungsstraßen laufen direkt durch, der übrige Arm zweigt daneben ab
            if (def != XTURN4 && def != XTURN2 && Enumerable.Range(0, list.Count).Any(i => roadTypeAt(list[i].R, list[i].AtStart) is "ger24" or "ger25"))
            {
                warnings.Add($"Info: Knoten {node}: 2+1-Straße an der Kreuzung – kein passendes Prefab, Straßen ohne Prefab verbunden");
                Skip21[node] = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
                continue;
            }
            var anchor = MapWriter.ToVector(list[0].AtStart ? list[0].R.Points[0] : list[0].R.Points[^1]);
            // Arme so ordnen: durchgehend A, durchgehend B, dann die übrigen
            var order = new List<int> { best.A, best.B };
            order.AddRange(Enumerable.Range(0, arms.Length).Where(i => i != best.A && i != best.B));
            plans.Add(new Plan { OsmNode = node, Anchor = anchor, Def = def, Arms = order.Select(i => arms[i]).ToArray(),
                                 TrackOnly = runs.All(x => x.Highway is "track" or "service") && runs.Any(x => x.Highway == "track"),
                                 NoLines = runs.All(Unmarked) });
        }
        // Freie Rechtsabbieger an 2+1-Kreuzungen: einspurige Einbahnstraße, beide Enden an Knoten ohne
        // passendes Prefab (2+1) und nahe derselben Abbiegespur-Kreuzung – ETS2 hat kein Prefab, um sie
        // anzuschließen; die Kreuzung bietet das Abbiegen selbst. Die Rampe entfällt.
        var crosses = plans.Where(x => x.Def == XTURN4).Select(x => x.Anchor).ToList();
        foreach (var r in roads)
        {
            if (r.Closed || !r.Runs.All(x => x.Oneway && x.Lanes is null or 1)) continue;
            if (r.Start?.OsmNode is not long a || r.End?.OsmNode is not long b) continue;
            if (!Skip21.TryGetValue(a, out var pa) || !Skip21.TryGetValue(b, out var pb)) continue;
            if (!crosses.Any(c => Vector3.Distance(c, pa) < BypassReach && Vector3.Distance(c, pb) < BypassReach)) continue;
            BypassDrops.Add(r);
            warnings.Add($"Info: freier Rechtsabbieger {r.Id} an der 2+1-Kreuzung weggelassen (kein Prefab zum Anschließen)");
        }
        // Einfädelspur des weggelassenen Rechtsabbiegers entfällt mit: an seinem Endknoten die Straße, die
        // seine Richtung fortsetzt, verliert in Fahrtrichtung eine Spur (über ihre Läufe, solange ≥ 2)
        foreach (var r in BypassDrops)
        {
            long node = r.End!.OsmNode!.Value;
            var arrive = Away(r, false) * -1;
            RoadEntry? best = null; bool bestStart = false; float bestDot = 0.5f;
            foreach (var o in roads)
            {
                if (o == r || BypassDrops.Contains(o)) continue;
                foreach (var st in new[] { true, false })
                {
                    if ((st ? o.Start : o.End)?.OsmNode != node) continue;
                    var aw = Away(o, st);
                    if (aw.LengthSquared() < 0.5f) continue;
                    float dot = Vector2.Dot(Vector2.Normalize(aw), Vector2.Normalize(arrive));
                    if (dot > bestDot) { bestDot = dot; best = o; bestStart = st; }
                }
            }
            if (best is null) continue;
            var seq = bestStart ? best.Runs : Enumerable.Reverse(best.Runs).ToList();
            int n = 0;
            foreach (var x in seq)
            {
                int? dir = bestStart ? x.LanesForward : x.LanesBackward;
                if (x.Oneway) { if (x.Lanes is not >= 2) break; x.Lanes--; n++; continue; }
                if (dir is not >= 2) break;
                if (bestStart) x.LanesForward--; else x.LanesBackward--;
                if (x.Lanes is int l) x.Lanes = l - 1;
                n++;
            }
            if (n > 0) warnings.Add($"Info: Einfädelspur von {r.Id} auf {best.Id} entfällt ({n} Abschnitte)");
        }
        // Test: Rechtsabbieger mit Universal-Gabelungen anschließen, wenn beide Enden passen
        if (UseUnSlip)
            foreach (var r in roads)
            {
                if (r.Closed || !r.Runs.All(x => x.Oneway && x.Lanes is null or 1)) continue;
                if (r.Start?.OsmNode is not long a || r.End?.OsmNode is not long b) continue;
                if (!Skip21.ContainsKey(a) || !Skip21.ContainsKey(b)) continue;
                var pd = SlipPlan(roads, r, a, true, false);
                var pm = SlipPlan(roads, r, b, false, false);
                if (pd is null || pm is null) { warnings.Add($"Info: Rechtsabbieger {r.Id}: Universal-Gabelung passt nicht (Abzweig {(pd is null ? "nein" : "ja")}, Einfädeln {(pm is null ? "nein" : "ja")})"); continue; }
                BypassDrops.Remove(r);
                plans.Add(pd); plans.Add(pm);
                warnings.Add($"Info: Rechtsabbieger {r.Id} mit Universal-Gabelungen angeschlossen (Test)");
            }
        // Übergänge 2+1 ↔ Landstraße an Knoten mit genau zwei Straßen – erst hier, weil das Entfernen von
        // Einfädelspuren oben die Spurzahlen noch ändert; Wechsel mitten in einem Stück vorher teilen
        if (UseLaneChange21)
        {
            SplitLaneChanges21(roads);
            JoinPlainSplits21(roads);
            var ends2 = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (ends2.TryGetValue(id, out var l2) ? l2 : ends2[id] = []).Add((r, st));
            foreach (var (node, list) in ends2)
            {
                if (list.Count == 2 && list.All(e => !e.R.Closed) && !PendingFork21.Any(f => f.Node == node) && !Plain21.Contains(node))
                {
                    var rr = list.Select(e => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).ToList();
                    int c0 = Class21(rr[0]), c1 = Class21(rr[1]);
                    if (c0 != 0 && c1 != 0 && c0 != c1)
                    {
                        int w = c0 == 2 ? 0 : 1;
                        var (wr, wStart) = list[w]; var x = rr[w];
                        int? away = wStart ? x.LanesForward : x.LanesBackward;
                        var aw = new Arm(wr, Away(wr, wStart)); var an = new Arm(list[1 - w].R, Away(list[1 - w].R, list[1 - w].AtStart));
                        if (aw.Away.LengthSquared() > 0.5f && an.Away.LengthSquared() > 0.5f
                            && Vector2.Dot(Vector2.Normalize(aw.Away), Vector2.Normalize(an.Away)) < -0.85f   // gerade durch (Prefab ist gerade)
                            && list.All(e => DistToBridge(e.R, e.AtStart) is < 0 or > 40))   // nicht an einem Brückenende
                        {
                            var nr = list[1 - w];
                            var anc = MapWriter.ToVector(nr.AtStart ? nr.R.Points[0] : nr.R.Points[^1]);   // Landstraße liegt auf der OSM-Linie
                            plans.Add(Side50Nodes.Contains(node) ? new Plan { OsmNode = node, Anchor = anc, Def = away >= 2 ? WID50 : NAR50, Arms = [aw, an], ForceNodes = [1, 0] }
                                           : new Plan { OsmNode = node, Anchor = anc, Def = away >= 2 ? FORK21 : DROP21, Arms = [aw, an], ForceNodes = [0, 1] });
                        }
                    }
                }
            }
        }
        // Übergänge 2+1 → Landstraße an den künstlichen Knoten aus PrepareFork21
        foreach (var (node, wide, narrow) in PendingFork21)
        {
            if (!roads.Contains(wide) || !roads.Contains(narrow)) continue;
            bool wStart = wide.Start?.OsmNode == node, nStart = narrow.Start?.OsmNode == node;
            var aw = new Arm(wide, Away(wide, wStart));
            var an = new Arm(narrow, Away(narrow, nStart));
            if (aw.Away.LengthSquared() < 0.5f || an.Away.LengthSquared() < 0.5f) continue;
            var anc = MapWriter.ToVector(nStart ? narrow.Points[0] : narrow.Points[^1]);   // Landstraße liegt auf der OSM-Linie
            plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = FORK21, Arms = [aw, an], ForceNodes = [0, 1] });
        }
        foreach (var p in plans.Where(q => q.Def == TTURN).ToList()) HatchedPlainArm(p, roads, plans, warnings);
        foreach (var (node, a0, a1) in PendingGasR)
        {
            if (!roads.Contains(a0) || !roads.Contains(a1)) continue;
            bool s0 = a0.Start?.OsmNode == node, s1 = a1.Start?.OsmNode == node;
            var anc = MapWriter.ToVector(s1 ? a1.Points[0] : a1.Points[^1]);
            plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = GASR, Arms = [new Arm(a0, Away(a0, s0)), new Arm(a1, Away(a1, s1))], ForceNodes = [0, 1] });
        }
        foreach (var (node, acc) in PendingGasB)
        {
            if (!roads.Contains(acc)) continue;
            var anc = MapWriter.ToVector(acc.Points[^1]);
            plans.Add(new Plan { OsmNode = node, Anchor = anc, Def = GASB, Arms = [new Arm(acc, Away(acc, false))], ForceNodes = [0] });
        }
        // Firmen-Depots: ein Arm (die Zufahrt) am Eingangsknoten, Depot geradeaus dahinter
        foreach (var d in DepotPlans)
        {
            if (d.Access is not { } acc || !roads.Contains(acc)) continue;
            bool st = acc.Start?.OsmNode == d.Node;
            var anc = MapWriter.ToVector(st ? acc.Points[0] : acc.Points[^1]);
            if (d.Access2 is { } acc2 && roads.Contains(acc2) && d.Def.Second is ushort sec)
            {
                plans.Add(new Plan { OsmNode = d.Node, Anchor = anc, Def = d.Def.JDef, Arms = [new Arm(acc, Away(acc, st)), new Arm(acc2, Away(acc2, false))],
                                     ForceNodes = [d.Def.Entrance, sec] });
            }
            else
                plans.Add(new Plan { OsmNode = d.Node, Anchor = anc, Def = d.Def.JDef, Arms = [new Arm(acc, Away(acc, st))], ForceNodes = [d.Def.Entrance] });
        }
        PlanBack2Back(plans, warnings);
        plans.AddRange(RestAreas.TransitionPlans(roads));
        return plans;
    }

    /// <summary>Wege ohne Lkw-Verkehr (nur L5): track, Fuß-/Rad-/Reitwege, Parkplatzgassen …</summary>
    public static bool IsMinorWay(RunEntry r) => !r.FieldArm && (
        IsDirtTrack(r) || r.Highway is "path" or "footway" or "cycleway" or "bridleway" or "pedestrian" or "steps"
        || (r.Highway == "service" && r.Service is "parking_aisle" or "driveway" or "emergency_access"));

    /// <summary>Feldwege, die als Seitenarm einer T-Einmündung angeschlossen werden (gelten nicht als Nebenweg).</summary>
    public static readonly HashSet<RunEntry> FieldRuns = [];
    /// <summary>Knoten ihrer Einmündungen (<see cref="PrepareFieldTees"/>).</summary>
    public static readonly HashSet<long> FieldTees = [];
    /// <summary>Straßen dieser Feldwege; ihr Kopf am Prefab bekommt den Übergang Schotter → Landstraße.</summary>
    public static readonly HashSet<RoadEntry> FieldArms = [];
    /// <summary>Übergang breiter Schotterweg → Landstraße (ger_road_dirt_x_r1_end, 10 m, Knoten 1 = Landstraßenseite).</summary>
    /// Schmale Variante (OSM2ETS_FIELD_NARROW=1): ger_r1_dirt_x_r1_end (2y01o, Variante gravel), gleiche Knotenlage.
    public static readonly Interchanges.PrefabDef FieldTrans = Environment.GetEnvironmentVariable("OSM2ETS_FIELD_NARROW") == "1"
        ? new("2y01o", "/prefab2/fork_temp/ger/ger_r1_dirt_x_r1_end.ppd", "gravel", "ger_1")
        : new("ger_2i03k", "/prefab2/fork_temp/ger/ger_road_dirt_x_r1_end.ppd", "blke_1", "ger_1");
    public const float FieldTransLength = 10f;
    /// <summary>Übergang Feldweg → Landstraße an einem Kreuzungs-Prefab ohne eigenen Feldweg-Arm (versetzte Kreuzung):
    /// „ger r1 dirt x r1 end“ (2y01o, Variante gravel), gleiche Knotenlage wie ger_road_dirt_x_r1_end.
    /// v379: blkw_road_dirt_x_r1_end_tmpl (blkw_1404k, Kategorie dlc_balkan_w).</summary>
    public static readonly Interchanges.PrefabDef CrossTrans = new("2y01o", "/prefab2/fork_temp/ger/ger_r1_dirt_x_r1_end.ppd", "dirt", "ger_1");
    /// <summary>Übergang Feldweg → minim-Arm (mod_ger_46 u. ä.): „ger r1 minim dirt x r1 minim end“ (ch_4202a), 5 m.</summary>
    public static readonly Interchanges.PrefabDef CrossTransMinim = new("ch_4202a", "/prefab2/fork_temp/ger/ger_r1_dirt_x_minim_end.ppd", "dirt", "ger_1");
    /// <summary>Übergang breiter Kreuzungsarm → schmale Straße (ger4): „ger fork r1 narrow x r1 minim tmpl“, 20 m,
    /// Knoten 1 = breite Seite (10,5 m), Knoten 0 = schmale (4,8 m).</summary>
    public static readonly Interchanges.PrefabDef MinimTrans = new("ch_4203b", "/prefab2/fork_temp/ger/ger_fork_r1_narrow_x_r1_minim_tmpl.ppd", "default", "ger_1");
    public const float MinimTransLength = 20f;
    /// <summary>Straße ohne Fahrbahnmarkierung?</summary>
    public static bool Unmarked(RunEntry x) => x.Highway is "track" or "service" || x.Markings == false;

    /// <summary>Prefab ohne Fahrbahnmarkierung. Von den Kreuzungen schmaler Wege haben laut .pmd nur ch_4203b und ger_14006 diese Variante;
    /// bei den übrigen (mod_ger_42 … 47, nur „clean“) sind die Markierungen Zusatzteile (<see cref="PrefabParts"/>).</summary>
    public static Interchanges.PrefabDef Plain(Interchanges.PrefabDef d) => d == MinimTrans || d == XMM.Prefab || SmallRounds.WideFirst(d) ? d with { Variant = "no_lines" } : d;
    public static bool UseMinimTrans = Environment.GetEnvironmentVariable("OSM2ETS_NO_MINIM_TRANS") != "1";
    /// <summary>Ist der Arm am Prefab-Knoten <paramref name="node"/> so breit wie eine Landstraße?</summary>
    public static bool WideArm(Def d, ushort node) => IsLevelCrossing(d) && !IsNarrowCrossing(d) && d.Through.Contains(node) || RestAreas.IsTee(d) && node == d.Side[0] || SmallRounds.Is(d) || TurnRules.Is(d) || d == TR2 && node == d.Side[0] || d == TR1 || d == XR1 || d == XDIRT || d == TENTER
        || (d == TMINIM || d == XMINIM || FieldT is not null && d == FieldT) && d.Through.Contains(node)
        || (d == UNTL || d == UNTR || d == TRIGHT || d == T21L || d == T21R) && d.Side.Contains(node);
    public const float CrossTransMinimLength = 5f;
    /// <summary>Abstand (m) der beiden T-Einmündungen einer Kreuzung mit zwei Feldwegen (Durchgangsknoten ±10 m).</summary>
    public const float FieldPairGap = 20f;
    /// <summary>Halbe Länge eines Feldweg-T-Prefabs längs der Landstraße (m) und Mindestabstand (m) zu Brücke/Tunnel/Einbahn.</summary>
    public const float FieldPairArm = 10f, FieldPairClear = BridgeLead;
    /// <summary>
    /// T-Einmündung Landstraße × Feldweg als ein Prefab (Knoten 0 = Feldweg, 1/2 durchgehend, Arme 11,8/10 m).
    /// Standard wie in der SCS-Karte (Deutschland): at_2i02y „at r1 x r1 t minim field tmpl“, Variante blke_2,
    /// Look ger_1, Feldweg blke27 (siehe mapping.jsonc). OSM2ETS_FIELD_T=fr: fr_r1_x_ger_r1_minim_dirt_t (nur
    /// französische Looks); OSM2ETS_FIELD_T=trans: T-Einmündung (TR1) mit Übergang <see cref="FieldTrans"/>.
    /// </summary>
    public static readonly Def? FieldT = Environment.GetEnvironmentVariable("OSM2ETS_FIELD_T") switch
    {
        "trans" => null,
        "fr" => new(new("fr_42037", "/prefab2/cross_temp/fr/fr_r1_x_ger_r1_minim_dirt_t.ppd", "gravel", "gray_fr"), [1, 2], [0]),
        _ => new(new("at_2i02y", "/prefab2/cross_temp/at/at_r1_x_r1_t_minim_field_tmpl.ppd", "blke_2", "ger_1"), [1, 2], [0]),
    };

    /// <summary>Feldweg-Ende vom Knoten an einen neuen Knoten (Lage np) setzen: Punkte im Umkreis des alten Knotens
    /// entfallen, zuerst 12 m quer zur Landstraße (Richtung tAway ohne Anteil längs am), dann der bisherige Verlauf.</summary>
    private static void MoveTrack((RoadEntry R, bool AtStart) mv, double[] np, long nn, Vector2 tAway, Vector2 am)
    {
        var tp = mv.AtStart ? mv.R.Points : Enumerable.Reverse(mv.R.Points).ToList();
        var p0 = new Vector2((float)tp[0][0], (float)tp[0][2]);
        var pn = new Vector2((float)np[0], (float)np[2]);
        float r = Vector2.Distance(p0, pn);
        int k = 1;
        while (k < tp.Count - 1 && Vector2.Distance(new Vector2((float)tp[k][0], (float)tp[k][2]), p0) < r) k++;
        var keep = new List<double[]> { new[] { np[0], np[1], np[2] } };
        var side = tAway - Vector2.Dot(tAway, am) * am;
        if (side.LengthSquared() > 1e-4f)
        {
            side = Vector2.Normalize(side);
            var q = pn + side * 12f;
            if (Vector2.Distance(q, new Vector2((float)tp[k][0], (float)tp[k][2])) > 4f)
                keep.Add([q.X, np[1] + (tp[k][1] - np[1]) * 0.3, q.Y]);
        }
        int shift = keep.Count - k;                                   // neuer Index = alter Index + shift
        keep.AddRange(tp.Skip(k));
        int cnt = tp.Count;
        var runs = mv.AtStart ? mv.R.Runs : mv.R.Runs.Select(x => x.Span(cnt - 1 - x.To, cnt - 1 - x.From)).Reverse().ToList();
        runs = runs.Select(x => x.Span(Math.Max(0, x.From + shift), Math.Max(1, x.To + shift))).Where(x => x.To > x.From).ToList();
        if (runs.Count > 0) runs[0] = runs[0].Span(0, runs[0].To);
        if (!mv.AtStart)
        {
            keep.Reverse();
            int c2 = keep.Count;
            runs = runs.Select(x => x.Span(c2 - 1 - x.To, c2 - 1 - x.From)).Reverse().ToList();
        }
        mv.R.Points = keep;
        mv.R.Runs = runs;
        var ne = new EndInfo { Kind = "node", OsmNode = nn };
        if (mv.AtStart) mv.R.Start = ne; else mv.R.End = ne;
        mv.R.LengthM = Interchanges.ArcLengthOf(mv.R);
    }

    /// <summary>Knoten, an denen ein Schotterweg die geradeaus weiterführende Seite einer Einmündung ist (<see cref="DirtThroughTees"/>).</summary>
    public static readonly HashSet<long> DirtThrough = [];
    /// <summary>Feldwegstücke ohne surface bis zu dieser Länge (m) zwischen zwei befestigten Straßen gelten als befestigt.</summary>
    public const float PavedGapMax = 60f;
    static bool Paved(RunEntry x) => x.Highway is "primary" or "secondary" or "tertiary" or "unclassified" or "residential" or "living_street" or "road"
        || x.Highway == "service" && x.Service is null || x.Highway == "track" && !IsDirtTrack(x);

    /// <summary>
    /// Kurzes Feldwegstück ohne surface, das in eine Straße übergeht und am anderen Ende auf eine befestigte Straße trifft
    /// (Wohnstraße – 22 m track – asphaltierter Feldweg bei Unterbrücklein): bekommt die Klasse der Straße, sonst läge ein
    /// Stück Schotter zwischen zwei Asphaltstrecken.
    /// </summary>
    public static int PaveGaps(List<RoadEntry> roads)
    {
        int n = 0;
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
            {
                if (r.Closed || r.Runs.Count < 2) continue;
                var run = st ? r.Runs[0] : r.Runs[^1]; var next = st ? r.Runs[1] : r.Runs[^2];
                if (run.Highway != "track" || run.Surface is not null || run.Bridge || run.Tunnel || run.Access is not null || next.Highway == "track" || !Paved(next)) continue;
                double len = 0;
                for (int k = run.From; k < run.To; k++) len += Dist(r.Points[k], r.Points[k + 1]);
                if (len > PavedGapMax || (st ? r.Start : r.End) is not { Kind: "node", OsmNode: long id }) continue;
                if (!roads.Any(o => o != r && (o.Start is { Kind: "node" } a && a.OsmNode == id && Paved(o.Runs[0]) || o.End is { Kind: "node" } b && b.OsmNode == id && Paved(o.Runs[^1])))) continue;
                run.Highway = next.Highway; run.Lanes = next.Lanes; run.Width = next.Width; run.Sidewalk = next.Sidewalk;
                n++;
            }
        return n;
    }

    /// <summary>Knoten mit vier Armen, an denen Schotterwege Seitenarme einer kleinen Kreuzung sind (<see cref="DirtCrossing"/>).</summary>
    public static readonly HashSet<long> DirtCrossings = [];

    /// <summary>
    /// Kreuzung ohne gewöhnliche Landstraße als Seitenarm: zwei befestigte Straßen gegenüber (≥ 150°), auf beiden Seiten je ein
    /// Feld- oder Service-Weg oder eine schmal gebaute Straße (steiler als 35°), mindestens einer davon Schotter. Die Schotterwege zählen dann als Arme
    /// (kleine Kreuzung <see cref="XMINIM"/> bzw. <see cref="XDIRT"/> mit Übergang), sonst bekäme der Knoten kein Prefab.
    /// </summary>
    private static bool DirtCrossing(List<(RoadEntry R, bool AtStart)> l)
    {
        static RunEntry RunAt((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        if (l.Select(e => e.R).Distinct().Count() != 4 || l.Any(e => e.R.Closed || RunAt(e) is { Oneway: true } or { Bridge: true } or { Tunnel: true })) return false;
        var dirt = l.Where(e => IsDirtTrack(RunAt(e))).ToList(); var paved = l.Where(e => Paved(RunAt(e)) && (RunAt(e).Lanes is null or <= 2)).ToList();
        if (dirt.Count is not (1 or 2) || dirt.Count + paved.Count != 4) return false;
        Vector2 D((RoadEntry R, bool AtStart) e) => AwayWithin(e.R, e.AtStart, 12);
        var pair = (from i in Enumerable.Range(0, paved.Count) from j in Enumerable.Range(i + 1, paved.Count - i - 1)
                    select (A: paved[i], B: paved[j], Dot: Vector2.Dot(D(paved[i]), D(paved[j])))).MinBy(x => x.Dot);
        if (pair.Dot > -0.866f) return false;
        var sides = l.Where(e => e.R != pair.A.R && e.R != pair.B.R).ToList();
        if (sides.Any(e => RunAt(e).Highway is not ("track" or "service") && !RunAt(e).Narrow)) return false;
        var u = D(pair.A); float lim = MathF.Cos(35 * MathF.PI / 180);
        float Side((RoadEntry R, bool AtStart) e) { var d = D(e); return MathF.Abs(Vector2.Dot(d, u)) > lim ? 0 : u.X * d.Y - u.Y * d.X; }
        if (Side(sides[0]) * Side(sides[1]) >= 0) return false;                              // zu flach oder beide auf einer Seite
        if (dirt.Any(e => Interchanges.ArcLengthOf(e.R) < 25 + FieldTransLength) || l.Any(e => Interchanges.ArcLengthOf(e.R) < 20)) return false;
        foreach (var e in dirt) { var run = RunAt(e); run.FieldArm = true; FieldRuns.Add(run); FieldArms.Add(e.R); }
        return true;
    }

    /// <summary>
    /// Einmündung, an der ein Schotterweg eine befestigte Straße geradeaus fortsetzt (≥ 150°) und eine zweite befestigte Straße
    /// seitlich abgeht: T-Prefab mit dem Schotterweg als durchgehendem Arm, dazwischen der Übergang Schotter → Asphalt. Nur
    /// an Knoten, an denen <see cref="PrepareFieldTees"/> nichts geplant hat (dort ist der Feldweg der Seitenarm).
    /// </summary>
    public static int DirtThroughTees(List<RoadEntry> roads)
    {
        DirtThrough.Clear(); DirtCrossings.Clear(); DirtSides.Clear(); OnePavedNodes.Clear();
        BranchesRoom = MoveDirtSides(roads);
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        static RunEntry RunAt((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        foreach (var (node, l) in ends)
        {
            if (l.Count == 4 && DirtCrossing(l)) { DirtCrossings.Add(node); continue; }
            if (l.Count == 4 && OnePaved(l)) { DirtCrossings.Add(node); OnePavedNodes.Add(node); continue; }
            if (l.Count == 3 && !GravelForks.Contains(node) && OnePavedTee(l)) { DirtCrossings.Add(node); OnePavedNodes.Add(node); EaseNodes.Add(node); continue; }
            if (l.Count != 3 || l.Select(e => e.R).Distinct().Count() != 3 || l.Any(e => e.R.Closed || RunAt(e) is { Oneway: true } or { Bridge: true } or { Tunnel: true })) continue;
            var dirt = l.Where(e => IsDirtTrack(RunAt(e))).ToList(); var m = l.Where(e => Paved(RunAt(e)) && (RunAt(e).Lanes is null or <= 2)).ToList();
            if (dirt.Count != 1 || m.Count != 2 || RunAt(dirt[0]).FieldArm) continue;
            if (DirtSide(dirt[0], m))
            {
                var side1 = RunAt(dirt[0]); side1.FieldArm = true; FieldRuns.Add(side1); FieldArms.Add(dirt[0].R); DirtSides.Add(node);
                continue;
            }
            var d = AwayWithin(dirt[0].R, dirt[0].AtStart, 12);
            var thru = m.MinBy(e => Vector2.Dot(AwayWithin(e.R, e.AtStart, 12), d)); var side = m.First(e => e.R != thru.R);
            var s = AwayWithin(side.R, side.AtStart, 12);
            if (Vector2.Dot(AwayWithin(thru.R, thru.AtStart, 12), d) > -0.866f || MathF.Abs(Vector2.Dot(s, d)) > MathF.Cos(40 * MathF.PI / 180)) continue;
            // die Gabelung am anderen Ende eines kurzen Schotterwegs bzw. die Feldweg-Einmündung nebenan schließt direkt an
            bool Next((RoadEntry R, bool AtStart) e, HashSet<long> at) => (e.AtStart ? e.R.End : e.R.Start) is { Kind: "node", OsmNode: long f } && at.Contains(f);
            if (Interchanges.ArcLengthOf(dirt[0].R) < (UsePavedTee && Next(dirt[0], GravelForks) ? 10 + FieldTransLength + GravelArm - GravelShift / 2 : 25 + FieldTransLength)
                || m.Any(e => Interchanges.ArcLengthOf(e.R) < (UsePavedTee && Next(e, FieldTees) ? 15 : 20))) continue;
            var run = RunAt(dirt[0]);
            run.FieldArm = true; FieldRuns.Add(run); FieldArms.Add(dirt[0].R); DirtThrough.Add(node);
        }
        return DirtThrough.Count;
    }

    /// <summary>
    /// Feldweg (highway=track, zweirichtungs, mindestens 25 m) an einem Knoten, an dem sonst genau eine durchgehende
    /// Landstraße (zwei gegenüberliegende, gewöhnliche Zweirichtungsarme) liegt: wird Seitenarm einer T-Einmündung
    /// (<see cref="TR1"/>); zwischen Prefab und Weg kommt der Übergang <see cref="FieldTrans"/>. Vor
    /// <see cref="DetachMinorWays"/> aufrufen.
    /// </summary>
    public static int PrepareFieldTees(List<RoadEntry> roads, List<string> warnings)
    {
        FieldRuns.Clear(); FieldArms.Clear(); FieldTees.Clear();
        DropCutStubs(roads, warnings);
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_FIELDT") is not null) return 0;
        BranchesParallel = 0; BranchesHung = HangSameSide(roads);
        if (BranchesHung > 0) warnings.Add($"Info: {BranchesHung} Schotterwege, die neben einem anderen auf derselben Straßenseite abzweigen, an diesen gehängt");
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        static RunEntry RunAt((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
        static bool Plain(RunEntry x) => !x.Oneway && !x.Bridge && !x.Tunnel && x.Highway is "unclassified" or "tertiary" or "secondary"
            or "residential" or "primary" && (x.Lanes is null or <= 2);
        // Kreuzung Landstraße × zwei Feldwege auf beiden Seiten: wie in der SCS-Karte zwei T-Prefabs hintereinander –
        // Knoten teilen: ein Landstraßenarm wird FieldPairGap m nach dem Knoten geteilt, der zweite Feldweg setzt dort an
        int pairs = 0, shifted = 0;
        if (FieldT is not null)
            foreach (var (node, l) in ends.ToList())
            {
                if (l.Count != 4) continue;
                var tr = l.Where(e => IsDirtTrack(RunAt(e)) && !RunAt(e).Oneway && !RunAt(e).Bridge && !RunAt(e).Tunnel).ToList();
                var m = l.Where(e => !tr.Contains(e)).ToList();
                if (tr.Count != 2 || m.Count != 2 || m.Any(e => e.R.Closed || !Plain(RunAt(e))) || m[0].R == m[1].R || tr[0].R == tr[1].R) continue;
                if (OwnJunctions.Keeps(roads, l)) continue;
                var a0 = Away(m[0].R, m[0].AtStart); var a1 = Away(m[1].R, m[1].AtStart);
                if (Vector2.Dot(a0, a1) > -0.7f) continue;
                var t0 = Away(tr[0].R, tr[0].AtStart); var t1 = Away(tr[1].R, tr[1].AtStart);
                float c0 = a0.X * t0.Y - a0.Y * t0.X, c1 = a0.X * t1.Y - a0.Y * t1.X;
                if (c0 * c1 >= 0) continue;                                       // nicht auf beiden Seiten
                if (MathF.Abs(Vector2.Dot(t0, a0)) > MathF.Cos(40 * MathF.PI / 180) || MathF.Abs(Vector2.Dot(t1, a0)) > MathF.Cos(40 * MathF.PI / 180)) continue;
                // Abstand (m) ab dem Knoten bis zur ersten Brücke/zum Tunnel/zur Einbahn auf einem Arm (höchstens 200)
                double Clear((RoadEntry R, bool AtStart) e)
                {
                    var p = e.AtStart ? e.R.Points : Enumerable.Reverse(e.R.Points).ToList();
                    double acc = 0;
                    for (int i = 0; i + 1 < p.Count && acc < 200; i++)
                    {
                        int seg = e.AtStart ? i : p.Count - 2 - i;
                        var run = e.R.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To);
                        if (run is null || run.Bridge || run.Tunnel || run.Oneway) return acc;
                        acc += Math.Sqrt(Math.Pow(p[i + 1][0] - p[i][0], 2) + Math.Pow(p[i + 1][2] - p[i][2], 2));
                    }
                    return Math.Min(acc, 200);
                }
                // Teilen auf dem Arm mit mehr freier Strecke; liegt auf dem anderen Arm eine Brücke o. Ä. nah am Knoten,
                // rücken beide T-Prefabs um shift m davon weg (der Feldweg-Knoten folgt): erstes T bei shift, zweites
                // bei shift + FieldPairGap. Abstand der Prefabs zur Brücke mindestens FieldPairClear.
                var mm = Clear(m[0]) >= Clear(m[1]) ? m[0] : m[1];
                var other = mm == m[0] ? m[1] : m[0];
                double shift = Math.Max(0, FieldPairClear + FieldPairArm - Clear(other));
                // das Straßenstück zwischen altem Knoten und erstem T braucht mindestens 15 m (Arm eines Feldweg-T)
                if (shift > 0) shift = Math.Max(shift, 15);
                if (Clear(mm) < shift + FieldPairGap + FieldPairArm + FieldPairClear) continue;
                if (Interchanges.ArcLengthOf(mm.R) < shift + FieldPairGap + 15) continue;
                var am = Away(mm.R, mm.AtStart);
                var mvFar = Vector2.Dot(t0, am) >= Vector2.Dot(t1, am) ? tr[0] : tr[1];   // wandert ans zweite T
                var mvNear = mvFar == tr[0] ? tr[1] : tr[0];
                if (Interchanges.ArcLengthOf(mvFar.R) < shift + FieldPairGap + 25) continue;
                if (shift > 0 && Interchanges.ArcLengthOf(mvNear.R) < shift + 25) continue;
                if (!mm.AtStart) Connector.Reverse(mm.R);
                long n1 = -(node * 4 + 1), n2 = -(node * 4 + 2);                 // neue Knoten (negativ: nicht aus OSM)
                double[]? p1 = null;
                if (shift > 0)
                {
                    var mid = SplitAtArc(mm.R, shift, n1);
                    if (mid is null) continue;
                    roads.Add(mid);
                    p1 = mm.R.Points[^1];
                    var far2 = SplitAtArc(mid, FieldPairGap, n2);
                    if (far2 is null) continue;
                    roads.Add(far2);
                    MoveTrack(mvNear, p1, n1, mvNear == tr[0] ? t0 : t1, am);
                    MoveTrack(mvFar, mid.Points[^1], n2, mvFar == tr[0] ? t0 : t1, am);
                }
                else
                {
                    var far = SplitAtArc(mm.R, FieldPairGap, n2);
                    if (far is null) continue;
                    roads.Add(far);
                    MoveTrack(mvFar, mm.R.Points[^1], n2, mvFar == tr[0] ? t0 : t1, am);
                }
                if (shift > 0) shifted++;
                pairs++;
            }
        if (pairs > 0)
        {
            ends.Clear();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
            warnings.Add($"Info: {pairs} Kreuzungen Landstraße × zwei Feldwege in zwei T-Einmündungen geteilt ({FieldPairGap:0} m Abstand), {shifted} davon von einer Brücke/einem Tunnel weggerückt");
        }
        // Feldweg, der am Ende einer Straße spitz umkehrt (Haarnadel, zu scharf zum Verbinden): Feldweg auf den ersten
        // Metern in einem Bogen aus der Straßenrichtung herausführen, sonst bliebe er unverbunden
        int hairpins = 0;
        foreach (var (node, l) in ends.ToList())
        {
            if (l.Count != 2) continue;
            var tr = l.Where(e => IsDirtTrack(RunAt(e)) && !RunAt(e).Oneway && !RunAt(e).Bridge && !RunAt(e).Tunnel).ToList();
            if (tr.Count != 1) continue;
            var rd = l.First(e => e != tr[0]);
            if (rd.R == tr[0].R || rd.R.Closed || tr[0].R.Closed || !Plain(RunAt(rd))) continue;
            var ar = Away(rd.R, rd.AtStart); var at = Away(tr[0].R, tr[0].AtStart);
            double turn = 180.0 - Math.Acos(Math.Clamp(Vector2.Dot(ar, at), -1, 1)) * 180.0 / Math.PI;
            if (turn <= Connector.MaxTurnDeg2) continue;
            if (Hairpin(rd, tr[0])) hairpins++;
        }
        if (hairpins > 0) warnings.Add($"Info: {hairpins} Feldwege, die am Straßenende spitz umkehren, im Bogen angeschlossen");
        // Versetzte Kreuzung: Feldweg zweigt kaum StaggerMax m neben einer Einmündung auf der Gegenseite ab (dazwischen
        // passt kein zweites Prefab) – Feldweg an den Knoten der Einmündung rücken, dort eine Kreuzung mit vier Armen
        int staggered = 0, staggeredT = 0;
        RetargetBends.Clear();
        if (UseDirtCross)
            foreach (var (node, l) in ends.ToList())
            {
                if (l.Count != 3) continue;
                var tr = l.Where(e => IsDirtTrack(RunAt(e)) && !RunAt(e).Oneway && !RunAt(e).Bridge && !RunAt(e).Tunnel).ToList();
                if (tr.Count != 1 || tr[0].R.Closed) continue;
                var m = l.Where(e => e != tr[0]).ToList();
                if (m.Any(e => e.R.Closed || !Plain(RunAt(e))) || m[0].R == m[1].R) continue;
                if (Vector2.Dot(Away(m[0].R, m[0].AtStart), Away(m[1].R, m[1].AtStart)) > -0.7f) continue;
                foreach (var sh in m.OrderBy(e => Interchanges.ArcLengthOf(e.R)))
                {
                    if (Interchanges.ArcLengthOf(sh.R) > StaggerMax) continue;
                    var other = sh.AtStart ? sh.R.End : sh.R.Start;
                    if (other is not { Kind: "node", OsmNode: long n2 } || !ends.TryGetValue(n2, out var l2) || l2.Count != 3) continue;
                    var far = l2.Where(e => e.R != sh.R).ToList();
                    var side = far.Where(e => RunAt(e).Highway is "service" or "track" || e.R.Id.StartsWith("depot")).ToList();
                    var thru = far.Except(side).ToList();
                    if (side.Count != 1 || thru.Count != 1 || !Plain(RunAt(thru[0]))) continue;
                    var p2 = P(sh.AtStart ? sh.R.Points[^1] : sh.R.Points[0]);
                    var pTr = PointAlong(tr[0].R, tr[0].AtStart, FlatBend);
                    var sAway = AwayWithin(side[0].R, side[0].AtStart, 12);
                    if (Vector2.Dot(sAway, pTr - p2) > 0) continue;                       // gleiche Straßenseite
                    if (Interchanges.ArcLengthOf(tr[0].R) < FlatBend + 30) continue;
                    if (OwnJunctions.Keeps(roads, l)) break;
                    // übrige zwei Straßenarme am alten Knoten zu einer Straße verbinden (der kurze Arm allein passt an kein Prefab)
                    var o = m.First(e => e != sh);
                    if (sh.AtStart) Connector.Reverse(sh.R);
                    if (!o.AtStart) Connector.Reverse(o.R);
                    int off = sh.R.Points.Count - 1;
                    sh.R.Points = sh.R.Points.Concat(o.R.Points.Skip(1)).ToList();
                    foreach (var run in o.R.Runs) { run.From += off; run.To += off; }
                    sh.R.Runs = sh.R.Runs.Concat(o.R.Runs).ToList();
                    sh.R.End = o.R.End;
                    sh.R.LengthM = Interchanges.ArcLengthOf(sh.R);
                    roads.Remove(o.R);
                    // über einfache Knoten (nur zwei Straßen) weiter verbinden, damit Platz für eine eigene Einmündung bleibt
                    for (int guard = 0; guard < 6 && Interchanges.ArcLengthOf(sh.R) < MoveMax + 30; guard++)
                    {
                        if (sh.R.End is not { Kind: "node", OsmNode: long ne } || !ends.TryGetValue(ne, out var le) || le.Count != 2) break;
                        var nx2 = le.FirstOrDefault(e => e.R != sh.R && e.R != o.R);
                        if (nx2.R is null || nx2.R.Closed || !Plain(RunAt(nx2))) break;
                        if (!nx2.AtStart) Connector.Reverse(nx2.R);
                        int off2 = sh.R.Points.Count - 1;
                        sh.R.Points = sh.R.Points.Concat(nx2.R.Points.Skip(1)).ToList();
                        foreach (var run in nx2.R.Runs) { run.From += off2; run.To += off2; }
                        sh.R.Runs = sh.R.Runs.Concat(nx2.R.Runs).ToList();
                        sh.R.End = nx2.R.End;
                        sh.R.LengthM = Interchanges.ArcLengthOf(sh.R);
                        roads.Remove(nx2.R);
                        le.Clear();
                    }
                    var armN2 = (sh.R, true);                   // verbundene Straße beginnt jetzt an n2
                    // bevorzugt: eigene Feldweg-Einmündung (at r1 x r1 t minim field) mindestens 15 m von n2 weg
                    if (UseStaggerTee && MoveTrackJunction(roads, node, tr[0], [armN2, armN2], 0, 21, 22)) { staggeredT++; break; }
                    // Achse des Feldweg-Arms: quer zur Landstraße an n2, zur Seite des Feldwegs
                    var tAlong = AwayWithin(sh.R, true, 10);
                    var armN = new Vector2(-tAlong.Y, tAlong.X);
                    if (Vector2.Dot(armN, pTr - p2) < 0) armN = -armN;
                    if (!RetargetTrack(tr[0], p2, n2, armN, roads)) break;
                    var srun = RunAt(tr[0]); srun.FieldArm = true; FieldRuns.Add(srun); FieldArms.Add(tr[0].R);
                    staggered++;
                    break;
                }
            }
        if (staggered + staggeredT > 0)
        {
            ends.Clear();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
            warnings.Add($"Info: {staggeredT + staggered} Feldwege bis {StaggerMax:0} m neben einer Einmündung auf der Gegenseite: {staggeredT} als eigene Feldweg-Einmündung die Straße entlang gerückt, {staggered} an deren Knoten gerückt (Kreuzung {XDIRT.Prefab.Unit}, Bogen {string.Join("/", RetargetBends.Select(b => b.ToString("0")))} m)");
        }
        // Feldweg an einer Stelle, wo die Straße abknickt oder er zu flach abzweigt: Einmündung die Straße entlang an ein
        // gerades Stück rücken (Feldweg auf den letzten Metern dorthin geführt) – sonst bliebe er unverbunden
        FlatSteepened = 0;
        int moved = 0; var freed = new List<long>();
        foreach (var (node, l) in ends.ToList())
        {
            if (l.Count != 3) continue;
            var tr = l.Where(e => IsDirtTrack(RunAt(e)) && !RunAt(e).Oneway && !RunAt(e).Bridge && !RunAt(e).Tunnel).ToList();
            if (tr.Count != 1) continue;
            var m = l.Where(e => e != tr[0]).ToList();
            if (m.Any(e => e.R.Closed || !Plain(RunAt(e))) || m[0].R == m[1].R || tr[0].R.Closed) continue;
            var a0 = Away(m[0].R, m[0].AtStart); var a1 = Away(m[1].R, m[1].AtStart);
            var atn = AwayWithin(tr[0].R, tr[0].AtStart, 12);
            bool bend = Vector2.Dot(a0, a1) > -0.7f;
            bool flat = MathF.Abs(Vector2.Dot(atn, a0)) > MathF.Cos(40 * MathF.PI / 180) && MathF.Abs(Vector2.Dot(atn, a1)) > MathF.Cos(40 * MathF.PI / 180) || !bend && MathF.Abs(Vector2.Dot(atn, a0)) > MathF.Cos(40 * MathF.PI / 180);
            // ein Straßenarm zu kurz für das T-Prefab (Nachbar-Prefab direkt daneben): Einmündung auf den langen Arm rücken
            var l0 = Interchanges.ArcLengthOf(m[0].R); var l1 = Interchanges.ArcLengthOf(m[1].R);
            if ((bend || flat || Math.Min(l0, l1) < 2 * FieldPairArm + MinTail) && OwnJunctions.Keeps(roads, l)) continue;
            if (!bend && !flat && MathF.Min((float)l0, (float)l1) < 15 && MathF.Max((float)l0, (float)l1) >= 45)
            {
                if (MoveTrackJunction(roads, node, tr[0], m, l0 >= l1 ? 0 : 1)) { moved++; freed.Add(node); }
                continue;
            }
            // Am anderen Ende des kurzen Arms liegt die nächste Kreuzung, und dort biegt die Straße ab: Deren Prefab lässt sich nicht nach
            // dieser Einmündung drehen, direkt aneinander passen beide nicht. Führt der Feldweg ohnehin von ihr weg, weiterrücken
            int near = l0 <= l1 ? 0 : 1; float gap = (float)Math.Min(l0, l1);
            if (!bend && !flat && gap < 2 * FieldPairArm + MinTail && Math.Max(l0, l1) >= 45 && Vector2.Dot(atn, near == 0 ? a1 : a0) > -0.1f
                && (m[near].AtStart ? m[near].R.End : m[near].R.Start) is { Kind: "node", OsmNode: long next } && ends.TryGetValue(next, out var nl) && nl.Count == 3
                && nl.Where(e => e.R != m[near].R && Plain(RunAt(e))).ToList() is [var on]
                && Vector2.Dot(AwayWithin(m[near].R, !m[near].AtStart, 12), Away(on.R, on.AtStart)) > -0.9f)
            {
                if (MoveTrackJunction(roads, node, tr[0], m, 1 - near, MathF.Max(15, 2 * (float)FieldPairArm + MinTail - gap))) { moved++; freed.Add(node); }
                continue;
            }
            if (!bend && !flat) continue;
            // hinter dem Prefab-Arm (10 m) muss der Knick der Straße noch in einem Bogen Platz haben
            float corner = 0;
            if (bend && UseEase)
            {
                float dot = Vector2.Dot(AwayWithin(m[0].R, m[0].AtStart, SmallAway), AwayWithin(m[1].R, m[1].AtStart, SmallAway));
                corner = 10 + (EaseRadius - 1) * MathF.Tan((MathF.PI - MathF.Acos(Math.Clamp(dot, -1, 1))) / 2);
            }
            corner = Math.Clamp(corner, 15, 30);
            if (corner > 15 && MoveTrackJunction(roads, node, tr[0], m, dMin: corner, ok: (arm, d) => LinkGrade(arm, m.First(e => e.R != arm.R), d, ends) <= LinkGradeMax)
                || corner > 15 && MoveTrackJunction(roads, node, tr[0], m, dMin: corner) || MoveTrackJunction(roads, node, tr[0], m)) { moved++; freed.Add(node); if (bend) { EaseNodes.Add(synthField + 1); NearTees.Add(synthField + 1); } }     // der Knick liegt jetzt dicht hinter der Einmündung
            // die Straße biegt erst hinter der Einmündung weiter ab: dort passt das Prefab nach den ersten Metern
            else if (bend && UseBranchMoves && AwayWithin(m[0].R, m[0].AtStart, SmallAway) is var n0 && AwayWithin(m[1].R, m[1].AtStart, SmallAway) is var n1
                     && Vector2.Dot(n0, n1) < -0.766f && MathF.Abs(Vector2.Dot(atn, Vector2.Normalize(n0 - n1))) < MathF.Cos(50 * MathF.PI / 180)) { NearTees.Add(node); EaseNodes.Add(node); }
        }
        foreach (long node in freed) JoinAt(roads, node);
        BranchesParallel = MoveParallel(roads);
        if (moved + BranchesParallel > 0)
        {
            ends.Clear();
            foreach (var r in roads)
                foreach (var st in new[] { true, false })
                    if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                        (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
            if (moved > 0) warnings.Add($"Info: {moved} Feldwege an Knicken/zu flachen Abzweigen: Einmündung an ein gerades Stück gerückt (bis {MoveMax:0} m), Feldweg auf den letzten {FlatBend:0} m dorthin geführt");
            if (BranchesParallel > 0) warnings.Add($"Info: {BranchesParallel} Feldwege, die neben der Straße herlaufen: Einmündung weitergerückt, von dort quer hinaus und im Bogen zurück auf die eigene Linie");
        }
        int n = 0;
        long.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_FIELDDBG"), out var dbgNode);
        foreach (var (node, l) in ends)
        {
            if (node == dbgNode) Console.Error.WriteLine($"FIELDDBG {node}: " + string.Join(", ", l.Select(e => $"{e.R.Id} {RunAt(e).Highway} {RunAt(e).Role} len {Interchanges.ArcLengthOf(e.R):0}")));
            if (l.Count != 3) continue;
            var tr = l.Where(e => IsDirtTrack(RunAt(e)) && !RunAt(e).Oneway && !RunAt(e).Bridge && !RunAt(e).Tunnel).ToList();
            if (tr.Count != 1) continue;
            var m = l.Where(e => e != tr[0]).ToList();
            if (m.Any(e => e.R.Closed || !Plain(RunAt(e))) || m[0].R == m[1].R || tr[0].R.Closed) continue;
            float reach = NearTees.Contains(node) ? SmallAway : AwayReach;
            var a0 = AwayWithin(m[0].R, m[0].AtStart, reach); var a1 = AwayWithin(m[1].R, m[1].AtStart, reach); var at = Away(tr[0].R, tr[0].AtStart);
            var atNear = AwayWithin(tr[0].R, tr[0].AtStart, 12);                         // Anfang zählt (wie ArmDev)
            if (node == dbgNode) Console.Error.WriteLine($"FIELDDBG {node}: a0·a1 {Vector2.Dot(a0, a1):0.00} at·a0 {Vector2.Dot(at, a0):0.00} near·a0 {Vector2.Dot(atNear, a0):0.00} plain {string.Join(",", m.Select(e => Plain(RunAt(e))))}");
            if (Vector2.Dot(a0, a1) > -0.7f && !NearTees.Contains(node)) continue;                                    // durchgehend
            if (MathF.Min(MathF.Abs(Vector2.Dot(at, a0)), MathF.Abs(Vector2.Dot(atNear, a0))) > MathF.Cos(40 * MathF.PI / 180))
            {
                // zu flacher Abzweig: Feldweg auf den letzten FlatBend m steiler an die Straße führen (sonst bliebe er unverbunden)
                if (OwnJunctions.Keeps(roads, l) || !SteepenTrack(tr[0], a0)) continue;
                at = Away(tr[0].R, tr[0].AtStart);
            }
            // Gabelung dreier Schotterwege gleich dahinter: schließt direkt an den Schotterarm des Prefabs an
            bool toFork = UseBranchMoves && UseGravelT && FieldT is not null && (tr[0].AtStart ? tr[0].R.End : tr[0].R.Start) is { Kind: "node", OsmNode: long fork } && ends.TryGetValue(fork, out var fl)
                && fl.Count == 3 && Usable(fl) && fl.All(e => IsDirtTrack(RunAt(e)));
            if (Interchanges.ArcLengthOf(tr[0].R) < (toFork ? FieldArmLength + GravelArm - GravelShift / 2 : 25 + FieldTransLength)) continue;
            // die Landstraße braucht Platz für das T-Prefab (sonst gar kein Prefab und unverbunden)
            if (m.Any(e => Interchanges.ArcLengthOf(e.R) < (FieldT is null ? 20 : 15) - 0.1)) continue;   // 15 m weit gerückte Einmündung: gerundet 14,9999
            var run = RunAt(tr[0]);
            if (node == dbgNode) Console.Error.WriteLine($"FIELDDBG {node}: Feldweg-T geplant");
            FieldRuns.Add(run);
            run.FieldArm = true;
            FieldArms.Add(tr[0].R); FieldTees.Add(node);
            n++;
        }
        if (n > 0) warnings.Add($"Info: {n} Feldwege als T-Einmündung ({(FieldT is null ? "T + Übergang " + FieldTrans.Unit : FieldT.Prefab.Unit)}) an Landstraßen angeschlossen" +
                                (FlatSteepened > 0 ? $", {FlatSteepened} davon zu flach abzweigend – auf den letzten {FlatBend:0} m steiler herangeführt" : ""));
        return n;
    }

    /// <summary>Zu flach abzweigender Feldweg: die letzten <see cref="FlatBend"/> m durch einen Bogen ersetzen, der
    /// senkrecht zur Straße (Richtung <paramref name="along"/>) am Knoten ankommt – Feldweg-T-Prefabs brauchen
    /// mindestens 40°. Nicht bei fast parallelen Wegen (unter 15°) oder kurzen Feldwegen.</summary>
    private static bool SteepenTrack((RoadEntry R, bool AtStart) t, Vector2 along)
    {
        var r = t.R;
        double len = Interchanges.ArcLengthOf(r);
        if (len < FlatBend + 25) return false;
        var away = AwayWithin(r, t.AtStart, FlatBend);
        float cos = MathF.Abs(Vector2.Dot(away, along));
        if (cos > MathF.Cos(15 * MathF.PI / 180)) return false;
        if (!t.AtStart) Connector.Reverse(r);
        var node = P(r.Points[0]);
        var pFar = PointAlong(r, true, FlatBend);
        float yFar = HeightAt(r, true, FlatBend);
        // Normale der Straße auf der Seite des Feldwegs
        var n = new Vector2(-along.Y, along.X);
        if (Vector2.Dot(n, pFar - node) < 0) n = -n;
        var q = node + n * (FlatBend * 0.45f);
        // alte Punkte bis FlatBend ersetzen: Knoten, q, dann ab pFar weiter
        double acc = 0; int k = 0;
        while (k < r.Points.Count - 1 && acc + Dist(r.Points[k], r.Points[k + 1]) <= FlatBend) { acc += Dist(r.Points[k], r.Points[k + 1]); k++; }
        var y0 = r.Points[0][1];
        var head = new List<double[]> { r.Points[0], new double[] { q.X, y0 + (yFar - y0) * 0.45, q.Y }, new double[] { pFar.X, yFar, pFar.Y } };
        var tail = r.Points.Skip(k + 1).ToList();
        if (tail.Count > 0 && Vector2.Distance(P(tail[0]), pFar) < 2) tail.RemoveAt(0);
        int removed = k + 1, added = 3;
        r.Points = head.Concat(tail).ToList();
        int shift = added - removed;
        foreach (var x in r.Runs) { x.From = Math.Max(0, x.From + (x.From > 0 ? shift : 0)); x.To = Math.Max(1, x.To + shift); }
        r.Runs[0].From = 0; r.Runs[^1].To = r.Points.Count - 1;
        r.Runs = r.Runs.Where(x => x.To > x.From).ToList();
        r.LengthM = Interchanges.ArcLengthOf(r);
        if (!t.AtStart) Connector.Reverse(r);
        FlatSteepened++;
        return true;
    }
    public const float FlatBend = 25f;
    public static int FlatSteepened;

    public const float MoveMax = 60f;
    private static long synthField = -1_900_000;

    /// <summary>Feldweg <paramref name="t"/> an Knoten <paramref name="node"/>: Einmündung auf dem Straßenarm, zu dem er
    /// hinführt, an ein gerades Stück 15…<see cref="MoveMax"/> m weiter rücken (Straße dort geteilt) und die letzten
    /// <see cref="FlatBend"/> m des Feldwegs senkrecht dorthin führen.</summary>
    public const float HairpinLen = 25f;
    /// <summary>Ersetzt die ersten Meter des Feldwegs durch einen Bogen, der in Straßenrichtung beginnt.</summary>
    private static bool Hairpin((RoadEntry R, bool AtStart) rd, (RoadEntry R, bool AtStart) t)
    {
        var r = t.R;
        if (Interchanges.ArcLengthOf(r) < HairpinLen + 15) return false;
        bool rev = !t.AtStart;
        if (rev) Connector.Reverse(r);
        try
        {
            var p0 = r.Points[0];
            var save = r.Points.ToList(); var saveRuns = r.Runs.Select(x => (x.From, x.To)).ToList(); var runs0 = r.Runs.ToList();
            if (!Interchanges.TrimStartExact(r, HairpinLen) || r.Points.Count < 2)
            {
                r.Points = save; r.Runs = runs0;
                for (int i = 0; i < runs0.Count; i++) (runs0[i].From, runs0[i].To) = saveRuns[i];
                return false;
            }
            var q = r.Points[0]; var q1 = r.Points[1];
            var din = -Away(rd.R, rd.AtStart);
            var e = Vector2.Normalize(new Vector2((float)(q1[0] - q[0]), (float)(q1[2] - q[2])));
            float L = HairpinLen / 2.5f;
            var P0 = new Vector2((float)p0[0], (float)p0[2]); var P3 = new Vector2((float)q[0], (float)q[2]);
            var P1 = P0 + din * L; var P2 = P3 - e * L;
            var pts = new List<double[]>();
            const int N = 6;
            for (int i = 0; i < N; i++)
            {
                float u = i / (float)N, w = 1 - u;
                var bz = w * w * w * P0 + 3 * w * w * u * P1 + 3 * w * u * u * P2 + u * u * u * P3;
                pts.Add([bz.X, p0[1] + (q[1] - p0[1]) * u, bz.Y]);
            }
            r.Points = pts.Concat(r.Points).ToList();
            foreach (var x in r.Runs) { if (x.From > 0) x.From += N; x.To += N; }
            return true;
        }
        finally { if (rev) Connector.Reverse(r); }
    }

    /// <summary>Feldweg-Anfang an Punkt <paramref name="to"/> (Knoten <paramref name="node"/>) verlegen, die ersten
    /// <see cref="FlatBend"/> m dorthin gebogen.</summary>
    private static bool RetargetTrack((RoadEntry R, bool AtStart) t, Vector2 to, long node, Vector2 armN, List<RoadEntry> roads)
    {
        var tr = t.R;
        double len = Interchanges.ArcLengthOf(tr);
        if (len < FlatBend + 15) return false;
        if (!t.AtStart) Connector.Reverse(tr);
        try
        {
            // Bogen so lang, wie Feldweg und Umgebung zulassen: erst gerade auf der Armachse (Übergang), dann eine
            // Bezierkurve zurück auf den Feldweg. Längster Bogen ohne andere Straße näher als RetargetClear m.
            var others = roads.Where(r => r != tr).SelectMany(r => r.Points.Select(P)).ToList();
            float straight = FieldTransLength + 2;
            var a = to + armN * straight;
            for (float bend = MathF.Min(RetargetMaxBend, (float)len - 15); bend >= FlatBend; bend -= 5)
            {
                var pFar = PointAlong(tr, true, bend);
                var pBack = PointAlong(tr, true, bend + 5);
                var dirFar = Vector2.Normalize(pFar - pBack);          // Richtung zum Knoten hin
                float span = Vector2.Distance(a, pFar);
                if (span < 5) continue;
                var c1 = a + armN * (span * 0.4f);
                var c2 = pFar + dirFar * (span * 0.4f);
                var curve = new List<Vector2>();
                for (int k = 1; k < 8; k++)
                {
                    float u = k / 8f, v = 1 - u;
                    curve.Add(v * v * v * a + 3 * v * v * u * c1 + 3 * v * u * u * c2 + u * u * u * pFar);
                }
                bool clear = curve.All(q => others.All(o => Vector2.DistanceSquared(o, q) > RetargetClear * RetargetClear
                                                         || Vector2.DistanceSquared(o, to) < 20 * 20));
                if (!clear && bend > FlatBend) continue;
                float yFar = HeightAt(tr, true, bend);
                double acc = 0; int k0 = 0;
                while (k0 < tr.Points.Count - 1 && acc + Dist(tr.Points[k0], tr.Points[k0 + 1]) <= bend) { acc += Dist(tr.Points[k0], tr.Points[k0 + 1]); k0++; }
                var tail = tr.Points.Skip(k0 + 1).ToList();
                if (tail.Count > 0 && Vector2.Distance(P(tail[0]), pFar) < 2) tail.RemoveAt(0);
                var y0 = tr.Points[0][1];
                var head = new List<double[]> { new double[] { to.X, y0, to.Y }, new double[] { a.X, y0, a.Y } };
                float total = straight + span;
                for (int k = 0; k < curve.Count; k++)
                {
                    float fr = (straight + span * (k + 1) / 8f) / total;
                    head.Add(new double[] { curve[k].X, y0 + (yFar - y0) * fr, curve[k].Y });
                }
                head.Add(new double[] { pFar.X, yFar, pFar.Y });
                int shift = head.Count - (k0 + 1);
                tr.Points = head.Concat(tail).ToList();
                foreach (var run in tr.Runs) { if (run.From > 0) run.From += shift; run.To += shift; }
                tr.Runs[0].From = 0; tr.Runs[^1].To = tr.Points.Count - 1;
                tr.Runs = tr.Runs.Where(run => run.To > run.From).ToList();
                tr.Start = new EndInfo { Kind = "node", OsmNode = node };
                tr.LengthM = Interchanges.ArcLengthOf(tr);
                RetargetBends.Add(bend);
                if (Environment.GetEnvironmentVariable("OSM2ETS_RETDBG") == "1")
                    Console.Error.WriteLine($"RETDBG {tr.Id} armN {armN} " + string.Join(" ", tr.Points.Take(14).Select(q => $"({q[0]:0.0},{q[2]:0.0})")));
                return true;
            }
            return false;
        }
        finally { if (!t.AtStart) Connector.Reverse(tr); }
    }
    public const float RetargetMaxBend = 70f, RetargetClear = 6f;
    public static readonly List<float> RetargetBends = [];
    public const float StaggerMax = 15f;
    public static bool UseStaggerTee = Environment.GetEnvironmentVariable("OSM2ETS_STAGGER_T") != "0";
    public static bool UseDirtCross = Environment.GetEnvironmentVariable("OSM2ETS_DIRT_X") != "0";
    // Kreuzung Landstraße × Zufahrt/Feldweg auf beiden Seiten: „ger r1 narrow x r1 enter“ – Landstraße in voller Breite
    // (Knoten 1/3), zwei schmale Einfahrten 5 m versetzt (Knoten 0/2). v375: ger_r1_dirt_cross_junction (ganze Fläche
    // unbefestigt), v376: ger_r1_minim_x_r1_minim (verengt auch die Landstraße).
    public static readonly Def XDIRT = new(new("mod_ger_44", "/prefab2/cross_temp/ger/ger_r1_narrow_x_r1_enter_tmpl.ppd", "clean", "ger_1"), [1, 3], [0, 2]);

    private static bool MoveTrackJunction(List<RoadEntry> roads, long node, (RoadEntry R, bool AtStart) t, List<(RoadEntry R, bool AtStart)> m, int forceArm = -1, float dMin = 15, float rest = 30, Func<(RoadEntry R, bool AtStart), float, bool>? ok = null)
    {
        if (Interchanges.ArcLengthOf(t.R) < FlatBend + 30) return false;
        var pFar0 = PointAlong(t.R, t.AtStart, FlatBend);
        var nodeP = P(t.AtStart ? t.R.Points[0] : t.R.Points[^1]);
        var dir = Vector2.Normalize(pFar0 - nodeP);
        // Arm, auf den der Feldweg am steilsten trifft (läuft er neben einem Arm her, kommt er an den anderen)
        var arm = forceArm >= 0 ? m[forceArm]
            : MathF.Abs(Vector2.Dot(dir, Away(m[0].R, m[0].AtStart))) <= MathF.Abs(Vector2.Dot(dir, Away(m[1].R, m[1].AtStart))) ? m[0] : m[1];
        double alen = Interchanges.ArcLengthOf(arm.R);
        bool dbgM = Environment.GetEnvironmentVariable("OSM2ETS_MOVEDBG") == "1";
        if (dbgM) Console.Error.WriteLine($"MOVEDBG {node} arm {arm.R.Id} alen {alen:0} dMin {dMin} rest {rest}");
        for (float d = dMin; d <= MathF.Min(MoveMax, (float)alen - rest); d += 2)
        {
            if (ok is not null && !ok(arm, d)) continue;
            var x = PointAlong(arm.R, arm.AtStart, d);
            var tb = x - PointAlong(arm.R, arm.AtStart, d - 8); var tf = PointAlong(arm.R, arm.AtStart, d + 8) - x;
            if (tb.LengthSquared() < 1 || tf.LengthSquared() < 1) continue;
            tb = Vector2.Normalize(tb); tf = Vector2.Normalize(tf);
            if (Vector2.Dot(tb, tf) < MathF.Cos(10 * MathF.PI / 180)) continue;           // nicht gerade genug
            var nrm = new Vector2(-tf.Y, tf.X);
            if (Vector2.Dot(nrm, pFar0 - x) < 0) nrm = -nrm;
            if (Vector2.Dot(nrm, pFar0 - x) < 8) continue;                                  // Feldweg-Punkt zu nah an der Straße
            var q = x + nrm * (FlatBend * 0.45f);
            // Anfahrt vom Feldweg zu q: höchstens 100° Knick gegen den weiteren Feldweg
            var back = PointAlong(t.R, t.AtStart, FlatBend + 8);
            var din = Vector2.Normalize(pFar0 - back); var dq = q - pFar0;
            if (MathF.Abs(Vector2.Dot(din, tf)) > MathF.Cos(25 * MathF.PI / 180)) return false;   // Feldweg läuft neben der Straße her
            if (dbgM) Console.Error.WriteLine($"MOVEDBG  d {d} x {x} straight {Vector2.Dot(tb, tf):0.00} side {Vector2.Dot(nrm, pFar0 - x):0.0} par {Vector2.Dot(din, tf):0.00} turn {(dq.LengthSquared() > 1 ? Vector2.Dot(din, Vector2.Normalize(dq)) : 1):0.00}");
            if (dq.LengthSquared() > 1 && Vector2.Dot(din, Vector2.Normalize(dq)) < MathF.Cos(100 * MathF.PI / 180)) continue;
            // ausführen: Straßenarm bei d teilen
            if (!arm.AtStart) Connector.Reverse(arm.R);
            long nx = synthField--;
            float yx = HeightAt(arm.R, true, d);
            var far = SplitAtArc(arm.R, d, nx);
            if (far is null) { if (!arm.AtStart) Connector.Reverse(arm.R); return false; }
            far.Id = arm.R.Id + "f";
            roads.Add(far);
            // Feldweg: Anfang an x statt am Knoten
            var tr = t.R;
            if (!t.AtStart) Connector.Reverse(tr);
            float yFar = HeightAt(tr, true, FlatBend);
            double acc = 0; int k = 0;
            while (k < tr.Points.Count - 1 && acc + Dist(tr.Points[k], tr.Points[k + 1]) <= FlatBend) { acc += Dist(tr.Points[k], tr.Points[k + 1]); k++; }
            var tail = tr.Points.Skip(k + 1).ToList();
            if (tail.Count > 0 && Vector2.Distance(P(tail[0]), pFar0) < 2) tail.RemoveAt(0);
            var head = new List<double[]> { new double[] { x.X, yx, x.Y }, new double[] { q.X, yx + (yFar - yx) * 0.45, q.Y }, new double[] { pFar0.X, yFar, pFar0.Y } };
            int shift = head.Count - (k + 1);
            tr.Points = head.Concat(tail).ToList();
            foreach (var run in tr.Runs) { if (run.From > 0) run.From += shift; run.To += shift; }
            tr.Runs[0].From = 0; tr.Runs[^1].To = tr.Points.Count - 1;
            tr.Runs = tr.Runs.Where(run => run.To > run.From).ToList();
            tr.Start = new EndInfo { Kind = "node", OsmNode = nx };
            tr.LengthM = Interchanges.ArcLengthOf(tr);
            if (!t.AtStart) Connector.Reverse(tr);
            return true;
        }
        return false;
    }

    /// <summary>Winzige angeschnittene Stücke (unter <see cref="CutStubMax"/> m, ein Ende offen „cut“) an einem Knoten mit
    /// weiteren Straßen entfallen: Sie verhindern dort das Kreuzungs-Prefab (Arm zu kurz) – etwa wenn die Pipeline eine
    /// Straße 2 m hinter dem Knoten abschneidet, an dem sie in OSM als Feldweg weitergeht. Danach hängen die übrigen
    /// Straßen dort direkt aneinander bzw. als Feldweg-Einmündung.</summary>
    private static void DropCutStubs(List<RoadEntry> roads, List<string> warnings)
    {
        var count = new Dictionary<long, int>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e is { Kind: "node", OsmNode: long id }) count[id] = count.GetValueOrDefault(id) + 1;
        var drop = roads.Where(r => !r.Closed && Interchanges.ArcLengthOf(r) < CutStubMax
            && (r.Start?.Kind == "cut" && r.End is { Kind: "node", OsmNode: long b } && count.GetValueOrDefault(b) >= 3
                || r.End?.Kind == "cut" && r.Start is { Kind: "node", OsmNode: long a } && count.GetValueOrDefault(a) >= 3)).ToList();
        foreach (var r in drop) roads.Remove(r);
        if (drop.Count > 0)
            warnings.Add($"Info: {drop.Count} winzige angeschnittene Straßenstücke an Kreuzungen entfernt (unter {CutStubMax:0} m: {string.Join(", ", drop.Select(r => r.Id))})");
    }
    public const float CutStubMax = 6f;

    public static bool UseForkShift = Environment.GetEnvironmentVariable("OSM2ETS_NO_FORK_SHIFT") is null;
    public static int ForksShifted;
    public const float MaxForkShift = 120f;
    private static readonly HashSet<long> ShiftedForks = [];

    /// <summary>
    /// Gabelung (Stamm und zwei fast parallele Äste, z. B. zweibahnige Rampe teilt sich in zwei
    /// Einbahnstraßen, ch_42029): Am OSM-Knoten liegen die Äste noch fast aufeinander, die Astknoten des
    /// Prefabs aber schon um ihren Abstand auseinander – ein Ast lief in einer S-Kurve zurück. Wie bei
    /// den Ausfahrten wandert die Gabelung entlang der Äste, bis diese so weit auseinander sind wie die
    /// Astknoten. Der Stamm wird auf der Mittellinie zwischen den Ästen bis dorthin verlängert.
    /// </summary>
    private static void ShiftFork(Plan p, Vector3[] local)
    {
        if (!ShiftedForks.Add(p.OsmNode)) return;   // Prepare kann mehrfach laufen
        // nur echte Gabelungen (Einbahn-Äste, z. B. Rampen); an gewöhnlichen Einmündungen von
        // Straßen mit Gegenverkehr bleibt das Prefab am OSM-Knoten (sonst wanderte die Einmündung
        // einer Zufahrt 80 m die Zufahrt entlang und ihr Bogen ging verloren)
        if (p.Arms.Any(a => !(a.Road.Runs[0].Oneway || a.Road.Runs[^1].Oneway))) return;
        int trunkNode = p.Def.Side[0];
        var br = Enumerable.Range(0, local.Length).Where(k => k != trunkNode).ToArray();
        if (br.Length != 2) return;
        var l1 = new Vector2(local[br[0]].X, local[br[0]].Z); var l2 = new Vector2(local[br[1]].X, local[br[1]].Z);
        float w = Vector2.Distance(l1, l2);
        float half = Vector2.Distance(new Vector2(local[trunkNode].X, local[trunkNode].Z), (l1 + l2) / 2) / 2;
        int ia = -1, ib = -1; float best = float.MaxValue;
        for (int i = 0; i < 3; i++) for (int j = i + 1; j < 3; j++)
        {
            float a = MathF.Abs(Wrap(Ang(p.Arms[i].Away) - Ang(p.Arms[j].Away)));
            if (a < best) { best = a; ia = i; ib = j; }
        }
        if (best * 180 / MathF.PI > 45) return;
        int it = 3 - ia - ib;
        var trunk = p.Arms[it].Road; var A = p.Arms[ia].Road; var B = p.Arms[ib].Road;
        if (A == trunk || B == trunk || A == B) return;
        bool aS = StartsAt(A, p.Anchor), bS = StartsAt(B, p.Anchor), tS = StartsAt(trunk, p.Anchor);
        var pa = Line(A, aS); var pb = Line(B, bS);
        float la = Arc(pa), lb = Arc(pb);
        float found = -1;
        for (float sh = 0; sh <= MathF.Min(MaxForkShift, MathF.Min(la, lb) - half - 30); sh += 1f)
        {
            // Astknoten liegen etwa half hinter der Mitte des Prefabs
            var q = PointAt(pa, sh + half);
            if (DistLine(pb, q) >= w) { found = sh; break; }
        }
        if (found < 5) return;
        // Mittellinie zwischen den Ästen vom Knoten bis found (alle 5 m)
        var y0 = p.Anchor.Y;
        var mid = new List<double[]>();
        for (float s0 = 0; ; s0 = MathF.Min(s0 + 5, found))
        {
            var qa = PointAt(pa, s0); var qb = PointAt(pb, ArcAtNearest(pb, qa));
            var m = (qa + qb) / 2;
            float y = HeightAt(A, aS, s0);
            mid.Add([m.X, y, m.Y]);
            if (s0 >= found) break;
        }
        float sb = ArcAtNearest(pb, PointAt(pa, found));
        CutNear(A, aS, found);
        CutNear(B, bS, sb);
        // Äste beginnen jetzt an ihren Schnittpunkten; der neue Knoten liegt auf der Mittellinie:
        // Astanfänge auf den Mittelpunkt ziehen wäre falsch (die Arme enden an den Prefab-Knoten) –
        // die Arme werden später ohnehin auf die Knoten gekürzt
        mid[0] = tS ? trunk.Points[0] : trunk.Points[^1];
        AppendAtNode(trunk, tS, mid);
        var np = mid[^1];
        // Astanfänge an den neuen Knoten heranführen (sonst Lücke zwischen Ast und Knoten)
        Prepend(A, aS, np); Prepend(B, bS, np);
        p.Anchor = new Vector3((float)np[0], (float)np[1], (float)np[2]);
        p.Arms = p.Arms.Select(a => new Arm(a.Road, Away(a.Road, StartsAt(a.Road, p.Anchor)))).ToArray();
        ForksShifted++;
        if (Environment.GetEnvironmentVariable("OSM2ETS_IPROBE") is not null)
            Console.Error.WriteLine($"FORKSHIFT {p.OsmNode} {found:0} m (w {w:0.0}, half {half:0.0}) anchor ({np[0]:0.0},{np[2]:0.0})");
    }

    internal static float HeightAt(RoadEntry r, bool fromStart, float s)
    {
        var pts = fromStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        for (int i = 1; i < pts.Count; i++)
        {
            double d = Dist(pts[i - 1], pts[i]);
            if (s <= d) return (float)(pts[i - 1][1] + (pts[i][1] - pts[i - 1][1]) * (d > 0 ? s / d : 0));
            s -= (float)d;
        }
        return (float)pts[^1][1];
    }

    /// <summary>Setzt am Knoten-Ende einen neuen ersten Punkt davor (gleicher Lauf).</summary>
    private static void Prepend(RoadEntry r, bool atStart, double[] q)
    {
        if (atStart)
        {
            r.Points.Insert(0, (double[])q.Clone());
            foreach (var x in r.Runs) { if (x.From > 0) x.From++; x.To++; }
            r.Runs[0].From = 0;
        }
        else
        {
            r.Points.Add((double[])q.Clone());
            r.Runs[^1].To = r.Points.Count - 1;
        }
    }

    private static List<Vector2> Line(RoadEntry r, bool fromStart)
    {
        var l = r.Points.Select(P).ToList();
        if (!fromStart) l.Reverse();
        return l;
    }

    private static float Arc(List<Vector2> l) { float a = 0; for (int i = 1; i < l.Count; i++) a += Vector2.Distance(l[i - 1], l[i]); return a; }

    private static Vector2 PointAt(List<Vector2> l, float s)
    {
        for (int i = 1; i < l.Count; i++)
        {
            float d = Vector2.Distance(l[i - 1], l[i]);
            if (s <= d) return Vector2.Lerp(l[i - 1], l[i], d > 0 ? s / d : 0);
            s -= d;
        }
        return l[^1];
    }

    private static float DistLine(List<Vector2> l, Vector2 q)
    {
        float best = float.MaxValue;
        for (int i = 1; i < l.Count; i++)
        {
            var a = l[i - 1]; var ab = l[i] - a; float l2 = ab.LengthSquared();
            float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
            best = MathF.Min(best, Vector2.Distance(q, a + ab * t));
        }
        return best;
    }

    private static float ArcAtNearest(List<Vector2> l, Vector2 q)
    {
        float best = float.MaxValue, at = 0, acc = 0;
        for (int i = 1; i < l.Count; i++)
        {
            var a = l[i - 1]; var ab = l[i] - a; float l2 = ab.LengthSquared(), len = MathF.Sqrt(l2);
            float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
            float d = Vector2.Distance(q, a + ab * t);
            if (d < best) { best = d; at = acc + t * len; }
            acc += len;
        }
        return at;
    }

    /// <summary>Service-Weg, der ein Stück weit Einbahnstraße ist: Punkt der Grenze, Läufe davor und danach, Anfang und Ende. Der
    /// Anschlussbogen an einer Kreuzung ersetzt sonst den kurzen letzten Lauf durch den davor (<see cref="KeepOneway"/>).</summary>
    public sealed record OnewayPart(RoadEntry R, Vector2 At, RunEntry Before, RunEntry After, Vector2 Start, Vector2 End);

    public static List<OnewayPart> OnewayParts(List<RoadEntry> roads) =>
        [.. roads.Where(r => !r.Closed && r.Runs.Count == 2 && r.Runs.All(x => x.Highway == "service") && r.Runs[0].Oneway != r.Runs[1].Oneway)
            .Select(r => new OnewayPart(r, P(r.Points[r.Runs[1].From]), r.Runs[0], r.Runs[1], P(r.Points[0]), P(r.Points[^1])))];

    /// <summary>Verlorene Einbahn-Abschnitte wieder herstellen: am Punkt, der der alten Grenze am nächsten liegt.</summary>
    public static int KeepOneway(List<RoadEntry> roads, List<OnewayPart> parts)
    {
        int n = 0;
        foreach (var (r, at, before, after, start, end) in parts)
        {
            if (!roads.Contains(r) || r.Runs.Count != 1 || r.Points.Count < 3 || Vector2.Distance(P(r.Points[0]), start) > Vector2.Distance(P(r.Points[0]), end)) continue;
            int k = Enumerable.Range(1, r.Points.Count - 2).MinBy(i => Vector2.Distance(P(r.Points[i]), at));
            r.Runs = [before.Span(0, k), after.Span(k, r.Points.Count - 1)]; n++;
        }
        return n;
    }

    private static List<double[]> CutNear(RoadEntry r, bool atStart, float s)
    {
        if (!atStart) Reverse(r);
        var pts = r.Points; double acc = 0; int k = 0;
        while (k < pts.Count - 2 && acc + Dist(pts[k], pts[k + 1]) < s) { acc += Dist(pts[k], pts[k + 1]); k++; }
        double seg = Dist(pts[k], pts[k + 1]), t = seg > 0 ? Math.Clamp((s - acc) / seg, 0, 1) : 0;
        var a = pts[k]; var b = pts[k + 1];
        var cut = new[] { a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t };
        var piece = pts.Take(k + 1).Append(cut).ToList();
        r.Points = new List<double[]> { cut }.Concat(pts.Skip(k + 1)).ToList();
        r.Runs = r.Runs.Where(x => x.To > k).Select(x => { x.From = Math.Max(0, x.From - k); x.To -= k; return x; }).ToList();
        r.Runs[0].From = 0; r.Runs[^1].To = r.Points.Count - 1;
        if (!atStart) Reverse(r);
        return piece;
    }

    private static void AppendAtNode(RoadEntry r, bool atStart, List<double[]> piece)
    {
        if (!atStart) Reverse(r);
        var add = piece.Skip(1).Reverse().ToList();
        int n = add.Count;
        r.Points = add.Concat(r.Points).ToList();
        foreach (var x in r.Runs) { if (x.From > 0) x.From += n; x.To += n; }
        r.Runs[0].From = 0;
        if (!atStart) Reverse(r);
    }

    private static void Reverse(RoadEntry r)
    {
        int last = r.Points.Count - 1;
        r.Points.Reverse();
        foreach (var x in r.Runs) { int f = x.From; x.From = last - x.To; x.To = last - f; x.SwapDirections(); }
        r.Runs.Reverse();
    }

    private static double Dist(double[] a, double[] b) => Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[2] - a[2], 2));

    /// <summary>Plan für eine Universal-Gabelung am Ende eines einspurigen Rechtsabbiegers: Abzweig
    /// (<paramref name="leaving"/>) aus der zweispurigen Richtung oder Einfädeln in die einspurige.</summary>
    internal static Plan? SlipPlan(List<RoadEntry> roads, RoadEntry slip, long node, bool leaving, bool at)
    {
        var ends = new List<(RoadEntry R, bool AtStart)>();
        foreach (var o in roads)
            foreach (var st in new[] { true, false })
                if ((st ? o.Start : o.End)?.OsmNode == node) ends.Add((o, st));
        if (ends.Count != 3) return null;
        var main = ends.Where(e => e.R != slip).ToList();
        if (main.Count != 2) return null;
        var sAway = Away(slip, leaving);
        if (sAway.LengthSquared() < 0.5f) return null;
        foreach (var (feed, cont) in new[] { (main[0], main[1]), (main[1], main[0]) })
        {
            var fr = feed.AtStart ? feed.R.Runs[0] : feed.R.Runs[^1];
            var cr = cont.AtStart ? cont.R.Runs[0] : cont.R.Runs[^1];
            if (fr.Oneway || cr.Oneway) continue;
            int? fIn = feed.AtStart ? fr.LanesBackward : fr.LanesForward, fOut = feed.AtStart ? fr.LanesForward : fr.LanesBackward;
            int? cIn = cont.AtStart ? cr.LanesBackward : cr.LanesForward, cOut = cont.AtStart ? cr.LanesForward : cr.LanesBackward;
            fIn ??= 1; fOut ??= 1; cIn ??= 1; cOut ??= 1;
            bool ok = at ? (fIn == 1 && fOut == 1 && cIn == 1 && cOut == 1 && Class21(fr) == 1 && Class21(cr) == 1)
                : leaving ? (fIn >= 2 && cOut >= 2 && fOut == 1 && cIn == 1)
                          : (fIn == 1 && cOut == 1 && fOut >= 2 && cIn >= 2);
            if (!ok) continue;
            var fa = Away(feed.R, feed.AtStart); var ca = Away(cont.R, cont.AtStart);
            if (fa.LengthSquared() < 0.5f || ca.LengthSquared() < 0.5f) continue;
            if (Vector2.Dot(fa, ca) > -0.8f) continue;                   // durchgehend
            var h = -fa;                                                // Fahrtrichtung zum Knoten
            var right = new Vector2(-h.Y, h.X);
            var sDir = leaving ? sAway : sAway;
            if (Vector2.Dot(sDir, right) < 0.15f) continue;              // Abzweig rechts
            if (leaving ? Vector2.Dot(sAway, ca) < 0.5f : Vector2.Dot(sAway, fa) < 0.5f) continue; // spitzer Winkel
            float lf = ArcLen(feed.R), lc = ArcLen(cont.R);
            float longArm = leaving ? lf : lc, shortArm = leaving ? lc : lf;
            if (longArm < UnForkLen || shortArm < UnForkShort || ArcLen(slip) < 2 * UnForkShort) continue;
            var anc = MapWriter.ToVector(feed.AtStart ? feed.R.Points[0] : feed.R.Points[^1]);
            var af = new Arm(feed.R, fa); var ac = new Arm(cont.R, ca); var asl = new Arm(slip, sAway);
            return leaving
                ? new Plan { OsmNode = node, Anchor = anc, Def = at ? ATDIV : UNDIV, Arms = [af, ac, asl], ForceNodes = [0, 1, 2] }
                : new Plan { OsmNode = node, Anchor = anc, Def = at ? ATMRG : UNMRG, Arms = [af, ac, asl], ForceNodes = [2, 0, 1] };
        }
        return null;
    }
    private static float ArcLen(RoadEntry r)
    {
        float s = 0;
        for (int i = 1; i < r.Points.Count; i++)
            s += Vector2.Distance(new((float)r.Points[i - 1][0], (float)r.Points[i - 1][2]), new((float)r.Points[i][0], (float)r.Points[i][2]));
        return s;
    }

    /// <summary>Bezugspunkt des Prefabs, der auf den OSM-Knoten gelegt wird: Kreuzungsmitte; bei den
    /// Universal-Gabelungen die Stelle an der Hauptstraße, wo der Abzweig ansetzt (8 m vom Ende an dessen Seite).</summary>
    private static Vector3 PlanCenter(Plan p, IReadOnlyList<Vector3> pos, Quaternion rot)
    {
        if (p.Def == FSPLIT || p.Def == FJOIN || p.Def == SPLIT2) return (pos[0] + pos[1] + pos[2]) / 3;
        if (RestAreas.Is(p.Def)) return RestAreas.Center(p.Def, pos);
        if (p.Def == GASR) return (pos[0] + pos[1]) / 2;
        if (p.Def == GASB) return pos[0];
        if (DepotOf(p.Def) is { } dd) return pos[dd.Entrance];
        if (p.Def == FORK21 || p.Def == DROP21 || p.Def == HATCH11)
        {
            // längs: Mitte des Übergangs; quer: auf der Achse der Landstraße (Knoten 1). Die 2+1-Seite
            // (Knoten 0) liegt im Prefab schon um eine halbe Spur seitlich – wie die versetzte 2+1-Straße.
            // Querabstand Knoten 1 ↔ Mitte in Prefab-Koordinaten (x): ch_42001 (0,25−2,50)/2, mod_ger_101 (0,25+2,25)/2,
            // mod_ger_99 (−2,25+2,375)/2
            float lx = p.Def == FORK21 ? (0.254f - 2.5f) / 2 : p.Def == DROP21 ? (0.25f + 2.25f) / 2 : (-2.25f + 2.375f) / 2;
            var xw = Vector3.Transform(Vector3.UnitX, rot); xw.Y = 0;
            return (pos[0] + pos[1]) / 2 + Vector3.Normalize(xw) * lx;
        }
        if (p.Def == UNDIV || p.Def == UNMRG || p.Def == ATDIV || p.Def == ATMRG)
        {
            var near = pos[p.Def == UNDIV || p.Def == ATDIV ? 1 : 2]; var far = pos[0];
            return near + Vector3.Normalize(far - near) * 8f;
        }
        if (IsSide50(p.Def))
        {
            return pos[1];   // breites Ende am Knoten, den LaneCentering schon um eine halbe Spur versetzt hat
        }
        if (p.Def == B2BT)
        {
            // Knoten 1 liegt um eine Spur (4,5 m) seitlich: auf der Achse des Landstraßen-Knotens bleiben
            var xw = Vector3.Transform(Vector3.UnitX, rot); xw.Y = 0;
            return (pos[0] + pos[1]) / 2 - Vector3.Normalize(xw) * 2.25f;
        }
        // Knick am Wechsel: Schotterseite an den Knick, der Übergang liegt noch auf der Geraden der Straße
        if (IsSurfaceChange(p.Def) && Vector2.Dot(p.Arms[0].Away, p.Arms[1].Away) > -0.9f) return pos[0];
        return (pos[p.Def.Through[0]] + pos[p.Def.Through[1]]) / 2;
    }

    private const float AwayReach = 40f;
    private static Vector2 Away(RoadEntry r, bool atStart) => AwayWithin(r, atStart, AwayReach);

    /// <summary>Erstes Stück (m) eines schmalen Wegs, dessen Richtung an der Einmündung genügt (aus: OSM2ETS_NO_FIRSTLEG=1).</summary>
    private const float FirstLeg = 9f;
    private static readonly bool UseFirstLeg = Environment.GetEnvironmentVariable("OSM2ETS_NO_FIRSTLEG") != "1";

    /// <summary>Abweichung (Grad) eines Arms von der Prefab-Knotenrichtung für die Bogenlänge:
    /// die kleinere aus Richtung über 40 m und über die ersten 12 m. Biegt eine Straße direkt
    /// hinter der Einmündung eng ab (Haarnadel einer Zufahrt), passt ihr Anfang zum Prefab –
    /// dann kein langer Ausgleichsbogen, der die Haarnadel durch einen weiten Bogen ersetzt.</summary>
    private static float ArmDev(Arm a, Vector2 outDir, float rot, Vector3 anchor)
    {
        float Dev(Vector2 v) => v == Vector2.Zero ? 999f : MathF.Abs(Wrap(Ang(v) - Ang(outDir) - rot)) * 180 / MathF.PI;
        bool st = StartsAt(a.Road, anchor); float dev = MathF.Min(Dev(a.Away), Dev(AwayWithin(a.Road, st, 12)));
        // schmaler Weg, der quer abgeht und gleich dahinter um die Ecke biegt: sein erstes Stück zählt
        if (UseFirstLeg && a.Road.Runs[st ? 0 : ^1] is var x && (x.Narrow || x.Highway is "service" or "track") && Interchanges.ArcLengthOf(a.Road) > 2 * FirstLeg) dev = MathF.Min(dev, Dev(PointAlong(a.Road, st, FirstLeg) - PointAlong(a.Road, st, 0)));
        return dev;
    }

    /// <summary>Zwischenpunkte einfügen, damit kein Abschnitt länger als <paramref name="max"/> m ist
    /// (Laufgrenzen werden mitverschoben).</summary>
    internal static void Densify(RoadEntry r, float max)
    {
        var pts = r.Points;
        for (int i = pts.Count - 2; i >= 0; i--)
        {
            double len = Math.Sqrt(Math.Pow(pts[i + 1][0] - pts[i][0], 2) + Math.Pow(pts[i + 1][2] - pts[i][2], 2));
            int k = (int)Math.Ceiling(len / max) - 1;
            if (k <= 0) continue;
            var a = pts[i]; var b = pts[i + 1];
            var add = Enumerable.Range(1, k).Select(j => { double t = j / (double)(k + 1); return new[] { a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2]) }; }).ToList();
            pts.InsertRange(i + 1, add);
            foreach (var x in r.Runs) { if (x.From > i) x.From += k; if (x.To > i) x.To += k; }
        }
    }

    /// <summary>Punkt <paramref name="s"/> m entlang der Straße vom genannten Ende.</summary>
    internal static Vector2 PointAlong(RoadEntry r, bool atStart, float s)
    {
        var l = r.Points.Select(P).ToList();
        if (!atStart) l.Reverse();
        float acc = 0;
        for (int i = 1; i < l.Count; i++)
        {
            float d = Vector2.Distance(l[i - 1], l[i]);
            if (acc + d >= s) return l[i - 1] + (l[i] - l[i - 1]) * ((s - acc) / d);
            acc += d;
        }
        return l[^1];
    }

    internal static Vector2 AwayWithin(RoadEntry r, bool atStart, float dist)
    {
        var p = r.Points;
        Vector2 a = atStart ? P(p[0]) : P(p[^1]);
        int i = atStart ? 1 : p.Count - 2;
        Vector2 b = a;
        while (i >= 0 && i < p.Count)
        {
            b = P(p[i]);
            if (Vector2.Distance(a, b) > dist) break;
            i += atStart ? 1 : -1;
        }
        var v = b - a;
        return v.LengthSquared() > 1e-6f ? Vector2.Normalize(v) : Vector2.Zero;
    }

    /// <summary>Richtung von Schleifen nach ihrem Anfang (aus: OSM2ETS_NO_LOOPAWAY=1); eine Straße, die so viel länger ist als der Abstand ihrer Enden, ist eine.</summary>
    static readonly bool UseLoopAway = Environment.GetEnvironmentVariable("OSM2ETS_NO_LOOPAWAY") != "1";
    const float LoopArc = 1.5f, LoopSpare = 10f;

    /// <summary>Schleife, die nach wenigen Metern zurückkommt (Wendeschleife zwischen zwei Kreuzungen): Ihr Ende liegt nicht in der Richtung, in der sie abgeht.
    /// Diese reicht bis dorthin, wo sie umkehrt; null, wenn die Straße keine Schleife ist.</summary>
    static Vector2? LoopAway(RoadEntry r, bool atStart)
    {
        var l = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList(); Vector2 a = l[0], b = a;
        if (!UseLoopAway || l.Any(q => Vector2.Distance(a, q) > AwayReach + LoopSpare) || Interchanges.ArcLengthOf(r) < LoopArc * Vector2.Distance(a, l[^1])) return null;
        Vector2? first = null;      // die ersten Meter: Eine rund laufende Schleife dreht je Stück nur wenig gegen die Sehne, kommt aber ebenso zurück
        foreach (var q in l.Skip(1))
        {
            Vector2 step = q - b, so = b - a;
            if (so.Length() > 6 && step.LengthSquared() > 1e-6f)
            {
                first ??= Vector2.Normalize(so); var dir = Vector2.Normalize(step);
                if (Vector2.Dot(Vector2.Normalize(so), dir) < 0.5f || Vector2.Dot(first.Value, dir) < 0.5f) break;
            }
            b = q;
        }
        return Vector2.Distance(a, b) > 0.1f ? Vector2.Normalize(b - a) : null;
    }

    private static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);

    private static float Ang(Vector2 v) => MathF.Atan2(v.Y, v.X);

    private static float Wrap(float a)
    {
        while (a > MathF.PI) a -= 2 * MathF.PI;
        while (a < -MathF.PI) a += 2 * MathF.PI;
        return a;
    }

    /// <summary>Prefab-Knoten und Richtungen nach außen in Prefab-Koordinaten.</summary>
    internal static Vector3[] LocalNodes(Def d, Interchanges.PpdSource src) =>
        Interchanges.CalibrateNodes(src.Get(d.Prefab.PpdPath), new Token(d.Prefab.Unit), Quaternion.Identity);
    internal static Vector2[] LocalOut(Def d, Interchanges.PpdSource src) =>
        Interchanges.WorldDirectionsOf(src.Get(d.Prefab.PpdPath), LocalNodes(d, src)).Select(v => -new Vector2(v.X, v.Z)).ToArray();

    /// <summary>Wählt Drehung und Knotenzuordnung, prüft Armlängen und kürzt die Straßen.</summary>
    public static bool Prepare(Plan p, Interchanges.PpdSource src, out string? reason)
    {
        reason = null;
        var ppd = src.Get(p.Def.Prefab.PpdPath);
        var unit = new Token(p.Def.Prefab.Unit);
        var local = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
        var localIn = Interchanges.WorldDirectionsOf(ppd, local);
        Vector2 Out(int k) => -new Vector2(localIn[k].X, localIn[k].Z);
        if (IsSide50(p.Def))
        {
            // nach der Landstraße ausrichten, auf der das Teil liegt (die Kreuzung am anderen Ende steht schon)
            var nr = p.Arms[1].Road;
            var u = PointAlong(nr, StartsAt(nr, p.Anchor), MathF.Min(Side50, (float)Interchanges.ArcLengthOf(nr))) - new Vector2(p.Anchor.X, p.Anchor.Z);
            // Knoten 0 liegt eine halbe Spur (2,25 m auf 50 m) neben der Achse durch Knoten 1
            float d = MathF.Atan(2.25f / Side50) * (p.Def == WID50 ? 1 : -1);
            u = new Vector2(u.X * MathF.Cos(d) - u.Y * MathF.Sin(d), u.X * MathF.Sin(d) + u.Y * MathF.Cos(d));
            if (u.LengthSquared() > 1) { u = Vector2.Normalize(u); p.Arms = [new Arm(p.Arms[0].Road, -u), new Arm(nr, u)]; }
        }
        if (UseForkShift && p.Arms.Length == 3 && p.Def.Side.Length == 1 && p.Def.Through.Length == 2 && !RestAreas.IsFork(p.Def) && p.Def != SmallRounds.Tee && p.Def != TwinMerge.Split)
            ShiftFork(p, local);

        // Kandidaten: durchgehende Arme auf Through[0]/[1] (beide Richtungen),
        // Seitenarme auf die Side-Knoten (alle Zuordnungen)
        var sideArms = p.Arms.Skip(2).ToArray();
        var sidePerms = Permutations(p.Def.Side.Length).ToList();
        float bestErr = float.MaxValue;
        ushort[]? bestNodes = null; float bestRot = 0;
        // Tankstelle mit einer Zufahrt: Knoten 0 an die Zufahrt, Anlage geradeaus dahinter
        if (IsSurfaceChange(p.Def)) { bestNodes = [1, 0]; bestRot = Wrap(Ang(p.Arms[0].Away) - Ang(Out(1))); }   // nach der Straße, der Schotterweg biegt ab
        else if (p.Def == GASB) { bestNodes = [0]; bestRot = Wrap(Ang(p.Arms[0].Away) - Ang(Out(0))); }
        else if (DepotOf(p.Def) is { } dep)
        {
            // Depot: nach dem Eingang drehen; ein zweites Tor hängt am zweiten Arm (Zufahrt dorthin schon passend gelegt)
            bestNodes = p.Arms.Length == 2 && dep.Second is ushort s2 ? [dep.Entrance, s2] : [dep.Entrance];
            // geplante Lage (Umriss, der Wege auf der Fläche gekürzt hat), nicht die Richtung des letzten Zufahrtsstücks:
            // eine umgelegte Zufahrt kann zuletzt schräg ankommen und das Depot sonst verdreht stellen
            var away = p.Arms[0].Away;
            if (DepotPlans.FirstOrDefault(d => d.Node == p.OsmNode) is { } dp && dp.Side.LengthSquared() > 0.5f
                && Environment.GetEnvironmentVariable("OSM2ETS_DEPOT_ARMROT") != "1")
                away = -Vector2.Normalize(dp.Side);
            bestRot = Wrap(Ang(away) - Ang(Out(dep.Entrance)));
        }
        else
        foreach (var flip in new[] { false, true })
            foreach (var perm in sidePerms)
            {
                if (sideArms.Length > p.Def.Side.Length) continue;
                var nodes = new List<ushort> { p.Def.Through[flip ? 1 : 0], p.Def.Through[flip ? 0 : 1] };
                nodes.AddRange(perm.Take(sideArms.Length).Select(k => p.Def.Side[k]));
                if (p.ForceNodes is not null)
                {
                    if (flip || perm[0] != 0) continue;
                    nodes = p.ForceNodes.ToList();
                }
                // mittlere Drehung (Kreismittel der Winkeldifferenzen)
                float sx = 0, sy = 0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    float d = Ang(p.Arms[i].Away) - Ang(Out(nodes[i]));
                    sx += MathF.Cos(d); sy += MathF.Sin(d);
                }
                float rot = MathF.Atan2(sy, sx);
                // Kreuzung/Einmündung mit durchgehender Straße: Prefab nur nach den beiden
                // durchgehenden Armen drehen – sonst zöge ein schräger Seitenarm die gerade
                // Hauptstraße in ein S (St 2183 an der Zufahrt zur A 70)
                if (p.Def.Through.Length == 2 && p.Def.Side.Length >= 1 && (p.ForceNodes is null || p.Def == TTURN || p.Def == ATDIV || p.Def == ATMRG || p.Def == UNTL || p.Def == UNTR || p.Def == TRIGHT || p.Def == T21L || p.Def == T21R || p.Def == B2BT || RestAreas.IsTee(p.Def))
                    && Vector2.Dot(p.Arms[0].Away, p.Arms[1].Away) < -MathF.Cos(StraightThroughDeg * MathF.PI / 180))
                {
                    float tx = 0, ty = 0;
                    for (int i = 0; i < 2; i++)
                    {
                        float d = Ang(p.Arms[i].Away) - Ang(Out(nodes[i]));
                        tx += MathF.Cos(d); ty += MathF.Sin(d);
                    }
                    rot = MathF.Atan2(ty, tx);
                    rot = Wrap(rot + Lean(p, nodes, Out, rot));
                    // kleiner Kreisverkehr: rund, darum darf er sich bis SmallRounds.SideTurn Grad nach dem kurzen dritten Arm richten – sonst schwenkte
                    // der hinter dem Prefab in einem engen S zurück, und der Übergang zur schmalen Straße passte nicht mehr hin
                    if (p.Def == SmallRounds.Tee && Interchanges.ArcLengthOf(p.Arms[2].Road) < SmallRounds.SideShort)
                        rot = Wrap(rot + Math.Clamp(Wrap(Ang(p.Arms[2].Away) - Ang(Out(nodes[2])) - rot), -SmallRounds.SideTurn * MathF.PI / 180, SmallRounds.SideTurn * MathF.PI / 180));
                    if (TurnToFork(p) is var side and >= 0)
                    {
                        // Schotterweg zur nahen Gabelung: nach ihm drehen, solange die Straße höchstens ForkTurnDeg abweicht
                        float Off(int i) => Wrap(Ang(p.Arms[i].Away) - Ang(Out(nodes[i])) - rot);
                        const float lim = ForkTurnDeg * MathF.PI / 180;
                        rot = Wrap(rot + Math.Clamp(Off(side), MathF.Min(0, MathF.Max(Off(0), Off(1)) - lim), MathF.Max(0, MathF.Min(Off(0), Off(1)) + lim)));
                    }
                }
                if (ShortPaved(p) is var pv and >= 0)
                {
                    // kurzer befestigter Arm: nach dem Ziel an seinem anderen Ende, der Schotterweg gegenüber biegt enger
                    var r = p.Arms[pv].Road; float far = Wrap(Ang(AwayWithin(r, StartsAt(r, p.Anchor), EaseReach)) - Ang(Out(nodes[pv])));
                    float opp = Wrap(Ang(p.Arms[1 - pv].Away) - Ang(Out(nodes[1 - pv])));
                    rot = Wrap(opp + Wrap(far - opp) * 0.75f);
                }
                float err = 0, worst = 0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    float e = MathF.Abs(Wrap(Ang(p.Arms[i].Away) - Ang(Out(nodes[i])) - rot));
                    err += e * e; worst = MathF.Max(worst, e);
                }
                if (worst * 180 / MathF.PI > MaxBend) continue;
                if (err < bestErr) { bestErr = err; bestNodes = nodes.ToArray(); bestRot = rot; }
            }
        if (bestNodes is null && !p.Looped && p.Arms.Any(a => a.Loop is not null))
        {
            p.Looped = true; p.Arms = [.. p.Arms.Select(a => new Arm(a.Road, a.Loop ?? a.Away))];
            return Prepare(p, src, out reason);
        }
        // zuletzt nach den ersten Metern: Eine Straße, die bald abknickt, zeigt über 40 m woanders hin, als sie abgeht
        if (bestNodes is null && !p.Near && p.Arms.Select(a => new Arm(a.Road, AwayWithin(a.Road, StartsAt(a.Road, p.Anchor), SmallAway), a.Loop)).ToArray() is var close && close.All(a => a.Away.LengthSquared() > 0.5f))
        {
            p.Near = true; p.Arms = close;
            return Prepare(p, src, out reason);
        }
        if (bestNodes is null) { reason = $"Winkel der Arme passen nicht zum Prefab ({p.Def.Prefab.Unit}: {string.Join(", ", p.Arms.Select(a => $"{a.Road.Id} {(Ang(a.Away) * 180 / MathF.PI + 450) % 360:0}°"))})"; return false; }
        p.NodeOf = bestNodes;
        // Zwei Einmündungen in eine schmale Straße so dicht hintereinander, dass sie direkt aneinander schließen: schon die erste nach der
        // Linie zwischen beiden drehen. Nur nach den eigenen Armen gedreht, bekäme die zweite den ganzen Knick der Straße ab
        if (p.Def == TMM)
            for (int i = 0; i < 2; i++)
            {
                var road = p.Arms[i].Road; bool st = StartsAt(road, p.Anchor);
                float reach = Vector2.Distance(P(V(local[p.NodeOf[i]])), P(V((local[p.Def.Through[0]] + local[p.Def.Through[1]]) / 2)));
                if (!Driveways.TightLead(road) || !OtherEndPending(road, p.Anchor) || Interchanges.ArcLengthOf(road) >= 2 * reach + MinTail) continue;
                float aim = Wrap(Ang(P(road.Points[st ? ^1 : 0]) - P(V(p.Anchor))) - Ang(Out(p.NodeOf[i])));
                if (Enumerable.Range(0, p.Arms.Length).Any(k => k != i && ArmDev(p.Arms[k], Out(p.NodeOf[k]), aim, p.Anchor) > MaxArmDeg)) continue;
                bestRot = aim; break;
            }
        // Übergang 2+1 ↔ Landstraße (gerade, 60 m): nach der Sehne zwischen den Punkten 30 m weit auf
        // beiden Straßen ausrichten und Knoten 1 auf die Landstraße legen – in Kurven läge das Prefab
        // sonst neben der Straße und die Landstraße knickte am Knoten ab
        Vector2? trans1 = null; int transIdx = 1;
        if (RestAreas.IsFork(p.Def) || RestAreas.IsTee(p.Def))     // Rastplatz: nach allen drei Wegen einpassen
        {
            var fit = RestAreas.Fit(p, src);
            bestRot = fit.Rot; trans1 = fit.Stem; transIdx = p.NodeOf[0];
        }
        bool isTrans = p.Def == FORK21 || p.Def == DROP21 || p.Def == HATCH11 || p.Def == GASR || p.Def == TwinMerge.Narrowing;
        if (isTrans)
        {
            Densify(p.Arms[0].Road, 8); Densify(p.Arms[1].Road, 8);   // Platz für den Ausgleichsbogen
            var lp = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
            float half = Vector2.Distance(new(lp[0].X, lp[0].Z), new(lp[1].X, lp[1].Z)) / 2;
            bool chordOk = Interchanges.ArcLengthOf(p.Arms[0].Road) >= half + 25 && Interchanges.ArcLengthOf(p.Arms[1].Road) >= half + 25;
            // Übergang hinter einer schon gesetzten Einmündung mit Abbiegespur: deren gegenüberliegender Arm
            // liegt fest. Die Sperrflächen-Straße (HatchGap lang) läuft von dort als gleichmäßiger Bogen zum
            // Übergang; dessen Richtung so wählen, dass sein Landstraßen-Ende auf der OSM-Straße liegt
            // (gerade Verlängerung des Arms läge in Kurven meterweit daneben, die Landstraße schlüge dann
            // einen S-Bogen zurück)
            Plan? tp = null;
            if (p.Def == HATCH11 && HatchParent.TryGetValue(p, out tp) && tp.NodePos.Length > 0)
            {
                int tn = tp.NodeOf[1];
                var outT = -new Vector2(tp.Inward[tn].X, tp.Inward[tn].Z);
                if (outT.LengthSquared() > 0.01f)
                {
                    outT = Vector2.Normalize(outT);
                    var pT = new Vector2(tp.NodePos[tn].X, tp.NodePos[tn].Z);
                    float aT = Ang(outT);
                    int n0 = p.NodeOf[0], n1 = p.NodeOf[1];
                    var o = new Vector2(lp[n1].X - lp[n0].X, lp[n1].Z - lp[n0].Z);
                    bool s1 = StartsAt(p.Arms[1].Road, p.Anchor);
                    float reach = MathF.Min((float)Interchanges.ArcLengthOf(p.Arms[1].Road), 2 * half + 20);
                    var samples = new List<Vector2>();
                    for (float s = 0; s <= reach; s += 0.5f) samples.Add(PointAlong(p.Arms[1].Road, s1, s));
                    float bestD = 0, bestCost = float.MaxValue;
                    for (float dd = -20; dd <= 20.001f && samples.Count > 0; dd += 0.25f)
                    {
                        float d = dd * MathF.PI / 180, aH = aT + d, am = aT + d / 2;
                        var n0w = pT + HatchGap * new Vector2(MathF.Cos(am), MathF.Sin(am));
                        float rot = Wrap(Ang(-new Vector2(MathF.Cos(aH), MathF.Sin(aH))) - Ang(Out(n0)));
                        float ao = Ang(o) + rot;
                        var n1w = n0w + o.Length() * new Vector2(MathF.Cos(ao), MathF.Sin(ao));
                        float cost = samples.Min(q => Vector2.Distance(q, n1w)) + 0.01f * MathF.Abs(dd);
                        if (cost < bestCost) { bestCost = cost; bestD = d; }
                    }
                    float bm = aT + bestD / 2, bh = aT + bestD;
                    trans1 = pT + HatchGap * new Vector2(MathF.Cos(bm), MathF.Sin(bm));
                    transIdx = n0;
                    bestRot = Wrap(Ang(-new Vector2(MathF.Cos(bh), MathF.Sin(bh))) - Ang(Out(n0)));
                    if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 hatch {p.OsmNode} bogen {bestD * 180 / MathF.PI:0.00} abstand {bestCost:0.00}");
                }
            }
            else if (chordOk)
            {
                bool s0 = StartsAt(p.Arms[0].Road, p.Anchor), s1 = StartsAt(p.Arms[1].Road, p.Anchor);
                var w = PointAlong(p.Arms[0].Road, s0, half);
                var nn = PointAlong(p.Arms[1].Road, s1, half);
                // Brücke kurz hinter dem Prefab-Ende: dort lässt sich die Straße nicht mehr biegen –
                // Prefab nach diesem Arm ausrichten, der andere Arm gleicht mit einem Bogen aus
                int keep = -1;
                for (int k = 0; k < 2; k++)
                {
                    float db = DistToBridge(p.Arms[k].Road, k == 0 ? s0 : s1);
                    if (db >= 0 && db < half + 45) { keep = k; break; }
                }
                if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 orient {p.OsmNode} keep {keep} db0 {DistToBridge(p.Arms[0].Road, s0):0} db1 {DistToBridge(p.Arms[1].Road, s1):0} arc0 {Interchanges.ArcLengthOf(p.Arms[0].Road):0} arc1 {Interchanges.ArcLengthOf(p.Arms[1].Road):0} pts1 {p.Arms[1].Road.Points.Count}");
                if (keep >= 0)
                {
                    var road = p.Arms[keep].Road; bool st = keep == 0 ? s0 : s1;
                    var pk = keep == 0 ? w : nn;
                    var dk = PointAlong(road, st, half + 15) - pk;
                    if (dk.LengthSquared() > 1)
                    {
                        bestRot = Wrap(Ang(dk) - Ang(Out(p.NodeOf[keep])));
                        trans1 = pk; transIdx = p.NodeOf[keep];
                    }
                }
                else
                {
                    var lc = new Vector2(lp[0].X - lp[1].X, lp[0].Z - lp[1].Z);
                    bestRot = Wrap(Ang(w - nn) - Ang(lc));
                    trans1 = nn; transIdx = 1;
                }
            }
        }
        // TruckLib: am Ursprungsknoten muss eine Straße mit ihrem ENDE anschließen. Ursprung
        // daher auf einen Arm legen, der am Prefab endet (oder sich umdrehen lässt).
        int originArm = Enumerable.Range(0, p.Arms.Length).FirstOrDefault(i => !StartsAt(p.Arms[i].Road, p.Anchor), -1);
        // Einmündung mit Abbiegespur: Ursprung lieber an der Nebenstraße oder am Abbiegearm – der
        // gegenüberliegende Arm führt zum Übergang HATCH11, der ihn als Ursprung braucht, wenn seine
        // Landstraßen-Seite schon an einem anderen Übergang festliegt
        // Wechsel Asphalt ↔ Schotter: Ursprung lieber an dem Teil, der am anderen Ende schon an einem Prefab hängt – der Teil mit
        // einem Knoten am anderen Ende behält seine freie Richtung und bleibt dort verbunden
        if (IsSurfaceChange(p.Def))
            originArm = Enumerable.Range(0, 2).Where(i => !StartsAt(p.Arms[i].Road, p.Anchor) || !Fixed.Contains(p.Arms[i].Road))
                .OrderBy(i => (StartsAt(p.Arms[i].Road, p.Anchor) ? p.Arms[i].Road.End : p.Arms[i].Road.Start)?.Kind == "node" ? 1 : 0).FirstOrDefault(-1);
        if (p.Def == B2BT)
        {
            originArm = new[] { 2, 0 }.Where(i => !StartsAt(p.Arms[i].Road, p.Anchor)).DefaultIfEmpty(-1).First();
            if (originArm < 0) originArm = new[] { 2, 0 }.Where(i => !Fixed.Contains(p.Arms[i].Road) && p.Arms[i].Road.Runs.All(x => !x.Oneway)).DefaultIfEmpty(-1).First();
        }
        if (p.Def == TTURN)
            originArm = new[] { 2, 0, 1 }.Where(i => !StartsAt(p.Arms[i].Road, p.Anchor)).DefaultIfEmpty(-1).First();
        // Übergang 2+1 ↔ Landstraße: Ursprung an der Landstraße, damit die 2+1-Straße sich in ihrer Kette
        // noch umdrehen lässt (sonst bleibt sie am anderen Ende ungepaart und wird als Abzweig gekürzt)
        if (isTrans && (!StartsAt(p.Arms[1].Road, p.Anchor) || !Fixed.Contains(p.Arms[1].Road)))
            originArm = 1;
        if (originArm < 0)
            originArm = Enumerable.Range(0, p.Arms.Length).FirstOrDefault(i =>
                !Fixed.Contains(p.Arms[i].Road) && p.Arms[i].Road.Runs.All(x => !x.Oneway), -1);
        if (originArm < 0) originArm = Enumerable.Range(0, p.Arms.Length).FirstOrDefault(i => FreeDirection(p.Arms[i].Road, []), -1);
        if (originArm < 0) { reason = "alle Arme beginnen am Prefab und lassen sich nicht umdrehen"; return false; }
        p.Origin = p.NodeOf[originArm];
        p.Bend = new float[p.Arms.Length];
        for (int i = 0; i < p.Arms.Length; i++)
            p.Bend[i] = BendLength(ArmDev(p.Arms[i], Out(p.NodeOf[i]), bestRot, p.Anchor));
        // Übergang: das gerade Prefab endet 30 m in der Straße – auch kleine Winkel dort mit einem Bogen
        // ausgleichen (sonst sichtbarer Knick am Prefab-Ende)
        if (isTrans)
            for (int i = 0; i < 2; i++)
            {
                var r = p.Arms[i].Road; bool st = StartsAt(r, p.Anchor);
                var lp = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
                float half = Vector2.Distance(new(lp[0].X, lp[0].Z), new(lp[1].X, lp[1].Z)) / 2;
                var dir = PointAlong(r, st, half + 20) - PointAlong(r, st, half);
                if (dir.LengthSquared() < 1) continue;
                float dev = MathF.Abs(Wrap(Ang(dir) - Ang(Out(p.NodeOf[i])) - bestRot)) * 180 / MathF.PI;
                if (dev > 2) p.Bend[i] = MathF.Max(p.Bend[i], MathF.Min(15 + 1.5f * dev, 60));
                if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 bend {p.OsmNode} arm {i} {r.Id} dev {dev:0.0} bend {p.Bend[i]:0}");
            }

        // Kurze Verbindung zu einer schon gesetzten Kreuzung: Prefabs direkt aneinandersetzen
        var localPos = Interchanges.CalibrateNodes(ppd, unit, Quaternion.Identity);
        var localCenter = PlanCenter(p, localPos, Quaternion.Identity);
        p.SnapArm = -1; p.SnapTrans = null;
        bool loose = false;             // kurzes Reststück statt direktem Anschluss
        float snapGap = 0, tail = RestAreas.Is(p.Def) ? RestAreas.MinLink : MinTail;
        for (int i = 0; i < p.Arms.Length && p.SnapArm < 0; i++)
        {
            var road = p.Arms[i].Road;
            if (IsSurfaceChange(p.Def)) break;   // bleibt an der Wechselstelle
            if (IsDepot(p.Def) && p.Arms.Length > 1) break;   // Depot mit zwei Toren: Lage fest nach dem Eingang, Zufahrten liegen schon
            if (!PlacedEnds.TryGetValue(road, out var q) || q.Plan == p || q.Plan.SnapArm >= 0 && q.Plan.SnapTo.Plan == p) continue;
            // Schotter-Gabelung neben einem Prefab mit Asphalt-Arm: dazwischen sitzt noch der Übergang Schotter → Asphalt.
            // Umgekehrt (Asphalt-Prefab an einer Gabelung) wird nichts direkt angehängt
            if (IsGravel(q.Plan.Def) && !IsGravel(p.Def)) continue;
            var trans = IsGravel(p.Def) ? GravelTransition(q.Plan.Def, q.Plan.NodeOf[q.Arm])?.T : null;
            float gap = trans is null ? 0 : TransitionLength(src, trans);
            var lr = localPos[p.NodeOf[i]] - localCenter; lr.Y = 0;
            if (Interchanges.ArcLengthOf(road) >= lr.Length() + gap + (IsSide50(p.Def) ? MinShortTail : RestAreas.IsTrans(p.Def) || RestAreas.Direct.Contains(road) ? RestAreas.TransSnap : tail)) continue;
            var qk = q.Plan.NodeOf[q.Arm];
            var qIn = q.Plan.Inward[qk];
            float turned = Wrap(MathF.Atan2(qIn.Z, qIn.X) - Ang(Out(p.NodeOf[i])));
            // Nach dem Nachbarn gedreht passten die anderen Arme nicht mehr, so aber schon: ein paar Meter Straße dazwischen lassen
            bool Fits(float rot) => Enumerable.Range(0, p.Arms.Length).All(k => k == i || ArmDev(p.Arms[k], Out(p.NodeOf[k]), rot, p.Anchor) <= MaxArmDeg);
            if (trans is null && p.Def.Side.Length > 0 && Interchanges.ArcLengthOf(road) >= lr.Length() + LooseTail && !Fits(turned) && Fits(bestRot)) { loose = true; continue; }
            p.SnapArm = i; p.SnapTo = q; p.SnapTrans = trans; snapGap = gap;
            if (NodeDebug)
            {
                string Arms(Plan x, float rot, Func<int, Vector2> o) => string.Join(" ", Enumerable.Range(0, x.Arms.Length).Select(k => RunAt(x.Arms[k].Road, StartsAt(x.Arms[k].Road, x.Anchor)) is var ra ? $"{ra.Highway}{(k < x.Def.Through.Length ? "=" : ":")}{(o is null ? 0 : ArmDev(x.Arms[k], o(x.NodeOf[k]), rot, x.Anchor)):0}" : ""));
                Console.Error.WriteLine(FormattableString.Invariant($"SNAP {p.OsmNode} {p.Def.Prefab.Unit} ({p.Anchor.X:0},{p.Anchor.Z:0}) an {q.Plan.OsmNode} {q.Plan.Def.Prefab.Unit}: gedreht {Wrap(turned - bestRot) * 180 / MathF.PI:0}° → {Arms(p, turned, Out)}"));
            }
            bestRot = turned;
            p.Bend[i] = 0;
        }
        // Tankstelle mit einer Zufahrt, direkt am Kreuzungs-Prefab: Ursprung auf Knoten 1 (ohne Spuren,
        // dort hängt keine Straße)
        if (p.Def == GASB && p.SnapArm >= 0) p.Origin = 1;
        // Firmen-Depot: Ursprung immer auf einem Knoten ohne Straße – dann darf die Zufahrt in beiden
        // Richtungen anschließen (auch direkt an der Einmündung)
        else if (DepotOf(p.Def) is { } dep2) p.Origin = (ushort)(dep2.Entrance == 0 ? 1 : 0);
        // Auffahrt vom Rastplatz: am Übergang endet nur die (entfallene) Fahrgasse. Zwei Prefabs dürfen sich einen Knoten teilen,
        // solange er nicht für beide der Ursprung ist
        else if (p.SnapArm >= 0 && p.SnapArm == originArm && !(RestAreas.IsTrans(p.Def) && p.SnapTo.Plan.Origin != p.SnapTo.Plan.NodeOf[p.SnapTo.Arm]))
        {
            int alt = Enumerable.Range(0, p.Arms.Length).FirstOrDefault(i => i != p.SnapArm &&
                (!StartsAt(p.Arms[i].Road, p.Anchor) || (!Fixed.Contains(p.Arms[i].Road) && p.Arms[i].Road.Runs.All(x => !x.Oneway))), -1);
            // beide anderen Straßen beginnen hier und liegen am anderen Ende fest: Der gemeinsame Knoten darf Ursprung bleiben, wenn er es beim Nachbarn nicht ist
            if (alt < 0 && p.SnapTo.Plan.Origin == p.SnapTo.Plan.NodeOf[p.SnapTo.Arm]) { reason = "kein Ursprungsknoten neben der direkten Prefab-Verbindung"; return false; }
            if (alt >= 0) { originArm = alt; p.Origin = p.NodeOf[alt]; }
        }
        if (p.SnapArm >= 0)
            for (int i = 0; i < p.Arms.Length; i++)   // Bögen zur neuen Drehung neu bestimmen
                if (i != p.SnapArm)
                    p.Bend[i] = BendLength(ArmDev(p.Arms[i], Out(p.NodeOf[i]), bestRot, p.Anchor));

        // gerade Kette Rücken an Rücken: die Bundesstraße an beiden Enden in einem langen Bogen anschließen
        if (p.Def == B2BT) p.Bend[0] = MathF.Max(p.Bend[0], B2BBend);
        if (p.SnapArm == 0 && p.SnapTo.Plan.Def == B2BX) p.Bend[1] = MathF.Max(p.Bend[1], B2BBend);
        // Passt ein Arm im Winkel gar nicht zum Prefab (z. B. spitz einmündende Rampe an einem
        // T-Prefab), müsste die Straße auf bis zu 110 m in einem Bogen zum Prefab-Knoten umgelegt
        // werden – bei kurzen Straßen fast ganz, weit neben ihrer OSM-Lage (Rampe an der B 85: 45 m).
        // Dann lieber ohne Prefab.
        for (int i = 0; i < p.Arms.Length; i++)
        {
            if (i == p.SnapArm) continue;
            float e = ArmDev(p.Arms[i], Out(p.NodeOf[i]), bestRot, p.Anchor);
            float maxDeg = IsSurfaceChange(p.Def) ? MaxSurfaceDeg : TightGravel(p, p.Arms[i].Road) ? MaxGravelDeg : Driveways.TightLead(p.Arms[i].Road) ? MaxNarrowDeg : p.Arms[i].Road.Runs.All(x => x.Narrow || x is { Highway: "service", Oneway: false }) ? MaxServiceDeg : MaxArmDeg;
            if (e > maxDeg)
            { reason = $"{p.Arms[i].Road.Id} weicht {e:0}° von der Prefab-Richtung ab (höchstens {maxDeg:0}°, {p.Def.Prefab.Unit})"; return false; }
        }

        // dicht hinter einer gesetzten Kreuzung: so weit drehen und schieben, dass das kurze Stück dazwischen kein enges S wird
        Vector2 nudge = default;
        if (trans1 is null && !loose && PairFit(p, localPos, Out, bestRot) is var pf && (pf.Rot != bestRot || pf.Move != default))
        {
            (bestRot, nudge) = pf;
            for (int i = 0; i < p.Arms.Length; i++) p.Bend[i] = BendLength(ArmDev(p.Arms[i], Out(p.NodeOf[i]), bestRot, p.Anchor));
        }
        // kurz hinter dem dritten Arm eines kleinen Kreisverkehrs: so weit abrücken, dass sein Übergang zur schmalen Straße hinpasst
        if (trans1 is null && !loose) nudge += RoundRoom(p, localPos, Out, bestRot, nudge);

        // Drehung als Quaternion: lokalen Ausgang von Knoten 0 auf die Zielrichtung drehen
        var v0 = Out(p.NodeOf[0]);
        var target = new Vector2(MathF.Cos(Ang(v0) + bestRot), MathF.Sin(Ang(v0) + bestRot));
        p.Rotation = Interchanges.YawTo(ppd, unit, new Vector3(v0.X, 0, v0.Y), new Vector3(target.X, 0, target.Y));
        var placed = Interchanges.CalibrateNodes(ppd, unit, p.Rotation);
        // Übergang (gerade, 60 m) am Hang: nach dem Gefälle der Straße zwischen seinen Enden neigen. Eben
        // gesetzt lag bei 6 % ein Ende 1,8 m unter, das andere 1,8 m über der Straße – steile Stücke davor
        // und dahinter. Nicht, wenn er direkt an einem anderen Prefab hängt (gemeinsamer Knoten).
        p.Grade = 0;
        if ((isTrans || IsSide50(p.Def) || IsSurfaceChange(p.Def)) && p.SnapArm < 0 && UseTransPitch)
        {
            int k0 = p.NodeOf[0], k1 = p.NodeOf[1];
            var run = placed[k1] - placed[k0]; run.Y = 0;
            float len = run.Length(), r0 = len / 2;
            bool one = IsSide50(p.Def);
            float h0 = HeightAt(p.Arms[0].Road, StartsAt(p.Arms[0].Road, p.Anchor), one ? 0 : r0);
            float h1 = HeightAt(p.Arms[1].Road, StartsAt(p.Arms[1].Road, p.Anchor), one ? len : r0);
            if (one)
            {
                // kurzes Reststück bis zu einem (ebenen) Kreuzungs-Prefab: so neigen, dass die Straße darin gleichmäßig ausläuft –
                // sie hat im Mittel die halbe Neigung des Übergangs, sonst fiele sie auf wenigen Metern steiler als er
                var nr = p.Arms[1].Road; bool ns = StartsAt(nr, p.Anchor);
                float total = (float)Interchanges.ArcLengthOf(nr), rest = total - len;
                if ((ns ? nr.End : nr.Start)?.Kind == "prefab" && rest is > 0 and < Side50Rest)
                    h1 = h0 + (HeightAt(nr, ns, total) - h0) * len / (len + rest / 2);
            }
            float grade = len > 1 ? Math.Clamp((h1 - h0) / len, -MaxTransGrade, MaxTransGrade) : 0;
            if (Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 grade {p.OsmNode} {p.Def.Prefab.Unit} h0 {h0:0.00} h1 {h1:0.00} anchor {p.Anchor.Y:0.00} grade {grade * 100:0.0} %");
            if (MathF.Abs(grade) > 0.005f)
            {
                var axis = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(run), Vector3.UnitY));
                foreach (var sgn in new[] { 1f, -1f })
                {
                    var q = Quaternion.Normalize(Quaternion.Concatenate(p.Rotation, Quaternion.CreateFromAxisAngle(axis, sgn * MathF.Atan(grade))));
                    var pl = Interchanges.CalibrateNodes(ppd, unit, q);
                    var d = pl[k1] - pl[k0]; float rise = d.Y; d.Y = 0;
                    if (MathF.Abs(rise / d.Length() - grade) < 0.2f * MathF.Abs(grade) + 1e-3f) { p.Rotation = q; placed = pl; p.Grade = grade; break; }
                }
            }
        }
        // Kreuzungsmitte = Mitte der beiden durchgehenden Knoten
        var center = PlanCenter(p, placed, p.Rotation);
        Vector3 ShiftOf() => p.SnapArm >= 0
            ? p.SnapTo.Plan.NodePos[p.SnapTo.Plan.NodeOf[p.SnapTo.Arm]] - Level(p.SnapTo.Plan.Inward[p.SnapTo.Plan.NodeOf[p.SnapTo.Arm]]) * snapGap - placed[p.NodeOf[p.SnapArm]]
            : trans1 is Vector2 t1 ? new Vector3(t1.X, p.Anchor.Y, t1.Y) - new Vector3(placed[transIdx].X, center.Y, placed[transIdx].Z)
            : p.Anchor - center + new Vector3(nudge.X, 0, nudge.Y);
        var shift = ShiftOf();
        p.Slope = default;
        if (RestAreas.Is(p.Def) && UseTransPitch)
        {
            // Rastplatz: ein halbes Dutzend Prefabs dicht hintereinander am Hang – jedes liegt in der Ebene durch die Fahrgassen an
            // seinen Knoten (auch quer geneigt, wie es SCS in der Originalkarte macht)
            var want = RestAreas.Heights(p, placed.Select(v => v + shift).ToArray());
            p.Slope = RestAreas.PlaneOf(p, placed, want);
            if (p.Slope.Length() > 0.002f)
            {
                var up = Vector3.Normalize(new Vector3(-p.Slope.X, 1, -p.Slope.Y)); var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, up));
                float err = float.MaxValue; var flat = p.Rotation;
                foreach (var sgn in new[] { 1f, -1f })      // Drehsinn der Prefab-Drehung: welcher die Ebene trifft
                {
                    var q = Quaternion.Normalize(Quaternion.Concatenate(flat, Quaternion.CreateFromAxisAngle(axis, sgn * MathF.Acos(Math.Clamp(up.Y, -1, 1)))));
                    var pl = Interchanges.CalibrateNodes(ppd, unit, q);
                    float e = pl.Max(v => MathF.Abs(v.Y - pl[0].Y - Vector2.Dot(p.Slope, new Vector2(v.X - pl[0].X, v.Z - pl[0].Z))));
                    if (e < err) (err, p.Rotation, placed) = (e, q, pl);
                }
                center = PlanCenter(p, placed, p.Rotation);
                shift = ShiftOf();
            }
            if (p.SnapArm < 0) shift.Y = Enumerable.Range(0, p.Arms.Length).Average(i => want[i] - placed[p.NodeOf[i]].Y);
        }
        // Brücke dicht hinter der Kreuzung: Prefab von ihr weg verschieben, damit zwischen
        // Prefab-Knoten und Brückenanfang Platz für deren Verlängerung über die untere Straße bleibt
        // (sonst stand das Widerlager auf der Autobahn)
        if (p.SnapArm < 0 && p.Def != TwinMerge.Split)
            for (int i = 0; i < p.Arms.Length; i++)
            {
                float db = DistToBridge(p.Arms[i].Road, StartsAt(p.Arms[i].Road, p.Anchor));
                if (db < 0) continue;
                var nl = placed[p.NodeOf[i]] - center; nl.Y = 0;
                float deficit = nl.Length() + (OnePavedNodes.Contains(p.OsmNode) ? SmallBridgeLead : BridgeLead) - db;
                if (deficit <= 0) continue;
                deficit = MathF.Min(deficit, MaxBridgeShift);
                shift -= new Vector3(p.Arms[i].Away.X, 0, p.Arms[i].Away.Y) * deficit;
                BridgeShifted++;
            }
        // befestigter Arm der kleinen Kreuzung: Höhe der Straße am Prefab-Rand, sonst stiege das kurze Stück zur Brücke steil an
        if (OnePavedNodes.Contains(p.OsmNode) && Array.FindIndex(p.Arms, a => !IsDirtTrack(RunAt(a.Road, StartsAt(a.Road, p.Anchor)))) is >= 0 and int pi)
        {
            var pr = p.Arms[pi].Road;
            shift.Y += HeightAt(pr, StartsAt(pr, p.Anchor), Vector2.Distance(P(V(placed[p.NodeOf[pi]] + shift)), P(V(p.Anchor)))) - p.Anchor.Y;
        }
        if (p.SnapArm >= 0 && Vector2.Distance(P(V(p.Anchor)), P(V(center + shift))) > (IsGravel(p.Def) ? GravelShift : 30))
        { reason = "direkte Prefab-Verbindung läge zu weit vom OSM-Knoten"; return false; }
        p.NodePos = placed.Select(v => v + shift).ToArray();
        p.Position = p.NodePos[0];
        // Übergänge 2+1 ↔ Landstraße sitzen absichtlich versetzt (Spuren); nur weggerückte Kreuzungen zählen
        p.Displace = isTrans || (RestAreas.IsFork(p.Def) || RestAreas.IsTee(p.Def)) && p.SnapArm < 0 ? Vector3.Zero : center + shift - p.Anchor; p.Displace.Y = 0;
        p.Inward = Interchanges.WorldDirectionsOf(ppd, placed);
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null)
            for (int i = 0; i < p.Arms.Length; i++)
            {
                var k = p.NodeOf[i];
                var toC = p.Anchor - p.NodePos[k]; toC.Y = 0;
                var arm = new Vector3(p.Arms[i].Away.X, 0, p.Arms[i].Away.Y);
                Console.Error.WriteLine($"DBG {p.OsmNode} node{k} inward·toCenter={Vector3.Dot(Vector3.Normalize(toC), p.Inward[k]):0.000} " +
                                        $"arm·outward={Vector3.Dot(arm, -p.Inward[k]):0.000} r={toC.Length():0.0}");
            }

        // erst prüfen, dann kürzen
        for (int i = 0; i < p.Arms.Length; i++)
        {
            // Grundstückszufahrten: eigener Anschlussbogen (Driveways.Lead)
            if (Driveways.TightLead(p.Arms[i].Road) || TightGravel(p, p.Arms[i].Road) || RestAreas.Is(p.Def)) p.Bend[i] = 0;
            float r = Vector2.Distance(P(V(p.NodePos[p.NodeOf[i]])), P(V(p.Anchor)));
            if (i == p.SnapArm) continue;
            float arc = (float)Interchanges.ArcLengthOf(p.Arms[i].Road);
            if (IsDepot(p.Def))
            {
                // Depot: die Zufahrten enden schon am Tor (zweites Tor weit vom Eingang) – nur ein kurzes Reststück nötig
                var rd = p.Arms[i].Road;
                var np = P(V(p.NodePos[p.NodeOf[i]]));
                float rr = MathF.Min(Vector2.Distance(np, P(V(MapWriter.ToVector(rd.Points[0])))), Vector2.Distance(np, P(V(MapWriter.ToVector(rd.Points[^1])))));
                if (arc < rr + MinShortTail) { reason = $"{rd.Id} zu kurz ({arc:0} m, nötig {rr + MinShortTail:0} m)"; return false; }
                p.Bend[i] = 0;
                continue;
            }
            if (OwnJunctions.Wants(p.Arms[i].Road, p.Anchor) is > 0 and var wants && arc < r + wants + OwnJunctions.LeastRest) { reason = $"{p.Arms[i].Road.Id} zu kurz für das eigene Prefab am anderen Ende ({arc:0} m)"; return false; }
            if (arc < r + tail && OtherEndPending(p.Arms[i].Road, p.Anchor) && arc > r + 1.5f)
            { p.Bend[i] = 0; continue; }   // Nachbar-Prefab schließt dann direkt an
            // kurzer Arm, am anderen Ende kein Prefab: ein kurzes Reststück genügt (ohne Bogen)
            if (arc < r + tail && arc >= r + MinShortTail && (IsSide50(p.Def) || loose || !EndsAtPrefab(p.Arms[i].Road, p.Anchor)))
            { p.Bend[i] = 0; continue; }
            if (arc < r + tail)
            { reason = $"{p.Arms[i].Road.Id} zu kurz ({arc:0} m, nötig {r + tail:0} m)"; return false; }
            // Bogen notfalls verkürzen, damit vom Arm genug übrig bleibt
            p.Bend[i] = MathF.Min(p.Bend[i], MathF.Max(0, arc - r - tail));
        }
        if (IsGravel(p.Def))
        {
            var mid = (p.NodePos[p.Def.Through[0]] + p.NodePos[p.Def.Through[1]]) / 2;
            float wet = Enumerable.Range(0, p.Arms.Length).Where(i => i != p.SnapArm)
                .Sum(i => Driveways.WetGain(p.Arms[i].Road, StartsAt(p.Arms[i].Road, p.Anchor), mid, p.NodePos[p.NodeOf[i]], -p.Inward[p.NodeOf[i]], GravelRadius));
            if (NodeDebug && wet > MaxWet) Console.Error.WriteLine("WET " + p.OsmNode + " " + string.Join(" ", Enumerable.Range(0, p.Arms.Length).Select(i => FormattableString.Invariant($"{p.Arms[i].Road.Id}:{Driveways.WetGain(p.Arms[i].Road, StartsAt(p.Arms[i].Road, p.Anchor), mid, p.NodePos[p.NodeOf[i]], -p.Inward[p.NodeOf[i]], GravelRadius):0}@{p.NodePos[p.NodeOf[i]].X:0},{p.NodePos[p.NodeOf[i]].Z:0}"))));
            if (wet > MaxWet) { reason = $"Wege lägen in einem Gewässer ({wet:0} m² mehr als in OSM)"; return false; }
        }
        // eine Straße kann mit beiden Enden an derselben Kreuzung hängen – dann nicht
        if (p.Arms.Select(a => a.Road).Distinct().Count() != p.Arms.Length)
        { reason = "Straße mit beiden Enden an der Kreuzung"; return false; }
        for (int i = 0; i < p.Arms.Length; i++)
        {
            var a = p.Arms[i];
            if (i == p.SnapArm) { Dropped.Add(a.Road); continue; }
            PlacedEnds[a.Road] = (p, i);
            var n = p.NodePos[p.NodeOf[i]];
            var inward = p.Inward[p.NodeOf[i]];
            if (p.NodeOf[i] == p.Origin)
            {
                if (StartsAt(a.Road, p.Anchor)) Connector.Reverse(a.Road);
                Fixed.Add(a.Road);
            }
            bool atStart = StartsAt(a.Road, p.Anchor);
            // erst den Teil im Prefab entfernen (bis zum Prefab-Knoten), sonst liefe die
            // Straße vom Prefab-Knoten zurück zur Kreuzungsmitte
            float rad = Vector2.Distance(new Vector2(n.X, n.Z), new Vector2(p.Anchor.X, p.Anchor.Z));
            if (IsDepot(p.Def) && p.Arms.Length > 1)
            {
                // Depot mit zwei Toren: jede Zufahrt endet schon an ihrem Tor – das nähere Ende, nur der Rest bis dorthin
                var n2 = new Vector2(n.X, n.Z);
                float d0 = Vector2.Distance(n2, P(V(MapWriter.ToVector(a.Road.Points[0])))), d1 = Vector2.Distance(n2, P(V(MapWriter.ToVector(a.Road.Points[^1]))));
                atStart = d0 < d1; rad = MathF.Min(d0, d1);
            }
            if (Laybys.Contains(a.Road) && Driveways.Lead(a.Road, atStart, n, -inward, LaybyRound) || (Driveways.TightLead(a.Road) || p.Def == TwinMerge.Short && i == 2 && RunAt(a.Road, atStart).Highway == "service") && Driveways.Lead(a.Road, atStart, n, -inward)
                || TightGravel(p, a.Road) && Driveways.Lead(a.Road, atStart, n, -inward, GravelRadius))
            {
                if (atStart) a.Road.Start = new EndInfo { Kind = "prefab" }; else a.Road.End = new EndInfo { Kind = "prefab" };
                continue;
            }
            if (OnePavedNodes.Contains(p.OsmNode))
            {
                // befestigter Arm: gerade bis an den Prefab-Rand, ohne Anschlussbogen (er reichte bis auf die Brücke)
                Overlaps.CutEnd(a.Road, atStart, rad);
                a.Road.Points[atStart ? 0 : ^1] = [n.X, n.Y, n.Z];
                if (atStart) a.Road.Start = new EndInfo { Kind = "prefab" }; else a.Road.End = new EndInfo { Kind = "prefab" };
                continue;
            }
            DragArm(p, a.Road, atStart, a.Away, rad);
            // Teilung in zwei Fahrbahnen: sie enden schon neben der Mitte, fast an ihrem Prefab-Knoten
            if (p.Def == TwinMerge.Split && i < 2) rad = MathF.Max(0, rad - Vector2.Distance(P(a.Road.Points[atStart ? 0 : ^1]), P(V(p.Anchor))));
            Overlaps.CutEnd(a.Road, atStart, rad);
            float lead = MathF.Min(RestAreas.Is(p.Def) ? RestAreas.Lead : Lead, MathF.Max(2f, (float)Interchanges.ArcLengthOf(a.Road) - rad - 4f));
            if (isTrans && Environment.GetEnvironmentVariable("OSM2ETS_DBG21") == "1") Console.Error.WriteLine($"DBG21 attach {p.OsmNode} arm {i} {a.Road.Id} lead {lead:0.0} bend {p.Bend[i]:0} pts {a.Road.Points.Count} arc {Interchanges.ArcLengthOf(a.Road):0}");
            // kleine Kreuzung dicht vor einer Brücke, Weg fast in Richtung des Arms: Punkte bleiben, nur das Ende rückt an den
            // Prefab-Rand. Der Anschlussbogen reichte auf die Brücke und teilte sie in viele Stücke mit je einem Widerlager.
            if (DirtCrossings.Contains(p.OsmNode) && DistToBridge(a.Road, atStart) is >= 0 and < Lead + 12 || IsSurfaceChange(p.Def) || p.Def == TwinMerge.Split && i < 2 && DistToBridge(a.Road, atStart) is >= 0 and < Lead + 12)
            {
                var next = MapWriter.ToVector(a.Road.Points[atStart ? 1 : ^2]);
                if (Vector3.Dot(Level(next - n), Level(-inward)) > MathF.Cos(15 * MathF.PI / 180))
                {
                    a.Road.Points[atStart ? 0 : ^1] = [n.X, n.Y, n.Z];
                    if (atStart) a.Road.Start = new EndInfo { Kind = "prefab" }; else a.Road.End = new EndInfo { Kind = "prefab" };
                    continue;
                }
            }
            KeepLine(a.Road, atStart, n, -inward, lead, p.Bend[i]);
            var was = (Points: a.Road.Points.Select(q => (double[])q.Clone()).ToList(), Runs: a.Road.Runs.Select(x => x.Span(x.From, x.To)).ToList());
            if (atStart) Interchanges.SetHead(a.Road, n, -inward, lead, p.Bend[i], fromNode: SmoothFromNode);
            else Interchanges.SetTail(a.Road, n, inward, lead, p.Bend[i], fromNode: SmoothFromNode);
            AvoidHouses(a.Road, atStart, was, n, -inward, p.Bend[i]);
            if (atStart) a.Road.Start = new EndInfo { Kind = "prefab" };
            else a.Road.End = new EndInfo { Kind = "prefab" };
        }
        return true;
    }

    /// <summary>Alle Straßen (aus <see cref="Find"/>), für einfache Knoten hinter einem Arm.</summary>
    public static List<RoadEntry> AllRoads = [];

    /// <summary>Weggerückte Kreuzung (direkt an ein Nachbar-Prefab gesetzt, weil die Verbindung kürzer ist als
    /// beide Prefabs; oder von einer Brücke weg): Ihre Arme ziehen den seitlichen Versatz mit und gleichen ihn
    /// weich aus (smoothstep über <see cref="DragPerMeter"/> × Versatz, <see cref="DragMin"/> bis
    /// <see cref="DragMax"/> m). Reicht die Straße dafür nicht und endet sie an einem einfachen Knoten (ohne
    /// Prefab), geht der Ausgleich in die dort anschließenden Straßen weiter; ein offenes Ende (Sichtstück)
    /// wandert mit. Brücken und Tunnel bleiben liegen.
    /// Sonst lag der Arm-Knoten bis 8 m neben der Straße, und sie machte hinter dem 8-m-Einlauf einen Haken
    /// (Fuhrmannshöhe am Bindlacher Berg). Aus: OSM2ETS_NO_ARMDRAG=1.</summary>
    public static bool UseDrag = Environment.GetEnvironmentVariable("OSM2ETS_NO_ARMDRAG") != "1";
    /// <summary>Kreuzungsarme ohne geraden 8-m-Einlauf: der Übergang reicht bis an den Prefab-Knoten
    /// (OSM2ETS_JUNCTION_LEAD=1: gerader Einlauf wie bisher).</summary>
    public static bool SmoothFromNode = Environment.GetEnvironmentVariable("OSM2ETS_JUNCTION_LEAD") != "1";
    public const float DragPerMeter = 8f, DragMin = 30f, DragMax = 80f, DragMinOffset = 0.5f;
    public static int Dragged, DraggedOn;

    internal static void DragArm(Plan p, RoadEntry road, bool atStart, Vector2 away, float r)
    {
        if (!UseDrag || away.LengthSquared() < 0.5f) return;
        var d = new Vector2(p.Displace.X, p.Displace.Z);
        var lat = d - Vector2.Dot(d, away) * away;
        float m = lat.Length();
        if (m < DragMinOffset) return;
        float len = Math.Clamp(DragPerMeter * m, DragMin, DragMax);
        var arms = p.Arms.Select(x => x.Road).ToHashSet();
        float total = ArcFrom(road, atStart, out var arc);
        // offenes Ende (Sichtstück endet frei): darf mitwandern; sonst endet der Ausgleich spätestens dort
        bool open = (atStart ? road.End : road.Start)?.Kind == "cut";
        float free = FreeLength(road, atStart, arc, open);     // bis zur ersten Brücke/zum ersten Tunnel
        float Fade(float s, float l) => s <= r ? 1 : s >= r + l ? 0 : 1 - Smooth((s - r) / l);
        // weiter über den einfachen Knoten am anderen Ende?
        var nbs = new List<(RoadEntry R, bool AtStart)>();
        if (r + len > total && !open && free >= total)
        {
            var far = atStart ? road.End : road.Start;
            if (far?.Kind == "node" && far.OsmNode is long id && !PendingNodes.Contains(id))
            {
                foreach (var o in AllRoads)
                {
                    if (o == road) continue;
                    if (o.Start?.Kind == "node" && o.Start.OsmNode == id) nbs.Add((o, true));
                    if (o.End?.Kind == "node" && o.End.OsmNode == id) nbs.Add((o, false));
                }
                float rest = r + len - total;
                if (nbs.Count == 0 || nbs.Any(x => arms.Contains(x.R) || Dropped.Contains(x.R)
                                                   || FreeLength(x.R, x.AtStart, ArcOf(x.R, x.AtStart),
                                                                 (x.AtStart ? x.R.End : x.R.Start)?.Kind == "cut") < rest + 5))
                    nbs.Clear();
            }
        }
        if (nbs.Count == 0) len = MathF.Min(len, free - r);
        if (len < 2) return;
        Move(road, atStart, arc, s => Fade(s, len), lat);
        foreach (var (o, st) in nbs)
        {
            var arcO = ArcOf(o, st);
            Move(o, st, arcO, s => Fade(total + s, len), lat);
        }
        Dragged++;
        if (nbs.Count > 0) DraggedOn++;
        if (Environment.GetEnvironmentVariable("OSM2ETS_DRAGDBG") is not null)
            Console.Error.WriteLine($"DRAG {p.OsmNode} {road.Id} versatz {m:0.0} m über {len:0} m ab {r:0} m (Straße {total:0} m)" +
                                    (nbs.Count > 0 ? " weiter: " + string.Join(",", nbs.Select(x => x.R.Id)) : ""));
    }

    private static float Smooth(float u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    /// <summary>Bogenlänge je Punkt vom genannten Ende aus (Index wie in Points).</summary>
    private static float[] ArcOf(RoadEntry r, bool atStart) { ArcFrom(r, atStart, out var a); return a; }

    private static float ArcFrom(RoadEntry r, bool atStart, out float[] arc)
    {
        int n = r.Points.Count;
        arc = new float[n];
        for (int k = 1; k < n; k++)
        {
            int i = atStart ? k : n - 1 - k, j = atStart ? k - 1 : n - k;
            arc[i] = arc[j] + Vector2.Distance(P(r.Points[i]), P(r.Points[j]));
        }
        return arc[atStart ? n - 1 : 0];
    }

    /// <summary>Länge vom genannten Ende bis zum ersten Brücken-/Tunnelabschnitt (sonst ganze Länge, bei offenem
    /// anderen Ende unbegrenzt).</summary>
    private static float FreeLength(RoadEntry r, bool atStart, float[] arc, bool open = false)
    {
        float best = open ? float.MaxValue : arc.Max();
        foreach (var x in r.Runs.Where(x => x.Bridge || x.Tunnel))
            best = MathF.Min(best, atStart ? arc[x.From] : arc[x.To]);
        return best;
    }

    private static void Move(RoadEntry r, bool atStart, float[] arc, Func<float, float> f, Vector2 v)
    {
        for (int i = 0; i < r.Points.Count; i++)
        {
            float w = f(arc[i]);
            if (w <= 0) continue;
            var q = (double[])r.Points[i].Clone();
            q[0] += v.X * w; q[2] += v.Y * w;
            r.Points[i] = q;
        }
    }

    /// <summary>Lässt sich die Straße umdrehen – notfalls, indem das Prefab an ihrem anderen Ende, an dessen Ursprung sie enden muss, seinen
    /// Ursprung auf einen anderen Arm legt (einen, der dort endet, frei ist oder sich auf dieselbe Weise frei machen lässt)? Sonst fehlte
    /// das letzte Prefab einer Kette: Übergang 2+1 → Landstraße zwischen zwei Kreuzungen, die beide ihren Ursprung an ihm hatten.</summary>
    internal static bool FreeDirection(RoadEntry r, HashSet<Plan> seen)
    {
        if (r.Runs.Any(x => x.Oneway)) return false;
        if (!Fixed.Contains(r)) return true;
        var q = PlacedEnds.Values.Select(e => e.Plan).Distinct().FirstOrDefault(x => Enumerable.Range(0, x.Arms.Length).Any(k => k != x.SnapArm && x.Arms[k].Road == r && x.NodeOf[k] == x.Origin));
        if (q is null || !seen.Add(q) || OwnOrigin(q.Def)) return false;
        foreach (bool deep in new[] { false, true })
            for (int j = 0; j < q.Arms.Length; j++)
            {
                var alt = q.Arms[j].Road; var at = q.NodePos[q.NodeOf[j]];
                if (alt == r || j == q.SnapArm || Dropped.Contains(alt) || Fixed.Contains(alt) != deep) continue;
                if (deep ? !FreeDirection(alt, seen) : StartsAt(alt, at) && alt.Runs.Any(x => x.Oneway)) continue;
                if (StartsAt(alt, at)) Connector.Reverse(alt);
                Fixed.Remove(r); Fixed.Add(alt);
                q.Origin = q.NodeOf[j];
                return true;
            }
        return false;
    }

    /// <summary>Prefabs, deren Ursprung an einem bestimmten Arm liegen soll.</summary>
    static bool OwnOrigin(Def d) => d == TTURN || d == TwinMerge.Narrowing || d == FORK21 || d == DROP21 || d == HATCH11 || d == GASR || d == GASB || IsDepot(d);

    /// <summary>Geradeaus-Fortsetzungen, die nicht verbunden werden konnten, weil ein Ursprungs-Arm seine
    /// Richtung festlegt: den Ursprung dieses Prefabs auf einen anderen, freien Arm legen. Rückgabe: Anzahl.</summary>
    public static int ReOrigin(List<Plan> plans, List<(RoadEntry A, RoadEntry B)> conflicts)
    {
        int n = 0;
        var involved = conflicts.SelectMany(c => new[] { c.A, c.B }).ToHashSet();
        foreach (var r in involved.Where(Fixed.Contains).ToList())
            foreach (var p in plans)
            {
                int i = Array.FindIndex(p.Arms, a => a.Road == r);
                if (i < 0 || p.NodeOf[i] != p.Origin || OwnOrigin(p.Def)) continue;
                int j = Enumerable.Range(0, p.Arms.Length).FirstOrDefault(k => k != i && k != p.SnapArm
                    && !Fixed.Contains(p.Arms[k].Road) && !Dropped.Contains(p.Arms[k].Road) && !involved.Contains(p.Arms[k].Road)
                    && p.Arms[k].Road.Runs.All(x => !x.Oneway), -1);
                if (j < 0) continue;
                var alt = p.Arms[j].Road;
                if (StartsAt(alt, p.NodePos[p.NodeOf[j]])) Connector.Reverse(alt);
                Fixed.Remove(r); Fixed.Add(alt);
                p.Origin = p.NodeOf[j];
                n++;
            }
        return n;
    }

    /// <summary>Index eines ppd-Knotens in Prefab.Nodes nach ChangeOrigin.</summary>
    public static ushort NodeIndex(Plan p, ushort ppdNode, int count) => (ushort)((ppdNode - p.Origin + count) % count);

    private static double[] V(Vector3 v) => [v.X, v.Y, v.Z];

    private static IEnumerable<int[]> Permutations(int n)
    {
        if (n == 1) { yield return [0]; yield break; }
        yield return [0, 1];
        yield return [1, 0];
    }

    public static int RotFixed;

    /// <summary>
    /// Nach dem Anhängen der Straßen die Knotendrehungen erneut setzen: entlang der Straße
    /// aus dem Prefab heraus (Straßenanfang) bzw. hinein (Straßenende). Attach/ChangeOrigin
    /// hinterließen sonst teils quer oder rückwärts stehende Knoten → gefaltete Straßenstücke.
    /// </summary>
    public static void FixNodeRotations(Plan p, Prefab pf)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_ROTFIX") is not null) return;
        for (int i = 0; i < p.Arms.Length; i++)
        {
            if (Dropped.Contains(p.Arms[i].Road)) continue;
            var want = p.NodePos[p.NodeOf[i]];
            var node = pf.Nodes.MinBy(nd => Vector3.DistanceSquared(nd.Position, want))!;
            var inward = p.Inward[p.NodeOf[i]];
            // Richtung aus der Lage des Nachbarpunkts der Straße prüfen (robust gegen Vorzeichen)
            var road = p.Arms[i].Road;
            bool start = StartsAt(road, node.Position);
            var nb = MapWriter.ToVector(start ? road.Points[1] : road.Points[^2]);
            var away = nb - node.Position; away.Y = 0;
            var dir = start ? -inward : inward;
            // den Ursprung nie: nach ihm legt das Spiel das ganze Prefab
            if (away.LengthSquared() > 1e-4f && Vector3.Dot(Vector3.Normalize(away), start ? dir : -dir) < 0 && p.NodeOf[i] != p.Origin) dir = -dir;
            var rot = MathEx.GetNodeRotation(dir);
            if (Vector3.Dot(Vector3.Transform(-Vector3.UnitZ, node.Rotation), Vector3.Transform(-Vector3.UnitZ, rot)) < 0.999f) RotFixed++;
            node.Rotation = rot;
        }
    }

    public static Prefab Build(Map map, Plan p, Interchanges.PpdSource src)
    {
        var ppd = src.Get(p.Def.Prefab.PpdPath);
        var pf = Interchanges.AddPrefab(map, p.Position, p.Def.Prefab.Unit, ppd, p.Rotation);
        PrefabTerrainPoints.Register(pf, ppd);
        pf.Variant = p.Def.Prefab.Variant;
        pf.Look = p.Def.Prefab.Look;
        pf.ViewDistance = 1400;
        // Universal-Einmündung: Ränder "curb wide" an allen Armen (im Editor als bester Kompromiss gewählt);
        // die Bordstein-Modelle heißen je nach Armbreite …1m bzw. …3m (corner0..2 in der Prefab-Definition)
        if (p.Def == B2BS && pf.PrefabNodes is { Length: >= 2 } ps)
        {
            // kurze Einmündung: eigener Rand an der Seite der Einmündung, gegenüber "curb wide"
            (ps[0].Model, ps[0].Look, ps[0].Variant) = ("un_ciesh", "asp_rough_05", "default");
            (ps[1].Model, ps[1].Look, ps[1].Variant) = ("ungcw3m", "01a", "default");
        }
        // Länge der Randstücke wie in der Prefab-Definition vorgesehen (1,5 m an den geschwungenen Rändern der Verbreiterung)
        if ((p.Def == B2BX || IsSide50(p.Def)) && pf.PrefabNodes is { Length: >= 2 } px)
            for (int k = 0; k < 2; k++) (px[k].Model, px[k].Look, px[k].Variant) = (p.Def == B2BX ? "ungcw3m" : "ungcw1_5m", "01a", "default");
        if (IsLevelCrossing(p.Def)) DressCrossing(p, pf);
        if ((p.Def == UNTL || p.Def == UNTR || p.Def == TRIGHT || p.Def == T21L || p.Def == T21R || p.Def == B2BT) && pf.PrefabNodes is { } pn)
            for (int k = 0; k < Math.Min(pn.Length, 3); k++)
            {
                bool wide = p.Def == UNTR || p.Def == T21R || p.Def == B2BT ? k == 1 : p.Def == TRIGHT ? k == 2 : k == 0;
                // Arm mit Gehweg (OSM sidewalk=*): Rand als Gehweg weiterführen, sonst "curb wide"
                int arm = Array.IndexOf(p.NodeOf, (ushort)k);
                bool walk = arm >= 0 && p.Arms[arm].Road is var ar && ar.Runs.Count > 0
                            && (StartsAt(ar, p.NodePos[k]) ? ar.Runs[0] : ar.Runs[^1]).Sidewalk is not null;
                pn[k].Model = (walk ? "ungsdw" : "ungcw") + (wide ? "3m" : "1m");
                pn[k].Look = walk ? "a00a_01a" : "01a";
                pn[k].Variant = "default";
            }
        // Einmündung in eine Rastplatz-Fahrgasse: Bankett an allen Armen (Randmodelle wie in der Originalkarte, z. B. Sektor −6,0)
        if (RestAreas.IsTee(p.Def) && pf.PrefabNodes is { Length: >= 3 } pt)
            for (int k = 0; k < 3; k++)
                (pt[k].Model, pt[k].Look, pt[k].Variant) = ((p.Def == RestAreas.TeeR ? new[] { "un_cesshm", "ungsh3m", "un_cessh" } : ["ungsh3m", "un_cessh", "un_cesshm"])[k], p.Def.Prefab.Look, "default");
        for (int i = 0; i < p.Arms.Length; i++)
        {
            var k = p.NodeOf[i];
            var inward = p.Inward[k];
            pf.Nodes[k].Rotation = MathEx.GetNodeRotation(StartsAt(p.Arms[i].Road, pf.Nodes[k].Position) ? -inward : inward);
        }
        SidewalkCornersSet += SidewalkCorners(p, pf, src);
        RoadSidewalkCorners += CornersOfRoadSidewalks(p, pf, src);
        if (p.Origin != 0) pf.ChangeOrigin(p.Origin);
        // ChangeOrigin ordnet die Knoten um und kann ihre Drehungen dabei neu setzen. Danach
        // passten Knotenrichtung und Straße an 36 Stellen nicht mehr (86–179° daneben): Die
        // Straße lief aus dem Prefab-Knoten quer oder rückwärts heraus und faltete sich zu
        // einem schmalen Keil. Deshalb die Drehung je Knoten (nach Lage gesucht) neu setzen.
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_ROTFIX") is null)
            for (int i = 0; i < p.Arms.Length; i++)
            {
                var want = p.NodePos[p.NodeOf[i]];
                var node = pf.Nodes.MinBy(nd => Vector3.DistanceSquared(nd.Position, want))!;
                var inward = p.Inward[p.NodeOf[i]];
                var rot = MathEx.GetNodeRotation(StartsAt(p.Arms[i].Road, node.Position) ? -inward : inward);
                if (Vector3.Dot(Vector3.Transform(-Vector3.UnitZ, node.Rotation), Vector3.Transform(-Vector3.UnitZ, rot)) < 0.999f) RotFixed++;
                node.Rotation = rot;
            }
        p.Placed = pf;
        if (RestAreas.Is(p.Def))
        {
            PrefabFootprint.Tilted[pf] = p.Slope;
            if (OneWayForks.KindOf(p.Def) is not { } ow) PrefabFootprint.Flush.Add(pf);
            else foreach (var x in ow.Parts) pf.AdditionalParts.Add(x);
        }
        foreach (var x in TwinMerge.Parts(p.Def)) pf.AdditionalParts.Add(x);
        if (OwnJunctions.Is(p.Def) && p.Slope != default) PrefabFootprint.Tilted[pf] = p.Slope;
        PrefabFootprint.Register(pf, ppd);
        // Seitenarm wichtiger als die durchgehende Straße (z. B. Tankstellenzufahrt als „durchgehend“): Markierungen danach
        if (p.Def.Side.Length > 0 && p.NodeOf.Length == p.Arms.Length)
        {
            int RankAt(int i)
            {
                var r = p.Arms[i].Road; if (r.Runs.Count == 0) return 0;
                var run = StartsAt(r, pf.Nodes.MinBy(nd => Vector3.DistanceSquared(nd.Position, p.NodePos[p.NodeOf[i]]))!.Position) ? r.Runs[0] : r.Runs[^1];
                return RunRank(run);
            }
            int th = -1, sd = -1;
            for (int i = 0; i < p.Arms.Length; i++)
                if (p.Def.Through.Contains(p.NodeOf[i])) th = Math.Max(th, RankAt(i)); else sd = Math.Max(sd, RankAt(i));
            if (Environment.GetEnvironmentVariable("OSM2ETS_PARTDBG") == "1") Console.Error.WriteLine($"PARTDBG {pf.Model} th {th} sd {sd} {string.Join(",", p.Arms.Select((a, i) => $"{p.NodeOf[i]}:{string.Join("/", a.Road.Runs.Select(x => x.Highway).Distinct())}"))}");
            if (th >= 0 && sd > th) SidePriority.Add(pf);
        }
        return pf;
    }
}
