// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

public static class Program
{
    private const string Usage = """
        osm2ets-writer – schreibt das osm2ets-Zwischenformat als ETS2-Karte (TruckLib, Kartenformat 907 = ETS2 1.59–1.61)

          write  --input <roads.ets.json> --out <ordner> [--name <kartenname>] [--mapping <mapping.jsonc>]
                 [--def-out <ordner>]  (Stadt-Definitionen def/city.<kartenname>.sii; Standard: ../def von --out)
                 [--buildings <buildings.jsonc>] [--props <props.jsonc>]
                 [--company-defs <ordner>]  (entpackter Ordner def/company des Spiels; Vorgabe: def/company im
                 --prefab-dir, sonst aus den Archiven von --game)
                 Firmen mit echtem Namen aus OSM (statt Stokes, EuroGoodies …) übernehmen Fracht und
                 Anhänger-Look der SCS-Firma aus den Firmen-Definitionen des Spiels; ohne sie bleiben
                 die SCS-Namen (aus: OSM2ETS_NO_REAL_NAMES=1).
                 [--logos <logos.jsonc>]  (Firmenlogos dieser Firmen: lädt die dort genannten PNG-Bilder und
                 legt sie als material/ui/company/small/<firma>.mat/.tobj/.dds neben map/ und def/)
                 [--force] [--verify] [--no-layer-files] [--game <ETS2-Spielordner> | --prefab-dir <ordner>]
                 Mit --game (oder entpackten .ppd-Dateien in --prefab-dir) werden an Autobahn-
                 Anschlussstellen SCS-Prefabs eingesetzt.
                 Schreibt <ordner>/<kartenname>.mbd und den Sektorordner <ordner>/<kartenname>/.
                 Achtung: Mit --force werden vorhandene Sektordateien (.base, .aux, .data, .desc, .snd, .layer)
                 in diesem Sektorordner gelöscht.
                 Standardmäßig wird je Sektor eine leere .layer-Datei angelegt (--no-layer-files: nicht).
                 Gebäude aus dem Zwischenformat bekommen SCS-Modelle aus dem Katalog (Vorgabe: buildings.jsonc
                 neben dem Programm; erzeugt mit scripts/building_catalog.py).
                 Firmenhöfe bekommen hinten einen Lagerstreifen mit Containern, Paletten usw. aus dem Objekt-
                 Katalog (Vorgabe: props.jsonc neben dem Programm; erzeugt mit scripts/props_catalog.py).
                 Heißt <ordner> „map", legt der Writer daneben manifest.sii, mod_description.txt und LIESMICH.txt an,
                 falls sie fehlen (--mod-version <text>: Version im Mod-Manager, Vorgabe 1.0).
          looks  --game <ETS2-Spielordner> [--filter <text>] [--all]
                 Listet die Straßentypen (road_look) aus den .scs-Archiven, um mapping.jsonc zu füllen.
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
          kdopcheck --map <karte.mbd> [--prefab-dir <ordner> | --game <ETS2-Spielordner>]
                 Vergleicht die selbst berechneten Begrenzungskörper mit denen einer im Editor
                 nachgerechneten Karte (Map > Recompute map): die Editor-Box muss in unserer liegen.

        Rückgabewerte von write: 0 = alles geschrieben, 1 = geschrieben, aber Straßen übersprungen,
        2 = Aufruf-/Eingabefehler, 3 = Prüfung (--verify) fehlgeschlagen, 4 = nichts geschrieben.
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

    private static int Write(Dictionary<string, string?> o)
    {
        var inputPath = Required(o, "--input");
        var outDir = Required(o, "--out");
        var name = o.GetValueOrDefault("--name") ?? "osm2ets";
        if (!TruckLib.Token.IsValidToken(name))
            throw new UsageException($"--name '{name}': nur a–z, 0–9 und _ (höchstens 12 Zeichen)");
        var mappingPath = o.GetValueOrDefault("--mapping") ?? Path.Combine(AppContext.BaseDirectory, "mapping.jsonc");
        if (!File.Exists(mappingPath))
            throw new UsageException($"Zuordnungsdatei nicht gefunden: {mappingPath}");

        var mbd = Path.Combine(outDir, name + ".mbd");
        var sectorDir = Path.Combine(outDir, name);
        if (!o.ContainsKey("--force") && (File.Exists(mbd) || Directory.Exists(sectorDir)))
            throw new UsageException($"{mbd} bzw. {sectorDir} existiert schon. Mit --force überschreiben " +
                                     "(vorhandene Sektordateien darin werden dabei gelöscht).");

        var input = IntermediateFile.Load(inputPath);
        var mapping = MappingConfig.Load(mappingPath);
        Console.WriteLine($"Eingabe:  {inputPath} ({input.Roads.Count} Straßen, Stufe {input.Lod?.Name}, " +
                          $"Maßstab 1:{input.Projection.Scale:0.###})");
        Console.WriteLine($"Zuordnung: {mappingPath}");

        using var prefabs = (o.ContainsKey("--prefab-dir") || o.ContainsKey("--game"))
            ? new Interchanges.PpdSource(o.GetValueOrDefault("--prefab-dir"), o.GetValueOrDefault("--game"))
            : null;
        var buildingsPath = o.GetValueOrDefault("--buildings") ?? Path.Combine(AppContext.BaseDirectory, "buildings.jsonc");
        if (o.ContainsKey("--buildings") && !File.Exists(buildingsPath))
            throw new UsageException($"Gebäudekatalog nicht gefunden: {buildingsPath}");
        var buildings = File.Exists(buildingsPath) ? BuildingCatalog.Load(buildingsPath) : null;
        if (buildings is not null) Console.WriteLine($"Gebäude:  {buildingsPath} ({buildings.Models.Count} Modelle)");
        var propsPath = o.GetValueOrDefault("--props") ?? Path.Combine(AppContext.BaseDirectory, "props.jsonc");
        if (o.ContainsKey("--props") && !File.Exists(propsPath))
            throw new UsageException($"Objekt-Katalog nicht gefunden: {propsPath}");
        Yards.Props = File.Exists(propsPath) ? PropCatalog.Load(propsPath) : null;
        if (Yards.Props is not null) Console.WriteLine($"Objekte:  {propsPath} ({Yards.Props.Models.Count} für Firmenhöfe)");
        // Firmen-Definitionen des Spiels (Fracht, Anhänger-Look) für Firmen mit echtem Namen
        if (o.GetValueOrDefault("--company-defs") is { } cdir && !Directory.Exists(cdir))
            throw new UsageException($"Firmen-Definitionen nicht gefunden: {cdir}");
        // ohne Angabe: def/company im Prefab-Ordner, sonst die Archive des Spielordners
        var companyDir = o.GetValueOrDefault("--company-defs")
                         ?? (o.GetValueOrDefault("--prefab-dir") is { } pdir && Directory.Exists(Path.Combine(pdir, "def", "company")) ? Path.Combine(pdir, "def", "company") : null);
        using var companySource = companyDir is not null || o.ContainsKey("--game")
            ? new CompanyDefSource(companyDir, companyDir is not null ? null : o.GetValueOrDefault("--game"))
            : null;
        Junctions.CompanySource = companySource;
        var (map, result) = MapWriter.Build(input, mapping, prefabs, buildings);
        if (result.RoadsWritten == 0)
        {
            Console.Error.WriteLine("Fehler: keine einzige Straße schreibbar – Karte nicht gespeichert.");
            foreach (var w in result.Warnings.Take(20))
                Console.Error.WriteLine($"  {w}");
            return 4;
        }
        if (prefabs is not null && PrefabTerrainPoints.Enabled)
        {
            var (tpc, tpn) = PrefabTerrainPoints.Apply(map, prefabs);
            Console.WriteLine(tpc >= 0
                ? $"Prefab-Knoten: Geländepunkte bei {tpc} Prefabs wie in der .ppd gesetzt" + (tpn > 0 ? $", {tpn} ohne passende .pmd-Variante unverändert" : "")
                : "Warnung: Geländepunkte der Prefab-Knoten nicht gesetzt (kein Zugriff in dieser TruckLib-Version) – der Editor meldet „Terrain point count doesn't match the saved value!“");
        }
        if (prefabs is not null)
            foreach (var w in map.MapItems.Values.OfType<TruckLib.ScsMap.Prefab>().Select(p => PrefabFootprint.Descriptor(p) is { } d ? prefabs.WrongLook(p, d) : null).OfType<string>().Distinct())
                Console.WriteLine($"Warnung: Prefab {w}");
        int kdop = Kdop.Apply(map);
        Console.WriteLine(kdop >= 0
            ? $"Begrenzungskörper: {kdop} Items selbst berechnet (bisher erst im Editor per 'Map > Recompute map')"
            : "Warnung: Begrenzungskörper nicht berechnet (kein Zugriff in dieser TruckLib-Version) – Karte im Editor nachrechnen");
        Directory.CreateDirectory(outDir);
        map.Save(outDir, name, true);
        DeadEnds.WriteSidecar(Path.Combine(outDir, name + ".osm2ets.json"), MapWriter.DeadEndsPlaced);
        if (MapWriter.CitiesPlaced is { Placed.Count: > 0 } cities && mapping.Cities is { } citySpec)
        {
            // Stadt-Definitionen: def/ im Mod-Ordner neben map/ (Standard: ../def von --out aus)
            var defDir = o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def");
            Directory.CreateDirectory(defDir);
            var defPath = Path.Combine(defDir, $"city.{name}.sii");
            File.WriteAllText(defPath, Cities.DefFile(cities, citySpec, name), new System.Text.UTF8Encoding(false));
            Console.WriteLine($"Städte:    {defPath} ({cities.Placed.Count} Stadt-Definitionen)");
        }
        if (MapWriter.HeightsPlaced.Count > 0 && mapping.Signs?.MaxHeight is { } heightPrefix)
        {
            var defDir = Path.GetFullPath(o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def"));
            var modRoot = Path.GetDirectoryName(defDir)!;
            HeightSignModel.Write(modRoot, defDir, heightPrefix, MapWriter.HeightsPlaced);
            Console.WriteLine($"Schilder:  {Path.Combine(modRoot, HeightSignModel.Folder)} (Zeichen 265: {string.Join(", ", MapWriter.HeightsPlaced.Select(HeightSignModel.Text))})");
        }
        {
            var defDir = Path.GetFullPath(o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def"));
            if (CrossingGuards.Write(defDir, mapping.LevelCrossings)) Console.WriteLine($"Schranken: {Path.Combine(defDir, "world", CrossingGuards.DefFile)}");
        }
        {
            var defDir = Path.GetFullPath(o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def"));
            var modRoot = Path.GetDirectoryName(defDir)!;
            if (OwnTees.Write(modRoot, defDir) is > 0 and var tees) Console.WriteLine($"Prefabs:   {Path.Combine(modRoot, OwnTees.Folder)} ({tees} eigene Kreuzungen und Einmündungen)");
        }
        if (FuelRoofs.Shapes.Count > 0)
        {
            var defDir = Path.GetFullPath(o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def"));
            var modRoot = Path.GetDirectoryName(defDir)!; List<Logos.Entry> logos = [];
            if (o.GetValueOrDefault("--logos") is { } list)
            {
                var path = File.Exists(list) ? list : Path.Combine(AppContext.BaseDirectory, list);
                if (!File.Exists(path)) throw new UsageException($"Logo-Liste nicht gefunden: {list}");
                logos = Logos.Load(path);
            }
            foreach (var note in FuelBrand.Write(modRoot, defDir, FuelRoofs.Shapes, logos, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "osm2ets", "logos")))
                Console.WriteLine($"Marke:    {note}");
        }
        {
            // Firmen je Stadt: def/company/<firma>/editor/<stadt>.sii (Fracht und Firmen selbst kommen aus dem Spiel).
            // Vorher die Dateien eines früheren Laufs für diese Karte entfernen (nur unsere, an der Kopfzeile erkannt).
            var defDir = o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def");
            var coDir = Path.Combine(defDir, "company");
            if (Directory.Exists(coDir))
                foreach (var f in Directory.EnumerateFiles(coDir, "*.sii", SearchOption.AllDirectories).ToList())
                    if (File.ReadLines(f).Take(3).Any(l => l.Contains($"(Karte {name}, erzeugt von osm2ets)")))
                    {
                        File.Delete(f);
                        var dir = Path.GetDirectoryName(f)!;
                        while (dir.Length > coDir.Length && !Directory.EnumerateFileSystemEntries(dir).Any()) { Directory.Delete(dir); dir = Path.GetDirectoryName(dir)!; }
                    }
            if (Directory.Exists(coDir) && !Directory.EnumerateFileSystemEntries(coDir).Any()) Directory.Delete(coDir);
            var permPath = Path.Combine(defDir, $"company.{name}.sii");
            if (File.Exists(permPath) && File.ReadLines(permPath).Take(3).Any(l => l.Contains($"(Karte {name}, erzeugt von osm2ets)")))
                File.Delete(permPath);
        }
        if (Junctions.RealCompanies.Count > 0 && Junctions.CompanySource is { } src)
        {
            // Firmen mit echtem Namen: company_permanent in def/company.<karte>.sii, Fracht je Firma in
            // def/company/<firma>/in|out (wie die SCS-Firma des Depots; nur Ladungen des Grundspiels)
            var defDir = o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def");
            Directory.CreateDirectory(defDir);
            File.WriteAllText(Path.Combine(defDir, $"company.{name}.sii"), Junctions.CompanyPermanentFile(Junctions.RealCompanies, src, name),
                              new System.Text.UTF8Encoding(false));
            int files = 0;
            foreach (var rc in Junctions.RealCompanies)
            {
                var (cin, cout) = src.Cargo(rc.Source);
                foreach (var (sub, list) in new[] { ("in", cin), ("out", cout) })
                {
                    var dir = Path.Combine(defDir, "company", rc.Token, sub);
                    Directory.CreateDirectory(dir);
                    foreach (var (unit, cargo) in list)
                    {
                        File.WriteAllText(Path.Combine(dir, $"{cargo}.sii"), Junctions.CargoDefFile(unit, cargo, rc.Token, rc.Source, name),
                                          new System.Text.UTF8Encoding(false));
                        files++;
                    }
                }
                Console.WriteLine($"Firma:    {rc.Token} „{rc.Name}“ wie {rc.Source}: {cin.Count} Ladungen an, {cout.Count} ab");
            }
            Console.WriteLine($"Firmen:   {Path.Combine(defDir, $"company.{name}.sii")} ({Junctions.RealCompanies.Count} mit echtem Namen, {files} Frachtdateien)");
            if (o.GetValueOrDefault("--logos") is { } logosArg)
            {
                var logosPath = File.Exists(logosArg) ? logosArg : Path.Combine(AppContext.BaseDirectory, logosArg);
                if (!File.Exists(logosPath)) throw new UsageException($"Logo-Liste nicht gefunden: {logosArg}");
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "osm2ets", "logos");
                var modRoot = Path.GetDirectoryName(Path.GetFullPath(defDir))!;
                var (nl, notes) = Logos.Write(modRoot, Junctions.RealCompanies, Logos.Load(logosPath), cache);
                foreach (var note in notes) Console.WriteLine($"Logo:     {note}");
                Console.WriteLine($"Logos:    {nl} von {Junctions.RealCompanies.Count} in {Path.Combine(modRoot, "material", "ui", "company", "small")}");
            }
        }
        if (Junctions.CompanyDefs.Count > 0)
        {
            var defDir = o.GetValueOrDefault("--def-out") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir))!, "def");
            foreach (var (co, city, prefab) in Junctions.CompanyDefs)
            {
                var dir = Path.Combine(defDir, "company", co, "editor");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"{city}.sii"), Junctions.CompanyDefFile(co, city, prefab, name), new System.Text.UTF8Encoding(false));
            }
            Console.WriteLine($"Firmen:    {Path.Combine(defDir, "company")} ({Junctions.CompanyDefs.Count} company_def)");
        }
        int layerFiles = o.ContainsKey("--no-layer-files") ? 0 : MapWriter.EnsureLayerFiles(sectorDir);

        // nur im Aufbau eines Mods (…/map/<karte>.mbd): Dateien für den Mod-Manager daneben
        if (Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outDir))) == "map")
        {
            var modRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outDir)))!;
            var made = ModFiles.Write(modRoot, name, o.GetValueOrDefault("--mod-version") ?? "1.0");
            if (made.Count > 0) Console.WriteLine($"Mod:       {string.Join(", ", made)} in {modRoot}");
        }
        Console.WriteLine($"Geschrieben: {mbd}");
        Console.WriteLine($"  Straßen {result.RoadsWritten}, übersprungen {result.RoadsSkipped}, " +
                          $"Straßenstücke {result.Items}, Typwechsel {result.StyleChanges}");
        Console.WriteLine($"  Verbindungen an Knoten {result.Connections} (umgedrehte Zweirichtungsstraßen {result.Reversed})");
        Console.WriteLine($"  Gelände wegen Nachbarstraßen verkleinert: {result.TerrainClamped} Abschnitte");
        Console.WriteLine($"  Abzweige ohne Prefab bis zum Fahrbahnrand gekürzt: {result.BranchesTrimmed}");
        if (result.Overlaps is { } ov)
        {
            Console.WriteLine($"  Überlagerungsprüfung (nur Brücke/Tunnel darf überlagern): {ov.Count} Verstöße");
            foreach (var g in ov.GroupBy(v => v.Kind)) Console.WriteLine($"    {g.Key}: {g.Count()}");
            foreach (var v in ov.Take(10))
                Console.WriteLine($"    {v.A} × {v.B} bei ({v.At.X:0}, {v.At.Y:0}, {v.At.Z:0}): {v.Overlap:0.0} m überlappt, Höhenabstand {v.HeightDiff:0.0} m");
            var gj = Path.ChangeExtension(inputPath, null) + ".overlaps.geojson";
            Overlaps.WriteGeoJson(gj, ov);
            Console.WriteLine($"    Liste: {gj}");
        }
        Console.WriteLine($"  Sektoren {Directory.EnumerateFiles(sectorDir, "*.base").Count()}, " +
                          $"leere .layer-Dateien angelegt: {layerFiles}");
        Console.WriteLine($"  Maßstab NormalScale={map.NormalScale:0.###} CityScale={map.CityScale:0.###}");
        Console.WriteLine($"  Startpunkt (Run Map): {result.StartPosition} auf {result.StartRoad ?? "-"}");
        // Info-Zeilen (Zusammenfassungen) immer, danach höchstens 50 Einzelwarnungen
        var infos = result.Warnings.Where(w => w.StartsWith("Info:")).ToList();
        var others = result.Warnings.Where(w => !w.StartsWith("Info:")).ToList();
        foreach (var w in infos.Concat(others.Take(50)))
            Console.WriteLine($"  Warnung: {w}");
        if (others.Count > 50)
            Console.WriteLine($"  ... und {others.Count - 50} weitere Warnungen");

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
        return result.RoadsSkipped > 0 ? 1 : 0;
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

    /// <summary>
    /// Vergleicht die selbst berechneten Begrenzungskörper mit denen einer im Editor nachgerechneten Karte
    /// (--map, für Prefabs --prefab-dir mit def/world/prefab*.sii und den .ppd).
    /// </summary>
    private static int KdopCheck(Dictionary<string, string?> o)
    {
        var path = Required(o, "--map");
        if (!File.Exists(path))
            throw new UsageException($"Datei nicht gefunden: {path}");
        var map = Map.Open(path);
        var dir = o.GetValueOrDefault("--prefab-dir");
        using var src = dir is not null || o.ContainsKey("--game") ? new Interchanges.PpdSource(dir, o.GetValueOrDefault("--game")) : null;
        var paths = new Dictionary<string, string>();
        if (dir is not null && Directory.Exists(Path.Combine(dir, "def", "world")))
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "def", "world"), "prefab*.sii"))
            {
                string? unit = null;
                foreach (var line in File.ReadLines(f))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"prefab_model\s*:\s*prefab\.([A-Za-z0-9_]+)");
                    if (m.Success) { unit = m.Groups[1].Value; continue; }
                    var d = System.Text.RegularExpressions.Regex.Match(line, @"prefab_desc:\s*""([^""]+)""");
                    if (d.Success && unit is not null) { paths.TryAdd(unit, d.Groups[1].Value); unit = null; }
                }
            }
        var cache = new Dictionary<string, TruckLib.Models.Ppd.PrefabDescriptor?>();
        TruckLib.Models.Ppd.PrefabDescriptor? PpdOf(Prefab p)
        {
            if (src is null || !paths.TryGetValue(p.Model.ToString(), out var pp)) return null;
            if (!cache.TryGetValue(pp, out var d))
            {
                try { d = src.Get(pp); } catch (Exception) { d = null; }
                cache[pp] = d;
            }
            return d;
        }
        Console.WriteLine($"Karte: {path} ({map.MapItems.Count} Items, {paths.Count} Prefab-Pfade)");
        foreach (var l in Kdop.Check(map, PpdOf)) Console.WriteLine($"  {l}");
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
        var roadTypes = map.MapItems.Values.OfType<Road>().GroupBy(r => r.RoadType.ToString())
                                    .OrderByDescending(g => g.Count());
        foreach (var g in roadTypes)
            Console.WriteLine($"  Straßentyp {g.Key}: {g.Count()}");
        // Steigungen der Straßenstücke (Kontrolle für Höhenstufen)
        var grades = map.MapItems.Values.OfType<Road>().Select(r =>
        {
            var d = r.ForwardNode.Position - r.Node.Position;
            float h = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            return (Grade: h > 0 ? MathF.Abs(d.Y) / h : 0, Len: h, Pos: r.Node.Position);
        }).OrderByDescending(g => g.Grade).ToList();
        if (grades.Count > 0)
        {
            Console.WriteLine($"  Steigung: max {grades[0].Grade:P1} bei {grades[0].Pos} ({grades[0].Len:0.0} m), " +
                              $"> 8 %: {grades.Count(g => g.Grade > 0.08)}, > 12 %: {grades.Count(g => g.Grade > 0.12)}");
            foreach (var g in grades.Take(5)) Console.WriteLine($"    {g.Grade:P1}  {g.Len,6:0.0} m  {g.Pos}");
        }
        Console.WriteLine($"  NormalScale {map.NormalScale}, CityScale {map.CityScale}");
        Console.WriteLine($"  Startpunkt {map.StartPosition}");
        return 0;
    }
}
