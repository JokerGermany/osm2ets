// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Geländematerial: überall Gras („grass ger main“, darauf wächst die deutsche Detailvegetation – Grasbüschel
/// und Blumen), in Flächen der Bodenbedeckung aus OSM (Zwischenformat: landcover) ein passendes Material.
/// Äcker bekommen Feldmaterialien der gemeinsamen SCS-Materialbibliothek („agricultural …“ aus
/// terrain_material.base_share.sii): je Acker ein Bild (Weizen grün/jung/reif, Stoppeln, Mais, Raps, grünes
/// Feld, gepflügt, Reihenkultur) nach crop=* oder – ohne Angabe – fest nach der OSM-Kennung gestreut. Furchen und Pflanzreihen (Äcker, Obst- und
/// Rebanlagen, Baumschulen) folgen der Längsseite der Fläche (Materialdrehung je Geländeseite).
/// Gemalt wird je Quad des Geländes nach seiner Mitte; in Überschneidungen gilt die kleinere Fläche. Vorher rücken die
/// Eckpunkte an einer Flächengrenze auf den Umriss (<see cref="Snap"/>), damit der Rand nicht im Raster springt. Reihenfolge der
/// Quads: Spalte für Spalte, je Spalte die Reihen nach außen.
/// Ungeprüft: Aussehen der Materialien, Richtung der Materialdrehung (OSM2ETS_FIELD_ROT_SIGN=-1 dreht andersherum,
/// OSM2ETS_FIELD_ROT_OFFSET=90 quer), dass die gemeinsamen Materialien im Grundspiel ohne DLC vorhanden sind.
/// </summary>
public static class Landcover
{
    /// <summary>Grundmaterial überall (terrain_mat.34 „grass ger main“).</summary>
    public const string Default = "34";
    /// <summary>Material je Art (terrain_material.sii bzw. .base_share.sii des Grundspiels; Auswahl nach Namen,
    /// Aussehen ungeprüft). Äcker: <see cref="FieldLooks"/>.</summary>
    public static readonly Dictionary<string, string> Materials = new()
    {
        ["lawn"] = "82",            // grass green main – gepflegtes Gras
        ["meadow"] = "77",          // grass flowers main – Wiese mit Blumen
        ["orchard"] = "77",         // grass flowers main – Streuobstwiese (Bäume: noch nicht)
        ["farmyard"] = "share_516", // generic dirt gravel 01 – Hoffläche
        ["vineyard"] = "share_288", // grassland grass rows 01 01 – Rebzeilen
        ["nursery"] = "share_331",  // agricultural soil grass rows 01 – Baumschule
        ["greenhouse"] = "share_37",// generic gravel 01 01 – zwischen den Gewächshäusern
        ["heath"] = "80",           // grass droughty main
        ["scrub"] = "24",           // dirty grass
        ["bare"] = "0",             // dirt
        ["farmland"] = "",          // je Acker aus FieldLooks
    };
    /// <summary>Arten mit Reihen: Material an der Längsseite ausgerichtet.</summary>
    static readonly HashSet<string> RowKinds = ["farmland", "orchard", "vineyard", "nursery"];

    /// <summary>Feldbild: Material, Anteil ohne crop=*.</summary>
    public sealed record FieldLook(string Name, string Material, float Weight);
    public static readonly FieldLook[] FieldLooks =
    [
        new("wheat green", "share_98", 0.18f),   // agricultural wheat green 01 01
        new("wheat young", "share_99", 0.10f),   // agricultural wheat young 01 01
        new("wheat ripe", "share_91", 0.14f),      // agricultural wheat dry 01 01
        new("stubble", "share_92", 0.05f),         // agricultural wheat cut 01 01
        new("corn", "share_326", 0.15f),         // field corn tall
        new("rape", "share_142", 0.08f),         // agricultural rape 01 01
        new("green", "share_68", 0.12f),           // agricultural field green 01 01
        new("plowed", "share_67", 0.10f),          // agricultural field plowed 01 01
        new("rows", "share_272", 0.08f),         // agricultural field rows 01
    ];
    /// <summary>Drehung in Schritten (Grad); Vorzeichen und Versatz zum Prüfen im Spiel.</summary>
    public const float RotStep = 15f;
    public static float RotSign = Environment.GetEnvironmentVariable("OSM2ETS_FIELD_ROT_SIGN") == "-1" ? -1f : 1f;
    public static float RotOffset = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_FIELD_ROT_OFFSET"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ro) ? ro : 0f;

    static readonly string[] Cereals = ["wheat", "barley", "rye", "oats", "oat", "triticale", "spelt", "cereal", "cereals", "grain"];

    /// <summary>Feldbild eines Ackers: nach crop=*, sonst fest nach der OSM-Kennung gestreut.</summary>
    public static FieldLook LookFor(string osm, string? crop)
    {
        uint h = 2166136261;
        foreach (char ch in osm) h = (h ^ ch) * 16777619;
        float u = (h % 10000) / 10000f;
        FieldLook Pick(IEnumerable<FieldLook> looks)
        {
            var l = looks.ToList();
            float sum = l.Sum(x => x.Weight), acc = 0;
            foreach (var x in l) { acc += x.Weight / sum; if (u < acc) return x; }
            return l[^1];
        }
        FieldLook Named(string n) => FieldLooks.First(x => x.Name == n);
        var c = (crop ?? "").Trim().ToLowerInvariant();
        if (Cereals.Contains(c)) return Pick(FieldLooks.Where(x => x.Name is "wheat green" or "wheat young" or "wheat ripe" or "stubble"));
        return c switch
        {
            "maize" or "corn" => Named("corn"),
            "rape" or "rapeseed" or "canola" or "oilseed_rape" => Named("rape"),
            "potato" or "potatoes" or "sugar_beet" or "sugarbeet" or "beet" or "vegetables" or "vegetable" or "asparagus"
                or "strawberry" or "strawberries" or "hop" or "hops" => Named("rows"),
            "grass" or "hay" or "clover" or "fodder" or "alfalfa" or "lucerne" or "silage" => Named("green"),
            _ => Pick(FieldLooks),
        };
    }

    /// <summary>Materialdrehung (Grad, 0…180 in RotStep-Schritten) für Reihen in Richtung <paramref name="angle"/>
    /// auf einer Geländeseite, deren Element in Richtung <paramref name="dir"/> läuft (beides x-z-Ebene).</summary>
    public static float Rotation(float angle, float dir)
    {
        float r = RotSign * (angle - dir) + RotOffset;
        r = ((r % 180) + 180) % 180;
        r = MathF.Round(r / RotStep) * RotStep;
        return r >= 180 ? 0 : r;
    }

    private sealed record Poly(Vector2[] Outer, List<Vector2[]> Inner, string Kind, float Area, Vector2 Min, Vector2 Max,
                               Token Mat, float Angle);

    public sealed record Result(int Quads, Dictionary<string, int> ByKind, Dictionary<string, int> Fields, int Rotated);

    public sealed class Index
    {
        const float Cell = 100f;
        const float EdgeCell = 4f;
        readonly Dictionary<(int, int), List<Poly>> cells = [];
        readonly HashSet<(int, int)> edges = [];
        public int Count { get; }
        /// <summary>Äcker je Feldbild.</summary>
        public readonly Dictionary<string, int> Fields = [];

        public Index(IEnumerable<LandcoverEntry> entries)
        {
            foreach (var e in entries)
            {
                if (e.Outer.Count < 3 || !Materials.ContainsKey(e.Kind)) continue;
                var o = e.Outer.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
                var inner = e.Inner.Where(r => r.Count >= 3).Select(r => r.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray()).ToList();
                float area = MathF.Abs(Signed(o)) - inner.Sum(r => MathF.Abs(Signed(r)));
                var min = new Vector2(o.Min(p => p.X), o.Min(p => p.Y)); var max = new Vector2(o.Max(p => p.X), o.Max(p => p.Y));
                string mat = Materials[e.Kind];
                if (e.Kind == "farmland")
                {
                    var look = LookFor(e.Osm, e.Crop);
                    mat = look.Material;
                    Fields[look.Name] = Fields.GetValueOrDefault(look.Name) + 1;
                }
                float angle = RowKinds.Contains(e.Kind) && e.Angle is { } a ? (float)a : float.NaN;
                var poly = new Poly(o, inner, e.Kind, area, min, max, new Token(mat), angle);
                for (int i = (int)MathF.Floor(min.X / Cell); i <= (int)MathF.Floor(max.X / Cell); i++)
                    for (int j = (int)MathF.Floor(min.Y / Cell); j <= (int)MathF.Floor(max.Y / Cell); j++)
                    {
                        if (!cells.TryGetValue((i, j), out var l)) cells[(i, j)] = l = [];
                        l.Add(poly);
                    }
                foreach (var ring in inner.Prepend(o))
                    for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                    {
                        int n = (int)(Vector2.Distance(ring[i], ring[j]) / (EdgeCell / 2)) + 1;
                        for (int k = 0; k < n; k++) { var p = Vector2.Lerp(ring[j], ring[i], k / (float)n); edges.Add(((int)MathF.Floor(p.X / EdgeCell), (int)MathF.Floor(p.Y / EdgeCell))); }
                    }
                Count++;
            }
            foreach (var l in cells.Values) l.Sort((a, b) => a.Area.CompareTo(b.Area));   // kleinste zuerst
        }

        /// <summary>Läuft eine Flächengrenze durch das Rechteck (auf <see cref="EdgeCell"/> genau)?</summary>
        public bool EdgeIn(float x0, float x1, float z0, float z1)
        {
            for (int i = (int)MathF.Floor(x0 / EdgeCell); i <= (int)MathF.Floor(x1 / EdgeCell); i++)
                for (int j = (int)MathF.Floor(z0 / EdgeCell); j <= (int)MathF.Floor(z1 / EdgeCell); j++)
                    if (edges.Contains((i, j))) return true;
            return false;
        }

        /// <summary>Liegen zwei Punkte in Flächen mit demselben Boden (oder beide in keiner)?</summary>
        internal bool Same(Vector2 a, Vector2 b)
        {
            Poly? p = At(a), q = At(b);
            return ReferenceEquals(p, q) || p is not null && q is not null && p.Mat == q.Mat && p.Angle.Equals(q.Angle);
        }

        /// <summary>Boden neben einem Fahrbahnrand an der Stelle <paramref name="p"/>, quer dazu <paramref name="n"/>: der erste innerhalb von
        /// <see cref="Sliver"/>; null für Gras.</summary>
        internal (Token Mat, float Angle)? Beside(Vector2 p, Vector2 n)
        {
            for (float d = 0.5f; d < Sliver; d++) if (At(p + n * d) is { } f) return (f.Mat, f.Angle);
            return null;
        }

        static float Signed(Vector2[] r)
        {
            float a = 0;
            for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) a += (r[j].X - r[i].X) * (r[j].Y + r[i].Y);
            return a / 2;
        }

        static bool InRing(Vector2[] r, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
                if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X)
                    inside = !inside;
            return inside;
        }

        private Poly? At(Vector2 p)
        {
            if (!cells.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l)) return null;
            foreach (var f in l)
            {
                if (p.X < f.Min.X || p.Y < f.Min.Y || p.X > f.Max.X || p.Y > f.Max.Y || !InRing(f.Outer, p)) continue;
                if (f.Inner.Any(r => InRing(r, p))) continue;
                return f;
            }
            return null;
        }

        /// <summary>Art der kleinsten Fläche, die p enthält, oder null.</summary>
        public string? KindAt(Vector2 p) => At(p)?.Kind;

        /// <summary>Material und Reihenrichtung (Grad, NaN ohne Reihen) der kleinsten Fläche an p.</summary>
        internal (string Kind, Token Mat, float Angle)? MaterialAt(Vector2 p) => At(p) is { } f ? (f.Kind, f.Mat, f.Angle) : null;
    }

    /// <summary>Quads des Geländes nach der Bodenbedeckung bemalen. Nach dem Formen des Geländes aufrufen (die Quad-Ecken stehen
    /// dann in den Offsets).</summary>
    public static Result Apply(Map map, Index ix)
    {
        int quads = 0, rotated = 0;
        var byKind = new Dictionary<string, int>();
        if (ix.Count > 0)
            foreach (var t in map.MapItems.Values.OfType<Terrain>())
                foreach (var side in new[] { t.Left.Terrain, t.Right.Terrain })
                    Paint(side, t.Node.Position, Dir(t.Node.Position, t.ForwardNode.Position), ix, byKind, ref quads, ref rotated);
        if (ix.Count > 0)
            foreach (var r in map.MapItems.Values.OfType<Road>())
                foreach (var side in new[] { r.Left.Terrain, r.Right.Terrain })
                    Paint(side, r.Node.Position, Dir(r.Node.Position, r.ForwardNode.Position), ix, byKind, ref quads, ref rotated, true);
        if (ix.Count > 0)
            foreach (var p in map.MapItems.Values.OfType<Prefab>())
                foreach (var side in p.PrefabNodes) Paint(side.Terrain, p.Nodes[0].Position, float.NaN, ix, byKind, ref quads, ref rotated, true);
        return new Result(quads, byKind, ix.Fields, rotated);
    }

    /// <summary>Richtung eines Elements (Anfangs- zum Endknoten) in Grad, x-z-Ebene.</summary>
    static float Dir(Vector3 a, Vector3 b) => MathF.Atan2(b.Z - a.Z, b.X - a.X) * 180f / MathF.PI;

    /// <summary>Grasstreifen zwischen Fahrbahnrand und Fläche, die schmaler sind (m), bekommen den Boden der Fläche: So genau ist OSM nicht.</summary>
    public const float Sliver = 3f;

    /// <summary>
    /// Eckpunkte auf die Flächengrenzen rücken: Liegen die beiden Enden einer Rasterkante auf verschiedenem Boden, wandert das nähere
    /// Ende auf die Grenze. Es bleibt dabei auf der Kante, das Gelände behält also seine Form. Fest bleiben die Enden des Stücks
    /// (Anschluss ans nächste) und bei Straßen und Kreuzungen der Innen- und der Außenrand.
    /// </summary>
    static void Snap(TerrainQuadData q, Dictionary<(int, int), Vector3> at, bool strip, Index ix)
    {
        static Vector2 Flat(Vector3 v) => new(v.X, v.Z);
        float x0 = at.Values.Min(p => p.X), x1 = at.Values.Max(p => p.X), z0 = at.Values.Min(p => p.Z), z1 = at.Values.Max(p => p.Z);
        if (!ix.EdgeIn(x0, x1, z0, z1)) return;
        var old = new Dictionary<(int, int), Vector3>(at);
        // gelöschte Felder (Stirnwände der Tunnel) behalten ihre Ecken
        int hole = q.BrushMaterials.FindIndex(m => m.Name == TerrainQuadData.QuadErase);
        bool Hole(int i, int j)
        {
            for (int a = Math.Max(0, i - 1); a <= Math.Min(q.Cols - 1, i); a++)
                for (int b = Math.Max(0, j - 1); b <= Math.Min(q.Rows - 1, j); b++) if ((int)q.Quads[a * q.Rows + b].MainMaterial == hole) return true;
            return false;
        }
        // Umlaufsinn und Form der vier Vierecke um einen Punkt: keins darf umklappen
        bool Sound(int i, int j)
        {
            for (int a = Math.Max(0, i - 1); a <= Math.Min(q.Cols - 1, i); a++)
                for (int b = Math.Max(0, j - 1); b <= Math.Min(q.Rows - 1, j); b++)
                {
                    (int, int)[] c = [(a, b), (a + 1, b), (a + 1, b + 1), (a, b + 1)];
                    if (!c.All(at.ContainsKey)) return false;
                    float Cross(Dictionary<(int, int), Vector3> m, int k)
                    {
                        Vector2 u = Flat(m[c[(k + 1) % 4]]) - Flat(m[c[k]]), v = Flat(m[c[(k + 2) % 4]]) - Flat(m[c[(k + 1) % 4]]);
                        return u.X * v.Y - u.Y * v.X;
                    }
                    for (int k = 0; k < 4; k++) if (Cross(at, k) * MathF.Sign(Cross(old, k)) < 0.05f) return false;
                }
            return true;
        }
        for (int j = strip ? 1 : 0; j <= (strip ? q.Rows - 1 : q.Rows); j++)
            for (int i = 1; i < q.Cols; i++)
            {
                if (!old.TryGetValue((i, j), out var p) || hole > 0 && Hole(i, j)) continue;
                float best = 0.5f; Vector3 to = p;
                foreach (var (di, dj) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                {
                    if (dj != 0 && (j == 0 || j == q.Rows)) continue;           // Mittellinie und Außenrand nur längs
                    if (!old.TryGetValue((i + di, j + dj), out var n) || ix.Same(Flat(p), Flat(n))) continue;
                    float a = 0, b = 1;
                    for (int k = 0; k < 9; k++) { float c = (a + b) / 2; if (ix.Same(Flat(p), Flat(Vector3.Lerp(p, n, c)))) a = c; else b = c; }
                    if (b <= best) { best = b; to = Vector3.Lerp(p, n, b); }
                }
                if (to == p) continue;
                at[(i, j)] = to;
                if (!Sound(i, j)) at[(i, j)] = p;
            }
    }

    /// <param name="dir">Richtung des Elements; NaN: ohne Drehung (Ränder der Kreuzungen laufen im Bogen).</param>
    static void Paint(EdgeTerrain side, Vector3 origin, float dir, Index ix, Dictionary<string, int> byKind, ref int painted, ref int rotated, bool strip = false)
    {
        var q = side.QuadData;
        // Wasser hat ein anderes Grundmaterial
        if (side.Size <= 0 || q.Offsets.Count == 0 || q.Quads.Count != q.Cols * q.Rows || q.BrushMaterials[0].Name != new Token(Default)) return;
        var at = new Dictionary<(int, int), Vector3>(q.Offsets.Count);
        foreach (var o in q.Offsets) at[(o.X, o.Y)] = origin + o.Data;       // Weltachsen ab Anfangsknoten
        // Reihe 0 setzt das Spiel an den Modellrand, sie steht nicht in den Daten; die ersten beiden Reihen sind gleich breit
        if (strip)
            for (int i = 0; i <= q.Cols; i++)
                if (!at.ContainsKey((i, 0)) && at.TryGetValue((i, 1), out var p1) && at.TryGetValue((i, 2), out var p2)) at[(i, 0)] = 2 * p1 - p2;
        Snap(q, at, strip, ix);
        for (int k = 0; k < q.Offsets.Count; k++) q.Offsets[k] = q.Offsets[k] with { Data = at[(q.Offsets[k].X, q.Offsets[k].Y)] - origin };
        for (int i = 0; i < q.Cols; i++)
        {
            (string Kind, Token Mat, float Angle)? first = null; int rows = 0;      // Boden bis Sliver vom Fahrbahnrand und die Grasreihen davor
            if (strip && at.TryGetValue((i, 0), out var rim))
                for (; rows < q.Rows && first is null; rows++)
                {
                    if (!at.TryGetValue((i, rows), out var u) || !at.TryGetValue((i + 1, rows + 1), out var v) || Vector3.Distance(rim, u) > Sliver) break;
                    var mid = (u + v) / 2; first = ix.MaterialAt(new Vector2(mid.X, mid.Z));
                }
            for (int j = 0; j < q.Rows; j++)
            {
                if (!at.TryGetValue((i, j), out var p00) || !at.TryGetValue((i + 1, j), out var p10) ||
                    !at.TryGetValue((i, j + 1), out var p01) || !at.TryGetValue((i + 1, j + 1), out var p11)) continue;
                var c = (p00 + p10 + p01 + p11) / 4;
                if ((ix.MaterialAt(new Vector2(c.X, c.Z)) ?? (j < rows ? first : null)) is not { } m) continue;
                int k = i * q.Rows + j;
                var quad = q.Quads[k];
                if (quad.MainMaterial != 0) continue;       // schon bemalt (Grund im Wasser) oder gelöscht
                float rot = float.IsNaN(m.Angle) || float.IsNaN(dir) ? 0 : Rotation(m.Angle, dir);
                int idx = q.BrushMaterials.FindIndex(x => x.Name == m.Mat && MathF.Abs(x.Rotation - rot) < 0.05f);
                if (idx < 0)
                {
                    if (q.BrushMaterials.Count < 16)
                    {
                        q.BrushMaterials.Add(new Material(m.Mat, rot));
                        idx = q.BrushMaterials.Count - 1;
                    }
                    else idx = q.BrushMaterials.FindIndex(x => x.Name == m.Mat);   // voll: gleiches Material, andere Drehung
                }
                if (idx <= 0) continue;
                quad.MainMaterial = (Nibble)idx;
                q.Quads[k] = quad;
                painted++;
                if (rot != 0) rotated++;
                byKind[m.Kind] = byKind.GetValueOrDefault(m.Kind) + 1;
            }
        }
        if (strip) Base(q);
    }

    /// <summary>Den häufigsten Boden direkt am Fahrbahnrand zum ersten Material machen: Mit dem färbt das Spiel den Außenrand des Banketts
    /// (in der Originalkarte ist der Boden am Rand zu 93 % das erste Material).</summary>
    static void Base(TerrainQuadData q)
    {
        var near = Enumerable.Range(0, q.Cols).Where(i => q.BrushMaterials[(int)q.Quads[i * q.Rows].MainMaterial].Name != TerrainQuadData.QuadErase).ToList();
        if (near.Count == 0) return;
        int b = near.GroupBy(i => (int)q.Quads[i * q.Rows].MainMaterial).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        if (b == 0) return;
        (q.BrushMaterials[0], q.BrushMaterials[b]) = (q.BrushMaterials[b], q.BrushMaterials[0]);
        Nibble Swap(Nibble m) => (int)m == 0 ? (Nibble)b : (int)m == b ? (Nibble)0 : m;
        for (int k = 0; k < q.Quads.Count; k++)
        {
            var o = q.Quads[k];         // neu anlegen: TruckLib verodert neue Werte mit den alten
            q.Quads[k] = new TerrainQuad
            {
                MainMaterial = Swap(o.MainMaterial), BlendMaterial = (int)o.Opacity == 0 ? o.BlendMaterial : Swap(o.BlendMaterial), Opacity = o.Opacity,
                ColorBottomLeft = o.ColorBottomLeft, ColorBottomRight = o.ColorBottomRight, ColorTopLeft = o.ColorTopLeft, ColorTopRight = o.ColorTopRight,
                Vegetation = o.Vegetation, NoDetailVegetation = o.NoDetailVegetation,
            };
        }
    }
}
