// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Abbiegepfeile eines OSM-Wegs (turn:lanes) je Fahrtrichtung, die Fahrstreifen von links; je Fahrstreifen seine Richtungen (left,
/// through, right, merge_left, merge_right), leer = kein Pfeil. Points: Linie des Wegs in Wegrichtung [x, z].</summary>
public sealed class TurnEntry
{
    public long Way { get; set; }
    public List<double[]> Points { get; set; } = [];
    public List<List<string>>? Forward { get; set; }
    public List<List<string>>? Backward { get; set; }
}

/// <summary>Modelle der Pfeile und Lage der Fahrstreifen (Zuordnung "turn_arrows").</summary>
public sealed class TurnArrowSpec
{
    /// <summary>Richtungen eines Fahrstreifens (alphabetisch, mit „_“ verbunden, z. B. left_through) → Model-Token; „-“ davor: gespiegelt.</summary>
    public Dictionary<string, string> Models { get; set; } = [];
    /// <summary>Je Straßentyp die Mitten der Fahrstreifen (m rechts der Straßenlinie) in Richtung der Straße, von links.</summary>
    public Dictionary<string, List<float>> Ahead { get; set; } = [];
    /// <summary>Ebenso für die Gegenrichtung, von links aus Sicht ihrer Fahrer (die Mitte zuerst); fehlt sie, ist es eine Einbahnstraße.</summary>
    public Dictionary<string, List<float>> Oncoming { get; set; } = [];

    internal void Validate(string name, List<string> errors)
    {
        foreach (var (k, m) in Models) StyleSpec.CheckToken(m.TrimStart('-'), $"{name}.models.{k}", errors);
    }
}

/// <summary>
/// Richtungspfeile auf der Fahrbahn vor Kreuzungen nach OSM turn:lanes: vor jedem Kreuzungs-Prefab, auf dessen Arm so ein Weg liegt, der erste
/// <see cref="First"/> m vor dem Prefab, weitere alle <see cref="Spacing"/> m, solange der Weg reicht (SCS-Karte: 5 m, dann alle 15–30 m; Mitte des
/// Fahrstreifens, Neigung der Straße). Nur, wenn die Straße der Karte in dieser Richtung so viele Fahrstreifen hat wie der Weg in OSM.
/// Aus: OSM2ETS_NO_TURN_ARROWS=1.
/// </summary>
internal static class TurnArrows
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TURN_ARROWS") != "1";
    public const float First = 6f, Spacing = 22f, Snap = 8f;
    public const int Most = 3;
    const ushort ViewDistance = 200;

    static Vector2 V2(Vector3 p) => new(p.X, p.Z);
    static Vector2 V2(double[] p) => new((float)p[0], (float)p[1]);

    /// <summary>Token und Spiegelung für die Richtungen eines Fahrstreifens; null = kein Pfeil dafür.</summary>
    internal static (string Model, bool Mirror)? ModelFor(TurnArrowSpec spec, List<string> turns)
    {
        if (turns.Count == 0 || !spec.Models.TryGetValue(string.Join("_", turns.Order(StringComparer.Ordinal)), out var m)) return null;
        return (m.TrimStart('-'), m.StartsWith('-'));
    }

    public static (int Arrows, int Arms, int OtherLanes) Apply(Map map, Dictionary<Road, SpeedLimits.Info> info, List<TurnEntry> turns, TurnArrowSpec spec)
    {
        int arrows = 0, arms = 0, other = 0;
        if (!Enabled || turns.Count == 0) return (0, 0, 0);
        var ways = turns.Where(t => t.Points.Count > 1).ToDictionary(t => t.Way);
        foreach (var pf in map.MapItems.Values.OfType<Prefab>().Where(p => p.Nodes.Count > 2).ToList())
            foreach (var start in pf.Nodes)
            {
                // Weg von der Kreuzung weg, durch Übergangs-Prefabs (zwei Knoten) hindurch
                IMapItem cur = pf; INode node = start; float s = 0, next = First; int set = 0; bool any = false, wrong = false;
                for (int guard = 0; guard < 60 && s < First + Most * Spacing && set < Most; guard++)
                {
                    var o = SpeedLimits.Other(node, cur);
                    if (o is Prefab { Nodes.Count: 2 } two)
                    {
                        var far = ReferenceEquals(two.Nodes[0], node) ? two.Nodes[1] : two.Nodes[0];
                        s += Vector3.Distance(node.Position, far.Position); (node, cur) = (far, two);
                        next = MathF.Max(next, s + First);
                        continue;
                    }
                    if (o is not Road r || !info.TryGetValue(r, out var i)) break;
                    bool away = ReferenceEquals(r.Node, node);               // das Straßen-Item führt von der Kreuzung weg
                    var sm = SpeedLimits.Samples(r, away, s);
                    if (sm.Count == 0) break;
                    foreach (var p in sm)
                    {
                        if (p.S < next || set >= Most) continue;
                        // der Weg mit Pfeilen, der hier liegt, und ob er zur Kreuzung hin verläuft
                        var here = i.Run.OsmWays.Where(ways.ContainsKey).Select(w => (T: ways[w], N: Nearest(ways[w], V2(p.P)))).Where(x => x.N.Dist < Snap).OrderBy(x => x.N.Dist).FirstOrDefault();
                        if (here.T is null || i.Run.OsmWays.Any(w => !ways.ContainsKey(w)) && here.N.Beyond) continue;
                        var lanes = Vector2.Dot(here.N.Dir, -p.D) > 0 ? here.T.Forward : here.T.Backward;
                        if (lanes is null) continue;
                        // gefahren wird zur Kreuzung hin: gegen die Richtung des Straßen-Items, wenn es von ihr wegführt
                        if (!(away ? spec.Oncoming : spec.Ahead).TryGetValue(i.Style.RoadType, out var at) || at.Count != lanes.Count || i.Run.Bridge || i.Run.Tunnel) { wrong = true; continue; }
                        var d3 = Slope(sm, p.S); var travel = -d3; var right = new Vector2(-p.D.Y, p.D.X) * (away ? 1 : -1);   // rechts der Straßenlinie
                        for (int k = 0; k < lanes.Count; k++)
                        {
                            if (ModelFor(spec, lanes[k]) is not { } m) continue;
                            var q = V2(p.P) + right * at[k];
                            var item = Model.Add(map, new Vector3(q.X, p.P.Y, q.Y), m.Model, "default", "default");
                            item.Node.Rotation = MathEx.GetNodeRotation(travel); item.ItemFile = ItemFile.Aux; item.ViewDistance = ViewDistance;
                            if (m.Mirror) item.Scale = new Vector3(-1, 1, 1);
                            arrows++; any = true;
                        }
                        set++; next = p.S + Spacing;
                    }
                    s = sm[^1].S; node = away ? r.ForwardNode : r.Node; cur = r;
                }
                if (any) arms++; else if (wrong) other++;
            }
        return (arrows, arms, other);
    }

    /// <summary>Richtung der Fahrbahn mit Neigung bei Laufmeter s (Mittel über 4 m).</summary>
    static Vector3 Slope(List<(float S, Vector3 P, Vector2 D, Road R)> sm, float s)
    {
        var a = sm.LastOrDefault(x => x.S <= s - 2, sm[0]); var b = sm.FirstOrDefault(x => x.S >= s + 2, sm[^1]);
        var d = b.P - a.P;
        return d.LengthSquared() > 1e-4f ? Vector3.Normalize(d) : new Vector3(sm[0].D.X, 0, sm[0].D.Y);
    }

    /// <summary>Abstand, Richtung und ob der Punkt über ein Ende des Wegs hinausliegt.</summary>
    static (float Dist, Vector2 Dir, bool Beyond) Nearest(TurnEntry t, Vector2 p)
    {
        (float, Vector2, bool) best = (float.MaxValue, default, false);
        for (int i = 0; i + 1 < t.Points.Count; i++)
        {
            Vector2 a = V2(t.Points[i]), ab = V2(t.Points[i + 1]) - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
            float u = Vector2.Dot(p - a, ab) / l2, c = Math.Clamp(u, 0, 1), d = Vector2.Distance(p, a + ab * c);
            if (d < best.Item1) best = (d, ab / MathF.Sqrt(l2), i == 0 && u < 0 || i + 2 == t.Points.Count && u > 1);
        }
        return best;
    }
}
