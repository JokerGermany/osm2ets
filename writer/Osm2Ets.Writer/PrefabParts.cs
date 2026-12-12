// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Zusatzteile (Additional Parts) der Kreuzungs-Prefabs: Vorfahrtsmarkierung (_giveroad), Mittellinien
/// (_midlines), Parkmarkierungen (_parking) und Haltlinien (_stoplines_1/_stoplines_2) immer; den
/// Zebrastreifen (_crosswalk) nur, wo OSM am Prefab einen Zebrastreifen hat (crossing:markings=zebra).
/// Welche Teile ein Modell hat, steht in seiner .pmg, die nicht vorliegt: daher nur für die im Editor
/// gesehenen Modelle. Aus: OSM2ETS_NO_PARTS=1.
/// </summary>
internal static class PrefabParts
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARTS") != "1";
    public static readonly string[] Always = ["_giveroad", "_midlines", "_parking", "_stoplines_1", "_stoplines_2"];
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

    public static (int Set, int Zebra) Apply(Map map, List<AreaEntry> zebras)
    {
        if (!Enabled) return (0, 0);
        var zp = zebras.Where(z => z.Points.Count > 0).Select(z => new Vector2((float)z.Points[0][0], (float)z.Points[0][1])).ToList();
        int set = 0, zebra = 0;
        foreach (var p in map.MapItems.Values.OfType<Prefab>())
        {
            if (!Known.TryGetValue(p.Model.ToString(), out var parts)) continue;
            bool any = false;
            void Add(string part)
            {
                if (!parts.Contains(part) || p.AdditionalParts.Any(t => t.ToString() == part)) return;
                p.AdditionalParts.Add(part); any = true;
            }
            foreach (var a in Always) Add(a);
            if (parts.Contains("_crosswalk") && p.Nodes.Count > 0)
            {
                var c = p.Nodes.Aggregate(Vector2.Zero, (s, n) => s + new Vector2(n.Position.X, n.Position.Z)) / p.Nodes.Count;
                float r = p.Nodes.Max(n => Vector2.Distance(c, new Vector2(n.Position.X, n.Position.Z)));
                if (zp.Any(q => Vector2.Distance(q, c) <= r + ZebraReach)) { Add("_crosswalk"); zebra++; }
            }
            if (any) set++;
        }
        return (set, zebra);
    }
}
