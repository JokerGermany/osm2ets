// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Trennt Straßenstücke verschiedener Modellfamilien (Gehweg un11_sw an Straße ger4), die ohne Kreuzung an einem Knoten hängen: zwei Knoten an
/// derselben Stelle. An einem gemeinsamen Knoten sucht das Spiel den Look des einen Stücks auch im Modell des anderen („Unknown look name
/// 'asph_new_01' on model …/ger_road_1.pmd“) – erschlossen aus den Meldungen: Sie nennen genau die Paare, die so aneinander hängen.
/// </summary>
public static class LookSplits
{
    /// <summary>Aus: OSM2ETS_NO_LOOK_SPLITS=1.</summary>
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_LOOK_SPLITS") is null;

    /// <summary>Modellfamilie eines Straßentyps: Buchstaben vor der Nummer (ger4 → ger, un11_sw → un).</summary>
    static string Family(Road r) => new(r.RoadType.ToString().TakeWhile(char.IsLetter).ToArray());

    public static int Apply(Map map)
    {
        if (!Enabled) return 0;
        int n = 0;
        foreach (var a in map.MapItems.Values.OfType<Road>().ToList())
        {
            if (a.ForwardNode is not Node old || old.ForwardItem is not Road b || ReferenceEquals(a, b) || Family(a) == Family(b)) continue;
            if (a.Right.Look == b.Right.Look) continue;
            var node = map.AddNode(old.Position, true, b);
            node.Rotation = old.Rotation; node.FreeRotation = old.FreeRotation; node.ForwardCountry = old.ForwardCountry; node.BackwardCountry = old.BackwardCountry;
            b.Node = node; old.ForwardItem = null; old.IsRed = false;
            n++;
        }
        return n;
    }
}
