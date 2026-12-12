// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Zusatzteile (Additional Parts) der Kreuzungs-Prefabs (prefab2/cross_temp). Immer: Mittellinien (_midlines,
/// _midline) und Parkmarkierungen (_parking, _parking_ger, _prk). Vorfahrtsmarkierung (_giveroad) ohne Ampel;
/// Haltlinien (_stopline, _stoplines_1/_2) an Ampeln und dort, wo das Modell keine Vorfahrtsmarkierung hat. Zebrastreifen (_crosswalk, _crs) nur, wo OSM am Prefab einen Zebrastreifen hat
/// (crossing:markings=zebra). Teile mit _a/_b für einzelne Arme bleiben aus (welcher Arm gemeint ist, ist unbekannt),
/// ebenso Varianten anderer Länder (_at, _ch …). Welche Teile ein Modell hat, steht in seiner .pmg: aus dem Spiel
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
        Zebra = new(@"^_(crosswalk|crs)$");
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
    };
    public const float ZebraReach = 6f;

    public static (int Set, int Zebra, int FromPmg) Apply(Map map, List<AreaEntry> zebras, Interchanges.PpdSource? src)
    {
        if (!Enabled) return (0, 0, 0);
        int fromPmg = 0;
        var zp = zebras.Where(z => z.Points.Count > 0).Select(z => new Vector2((float)z.Points[0][0], (float)z.Points[0][1])).ToList();
        int set = 0, zebra = 0;
        foreach (var p in map.MapItems.Values.OfType<Prefab>())
        {
            string[]? parts = null;
            if (src is not null && PrefabFootprint.Descriptor(p) is { } ppd && src.PathOf(ppd) is { } pp)
            {
                if (!pp.Contains("/cross_temp/")) continue;   // nur Kreuzungen (keine Depots, Abzweige, Autobahn-Prefabs)
                if (src.PartsOf(ppd) is { } pl) { parts = pl.ToArray(); fromPmg++; }
            }
            if (parts is null && Known.TryGetValue(p.Model.ToString(), out var kn0)) parts = kn0;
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
            if (parts.Any(x => Zebra.IsMatch(x)) && p.Nodes.Count > 0)
            {
                var c = p.Nodes.Aggregate(Vector2.Zero, (s, n) => s + new Vector2(n.Position.X, n.Position.Z)) / p.Nodes.Count;
                float r = p.Nodes.Max(n => Vector2.Distance(c, new Vector2(n.Position.X, n.Position.Z)));
                if (zp.Any(q => Vector2.Distance(q, c) <= r + ZebraReach)) { foreach (var x in parts.Where(x => Zebra.IsMatch(x))) Add(x); zebra++; }
            }
            if (any) set++;
        }
        return (set, zebra, fromPmg);
    }
}
