// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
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
    public static readonly Token Profile = "o2_2ph";

    /// <summary>Je Nummer der Ampel: Modell, Art und Beginn ihrer Grünphase. Gerade: die wichtigere Straße, ungerade: die querende; ab 2 mit Ausleger.</summary>
    static readonly (string Model, string Type, double Start)[] Lights =
        [("o2_single", "traffic_light_major", 0), ("o2_single", "traffic_light_minor", 21), ("o2_city", "traffic_light_major", 0), ("o2_city", "traffic_light_minor", 21)];

    /// <summary>Flag „Ampeln“ eines Prefabs in der Karte: Ohne es stellt das Spiel trotz Profil keine auf; der Editor setzt es, sobald man eins wählt. TruckLib 0.5.1 hat
    /// dafür keine Eigenschaft, darum über das interne Feld.</summary>
    const int Flag = 19;
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly PropertyInfo Box = typeof(MapItem).GetProperty("Kdop", Any) ?? throw new InvalidOperationException("TruckLib: MapItem.Kdop nicht gefunden");
    static readonly FieldInfo Flags = Box.PropertyType.GetField("Flags", Any) ?? throw new InvalidOperationException("TruckLib: KdopItem.Flags nicht gefunden");

    /// <summary>Schaltet die Ampeln eines Prefabs ein.</summary>
    public static void SwitchOn(Prefab pf)
    {
        pf.SemaphoreProfile = Profile;
        var box = Box.GetValue(pf)!; var flags = (FlagField)Flags.GetValue(box)!;
        flags[Flag] = true;
        Flags.SetValue(box, flags);
    }

    internal static bool On(Prefab pf) => ((FlagField)Flags.GetValue(Box.GetValue(pf))!)[Flag] && pf.SemaphoreProfile == Profile;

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

    /// <summary>Zeiten wie an den Kreuzungen des Spiels: 15 s grün, 2 s gelb, 23 s rot, 2 s gelb; nachts aus.</summary>
    internal static string ProfileText()
    {
        var s = new StringBuilder($"SiiNunit\n{{\n# Ampeln, erzeugt von osm2ets\ntr_semaphore_profile : tr_sem_prof.{Profile}\n{{\n\tname: \"osm2ets two phases\"\n\n");
        for (int i = 0; i < Lights.Length; i++) s.Append($"\tmodel[{i}]: \"{Lights[i].Model}\"\n");
        for (int i = 0; i < Lights.Length; i++) s.Append($"\ttype[{i}]: {Lights[i].Type}\n");
        s.Append("\n\tinterval[]: (15.0, 2.0, 23.0, 2.0)\n\n");
        for (int i = 0; i < Lights.Length; i++) s.Append(CultureInfo.InvariantCulture, $"\tcycle[{i}]: {Lights[i].Start:0.0}\n");
        return s.Append("\n\tsleep_time_start: 1410\n\tsleep_time_end: 180\n}\n}\n").ToString();
    }

    internal static string Models()
    {
        var s = new StringBuilder("SiiNunit\n{\n# Ampeln, erzeugt von osm2ets\n");
        foreach (var (name, model) in new[] { ("o2_single", "single_de"), ("o2_city", "city_de") })
            s.Append($"tr_semaphore_model : tr_sem_mdl.{name}\n{{\n\tname: \"osm2ets {model}\"\n\tmodel_desc: \"/model/traffic_light/{model}.pmd\"\n\tmodel_coll: \"/model/traffic_light/{model}.pmc\"\n}}\n\n");
        return s.Append("}\n").ToString();
    }
}
