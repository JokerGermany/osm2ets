// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using System.Text;
using TruckLib;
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

/// <summary>Schranken und Andreaskreuz an Bahnübergängen (<c>level_crossings</c> in mapping.jsonc).</summary>
public sealed class CrossingGuardSpec
{
    /// <summary>Schranke des Spiels für das schmale Prefab: Pfade ohne Endung von Modell (.pmd/.pmc) und Bewegungen (.pma).</summary>
    public string Barrier { get; set; } = "";
    public string Down { get; set; } = "";
    public string Up { get; set; } = "";
    public string? Sound { get; set; }
    /// <summary>Schild „Andreaskreuz“, wo es keine Schranke gibt.</summary>
    public string? Saltire { get; set; }
    /// <summary>Lage des Andreaskreuzes (m): vor der Gleismitte, neben dem Fahrbahnrand.</summary>
    public float Before { get; set; } = 4.67f;
    public float Beside { get; set; } = 1f;
    public ushort ViewDistance { get; set; } = 600;

    internal void Validate(string name, List<string> errors)
    {
        foreach (var (k, v) in new[] { ("barrier", Barrier), ("down", Down), ("up", Up) })
            if (!v.StartsWith('/') || v.Contains('.') || v.Contains('"')) errors.Add($"{name}.{k}: Pfad ab / ohne Endung erwartet");
        if (Sound?.Contains('"') == true) errors.Add($"{name}.sound: keine Anführungszeichen");
        StyleSpec.CheckToken(Saltire, $"{name}.saltire", errors);
        if (Before is < 2 or > 20) errors.Add($"{name}.before: 2–20 erwartet");
        if (Beside is < 0 or > 5) errors.Add($"{name}.beside: 0–5 erwartet");
    }
}

/// <summary>
/// Schranken nach OSM crossing:barrier. Bewegen können sie sich nur als „Ampel“ eines Prefabs: Das stellt sie erst auf, wenn sein Flag „Ampeln“ gesetzt ist
/// (<see cref="ItemFlags.PrefabSemaphores"/>, so an allen deutschen at_2i04h der SCS-Karte). Die Universal-Übergänge nennen dazu mehrere Gruppen; gewählt wird eine
/// wie im Editor über das Profil (Name mit gesetztem höchsten Bit, dazu „Custom semaphores“). Ihr Modell lc_s_right gibt es nur für Dänemark, Finnland,
/// Schweden und Norwegen – eine eigene Definition ergänzt es für Deutschland und nennt die Pfade der deutschen Schranke im Spiel (mit Licht und Andreaskreuz).
/// Ohne Schranke, aber mit crossing:saltire=yes: ein Andreaskreuz an Übergängen ohne eigenes. Aus: OSM2ETS_NO_CROSSING_GUARDS=1.
/// </summary>
internal static class CrossingGuards
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_CROSSING_GUARDS") != "1";
    public const string DefFile = "semaphore_model.osm2ets.sii", Unit = "tr_sem_mdl.lc_s_right.germany", Group = "small_r";
    /// <summary>Datei aus v581/v582 mit festen Modellen; das Spiel wies sie ab.</summary>
    const string OldDefFile = "model.osm2ets_crossing.sii";
    /// <summary>So weit (m) liegt der Knoten in OSM höchstens von der Mitte des Übergangs.</summary>
    const float Reach = 20f;
    /// <summary>Andreaskreuz über dem Boden daneben, höchstens so weit über der Fahrbahn (m).</summary>
    const float OverRoad = 0.09f;
    /// <summary>Gebraucht für die Definitionsdatei; mit und ohne Schranken gebaute Übergänge.</summary>
    public static bool Used; public static int Barriers, Open;

    public static void Reset() { Used = false; Barriers = Open = 0; }

    static IEnumerable<LevelCrossingEntry> At(IEnumerable<LevelCrossingEntry> entries, Vector2 c) =>
        entries.Where(e => Vector2.Distance(new((float)e.Position[0], (float)e.Position[1]), c) < Reach);

    /// <summary>Schranke laut OSM: ihr Wert, „no“, oder null ohne Angabe. Zweigleisig liegen mehrere Knoten da: Was einer nennt, gilt.</summary>
    public static string? BarrierAt(IEnumerable<LevelCrossingEntry>? entries, Vector2 c)
    {
        if (!Enabled || entries is null) return null;
        var all = At(entries, c).Select(e => e.Barrier).Where(b => b is not null).ToList();
        return all.FirstOrDefault(b => b != "no") ?? all.FirstOrDefault();
    }

    public static bool HasBarrier(string? barrier) => barrier is not (null or "no");

    /// <summary>Name einer Schrankengruppe der .ppd als Profil, wie der Editor ihn schreibt.</summary>
    internal static Token GroupToken(string name) => new(new Token(name).Value | 1UL << 63);

    /// <summary>Schranken eines Übergangs-Prefabs aufstellen; ohne Angabe in OSM stehen sie, nur bei „no“ nicht.</summary>
    public static void Arm(Prefab pf, string? barrier)
    {
        if (!Enabled || pf.Model.ToString() == Junctions.RAIL1V.Prefab.Unit) return;
        if (barrier == "no") { Open++; return; }
        ItemFlags.Set(pf, ItemFlags.PrefabSemaphores, true); Barriers++;
        if (pf.Model.ToString() != Junctions.RAIL1N.Prefab.Unit) return;       // die anderen nennen die Schranke des Landes selbst
        pf.SemaphoreProfile = GroupToken(Group); pf.CustomSemaphores = true; Used = true;
    }

    /// <summary>Andreaskreuze an Übergängen, deren Prefab nichts aufstellt. Rückgabe: ihre Zahl.</summary>
    public static int Saltires(Map map, List<LevelCrossingEntry> entries, CrossingGuardSpec spec, IEnumerable<Junctions.Plan> plans, Ground ground)
    {
        int n = 0;
        if (!Enabled || spec.Saltire is not { } sign) return 0;
        foreach (var p in plans.Where(p => p.Def == Junctions.RAIL1V))
        {
            var mid = (p.NodePos[0] + p.NodePos[2]) / 2; var c = new Vector2(mid.X, mid.Z);
            if (!At(entries, c).Any(e => e.Saltire)) continue;
            foreach (int k in new[] { 0, 2 })
            {
                var h = Vector2.Normalize(new Vector2(p.Inward[k].X, p.Inward[k].Z)); var right = new Vector2(-h.Y, h.X);
                var q = c - h * spec.Before + right * (Junctions.CrossingHalf(p.Def.Prefab.Unit) + spec.Beside);
                StreetItems.Set(map, new() { Sign = sign, Turn = 90, ViewDistance = spec.ViewDistance }, new(q.X, MathF.Min(mid.Y + OverRoad, ground.At(q) ?? mid.Y), q.Y), -right); n++;
            }
        }
        return n;
    }

    /// <summary>Definition der deutschen Schranke für das schmale Prefab; ungebraucht wird eine alte entfernt.</summary>
    public static bool Write(string defDir, CrossingGuardSpec? spec)
    {
        var world = Path.Combine(defDir, "world"); var path = Path.Combine(world, DefFile);
        foreach (var old in new[] { Path.Combine(world, OldDefFile), path }) if (File.Exists(old)) File.Delete(old);
        if (spec is null || !Used) return false;
        Directory.CreateDirectory(world);
        File.WriteAllText(path, $$"""
            SiiNunit
            {
            # Deutsche Schranke (Modell des Spiels) für schmale Universal-Bahnübergänge, erzeugt von osm2ets
            tr_semaphore_model : {{Unit}}
            {
            	name: "lc_s_right_de"
            	model_desc: "{{spec.Barrier}}.pmd"
            	model_coll: "{{spec.Barrier}}.pmc"
            	state_anim: 4
            	state_anim[0]: ""
            	state_anim[1]: "{{spec.Down}}.pma"
            	state_anim[2]: "{{spec.Up}}.pma"
            	state_anim[3]: ""{{(spec.Sound is { } s ? $"\n\tsounds[]: \"{s}\"" : "")}}
            }
            }

            """.Replace("\r", ""), new UTF8Encoding(false));
        return true;
    }
}
