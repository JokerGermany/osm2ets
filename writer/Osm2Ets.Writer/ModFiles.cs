// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text;

namespace Osm2Ets.Writer;

/// <summary>Dateien, mit denen das Spiel den Ordner neben der Karte als Mod erkennt (Mod-Manager).</summary>
public static class ModFiles
{
    /// <summary>
    /// Legt manifest.sii, mod_description.txt und LIESMICH.txt in den Mod-Ordner. Vorhandene Dateien bleiben, wie sie sind
    /// (dort kann ein eigener Titel stehen). Rückgabe: die neu angelegten Dateinamen.
    /// </summary>
    public static List<string> Write(string modRoot, string mapName, string version)
    {
        const string osm = "© OpenStreetMap contributors, ODbL 1.0 (https://www.openstreetmap.org/copyright)";
        var files = new (string Name, string Text)[]
        {
            ("manifest.sii", $$"""
                SiiNunit
                {
                mod_package : .package_name
                {
                    package_version: "{{Clean(version)}}"
                    display_name: "osm2ets {{mapName}} {{Clean(version)}}"
                    author: "osm2ets"
                    category[]: "map"
                    description_file: "mod_description.txt"
                }
                }
                """),
            ("mod_description.txt", $"""
                Karte {mapName} aus OpenStreetMap, erzeugt mit osm2ets.
                Eigenständige Karte: ersetzt die Europakarte nicht.

                Kartendaten: {osm}
                """),
            ("LIESMICH.txt", $"""
                Karte {mapName} für Euro Truck Simulator 2, erzeugt mit osm2ets

                Als Mod: das ganze Paket in den Ordner "mod" legen (im Ordner "Euro Truck Simulator 2" mit den eigenen
                Spieldaten, dort wo auch "profiles" liegt) und im Mod-Manager aktivieren. manifest.sii muss im Paket ganz
                oben liegen, neben def, map, model und prefab2. Ältere Fassungen vorher entfernen.

                Karteneditor: in der Konsole
                    edit {mapName}

                Kartendaten: {osm}
                """),
        };
        var written = new List<string>();
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(modRoot, name);
            if (File.Exists(path)) continue;
            File.WriteAllText(path, text.ReplaceLineEndings("\n") + "\n", new UTF8Encoding(false)); written.Add(name);
        }
        return written;
    }

    // Anführungszeichen, Rückstriche und Zeilenumbrüche würden die SII-Datei zerstören
    private static string Clean(string s) => new(s.Where(c => c is not ('"' or '\\') && !char.IsControl(c)).ToArray());
}
