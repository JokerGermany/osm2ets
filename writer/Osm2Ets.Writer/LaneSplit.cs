// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Dreispurige Straßen, bei denen OSM nur <c>lanes=3</c> nennt: Welche Richtung zwei Spuren hat, folgt aus dem, was geradeaus anschließt –
/// eine Straße mit bekannter Aufteilung oder zwei Richtungsfahrbahnen mit zwei und einer Spur. Ohne solche Nachbarn bleibt es bei der
/// Landstraße 1+1 (<see cref="Junctions.Class21"/>). Vor allem anderen aufrufen, was nach Spuren fragt.
/// </summary>
public static class LaneSplit
{
    const float Along = 30f;

    static bool Unknown(RunEntry x) => !x.Oneway && x.Lanes == 3 && x.LanesForward is null && x.LanesBackward is null;

    /// <summary>Rückgabe: Zahl der ergänzten Abschnitte.</summary>
    public static int Fill(List<RoadEntry> roads)
    {
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (bool st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        int n = 0;
        for (bool more = true; more;)
        {
            more = false;
            foreach (var r in roads)
                for (int i = 0; i < r.Runs.Count; i++)
                {
                    var x = r.Runs[i];
                    if (!Unknown(x)) continue;
                    // Spuren in Linienrichtung: 2 oder 1, null = unbekannt
                    int? f = (i > 0 ? Forward(r.Runs[i - 1]) : AtEnd(r, true)) ?? (i + 1 < r.Runs.Count ? Forward(r.Runs[i + 1]) : AtEnd(r, false));
                    if (f is null) continue;
                    x.LanesForward = f; x.LanesBackward = 3 - f; n++; more = true;
                }
        }
        return n;

        static int? Forward(RunEntry x) => x.Oneway ? null : (x.LanesForward, x.LanesBackward) switch { ( >= 2, 1) => 2, (1, >= 2) => 1, _ => null };

        int? AtEnd(RoadEntry r, bool atStart)
        {
            if ((atStart ? r.Start : r.End) is not { Kind: "node", OsmNode: long id }) return null;
            var own = Junctions.AwayWithin(r, atStart, Along); if (own.LengthSquared() < 0.5f) return null;
            var on = ends[id].Where(e => e.R != r && Vector2.Dot(Vector2.Normalize(own), Junctions.AwayWithin(e.R, e.AtStart, Along)) < -0.85f)
                             .Select(e => (e.AtStart, Run: e.AtStart ? e.R.Runs[0] : e.R.Runs[^1])).ToList();
            // Spuren, die am Knoten von r weg weiterführen (out) bzw. nach r hinein (into)
            var both = on.Where(e => !e.Run.Oneway && Forward(e.Run) is not null).ToList();
            int? onward = null;
            if (both.Count == 1) onward = both[0].AtStart ? Forward(both[0].Run) : 3 - Forward(both[0].Run);
            else if (both.Count == 0 && on.Where(e => e.Run.Oneway).ToList() is { Count: 2 } pair && pair.Count(e => e.AtStart) == 1)
            {
                int a = pair.First(e => e.AtStart).Run.Lanes ?? 1, b = pair.First(e => !e.AtStart).Run.Lanes ?? 1;
                if ((a, b) is (2, 1) or (1, 2)) onward = a;
            }
            // am Ende laufen die Spuren in Linienrichtung weiter hinaus, am Anfang kommen sie herein
            return onward is null ? null : atStart ? 3 - onward : onward;
        }
    }
}
