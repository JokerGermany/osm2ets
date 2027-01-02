// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using Osm2Ets.Writer;
using TruckLib;
using TruckLib.HashFs;
using TruckLib.ScsMap;

// Kleiner Testlauf ohne Testframework. Rückgabewert 0 = alles bestanden.
var tests = new List<(string Name, Action Body)>
{
    ("Zwischenformat: alte Fassung und fehlendes Gelände werden abgelehnt", RejectsOtherFormats),
    ("Speichern und erneut laden: alle Items, Startpunkt, Maßstab, .layer-Dateien", SaveAndReopen),
    ("Gelände: lückenlos auf den Rasterhöhen, um Gewässer feiner", TerrainCoversGrid),
    ("Geländestufen: Böschung am freien Rand und um die Ecke herum; niedrige unterlegt, Spalt überbrückt", StepsClosed),
    ("Geländematerial: überall Gras, Quads in OSM-Flächen nach Art (kleinere Fläche gewinnt)", LandcoverPaint),
    ("Wasser: Abstandsraster, Nachbarbecken schmal, gemeinsame Kante kein Ufer, Becken-Profil, Projektion", WaterIndexRules),
    ("Wasser: Teich und Schwimmbecken – Spiegel unter dem Ufer, Streifen decken die Fläche, Grund abgesenkt und bemalt", WaterPondAndPool),
    ("Wasserläufe: Spiegel unabhängig von der Wegrichtung, Kuppe ausgeblendet, Rinne mit Böschung", WaterwayLevelsAndParts),
    ("Wasserläufe: Bach im Hang bergab, Rinne im Raster, Wasser-Items", WaterwayInMap),
    ("Straßen: Stücke auf der Linie, Spurmitte auf OSM, Knoten durchgehend", RoadOnLine),
    ("Straßen: Gelände nie über der Fahrbahn, am Rand auf ihrer Höhe, unter Brücken tiefer", RoadTerrain),
    ("Brücken: Überbau und Geländer, kurze in einem Stück, lange nur an den Enden mit Widerlager", BridgeBodies),
    ("Brücken: Durchfahrt frei, Stützen in gleichen Feldern neben den unteren Wegen", BridgePassage),
    ("Straßen: Landstraße, schmale Straße und Feldweg; unter einer Brücke frei und mit beiden Banketten", RoadBelowBridge),
    ("Tunnel: obere Straße unverändert, Röhre frei und bedeckt, Gelände beiderseits der Stirnwände geschlossen", TunnelTerrain),
    ("Tunnel: Röhre und Stirnwände lückenlos, Dateien im Mod", TunnelModel),
    ("Geländematerial: Eckpunkte auf dem Umriss, kein Grasstreifen neben der Straße", LandcoverEdges),
    ("Straßen: geteilt, wo der Boden daneben wechselt", DivideAtGround),
    ("Straßen: Knoten bleiben nach vielen Durchläufen auf der Linie (TieredPGO muss aus sein)", NodesStayOnLine),
    ("Trampelpfade: der weiche Rand bleibt auch an Einmündungen so breit und liegt unter dem anderen Weg", SoftEdges),
    ("Gesperrte Straßen: kein KI-Verkehr, das Navi meidet sie", ClosedRoads),
    ("Baustellen: Absperrung mit unsichtbarer Wand, Maschinen in Richtung der Straße", ConstructionSites),
    ("Kreuzungen: Lage nach der Formel des Spiels, Knoten wie in der SCS-Karte, jede Straße hängt an ihrer Mündung", JunctionsInMap),
    ("Kreuzungen: Gelände am Rand auf Höhe der Fläche, nie darüber, ohne Lücke bis ins Raster", JunctionTerrain),
    ("Brücken und Tunnel aus Prefabs: Überbau, Röhre und freies Ende; Gelände weder im Überbau noch in der Röhre", SpansOfPrefabs),
    ("Ampeln: keine zwei Phasen zugleich grün, Linksabbieger für sich", LightPhases),
    ("Brücken und Tunnel mit Gehweg: Überbau und Röhre um ihn breiter", WiderForSidewalks),
    ("Kreuzungen: Modell, Beschreibung und Definition im Mod, Material aus Modellen des Spiels", JunctionFiles),
    ("Wald: Waldwände an Rändern und Lichtungen, innen leer", ForestWalls),
    ("Baumreihe: Bögen an der Reihe, am Wasser unterbrochen", TreeRowAsCurve),
    ("Einzelbaum: Modell nach Gattung/Blattwerk/Höhe, skaliert; aus dem Wasser geschoben", SingleTrees),
    ("Obstwiesen: Apfelbäume in Reihen entlang der Längsseite; Obstbäume nur über die Gattung", OrchardTrees),
    ("Begrenzungskörper: Box, Diagonalen, gedrehtes Modell, Speichern/Laden", KdopBounds),
    ("Mod: Manifest, Beschreibung und LIESMICH neben der Karte, eigene Dateien bleiben", ModFilesWritten),
    ("Straßentypen aus .scs-Archiv lesen", LookListerReadsArchive),
};

int failed = 0, run = 0;
// optional: nur Tests, deren Name den Text enthält (dotnet run -- <text>)
var only = args.Length > 0 ? args[0] : null;
foreach (var (name, body) in tests)
{
    if (only is not null && !name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
    run++;
    try
    {
        body();
        Console.WriteLine($"ok    {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FEHLER {name}: {ex.GetType().Name}: {ex.Message}");
    }
}
Console.WriteLine(failed == 0 ? $"{run} Tests bestanden." : $"{failed} von {run} Tests fehlgeschlagen.");
return failed == 0 ? 0 : 1;

// ---------------------------------------------------------------- Hilfen

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

/// <summary>Geländehöhe von <see cref="Land"/>: Hang nach Osten und Süden.</summary>
static float LandHeight(float x, float z) => 0.01f * x + 0.02f * z;

/// <summary>Leere Landschaft: Raster x −100…500, z −200…200 (10 m).</summary>
static IntermediateFile Land(Func<float, float, float>? height = null)
{
    int nx = 61, nz = 41; var h = new float[nx * nz];
    for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++) h[j * nx + i] = (height ?? LandHeight)(-100 + i * 10, -200 + j * 10);
    return new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = IntermediateFile.ExpectedVersion, RoadTypes = Example().RoadTypes,
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -200], Cell = 10, Nx = nx, Nz = nz, Heights = h },
    };
}

/// <summary>Karte aus tests/test_junctions.py (example): Landstraße nach Osten, drei Kreuzungen am Hang, zwei davon ohne Straße dazwischen.</summary>
static IntermediateFile Example() => IntermediateFile.Load(Path.Combine(AppContext.BaseDirectory, "kreuzungen.json"));

static IEnumerable<(Vector3 C, string Mat, bool NoGrass)> TerrainQuads(Map map)
{
    foreach (var it in map.MapItems.Values)
    {
        if (it is not Terrain t) continue;
        var origin = t.Node.Position;
        foreach (var s in new[] { t.Left.Terrain, t.Right.Terrain })
        {
            var q = s.QuadData;
            if (q.Offsets.Count == 0 || q.Quads.Count != q.Cols * q.Rows) continue;
            var at = new Dictionary<(int, int), Vector3>();
            foreach (var o in q.Offsets) at[(o.X, o.Y)] = origin + o.Data;
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                    if (at.TryGetValue((i, j), out var a) && at.TryGetValue((i + 1, j), out var b) &&
                        at.TryGetValue((i, j + 1), out var c) && at.TryGetValue((i + 1, j + 1), out var d))
                    {
                        var quad = q.Quads[i * q.Rows + j];
                        yield return ((a + b + c + d) / 4, q.BrushMaterials[(int)quad.MainMaterial].Name.ToString(), quad.NoDetailVegetation);
                    }
        }
    }
}

static List<(Vector2 P, string Model)> CurveNodes(Map map) =>
    map.MapItems.Values.OfType<Curve>()
       .SelectMany(c => new[] { c.Node.Position, c.ForwardNode.Position }.Select(v => (new Vector2(v.X, v.Z), c.Subcurves[0].Model.ToString())))
       .ToList();

// ---------------------------------------------------------------- Tests

static void RejectsOtherFormats()
{
    var path = Path.GetTempFileName();
    try
    {
        string? Error(string json) { File.WriteAllText(path, json); try { IntermediateFile.Load(path); return null; } catch (InvalidDataException ex) { return ex.Message; } }
        Check(Error("""{"format":"osm2ets/intermediate","version":11,"roads":[]}""")?.Contains("Formatversion 11") == true, "Fassung 11 angenommen");
        Check(Error("""{"format":"osm2ets/intermediate","version":12}""")?.Contains("terrain_grid") == true, "ohne Gelände angenommen");
        Check(Error("""{"format":"x","version":12}""")?.Contains("Format") == true, "fremdes Format angenommen");
        Check(Error("""{"format":"osm2ets/intermediate","version":12,"terrain_grid":{"origin":[0,0],"cell":10,"nx":2,"nz":2,"heights":[1,2,3,4]}}""") is null, "gültige Datei abgelehnt");
    }
    finally { File.Delete(path); }
}

static void ConstructionSites()
{
    var input = Land();
    input.Works.Add(new WorksEntry { Osm = 1, Kind = "barrier", Line = [[0, 1, -3], [0, 1, 3]] });
    input.Works.Add(new WorksEntry { Osm = 1, Kind = "digger", Position = [20, 1, 0], Direction = [1, 0, 0] });
    var (map, _) = MapWriter.Build(input);
    var walls = map.MapItems.Values.OfType<Buildings>().ToList();
    Check(walls.Select(w => w.Name.ToString()).Order().SequenceEqual(["scheme133", "scheme29"]) && walls.All(w => w.Collision && w.Node.Position == new Vector3(0, 1, -3)), "Absperrung");
    var digger = map.MapItems.Values.OfType<Model>().Single(m => m.Name.ToString() == "scene_49");
    Check(Vector3.Distance(Vector3.Transform(-Vector3.UnitZ, digger.Node.Rotation), Vector3.UnitX) < 0.01f, "Richtung");
    input.Works[1].Kind = "x";
    try { MapWriter.Build(input); Check(false, "unbekannte Ausstattung angenommen"); } catch (InvalidDataException) { }
}

static void SaveAndReopen()
{
    var input = Land();
    input.Projection.Scale = 3;
    input.Water.Add(new WaterEntry { Osm = "w1", Kind = "pond", Outer = [[60, 30], [100, 30], [100, 60], [60, 60]] });
    input.Trees.Add(new TreeEntry { Osm = "n1", Pos = [300, 0] });
    var (map, result) = MapWriter.Build(input);
    Check(result.StartPosition is { X: 200, Z: 0 } p && MathF.Abs(p.Y - LandHeight(200, 0) - 1) < 0.01f, $"Startpunkt {result.StartPosition}");
    var dir = Directory.CreateTempSubdirectory("osm2ets-karte").FullName;
    try
    {
        map.Save(dir, "test", true);
        int layers = MapWriter.EnsureLayerFiles(Path.Combine(dir, "test"));
        Check(layers == Directory.GetFiles(Path.Combine(dir, "test"), "*.base").Length && layers > 0, $"{layers} .layer-Dateien");
        var re = Map.Open(Path.Combine(dir, "test.mbd"));
        Check(re.MapItems.Count == map.MapItems.Count && re.Nodes.Count == map.Nodes.Count, $"{re.MapItems.Count} statt {map.MapItems.Count} Items");
        Check(re.NormalScale == 3 && re.CityScale == 3, "Maßstab");
    }
    finally { Directory.Delete(dir, true); }
}

static void TerrainCoversGrid()
{
    // Hügel, Mulde und Kante im Raster; Teich und Bach mit feinen Reihen dazwischen
    static float H(float x, float z) => 20 * MathF.Exp(-(x * x + z * z) / 5000) + (x > 250 ? 6 : 0) + 0.02f * z;
    var input = Land(H);
    var plain = MapWriter.Build(input).Map; int before = plain.MapItems.Values.OfType<Terrain>().Count();
    input.Water.Add(new WaterEntry { Osm = "w1", Kind = "pond", Outer = [[400, 80], [440, 80], [440, 120], [400, 120]] });
    input.Waterways.Add(new WaterwayEntry { Osm = "1", Kind = "stream", Points = [[150, 170], [150, -170]] });
    foreach (bool wet in new[] { false, true })
    {
        var map = wet ? MapWriter.Build(input).Map : plain;
        var g = new Ground(map); var grid = input.TerrainGrid!;
        if (!wet) grid.Post = null;
        float worst = 0;
        // Reihen beginnen 30 m vom Rand des Rasters, die äußeren reichen 22 m darüber hinaus
        for (float x = -88; x < 488; x += 3.7f)
            for (float z = -165; z < 165; z += 3.3f)
            {
                Check(g.At(new(x, z)) is { } y, $"Loch bei ({x:0.0}, {z:0.0})");
                if (MathF.Abs(x - 250) > 12 && MathF.Abs(x - 150) > 12 && !(x is > 385 and < 455 && z is > 65 and < 135)) worst = MathF.Max(worst, MathF.Abs(g.At(new(x, z))!.Value - grid.HeightAt(x, z)));
            }
        Check(worst < 0.8f, $"{worst:0.00} m neben dem Raster");
        if (wet) Check(map.MapItems.Values.OfType<Terrain>().Count() > before + 20, "keine feinen Reihen um die Gewässer");
    }
}

static void StepsClosed()
{
    // ebenes Gelände als eigenes Stück: x 0…len, z von a bis b
    static void Sheet(Map map, float x, float len, float a, float b, float y)
    {
        var o = new Vector3(x, y, a); var t = Terrain.Add(map, o, o + new Vector3(len, 0, 0), TerrainFill.Material(), 0, b - a);
        var q = t.Right.Terrain.QuadData; q.Offsets.Clear();
        for (int i = 0; i <= q.Cols; i++) for (int j = 0; j <= q.Rows; j++)
            q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new(len * i / q.Cols, 0, (b - a) * j / q.Rows) });
    }
    // niedrige Stufen bleiben offen, hohe nicht
    foreach (var (step, closed) in new[] { (0.5f, false), (1.8f, false), (2.5f, true) })
    {
        var map = new Map(); Sheet(map, 0, 20, 0, 10, step); Sheet(map, -20, 60, -20, 30, 0);
        var res = TerrainSkirts.Apply(map, TerrainFill.Material());
        Check(res.Items > 0 == closed, $"{step} m: {res.Items} Böschungen");
        // 1:1 bis auf den Boden, auch über Eck
        if (closed)
            foreach (var (x, z) in new[] { (10f, 11f), (21f, 5f), (-1f, 5f), (20.7f, 10.7f) })
                Check(new Ground(map).At(new(x, z)) is > 0.8f and < 2.2f, $"Böschung bei ({x}, {z}) auf {new Ground(map).At(new(x, z)):0.00}");
    }
    // zwei Stücke stoßen aneinander, eines 0,15 m höher: Der untere Boden läuft unter dem oberen weiter – liegt dort schon Boden, nicht
    foreach (bool ground in new[] { false, true })
    {
        var map = new Map(); Sheet(map, 0, 20, 0, 10, 0); Sheet(map, 0, 20, 10, 20, 0.15f); if (ground) Sheet(map, 0, 20, 10, 20, -0.1f);
        int before = map.MapItems.Count; TerrainSkirts.Apply(map, TerrainFill.Material());
        var add = map.MapItems.Values.OfType<Terrain>().Skip(before).ToList();
        Check(ground == (add.Count == 0) && (ground || add.All(t => t.Right.Terrain.QuadData.Offsets.All(v => t.Node.Position.Y + v.Data.Y is > -0.1f and < 0.01f && t.Node.Position.Z + v.Data.Z is > 9.8f and < 11.2f))), $"Unterlage ({ground}): {add.Count}");
        Check(MathF.Abs(new Ground(map).At(new(10, 10.5f)) ?? 9) is > 0.14f and < 0.16f, "Unterlage ragt heraus");
    }
    // 0,6 m breiter Spalt ohne Gelände zwischen zwei Stücken, eines 0,2 m höher
    var gap = new Map(); Sheet(gap, 0, 20, 0, 10, 0); Sheet(gap, 0, 20, 10.6f, 20, 0.2f);
    Check(new Ground(gap).At(new(10, 10.3f)) is null, "Spalt fehlt");
    TerrainSkirts.Apply(gap, TerrainFill.Material());
    Check(new Ground(gap).At(new(10, 10.3f)) is > -0.1f and < 0.2f, $"Spalt offen oder falsch überbrückt: {new Ground(gap).At(new(10, 10.3f)):0.00}");
}

static void LandcoverPaint()
{
    // Geländestreifen x 0…100 bei z = 0, links (Norden, −z) 40 m, rechts 40 m, 10 × 4 Quads je Seite.
    // Acker (Mais, Längsseite 30°) x 0…60 über die ganze Breite, darin eine Wiese x 20…40, z −20…0 (kleiner,
    // gewinnt); Baumschule (Reihen −90°) x 70…90, z 0…30.
    var map = new Map();
    var t = Terrain.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), TerrainFill.Material(), 40, 40);
    foreach (var (side, sign) in new[] { (t.Left.Terrain, -1f), (t.Right.Terrain, 1f) })
    {
        var q = side.QuadData;
        q.Cols = 10; q.Rows = 4;
        q.Quads = Enumerable.Range(0, 40).Select(_ => new TerrainQuad()).ToList();
        q.Offsets.Clear();
        for (int i = 0; i <= 10; i++)
            for (int j = 0; j <= 4; j++)
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(10 * i, 0, sign * 10 * j) });
    }
    var input = new IntermediateFile
    {
        Landcover =
        [
            new LandcoverEntry { Osm = "w1", Kind = "farmland", Outer = [[0, -50], [60, -50], [60, 50], [0, 50]], Crop = "maize", Angle = 30 },
            new LandcoverEntry { Osm = "w2", Kind = "meadow", Outer = [[20, -20], [40, -20], [40, 0], [20, 0]] },
            new LandcoverEntry { Osm = "w3", Kind = "nursery", Outer = [[70, 0], [90, 0], [90, 30], [70, 30]], Angle = -90 },
        ],
    };
    var r = Landcover.Apply(map, new Landcover.Index(input.Landcover));
    string corn = Landcover.FieldLooks.First(f => f.Name == "corn").Material;
    var L = t.Left.Terrain.QuadData; var R = t.Right.Terrain.QuadData;
    Check(L.BrushMaterials[0].Name.ToString() == Landcover.Default && R.BrushMaterials[0].Name.ToString() == Landcover.Default, "Grundmaterial");
    string Mat(TerrainQuadData q, int i, int j) => q.BrushMaterials[(int)q.Quads[i * q.Rows + j].MainMaterial].Name.ToString();
    // links: Quad (Spalte 2, Reihe 0) liegt bei x 20…30, z −10…0 → Wiese; (Spalte 2, Reihe 3) z −40…−30 → Acker
    Check(Mat(L, 2, 0) == Landcover.Materials["meadow"] && Mat(L, 2, 1) == Landcover.Materials["meadow"], "Wiese links");
    float Rot(TerrainQuadData q, int i, int j) => q.BrushMaterials[(int)q.Quads[i * q.Rows + j].MainMaterial].Rotation;
    Check(Mat(L, 2, 3) == corn && Mat(L, 0, 0) == corn, $"Acker links: {Mat(L, 2, 3)}");
    Check(Mat(L, 7, 0) == Landcover.Default && Mat(R, 9, 3) == Landcover.Default && Mat(R, 7, 3) == Landcover.Default, "außerhalb nicht Gras");
    Check(Mat(R, 2, 0) == corn, "rechts Acker, nicht Wiese");
    // Reihen an der Längsseite: Streifen läuft nach +x (0°) → Acker 30°, Baumschule −90° = 90°
    Check(Rot(L, 2, 3) == 30 && Rot(R, 0, 0) == 30 && Rot(L, 2, 0) == 0, $"Drehung Acker {Rot(L, 2, 3)}, Wiese {Rot(L, 2, 0)}");
    Check(Mat(R, 7, 0) == Landcover.Materials["nursery"] && Rot(R, 8, 2) == 90, $"Baumschule {Mat(R, 7, 0)} {Rot(R, 8, 2)}");
    Check(Landcover.Rotation(30, 45) == 165 && Landcover.Rotation(100, -80) == 0 && Landcover.Rotation(52, 0) == 45, "Drehung: Rest auf 0…180°, 15°-Schritte");
    Check(r.Quads == 6 * 4 * 2 + 6 && r.ByKind["meadow"] == 4 && r.ByKind["farmland"] == 44 && r.ByKind["nursery"] == 6,
          $"{r.Quads} Quads, Wiese {r.ByKind.GetValueOrDefault("meadow")}");
    Check(r.Fields.GetValueOrDefault("corn") == 1 && r.Rotated == 44 + 6, $"Feldbilder {string.Join(",", r.Fields)} gedreht {r.Rotated}");
    // ohne crop: fest nach der OSM-Kennung gestreut, alle Feldbilder kommen vor
    var looks = Enumerable.Range(0, 2000).Select(k => Landcover.LookFor($"w{k}", null).Name).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
    Check(looks.Count == Landcover.FieldLooks.Length && Landcover.LookFor("w5", null) == Landcover.LookFor("w5", null), "Streuung: " + string.Join(",", looks));
    Check(Landcover.LookFor("w9", "barley").Name.StartsWith("wheat") || Landcover.LookFor("w9", "barley").Name == "stubble", "Getreide");
}

static void WaterIndexRules()
{
    // A und B mit 3 m Damm dazwischen → beide 1-m-Streifen; C stößt an A (gemeinsame Kante x = 0): dort kein
    // Ufer. D (See) allein → 4-m-Streifen.
    var ix = new Water.Index([
        new WaterEntry { Osm = "a", Kind = "pond", Outer = [[-30, 0], [0, 0], [0, 20], [-30, 20]] },
        new WaterEntry { Osm = "b", Kind = "pond", Outer = [[-30, 23], [0, 23], [0, 40], [-30, 40]] },
        new WaterEntry { Osm = "c", Kind = "pond", Outer = [[0, 0], [30, 0], [30, 20], [0, 20]] },
        new WaterEntry { Osm = "d", Kind = "lake", Outer = [[200, 0], [260, 0], [260, 60], [200, 60]] },
    ]);
    var by = ix.Bodies.ToDictionary(b => b.Osm);
    Check(by["a"].Half == Water.Narrow && by["b"].Half == Water.Narrow && by["d"].Half == Water.Wide, "Streifenbreite");
    Check(by["a"].SignedDistance(-1, 10) > 8.5f, $"gemeinsame Kante zählt als Ufer: {by["a"].SignedDistance(-1, 10):0.0}");
    Check(by["a"].SignedDistance(-15, 1) is > 0.9f and < 1.1f, "Ufer bei z = 0");
    Check(by["d"].SignedDistance(230, -5) is > -5.1f and < -4.9f, "außen 5 m");
    // Spiegel: Gelände h = x/10 → tiefster Uferpunkt bei x = 200
    ix.ComputeLevels((x, z) => x / 10f);
    float lv = by["d"].Level;
    Check(MathF.Abs(lv - (20 - Water.LevelBelow)) < 1e-3f, $"Spiegel {lv}");
    Check(MathF.Abs(ix.Post(230, 30, 50) - (lv - by["d"].Style.Depth)) < 1e-3f, "Grund in der Mitte");
    Check(MathF.Abs(ix.Post(201, 30, 50) - (lv + Water.ShoreAbove - by["d"].Style.Bank)) < 0.05f, "Böschung 1 m vom Ufer");
    Check(ix.Post(230, -1, 0) >= lv + Water.ShoreAbove - 1e-3f, "außen nicht auf Ufer-Höhe angehoben");
    Check(ix.Post(230, -1, 100) < 100 && ix.Post(230, -1, 100) >= lv + Water.ShoreAbove && ix.Post(230, -30, 100) == 100, "Neigung zum Ufer");
    // Projektion: U-Form, Band über beide Arme → zwei Intervalle
    var u = new[] { new[] { new Vector2(0, 0), new Vector2(30, 0), new Vector2(30, 20), new Vector2(20, 20), new Vector2(20, 5),
                            new Vector2(10, 5), new Vector2(10, 20), new Vector2(0, 20) } };
    var iv = Water.Projection(u, 8, 12);
    Check(iv.Count == 2 && MathF.Abs(iv[0].A) < 1e-3f && MathF.Abs(iv[0].B - 10) < 1e-3f && MathF.Abs(iv[1].A - 20) < 1e-3f && MathF.Abs(iv[1].B - 30) < 1e-3f,
          "Projektion U-Form: " + string.Join(" ", iv));
    // Band über eine schräge Kante: genau der x-Bereich im Band
    var tri = new[] { new[] { new Vector2(0, 0), new Vector2(40, 0), new Vector2(0, 40) } };
    var it = Water.Projection(tri, 10, 14);
    Check(it.Count == 1 && MathF.Abs(it[0].A) < 1e-3f && MathF.Abs(it[0].B - 30) < 1e-3f, "Projektion Dreieck: " + string.Join(" ", it));
}

static void WaterPondAndPool()
{
    TerrainSkirts.Lining = false;      // hier zählt nur der gemalte Grund
    try { PondAndPool(); } finally { TerrainSkirts.Lining = true; }
}

static void PondAndPool()
{
    // Teich x 60…100, z 30…60; Schwimmbecken x 300…320, z −100…−90; Baum mitten im Teich.
    var input = Land();
    input.Water.AddRange([
        new WaterEntry { Osm = "w1", Kind = "pond", Outer = [[60, 30], [100, 30], [100, 60], [60, 60]] },
        new WaterEntry { Osm = "w2", Kind = "pool", Outer = [[300, -100], [320, -100], [320, -90], [300, -90]] },
    ]);
    input.Trees.Add(new TreeEntry { Osm = "n1", Leaf = "broadleaved", Pos = [80, 45] });
    var (map, result) = MapWriter.Build(input);
    var strips = map.MapItems.Values.OfType<Terrain>().Where(t => t.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString().StartsWith("wtr_tran")).ToList();
    var pond = strips.Where(t => t.Node.Position.X < 200).ToList();
    var pool = strips.Where(t => t.Node.Position.X >= 200).ToList();
    Check(pond.Count >= 7 && pool.Count >= 2, $"Wasserstreifen: Teich {pond.Count}, Becken {pool.Count}");
    float level = LandHeight(60, 30) - Water.LevelBelow;                      // tiefster Uferpunkt (60, 30)
    Check(pond.All(t => MathF.Abs(t.Node.Position.Y - level) < 0.02f && MathF.Abs(t.ForwardNode.Position.Y - level) < 0.02f),
          $"Spiegel {pond[0].Node.Position.Y:0.00} statt {level:0.00}");
    var pc = pond[0].Left.Terrain.QuadData.BrushColors[0];
    var bc = pool[0].Right.Terrain.QuadData.BrushColors[0];
    Check((pc.R, pc.G, pc.B) == (25, 2, 0) && (bc.R, bc.G, bc.B) == (8, 5, 0), $"Farben {pc} / {bc}");
    Check(strips.All(t => !t.Collision && !t.Left.DetailVegetation && !t.Right.DetailVegetation && !t.Boundary), "Wasser mit Kollision, Rand oder Detailvegetation");
    bool Wet(float x, float z) => pond.Any(t => x >= t.Node.Position.X && x <= t.ForwardNode.Position.X && MathF.Abs(z - t.Node.Position.Z) <= t.Left.Terrain.Size + 1e-3f);
    for (float x = 60.5f; x < 100; x += 2)
        for (float z = 30.5f; z < 60; z += 2) Check(Wet(x, z), $"Teich bei ({x}, {z}) ohne Wasser");
    Check(pond.All(t => t.Node.Position.X >= 59.7f && t.ForwardNode.Position.X <= 100.3f &&
                        t.Node.Position.Z - t.Left.Terrain.Size >= 30 - 4.1f && t.Node.Position.Z + t.Right.Terrain.Size <= 60 + 4.1f), "Wasser ragt weit über den Teich");
    // Becken: Grund abgesenkt, Ufer und Umgebung über dem Spiegel
    var g = input.TerrainGrid!;
    Check(g.HeightAt(80, 45) < level - 1.2f, $"Grund {g.HeightAt(80, 45):0.00} nicht abgesenkt (Spiegel {level:0.00})");
    Check(g.HeightAt(56, 45) >= level + Water.ShoreAbove - 0.01f && g.HeightAt(80, 26) >= level + Water.ShoreAbove - 0.01f, "Ufer unter dem Spiegel");
    // Grund: Schlamm im Teich, Fliesen im Becken, ohne Detailvegetation
    var quads = TerrainQuads(map).ToList();
    var inPond = quads.Where(q => q.C.X > 61 && q.C.X < 99 && q.C.Z > 31 && q.C.Z < 59).ToList();
    var inPool = quads.Where(q => q.C.X > 301 && q.C.X < 319 && q.C.Z > -99 && q.C.Z < -91).ToList();
    Check(inPond.Count > 20 && inPond.All(q => q.Mat == "20" && q.NoGrass), $"Teichgrund: {inPond.Count} Quads, Materialien {string.Join(",", inPond.Select(q => q.Mat).Distinct())}");
    Check(inPool.Count > 5 && inPool.All(q => q.Mat == "share_27" && q.NoGrass), $"Beckengrund: {inPool.Count} Quads, Materialien {string.Join(",", inPool.Select(q => q.Mat).Distinct())}");
    Check(!map.MapItems.Values.OfType<Model>().Any(), "Baum im Teich gesetzt");
    Check(result.Infos.Any(w => w.Contains("Wasserflächen: 2 von 2 gesetzt")), "Info-Zeile fehlt");
}

static void WaterwayLevelsAndParts()
{
    // A gegen das Gefälle gezeichnet (Gelände steigt nach +x): kein Graben, Abschnitt bergab gerichtet.
    // B (z = 100) über eine 20 m hohe Kuppe bei x = 200: dort ausgeblendet.
    static float G(float x, float z) => z < 50 ? 0.05f * x : z < 150 ? 10 + 20 * MathF.Exp(-MathF.Pow((x - 200) / 30, 2)) : 5;
    var ix = new Waterways.Index([
        new WaterwayEntry { Osm = "a", Kind = "stream", Width = 2, Points = [[0, 0], [400, 0]] },
        new WaterwayEntry { Osm = "b", Kind = "stream", Width = 2, Points = [[0, 100], [400, 100]] },
    ]);
    ix.ComputeLevels(G);
    var parts = ix.Parts.GroupBy(p => p.Line.Osm).ToDictionary(g => g.Key, g => g.ToList());
    var a = parts["a"].Single();
    Check(a.P[0].X > 399 && a.P[^1].X < 1, $"A nicht bergab gerichtet: {a.P[0]} → {a.P[^1]}");
    for (int i = 0; i < a.P.Length; i++)
    {
        float cut = G(a.P[i].X, 0) - a.L[i];
        Check(cut > 0.4f && cut < 1f, $"A: Spiegel {cut:0.00} m unter dem Gelände bei x {a.P[i].X:0}");
    }
    var stream = Waterways.StyleOf("stream");
    Check(parts["b"].Count == 2 && parts["b"].All(p => p.P.All(q => MathF.Abs(q.X - 200) > 30)), "B: Kuppe nicht ausgeblendet");
    Check(parts["b"].All(p => p.P.Zip(p.L).All(t => G(t.First.X, 100) - t.Second <= stream.MaxCut + 1e-3f)), "B: Spiegel zu tief");
    // Gelände an A bei x = 200: Grund, Böschung über dem Spiegel, am Rand der Zone ohne Stufe zurück aufs Gelände
    int k = Array.FindIndex(a.P, q => q.X < 200);
    float lv = a.L[k - 1] + (a.L[k] - a.L[k - 1]) * (200 - a.P[k - 1].X) / (a.P[k].X - a.P[k - 1].X);
    float half = MathF.Max(1, Waterways.MinHalf);
    Check(MathF.Abs(ix.Post(200, 0, 10) - (lv - stream.Depth)) < 0.02f, $"Grund {ix.Post(200, 0, 10):0.00} statt {lv - stream.Depth:0.00}");
    Check(ix.Post(200, half + 1, lv) >= lv + Water.ShoreAbove - 1e-3f, "Böschung unter dem Ufer");
    Check(MathF.Abs(ix.Post(200, half + Waterways.Bank, lv + 20) - (lv + Water.ShoreAbove + Waterways.BankSlope * Waterways.Bank)) < 0.02f, "Böschung nicht geneigt");
    float rim = half + Waterways.Bank + Waterways.RimFade;
    Check(MathF.Abs(ix.Post(200, rim - 0.01f, lv + 20) - (lv + 20)) < 0.1f && ix.Post(200, rim + 0.01f, lv + 20) == lv + 20,
          $"Stufe am Zonenrand: {ix.Post(200, rim - 0.01f, lv + 20):0.00} / {lv + 20:0.00}");
    Check(ix.Distance(new Vector2(200, 0.5f)) > 0 && ix.Distance(new Vector2(200, 30)) < 0, "Abstand zum Wasser");
}

static void WaterwayInMap()
{
    // Bach bei x = 100 gegen das Gefälle gezeichnet (Nord nach Süd, das Gelände steigt nach Süden)
    var input = Land();
    input.Waterways.Add(new WaterwayEntry { Osm = "s", Kind = "stream", Width = 2, Points = [[100, -150], [100, 50], [100, 150]] });
    var (map, result) = MapWriter.Build(input);
    var items = map.MapItems.Values.OfType<Terrain>().Where(t => t.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString() == "wtr_tran_02").ToList();
    Check(items.Count >= 10, $"Wasser-Items: {items.Count}");
    Check(items.All(t => t.Node.Position.Y >= t.ForwardNode.Position.Y - 1e-3f), "Wasser-Item läuft bergauf");
    Check(items.All(t => MathF.Abs(t.Node.Position.X - 100) < 0.01f), "Wasser neben der Linie");
    var c = items.First(t => t.Node.Position.Z > 40 && t.ForwardNode.Position.Z < 60 || t.ForwardNode.Position.Z > 40 && t.Node.Position.Z < 60);
    float level = c.Node.Position.Y + (c.ForwardNode.Position.Y - c.Node.Position.Y) * (c.Node.Position.Z - 50) / (c.Node.Position.Z - c.ForwardNode.Position.Z);
    var g = input.TerrainGrid!;
    Check(g.HeightAt(100, 50) < level - 0.2f, $"Rinne nicht abgesenkt: {g.HeightAt(100, 50):0.00} (Spiegel {level:0.00})");
    Check(g.HeightAt(100 + Waterways.MinHalf + 1, 50) >= level + Water.ShoreAbove - 0.01f, "Böschung unter dem Spiegel");
    Check(MathF.Abs(level - (LandHeight(100, 50) - Waterways.StyleOf("stream").Below)) < 0.25f, $"Spiegel {level:0.00} bei Gelände {LandHeight(100, 50):0.00}");
    Check(result.Infos.Any(w => w.Contains("Wasserläufe: 1 von 1 gezeichnet")), "Info-Zeile fehlt");
}

/// <summary>Straße nach Osten im Bogen (Radius 600 m) mit fester Höhe; Brücke bei 200…260 m.</summary>
static RoadEntry Curve600(float y, int lanes = 2, float shift = 0)
{
    var e = new RoadEntry { Osm = [1], Highway = "motorway", Ref = "A 1", Type = $"motorway{lanes}", Lanes = lanes, Bridges = [[200, 260]] };
    for (int k = 0; k <= 80; k++)
    {
        float a = k * 5 / 600f;
        e.Line.Add([-20 + (600 - shift) * MathF.Sin(a), y, -100 + shift + (600 - shift) * (1 - MathF.Cos(a))]);
        if (k % 8 == 0) e.Points.Add([e.Line[^1][0], e.Line[^1][2]]);
    }
    return e;
}

static void RoadOnLine()
{
    foreach (int lanes in new[] { 2, 3 })
    {
        var input = Land(); input.Roads = [Curve600(8, lanes)];
        var (map, _) = MapWriter.Build(input);
        var roads = map.MapItems.Values.OfType<Road>().ToList();
        Check(roads.Count >= 4 && roads.Count(r => r.ForwardNode.ForwardItem is null) == 1, $"{roads.Count} Stücke hängen nicht zusammen");
        float centre = Roads.Look.Of(input.RoadTypes, $"motorway{lanes}").Center, aside = 0;
        foreach (var r in roads)
            for (int k = 0; k <= 10; k++)
            {
                var p = HermiteSpline.InterpolatePolyline(r.Node, r.ForwardNode, k / 10f); var d = HermiteSpline.DerivativePolyline(r.Node, r.ForwardNode, k / 10f);
                var f = Vector2.Normalize(new(d.X, d.Z)); var mid = new Vector2(p.X, p.Z) + new Vector2(-f.Y, f.X) * centre;
                aside = MathF.Max(aside, MathF.Abs(Vector2.Distance(mid, new Vector2(-20, 500)) - 600));
            }
        Check(aside < 0.08f, $"{lanes} Spuren: Fahrspurmitte {aside:0.00} m neben der Linie");
        Check(roads.Any(r => r.Right.Terrain.Size == 0) && roads.Any(r => r.Right.Terrain.Size > 0), "Brücke nicht vom Damm unterschieden");
    }
}

static void RoadTerrain()
{
    // Gelände abwechselnd über und unter der Fahrbahn (Höhe 8 m), Gegenfahrbahn 14 m daneben
    var input = Land((x, z) => 8 + 3 * MathF.Sin(x / 40));
    var other = Curve600(8.3f, 2, 14); other.Osm = [2];
    input.Roads = [Curve600(8), other];
    var (map, _) = MapWriter.Build(input);
    var g = new Ground(map);
    var index = new Roads.Index(input.Roads, input.RoadTypes);
    foreach (var e in input.Roads)
        for (int k = 4; k + 5 < e.Line.Count; k++)
        {
            var a = new Vector2((float)e.Line[k][0], (float)e.Line[k][2]); var b = new Vector2((float)e.Line[k + 1][0], (float)e.Line[k + 1][2]);
            var t = Vector2.Normalize(b - a); float s = k * 5 * (e.Osm[0] == 2 ? 586f / 600 : 1), y = (float)e.Line[k][1];
            bool bridge = s > 205 && s < 255, clear = s < 195 || s > 265;
            for (float q = -4; q <= 7.5f; q += 0.5f)
            {
                var p = a + new Vector2(-t.Y, t.X) * q;
                float top = g.At(p) ?? throw new Exception($"kein Gelände bei {p}");
                if (bridge) Check(top < y - 0.5f, $"Gelände {top - y:0.00} m gegen die Brücke bei {p}");
                else if (clear) Check(top < y + 0.01f, $"Gelände {top - y:0.00} m über der Fahrbahn bei {p}");
            }
            if (clear && e.Osm[0] == 1)
            {
                // Außenseite (links): ab dem Bankett auf Fahrbahnhöhe, weit draußen Raster
                float edge = g.At(a - new Vector2(-t.Y, t.X) * 7) ?? float.NaN;
                Check(MathF.Abs(edge - y) < 0.35f, $"Rand {edge - y:0.00} m neben der Fahrbahnhöhe");
            }
        }
    Check(index.Distance(new((float)input.Roads[0].Line[10][0], (float)input.Roads[0].Line[10][2])) < 0, "Punkt auf der Fahrbahn nicht erkannt");
}

/// <summary>Gerade Straße nach Osten, x −60…460, z 0, Höhe 10, eine Brücke.</summary>
static RoadEntry Straight(double from, double to, int lanes = 2) => new()
{
    Osm = [1], Highway = "motorway", Type = $"motorway{lanes}", Lanes = lanes, Bridges = [[from, to]],
    Line = [.. Enumerable.Range(0, 105).Select(k => new double[] { -60 + k * 5, 10, 0 })],
};

static void BridgeBodies()
{
    foreach (int lanes in new[] { 2, 3 })
    {
        var input = Land((x, z) => 0); input.Roads = [Straight(200, 230, lanes)];
        var decks = MapWriter.Build(input).Map.MapItems.Values.OfType<Road>().Where(r => r.Right.Terrain.Size == 0).ToList();
        Check(decks.Count == 1 && MathF.Abs(decks[0].Length - 30) < 0.1f, "kurze Brücke nicht in einem Stück");
        var look = Roads.Look.Of(input.RoadTypes, $"motorway{lanes}"); var (l, r) = (decks[0].Left.Railings, decks[0].Right.Railings);
        Check(l.Models[1].Model.ToString() == (lanes == 2 ? "dlc_it_13" : "dlc_it_4") && l.Models[1].Offset == 0 && !l.CenterPartOnly, "Überbau");
        Check(MathF.Abs(l.Models[0].Offset - look.Left - 1) < 0.02f && MathF.Abs(r.Models[0].Offset - 9) < 0.02f, "Lage der Geländer");
    }
    var lang = Land((x, z) => -20); lang.Roads = [Straight(50, 400)];
    var map = MapWriter.Build(lang).Map;
    var parts = map.MapItems.Values.OfType<Road>().Where(r => r.Right.Terrain.Size == 0).OrderBy(r => r.Node.Position.X).ToList();
    Check(parts.Count >= 5 && !parts[0].Left.Railings.CenterPartOnly && !parts[^1].Left.Railings.CenterPartOnly && parts[1..^1].All(r => r.Left.Railings.CenterPartOnly), "Widerlager an den Stößen");
    Check(map.MapItems.Values.OfType<Road>().Where(r => r.Right.Terrain.Size > 0).All(r => r.Left.Railings.Models.All(m => m.Model.ToString() == "")), "Überbau neben der Brücke");
}

static void BridgePassage()
{
    // Gelände auf Fahrbahnhöhe: Der Durchlass entsteht erst durch den unteren Weg
    var input = Land((x, z) => 9.9f); var road = Straight(200, 280);
    road.Crossings = [new() { Kind = "secondary", Half = 5, Points = [[180, 9.9, -90], [180, 3.8, -13], [180, 3.8, 13], [180, 9.9, 90]] }];
    input.Roads = [road];
    var map = MapWriter.Build(input).Map; var g = new Ground(map);
    for (float z = -13; z <= 13; z++)
        for (float x = 176; x <= 184; x++) Check(g.At(new(x, z)) <= 3.9f, $"Durchfahrt bei {x},{z}: {g.At(new(x, z))}");
    for (float x = 142; x <= 218; x++) Check(g.At(new(x, 0)) <= 10 - 1.5f, $"Gelände im Überbau bei {x}");
    Check(g.At(new(180, 100)) is { } far && MathF.Abs(far - 9.9f) < 0.1f, "Gelände außerhalb verändert");

    var hoch = Land((x, z) => 0); var b = Straight(100, 240); b.Crossings = [new() { Kind = "secondary", Half = 5, Points = [[110, 3.8, -50], [110, 3.8, 50]] }];
    hoch.Roads = [b];
    var at = MapWriter.Build(hoch).Map.MapItems.Values.OfType<Sign>().Select(s => s.Node.Position).OrderBy(p => p.X).ToList();
    Check(at.Count == 3 && at.All(p => MathF.Abs(p.X - 110) >= 6.7f && MathF.Abs(p.Z - 1.75f) < 0.05f), $"Stützen: {string.Join(" ", at)}");
    var ends = new List<float> { 40 }; ends.AddRange(at.Select(p => p.X)); ends.Add(180);
    Check(ends.Zip(ends.Skip(1)).All(p => p.Second - p.First <= 45.1f), "Feld zu lang");

    // hohe Brücken beider Richtungen: gemeinsame Achsen, je Fahrbahn eine Stütze, auch wenn die Brücken versetzt enden
    var tal = Land((x, z) => -20); var hin = Straight(80, 380, 3); var her = Straight(0, 1, 3);
    her.Line = [.. Enumerable.Range(0, 105).Select(k => new double[] { 460 - k * 5, 10, -16 })]; her.Bridges = [[170, 410]]; her.Osm = [2];
    tal.Roads = [hin, her];
    var axes = MapWriter.Build(tal).Map.MapItems.Values.OfType<Sign>().GroupBy(s => MathF.Round(s.Node.Position.X)).OrderBy(a => a.Key).ToList();
    Check(axes.Count is >= 4 and <= 5 && axes.All(a => a.Count() <= 2) && axes.Count(a => a.Count() == 2) >= axes.Count - 1, $"Achsen: {string.Join(" ", axes.Select(a => $"{a.Key}×{a.Count()}"))}");
}

static void RoadBelowBridge()
{
    foreach (var (highway, kind, type, edge) in new[] { ("secondary", "country", "ger1", 5.25f), ("service", "narrow", "ger4", 2.4f), ("track", "gravel", "blke27", 2.4f), ("footway", "path", "un11_sw", 1.5f) })
    {
        // untere Straße nach Süden, 6,5 m unter der Brücke und schräg; das Raster liegt auf Höhe der oberen Fahrbahn
        var input = Land((x, z) => 9.9f); var upper = Straight(200, 240);
        var lower = new RoadEntry
        {
            Osm = [7], Highway = highway, Oneway = false, Type = kind,
            Line = [.. Enumerable.Range(0, 61).Select(k => { float z = -150 + 5 * k; return new double[] { 160 + z * 0.4f, 3.5 + 0.08 * Math.Max(0, Math.Abs(z) - 20), z }; })],
        };
        upper.Crossings = [new() { Osm = "w7", Kind = highway, Half = edge + 1.5, Points = lower.Line }];
        input.Roads = [upper, lower];
        var map = MapWriter.Build(input).Map; var g = new Ground(map);
        var parts = map.MapItems.Values.OfType<Road>().Where(r => r.RoadType.ToString() == type).ToList();
        Check(parts.Count > 1 && parts.All(r => r.Right.LeftEdge.ToString() != "" && r.Right.RightEdge.ToString() != ""), $"{type}: Stücke oder Bankett");
        var side = Vector2.Normalize(new Vector2(-1, 0.4f));
        foreach (var q in lower.Line.Skip(4).SkipLast(4))
            for (float s = -edge; s <= edge; s += 0.5f)
            {
                var p = new Vector2((float)q[0], (float)q[2]) + side * s;
                Check(g.At(p) is { } y && y < q[1] + 0.02, $"{type}: Gelände {g.At(p) - q[1]:0.00} m über der Fahrbahn bei {p}");
            }
    }
}

/// <summary>Autobahn auf einem Damm (Höhe 10) über einem Weg nach Süden (um 3,5) mit Tunnel; <paramref name="skew"/>: Meter nach Osten je Meter.</summary>
static IntermediateFile Underpass(string kind, double clear, double cover, double skew)
{
    var input = Land((x, z) => MathF.Abs(z) < 15 ? 10 : 3.5f); var upper = Straight(0, 1); upper.Bridges = [];
    double along = Math.Sqrt(1 + skew * skew); double At(double z) => (z + 150) * along;
    var lower = new RoadEntry
    {
        Osm = [8080030], Highway = kind == "path" ? "path" : "unclassified", Oneway = false, Type = kind, Tunnels = [new() { Osm = 8080030, From = At(-16), To = At(18), Clear = clear, Cover = cover }],
        Line = [.. Enumerable.Range(0, 61).Select(k => { double z = -150 + 5 * k; return new double[] { 180 + z * skew, 3.5 - 0.01 * z, z }; })],
    };
    input.Roads = [upper, lower];
    return input;
}

static IEnumerable<(IntermediateFile Input, string What)> Underpasses() => new[] { ("narrow", 4.7, 0.8, 0.0), ("narrow", 4.7, 0.8, 0.5), ("path", 2.5, 0.5, 0.2) }
    .Select(c => (Underpass(c.Item1, c.Item2, c.Item3, c.Item4), $"{c.Item1} {c.Item4}"));

static void TunnelTerrain()
{
    foreach (var (input, what) in Underpasses())
    {
        var index = new Roads.Index(input.Roads, input.RoadTypes); var tube = index.Tunnels.Tubes.Single();
        index.Tunnels.Measure((x, z) => index.Ground(x, z, input.TerrainGrid!.RawAt(x, z)));
        var map = MapWriter.Build(input).Map; var g = new Ground(map);
        var roads = map.MapItems.Values.OfType<Road>().ToLookup(r => r.RoadType.ToString() == "ger13");
        Check(roads[true].All(r => r.Right.Terrain.Size > 0 && r.Left.Railings.Models.All(m => m.Model.ToString() == "")), $"{what}: obere Straße verändert");
        Check(MathF.Abs(roads[false].Where(r => r.Right.Terrain.Size == 0).Sum(r => r.Length) - (float)(input.Roads[1].Tunnels[0].To - input.Roads[1].Tunnels[0].From)) < 0.1f, $"{what}: Straße in der Röhre");
        foreach (var (p, t) in tube.Axis[1..^1])
            for (float s = -tube.WallLeft; s <= tube.WallRight; s += 0.25f)
            {
                var at = new Vector2(p.X - t.Y * s, p.Z + t.X * s);
                if (tube.Portals.Any(q => q.U(at) < 0.1f)) continue;
                Check(g.All(at).All(y => y < p.Y + 0.02f || y > p.Y + tube.Clear), $"{what}: Gelände in der Röhre bei {at}");
                Check(g.At(at) > p.Y + tube.Cover - 0.2f, $"{what}: Röhre nicht bedeckt bei {at}: {g.At(at) - p.Y}");
            }
        foreach (var q in tube.Portals)
        {
            Check(q.WallLeft > q.Left + 3 && q.WallRight > q.Right + 3 && q.WallLeft <= q.Last(-1) && q.WallRight <= q.Last(1), $"{what}: Wand {q.WallLeft}, {q.WallRight}");
            for (float v = -q.WallLeft - 3; v <= q.WallRight + 3; v += 0.5f)
                foreach (float u in new[] { -5, -3, -1, -0.3f, 0.3f, 1, 3, 5 })
                {
                    float y = g.At(q.At(u, v)) ?? throw new Exception($"{what}: Loch im Gelände {u} m hinter der Wand, {v} m seitlich");
                    if (u < 0 && v > -q.Left && v < q.Right) Check(y < q.Y + 0.15f, $"{what}: Gelände vor der Öffnung {y - q.Y:0.00} m hoch");
                    if (u > 0 && v > -q.Left && v < q.Right) Check(y > q.Y + tube.Cover - 0.15f, $"{what}: Böschung hinter der Öffnung {y - q.Y:0.00} m hoch");
                }
            foreach (var c in g.Triangles)
            {
                var flat = new[] { c.A, c.B, c.C }.Select(p => new Vector2(p.X, p.Z)).ToList();
                if (flat.Min(q.U) < -0.1f && flat.Max(q.U) > 0.1f) Check(flat.Max(q.V) < -q.WallLeft || flat.Min(q.V) > q.WallRight, $"{what}: Gelände läuft durch die Stirnwand bei {c.A}");
            }
        }
    }
}

static void TunnelModel()
{
    // nächste Fläche, die man von p in Richtung d sieht (die Vorderseite liegt im Uhrzeigersinn)
    static float? Hit(ModelFile.Piece m, Vector3 p, Vector3 d)
    {
        float? best = null;
        for (int i = 0; i < m.Triangles.Count; i += 3)
        {
            Vector3 a = m.Vertices[m.Triangles[i]].Position, b = m.Vertices[m.Triangles[i + 1]].Position - a, c = m.Vertices[m.Triangles[i + 2]].Position - a, n = Vector3.Cross(d, c);
            float det = Vector3.Dot(b, n); if (MathF.Abs(det) < 1e-9f) continue;
            var r = p - a; var w = Vector3.Cross(r, b); float u = Vector3.Dot(r, n) / det, v = Vector3.Dot(d, w) / det, s = Vector3.Dot(c, w) / det;
            if (u > -1e-4f && v > -1e-4f && u + v < 1.0001f && s > 0 && !(s > best) && Vector3.Dot(Vector3.Cross(b, c), d) > 0) best = s;
        }
        return best;
    }
    var root = Directory.CreateTempSubdirectory("osm2ets-tunnel").FullName;
    try
    {
        foreach (var (input, what) in Underpasses())
        {
            var (map, result) = MapWriter.Build(input); var g = new Ground(map); var s = result.Tunnels.Single(); var tube = s.Tube;
            var item = map.MapItems.Values.OfType<Model>().Single();
            Check(item.Name == s.Unit && item.Node.Position == s.At && item.Collision && Kdop.ModelBoxes.ContainsKey(item), $"{what}: Modell in der Karte");
            foreach (var m in s.Pieces)
            {
                foreach (var (p, t) in tube.Axis)
                {
                    var eye = p + new Vector3(0, 1.5f, 0) - s.At; var right = new Vector3(-t.Y, 0, t.X);
                    foreach (var (d, far) in new[] { (right, tube.WallRight), (-right, tube.WallLeft), (Vector3.UnitY, tube.Clear - 1.5f) })
                        Check(Hit(m, eye, d) is { } hit && MathF.Abs(hit - far) < 0.05f, $"{what}: {m.Part} nach {d} bei {p}: {Hit(m, eye, d)} statt {far}");
                }
                foreach (var q in tube.Portals)
                {
                    float right = q == tube.Portals[0] ? tube.WallRight : tube.WallLeft, left = q == tube.Portals[0] ? tube.WallLeft : tube.WallRight;
                    for (float v = -q.WallLeft + 0.1f; v < q.WallRight; v += 0.35f)
                        for (float y = MathF.Max(q.Y, g.At(q.At(-0.3f, v))!.Value) + 0.1f; y < g.At(q.At(0.02f, v))!.Value; y += 0.3f)
                        {
                            if (v > -left - 0.1f && v < right + 0.1f && y < q.Y + tube.Clear) continue;       // Öffnung und Gehstreifen
                            var p = q.At(-3, v); var hit = Hit(m, new Vector3(p.X, y, p.Y) - s.At, new(q.In.X, 0, q.In.Y));
                            Check(hit is > 2.5f and < 2.8f, $"{what}: {m.Part}: Lücke in der Stirnwand {v:0.0} m seitlich, {y - q.Y:0.0} m hoch: {hit}");
                        }
                }
            }
            Tunnels.Write(root, result.Tunnels);
            var dir = Path.Combine(root, "model", "osm2ets"); var path = Path.Combine(dir, s.Name);
            Check(Directory.GetFiles(dir).Length == 5 && new FileInfo(Path.Combine(dir, "concrete.dds")).Length == 128 + 4 * (4 * 512 * 512 - 1) / 3, "Dateien");
            var model = TruckLib.Models.Model.Open(path + ".pmd");
            Check(model.Parts.Select(p => p.Name.ToString()).SequenceEqual([ModelFile.Solid, ModelFile.Visible]) && ModelFile.MaterialsOf(File.ReadAllBytes(path + ".pmd"), "default")![1] == "/model/osm2ets/concrete.mat", "Modell");
            Check(File.ReadAllText(Path.Combine(dir, "concrete.mat")).Contains("\"/model/osm2ets/concrete.tobj\"") && Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(dir, "concrete.tobj"))).EndsWith("/model/osm2ets/concrete.dds"), "Material");
            Check(File.ReadAllText(Path.Combine(root, "def", "world", "model.osm2ets.sii")).Contains($"model_def : model.{s.Unit}\n{{\n\tmodel_desc: \"/model/osm2ets/{s.Name}.pmd\""), "Definition");
        }
        Tunnels.Write(root, []);
        Check(!Directory.Exists(Path.Combine(root, "model", "osm2ets")) && !File.Exists(Path.Combine(root, "def", "world", "model.osm2ets.sii")), "Dateien eines früheren Laufs");
    }
    finally { Directory.Delete(root, true); Kdop.Reset(); }
}

static void LandcoverEdges()
{
    // Gelände: Quads 10 × 10 m, der Acker endet bei x = 33 → Spalte 3 rückt von 30 auf 33, die Enden des Stücks bleiben.
    // Straße: Reihe 0 fehlt in den Daten, der Acker beginnt 1,8 m neben dem Fahrbahnrand → trotzdem kein Grasstreifen.
    var map = new Map();
    var t = Terrain.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), TerrainFill.Material(), 40, 40);
    var road = Road.Add(map, new Vector3(0, 0, 200), new Vector3(100, 0, 200), "ger1", 10, 10);
    foreach (var (side, from, sign) in new[] { (t.Left.Terrain, 0, -1f), (t.Right.Terrain, 0, 1f), (road.Left.Terrain, 1, -1f), (road.Right.Terrain, 1, 1f) })
    {
        var q = side.QuadData;
        side.Size = 40; q.Cols = 10; q.Rows = 4;
        q.BrushMaterials = [new Material(Landcover.Default)];
        q.Quads = Enumerable.Range(0, 40).Select(_ => new TerrainQuad()).ToList();
        q.Offsets.Clear();
        float[] at = from == 0 ? [0, 10, 20, 30, 40] : [5, 6, 7, 8, 15];
        for (int i = 0; i <= 10; i++)
            for (int j = from; j <= 4; j++)
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(10 * i, 0, sign * at[j]) });
    }
    Landcover.Apply(map, new Landcover.Index([
        new LandcoverEntry { Osm = "w1", Kind = "farmyard", Outer = [[-5, -60], [33, -60], [33, 60], [-5, 60]] },
        new LandcoverEntry { Osm = "w2", Kind = "farmyard", Outer = [[-5, 206.8], [105, 206.8], [105, 260], [-5, 260]] },
    ]));
    var L = t.Left.Terrain.QuadData;
    Vector3 P(TerrainQuadData q, int i, int j) => q.Offsets.First(o => o.X == i && o.Y == j).Data;
    for (int j = 0; j <= 4; j++) Check(MathF.Abs(P(L, 3, j).X - 33) < 0.1f && P(L, 0, j).X == 0 && P(L, 10, j).X == 100, $"Spalte 3 bei {P(L, 3, j)}");
    Check(L.Quads[2 * 4].MainMaterial != 0 && L.Quads[3 * 4].MainMaterial == 0, "Grenze bei x = 33");
    var R = road.Right.Terrain.QuadData;
    Check(R.Quads.All(q => q.MainMaterial == 0) && R.BrushMaterials[0].Name.ToString() == Landcover.Materials["farmyard"], $"Grundmaterial neben der Straße: {string.Join(",", R.BrushMaterials.Select(m => m.Name))}, Felder {string.Join("", R.Quads.Select(q => (int)q.MainMaterial))}");
    Check(R.Offsets.All(o => o.Y > 0) && road.Left.Terrain.QuadData.Quads.All(q => q.MainMaterial == 0) && road.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString() == Landcover.Default, "Straße links bleibt Gras");
}

static void DivideAtGround()
{
    // gerade Straße über 100 m, rechts ab x = 40 ein Hof, links ab x = 42 ein Acker von 3 m Länge (zu kurz)
    var e = new RoadEntry { Highway = "service", Type = "t", Line = [[0, 0, 0], [50, 0, 0], [100, 0, 0]] };
    var line = new Roads.Line(e, new Dictionary<string, RoadTypeEntry> { ["t"] = new() { Template = "ger1", Left = 3, Right = 3, Rim = 1 } });
    var ground = new Landcover.Index([
        new LandcoverEntry { Osm = "w1", Kind = "farmyard", Outer = [[40, 5], [200, 5], [200, 50], [40, 50]] },
        new LandcoverEntry { Osm = "w2", Kind = "farmland", Outer = [[62, -50], [65, -50], [65, -4], [62, -4]] },
    ]);
    List<float> nodes = [0, 100]; Roads.Divide(line, nodes, ground);
    Check(nodes.Count == 3 && MathF.Abs(nodes[1] - 40) < 0.1f, "geteilt bei " + string.Join(" ", nodes));
    nodes = [0, 43, 100]; Roads.Divide(line, nodes, ground);
    Check(nodes.Count == 3 && MathF.Abs(nodes[1] - 40) < 0.1f, "gerückt: " + string.Join(" ", nodes));
}

static void NodesStayOnLine()
{
    Check(AppContext.TryGetSwitch("System.Runtime.TieredPGO", out bool on) && !on, "TieredPGO ist an");
    var input = Example(); var lines = input.Roads.Select(r => new Roads.Line(r, input.RoadTypes)).ToList();
    for (int round = 0; round < 3000; round++)
        foreach (var l in lines)
            for (int k = 0; k <= 4; k++)
            {
                float at = l.Length * k / 4; var (p, _) = l.Node(at); var q = l.Sample(at).P;
                if (Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z)) > 5) throw new Exception($"Durchlauf {round}: Knoten bei {p} statt {q}");
            }
}

static void SoftEdges()
{
    var input = Land((_, _) => 5); var look = input.RoadTypes["trail"]; float edge = (float)(look.Left + look.Rim);
    RoadEntry Trail(Func<int, double[]> at, int n) => new() { Osm = [1], Highway = "path", Type = "trail", Line = [.. Enumerable.Range(0, n).Select(at)] };
    var (main, side) = (Trail(k => [100 + 5 * k, 5, 0], 13), Trail(k => [130, 5.02, look.Right + 5 * k], 9));
    side.Start = new() { Direction = [0, 0, 1] };
    input.Roads = [main, side];
    var (map, _) = MapWriter.Build(input); int seen = 0;
    foreach (var r in map.MapItems.Values.OfType<Road>())
        foreach (var q in new[] { r.Left.Terrain.QuadData, r.Right.Terrain.QuadData })
            foreach (var v in q.Offsets.Where(v => v.Y == 1))
            {
                var p = r.Node.Position + v.Data; bool across = MathF.Abs(r.Node.Position.Z) < 0.01f && MathF.Abs(r.ForwardNode.Position.Z) < 0.01f;
                float d = across ? MathF.Abs(p.Z) : MathF.Abs(p.X - 130);
                Check(MathF.Abs(d - edge - 1) < 0.02f, $"Rand {d - edge:0.00} m breit bei ({p.X:0.0}, {p.Z:0.0})");
                Check(p.Y < 5.021f, $"über dem Weg bei ({p.X:0.0}, {p.Z:0.0})");
                seen++;
            }
    Check(seen > 20, $"{seen} Punkte");
}

static void ClosedRoads()
{
    var input = Example(); input.Roads[0].Closed = true; input.Junctions[1].Closed = true;
    var (map, result) = MapWriter.Build(input); var (roads, prefabs) = (map.MapItems.Values.OfType<Road>().ToList(), map.MapItems.Values.OfType<Prefab>().ToList());
    int n = roads.Count(r => !r.AiVehicles);
    Check(n > 0 && n < roads.Count && roads.All(r => r.GpsAvoid == !r.AiVehicles), "Straßen");
    Check(prefabs.Count(p => !p.AiVehicles) == 1 && !result.Junctions[1].Placed!.AiVehicles, "Kreuzungen");
    var root = Directory.CreateTempSubdirectory("osm2ets-closed").FullName;
    try { map.Save(root, "closed", true); Check(Map.Open(Path.Combine(root, "closed.mbd")).MapItems.Values.OfType<Road>().Count(r => !r.AiVehicles) == n, "nach dem Laden"); }
    finally { Directory.Delete(root, true); }
}

static void JunctionsInMap()
{
    var input = Example(); var (map, result) = MapWriter.Build(input); var sites = result.Junctions;
    static bool Near(Vector3 a, Vector3 b, float tol = 0.012f) => Vector3.Distance(a, b) < tol;
    void Nodes(Map m, string when)
    {
        foreach (var s in sites)
        {
            // so stellt das Spiel ein Prefab auf: Ursprung der Karte · Kehrwert der Richtung des Ursprungs in der Beschreibung
            var pf = (Prefab)m.MapItems[s.Placed!.Uid]; var d = Junctions.Descriptor(s); var o = d.Nodes[s.Entry.Origin];
            var turn = pf.Nodes[0].Rotation * Quaternion.Inverse(MathEx.GetNodeRotation(o.Direction));
            for (int i = 0; i < d.Nodes.Count; i++)
            {
                var n = pf.Nodes[s.Index(i)]; var at = s.World(new((float)s.Entry.Nodes[i].Position[0], (float)s.Entry.Nodes[i].Position[1], (float)s.Entry.Nodes[i].Position[2]));
                Check(Near(pf.Nodes[0].Position + Vector3.Transform(d.Nodes[i].Position - o.Position, turn), n.Position) && Near(at, n.Position), $"{when}: {s.Unit} Knoten {i} liegt falsch");
                var into = new Vector3((float)s.Entry.Nodes[i].Direction[0], (float)s.Entry.Nodes[i].Direction[1], (float)s.Entry.Nodes[i].Direction[2]);
                var ahead = Vector3.Transform(-Vector3.UnitZ, n.Rotation);
                // Straßen, die hier beginnen, schauen hinaus, alle anderen Knoten in die Kreuzung
                bool starts = n.ForwardItem is Road, origin = i == s.Entry.Origin;
                Check(MathF.Abs(Vector3.Dot(ahead, starts ? -into : into) - 1) < 1e-3f || n.ForwardItem is Prefab other && other != pf, $"{when}: {s.Unit} Knoten {i} schaut falsch");
                if (origin) Check(n.IsRed && n.ForwardItem == pf && n.BackwardItem is Road or Prefab, $"{when}: {s.Unit} hängt an keiner Straße");
                else Check(starts ? n.IsRed && n.BackwardItem == pf : n.ForwardItem == pf ? n.BackwardItem is Road or Prefab : n.BackwardItem == pf, $"{when}: {s.Unit} Knoten {i}");
                Check(n.Parent.Nodes.Values.Count(q => Near(q.Position, n.Position)) == 1, $"{when}: zweiter Knoten an der Mündung {i} von {s.Unit}");
            }
        }
    }
    Check(sites.Count == 6 && map.MapItems.Values.OfType<Prefab>().Count() == 6, $"{sites.Count} Kreuzungen");
    Nodes(map, "gebaut");
    Check(map.Nodes.Values.Count(n => n is { ForwardItem: Prefab, BackwardItem: Prefab }) == input.Junctions.Sum(j => j.Nodes.Count(n => n.Direct is not null)) / 2, "zwei Kreuzungen hängen nicht direkt aneinander");
    Check(map.Nodes.Values.Count(n => n.ForwardItem is Prefab && n.BackwardItem is Road || n.ForwardItem is Road && n.BackwardItem is Prefab) == input.Roads.Sum(r => (r.Start is null ? 0 : 1) + (r.End is null ? 0 : 1)), "Straße ohne Anschluss");
    Kdop.Apply(map);
    foreach (var s in sites)
        Check(Kdop.Get(s.Placed!) is { } k && s.Entry.Rim.All(p => p[0] > k.Minimums[0] && p[0] < k.Maximums[0] && p[2] > k.Minimums[2] && p[2] < k.Maximums[2]), $"{s.Unit}: Begrenzungskörper zu klein");
    var dir = Directory.CreateTempSubdirectory("osm2ets-kreuzungen").FullName;
    try
    {
        int lit = sites.Count(s => s.Entry.Lights.Count > 0);
        map.Save(dir, "test", true); var loaded = Map.Open(Path.Combine(dir, "test.mbd"));
        Nodes(loaded, "geladen");
        Check(lit == 1 && loaded.MapItems.Values.OfType<Prefab>().Count(Signals.On) == lit, "Ampeln nach dem Laden nicht eingeschaltet");
    }
    finally { Directory.Delete(dir, true); Kdop.Reset(); }
}

static void JunctionTerrain()
{
    var input = Example(); var (map, result) = MapWriter.Build(input); var g = new Ground(map, result.Junctions);
    var index = new Roads.Index(input.Roads, input.RoadTypes, input.Junctions);
    int folded = 0;
    foreach (var s in result.Junctions)
        for (int i = 0; i < s.Entry.Nodes.Count; i++)
        {
            var q = s.Placed!.PrefabNodes[i].Terrain.QuadData; var at = q.Offsets.ToDictionary(o => ((int)o.X, (int)o.Y), o => o.Data);
            for (int x = 0; x < q.Cols; x++)
                for (int y = 1; y < q.Rows; y++)
                    foreach (var (a, b, c) in new[] { (at[(x, y)], at[(x + 1, y)], at[(x + 1, y + 1)]), (at[(x, y)], at[(x + 1, y + 1)], at[(x, y + 1)]) })
                        if ((b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X) < -2e-3f) folded++;
        }
    Check(folded == 0, $"{folded} umgeklappte Dreiecke in den Geländestreifen");
    foreach (var s in result.Junctions)
    {
        foreach (string name in Junctions.Surfaces)
            if (s.Entry.Meshes.TryGetValue(name, out var m))
                for (int i = 0; i < m.Triangles.Length; i += 3)
                {
                    var c = m.Triangles.Skip(i).Take(3).Aggregate(Vector3.Zero, (a, k) => a + new Vector3(m.Vertices[k * m.Stride], m.Vertices[k * m.Stride + 1], m.Vertices[k * m.Stride + 2])) / 3;
                    var p = s.World(c);
                    Check(g.At(new(p.X, p.Z)) is not { } y || y < p.Y + 0.03f, $"{s.Unit}: Gelände {g.At(new(p.X, p.Z)) - p.Y:0.00} m über der Fläche bei {p}");
                }
        var rim = s.Entry.Rim.Select(p => new Vector3((float)p[0], (float)p[1], (float)p[2])).ToList();
        for (int i = 0; i < rim.Count; i++)
        {
            Vector3 a = rim[i], b = rim[(i + 1) % rim.Count], mid = (a + b) / 2; var d = Vector2.Normalize(new(b.X - a.X, b.Z - a.Z)); var n = new Vector2(d.Y, -d.X);
            foreach (float far in new[] { 0.1f, 1, 3, 6, 12 })
            {
                var p = new Vector2(mid.X, mid.Z) + n * far;
                if (index.Distance(p) < 0.05f) continue;                                 // auf einer Straße oder einer anderen Kreuzung
                Check(g.At(p) is { } y && (far > 0.1f || MathF.Abs(y - mid.Y) < 0.1f), $"{s.Unit}: Gelände {far} m neben dem Rand bei {p}: {g.At(p)} statt {mid.Y}");
            }
        }
    }
}

static void SpansOfPrefabs()
{
    var input = IntermediateFile.Load(Path.Combine(AppContext.BaseDirectory, "bruecken.json")); var (map, result) = MapWriter.Build(input); var g = new Ground(map, result.Junctions);
    var ghosts = input.Roads.Where(r => r.Ghost).OrderBy(r => r.Type).ToList();
    Check(ghosts.Count == 2 && map.MapItems.Values.OfType<Road>().All(r => r.RoadType.ToString() == "ger1"), "Hilfslinien stehen als Straße in der Karte");
    Check(map.MapItems.Values.OfType<Prefab>().Count() == input.Junctions.Count && result.Tunnels.Count == 1 && result.Decks.Count == 2, $"{result.Decks.Count} Brückenteile, {result.Tunnels.Count} Tunnel");
    Check(map.MapItems.Values.OfType<Sign>().Count() == 2, $"{map.MapItems.Values.OfType<Sign>().Count()} Stützen");
    // Überbau: unter der ganzen Brücke kein Gelände in ihm, Kappen neben der Fahrbahn, Unterseite geschlossen
    var (type, line) = (input.RoadTypes["one_3"], ghosts[0].Line); double x0 = line[0][0], x1 = line[^1][0];
    for (float x = (float)x0 + 1.5f; x < x1 - 1.5f; x++)
        for (float z = -80 - (float)type.Left; z <= -80 + (float)type.Right; z++) Check(g.At(new(x, z)) < 10 - Decks.Thick, $"Gelände im Überbau bei {x}, {z}: {g.At(new(x, z))}");
    var all = result.Decks.SelectMany(s => s.Pieces.Single(p => p.Part == ModelFile.Visible).Vertices.Select(v => v.Position + s.At)).ToList();
    Check(MathF.Abs(all.Min(p => p.X) - (float)x0) < 0.05f && MathF.Abs(all.Max(p => p.X) - (float)x1) < 0.05f, "Länge des Überbaus");
    Check(MathF.Abs(all.Min(p => p.Z) + 80 + (float)type.Left + Decks.Cap) < 0.02f && MathF.Abs(all.Max(p => p.Z) + 80 - (float)type.Right - Decks.Cap) < 0.02f, "Breite des Überbaus");
    foreach (var s in result.Decks)
        foreach (var p in s.Pieces)
            for (int i = 0; i < p.Triangles.Count; i += 3)
            {
                var (a, b, c) = (p.Vertices[p.Triangles[i]], p.Vertices[p.Triangles[i + 1]], p.Vertices[p.Triangles[i + 2]]);
                Check(Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal) <= 1e-6f, "Fläche zeigt nach innen");
            }
    // Röhre: frei und so breit wie die Fahrbahn
    var tube = result.Tunnels[0].Tube; var road = input.RoadTypes["two_4"];
    Check(tube.WallLeft > road.Left && tube.WallRight > road.Right, "Röhre zu schmal");
    foreach (var (p, t) in tube.Axis[1..^1])
        for (float s = -tube.WallLeft; s <= tube.WallRight; s += 0.5f)
            Check(g.All(new(p.X - t.Y * s, p.Z + t.X * s)).All(y => y < p.Y + 0.02f || y > p.Y + tube.Clear), $"Gelände in der Röhre {s} m neben der Mitte");
    // neben der Fahrbahn vor Brücke und Tunnel schließt das Gelände an
    foreach (var (z, at, t) in new[] { (-80f, (float)x0 - 2, type), (80f, tube.Axis[0].P.X - 4, road) })
        foreach (float e in new[] { -(float)t.Left - 1.1f, (float)t.Right + 1.1f }) Check(MathF.Abs(g.At(new(at, z + e))!.Value - 10) < 0.3f, $"Gelände neben der Fahrbahn bei {at}, {z + e}: {g.At(new(at, z + e))}");
    // ganz aus Prefabs: Ein Ursprung liegt am freien Ende und hängt an nichts, davor schließt das Gelände an
    var free = result.Junctions.Where(s => s.Entry.Nodes[s.Entry.Origin].Free).ToList();
    Check(free.Count == 1 && free[0].Placed!.Nodes[0] is { IsRed: true, BackwardItem: null } n && n.ForwardItem == free[0].Placed, "freies Ende");
    foreach (float x in new[] { -161f, -162.5f, -165, -59, -57.5f, -55 })
        for (float z = -9; z <= 13; z++) Check(g.At(new(x, z)) is { } y && MathF.Abs(y - 10) < 0.25f, $"Gelände vor dem freien Ende bei {x}, {z}: {g.At(new(x, z))}");
}

static void LightPhases()
{
    for (int p = 0; p < 4; p++)
    {
        var (cycle, ahead, left) = Signals.Plan(p);
        var green = new List<(int From, int To)> { (ahead[0], ahead[0] + 15), (ahead[1], ahead[1] + 15) };
        if ((p & 1) != 0) green.Add((left[0], left[0] + 10));
        if ((p & 2) != 0) green.Add((left[1], left[1] + 10));
        green.Sort();
        for (int i = 0; i < green.Count; i++)
            Check((i + 1 < green.Count ? green[i + 1].From : green[0].From + cycle) - green[i].To >= 6, $"Profil {p}: zu wenig Abstand nach {green[i]}");
    }
    JunctionEntry Lit(params int[] ids) => new() { Lights = [.. ids.Select(i => new LightEntry { Id = i })] };
    Check(Signals.Profile(Lit(0, 1)) == "o2_2ph" && Signals.Profile(Lit(4, 6, 1)) == "o2_ml" && Signals.Profile(Lit(5, 7, 0)) == "o2_cl" && Signals.Profile(Lit(4, 5)) == "o2_mcl", "Profil");
    var text = Signals.ProfileText();
    // „cycle“ läuft vor: 39 s nach Beginn des Umlaufs grün heißt 60 − 39 = 21
    Check(text.Split("tr_sem_prof.").Length == 5 && text.Contains("interval[4]: (10.0, 2.0, 46.0, 2.0)") && text.Contains("cycle[6]: 21.0") && text.Contains("cycle[4]: 39.0"), "Profiltext");
}

static void WiderForSidewalks()
{
    var path = Path.Combine(AppContext.BaseDirectory, "bruecken.json"); var input = IntermediateFile.Load(path);
    foreach (var r in input.Roads.Where(r => r.Ghost)) r.Beside = [0, 3];
    var (plain, wide) = (MapWriter.Build(IntermediateFile.Load(path)).Result, MapWriter.Build(input).Result);
    float Width(MapWriter.WriteResult w) { var z = w.Decks.SelectMany(s => s.Pieces.SelectMany(p => p.Vertices).Select(v => v.Position.Z + s.At.Z)).ToList(); return z.Max() - z.Min(); }
    Check(MathF.Abs(Width(wide) - Width(plain) - 3) < 0.05f, $"Überbau {Width(plain)} → {Width(wide)} m");
    var (a, b) = (plain.Tunnels[0].Tube, wide.Tunnels[0].Tube);
    Check(MathF.Abs(b.WallRight - a.WallRight - 3) < 0.01f && b.WallLeft == a.WallLeft, "Breite der Röhre");
}

/// <summary>Kann das Spiel die Datei lesen? Ein einziger falscher Wert, und es verwirft alle Einträge.</summary>
static void CheckDefinition(string file)
{
    var lines = File.ReadAllText(file).Split('\n');
    var value = new System.Text.RegularExpressions.Regex(@"^\t\w+(\[\d*\])?: (""[^""]*""|[a-z0-9_.]+|-?[\d.]+|\([-\d., ]+\))$");
    var unit = new System.Text.RegularExpressions.Regex(@"^\w+ : [a-z_]+(\.[a-z0-9_]{1,12}){1,2}$");
    int depth = 0;
    Check(lines[0] == "SiiNunit", $"{file}: Kopf");
    foreach (var line in lines.Skip(1))
    {
        if (line == "{") depth++;
        else if (line == "}") depth--;
        else Check(line.Trim() == "" || line.StartsWith('#') || (depth == 2 ? value : unit).IsMatch(line), $"{Path.GetFileName(file)}: {line}");
    }
    Check(depth == 0, $"{file}: Klammern");
}

static void JunctionFiles()
{
    var sites = Example().Junctions.Select(j => new Junctions.Site(j)).ToList(); var m = Materials.BuiltIn;
    var root = Directory.CreateTempSubdirectory("osm2ets-modelle").FullName; var dir = Path.Combine(root, "prefab2", "osm2ets");
    try
    {
        Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "alt.pmd"), "");
        Junctions.Write(root, sites, m);
        Check(Directory.GetFiles(dir).Length == 3 * sites.Count && !File.Exists(Path.Combine(dir, "alt.pmd")), "Dateien");
        var def = File.ReadAllText(Path.Combine(root, "def", "world", "prefab.osm2ets.sii"));
        foreach (var file in Directory.GetFiles(Path.Combine(root, "def", "world"))) CheckDefinition(file);
        // jedes genannte Ampelprofil gibt es, und es ist das der Kreuzung
        var profiles = File.ReadAllText(Path.Combine(root, Signals.ProfileFile));
        var named = System.Text.RegularExpressions.Regex.Matches(def, @"semaphore_profile\[\]: (.*)").Select(q => q.Groups[1].Value).ToList();
        Check(named.Count == sites.Count(s => s.Entry.Lights.Count > 0) && named.All(n => profiles.Contains($"tr_sem_prof.{n}\n")) &&
              named.SequenceEqual(sites.Where(s => s.Entry.Lights.Count > 0).Select(s => Signals.Profile(s.Entry).ToString())), $"Ampelprofile: {string.Join(", ", named)}");
        foreach (var s in sites)
        {
            string path = Path.Combine(dir, s.Entry.Name);
            Check(def.Contains($"prefab_model : prefab.o2_{s.Entry.Name}\n") && def.Contains($"\"/prefab2/osm2ets/{s.Entry.Name}.ppd\""), "Definition");
            var pieces = Junctions.Model(s, m); var model = TruckLib.Models.Model.Open(path + ".pmd");
            Check(model.Parts[0].Name.ToString() == ModelFile.Solid && model.Parts.Select(p => p.Name.ToString()).Distinct().Count() == model.Parts.Count && model.Parts.Sum(p => p.Pieces.Count) == pieces.Count, "Teile des Modells");
            Check(ModelFile.MaterialsOf(File.ReadAllBytes(path + ".pmd"), "default")!.SequenceEqual(pieces.Select(p => p.Material)) && ModelFile.MaterialsOf(File.ReadAllBytes(path + ".pmd"), "ger_1") is null, "Materialien");
            // das Bankett liegt genau in den Teilen tran_<Knoten>, an deren Knoten Gelände anschließt
            Check(pieces.All(p => (p.Material == m.Shoulder || p.Material == m.EarthShoulder) == p.Part.StartsWith("tran_") || p.Part == ModelFile.Solid) &&
                  pieces.Where(p => p.Part.StartsWith("tran_")).All(p => s.Entry.Nodes[int.Parse(p.Part.Split('_')[1])].Terrain.Count > 1), "Teile des Banketts");
            foreach (var (want, got) in pieces.Zip(model.Parts.SelectMany(p => p.Pieces)))
                Check(got.Vertices.Count == want.Vertices.Count && got.Triangles.Count * 3 == want.Triangles.Count && got.Vertices.Zip(want.Vertices).All(v => v.First.Position == v.Second.Position && v.First.Normal == v.Second.Normal) &&
                      want.Vertices.All(v => MathF.Abs(v.Normal.Length() - 1) < 1e-3f), $"Netz {want.Material}");
            // gespeicherte Beschreibung: Ursprung in der Mitte mit Blick nach −z, Kurven in beiden Richtungen verkettet
            var d = TruckLib.Models.Ppd.PrefabDescriptor.Open(path + ".ppd"); var e = s.Entry;
            Check(d.Nodes.Count == e.Nodes.Count && d.Nodes[e.Origin].Position == Vector3.Zero && d.Nodes[e.Origin].Direction == -Vector3.UnitZ, "Ursprung");
            Check(d.NavCurves.Count == e.Curves.Count && d.NavCurves.Select((c, i) => (c, i)).All(c => c.c.NextLines.All(k => d.NavCurves[k].PreviousLines.Contains(c.i) && Vector3.Distance(d.NavCurves[k].StartPosition, c.c.EndPosition) < 0.01f)), "Fahrlinien");
            Check(d.NavNodes.Count == e.NavNodes.Count && d.Intersections.Count == e.Conflicts.Count && d.MapPoints.Count == e.MapPoints.Count, "Navigation");
            Check(d.NavCurves.Zip(e.Curves).All(c => c.First.SemaphoreId == (c.Second.Light ?? -1)) && d.Semaphores.Count == e.Lights.Count && def.Contains($"{s.Entry.Name}.ppd\"\n\tcategory: \"osm2ets\"\n\tuse_semaphores: true") == e.Lights.Count > 0
                  && d.Semaphores.Zip(e.Lights).All(q => q.First.SemaphoreId == q.Second.Id && Vector3.Distance(s.At + Vector3.Transform(q.First.Position, s.Turn), s.World(new((float)q.Second.Position[0], (float)q.Second.Position[1], (float)q.Second.Position[2]))) < 0.01f
                  && Vector3.Distance(Vector3.Transform(Vector3.Transform(-Vector3.UnitZ, q.First.Rotation), s.Turn), new((float)q.Second.Direction[0], (float)q.Second.Direction[1], (float)q.Second.Direction[2])) < 0.05f), "Ampeln");
            Check(d.Nodes.Zip(e.Nodes).All(n => n.First.TerrainPoints[0].Count == n.Second.Terrain.Count), "Geländekante");
        }
        Check(sites.Sum(s => s.Entry.Lights.Count) > 2 && File.ReadAllText(Path.Combine(root, Signals.ProfileFile)).Contains("tr_sem_prof.o2_2ph") && File.Exists(Path.Combine(root, Signals.ModelFile)), "Profil der Ampeln");
        Check(sites.Any(s => s.Entry.Meshes.ContainsKey("walk") && Junctions.Model(s, m).Count(p => p.Material == m.Walk) > 1 && Junctions.Model(s, m).Any(p => p.Material == m.Gutter)), "Gehweg");
        // Die Materialien des Spiels stehen in den Modellen der Straßenvorlagen; fehlt eins, gelten die eingebauten
        byte[] Template(params string[] names)
        {
            var pmd = ModelFile.Pmd([.. names.Select(n => new ModelFile.Piece(ModelFile.Visible, n, 1))]);
            BitConverter.TryWriteBytes(pmd.AsSpan(64), ((Token)"ger_1").Value); return pmd;
        }
        byte[] Game(string p) => p.Contains("sidewalk") ? Template("walk", "gutter") : p.Contains("field_t_sh") ? Template("net", "x", "soil") : p.Contains("minim_dirt") ? Template("net", "mud") : p.Contains("shoulder") ? Template("net", "edge", "verge") : p.Contains("ger_road") ? Template("line", "asphalt") : Template("0", "1", "2", "3", "gravel", "fringe");
        Check(Materials.Find(Game) == new Materials("asphalt", "line", "verge", "edge", "gravel", "fringe", "net", "mud", "soil", "3", "walk", "gutter"), "Materialien des Spiels");
        Check(Materials.Find(p => p.Contains("shoulder") ? null : Game(p)) is null && Materials.Find(_ => Template("nur", "zwei")) is null, "fehlendes Modell nicht bemerkt");
        Junctions.Write(root, [], m);
        Check(!Directory.Exists(dir) && !File.Exists(Path.Combine(root, "def", "world", "prefab.osm2ets.sii")) && !File.Exists(Path.Combine(root, Signals.ProfileFile)), "Dateien eines früheren Laufs");
    }
    finally { Directory.Delete(root, true); }
}

static void ForestWalls()
{
    // Nadelwald x 0…400, z −150…150 mit Lichtung x 50…100, z −50…0: Waldwände an allen Rändern, Reihen 1,5 … 18,5 m innerhalb,
    // vorn Unterholz, dahinter Fichte/Tanne; das Innere bleibt leer.
    var input = Land();
    input.Forests.Add(new ForestEntry
    {
        Osm = "w1", Leaf = "needleleaved",
        Outer = [[0, -150], [400, -150], [400, 150], [0, 150]],
        Inner = [[[50, -50], [100, -50], [100, 0], [50, 0]]],
    });
    var (map, result) = MapWriter.Build(input);
    var nodes = CurveNodes(map);
    float Edge(Vector2 p) => new[] { p.X, 400 - p.X, p.Y + 150, 150 - p.Y }.Min();
    float Hole(Vector2 p) => MathF.Max(MathF.Max(50 - p.X, p.X - 100), MathF.Max(-50 - p.Y, p.Y));
    Check(nodes.Count > 0 && nodes.All(n => Edge(n.P) >= 0.5f), "keine Waldwand oder Knoten außerhalb des Waldes");
    Check(nodes.All(n => MathF.Min(Edge(n.P), Hole(n.P) > 0 ? Hole(n.P) : 99) <= Forests.RowOffsets[^1] + 0.6f), "Bäume im Waldinneren");
    foreach (var (name, on) in new (string, Func<Vector2, bool>)[] { ("West", p => p.X < 5), ("Ost", p => p.X > 395), ("Nord", p => p.Y < -145), ("Süd", p => p.Y > 145) })
        Check(nodes.Any(n => on(n.P) && n.Model == Forests.Undergrowth.Model), $"kein Unterholz am Rand {name}");
    Check(nodes.Any(n => n.Model == "3l02v") && nodes.Any(n => n.Model == "3l00j"), "keine Fichten/Tannen");
    Check(nodes.Any(n => Hole(n.P) > 0 && Hole(n.P) < 20), "keine Wand an der Lichtung");
    Check(result.Infos.Any(w => w.Contains("Wälder: 1 Flächen")), "Info-Zeile fehlt");
}

static void TreeRowAsCurve()
{
    // Kurvenkette in einem Bogen um ein Hindernis: Stücke kürzen nicht darüber ab
    var arc = Enumerable.Range(0, 19).Select(i => new Vector2(40 * MathF.Cos(i * MathF.PI / 18), 40 * MathF.Sin(i * MathF.PI / 18))).ToList();
    bool Clear(Vector2 a, Vector2 b) => Enumerable.Range(0, 21).All(i => Vector2.Lerp(a, b, i / 20f).Length() > 39);
    var ma = new Map(); int plain = Forests.Chain(ma, arc, Forests.Undergrowth, "a", (x, z) => 0); var mb = new Map(); int kept = Forests.Chain(mb, arc, Forests.Undergrowth, "b", (x, z) => 0, Clear);
    static bool All(Map m, Func<Vector2, Vector2, bool> f) => m.MapItems.Values.OfType<Curve>().All(c => f(new(c.Node.Position.X, c.Node.Position.Z), new(c.ForwardNode.Position.X, c.ForwardNode.Position.Z)));
    Check(!All(ma, Clear) && All(mb, Clear) && kept >= plain && kept < 18, $"Bogen: {plain} bzw. {kept} Stücke");
    // Knick in einer langen Reihe: Auch der Bogen nach den Knotenrichtungen bleibt an der Reihe
    var bend = Enumerable.Range(0, 11).Select(i => new Vector2(5 * i, 0)).Concat(Enumerable.Range(1, 10).Select(i => new Vector2(50 + 2.5f * i, 4.33f * i))).ToList();
    var mc = new Map(); Forests.Chain(mc, bend, Forests.Undergrowth, "c", (x, z) => 0);
    foreach (var c in mc.MapItems.Values.OfType<Curve>())
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f, t2 = t * t, t3 = t2 * t; Vector3 pa = c.Node.Position, pb = c.ForwardNode.Position; float len = Vector3.Distance(pa, pb);
            Vector3 F(INode n) => Vector3.Transform(-Vector3.UnitZ, n.Rotation) * len;
            var q = (2 * t3 - 3 * t2 + 1) * pa + (t3 - 2 * t2 + t) * F(c.Node) + (3 * t2 - 2 * t3) * pb + (t3 - t2) * F(c.ForwardNode);
            var w = new Vector2(q.X, q.Z) - new Vector2(50, 0); float off = MathF.Min(w.X <= 0 ? MathF.Abs(w.Y) : w.Length(), Vector2.Dot(w, new(0.5f, 0.866f)) >= 0 ? MathF.Abs(w.X * 0.866f - w.Y * 0.5f) : w.Length());
            Check(off < Forests.MaxBulge + 0.1f, $"Knick: Bogen {off:0.0} m neben der Reihe bei {q}");
        }
    // Laubbaum-Reihe quer über einen Bach: eine Reihe Buchen, am Wasser unterbrochen
    var input = Land();
    input.Waterways.Add(new WaterwayEntry { Osm = "1", Kind = "river", Width = 8, Points = [[200, 180], [200, -180]] });
    input.TreeRows.Add(new TreeRowEntry { Osm = "w3", Leaf = "broadleaved", Points = [[100, 0], [300, 0]] });
    var (map, _) = MapWriter.Build(input);
    var nodes = CurveNodes(map);
    Check(nodes.Count >= 4 && nodes.All(n => n.Model == Forests.TreeRow["broadleaved"].Model && MathF.Abs(n.P.Y) < 0.01f), "Baumreihe");
    Check(nodes.Any(n => n.P.X < 200) && nodes.Any(n => n.P.X > 200) && nodes.All(n => MathF.Abs(n.P.X - 200) >= 5.9f), "Bach nicht frei");
}

static void SingleTrees()
{
    // Eiche (genus), Tanne (needleleaved), toter Baum (leafless), 20-m-Laubbaum (Höhe → Eichenmodell, skaliert), Laubbaum ohne
    // Angaben (Buche oder Eiche, ±15 %), Baum im Wasser 3 m vor dem Ufer (verschoben), Baum außerhalb des Geländes
    var input = Land();
    input.Water.Add(new WaterEntry { Osm = "w1", Kind = "lake", Outer = [[0, 50], [80, 50], [80, 130], [0, 130]] });
    input.Trees.AddRange([
        new TreeEntry { Osm = "n1", Leaf = "broadleaved", Genus = "Quercus", Pos = [100, 0] },
        new TreeEntry { Osm = "n2", Leaf = "needleleaved", Pos = [120, 0] },
        new TreeEntry { Osm = "n3", Leaf = "leafless", Pos = [140, 0], Height = 8 },
        new TreeEntry { Osm = "n4", Leaf = "broadleaved", Pos = [160, 0], Height = 20 },
        new TreeEntry { Osm = "n5", Leaf = "broadleaved", Pos = [180, 0] },
        new TreeEntry { Osm = "n6", Leaf = "broadleaved", Genus = "Fagus", Pos = [40, 53] },
        new TreeEntry { Osm = "n7", Leaf = "broadleaved", Pos = [2000, 0] },
    ]);
    var (map, result) = MapWriter.Build(input);
    var all = map.MapItems.Values.OfType<Model>().ToList(); var models = all.Where(m => m.Node.Position.Z == 0).ToDictionary(m => (int)MathF.Round(m.Node.Position.X));
    Check(all.Count == 6 && models.Count == 5, $"{all.Count} Bäume");
    var moved = all.Single(m => m.Node.Position.Z != 0);
    Check(moved.Name.ToString() == "1036" && moved.Node.Position.Z is <= 49.1f and > 45, $"verschobener Baum {moved.Node.Position} {moved.Name}");
    Check(models[100].Name.ToString() == "122" && models[120].Name.ToString() == "ibe_1u25" && models[140].Name.ToString() == "shr_1z870", "Modellwahl");
    Check(models[160].Name.ToString() == "122" && MathF.Abs(models[160].Scale.Y - 20 / 19.58f) < 0.01f, $"20-m-Baum: {models[160].Name} {models[160].Scale}");
    Check(models[180].Name.ToString() is "122" or "1036" && models[180].Scale.X is >= 0.85f and <= 1.15f, "Laubbaum ohne Angaben");
    Check(all.All(m => m.Look.ToString() == "default" && m.Variant.ToString() == "default" && m.Scale.X == m.Scale.Z), "Look/Variante/Maßstab");
    Check(models.All(m => MathF.Abs(m.Value.Node.Position.Y - LandHeight(m.Key, 0)) < 0.02f), "nicht auf dem Gelände");
    Check(result.Infos.Any(w => w.Contains("Einzelbäume: 6 von 7 gesetzt (1 ans Ufer geschoben)")), "Info-Zeile");
}

static void OrchardTrees()
{
    // Obstwiese x 20…120, z 20…80, Längsseite 0°: Reihen in x-Richtung, 100 m / 10 m = 10 Bäume je Reihe, 60 m / 12 m = 5 Reihen (z 26 … 74)
    var input = Land();
    input.Landcover.Add(new LandcoverEntry { Osm = "w1", Kind = "orchard", Outer = [[20, 20], [120, 20], [120, 80], [20, 80]], Angle = 0 });
    var (map, result) = MapWriter.Build(input);
    var apples = map.MapItems.Values.OfType<Model>().Where(m => m.Name.ToString() is "dlc_fr_314" or "dlc_fr_315").ToList();
    Check(apples.Count is >= 45 and <= 50, $"{apples.Count} Apfelbäume");
    Check(apples.All(m => m.Node.Position.X is >= 22 and <= 118 && m.Node.Position.Z is >= 22 and <= 78), "außerhalb der Obstwiese oder am Rand");
    Check(apples.Select(m => m.Name.ToString()).Distinct().Count() == 2, "nicht beide Apfelbäume");
    Check(apples.All(m =>
    {
        float r = ((m.Node.Position.Z - 26) % Forests.OrchardRowGap + Forests.OrchardRowGap) % Forests.OrchardRowGap;
        return r <= Forests.OrchardJitter + 0.01f || r >= Forests.OrchardRowGap - Forests.OrchardJitter - 0.01f;
    }), "nicht in Reihen");
    Check(result.Infos.Any(w => w.Contains("Obstwiesen: 1 von 1 mit")), "Info-Zeile");
    // Obstbäume vertreten keine anderen Laubbäume; Gattung Malus → Apfelbaum
    Check(Forests.PickTree(new TreeEntry { Osm = "n1", Leaf = "broadleaved", Height = 6 }).Model.Token is "1036" or "122", "6-m-Laubbaum ohne Gattung als Apfelbaum");
    Check(Forests.PickTree(new TreeEntry { Osm = "n2", Leaf = "broadleaved", Genus = "Malus" }).Model.Token is "dlc_fr_314" or "dlc_fr_315", "Malus kein Apfelbaum");
}

static void KdopBounds()
{
    // Begrenzungskörper: Box um Knoten/Gelände, Diagonalen aus den Ecken der Box (wie der Editor), gedrehtes Modell
    // mit seiner Modellbox; überstehen Speichern und Laden
    var map = new Map();
    var strip = Terrain.Add(map, new Vector3(100, 50, 200), new Vector3(140, 52, 200), TerrainFill.Material(), 0, 20);
    var model = Model.Add(map, new Vector3(500, 10, -300), "test_model", "default", "default");
    model.Node.Rotation = Quaternion.CreateFromYawPitchRoll(MathF.PI / 2, 0, 0);   // 90° um die Hochachse
    Kdop.Reset();
    Kdop.ModelBoxes[model] = (new Vector3(-10, 0, -2), new Vector3(10, 6, 2));      // 20 m lang in x, 4 m in z
    Check(Kdop.Available, "kein Zugriff auf die Begrenzungskörper");
    int n = Kdop.Apply(map);
    Check(n == map.MapItems.Count, $"{n} von {map.MapItems.Count} gesetzt");
    var k = Kdop.Get(strip)!;
    Check(k.Minimums[0] <= 100 && k.Maximums[0] >= 140 && k.Maximums[2] >= 220, "Gelände: Spanne zu klein");
    Check(k.Minimums[1] <= 50 - 30 && k.Maximums[1] >= 52 + 30, "Gelände: Höhen zu knapp");
    Check(MathF.Abs(k.Minimums[3] - (k.Minimums[0] + k.Minimums[2]) / 2) < 1e-3f && MathF.Abs(k.Maximums[4] - (k.Maximums[0] - k.Minimums[2]) / 2) < 1e-3f,
          "Diagonalen nicht aus der Box");
    var km = Kdop.Get(model)!;
    float wx = km.Maximums[0] - km.Minimums[0], wz = km.Maximums[2] - km.Minimums[2];
    Check(wx < 8 && wz > 20 && wz < 24, $"gedrehtes Modell: Box {wx:0.0} × {wz:0.0} m (erwartet ≈ 6 × 22)");
    Check(km.Minimums[1] <= 9 && km.Maximums[1] >= 16, "Modell: Höhe nicht enthalten");
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-kdop-" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir, "kdop", true);
        var re = Map.Open(Path.Combine(dir, "kdop.mbd"));
        var k2 = Kdop.Get(re.MapItems[strip.Uid])!;
        Check(Enumerable.Range(0, 5).All(i => MathF.Abs(k2.Minimums[i] - k.Minimums[i]) < 1e-3f && MathF.Abs(k2.Maximums[i] - k.Maximums[i]) < 1e-3f),
              "Begrenzungskörper nach Speichern/Laden verändert");
    }
    finally { Kdop.Reset(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
}

static void ModFilesWritten()
{
    var dir = Directory.CreateTempSubdirectory("osm2ets-mod").FullName;
    try
    {
        Check(ModFiles.Write(dir, "karte", "v1 \"x\"").Count == 3, "nicht drei Dateien");
        var m = File.ReadAllBytes(Path.Combine(dir, "manifest.sii")); var t = Encoding.UTF8.GetString(m);
        Check(m[0] == (byte)'S' && t.StartsWith("SiiNunit\n{") && t.Contains("package_version: \"v1 x\"") && t.Contains("category[]: \"map\"") && t.Count(c => c == '{') == 2 && t.Count(c => c == '}') == 2, t);
        Check(File.ReadAllText(Path.Combine(dir, "mod_description.txt")).Contains("OpenStreetMap contributors"), "Quelle fehlt");
        File.WriteAllText(Path.Combine(dir, "manifest.sii"), "eigenes"); File.Delete(Path.Combine(dir, "LIESMICH.txt"));
        Check(ModFiles.Write(dir, "karte", "v2") is ["LIESMICH.txt"] && File.ReadAllText(Path.Combine(dir, "manifest.sii")) == "eigenes", "eigenes Manifest überschrieben");
    }
    finally { Directory.Delete(dir, true); }
}

static void LookListerReadsArchive()
{
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-looks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        const string sii = """
            SiiNunit
            {
            road_look : road.ger4 {
             name: "ger 1+1 test"
             road_size: 9.5
            }
            road_look : road.tmpl_test {
             name: "Vorlage Test"
            }
            }
            """;
        var writer = new HashFsV2Writer();
        writer.Add(Encoding.UTF8.GetBytes(sii), "/def/world/road_look.template.sii");
        writer.Add(Encoding.UTF8.GetBytes("SiiNunit\n{\n}\n"), "/def/world/other.sii");
        writer.Save(Path.Combine(dir, "def.scs"));
        File.WriteAllText(Path.Combine(dir, "kaputt.scs"), "kein Archiv");

        var warnings = new List<string>();
        var looks = LookLister.List(dir, null, false, warnings);
        Check(looks.Count == 2, $"2 Straßentypen erwartet, gefunden {looks.Count}");
        Check(looks.Any(l => l.TokenCandidate == "ger4" && l.ValidToken && l.Summary.Contains("road_size")), "ger4");
        Check(looks.Any(l => l.TokenCandidate == "tmpl_test"), "tmpl_test");
        Check(warnings.Any(w => w.Contains("kaputt.scs")), "Warnung für kaputtes Archiv fehlt");
        var filtered = LookLister.List(dir, "vorlage", false, []);
        Check(filtered.Count == 1 && filtered[0].TokenCandidate == "tmpl_test", "Filter");
    }
    finally
    {
        Directory.Delete(dir, true);
    }
}

/// <summary>Geländeflächen an einem Punkt (ohne Wasser und gelöschte Felder).</summary>
sealed class Ground
{
    const float Cell = 20f;
    readonly Dictionary<(int, int), List<(Vector3 A, Vector3 B, Vector3 C)>> cells = [];
    public readonly List<(Vector3 A, Vector3 B, Vector3 C)> Triangles = [];

    public Ground(Map map, IEnumerable<Junctions.Site>? sites = null)
    {
        // Geländestücke und Geländestreifen der Straßen (deren Reihe 0 am Fahrbahnrand fehlt)
        var sides = map.MapItems.Values.OfType<Terrain>().SelectMany(t => new[] { (t.Node, S: (EdgeTerrain)t.Left.Terrain), (t.Node, S: t.Right.Terrain) })
            .Concat(map.MapItems.Values.OfType<Road>().SelectMany(r => new[] { (r.Node, S: (EdgeTerrain)r.Left.Terrain), (r.Node, S: r.Right.Terrain) }))
            .Select(s => (s.Node, s.S, Edge: (Vector3[])[]))
            // Reihe 0 der Kreuzungen steht in ihrer Beschreibung
            .Concat((sites ?? []).SelectMany(s => s.Entry.Nodes.Select((n, i) => (Node: s.Placed!.Nodes[0], S: (EdgeTerrain)s.Placed.PrefabNodes[i].Terrain,
                Edge: n.Terrain.Select(p => s.World(new((float)p[0], (float)p[1], (float)p[2]))).ToArray()))));
        foreach (var (node, side, edge) in sides)
            if (side.Size > 0 && side.QuadData is var q)
            {
                if (q.BrushMaterials[0].Name.ToString().StartsWith("wtr")) continue;
                var at = q.Offsets.ToDictionary(o => ((int)o.X, (int)o.Y), o => node.Position + o.Data);
                for (int i = 0; i < edge.Length; i++) at[(i, 0)] = edge[i];
                for (int i = 0; i < q.Cols; i++)
                    for (int j = 0; j < q.Rows; j++)
                        if (q.BrushMaterials[(int)q.Quads[i * q.Rows + j].MainMaterial].Name != TerrainQuadData.QuadErase &&
                            at.TryGetValue((i, j), out var a) && at.TryGetValue((i + 1, j), out var b) && at.TryGetValue((i + 1, j + 1), out var c) && at.TryGetValue((i, j + 1), out var d))
                        { Add(a, b, c); Add(a, c, d); }
            }
    }

    void Add(Vector3 a, Vector3 b, Vector3 c)
    {
        Triangles.Add((a, b, c));
        var lo = Vector3.Min(a, Vector3.Min(b, c)); var hi = Vector3.Max(a, Vector3.Max(b, c));
        for (int i = (int)MathF.Floor(lo.X / Cell); i <= (int)MathF.Floor(hi.X / Cell); i++)
            for (int j = (int)MathF.Floor(lo.Z / Cell); j <= (int)MathF.Floor(hi.Z / Cell); j++)
            {
                if (!cells.TryGetValue((i, j), out var l)) cells[(i, j)] = l = [];
                l.Add((a, b, c));
            }
    }

    /// <summary>Höhe der obersten Fläche.</summary>
    public float? At(Vector2 p) => All(p).Select(y => (float?)y).Max();

    public IEnumerable<float> All(Vector2 p)
    {
        foreach (var (a, b, c) in cells.GetValueOrDefault(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell))) ?? [])
        {
            float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(det) < 1e-7f) continue;
            float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Z)) / det, v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Z)) / det;
            if (u < -1e-4f || v < -1e-4f || u + v > 1.0001f) continue;
            yield return u * a.Y + v * b.Y + (1 - u - v) * c.Y;
        }
    }
}
