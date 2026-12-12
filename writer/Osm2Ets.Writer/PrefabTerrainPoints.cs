using System.Reflection;
using TruckLib;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Geländepunkte an den Prefab-Knoten: Der Editor erwartet je Knoten so viele, wie die .ppd für die gewählte
/// Modellvariante festlegt, sonst meldet er beim Laden „Terrain point count doesn't match the saved value!“
/// (v378: 89 Kreuzungs-Prefabs). TruckLib setzt die Zahl nur, wenn <c>Prefab.Add</c> das Modell bekommt, und liest
/// dabei die Punkte der Variante auch an Knoten, die nur eine gemeinsame Liste für alle Varianten haben (Schlüssel 0)
/// – das wirft. Deshalb hier nach dem Setzen aller Prefabs: Variante in der .pmd suchen, Punkte der Variante oder
/// sonst die gemeinsame Liste zählen, Zahl setzen und das Raster der Knotengelände neu berechnen.
/// </summary>
public static class PrefabTerrainPoints
{
    /// <summary>OSM2ETS_PREFAB_TP=0: Punktzahlen nicht setzen (Stand bis v380).</summary>
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_PREFAB_TP") != "0";
    /// <summary>OSM2ETS_CORNER_TP=0: Geländepunkte der Ecken nicht mitzählen.</summary>
    public static bool CornersEnabled = Environment.GetEnvironmentVariable("OSM2ETS_CORNER_TP") != "0";

    private static readonly Dictionary<Prefab, PrefabDescriptor> Placed = new(ReferenceEqualityComparer.Instance);

    public static void Register(Prefab pf, PrefabDescriptor ppd) => Placed[pf] = ppd;
    public static void Reset() => Placed.Clear();

    /// <summary>Setzt die Punktzahlen; Rückgabe: Prefabs mit geänderter Zahl, −1 ohne Zugriff (TruckLib-Version).</summary>
    public static (int Changed, int NoModel) Apply(Map map, Interchanges.PpdSource src)
    {
        var prop = typeof(PrefabTerrain).GetProperty("TerrainPointCount", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (prop is null || prop.PropertyType != typeof(int)) return (-1, 0);
        int changed = 0, noModel = 0;
        foreach (var (pf, ppd) in Placed)
        {
            if (!map.MapItems.ContainsKey(pf.Uid) || pf.PrefabNodes is not { } pn) continue;
            var vars = src.VariantsOf(ppd);
            int vi = vars?.FindIndex(v => v == pf.Variant) ?? -1;
            if (vi < 0)
            {
                noModel++;
                if (Environment.GetEnvironmentVariable("OSM2ETS_TPDBG") == "1")
                    Console.Error.WriteLine($"TPDBG {pf.Model} Variante {pf.Variant}: .pmd-Varianten {(vars is null ? "keine .pmd" : string.Join(",", vars))}");
                continue;
            }
            if (Environment.GetEnvironmentVariable("OSM2ETS_TPDBG") == "1" && pf.Origin != 0)
            {
                var c = ppd.Nodes.Select(n => n.TerrainPoints.TryGetValue(vi, out var l1) ? l1.Count : n.TerrainPoints.TryGetValue(0, out var l2) ? l2.Count : 0).ToList();
                var rotd = Enumerable.Range(0, c.Count).Select(k => c[(k + pf.Origin) % c.Count]).ToList();
                Console.Error.WriteLine($"TPORIG {pf.Model} origin {pf.Origin} ppd [{string.Join(",", c)}] gedreht [{string.Join(",", rotd)}] {(c.SequenceEqual(rotd) ? "gleich" : "VERSCHIEDEN")}");
            }
            bool any = false;
            int nn = Math.Min(pn.Length, ppd.Nodes.Count);
            // Ecken (z. B. Gehweg-Ecke) bringen eigene Geländepunkte mit: Knoten 0 der Ecke an Knoten k, Knoten 1 an k+1
            var extra = new int[nn];
            if (CornersEnabled)
                for (int k = 0; k < nn; k++)
                {
                    var tok = pn[k].Model.ToString();
                    if (string.IsNullOrEmpty(tok) || src.CornerPpd(tok) is not { } cp) continue;
                    int Pts(int j) => j < cp.Nodes.Count && cp.Nodes[j].TerrainPoints.TryGetValue(0, out var cl) ? cl.Count : 0;
                    extra[k] += Pts(0);
                    extra[(k + 1) % nn] += Pts(1);
                }
            for (int i = 0; i < nn; i++)
            {
                var tp = ppd.Nodes[i].TerrainPoints;
                int count = (tp.TryGetValue(vi, out var l) ? l.Count : tp.TryGetValue(0, out var l0) ? l0.Count : 0) + extra[i];
                var t = pn[i].Terrain;
                if ((int)prop.GetValue(t)! == count) continue;
                prop.SetValue(t, count);
                t.CalculateQuadGrid();
                any = true;
            }
            if (any) changed++;
        }
        return (changed, noModel);
    }
}
