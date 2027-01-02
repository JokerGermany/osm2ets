// SPDX-License-Identifier: GPL-2.0-or-later
using System.Reflection;
using System.Text;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Definitionen der Ampeln im Mod: Profil und Modelle. Wer wo hält, steht im Zwischenformat (osm2ets/signals.py). Die Masten sind die deutschen des Spiels,
/// der Mod nennt nur deren Pfade.
/// </summary>
public static class Signals
{
    public const string ProfileFile = "def/world/semaphore_profile.osm2ets.sii", ModelFile = "def/world/semaphore_model.osm2ets.sii";
    /// <summary>Profile nach den Straßen mit eigener Phase für Linksabbieger: keine, die wichtigere, die querende, beide.</summary>
    static readonly string[] Profiles = ["o2_2ph", "o2_ml", "o2_cl", "o2_mcl"];

    /// <summary>Profil einer Kreuzung: Die Nummern ab 4 gehören den Linksabbiegern.</summary>
    public static Token Profile(JunctionEntry j) => Profiles[(j.Lights.Exists(q => q.Id == 4) ? 1 : 0) + (j.Lights.Exists(q => q.Id == 5) ? 2 : 0)];

    /// <summary>Je Nummer der Ampel: Modell und Art. Gerade: die wichtigere Straße, ungerade: die querende; ab 2 mit Ausleger, ab 4 für die Linksabbieger, ab 6 für die
    /// Spuren daneben.</summary>
    static readonly (string Model, string Type)[] Lights =
        [("o2_single", "traffic_light_major"), ("o2_single", "traffic_light_minor"), ("o2_city", "traffic_light_major"), ("o2_city", "traffic_light_minor"),
         ("o2_left", "traffic_light_major"), ("o2_left", "traffic_light_minor"), ("o2_ahead", "traffic_light_major"), ("o2_ahead", "traffic_light_minor")];
    static readonly (string Name, string Model)[] Masts = [("o2_single", "single_de"), ("o2_city", "city_de"), ("o2_left", "city_left_de"), ("o2_ahead", "city_str_de")];

    /// <summary>Umlauf eines Profils und je Straße (wichtigere, querende) der Beginn der Grünphase geradeaus und für Linksabbieger (s). Die Takte sind die der Profile
    /// cr_t1x1 und cr_t1xt1 des Spiels. Ohne eigene Phase haben Linksabbieger mit den übrigen Grün; solche Ampeln kommen dann nicht vor.</summary>
    internal static (int Cycle, int[] Ahead, int[] Left) Plan(int profile) => profile switch
    {
        0 => (42, [0, 21], [0, 21]),
        1 => (60, [39, 0], [21, 0]),
        2 => (60, [0, 39], [0, 21]),
        _ => (78, [0, 39], [60, 21]),
    };
    const int Green = 15, GreenLeft = 10, Yellow = 2;

    /// <summary>Flag „Ampeln“ eines Prefabs in der Karte: Ohne es stellt das Spiel trotz Profil keine auf; der Editor setzt es, sobald man eins wählt. TruckLib 0.5.1 hat
    /// dafür keine Eigenschaft, darum über das interne Feld.</summary>
    const int Flag = 19;
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly PropertyInfo Box = typeof(MapItem).GetProperty("Kdop", Any) ?? throw new InvalidOperationException("TruckLib: MapItem.Kdop nicht gefunden");
    static readonly FieldInfo Flags = Box.PropertyType.GetField("Flags", Any) ?? throw new InvalidOperationException("TruckLib: KdopItem.Flags nicht gefunden");

    /// <summary>Schaltet die Ampeln eines Prefabs ein.</summary>
    public static void SwitchOn(Prefab pf, Token profile)
    {
        pf.SemaphoreProfile = profile;
        var box = Box.GetValue(pf)!; var flags = (FlagField)Flags.GetValue(box)!;
        flags[Flag] = true;
        Flags.SetValue(box, flags);
    }

    internal static bool On(Prefab pf) => ((FlagField)Flags.GetValue(Box.GetValue(pf))!)[Flag] && Profiles.Contains(pf.SemaphoreProfile.ToString());

    public static void Write(string modRoot, bool any)
    {
        foreach (var (file, text) in new[] { (ProfileFile, ProfileText()), (ModelFile, Models()) })
        {
            var path = Path.Combine(modRoot, Path.Combine(file.Split('/')));
            if (File.Exists(path)) File.Delete(path);
            if (!any) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }

    /// <summary>Zeiten wie an den Kreuzungen des Spiels: grün, gelb, rot, gelb; nachts aus. <c>cycle</c> läuft vor: Grün beginnt so viel vor dem Ende des Umlaufs.</summary>
    internal static string ProfileText()
    {
        var s = new StringBuilder("SiiNunit\n{\n# Ampeln, erzeugt von osm2ets\n");
        for (int p = 0; p < Profiles.Length; p++)
        {
            var (cycle, ahead, left) = Plan(p);
            s.Append($"tr_semaphore_profile : tr_sem_prof.{Profiles[p]}\n{{\n\tname: \"osm2ets {new[] { "two phases", "left main", "left cross", "left both" }[p]}\"\n\n");
            for (int i = 0; i < Lights.Length; i++) s.Append($"\tmodel[{i}]: \"{Lights[i].Model}\"\n");
            for (int i = 0; i < Lights.Length; i++) s.Append($"\ttype[{i}]: {Lights[i].Type}\n");
            foreach (bool times in new[] { true, false })
                for (int i = 0; i < Lights.Length; i++)
                {
                    bool turn = i is 4 or 5; int green = turn ? GreenLeft : Green;
                    if (times) s.Append($"\tinterval[{i}]: ({green}.0, {Yellow}.0, {cycle - green - 2 * Yellow}.0, {Yellow}.0)\n");
                    else s.Append($"\tcycle[{i}]: {(cycle - (turn ? left : ahead)[i % 2]) % cycle}.0\n");
                }
            s.Append("\n\tsleep_time_start: 1410\n\tsleep_time_end: 180\n}\n\n");
        }
        return s.Append("}\n").ToString();
    }

    internal static string Models()
    {
        var s = new StringBuilder("SiiNunit\n{\n# Ampeln, erzeugt von osm2ets\n");
        foreach (var (name, model) in Masts)
            s.Append($"tr_semaphore_model : tr_sem_mdl.{name}\n{{\n\tname: \"osm2ets {model}\"\n\tmodel_desc: \"/model/traffic_light/{model}.pmd\"\n\tmodel_coll: \"/model/traffic_light/{model}.pmc\"\n}}\n\n");
        return s.Append("}\n").ToString();
    }
}
