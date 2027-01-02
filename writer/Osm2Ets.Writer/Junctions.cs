// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using TruckLib;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Kreuzungen als eigene Prefabs: Form, Linien und Verkehr stehen im Zwischenformat (osm2ets/junctions.py, docs/junctions.md), hier entstehen
/// daraus Modell (.pmd, .pmg), Beschreibung (.ppd) und Definition (.sii) im Mod und die Prefabs in der Karte samt Gelände.
/// Nach einer Idee und dem ersten Code von mattpadge (https://github.com/ffcro3),
/// https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a
/// </summary>
public static class Junctions
{
    /// <summary>Ordner der Modelle und Datei der Definitionen im Mod.</summary>
    public const string Folder = "prefab2/osm2ets", DefFile = "def/world/prefab.osm2ets.sii";
    /// <summary>Netze, auf denen man fahren kann; die übrigen liegen als Bilder darüber.</summary>
    internal static readonly string[] Surfaces = ["asphalt", "gravel", "earth", "verge", "earth_verge", "walk"];

    /// <summary>
    /// Kreuzung an ihrem Platz. Das Spiel richtet ein Prefab nach seinem Ursprungsknoten aus, auch nach dessen Neigung (gemessen an 3357 Prefabs der
    /// SCS-Karte). Das Modell liegt deshalb in den Achsen dieses Knotens: er in der Mitte, Blick in die Kreuzung nach −z, geneigt wie die Straße dort.
    /// </summary>
    public sealed class Site
    {
        public readonly JunctionEntry Entry;
        /// <summary>Lage und Drehung des Ursprungsknotens.</summary>
        public readonly Vector3 At;
        public readonly Quaternion Turn;
        readonly Quaternion back; readonly Vector3 shift;
        public Prefab? Placed { get; internal set; }

        public Site(JunctionEntry entry)
        {
            Entry = entry;
            var n = entry.Nodes[entry.Origin];
            // auf 1/256 m, so speichert die Karte einen Knoten
            float Grid(int k) => (float)(Math.Truncate((entry.Centre[k] + n.Position[k]) * 256) / 256);
            At = new(Grid(0), Grid(1), Grid(2));
            Turn = MathEx.GetNodeRotation(V(n.Direction));
            back = Quaternion.Inverse(Turn);
            shift = new((float)(entry.Centre[0] - At.X), (float)(entry.Centre[1] - At.Y), (float)(entry.Centre[2] - At.Z));
        }

        public Token Unit => "o2_" + Entry.Name;
        public Vector3 World(Vector3 p) => At + (shift + p);
        /// <summary>Punkt bzw. Richtung in den Achsen des Modells.</summary>
        public Vector3 Local(Vector3 p) => Vector3.Transform(shift + p, back);
        public Vector3 Aligned(Vector3 d) => Vector3.Normalize(Vector3.Transform(d, back));
        /// <summary>Knoten der Karte zu einem Knoten der Beschreibung: In der Karte steht der Ursprung vorn.</summary>
        internal int Index(int node) => (node - Entry.Origin + Entry.Nodes.Count) % Entry.Nodes.Count;
    }

    static Vector3 V(double[] p) => new((float)p[0], (float)p[1], (float)p[2]);

    // ------------------------------------------------------------------ Dateien

    /// <summary>Schreibt Modelle, Beschreibungen und Definition in den Mod; die eines früheren Laufs verschwinden.</summary>
    public static void Write(string modRoot, IReadOnlyList<Site> sites, Materials materials)
    {
        var dir = Path.Combine(modRoot, Path.Combine(Folder.Split('/'))); var def = Path.Combine(modRoot, Path.Combine(DefFile.Split('/')));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        if (File.Exists(def)) File.Delete(def);
        Signals.Write(modRoot, sites.Any(s => s.Entry.Lights.Count > 0));
        if (sites.Count == 0) return;
        Directory.CreateDirectory(dir); Directory.CreateDirectory(Path.GetDirectoryName(def)!);
        var sii = new StringBuilder("SiiNunit\n{\n# Kreuzungen, erzeugt von osm2ets\n");
        foreach (var s in sites)
        {
            string name = s.Entry.Name;
            ModelFile.Save(Path.Combine(dir, name), Model(s, materials));
            Descriptor(s).Save(Path.Combine(dir, name + ".ppd"));
            sii.Append($"prefab_model : prefab.{s.Unit}\n{{\n\tname: \"osm2ets {name}\"\n\tmodel_desc: \"/{Folder}/{name}.pmd\"\n\tprefab_desc: \"/{Folder}/{name}.ppd\"\n\tcategory: \"osm2ets\"\n{(s.Entry.Lights.Count > 0 ? $"\tuse_semaphores: true\n\tsemaphore_profile[]: {Signals.Profile(s.Entry)}\n" : "")}}}\n\n");
        }
        File.WriteAllText(def, sii.Append("}\n").ToString(), new UTF8Encoding(false));
    }

    // ------------------------------------------------------------------ Modell

    internal static List<ModelFile.Piece> Model(Site s, Materials m)
    {
        var solid = new ModelFile.Piece(ModelFile.Solid, m.Solid, 0);
        var res = new List<ModelFile.Piece> { solid };
        var smooth = Normals(Surfaces.Where(s.Entry.Meshes.ContainsKey).Select(n => s.Entry.Meshes[n]));
        foreach (var (name, material, layers, colour) in new[]
                 {
                     ("asphalt", m.Asphalt, 1, 0x00808080u), ("gravel", m.Gravel, 1, 0xFF808080), ("earth", m.Earth, 1, 0xFF808080), ("verge", m.Shoulder, 2, 0x00808080u),
                     ("earth_verge", m.EarthShoulder, 2, 0x00808080u), ("crumble", m.Asphalt, 1, 0x003C3C3Cu), ("tracks", m.Dirt, 1, 0x0023282Eu),
                     ("edge", m.Edge, 1, 0xFF808080), ("gravel_edge", m.GravelEdge, 1, 0xFF808080), ("line", m.Line, 1, 0xFF808080), ("arrow", m.Line, 1, 0xFF808080),
                     ("walk", m.Walk, 1, 0xFF808080), ("kerb", m.Walk, 1, 0xFF808080), ("gutter", m.Gutter, 1, 0xFF808080),
                 })
        {
            if (!s.Entry.Meshes.TryGetValue(name, out var mesh)) continue;
            bool surface = Surfaces.Contains(name);
            var normals = surface ? smooth : Normals([mesh]);
            int first = solid.Vertices.Count;
            var points = new ModelFile.Vertex[mesh.Vertices.Length / mesh.Stride];
            for (int i = 0; i < points.Length; i++)
            {
                var v = mesh.Vertices.AsSpan(i * mesh.Stride, mesh.Stride); var p = new Vector3(v[0], v[1], v[2]);
                var at = s.Local(p); var n = s.Aligned(normals[Key(p)]);
                // Deckung des Banketts (Schotter innen, Gras außen) und der Schmutzspuren
                uint last = (uint)Math.Clamp(v[mesh.Stride - 1], 0, 255);
                points[i] = new(at, n, name == "crumble" ? last * 0x010101 : (surface || name == "kerb") && mesh.Stride == 6 ? 0xFF000000 | last * 0x010101 : mesh.Stride is 6 or 8 ? colour | last << 24 : colour, new(v[3], v[4]), layers > 1 ? new(v[5], v[6]) : default);
                if (surface) solid.Vertices.Add(new(at, n, 0xFF000000));
            }
            // das Bankett je Knoten und Belag in einem eigenen Teil (das Spiel legt nur unter das erste Stück das Gelände), alles andere in einem gemeinsamen
            foreach (var part in Enumerable.Range(0, mesh.Triangles.Length / 3).GroupBy(k => mesh.Nodes is { } at ? ModelFile.Transition(at[k], name == "earth_verge") : ModelFile.Visible))
            {
                var piece = new ModelFile.Piece(part.Key, material, layers); var index = new Dictionary<int, int>();
                int Point(int i)
                {
                    if (!index.TryGetValue(i, out int at)) { index[i] = at = piece.Vertices.Count; piece.Vertices.Add(points[i]); }
                    return at;
                }
                foreach (int k in part)
                {
                    int a = mesh.Triangles[3 * k], b = mesh.Triangles[3 * k + 1], c = mesh.Triangles[3 * k + 2];
                    piece.Add(Point(a), Point(b), Point(c));
                    if (surface) solid.Add(first + a, first + b, first + c);
                }
                if (piece.Triangles.Count > 0) res.Add(piece);
            }
        }
        res = [.. res.GroupBy(p => p.Part).SelectMany(g => g)];          // Stücke eines Teils hintereinander
        return res;
    }

    static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 500), (int)MathF.Round(p.Y * 500), (int)MathF.Round(p.Z * 500));

    /// <summary>Normalen an allen Punkten, stetig über die Grenzen der Netze.</summary>
    static Dictionary<(int, int, int), Vector3> Normals(IEnumerable<MeshEntry> meshes)
    {
        var res = new Dictionary<(int, int, int), Vector3>();
        foreach (var m in meshes)
        {
            Vector3 P(int i) => new(m.Vertices[i * m.Stride], m.Vertices[i * m.Stride + 1], m.Vertices[i * m.Stride + 2]);
            for (int i = 0; i < m.Vertices.Length / m.Stride; i++) res.TryAdd(Key(P(i)), Vector3.UnitY * 1e-6f);
            for (int i = 0; i < m.Triangles.Length; i += 3)
            {
                Vector3 a = P(m.Triangles[i]), b = P(m.Triangles[i + 1]), c = P(m.Triangles[i + 2]), n = Vector3.Cross(b - a, c - a);
                if (n.Y < 0) n = -n;
                foreach (var p in new[] { a, b, c }) res[Key(p)] += n;
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ Beschreibung

    internal static PrefabDescriptor Descriptor(Site s)
    {
        var e = s.Entry; var d = new PrefabDescriptor(); var up = s.Aligned(Vector3.UnitY);
        static int[] Eight(int[] a) => [.. a, .. Enumerable.Repeat(-1, 8 - a.Length)];
        for (int i = 0; i < e.Nodes.Count; i++)
        {
            var n = e.Nodes[i]; bool origin = i == e.Origin;
            var c = new ControlNode
            {
                Position = origin ? Vector3.Zero : s.Local(V(n.Position)), Direction = origin ? -Vector3.UnitZ : s.Aligned(V(n.Direction)),
                InputLines = Eight(e.Lanes[i].In), OutputLines = Eight(e.Lanes[i].Out),
            };
            c.TerrainPoints[0] = [.. n.Terrain.Select(p => new TerrainPoint(s.Local(V(p)), up))];
            d.Nodes.Add(c);
        }
        foreach (var q in e.Curves)
        {
            var c = new NavCurve
            {
                Name = "c" + d.NavCurves.Count, StartPosition = s.Local(V(q.P0)), EndPosition = s.Local(V(q.P1)),
                StartRotation = MathEx.GetNodeRotation(s.Aligned(V(q.D0))), EndRotation = MathEx.GetNodeRotation(s.Aligned(V(q.D1))), Length = (float)q.Length,
                LeadsToNodes = ((byte)q.Leads[0], (byte)q.Leads[1], (byte)q.Leads[2], (byte)q.Leads[3]), SemaphoreId = q.Light ?? -1, NavNodeIndex = (uint)q.NavNode,
                AllowedVehicles = AllowedVehicles.AllVehicles, Blinker = (TruckLib.Models.Ppd.BlinkerType)q.Blinker, PriorityModifier = (Nibble)q.Priority,
            };
            foreach (int k in q.Next) c.NextLines.Add(k);
            foreach (int k in q.Previous) c.PreviousLines.Add(k);
            d.NavCurves.Add(c);
        }
        foreach (var q in e.Lights)
            d.Semaphores.Add(new TruckLib.Models.Ppd.Semaphore { Profile = Signals.Profile(e), Type = SemaphoreType.UseProfile, SemaphoreId = (uint)q.Id, Position = s.Local(V(q.Position)),
                                             Rotation = MathEx.GetNodeRotation(s.Aligned(V(q.Direction))), Intervals = new(15, 2, 23, 2) });
        foreach (var q in e.NavNodes)
        {
            var c = new NavNode { Type = q.Type == "physical" ? NavNodeType.PhysicalNode : NavNodeType.AiNode, Index = (ushort)q.Index };
            foreach (var x in q.Connections)
            {
                var link = new NavNodeConnectionInfo { TargetNodeIndex = (ushort)x.To, Length = (float)x.Length };
                foreach (int k in x.Curves) link.CurveIndices.Add((ushort)k);
                c.Connections.Add(link);
            }
            d.NavNodes.Add(c);
        }
        foreach (var q in e.Conflicts)
            d.Intersections.Add(new Intersection { CurveId = (uint)q[0], Position = (float)q[1], Radius = (float)q[2], Flags = new FlagField((uint)q[3]) });
        foreach (var q in e.MapPoints) d.MapPoints.Add(Point(s.Local(V(q.Position)), q, e.Nodes.Count));
        return d;
    }

    /// <summary>Kartenpunkt. Das Feld fürs Navi hat TruckLib nicht als Eigenschaft, darum über die Bytes: 0x100 Punkt eines Knotens, 0x200 Linie der
    /// Route, darunter die Knoten, zu denen er gehört bzw. führt.</summary>
    static MapPoint Point(Vector3 p, MapPointEntry q, int nodes)
    {
        uint nav = (q.Route ? 0x200u : 0) | (q.Node is { } k ? 0x100u | 1u << k : q.Route ? (1u << nodes) - 1 : 0);
        using var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write((uint)(q.Oneway ? RoadSize.OneWay : RoadSize.Auto) << 8 | (uint)q.Bend); w.Write(nav); w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
        for (int i = 0; i < 6; i++) w.Write(i < q.Next.Length ? q.Next[i] : -1);
        w.Write(q.Next.Length); ms.Position = 0;
        var res = new MapPoint(); res.Deserialize(new BinaryReader(ms)); return res;
    }

    // ------------------------------------------------------------------ Karte

    /// <summary>Setzt die Prefabs und verbindet sie mit den Straßen (je Straße ihre Stücke) und miteinander.</summary>
    internal static void Place(Map map, IReadOnlyList<Site> sites, IReadOnlyList<(RoadEntry Entry, List<Road> Made)> roads)
    {
        foreach (var s in sites)
        {
            var pf = Prefab.Add(map, s.At, s.Unit, Descriptor(s), new TruckLib.Models.Model(), s.Turn);
            (pf.Look, pf.Variant, pf.ViewDistance) = ("default", "default", 1400);
            if (s.Entry.Closed) pf.AiVehicles = false;
            if (s.Entry.Lights.Count > 0) Signals.SwitchOn(pf, Signals.Profile(s.Entry));
            if (s.Entry.Origin != 0) pf.ChangeOrigin((ushort)s.Entry.Origin);
            for (int i = 0; i < s.Entry.Nodes.Count; i++)
            {
                var n = pf.Nodes[s.Index(i)];
                n.Position = i == s.Entry.Origin ? s.At : s.World(V(s.Entry.Nodes[i].Position));
                n.Rotation = MathEx.GetNodeRotation(V(s.Entry.Nodes[i].Direction));
                n.FreeRotation = true;
                map.AddSector(Map.GetSectorOfCoordinate(n.Position));
            }
            s.Placed = pf;
            var (lo, hi) = (s.At, s.At);
            foreach (var p in s.Entry.Rim.Select(V)) (lo, hi) = (Vector3.Min(lo, p), Vector3.Max(hi, p));
            Kdop.PrefabBoxes[pf] = (lo, hi);
        }
        for (int j = 0; j < sites.Count; j++)
            for (int i = 0; i < sites[j].Entry.Nodes.Count; i++)
            {
                var (pf, k, n) = (sites[j].Placed!, sites[j].Index(i), sites[j].Entry.Nodes[i]);
                if (n.Road is { } r)
                {
                    var (e, made) = roads[r];
                    // am Ursprung endet immer eine Straße (osm2ets/network.py)
                    pf.Nodes[k].Merge(e.Start is { } a && a.Junction == j && a.Node == i ? made[0].Node : made[^1].ForwardNode);
                }
                else if (n.Direct is [var other, var node] && (other > j || other == j && node > i)) Join(pf, k, sites[other].Placed!, sites[other].Index(node));
            }
    }

    /// <summary>Zwei Kreuzungen teilen sich einen Knoten. Ist er der Ursprung der einen, schaut er in sie hinein.</summary>
    static void Join(Prefab a, int i, Prefab b, int k)
    {
        if (i == 0) (a, i, b, k) = (b, k, a, i);
        if (i == 0) throw new InvalidDataException($"{a.Model} und {b.Model}: zwei Ursprünge am selben Knoten");
        var (gone, kept) = (a.Nodes[i], b.Nodes[k]);
        kept.BackwardItem = a; a.Nodes[i] = kept;
        gone.ForwardItem = null; gone.Parent.Delete(gone);
    }

    /// <summary>Gelände am Rand der Kreuzungen: je Knoten ein Streifen bis zum nächsten, an den Mündungen quer wie der Streifen der Straße dahinter.</summary>
    internal static void Shape(IReadOnlyList<Site> sites, Roads.Index index, Func<float, float, float> raw)
    {
        var rows = TerrainFill.RowDistances(Roads.Side);
        for (int j = 0; j < sites.Count; j++)
        {
            var s = sites[j]; var e = s.Entry; int count = e.Nodes.Count;
            for (int i = 0; i < count; i++)
            {
                var side = s.Placed!.PrefabNodes[i].Terrain; var rim = e.Nodes[i].Terrain.Select(p => s.World(V(p))).ToArray();
                side.Size = rim.Length > 1 ? Roads.Side : 0;
                side.CalculateQuadGrid();
                var q = side.QuadData;
                if (rim.Length == 0) continue;
                if (q.Cols != rim.Length - 1 || q.Rows != rows.Count - 1) throw new InvalidOperationException($"{s.Unit}: Geländestreifen {q.Cols} × {q.Rows}, erwartet {rim.Length - 1} × {rows.Count - 1}");
                q.BrushMaterials = [new Material(TerrainFill.Material())];
                q.Offsets.Clear();
                var next = e.Nodes[(i - 1 + count) % count];
                // rechts neben dem, der hier hineinfährt, links neben dem am nächsten Knoten, sonst quer zum Rand
                // An Armen ohne Knoten ist der Streifen unterbrochen: Beide Teile enden längs der Straße dort, dazwischen liegen alle Reihen auf dem Rand
                var gaps = e.Nodes[i].Gaps;
                void Nothing(int x) { for (int y = 1; y < rows.Count; y++) q.Offsets.Add(new VertexData { X = (ushort)x, Y = (ushort)y, Data = rim[x] - s.At }); }
                // an einer Mündung quer zur Straße, vor einem Tunnel längs seiner Stirnwand
                Vector2 Mouth(JunctionNodeEntry n, int side) { var p = s.World(V(n.Position)); return index.Tunnels.Against(new(p.X, p.Z), side * Right(V(n.Direction))); }
                static Vector2 Along(Vector3 a, Vector3 b) => Vector2.Normalize(new(b.X - a.X, b.Z - a.Z));
                for (int part = 0; part <= gaps.Count; part++)
                {
                    int from = part == 0 ? 0 : gaps[part - 1].At + 3, to = part == gaps.Count ? rim.Length - 1 : gaps[part].At;
                    if (part > 0) { Nothing(from - 2); Nothing(from - 1); }
                    if (from == to && gaps.Count > 0) { Nothing(from); continue; }
                    var own = rim[from..(to + 1)];
                    var at = own.Select((p, x) => (p, x == 0 ? part == 0 ? Mouth(e.Nodes[i], 1) : Along(rim[from - 1], rim[from])
                        : x == own.Length - 1 ? part == gaps.Count ? Mouth(next, -1) : Along(rim[to + 1], rim[to]) : Outward(own, x))).ToArray();
                    var share = Roads.Shares(index, at, rows);
                    for (int x = 0; x < own.Length; x++)
                    {
                        int road = x == 0 ? part == 0 ? Beside(sites, j, e.Nodes[i]) : gaps[part - 1].Road ?? Roads.Index.Number(j)
                            : x == own.Length - 1 ? part == gaps.Count ? Beside(sites, j, next) : gaps[part].Road ?? Roads.Index.Number(j) : Roads.Index.Number(j);
                        Roads.Column(q, index, road, from + x, at[x].p, at[x].Item2, share[x], rows, s.At, raw);
                    }
                    Roads.Gather(q, [.. own.Select(p => p - s.At)], s.At, index.Fans, from);
                }
            }
        }
    }

    /// <summary>Nummer der Fahrbahn, die an einem Knoten anschließt: Beide Seiten der Mündung rechnen mit derselben.</summary>
    static int Beside(IReadOnlyList<Site> sites, int junction, JunctionNodeEntry n) =>
        n.Road ?? (n.Direct is [var other, _] && sites[other].Entry.Span is null ? Roads.Index.Number(Math.Max(junction, other)) : Roads.Index.Number(junction));

    static Vector2 Right(Vector3 d) => Vector2.Normalize(new(-d.Z, d.X));

    /// <summary>Quer zum Rand nach außen an seinem Punkt <paramref name="i"/>, in Ecken in der Mitte.</summary>
    static Vector2 Outward(Vector3[] rim, int i)
    {
        static Vector3 Flat(Vector3 d) => new Vector3(d.X, 0, d.Z) is var f && f.LengthSquared() > 1e-10f ? Vector3.Normalize(f) : default;
        // Tangente des Kreises durch die drei Punkte: In Bögen zeigen so alle Spalten auf denselben Mittelpunkt
        Vector3 a = Flat(rim[i] - rim[i - 1]), b = Flat(rim[i + 1] - rim[i]), c = a * Vector3.Distance(rim[i + 1], rim[i]) + b * Vector3.Distance(rim[i], rim[i - 1]);
        return Right(c.LengthSquared() > 1e-4f ? c : a != default ? a : b);
    }
}

/// <summary>Materialien der Kreuzungen: die der deutschen Straßenvorlagen, damit Prefab und Straße gleich aussehen. Eingebaut sind die Pfade des
/// Grundspiels 1.61; mit <c>--game</c> liest der Writer sie aus dem installierten Spiel.</summary>
public sealed record Materials(string Asphalt, string Line, string Shoulder, string Edge, string Gravel, string GravelEdge, string Solid, string Earth, string EarthShoulder, string Dirt, string Walk, string Gutter)
{
    public static readonly Materials BuiltIn = new("/automat/d3/d3aef5fb94829cd7.mat", "/automat/67/672a03c6ba2f0402.mat", "/automat/92/9209881f3e782aff.mat",
        "/automat/d1/d1db8b7df91598de.mat", "/automat/23/236572a7aacaf9c3.mat", "/automat/cb/cb3a77de591419d7.mat", "/automat/40/408526e9278658d1.mat",
        "/automat/48/4846cdcef4a914ac.mat", "/automat/19/1999e732448c47cf.mat", "/automat/60/60bec8969712f8b5.mat", "/automat/b9/b9ff8933f41feb83.mat", "/automat/01/011c1ae8d506336f.mat");

    const string Look = "ger_1", Road = "/road_template/ger/ger_road_1.pmd", Verge = "/road_template/ger/ger_shoulder_15.pmd", Walks = "/road_template/ger/ger_sidewalk_15.pmd",
        Field = "/prefab2/cross_temp/at/at_r1_x_r1_t_minim_field_tmpl.pmd", 
        Track = "/road_template/ger/ger_r1_minim_dirt.pmd", TrackVerge = "/prefab2/corners/ger/ger_r1_x_r1_minim_field_t_sh.pmd", TrackMouth = "/prefab2/cross_temp/ger/ger_r1_x_r1_minim_field_t.pmd";

    /// <summary>Aus den Modellen des Spiels; <paramref name="read"/> liefert den Inhalt einer Datei oder null. Null, wenn eins fehlt oder anders aufgebaut ist.</summary>
    public static Materials? Find(Func<string, byte[]?> read)
    {
        string[]? Of(string path, int least) => read(path) is { } b && ModelFile.MaterialsOf(b, Look) is { } m && m.Length >= least ? m : null;
        return Of(Road, 2) is { } r && Of(Verge, 3) is { } v && Of(Field, 6) is { } f && Of(Track, 2) is { } t && Of(TrackVerge, 3) is { } w && Of(TrackMouth, 4) is { } d && Of(Walks, 2) is { } g
            ? new(r[1], r[0], v[2], v[1], f[4], f[5], v[0], t[1], w[2], d[3], g[0], g[1]) : null;
    }
}
