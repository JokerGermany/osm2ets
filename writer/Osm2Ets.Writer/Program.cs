// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

public static class Program
{
    private const string Usage = """
        osm2ets-writer – schreibt das osm2ets-Zwischenformat als ETS2-Karte (TruckLib, Kartenformat 907 = ETS2 1.59–1.61)

          write  --input <map.ets.json> --out <ordner> [--name <kartenname>] [--force] [--verify] [--no-layer-files]
                 [--mod-version <text>] [--game <ETS2-Spielordner>]
                 Schreibt <ordner>/<kartenname>.mbd und den Sektorordner <ordner>/<kartenname>/.
                 Achtung: Mit --force werden vorhandene Sektordateien (.base, .aux, .data, .desc, .snd, .layer)
                 in diesem Sektorordner gelöscht.
                 Standardmäßig wird je Sektor eine leere .layer-Datei angelegt (--no-layer-files: nicht).
                 Heißt <ordner> „map", legt der Writer daneben manifest.sii, mod_description.txt und LIESMICH.txt an,
                 falls sie fehlen (--mod-version <text>: Version im Mod-Manager, Vorgabe 1.0).
                 Die Kreuzungen kommen als eigene Prefabs nach prefab2/osm2ets und def/world neben „map“, die Tunnel als Modelle
                 nach model/osm2ets; die eines früheren Laufs verschwinden. Die Materialien der Kreuzungen sind die des
                 Grundspiels 1.61; --game liest sie aus dem installierten Spiel.
          looks  --game <ETS2-Spielordner> [--filter <text>] [--all]
                 Listet die Straßentypen (road_look) aus den .scs-Archiven.
          prefabs --game <ETS2-Spielordner> [--filter <text>] [--all]
                 Listet Prefabs (/def/world/prefab*.sii) – z. B. Spurübergänge und Anschlussstellen.
          railings --game <ETS2-Spielordner> [--filter <text>] [--all]
                 Listet Railings (/def/world/railing*.sii) – z. B. Brückenkörper (--filter bridge).
          models --game <ETS2-Spielordner> [--filter <text>] [--all]
                 Listet Modelle (/def/world/model*.sii) – z. B. Brückenteile.
          extract --game <ETS2-Spielordner> --paths <datei mit Pfaden, Ordner mit / am Ende> --out <ordner>
                 Kopiert einzelne Dateien (z. B. /prefab2/…/x.ppd) aus den .scs-Archiven.
          info   --map <karte.mbd>
                 Öffnet eine Karte und zeigt Kennzahlen.
          kdopcheck --map <karte.mbd>
                 Vergleicht die selbst berechneten Begrenzungskörper mit denen einer im Editor
                 nachgerechneten Karte (Map > Recompute map): die Editor-Box muss in unserer liegen.

        Rückgabewerte von write: 0 = geschrieben, 2 = Aufruf-/Eingabefehler, 3 = Prüfung (--verify) fehlgeschlagen.
        """;

    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }
        try
        {
            var opts = ParseOptions(args.Skip(1).ToArray());
            return args[0] switch
            {
                "write" => Write(opts),
                "looks" => Looks(opts, "road_look"),
                "prefabs" => Looks(opts, "prefab"),
                "railings" => Looks(opts, "railing"),
                "models" => Looks(opts, "model"),
                "extract" => Extract(opts),
                "info" => Info(opts),
                "kdopcheck" => KdopCheck(opts),
                _ => throw new UsageException($"Unbekannter Befehl '{args[0]}'"),
            };
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine($"Fehler: {ex.Message}\n");
            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException
                                       or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Fehler: {ex.Message}");
            return 2;
        }
    }

    private sealed class UsageException(string message) : Exception(message);

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var flags = new HashSet<string> { "--force", "--verify", "--all", "--no-layer-files" };
        var result = new Dictionary<string, string?>();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--"))
                throw new UsageException($"Unerwartetes Argument '{a}'");
            if (flags.Contains(a))
            {
                result[a] = null;
                continue;
            }
            if (i + 1 >= args.Length)
                throw new UsageException($"{a} braucht einen Wert");
            result[a] = args[++i];
        }
        return result;
    }

    private static string Required(Dictionary<string, string?> o, string key) =>
        o.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : throw new UsageException($"{key} fehlt");

    static readonly string[] WriteOptions = ["--input", "--out", "--name", "--force", "--verify", "--no-layer-files", "--mod-version", "--game"];

    private static int Write(Dictionary<string, string?> o)
    {
        var inputPath = Required(o, "--input");
        var outDir = Required(o, "--out");
        var name = o.GetValueOrDefault("--name") ?? "osm2ets";
        if (!TruckLib.Token.IsValidToken(name))
            throw new UsageException($"--name '{name}': nur a–z, 0–9 und _ (höchstens 12 Zeichen)");
        foreach (var k in o.Keys.Except(WriteOptions))
            Console.WriteLine($"Hinweis: {k} hat keine Wirkung (gibt es nicht oder gehört zu Straßen, Depots oder Gebäuden)");
        var mbd = Path.Combine(outDir, name + ".mbd");
        var sectorDir = Path.Combine(outDir, name);
        if (!o.ContainsKey("--force") && (File.Exists(mbd) || Directory.Exists(sectorDir)))
            throw new UsageException($"{mbd} bzw. {sectorDir} existiert schon. Mit --force überschreiben " +
                                     "(vorhandene Sektordateien darin werden dabei gelöscht).");

        var input = IntermediateFile.Load(inputPath);
        var materials = o.GetValueOrDefault("--game") is { } game ? GameMaterials(game) : Materials.BuiltIn;
        Console.WriteLine($"Eingabe:  {inputPath} (Maßstab 1:{input.Projection.Scale:0.###})");
        var (map, result) = MapWriter.Build(input);
        int kdop = Kdop.Apply(map);
        Console.WriteLine(kdop >= 0
            ? $"Begrenzungskörper: {kdop} Items selbst berechnet"
            : "Warnung: Begrenzungskörper nicht berechnet (kein Zugriff in dieser TruckLib-Version) – Karte im Editor nachrechnen");
        Directory.CreateDirectory(outDir);
        map.Save(outDir, name, true);
        int layerFiles = o.ContainsKey("--no-layer-files") ? 0 : MapWriter.EnsureLayerFiles(sectorDir);

        // im Aufbau eines Mods (…/map/<karte>.mbd) liegen die übrigen Dateien daneben, sonst bei der Karte
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outDir)); bool isMod = Path.GetFileName(full) == "map";
        var modRoot = isMod ? Path.GetDirectoryName(full)! : full;
        if (isMod)
        {
            var made = ModFiles.Write(modRoot, name, o.GetValueOrDefault("--mod-version") ?? "1.0");
            if (made.Count > 0) Console.WriteLine($"Mod:       {string.Join(", ", made)} in {modRoot}");
        }
        Junctions.Write(modRoot, result.Junctions, materials);
        if (result.Junctions.Count > 0)
            Console.WriteLine($"Prefabs:   {result.Junctions.Count} Kreuzungen in {Path.Combine(modRoot, Junctions.Folder)}" + (isMod ? "" : " – im Mod gehören prefab2 und def neben den Ordner map"));
        Tunnels.Write(modRoot, [.. result.Tunnels, .. result.Decks]);
        if (result.Tunnels.Count + result.Decks.Count > 0)
            Console.WriteLine($"Modelle:   {result.Tunnels.Count} Tunnel, {result.Decks.Count} Teile eigener Brücken in {Path.Combine(modRoot, Tunnels.Folder)}" + (isMod ? "" : " – im Mod gehören model und def neben den Ordner map"));
        Console.WriteLine($"Geschrieben: {mbd}");
        Console.WriteLine($"  Sektoren {Directory.EnumerateFiles(sectorDir, "*.base").Count()}, " +
                          $"leere .layer-Dateien angelegt: {layerFiles}");
        Console.WriteLine($"  Maßstab NormalScale={map.NormalScale:0.###} CityScale={map.CityScale:0.###}");
        Console.WriteLine($"  Startpunkt (Run Map): {result.StartPosition}");
        foreach (var i in result.Infos) Console.WriteLine($"  {i}");

        if (o.ContainsKey("--verify"))
        {
            var reopened = Map.Open(mbd);
            bool ok = reopened.MapItems.Count == map.MapItems.Count && reopened.Nodes.Count == map.Nodes.Count;
            Console.WriteLine($"Prüfung: erneut geladen – {reopened.MapItems.Count} Items, {reopened.Nodes.Count} Knoten " +
                              (ok ? "(stimmt überein)" : $"(ABWEICHUNG: erwartet {map.MapItems.Count}/{map.Nodes.Count})"));
            if (!ok) return 3;
        }
        if (kdop < 0)
            Console.WriteLine("Nächster Schritt: Karte im ETS2-Editor öffnen und 'Map > Recompute map' ausführen " +
                              "(TruckLib berechnet keine Bounding-Boxes).");
        return 0;
    }

    private static int Looks(Dictionary<string, string?> o, string prefix)
    {
        var gameDir = Required(o, "--game");
        if (!Directory.Exists(gameDir))
            throw new UsageException($"Ordner nicht gefunden: {gameDir}");
        var warnings = new List<string>();
        var looks = LookLister.List(gameDir, o.GetValueOrDefault("--filter"), o.ContainsKey("--all"), warnings, prefix);
        Console.WriteLine("Archiv\tDatei\tKlasse\tUnit\tToken\tAttribute");
        foreach (var l in looks)
            Console.WriteLine($"{l.Archive}\t{l.File}\t{l.UnitClass}\t{l.UnitName}\t" +
                              $"{(l.ValidToken ? l.TokenCandidate : "(" + l.TokenCandidate + "?)")}\t{l.Summary}");
        foreach (var w in warnings)
            Console.Error.WriteLine($"Warnung: {w}");
        Console.Error.WriteLine($"{looks.Count} Einträge.");
        return 0;
    }

    /// <summary>Materialien der Kreuzungen aus dem installierten Spiel.</summary>
    private static Materials GameMaterials(string gameDir)
    {
        if (!Directory.Exists(gameDir)) throw new UsageException($"Ordner nicht gefunden: {gameDir}");
        byte[]? Read(string path)
        {
            foreach (var archive in Directory.EnumerateFiles(gameDir, "*.scs").OrderBy(p => p, StringComparer.Ordinal))
            {
                TruckLib.HashFs.IHashFsReader reader;
                try { reader = TruckLib.HashFs.HashFsReader.Open(archive); } catch { continue; }
                using (reader)
                    if (reader.TryGetEntry(path, out var entry) == TruckLib.HashFs.EntryType.File) return reader.Extract(entry, path)[0];
            }
            return null;
        }
        if (Materials.Find(Read) is { } found) return found;
        Console.WriteLine($"Warnung: Straßenvorlagen in {gameDir} nicht gefunden oder anders aufgebaut – Materialien der Fassung 1.61");
        return Materials.BuiltIn;
    }

    private static int Extract(Dictionary<string, string?> o)
    {
        var gameDir = Required(o, "--game");
        var listFile = Required(o, "--paths");
        var outDir = Required(o, "--out");
        if (!File.Exists(listFile))
            throw new UsageException($"--paths erwartet eine Textdatei mit einem Pfad je Zeile (z. B. /model2/props/road/at_parking_lines.pmd, Ordner mit / am Ende): {listFile}");
        if (File.Exists(outDir))
            throw new UsageException($"--out ist eine Datei, kein Ordner (andere Datei als --paths angeben): {outDir}");
        var wanted = File.ReadAllLines(listFile).Select(l => l.Trim()).Where(l => l.StartsWith('/')).Distinct().ToList();
        var archives = Directory.EnumerateFiles(gameDir, "*.scs").OrderBy(p => p, StringComparer.Ordinal).ToList();
        var found = new HashSet<string>();
        foreach (var archive in archives)
        {
            TruckLib.HashFs.IHashFsReader reader;
            try { reader = TruckLib.HashFs.HashFsReader.Open(archive); } catch { continue; }
            using (reader)
            {
                // Zeilen mit "/" am Ende: ganzen Ordner (rekursiv) aus diesem Archiv
                var expanded = new List<string>();
                foreach (var w in wanted)
                {
                    if (!w.EndsWith('/')) { expanded.Add(w); continue; }
                    int before = expanded.Count;
                    var stack = new Stack<string>(); stack.Push(w.TrimEnd('/'));
                    while (stack.Count > 0)
                    {
                        var dir = stack.Pop();
                        if (reader.TryGetEntry(dir, out _) != TruckLib.HashFs.EntryType.Directory) continue;
                        var listing = reader.GetDirectoryListing(dir);
                        foreach (var f in listing.Files) expanded.Add(f);
                        foreach (var d in listing.Subdirectories) stack.Push(d);
                    }
                    if (expanded.Count > before) found.Add(w);
                }
                foreach (var path in expanded)
                {
                    if (found.Contains(path)) continue;
                    if (reader.TryGetEntry(path, out var entry) != TruckLib.HashFs.EntryType.File) continue;
                    var data = reader.Extract(entry, path);
                    var target = Path.Combine(outDir, path.TrimStart('/'));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, data[0]);
                    found.Add(path);
                    Console.WriteLine($"{Path.GetFileName(archive)}\t{path}\t{data[0].Length} Bytes");
                }
            }
        }
        var missing = wanted.Where(p => !found.Contains(p)).ToList();
        foreach (var p in missing) Console.Error.WriteLine($"nicht gefunden: {p}");
        return missing.Count == 0 ? 0 : 1;
    }

    /// <summary>Vergleicht die selbst berechneten Begrenzungskörper mit denen einer im Editor nachgerechneten Karte (--map).</summary>
    private static int KdopCheck(Dictionary<string, string?> o)
    {
        var path = Required(o, "--map");
        if (!File.Exists(path))
            throw new UsageException($"Datei nicht gefunden: {path}");
        var map = Map.Open(path);
        Console.WriteLine($"Karte: {path} ({map.MapItems.Count} Items)");
        foreach (var l in Kdop.Check(map)) Console.WriteLine($"  {l}");
        return 0;
    }

    private static int Info(Dictionary<string, string?> o)
    {
        var path = Required(o, "--map");
        if (!File.Exists(path))
            throw new UsageException($"Datei nicht gefunden: {path}");
        var map = Map.Open(path);
        Console.WriteLine($"Karte: {path}");
        Console.WriteLine($"  Items {map.MapItems.Count}, Knoten {map.Nodes.Count}, Sektoren {map.Sectors.Count}");
        foreach (var g in map.MapItems.Values.GroupBy(i => i.ItemType).OrderBy(g => g.Key))
            Console.WriteLine($"  {g.Key}: {g.Count()}");
        return 0;
    }
}
