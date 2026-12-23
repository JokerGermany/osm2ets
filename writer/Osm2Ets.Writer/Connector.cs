// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Wählt an jedem OSM-Knoten das Paar von Straßenenden, das am geradesten
/// durchläuft, und verbindet es. ETS2 erlaubt je Knoten nur zwei verbundene
/// Straßenstücke (Rückwärts- und Vorwärtsseite); Abzweige brauchen Prefabs.
/// Zweirichtungsstraßen werden bei Bedarf umgedreht, damit Ende auf Anfang trifft.
/// </summary>
public static class Connector
{
    /// <summary>Größte Abweichung vom Geradeauslauf, die noch verbunden wird.</summary>
    public const double MaxTurnDeg = 50.0, MaxTurnDeg2 = 60.0;

    private sealed record End(RoadEntry Road, bool AtStart, Vector2 Away);

    /// <summary>Straßenenden, die geradeaus aneinanderstoßen, aber wegen an Prefabs gebundener Richtungen nicht
    /// verbunden werden konnten (werden nicht als Abzweig gekürzt).</summary>
    public static readonly HashSet<(RoadEntry, bool)> Aligned = [];
    /// <summary>Malus eines Wechsels Asphalt ↔ Schotter; größer als jeder Knick, bis zu dem verbunden wird. Aus: OSM2ETS_NO_KEEP_SURFACE=1.</summary>
    public const double SurfaceMix = 60;
    public static bool KeepSurface = Environment.GetEnvironmentVariable("OSM2ETS_NO_KEEP_SURFACE") != "1";
    /// <summary>Malus eines Wechsels Straße ↔ Fuß-/Radweg, ebenso größer als jeder Knick.</summary>
    public const double FootMix = 60;
    /// <summary>Malus eines Wechsels zwischen Straße und Zufahrt oder Feldweg (highway=service, track): Die Straße geht in eine
    /// Straße über, auch wenn eine Zufahrt bis zu so viel Grad gerader liegt.</summary>
    public const double ClassMix = 30;
    static bool Minor(RunEntry x) => x.Highway is "service" or "track";
    static RunEntry RunOf((RoadEntry Road, bool AtStart) e) => e.AtStart ? e.Road.Runs[0] : e.Road.Runs[^1];

    /// <summary>Paare aus <see cref="Aligned"/> (für einen zweiten Versuch mit anderem Prefab-Ursprung).</summary>
    public static readonly List<(RoadEntry, RoadEntry)> Conflicts = [];

    public static (List<(RoadEntry From, RoadEntry To)> Pairs, int Reversed) Plan(List<RoadEntry> roads, IEnumerable<RoadEntry>? fixedRoads = null)
    {
        Aligned.Clear(); Conflicts.Clear();
        var fixedOrientation = new HashSet<RoadEntry>(fixedRoads ?? []);
        var hardFixed = new HashSet<RoadEntry>(fixedOrientation);
        var reversedSet = new HashSet<RoadEntry>();
        var used = new HashSet<(RoadEntry, bool)>();
        var pairs = new List<(RoadEntry, RoadEntry)>();

        var byNode = new Dictionary<long, List<(RoadEntry Road, bool AtStart)>>();
        foreach (var r in roads)
        {
            if (r.Points.Count < 2) continue;
            foreach (bool atStart in new[] { true, false })
            {
                var info = atStart ? r.Start : r.End;
                if (info?.Kind != "node" || info.OsmNode is null) continue;
                if (!byNode.TryGetValue(info.OsmNode.Value, out var list)) byNode[info.OsmNode.Value] = list = [];
                list.Add((r, atStart));
            }
        }

        // Kandidaten über alle Knoten, beste (geradeste, gleiche Rolle) zuerst
        var candidates = new List<(double Score, (RoadEntry, bool) A, (RoadEntry, bool) B)>();
        foreach (var ends in byNode.Values)
        {
            for (int i = 0; i < ends.Count; i++)
            for (int j = i + 1; j < ends.Count; j++)
            {
                var a = ends[i]; var b = ends[j];
                if (a.Road == b.Road) continue; // geschlossener Ring: nicht mit sich selbst
                var va = Away(a.Road, a.AtStart); var vb = Away(b.Road, b.AtStart);
                double cos = Vector2.Dot(va, vb); // -1 = genau gegenüber = geradeaus
                double turn = 180.0 - Math.Acos(Math.Clamp(cos, -1, 1)) * 180.0 / Math.PI;
                // nur zwei Straßenenden am Knoten: etwas mehr Knick zulassen – sonst Lücke (kurzes Stück
                // zwischen Kreuzungs-Prefab und Spurwechsel 2+1 → 1+1 vor der B 85: 55°)
                if (turn > (ends.Count == 2 ? MaxTurnDeg2 : MaxTurnDeg)) continue;
                double score = turn + (a.Road.Role == b.Road.Role ? 0 : 30) + (a.Road.Role == "core" ? 0 : 5);
                // Zweirichtungsstraße läuft lieber in eine Zweirichtungsstraße weiter als in eine Einbahn-
                // Rampe (2+1 geht durch, die Ausfahrt zweigt ab)
                bool oa = (a.AtStart ? a.Road.Runs[0] : a.Road.Runs[^1]).Oneway, ob = (b.AtStart ? b.Road.Runs[0] : b.Road.Runs[^1]).Oneway;
                if (oa != ob) score += 40;
                // Asphalt läuft in Asphalt weiter, Schotter in Schotter – auch wenn der andere Belag gerader liegt: Sonst ging die
                // Landstraße ohne Übergang in den Feldweg über, und die befestigte Straße zweigte daneben ab
                if (KeepSurface && Junctions.IsDirtTrack(RunOf(a)) != Junctions.IsDirtTrack(RunOf(b))) score += SurfaceMix;
                // Eine Straße geht in eine Straße über, auch wenn ein Fußweg 2° gerader liegt: Sonst begann der Fußweg mitten auf
                // der Fahrbahn, und die andere Straße endete als Abzweig davor
                if (Overlaps.IsFoot(RunOf(a)) != Overlaps.IsFoot(RunOf(b))) score += FootMix;
                if (Minor(RunOf(a)) != Minor(RunOf(b))) score += ClassMix;
                candidates.Add((score, a, b));
            }
        }
        candidates.Sort((x, y) => x.Score.CompareTo(y.Score));

        var dbgIds = Environment.GetEnvironmentVariable("OSM2ETS_CONNDBG")?.Split(',');
        foreach (var (sc, a, b) in candidates)
        {
            if (dbgIds is not null && (dbgIds.Contains(a.Item1.Id) || dbgIds.Contains(b.Item1.Id)))
                Console.Error.WriteLine($"CONN {a.Item1.Id}{(a.Item2 ? "^" : "$")} {b.Item1.Id}{(b.Item2 ? "^" : "$")} score {sc:0} used {used.Contains(a)}/{used.Contains(b)} fixed {fixedOrientation.Contains(a.Item1)}/{fixedOrientation.Contains(b.Item1)} hard {hardFixed.Contains(a.Item1)}/{hardFixed.Contains(b.Item1)}");
            if (used.Contains(a) || used.Contains(b)) continue;
            // Gewünscht: Ende (AtStart=false) von "from" trifft Anfang (AtStart=true) von "to".
            // Effektive Lage nach eventuellem Umdrehen:
            bool aStart = a.Item2 ^ reversedSet.Contains(a.Item1);
            bool bStart = b.Item2 ^ reversedSet.Contains(b.Item1);
            if (aStart == bStart)
            {
                // eins von beiden umdrehen, wenn erlaubt
                var flip = CanFlip(b.Item1, fixedOrientation) ? b.Item1 : CanFlip(a.Item1, fixedOrientation) ? a.Item1 : null;
                if (flip is null)
                {
                    // beide schon festgelegt: eine Seite samt ihrer bisher verbundenen Kette umdrehen, wenn
                    // die Kette nirgends an ein Prefab gebunden ist und keine Einbahnstraße enthält
                    var chain = ChainOf(b.Item1, pairs);
                    if (!chain.All(r => !hardFixed.Contains(r) && r.Runs.All(x => !x.Oneway)))
                    {
                        chain = ChainOf(a.Item1, pairs);
                        if (!chain.All(r => !hardFixed.Contains(r) && r.Runs.All(x => !x.Oneway)))
                        {
                            // Richtungen beider Ketten an Prefabs gebunden: nicht verbindbar, aber geradeaus
                            // fortgesetzt – die Enden bleiben Stoß an Stoß (nicht als Abzweig kürzen)
                            Aligned.Add(a); Aligned.Add(b);
                            Conflicts.Add((a.Item1, b.Item1));
                            used.Add(a); used.Add(b);
                            continue;
                        }
                    }
                    foreach (var r in chain) if (!reversedSet.Add(r)) reversedSet.Remove(r);
                    for (int k = 0; k < pairs.Count; k++)
                        if (chain.Contains(pairs[k].Item1)) pairs[k] = (pairs[k].Item2, pairs[k].Item1);
                    aStart = a.Item2 ^ reversedSet.Contains(a.Item1);
                    bStart = b.Item2 ^ reversedSet.Contains(b.Item1);
                    fixedOrientation.Add(a.Item1); fixedOrientation.Add(b.Item1);
                    used.Add(a); used.Add(b);
                    pairs.Add(aStart ? (b.Item1, a.Item1) : (a.Item1, b.Item1));
                    continue;
                }
                if (!reversedSet.Add(flip)) reversedSet.Remove(flip);
                aStart = a.Item2 ^ reversedSet.Contains(a.Item1);
                bStart = b.Item2 ^ reversedSet.Contains(b.Item1);
            }
            fixedOrientation.Add(a.Item1);
            fixedOrientation.Add(b.Item1);
            used.Add(a); used.Add(b);
            pairs.Add(aStart ? (b.Item1, a.Item1) : (a.Item1, b.Item1));
        }

        if (dbgIds is not null)
            foreach (var pp in pairs.Where(pp => dbgIds.Contains(pp.Item1.Id) || dbgIds.Contains(pp.Item2.Id)))
                Console.Error.WriteLine($"PAIR {pp.Item1.Id} > {pp.Item2.Id}");
        foreach (var r in reversedSet) Reverse(r);
        return (pairs, reversedSet.Count);
    }

    /// <summary>Alle über bisherige Paare verbundenen Straßen.</summary>
    private static HashSet<RoadEntry> ChainOf(RoadEntry start, List<(RoadEntry, RoadEntry)> pairs)
    {
        var set = new HashSet<RoadEntry> { start };
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (x, y) in pairs)
            {
                if (set.Contains(x) && set.Add(y)) grew = true;
                if (set.Contains(y) && set.Add(x)) grew = true;
            }
        }
        return set;
    }

    private static bool CanFlip(RoadEntry r, HashSet<RoadEntry> fixedSet) =>
        !fixedSet.Contains(r) && r.Runs.All(x => !x.Oneway);

    /// <summary>Richtung vom Knoten weg in die Straße hinein (x/z).</summary>
    private static Vector2 Away(RoadEntry r, bool atStart)
    {
        var p = r.Points;
        double[] a = atStart ? p[0] : p[^1];
        double[] b = atStart ? p[1] : p[^2];
        var v = new Vector2((float)(b[0] - a[0]), (float)(b[2] - a[2]));
        return v.LengthSquared() > 0 ? Vector2.Normalize(v) : v;
    }

    /// <summary>Dreht eine Straße um (Punkte, Läufe, Endinformationen).</summary>
    public static void Reverse(RoadEntry r)
    {
        int segments = r.Points.Count - 1;
        r.Points.Reverse();
        r.Runs = r.Runs.Select(x => { var (f, t) = (segments - x.To, segments - x.From); x.From = f; x.To = t; x.SwapDirections(); x.Sidewalk = SwapSide(x.Sidewalk); x.Shoulder = SwapSide(x.Shoulder); return x; })
                       .OrderBy(x => x.From).ToList();
        (r.Start, r.End) = (r.End, r.Start);
    }

    /// <summary>Seitenangabe (left/right) beim Umdrehen der Straßenlinie tauschen.</summary>
    private static string? SwapSide(string? v) => v switch { "left" => "right", "right" => "left", _ => v };
}
