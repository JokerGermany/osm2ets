// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using TruckLib;

namespace Osm2Ets.Writer;

/// <summary>
/// Eigene Modelle schreiben (.pmd Fassung 4, .pmg Fassung 0x15): ein Look und eine Variante „default“, Stücke mit keiner, einer oder zwei
/// Bildlagen. Aufbau wie in TruckLib.Models und gemessen an den Modellen des Spiels.
/// </summary>
internal static class ModelFile
{
    /// <summary>Teile, deren Name mit „coll“ beginnt, sind für das Spiel feste Körper, die anderen sichtbar.</summary>
    public const string Solid = "coll_base", Visible = "vis";

    /// <summary>Übergang zum Gelände am Knoten <paramref name="node"/>: In Teilen dieses Namens zeigt das Spiel in der ersten Bildlage das Geländematerial des
    /// Knotens (so in rund 2700 Prefabs des Spiels), in anderen und beim zweiten
    /// Stück eines Teils bleibt dort ein grüner Platzhalter. Erde bekommt deshalb wie in den Eckmodellen des Spiels einen eigenen Teil.</summary>
    public static string Transition(int node, bool earth = false) => $"tran_{node}{(earth ? "_dirt" : "")}";

    public readonly record struct Vertex(Vector3 Position, Vector3 Normal, uint Colour = 0xFF808080, Vector2 Image = default, Vector2 Second = default);

    /// <summary>Netz mit einem Material; <paramref name="layers"/>: Bildlagen.</summary>
    public sealed class Piece(string part, string material, int layers)
    {
        public readonly string Part = part, Material = material;
        public readonly int Layers = layers;
        public readonly List<Vertex> Vertices = [];
        public readonly List<ushort> Triangles = [];
        public int Stride => 28 + 8 * Layers;

        /// <summary>Dreieck, von der Seite der Normale aus im Uhrzeigersinn (so in den Modellen des Spiels); entartete fallen weg.</summary>
        public void Add(int a, int b, int c)
        {
            var turn = Vector3.Cross(Vertices[b].Position - Vertices[a].Position, Vertices[c].Position - Vertices[a].Position);
            if (turn.LengthSquared() < 1e-10f) return;
            if (Vector3.Dot(turn, Vertices[a].Normal) > 0) (b, c) = (c, b);
            Triangles.Add((ushort)a); Triangles.Add((ushort)b); Triangles.Add((ushort)c);
        }
    }

    /// <summary>Schreibt <paramref name="path"/>.pmd und .pmg. Stücke desselben Teils stehen hintereinander.</summary>
    public static void Save(string path, IReadOnlyList<Piece> pieces)
    {
        if (pieces.FirstOrDefault(p => p.Vertices.Count > ushort.MaxValue) is { } big) throw new InvalidDataException($"{path}: {big.Vertices.Count} Punkte in einem Stück");
        File.WriteAllBytes(path + ".pmd", Pmd(pieces));
        File.WriteAllBytes(path + ".pmg", Pmg(pieces));
    }

    internal static byte[] Pmd(IReadOnlyList<Piece> pieces) => Bytes(w =>
    {
        // Kopf, Look, Variante, Teile, Eigenschaft „visible“ je Teil (Kopf und Wert), Verweise auf die Materialien und deren Pfade
        int parts = pieces.Select(p => p.Part).Distinct().Count();
        const int Look = 64, Variant = Look + 8, Part = Variant + 8;
        int head = Part + 8 * parts, value = head + 16 * parts, refs = value + 4 * parts, text = refs + 4 * pieces.Count;
        var names = pieces.Select(p => Encoding.ASCII.GetBytes(p.Material + "\0")).ToArray();
        foreach (int x in new[] { 4, pieces.Count, 1, 0, 1, parts, parts, 4 * parts, names.Sum(n => n.Length), Look, Variant, Part, value, head, refs, text }) w.Write(x);
        w.Write(((Token)"default").Value); w.Write(((Token)"default").Value);
        for (int i = 0; i < parts; i++) { w.Write(i); w.Write(i + 1); }
        for (int i = 0; i < parts; i++) { w.Write(((Token)"visible").Value); w.Write(0); w.Write(4 * i); }
        for (int i = 0; i < parts; i++) w.Write(1);
        foreach (var n in names) { w.Write(text); text += n.Length; }
        foreach (var n in names) w.Write(n);
    });

    internal static byte[] Pmg(IReadOnlyList<Piece> pieces) => Bytes(w =>
    {
        const int Start = 112;
        var parts = pieces.GroupBy(p => p.Part).Select(g => (Name: g.Key, Count: g.Count(), First: pieces.TakeWhile(p => p.Part != g.Key).Count())).ToList();
        if (parts.Any(p => pieces.Skip(p.First).Take(p.Count).Any(q => q.Part != p.Name))) throw new ArgumentException("Teile nicht zusammenhängend");
        int list = Start + 24 * parts.Count, verts = list + 100 * pieces.Count, tris = verts + pieces.Sum(p => p.Vertices.Count * p.Stride), size = 2 * pieces.Sum(p => p.Triangles.Count);
        w.Write((byte)0x15); w.Write("gmP"u8);
        w.Write(pieces.Count); w.Write(parts.Count); w.Write(0); w.Write(0); w.Write(0); w.Write(0UL);
        Box(w, pieces.SelectMany(p => p.Vertices));
        foreach (int x in new[] { Start, Start, list, list, verts, 0, verts, tris - verts, tris, size }) w.Write(x);
        foreach (var p in parts) { w.Write(((Token)p.Name).Value); w.Write(p.Count); w.Write(p.First); w.Write(0); w.Write(0); }
        int v = verts, t = tris;
        for (int m = 0; m < pieces.Count; m++)
        {
            var p = pieces[m];
            w.Write(p.Triangles.Count); w.Write(p.Vertices.Count);
            w.Write(p.Layers switch { 0 => 0xFFFFFFFFu, 1 => 0xFFFFFFF0u, _ => 0xFFFFFF10u }); w.Write(p.Layers); w.Write(m);
            Box(w, p.Vertices); w.Write(p.Stride);
            // Lage, Normale, Bild, Farbe; keine zweite Farbe, Tangenten und Knochen
            foreach (int x in new[] { v, v + 12, p.Layers > 0 ? v + 28 : -1, v + 24, -1, -1, -1, -1, t }) w.Write(x);
            v += p.Vertices.Count * p.Stride; t += 2 * p.Triangles.Count;
        }
        foreach (var p in pieces)
            foreach (var q in p.Vertices)
            {
                Write(w, q.Position); Write(w, q.Normal); w.Write(q.Colour);
                if (p.Layers > 0) { w.Write(q.Image.X); w.Write(q.Image.Y); }
                if (p.Layers > 1) { w.Write(q.Second.X); w.Write(q.Second.Y); }
            }
        foreach (ushort i in pieces.SelectMany(p => p.Triangles)) w.Write(i);
    });

    /// <summary>Materialpfade eines Looks aus einer .pmd; null ohne diesen Look.</summary>
    public static string[]? MaterialsOf(byte[] pmd, string look)
    {
        int At(int i) => BitConverter.ToInt32(pmd, i);
        if (At(0) != 4) throw new InvalidDataException($".pmd Fassung {At(0)} (erwartet 4)");
        int count = At(4), looks = At(8), names = At(36), refs = At(56);
        int k = Enumerable.Range(0, looks).FirstOrDefault(i => BitConverter.ToUInt64(pmd, names + 8 * i) == ((Token)look).Value, -1);
        return k < 0 ? null : [.. Enumerable.Range(count * k, count).Select(i => At(refs + 4 * i)).Select(a => Encoding.ASCII.GetString(pmd, a, Array.IndexOf(pmd, (byte)0, a) - a))];
    }

    static byte[] Bytes(Action<BinaryWriter> f)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms)) f(w);
        return ms.ToArray();
    }

    static void Write(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }

    /// <summary>Mitte, Halbmesser und Ecken der Hülle.</summary>
    static void Box(BinaryWriter w, IEnumerable<Vertex> vertices)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var v in vertices) { lo = Vector3.Min(lo, v.Position); hi = Vector3.Max(hi, v.Position); }
        Write(w, (lo + hi) / 2); w.Write(Vector3.Distance(lo, hi) / 2); Write(w, lo); Write(w, hi);
    }
}
