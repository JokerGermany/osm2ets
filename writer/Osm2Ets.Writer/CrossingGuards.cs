// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using System.Text;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Bahnübergang aus OSM (railway=level_crossing).</summary>
public sealed class LevelCrossingEntry
{
    public string Osm { get; set; } = "";
    public double[] Position { get; set; } = [0, 0];
    /// <summary>crossing:barrier: half, double_half, full, yes, no oder null.</summary>
    public string? Barrier { get; set; }
    public bool Light { get; set; }
    public bool Saltire { get; set; }
}

/// <summary>Schranken und Andreaskreuz an Übergängen, deren Prefab keine mitbringt (<c>level_crossings</c> in mapping.jsonc).</summary>
public sealed class CrossingGuardSpec
{
    /// <summary>Pfade (ohne Endung) der Schrankenmodelle des Spiels rechts und links der Straße.</summary>
    public string Right { get; set; } = "";
    public string Left { get; set; } = "";
    /// <summary>Schild „Andreaskreuz“, wo es keine Schranke gibt.</summary>
    public string? Saltire { get; set; }
    /// <summary>Lage (m): vor der Gleismitte, neben dem Fahrbahnrand.</summary>
    public float Before { get; set; } = 4.67f;
    public float Beside { get; set; } = 1f;
    public ushort ViewDistance { get; set; } = 600;

    internal void Validate(string name, List<string> errors)
    {
        foreach (var (k, v) in new[] { ("right", Right), ("left", Left) }) if (!v.StartsWith('/') || v.EndsWith(".pmd") || v.Contains('"')) errors.Add($"{name}.{k}: Pfad ab / ohne Endung erwartet");
        StyleSpec.CheckToken(Saltire, $"{name}.saltire", errors);
        if (Before is < 2 or > 20) errors.Add($"{name}.before: 2–20 erwartet");
        if (Beside is < 0 or > 5) errors.Add($"{name}.beside: 0–5 erwartet");
    }
}

/// <summary>
/// Schranken nach OSM an Bahnübergängen ohne eigene. Das Spiel stellt seine Schranken (ab_right_de, ab_left_de: Halbschranke, Lichtzeichen und Andreaskreuz in
/// einem Modell) nur über ein Prefab auf. Hier stehen sie als gewöhnliche Modelle: eine eigene Definition nennt den Pfad im Spiel, Dateien des Spiels
/// liegen nicht bei. Sie bewegen sich deshalb nicht und bleiben offen. Lage und Drehung wie in den .ppd der Übergänge: 4,67 m vor der Gleismitte,
/// 1 m neben der Fahrbahn; die Vorderseite der Modelle zeigt nach +x, der Baum rechts nach +z und links nach −z. Aus: OSM2ETS_NO_CROSSING_GUARDS=1.
/// </summary>
internal static class CrossingGuards
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_CROSSING_GUARDS") != "1";
    public const string DefFile = "model.osm2ets_crossing.sii", RightToken = "osm_lc_right", LeftToken = "osm_lc_left";
    /// <summary>So weit (m) liegt der Knoten in OSM höchstens von der Mitte des Prefabs.</summary>
    const float Reach = 20f;
    /// <summary>Modelle über dem Boden daneben und über der Fahrbahn (m, wie in den .ppd).</summary>
    const float OverGround = 0.35f, OverRoad = 0.09f;
    /// <summary>Gebraucht für die Definitionsdatei.</summary>
    public static bool Used;

    public sealed record Result(int Barriers, int Saltires, int Lights);

    public static Result Apply(Map map, List<LevelCrossingEntry> entries, CrossingGuardSpec spec, IEnumerable<Junctions.Plan> plans, Ground ground)
    {
        int barriers = 0, saltires = 0, dark = 0; Used = false;
        if (!Enabled) return new(0, 0, 0);
        foreach (var p in plans.Where(p => p.Def == Junctions.RAIL1V))
        {
            var a = p.NodePos[0]; var b = p.NodePos[2]; var mid = (a + b) / 2; var c = new Vector2(mid.X, mid.Z);
            // zweigleisig liegen mehrere Knoten da: was einer nennt, gilt
            var here = entries.Where(e => Vector2.Distance(new((float)e.Position[0], (float)e.Position[1]), c) < Reach).ToList();
            if (here.Count == 0) continue;
            string? kind = here.Select(e => e.Barrier).FirstOrDefault(x => x is not (null or "no"));
            bool saltire = here.Any(e => e.Saltire);
            if (kind is null && here.Any(e => e.Light)) dark++;
            foreach (int k in new[] { 0, 2 })
            {
                var h = Vector2.Normalize(new Vector2(p.Inward[k].X, p.Inward[k].Z)); var right = new Vector2(-h.Y, h.X);
                float side = Junctions.CrossingHalf(p.Def.Prefab.Unit) + spec.Beside;
                Vector3 At(float s) { var q = c - h * spec.Before + right * s; return new(q.X, ground.At(q) is { } y ? MathF.Min(mid.Y + OverRoad, y + OverGround) : mid.Y, q.Y); }
                if (kind is not null)
                {
                    // to = quer zur Straße hin; die Vorderseite (+x) zeigt dem Fahrer entgegen
                    StreetItems.Set(map, new() { Model = RightToken, Turn = 180, ViewDistance = spec.ViewDistance }, At(side), -right); barriers++;
                    if (kind is "full" or "double_half") { StreetItems.Set(map, new() { Model = LeftToken, Turn = 0, ViewDistance = spec.ViewDistance }, At(-side), right); barriers++; }
                }
                else if (saltire && spec.Saltire is { } sign) { StreetItems.Set(map, new() { Sign = sign, Turn = 90, ViewDistance = spec.ViewDistance }, At(side), -right); saltires++; }
            }
        }
        Used = barriers > 0;
        return new(barriers, saltires, dark);
    }

    /// <summary>Definition der Schrankenmodelle; ohne Schranken wird eine alte entfernt.</summary>
    public static bool Write(string defDir, CrossingGuardSpec? spec)
    {
        var path = Path.Combine(defDir, "world", DefFile);
        if (spec is null || !Used) { if (File.Exists(path)) File.Delete(path); return false; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "SiiNunit\n{\n# Schranken an Bahnübergängen (Modelle des Spiels), erzeugt von osm2ets\n" + string.Concat(new[] { (RightToken, spec.Right, "right"), (LeftToken, spec.Left, "left") }.Select(m =>
            $"model_def : model.{m.Item1}\n{{\n\tmodel_desc: \"{m.Item2}.pmd\"\n\tmodel_coll: \"{m.Item2}.pmc\"\n\tname: \"level crossing barrier {m.Item3} (osm2ets)\"\n}}\n\n")) + "}\n", new UTF8Encoding(false));
        return true;
    }
}
