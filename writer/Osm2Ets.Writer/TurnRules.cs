// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>Abbiege-Relation aus OSM (type=restriction) mit einem Knoten als via.</summary>
public sealed class TurnRestrictionEntry
{
    public string Osm { get; set; } = "";
    /// <summary>restriction=*: only_right_turn, no_left_turn, …</summary>
    public string Kind { get; set; } = "";
    public long Node { get; set; }
    public List<long> From { get; set; } = [];
    public List<long> To { get; set; } = [];
}

/// <summary>
/// Einmündungen, an denen OSM das Abbiegen beschränkt. Welche Wege durch eine Kreuzung führen, steht in ETS2 fest im Prefab, abschalten lässt
/// sich dort keiner. Fertige Prefabs gibt es für den häufigsten Fall: Eine einspurige Einbahnstraße mündet quer in eine Landstraße
/// (<see cref="In"/>) oder zweigt quer von ihr ab (<see cref="Out"/>). Sie sitzen dort, wo eine Abbiege-Relation diese Einbahnstraße nennt. Der
/// Seitenarm hat nur die eine Spur, und niemand kann falsch herum einfahren; bei In bleibt aus dem Arm aber auch das Linksabbiegen möglich.
/// Flach einmündende Rechtsabbieger haben ihr eigenes Prefab (<see cref="Junctions.ATMRG"/>, <see cref="Junctions.ATDIV"/>).
/// Aus: OSM2ETS_NO_TURNRULES=1.
/// </summary>
public static class TurnRules
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TURNRULES") != "1";
    /// <summary>„ger r1 narrow x oneway in“/„… out“: 0 und 1 durchgehend (14,6 und 16,1 m), 2 der einspurige Arm (18 m). Seine Spur liegt 2,2 m links
    /// der Knotenlinie, wie bei ger2a (<see cref="RunEntry.ExitLane"/>).</summary>
    public static readonly Junctions.Def In = new(new("ch_4201m", "/prefab2/cross_temp/ger/ger_r1_narrow_x_oneway_in.ppd", "default", "ger_1"), [0, 1], [2]),
        Out = new(new("ch_4201n", "/prefab2/cross_temp/ger/ger_r1_narrow_x_oneway_out.ppd", "default", "ger_1"), [0, 1], [2]);
    public static bool Is(Junctions.Def d) => d == In || d == Out;
    /// <summary>So lang (m) sind die Arme; so viel Straße bleibt dahinter für die nächste Kreuzung, am Ende mit dem großen Kreisverkehr so viel.</summary>
    public const float ArmThrough = 16.2f, ArmSide = 18, Beyond = 20, BeyondRound = SmallRounds.CrossReach + 2;
    /// <summary>So weit (m) reicht die flache Einmündung hinter den Knoten; so lang ist ihr Arm mit etwas Straße für den Bogen dahin.</summary>
    public const float SlipReach = 36, SlipSide = 25;
    /// <summary>Winkel (Grad) zwischen Einbahn- und Landstraße mindestens; Knick der Landstraße höchstens.</summary>
    public const float MinDeg = 60, MaxBend = 30;
    /// <summary>Knoten mit einem dieser Prefabs.</summary>
    public static readonly Dictionary<long, Junctions.Def> Nodes = [];

    static RunEntry Run((RoadEntry R, bool AtStart) e) => e.AtStart ? e.R.Runs[0] : e.R.Runs[^1];
    static float Between(Vector2 a, Vector2 b) => MathF.Acos(Math.Clamp(Vector2.Dot(a, b), -1, 1)) * 180 / MathF.PI;

    /// <summary>Knoten suchen und die Einbahnstraßen dort auf den passenden Straßentyp setzen; vor <see cref="LaneCentering"/>.</summary>
    public static int Prepare(List<RoadEntry> roads, List<TurnRestrictionEntry> rules, Func<RunEntry, ResolvedStyle> resolve)
    {
        Nodes.Clear();
        if (!Enabled || rules.Count == 0) return 0;
        foreach (var at in rules.GroupBy(r => r.Node))
        {
            var ends = new List<(RoadEntry R, bool AtStart)>();
            foreach (var r in roads)
                foreach (bool st in new[] { true, false })
                    if (!r.Closed && r.Points.Count >= 2 && (st ? r.Start : r.End) is { Kind: "node" } e && e.OsmNode == at.Key) ends.Add((r, st));
            if (ends.Count != 3 || ends.Count(e => Run(e).Oneway) != 1) continue;
            var side = ends.Single(e => Run(e).Oneway); var x = Run(side);
            // kommt die Einbahnstraße an, betrifft sie eine Regel „von ihr“, geht sie ab, eine „in sie“
            if (x.Lanes is > 1 || x.Bridge || x.Tunnel || !at.Any(r => !r.Kind.EndsWith("u_turn") && (side.AtStart ? r.To : r.From).Any(x.OsmWays.Contains))) continue;
            var main = ends.Where(e => e != side).ToList();
            if (main.Any(e => resolve(Run(e)).RoadType != "ger1")) continue;
            Vector2 Away((RoadEntry R, bool AtStart) e) => Junctions.AwayWithin(e.R, e.AtStart, 20);
            var (a, b, s) = (Away(main[0]), Away(main[1]), Away(side));
            if (Between(a, b) < 180 - MaxBend) continue;
            float Room((RoadEntry R, bool AtStart) e) => (float)Interchanges.ArcLengthOf(e.R)
                - ((e.AtStart ? e.R.End : e.R.Start) is { Kind: "node", OsmNode: long o } ? SmallRounds.Nodes.Contains(o) ? BeyondRound : Beyond : 2);
            // spitz von rechts: einfädeln bzw. abzweigen ohne Gegenverkehr zu kreuzen, das andere Abbiegen gibt es dort nicht
            Junctions.Def? def = null;
            if (Junctions.UseSlipJoints && at.Any(r => r.Kind is "only_right_turn" or "no_left_turn")
                && Junctions.SlipPlan(roads, side.R, at.Key, side.AtStart, true) is { } slip
                && Room(ends.Single(e => e.R == slip.Arms[side.AtStart ? 0 : 1].Road)) >= SlipReach && Room(side) >= SlipSide) def = slip.Def;
            if (def is null && Between(a, s) >= MinDeg && Between(b, s) >= MinDeg && main.All(e => Room(e) >= ArmThrough) && Room(side) >= ArmSide) def = side.AtStart ? Out : In;
            if (def is null) continue;
            foreach (var o in side.AtStart ? side.R.Runs : Enumerable.Reverse(side.R.Runs)) if (o.Oneway) o.ExitLane = true; else break;
            Nodes[at.Key] = def;
        }
        return Nodes.Count;
    }

    public static Junctions.Plan? PlanAt(long node, List<(RoadEntry R, bool AtStart)> list, List<RoadEntry> roads)
    {
        if (!Nodes.TryGetValue(node, out var def) || list.Count != 3 || list.Count(e => Run(e).Oneway) != 1) return null;
        if (!Is(def)) return list.Single(e => Run(e).Oneway) is var z ? Junctions.SlipPlan(roads, z.R, node, z.AtStart, true) : null;
        Junctions.Arm A((RoadEntry R, bool AtStart) e) => new(e.R, Junctions.AwayWithin(e.R, e.AtStart, 20));
        var main = list.Where(e => !Run(e).Oneway).ToList(); var side = list.Single(e => Run(e).Oneway);
        var p = main[0].AtStart ? main[0].R.Points[0] : main[0].R.Points[^1];
        return new() { OsmNode = node, Anchor = MapWriter.ToVector(p), Def = def, Arms = [A(main[0]), A(main[1]), A(side)] };
    }
}
