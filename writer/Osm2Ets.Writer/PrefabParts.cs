// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Zusatzteile (Additional Parts) der Kreuzungs-Prefabs (prefab2/cross_temp). Immer: Mittellinien (_midlines,
/// _midline) und Parkmarkierungen (_parking, _parking_ger, _prk). Vorfahrtsmarkierung (_giveroad) ohne Ampel;
/// Haltlinien (_stopline, _stoplines_1/_2) an Ampeln und dort, wo das Modell keine Vorfahrtsmarkierung hat. Zebrastreifen (_crosswalk) nur, wo OSM am Prefab einen Zebrastreifen hat
/// (crossing:markings=zebra). Teile mit _a/_b für einzelne Arme nur, wo bekannt ist, welches der durchgehenden
/// Straße Vorfahrt gibt (<see cref="ArmParts"/>); Varianten anderer Länder (_at, _ch …) nie. Abzweige und
/// Ausfahrten (prefab2/fork_temp) bekommen alle Markierungsteile, aber nur in der Variante „wall“. Welche Teile ein Modell hat, steht in seiner .pmg: aus dem Spiel
/// gelesen, sonst eine Liste der im Editor gesehenen Modelle. Aus: OSM2ETS_NO_PARTS=1.
/// </summary>
internal static class PrefabParts
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARTS") != "1";
    static readonly System.Text.RegularExpressions.Regex Mid = new(@"^_midlines?$"),
        Park = new(@"^_(parking|parking_ger|prk)$"),
        Give = new(@"^_giveroad$"),
        GiveAny = new(@"^_(giveroad|gvr|gr_)"),   // auch die Teile für einzelne Arme
        Stop = new(@"^_(stopline|stoplines_\d)$"),
        Zebra = new(@"^_crosswalk$");
    public static readonly string[] RoundParts = ["_prki", "_snga", "_sngb", "_sngc", "_sngd"];
    /// <summary>Teile je Prefab-Unit, wie sie der Editor anbietet.</summary>
    private static readonly Dictionary<string, string[]> Known = new()
    {
        // ger_r1_narrow_x_r1_enter_tmpl, ger_r1_narrow_x_r1_t_enter_tmpl
        ["mod_ger_44"] = ["_city_at", "_exit_at", "_giveroad", "_midlines", "_parking", "_prkng_a_at", "_prkng_b_at"],
        ["mod_ger_47"] = ["_city_at", "_exit_at", "_giveroad", "_midlines", "_parking", "_prkng_a_at", "_prkng_b_at"],
        // ger_r1_turn_x_r1_turn_tmpl
        ["ch_42010"] = ["_cross", "_crosswalk", "_parking", "_stoplines_1", "_stoplines_2"],
        // at_r1_x_r1_t_minim_field_tmpl
        ["at_2i02y"] = ["_broken_line", "_city_at", "_exit_at", "_giveroad", "_midlines", "_parking", "_prkng_a_at"],
        // un_cross_0-1_t_1-1_enter_mirrored (Rastplatz-Fahrgasse); un_14080 ist das Spiegelbild dazu
        ["un_1407z"] = ["_crs", "_prk"],
        ["un_14080"] = ["_crs", "_prk"],
        // un_cross_1-1_2-1_t_1-1 und Spiegelbild, un_cross_1-2_t_1-1
        ["un_14022"] = ["_crs", "_gvra", "_gvrb", "_prk", "_smp", "_snga", "_sngb", "_stla", "_stlb"],
        ["un_14023"] = ["_crs", "_gvra", "_gvrb", "_prk", "_smp", "_snga", "_sngb", "_stla", "_stlb"],
        // un_cross_1-1_1-2_t_1-1_mirrored: angenommen, dieselben Teile wie bei seinen Geschwistern
        ["un_14025"] = ["_crs", "_gvra", "_gvrb", "_prk", "_smp", "_snga", "_sngb", "_stla", "_stlb"],
        ["un_14079"] = ["_brk", "_crs", "_cty", "_gvra", "_gvrb", "_prk", "_smp", "_snga", "_sngb", "_stla", "_stlb"],
    };
    /// <summary>Einmündungen und Kreuzungen, deren durchgehende Straße im Prefab ohne Mittel- und Randlinien liegt (ger_r1_narrow_x_r1_minim_t,
    /// ger_r1_narrow_x_r1_minim, ger_r1_x_r1_t_narrow, ger_r1_x_r1_narrow; Teile aus der .pmg): die Linien nur, wo auch die Straße davor
    /// oder dahinter eine Mittellinie hat (<see cref="Lined"/>). Durchgehend ist der Arm Nr. 0.</summary>
    private static readonly Dictionary<string, string[]> KnownLined = new()
    {
        ["mod_ger_45"] = ["_midlines", "_parking"],
        ["mod_ger_46"] = ["_midlines", "_parking"],
        ["mod_ger_67"] = ["_midlines", "_parking", "_stopline", "_semaphores", "_giveroad"],
        ["mod_ger_63"] = ["_midlines_a", "_midlines_b", "_giveroad_a", "_giveroad_b", "_stopline_a", "_stopline_b", "_parking", "_semaphores"],
    };
    /// <summary>Varianten der Fahrbahn mit Mittellinie (mapping.jsonc: markings).</summary>
    static readonly HashSet<string> LinedVariants = ["city_de", "broken_de", "single_de", "warn_de"];

    /// <summary>Hat eine Straße am Prefab eine Mittellinie?</summary>
    static bool Lined(Prefab p) => p.Nodes.SelectMany(n => new[] { n.ForwardItem, n.BackwardItem }).OfType<Road>()
        .Any(r => LinedVariants.Contains(r.Right.Variant.ToString()) || LinedVariants.Contains(r.Left.Variant.ToString()));
    public const float ZebraReach = 6f;
    /// <summary>Teile für einzelne Arme (_a/_b), die der durchgehenden Straße (Def.Through) Vorfahrt geben – im Editor
    /// geprüft: ohne Ampel / mit Ampel.</summary>
    private static readonly Dictionary<string, (string[] Plain, string[] Signals)> ArmParts = new()
    {
        // _b: Mittellinie auf den Knoten 1/3, Vorfahrt achten bzw. Haltlinie an 0/2
        ["ger_r1_x_r1_narrow_tmpl"] = (["_midlines_b", "_giveroad_b"], ["_midlines_b", "_stopline_a", "_stopline_b"]),
        // im Editor gewählt: _sngb Mittellinie der durchgehenden Straße, _crs Randlinie über die Einmündung des
        // Seitenarms (keine Vorfahrt-achten-Linie, _snga wäre die Linie im Seitenarm bzw. für eine abknickende Hauptstraße)
        ["un_cross_1-1_2-1_t_1-1"] = (["_sngb", "_crs"], ["_sngb", "_stla", "_stlb"]),
        ["un_cross_1-1_2-1_t_1-1_mirrored"] = (["_sngb", "_crs"], ["_sngb", "_stla", "_stlb"]),
        // im Editor gewählt: _brk Spurlinien der 2+1-Straße, _crs gestrichelte Linien über die Einmündung
        ["un_cross_1-2_t_1-1"] = (["_brk", "_crs"], ["_brk", "_stla", "_stlb"]),
        // Kette Rücken an Rücken (Test, noch nicht im Editor gewählt): Spurlinien durchgezogen, Rand gestrichelt
        ["un_cross_1-1_1-2_t_1-1"] = (["_snga", "_sngb", "_cross"], ["_snga", "_stla", "_stlb"]),
        // Rechtsabbiegespur (noch nicht im Editor gewählt): wie die beiden Einmündungen, an denen die zweite Spur beginnt
        ["un_cross_1-1_1-2_t_1-1_mirrored"] = (["_sngb", "_crs", "_cross"], ["_sngb", "_stla", "_stlb"]),
        ["un_cross_2-1_t_1-1_invis_enter"] = (["_brka", "_crs"], ["_brka", "_crs"]),
        // im Editor gewählt: _crs gestrichelte Linie über die Einmündung in die Rastplatz-Fahrgasse
        ["un_cross_0-1_t_1-1_enter_mirrored"] = (["_crs"], ["_crs"]),
        ["un_cross_0-1_t_1-1_enter"] = (["_crs"], ["_crs"]),
        ["un_cross_1-2_t_1-1_mirrored"] = (["_brk", "_crs"], ["_brk", "_stla", "_stlb"]),
    };
    /// <summary>Wie <see cref="ArmParts"/>, wenn der Seitenarm die wichtigere Straße ist (Junctions.SidePriority).</summary>
    private static readonly Dictionary<string, (string[] Plain, string[] Signals)> ArmPartsSide = new()
    {
        ["ger_r1_x_r1_narrow_tmpl"] = (["_midlines_a", "_giveroad_a"], ["_midlines_a", "_stopline_a", "_stopline_b"]),
    };
    static readonly System.Text.RegularExpressions.Regex Foreign = new(@"_(at|ch|fr|it|ru|blkw|blke|balt|ib)$");

    /// <summary>Feldwegkreuzungen ohne Zusatzteile (OSM ohne crossing:markings oder =no).</summary>
    public static int Bare;

    static bool Near(Prefab p, List<Vector2> points)
    {
        if (p.Nodes.Count == 0) return false;
        var c = p.Nodes.Aggregate(Vector2.Zero, (s, n) => s + new Vector2(n.Position.X, n.Position.Z)) / p.Nodes.Count;
        float r = p.Nodes.Max(n => Vector2.Distance(c, new Vector2(n.Position.X, n.Position.Z)));
        return points.Any(q => Vector2.Distance(q, c) <= r + ZebraReach);
    }

    public static (int Set, int Zebra, int FromPmg) Apply(Map map, List<AreaEntry> zebras, Interchanges.PpdSource? src,
                                                             IReadOnlySet<Prefab>? trackOnly = null, List<AreaEntry>? marked = null)
    {
        if (!Enabled) return (0, 0, 0);
        int fromPmg = 0;
        var zp = zebras.Where(z => z.Points.Count > 0).Select(z => new Vector2((float)z.Points[0][0], (float)z.Points[0][1])).ToList();
        var mp = (marked ?? []).Where(z => z.Points.Count > 0).Select(z => new Vector2((float)z.Points[0][0], (float)z.Points[0][1])).Concat(zp).ToList();
        Bare = 0;
        int set = 0, zebra = 0;
        foreach (var p in map.MapItems.Values.OfType<Prefab>())
        {
            // Kreisverkehr mit vier Armen: innere Randlinie und die Linien der vier Arme (im Editor gewählt)
            if (p.Model.ToString() == SmallRounds.Cross.Prefab.Unit && Lined(p))
            {
                foreach (var x in RoundParts) if (!p.AdditionalParts.Any(t => t.ToString() == x)) p.AdditionalParts.Add(x);
                set++; continue;
            }
            if (trackOnly?.Contains(p) == true && !Near(p, mp)) { Bare++; continue; }
            if (Junctions.IsLevelCrossing(p.Model.ToString())) continue;   // Teile gesetzt (Junctions.DressCrossing)
            string[]? parts = null;
            (string[] Plain, string[] Signals)? arm = null;
            if (src is not null && PrefabFootprint.Descriptor(p) is { } ppd && src.PathOf(ppd) is { } pp)
            {
                if (pp.Contains("/fork_temp/"))
                {
                    // Richtungswechsel der mittleren Spur: Randlinien und die schräge Linie zwischen den beiden Richtungen
                    if (Path.GetFileNameWithoutExtension(pp) == "un_fork_2-1_trans_1-2_50m")
                    {
                        foreach (var x in new[] { "_prk", "_sng" }) if (!p.AdditionalParts.Any(t => t.ToString() == x)) p.AdditionalParts.Add(x);
                        set++; continue;
                    }
                    // Übergang 1+1 ↔ 2+1 (50 m): Randlinien, Mittellinie, Spurlinie der zusätzlichen Spur. Die ist die linke (Abbiege-
                    // bzw. Überholspur): ihre Linie zweigt von der Mittellinie ab (_brk/_mrga), nicht vom rechten Rand (_brka/_mrg)
                    if (Path.GetFileNameWithoutExtension(pp) is "un_fork_1-1_trans_1-2_50m_alt" or "un_fork_1-1_trans_2-1_50m_alt")
                    {
                        foreach (var x in new[] { "_prka", "_sng", pp.Contains("1-2_50m") ? "_brk" : "_mrga" }) if (!p.AdditionalParts.Any(t => t.ToString() == x)) p.AdditionalParts.Add(x);
                        set++; continue;
                    }
                    // Abzweige/Ausfahrten: nur die Variante „wall“ (ohne eingebaute Linien) braucht die Markierungsteile;
                    // bei den anderen Varianten sind sie ohne Wirkung (im Editor geprüft)
                    var v = p.Variant.ToString();
                    if (!v.Contains("wall") || v.Contains("lines") || src.PartsOf(ppd) is not { } fl) continue;
                    fromPmg++;
                    bool added = false;
                    foreach (var x in fl.Where(x => x.StartsWith('_') && !Foreign.IsMatch(x)))
                        if (!p.AdditionalParts.Any(t => t.ToString() == x)) { p.AdditionalParts.Add(x); added = true; }
                    if (added) set++;
                    continue;
                }
                if (!pp.Contains("/cross_temp/")) continue;   // nur Kreuzungen (keine Depots, Autobahn-Prefabs)
                if (src.PartsOf(ppd) is { } pl) { parts = pl.ToArray(); fromPmg++; }
                var stem = Path.GetFileNameWithoutExtension(pp);
                if (Junctions.SidePriority.Contains(p) && ArmPartsSide.TryGetValue(stem, out var aps)) arm = aps;
                else if (ArmParts.TryGetValue(stem, out var ap)) arm = ap;
            }
            if (parts is null && Known.TryGetValue(p.Model.ToString(), out var kn0)) parts = kn0;
            if (KnownLined.TryGetValue(p.Model.ToString(), out var kn1)) parts = Lined(p) ? parts ?? kn1 : null;
            if (parts is null) continue;
            bool any = false;
            void Add(string part)
            {
                if (p.AdditionalParts.Any(t => t.ToString() == part)) return;
                p.AdditionalParts.Add(part); any = true;
            }
            foreach (var x in parts.Where(x => Mid.IsMatch(x) || Park.IsMatch(x))) Add(x);
            bool signals = p.AdditionalParts.Any(t => t.ToString() == "_semaphores") || !string.IsNullOrEmpty(p.SemaphoreProfile.ToString());
            bool hasGive = parts.Any(x => GiveAny.IsMatch(x));
            if (!signals) foreach (var x in parts.Where(x => Give.IsMatch(x))) Add(x);
            if (signals || !hasGive) foreach (var x in parts.Where(x => Stop.IsMatch(x))) Add(x);
            if (arm is { } am)
                foreach (var x in signals ? am.Signals : am.Plain)
                    if (parts.Contains(x)) Add(x);
            if (parts.Any(x => Zebra.IsMatch(x)) && Near(p, zp)) { foreach (var x in parts.Where(x => Zebra.IsMatch(x))) Add(x); zebra++; }
            if (any) set++;
        }
        return (set, zebra, fromPmg);
    }
}
