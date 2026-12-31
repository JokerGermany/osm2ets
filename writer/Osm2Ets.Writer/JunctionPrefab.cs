// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
using System.Numerics;
using System.Text.Json;
using TruckLib;
using TruckLib.Models;
using TruckLib.Models.Ppd;

namespace Osm2Ets.Writer;

/// <summary>
/// Writes a junction from junctions.py as prefab: model (.pmd/.pmg) and descriptor (.ppd). A junction of the base game serves as
/// container for the file structure only; all its meshes, nodes, curves and points are replaced. No game file is copied, materials
/// are referenced by path.
/// </summary>
internal static class JunctionPrefab
{
    const string Template = "/prefab/cross/road2_x_road1_sidewalk_all_4m";

    /// <summary>Base game materials with one UV layer. Those with a second one ("weight.weight") stay invisible on a mesh without tex_coord_1.</summary>
    public static readonly Dictionary<string, string> Materials = new()
    {
        ["asphalt"] = "/material/road/asphalt.mat",
        ["kerb"] = "/material/road/kerb_tile.mat",
        ["sidewalk"] = "/material/road/small_block_pavement.mat",
        ["shoulder"] = "/material/road/asphalt.mat",
    };

    public static (PrefabDescriptor Ppd, Model Model) Create(JsonElement junction, IFileSystem game) => (Descriptor(junction, game), Mesh(junction, game));

    // ---- model -------------------------------------------------------------------------------------------------------

    static Model Mesh(JsonElement junction, IFileSystem game)
    {
        var m = Model.Open(Template + ".pmd", game);
        // The game treats only parts whose name starts with "coll" as solid.
        Part visible = m.Parts.Single(p => p.Name == (Token)"vis"), solid = m.Parts.Single(p => p.Name == (Token)"coll");
        Piece likeVisible = visible.Pieces[0], likeSolid = solid.Pieces[0];
        visible.Pieces.Clear();
        solid.Pieces.Clear();
        var look = m.Looks[0];
        m.Looks.Clear();
        look.Name = "def";
        look.Materials.Clear();
        m.Looks.Add(look);
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var mesh in junction.GetProperty("meshes").EnumerateObject())
        {
            uint material = (uint)look.Materials.Count;
            look.Materials.Add(Materials[mesh.Name]);
            foreach (var (part, like) in new[] { (visible, likeVisible), (solid, likeSolid) })
            {
                var p = ToPiece(like, mesh.Value, material);
                part.Pieces.Add(p);
                low = Vector3.Min(low, p.BoundingBox.Start);
                high = Vector3.Max(high, p.BoundingBox.End);
            }
        }
        m.BoundingBox = new AxisAlignedBox { Start = low, End = high };
        m.BoundingBoxCenter = (low + high) / 2;
        m.BoundingBoxDiagonalSize = (high - low).Length() / 2;
        return m;
    }

    static Piece ToPiece(Piece like, JsonElement mesh, uint material)
    {
        var vertices = mesh.GetProperty("vertices").EnumerateArray().Select(e =>
        {
            var q = e.EnumerateArray().Select(x => x.GetSingle()).ToArray();     // x y z, u v, alpha, normal
            return new Vertex(new(q[0], q[1], q[2]), new(q[6], q[7], q[8])) { Color = Color.FromArgb((int)q[5], 128, 128, 128), TextureCoordinates = [new(q[3], q[4])] };
        }).ToList();
        if (vertices.Count > ushort.MaxValue) throw new InvalidDataException("junction mesh has too many vertices");
        var triangles = mesh.GetProperty("triangles").EnumerateArray().Select(t => new Triangle { A = t[0].GetUInt16(), B = t[1].GetUInt16(), C = t[2].GetUInt16() }).ToList();
        Vector3 low = vertices.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position)), high = vertices.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
        return new Piece
        {
            TextureCoordinateWidth = like.TextureCoordinateWidth, TextureCoordinateMask = like.TextureCoordinateMask, Material = material,
            UseTangents = like.UseTangents, UseSecondaryColor = like.UseSecondaryColor, UseTextureCoordinates = like.UseTextureCoordinates,
            UseBoneIndexes = like.UseBoneIndexes, UseBoneWeights = like.UseBoneWeights, Vertices = vertices, Triangles = triangles,
            BoundingBox = new AxisAlignedBox { Start = low, End = high }, BoundingBoxCenter = (low + high) / 2, BoundingBoxDiagonalSize = (high - low).Length() / 2,
        };
    }

    // ---- descriptor --------------------------------------------------------------------------------------------------

    static PrefabDescriptor Descriptor(JsonElement junction, IFileSystem game)
    {
        var d = PrefabDescriptor.Open(Template + ".ppd", game);
        d.Nodes.Clear(); d.NavCurves.Clear(); d.Signs.Clear(); d.Semaphores.Clear(); d.SpawnPoints.Clear();
        d.MapPoints.Clear(); d.TriggerPoints.Clear(); d.Intersections.Clear(); d.NavNodes.Clear();

        var nodes = junction.GetProperty("nodes").EnumerateArray().ToArray();
        var lanes = junction.GetProperty("lanes");
        for (int i = 0; i < nodes.Length; i++)
        {
            var c = new ControlNode
            {
                Position = Flat(nodes[i].GetProperty("position")), Direction = Flat(nodes[i].GetProperty("direction")),
                InputLines = Eight(lanes[i].GetProperty("in")), OutputLines = Eight(lanes[i].GetProperty("out")),
            };
            var terrain = nodes[i].GetProperty("terrain").EnumerateArray().Select(q => new TerrainPoint { Position = new(q[0].GetSingle(), q[1].GetSingle(), q[2].GetSingle()), Normal = Vector3.UnitY }).ToList();
            if (terrain.Count > 1) c.TerrainPoints[0] = terrain;
            d.Nodes.Add(c);
        }
        int number = 0;
        foreach (var q in junction.GetProperty("curves").EnumerateArray())
        {
            var c = new NavCurve
            {
                Name = "c" + number++, StartPosition = Flat(q.GetProperty("p0")), EndPosition = Flat(q.GetProperty("p1")),
                StartRotation = Rotation(q.GetProperty("d0")), EndRotation = Rotation(q.GetProperty("d1")), Length = q.GetProperty("length").GetSingle(),
                SemaphoreId = -1, NavNodeIndex = q.GetProperty("nav_node").GetUInt32(), AllowedVehicles = AllowedVehicles.AllVehicles,
                Blinker = q.GetProperty("blinker").GetInt32() switch { 2 => BlinkerType.RightBlinker, 3 => BlinkerType.LeftBlinker, _ => BlinkerType.NoBlinker },
                PriorityModifier = (Nibble)q.GetProperty("priority").GetInt32(),
            };
            var l = q.GetProperty("leads");
            c.LeadsToNodes = ((byte)l[0].GetInt32(), (byte)l[1].GetInt32(), (byte)l[2].GetInt32(), (byte)l[3].GetInt32());
            foreach (var x in q.GetProperty("next").EnumerateArray()) c.NextLines.Add(x.GetInt32());
            foreach (var x in q.GetProperty("previous").EnumerateArray()) c.PreviousLines.Add(x.GetInt32());
            d.NavCurves.Add(c);
        }
        foreach (var q in junction.GetProperty("nav_nodes").EnumerateArray())
        {
            var k = new NavNode { Type = q.GetProperty("type").GetString() == "physical" ? NavNodeType.PhysicalNode : NavNodeType.AiNode, Index = q.GetProperty("index").GetUInt16() };
            foreach (var x in q.GetProperty("connections").EnumerateArray())
            {
                var c = new NavNodeConnectionInfo { TargetNodeIndex = x.GetProperty("to").GetUInt16(), Length = x.GetProperty("length").GetSingle() };
                foreach (var y in x.GetProperty("curves").EnumerateArray()) c.CurveIndices.Add(y.GetUInt16());
                k.Connections.Add(c);
            }
            d.NavNodes.Add(k);
        }
        foreach (var x in junction.GetProperty("conflicts").EnumerateArray())
            d.Intersections.Add(new Intersection { CurveId = x[0].GetUInt32(), Position = x[1].GetSingle(), Radius = x[2].GetSingle(), Flags = new FlagField(x[3].GetUInt32()) });
        MapPoints(d);
        return d;
    }

    /// <summary>Lines on the in-game map: every arm to the point where the axes of the arms meet (least squares). With the mean of the nodes instead, the GPS line had a kink at every arm.</summary>
    static void MapPoints(PrefabDescriptor d)
    {
        int n = d.Nodes.Count;
        foreach (var c in d.Nodes) d.MapPoints.Add(new MapPoint { Position = c.Position, RoadSize = RoadSize.Auto, RoadOffset = RoadOffset.Meters0 });
        var mean = d.Nodes.Aggregate(Vector3.Zero, (s, c) => s + c.Position) / n;
        var middle = mean;
        double xx = 0, xz = 0, zz = 0, bx = 0, bz = 0, reach = 0;
        foreach (var c in d.Nodes)
        {
            var u = Vector3.Normalize(c.Direction);
            double nx = -u.Z, nz = u.X, k = nx * c.Position.X + nz * c.Position.Z;
            xx += nx * nx; xz += nx * nz; zz += nz * nz; bx += nx * k; bz += nz * k;
            reach = Math.Max(reach, (c.Position - mean).Length());
        }
        double det = xx * zz - xz * xz;
        if (det > .05 * n)
        {
            var x = new Vector3((float)((bx * zz - bz * xz) / det), mean.Y, (float)((bz * xx - bx * xz) / det));
            if ((x - mean).Length() < reach * .7) middle = x;
        }
        for (int i = 0, before = -1; i < n; i += 4)      // a map point takes at most six neighbours
        {
            int own = d.MapPoints.Count;
            var m = new MapPoint { Position = middle, RoadSize = RoadSize.Auto, RoadOffset = RoadOffset.Meters0, ExtValue = 254 };
            for (int k = i; k < Math.Min(n, i + 4); k++) { m.Neighbors.Add(k); d.MapPoints[k].Neighbors.Add(own); }
            if (before >= 0) { m.Neighbors.Add(before); d.MapPoints[before].Neighbors.Add(own); }
            before = own;
            d.MapPoints.Add(m);
        }
    }

    static Vector3 Flat(JsonElement e) => new(e[0].GetSingle(), 0, e[1].GetSingle());
    static int[] Eight(JsonElement a) { var r = Enumerable.Repeat(-1, 8).ToArray(); int i = 0; foreach (var x in a.EnumerateArray()) r[i++] = x.GetInt32(); return r; }
    static Quaternion Rotation(JsonElement d) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-d[0].GetSingle(), -d[1].GetSingle()));
}
