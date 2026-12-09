// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text.Json;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Objekt-Katalog für die Firmenhöfe (props.jsonc, erzeugt von scripts/props_catalog.py).</summary>
public sealed class PropCatalog
{
    public List<PropModel> Models { get; set; } = [];

    public static PropCatalog Load(string path)
    {
        var cat = JsonSerializer.Deserialize<PropCatalog>(File.ReadAllText(path), IntermediateFile.JsonOptions)
                  ?? throw new InvalidDataException($"{path}: leer");
        foreach (var m in cat.Models)
            if (!TruckLib.Token.IsValidToken(m.Token) || !TruckLib.Token.IsValidToken(m.Variant) || m.Looks.Count == 0
                || !m.Looks.All(TruckLib.Token.IsValidToken) || m.Min.Length != 3 || m.Max.Length != 3
                || m.SizeX <= 0 || m.SizeY <= 0 || m.SizeZ <= 0 || m.Weight <= 0 || m.Row < 1 || m.Stack < 1
                || m.Set is not ("logistics" or "retail" or "construction" or "chemical"))
                throw new InvalidDataException($"{path}: Objekt '{m.Token}' (Variante '{m.Variant}') ungültig");
        return cat;
    }
}

/// <summary>Objekt: Kürzel, Variante, Looks, Satz (logistics/retail/construction/chemical), Gewicht der Auswahl,
/// höchstens nebeneinander (Reihe) und übereinander (Stapel), Bounding-Box (Modellkoordinaten: x quer, y Höhe, z lang).</summary>
public sealed class PropModel
{
    public string Token { get; set; } = "";
    public string Variant { get; set; } = "default";
    public List<string> Looks { get; set; } = [];
    public string Set { get; set; } = "logistics";
    public float Weight { get; set; } = 1;
    public int Row { get; set; } = 1;
    public int Stack { get; set; } = 1;
    public float[] Min { get; set; } = [0, 0, 0];
    public float[] Max { get; set; } = [0, 0, 0];
    public string Model { get; set; } = "";
    public float SizeX => Max[0] - Min[0];
    public float SizeY => Max[1] - Min[1];
    public float SizeZ => Max[2] - Min[2];
}

public static class YardProps
{
    /// <summary>Rand des Lagerstreifens zur Hofkante und zu den Seiten, Lücke in einer Reihe, Lücke zwischen
    /// Gruppen (von–bis) (m).</summary>
    public const float EdgeGap = 0.5f, SideGap = 1f, RowGap = 0.3f, GroupGapMin = 1.2f, GroupGapMax = 2.5f;
    /// <summary>Anteil gestapelter Gruppen (nur Objekte mit Stapel &gt; 1).</summary>
    public const double StackShare = 0.4;

    /// <summary>Satz der Objekte zur Art des Depots (<see cref="Junctions.KindOf"/>).</summary>
    public static string SetFor(string kind) => kind switch
    {
        "retail" => "retail",
        "construction" => "construction",
        "chemical" => "chemical",
        _ => "logistics",
    };

    /// <summary>Ein gesetztes Objekt: Mitte und Richtung der Längsachse (Welt, x/z), Grundfläche (halbe Länge/Breite).</summary>
    public readonly record struct Placed(PropModel Model, string Look, Vector3 Origin, Quaternion Rotation, Yards.Box Footprint);

    /// <summary>
    /// Füllt den Lagerstreifen eines Hofs (hinten, <see cref="Yards.StoreDepth"/> m tief, über die ganze Breite
    /// bis <see cref="SideGap"/> m an die Seiten): Gruppen aus dem Satz der Firma, nach Gewicht zufällig (fest je
    /// Fläche), Längsachse entlang der Hinterkante, an die Kante gerückt; Reihen gleicher Objekte, Container zum
    /// Teil doppelt gestapelt; zwischen den Gruppen 1,2–2,5 m frei. Objekte, die zu tief für den Streifen sind,
    /// stehen quer, passen sie auch so nicht, bleiben sie weg. Höhe: Füllgelände des Hofs.
    /// </summary>
    public static List<Placed> Layout(Yards.Box area, float level, string set, PropCatalog cat, int seed)
    {
        var res = new List<Placed>();
        float depth = Yards.StoreDepth - 2 * EdgeGap;
        var pool = cat.Models.Where(m => m.Set == set && MathF.Min(m.SizeX, m.SizeZ) <= depth).ToList();
        if (pool.Count == 0) return res;
        var rnd = new Random(seed);
        var u = area.U; var v = area.V;
        float y0 = -area.HW + SideGap, y1 = area.HW - SideGap, pos = y0;
        float baseY = level - TerrainFill.FillDrop;
        for (int guard = 0; guard < 64; guard++)
        {
            // nach Gewicht wählen; passt die Gruppe nicht mehr, kleinere Reihe oder anderes Objekt (wenige Versuche)
            bool done = false;
            for (int tries = 0; tries < 8 && !done; tries++)
            {
                var m = Pick(pool, rnd);
                bool along = m.SizeX <= depth;                    // Längsachse z entlang der Hinterkante
                float lenV = along ? m.SizeZ : m.SizeX, lenU = along ? m.SizeX : m.SizeZ;
                int count = m.Row > 1 ? rnd.Next(Math.Min(2, m.Row), m.Row + 1) : 1;
                while (count > 0 && pos + count * lenV + (count - 1) * RowGap > y1) count--;
                if (count == 0) continue;
                int levels = m.Stack > 1 && rnd.NextDouble() < StackShare ? 2 : 1;
                var rot = OsmBuildings.Facing(along ? v : u);
                var cLocal = new Vector3((m.Min[0] + m.Max[0]) / 2, 0, (m.Min[2] + m.Max[2]) / 2);
                var off = Vector3.Transform(cLocal, rot);
                for (int i = 0; i < count; i++)
                {
                    float cy = pos + lenV / 2 + i * (lenV + RowGap);
                    float cx = -area.HL + EdgeGap + lenU / 2;
                    var c = area.C + u * cx + v * cy;
                    var fp = new Yards.Box(c, along ? v : u, lenV / 2, lenU / 2);
                    for (int k = 0; k < levels; k++)
                    {
                        var look = m.Looks[rnd.Next(m.Looks.Count)];
                        var origin = new Vector3(c.X - off.X, baseY - m.Min[1] + k * m.SizeY, c.Y - off.Z);
                        res.Add(new Placed(m, look, origin, rot, fp));
                    }
                }
                pos += count * lenV + (count - 1) * RowGap + GroupGapMin + (float)rnd.NextDouble() * (GroupGapMax - GroupGapMin);
                done = true;
            }
            if (!done) break;
        }
        return res;

        static PropModel Pick(List<PropModel> pool, Random rnd)
        {
            double t = rnd.NextDouble() * pool.Sum(m => m.Weight);
            foreach (var m in pool) { t -= m.Weight; if (t <= 0) return m; }
            return pool[^1];
        }
    }

    /// <summary>Objekte als Modelle in die Karte (Begrenzungskörper aus der Bounding-Box).</summary>
    public static int Add(Map map, IEnumerable<Placed> props)
    {
        int n = 0;
        foreach (var p in props)
        {
            var item = Model.Add(map, p.Origin, p.Model.Token, p.Model.Variant, p.Look);
            item.Node.Rotation = p.Rotation;
            Kdop.ModelBoxes[item] = (new Vector3(p.Model.Min[0], p.Model.Min[1], p.Model.Min[2]), new Vector3(p.Model.Max[0], p.Model.Max[1], p.Model.Max[2]));
            item.ViewDistance = (ushort)(p.Model.SizeY > 2 || MathF.Max(p.Model.SizeX, p.Model.SizeZ) > 5 ? 600 : 400);
            n++;
        }
        return n;
    }
}
