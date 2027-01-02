// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Baustellen (osm2ets/works.py): Absperrungen aus rot-weißen Betonwänden quer über die Straße, in derselben Linie die unsichtbare Wand, mit der auch das Spiel
/// den Spieler aufhält, dahinter Maschinen und Material. Alles sind Modelle des Grundspiels, der Mod nennt nur deren Kürzel.
/// </summary>
public static class Works
{
    public static readonly string[] Barrier = ["scheme133", "scheme29"];        // „red_white barrier“, „invisible wall“

    /// <summary>Kürzel, Variante und Aussehen (def/world/model*.sii).</summary>
    public static readonly Dictionary<string, (string Unit, string Variant, string Look)> Models = new()
    {
        ["digger"] = ("scene_49", "default", "default"), ["roller"] = ("576", "default", "default"), ["dumper"] = ("1159", "default", "default"),
        ["loader"] = ("1214", "default", "default"), ["cabin"] = ("shr_29003", "cont_20", "white"), ["pipes"] = ("de_1a005", "var1", "default"),
        ["steel"] = ("2t00w", "kari_2", "default"), ["planks"] = ("ar_41000", "var2", "clean"),
    };

    public static (int Barriers, int Objects) Emit(Map map, List<WorksEntry> works)
    {
        int barriers = 0, objects = 0;
        foreach (var w in works)
        {
            if (w.Kind == "barrier")
            {
                foreach (var scheme in Barrier) Buildings.Add(map, Vec(w.Line[0]), Vec(w.Line[1]), scheme);
                barriers++;
                continue;
            }
            if (!Models.TryGetValue(w.Kind, out var m)) throw new InvalidDataException($"Baustelle w{w.Osm}: unbekannte Ausstattung '{w.Kind}'");
            var d = Vec(w.Direction);
            var item = Model.Add(map, Vec(w.Position), m.Unit, m.Variant, m.Look);
            item.Node.Rotation = Quaternion.CreateFromYawPitchRoll(MathF.Atan2(-d.X, -d.Z), MathF.Asin(Math.Clamp(d.Y, -1, 1)), 0);
            objects++;
        }
        return (barriers, objects);
    }

    static Vector3 Vec(double[] p) => new((float)p[0], (float)p[1], (float)p[2]);
}
