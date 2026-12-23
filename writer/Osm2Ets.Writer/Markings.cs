// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>Varianten einer Straßenvorlage nach der Fahrbahnmarkierung (Zuordnung "markings"); ein fehlender Wert lässt die Vorgabe des
/// Spiels.</summary>
public sealed class MarkingSpec
{
    /// <summary>Ohne Markierung.</summary>
    public string? None { get; set; }
    /// <summary>In Ortschaften.</summary>
    public string? Urban { get; set; }
    /// <summary>Außerhalb.</summary>
    public string? Rural { get; set; }
    /// <summary>Überholverbot (OSM overtaking=no).</summary>
    public string? NoOvertaking { get; set; }
    /// <summary>Außerorts auf den letzten <see cref="Markings.Approach"/> m vor einer Kreuzung.</summary>
    public string? Approach { get; set; }
    /// <summary>Die Vorlage hat links und rechts eigene Modelle: Variante auf beiden Seiten.</summary>
    public bool BothSides { get; set; }

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(None, $"{name}.none", errors);
        StyleSpec.CheckToken(Urban, $"{name}.urban", errors);
        StyleSpec.CheckToken(Rural, $"{name}.rural", errors);
        StyleSpec.CheckToken(NoOvertaking, $"{name}.no_overtaking", errors);
        StyleSpec.CheckToken(Approach, $"{name}.approach", errors);
    }
}

/// <summary>Fahrbahnmarkierungen nach OSM (lane_markings, overtaking) und Lage: innerorts andere als außerorts.</summary>
public static class Markings
{
    /// <summary>So weit (m) vor einem Kreuzungs-Prefab beginnt die Warnlinie.</summary>
    public const float Approach = 45f;
    /// <summary>Bis so weit (m) neben einer Wohnfläche zählt eine Straße noch als innerorts.</summary>
    public const float UrbanReach = 20f;

    /// <summary>Je Abschnitt die Variante wählen, wo der Stil keine nennt. Gibt die Länge (km) je Art zurück.</summary>
    public static SortedDictionary<string, double> Apply(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles,
        Dictionary<string, MarkingSpec>? specs, List<CityLimitEntry> limits)
    {
        var km = new SortedDictionary<string, double>();
        if (specs is null || specs.Count == 0) return km;
        var towns = limits.SelectMany(l => l.Residential.Concat(l.BuiltUp)).Where(r => r.Count > 2).Select(r => r.Select(p => new Vector2((float)p[0], (float)p[^1])).ToArray())
            .DistinctBy(r => (r.Length, r[0], r[r.Length / 2])).Select(r => (Ring: r, Min: r.Aggregate(Vector2.Min) - new Vector2(UrbanReach), Max: r.Aggregate(Vector2.Max) + new Vector2(UrbanReach))).ToList();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var ss)) continue;
            var arc = new double[r.Points.Count];
            for (int k = 1; k < arc.Length; k++) arc[k] = arc[k - 1] + Math.Sqrt(Math.Pow(r.Points[k][0] - r.Points[k - 1][0], 2) + Math.Pow(r.Points[k][2] - r.Points[k - 1][2], 2));
            for (int i = 0; i < ss.Length && i + 1 < r.Points.Count; i++)
            {
                if (!specs.TryGetValue(ss[i].RoadType, out var m) || ss[i].Right?.Variant is not null) continue;
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
                var mid = new Vector2((float)(r.Points[i][0] + r.Points[i + 1][0]) / 2, (float)(r.Points[i][2] + r.Points[i + 1][2]) / 2);
                var (kind, v) = run.Markings == false ? ("ohne", m.None)
                    : run.Overtaking == "no" && m.NoOvertaking is not null ? ("Überholverbot", m.NoOvertaking)
                    : towns.Any(t => Inside(t.Ring, t.Min, t.Max, mid)) ? ("innerorts", m.Urban)
                    : m.Approach is not null && (r.Start?.Kind == "prefab" && arc[i] < Approach - 10 || r.End?.Kind == "prefab" && arc[^1] - arc[i + 1] < Approach - 10) && arc[i + 1] - arc[i] < 2 * Approach ? ("vor Kreuzungen", m.Approach)
                    : ("außerorts", m.Rural);
                km[kind] = km.GetValueOrDefault(kind) + (arc[i + 1] - arc[i]) / 1000;
                if (v is null) continue;
                ss[i] = ss[i] with { Right = (ss[i].Right ?? new SideSpec()) with { Variant = v }, Left = m.BothSides ? (ss[i].Left ?? new SideSpec()) with { Variant = v } : ss[i].Left };
            }
        }
        return km;
    }

    static bool Inside(Vector2[] ring, Vector2 min, Vector2 max, Vector2 q)
    {
        if (q.X < min.X || q.Y < min.Y || q.X > max.X || q.Y > max.Y) return false;
        bool c = false; float best = float.MaxValue;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            Vector2 a = ring[j], b = ring[i], d = b - a;
            if ((b.Y > q.Y) != (a.Y > q.Y) && q.X < (a.X - b.X) * (q.Y - b.Y) / (a.Y - b.Y) + b.X) c = !c;
            float t = d.LengthSquared() > 1e-6f ? Math.Clamp(Vector2.Dot(q - a, d) / d.LengthSquared(), 0, 1) : 0;
            best = MathF.Min(best, Vector2.Distance(q, a + d * t));
        }
        return c || best < UrbanReach;
    }
}
