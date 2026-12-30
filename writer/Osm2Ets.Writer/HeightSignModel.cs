// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;
using TruckLib;

namespace Osm2Ets.Writer;

/// <summary>
/// Eigenes Modell für „Verbot für Fahrzeuge über angegebener Höhe“ (Zeichen 265): Unter den Schildern des Spiels ist keins mit Zahl.
/// Je Höhe entstehen im Mod model/osm2ets/max_height_38.pmd/.pmg (Scheibe 60 cm, Mitte 2,4 m hoch, an einem Mast) und das Bild dazu,
/// für alle zusammen def/world/sign.osm2ets.sii. Bild und Modell sind hier gerechnet, nichts davon stammt aus dem Spiel.
/// Aufbau der .pmd/.pmg wie TruckLib.Models (Fassung 4 und 0x15), Bildseite nach +z: gegen die Fahrtrichtung des Knotens.
/// </summary>
public static class HeightSignModel
{
    public const string Folder = "model/osm2ets", DefFile = "sign.osm2ets.sii";
    /// <summary>Scheibe: Halbmesser und Höhe der Mitte (m).</summary>
    public const float Radius = 0.3f, Centre = 2.4f;
    const float Pole = 0.03f, Foot = -0.6f;     // Mast bis unter den Boden: Schilder stehen auch am Hang
    const int Size = 256;

    /// <summary>Höhe auf dem Schild in Dezimetern: abgerundet, sonst passt ein Lkw nicht durch.</summary>
    public static int Decimetres(double metres) => (int)Math.Floor(metres * 10 + 1e-6);
    public static string Token(string prefix, int dm) => prefix + dm.ToString(CultureInfo.InvariantCulture);
    public static string Text(int dm) => $"{dm / 10},{dm % 10}m";
    static string Name(int dm) => $"max_height_{dm.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Schreibt Modelle und Bilder der Höhen und die Definition aller Höhen, die im Mod liegen (auch von anderen Karten).</summary>
    public static int Write(string modRoot, string defDir, string prefix, IEnumerable<int> heights)
    {
        var dir = Path.Combine([modRoot, .. Folder.Split('/')]); Directory.CreateDirectory(dir);
        void Texture(string name, int size, byte[] rgba)
        {
            File.WriteAllBytes(Path.Combine(dir, name + ".dds"), Logos.Dds(size, size, rgba, mips: true));
            File.WriteAllBytes(Path.Combine(dir, name + ".tobj"), Logos.Tobj($"/{Folder}/{name}.dds", mips: true));
            File.WriteAllText(Path.Combine(dir, name + ".mat"), Mat(name), new UTF8Encoding(false));
        }
        Texture("max_height_grey", 8, Enumerable.Repeat(new byte[] { 150, 153, 155, 255 }, 64).SelectMany(x => x).ToArray());
        foreach (int dm in heights)
        {
            Texture(Name(dm), Size, Face(Text(dm)));
            File.WriteAllBytes(Path.Combine(dir, Name(dm) + ".pmd"), Pmd($"/{Folder}/{Name(dm)}.mat", $"/{Folder}/max_height_grey.mat"));
            File.WriteAllBytes(Path.Combine(dir, Name(dm) + ".pmg"), Pmg());
        }
        var all = Directory.EnumerateFiles(dir, "max_height_*.pmd").Select(f => Path.GetFileNameWithoutExtension(f)["max_height_".Length..])
            .Where(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).Order().ToList();
        var world = Path.Combine(defDir, "world"); Directory.CreateDirectory(world);
        File.WriteAllText(Path.Combine(world, DefFile), Def(prefix, all), new UTF8Encoding(false));
        return all.Count;
    }

    public static string Def(string prefix, IEnumerable<int> heights)
    {
        var sb = new StringBuilder("SiiNunit\n{\n# Zeichen 265 mit Höhe, erzeugt von osm2ets\n");
        foreach (int dm in heights)
            sb.Append($"sign_model : sign.{Token(prefix, dm)}\n{{\n\tsign_name: \"max height {dm / 10}.{dm % 10} m de (osm2ets)\"\n")
              .Append($"\tmodel_desc: \"/{Folder}/{Name(dm)}.pmd\"\n\tlook_name: default\n\tcategory: \"signs/osm2ets\"\n\tdynamic: false\n\tdrop_sun_shadows: 1\n}}\n\n");
        return sb.Append("}\n").ToString();
    }

    internal static string Mat(string name) =>
        "effect : \"eut2.dif.spec.rfx\" {\n\tadditional_ambient : 0.000000\n\tdiffuse : { 1.000000 , 1.000000 , 1.000000 }\n\treflection : 0.000000\n" +
        "\tshininess : 20.000000\n\tspecular : { 0.100000 , 0.100000 , 0.100000 }\n\ttexture : \"texture_base\" {\n" +
        $"\t\tsource : \"/{Folder}/{name}.tobj\"\n\t\tu_address : clamp\n\t\tv_address : clamp\n\t}}\n}}\n";

    // ---- Modell ------------------------------------------------------------------------------------------------------

    /// <summary>Teil mit einem Material: Punkte (Ort, Normale, Bild) und Dreiecke.</summary>
    internal sealed class Mesh
    {
        public readonly List<(Vector3 P, Vector3 N, Vector2 T)> V = [];
        public readonly List<ushort> I = [];
        /// <summary>Farbe einzelner Punkte, wo sie von <see cref="Colour"/> abweicht.</summary>
        public readonly Dictionary<int, uint> Tint = [];
        /// <summary>Farbe der Punkte (ABGR); Teile ohne Bildkoordinaten (28 statt 36 Bytes je Punkt).</summary>
        public uint Colour = 0xFF7F7F7F; public bool Plain;
        public int Stride => Plain ? 28 : 36;
        /// <summary>Teil des Modells. Teile, deren Name mit „coll“ beginnt, sind für das Spiel feste Körper (so in den SCS Blender Tools und allen Kreuzungen des Spiels).</summary>
        public string Part = "defaultpart";
        public int Add(Vector3 p, Vector3 n, Vector2 t, uint? colour = null) { V.Add((p, n, t)); if (colour is { } c) Tint[V.Count - 1] = c; return V.Count - 1; }
        /// <summary>Dreieck, von der Seite der Normale aus im Uhrzeigersinn (so in den Modellen des Spiels).</summary>
        public void Tri(int a, int b, int c)
        {
            bool cw = Vector3.Dot(Vector3.Cross(V[b].P - V[a].P, V[c].P - V[a].P), V[a].N) < 0;
            I.Add((ushort)a); I.Add((ushort)(cw ? b : c)); I.Add((ushort)(cw ? c : b));
        }
        public void Disc(Vector3 c, float r, Vector3 n, int m, Vector3 up)
        {
            var right = Vector3.Cross(up, n); int first = V.Count;
            for (int i = 0; i < m; i++)
            {
                var (s, k) = MathF.SinCos(i * MathF.Tau / m);
                Add(c + (right * k + up * s) * r, n, new(0.5f + 0.5f * k, 0.5f - 0.5f * s));
            }
            for (int i = 1; i + 1 < m; i++) Tri(first, first + i, first + i + 1);
        }
    }

    static Mesh[] Parts()
    {
        var face = new Mesh(); face.Disc(new(0, Centre, Pole + 0.008f), Radius, Vector3.UnitZ, 40, Vector3.UnitY);
        var grey = new Mesh(); grey.Disc(new(0, Centre, Pole + 0.004f), Radius, -Vector3.UnitZ, 40, Vector3.UnitY);
        float top = Centre + Radius * 0.8f; const int M = 10; var mid = new Vector2(0.5f);
        for (int i = 0; i < M; i++)
        {
            (float s0, float k0) = MathF.SinCos(i * MathF.Tau / M); (float s1, float k1) = MathF.SinCos((i + 1) * MathF.Tau / M);
            Vector3 a = new(k0, 0, s0), b = new(k1, 0, s1);
            int p = grey.Add(a * Pole + Vector3.UnitY * Foot, a, mid), q = grey.Add(b * Pole + Vector3.UnitY * Foot, b, mid),
                r = grey.Add(b * Pole + Vector3.UnitY * top, b, mid), t = grey.Add(a * Pole + Vector3.UnitY * top, a, mid);
            grey.Tri(p, q, r); grey.Tri(p, r, t);
        }
        grey.Disc(new(0, top, 0), Pole, Vector3.UnitY, M, Vector3.UnitZ);
        return [face, grey];
    }

    static void Box(BinaryWriter w, IEnumerable<Vector3> points)
    {
        var l = points.ToList(); Vector3 lo = l.Aggregate(Vector3.Min), hi = l.Aggregate(Vector3.Max), c = (lo + hi) / 2;
        Write(w, c); w.Write(l.Max(p => Vector3.Distance(p, c))); Write(w, lo); Write(w, hi);
    }
    static void Write(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    static byte[] Bytes(Action<BinaryWriter> f) { using var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) f(w); return ms.ToArray(); }
    static ulong Tok(string s) => ((Token)s).Value;

    public static byte[] Pmg() => Pmg(Parts());

    /// <summary>.pmg aus Teilen, Reihenfolge wie die Materialien der .pmd.</summary>
    internal static byte[] Pmg(IReadOnlyList<Mesh> parts) => Bytes(w =>
    {
        const int Start = 112;
        var names = parts.Select(p => p.Part).Distinct().ToList(); var first = names.Select(n => parts.TakeWhile(p => p.Part != n).Count()).ToList();
        if (names.Where((n, i) => parts.Skip(first[i]).TakeWhile(p => p.Part == n).Count() != parts.Count(p => p.Part == n)).Any()) throw new ArgumentException("Teile nicht zusammenhängend");
        int pieces = Start + 24 * names.Count, verts = pieces + parts.Count * 100, tris = verts + parts.Sum(p => p.V.Count * p.Stride);
        w.Write((byte)0x15); w.Write("gmP"u8);
        w.Write(parts.Count); w.Write(names.Count); w.Write(0); w.Write(0); w.Write(0); w.Write(0UL);
        Box(w, parts.SelectMany(p => p.V).Select(v => v.P));
        int size = parts.Sum(p => p.I.Count) * 2;
        foreach (int x in new[] { Start, Start, pieces, pieces, verts, 0, verts, tris - verts, tris, size }) w.Write(x);
        for (int i = 0; i < names.Count; i++) { w.Write(Tok(names[i])); w.Write(parts.Count(p => p.Part == names[i])); w.Write(first[i]); w.Write(0); w.Write(0); }
        int v0 = verts, t0 = tris;
        for (int m = 0; m < parts.Count; m++)
        {
            var p = parts[m];
            w.Write(p.I.Count); w.Write(p.V.Count); w.Write(p.Plain ? 0xFFFFFFFFu : 0xFFFFFFF0u); w.Write(p.Plain ? 0 : 1); w.Write(m);
            Box(w, p.V.Select(v => v.P)); w.Write(p.Stride);
            foreach (int x in new[] { v0, v0 + 12, p.Plain ? -1 : v0 + 28, v0 + 24, -1, -1, -1, -1, t0 }) w.Write(x);
            v0 += p.V.Count * p.Stride; t0 += p.I.Count * 2;
        }
        foreach (var p in parts) for (int i = 0; i < p.V.Count; i++) { var (pos, n, uv) = p.V[i]; Write(w, pos); Write(w, n); w.Write(p.Tint.GetValueOrDefault(i, p.Colour)); if (!p.Plain) { w.Write(uv.X); w.Write(uv.Y); } }
        foreach (ushort i in parts.SelectMany(p => p.I)) w.Write(i);
    });

    public static byte[] Pmd(params string[] materials) => Pmd(1, materials);

    /// <summary>.pmd mit einem Look, einer Variante und <paramref name="parts"/> sichtbaren Teilen (Namen und Reihenfolge stehen in der .pmg).</summary>
    internal static byte[] Pmd(int parts, string[] materials) => Bytes(w =>
    {
        // Kopf 64 Bytes, dann Look, Variante, Teil, Eigenschaft „visible“ (Kopf und Wert), Verweise auf die Materialien
        const int Look = 64, Variant = 72, Part = 80; int Attr = Part + 8 * parts, Value = Attr + 16 * parts, Paths = Value + 4 * parts, text = Paths + 4 * materials.Length;
        var names = materials.Select(m => Encoding.ASCII.GetBytes(m + "\0")).ToArray();
        foreach (int x in new[] { 4, materials.Length, 1, 0, 1, parts, parts, 4 * parts, names.Sum(n => n.Length), Look, Variant, Part, Value, Attr, Paths, text }) w.Write(x);
        w.Write(Tok("default")); w.Write(Tok("default")); for (int i = 0; i < parts; i++) { w.Write(i); w.Write(i + 1); }
        for (int i = 0; i < parts; i++) { w.Write(Tok("visible")); w.Write(0); w.Write(4 * i); }
        for (int i = 0; i < parts; i++) w.Write(1);
        foreach (var n in names) { w.Write(text); text += n.Length; }
        foreach (var n in names) w.Write(n);
    });

    // ---- Bild --------------------------------------------------------------------------------------------------------

    /// <summary>Ziffern, Komma und m als Striche (Höhe 1, y nach oben, Strichmitte).</summary>
    internal static (float Width, List<Vector2[]> Lines) Glyph(char c)
    {
        const float B = 0.5f;   // Breite der Ziffern
        static Vector2[] Arc(float x, float y, float rx, float ry, float from, float to)
            => Enumerable.Range(0, 17).Select(i => (from + (to - from) * i / 16) * MathF.PI / 180).Select(a => new Vector2(x + rx * MathF.Cos(a), y + ry * MathF.Sin(a))).ToArray();
        return c switch
        {
            '0' => (B, [[.. Arc(.25f, .75f, .25f, .25f, 0, 180), .. Arc(.25f, .25f, .25f, .25f, 180, 360), new(.5f, .75f)]]),
            '1' => (.3f, [[new(0, .72f), new(.28f, 1), new(.28f, 0)]]),
            '2' => (B, [[.. Arc(.25f, .75f, .25f, .25f, 170, -30), new(0, 0), new(.5f, 0)]]),
            '3' => (B, [[.. Arc(.25f, .76f, .23f, .24f, 160, -90)], [.. Arc(.25f, .26f, .25f, .26f, 90, -160)]]),
            '4' => (B, [[new(.3f, 1), new(0, .27f), new(.52f, .27f)], [new(.38f, .5f), new(.38f, 0)]]),
            '5' => (B, [[new(.46f, 1), new(.06f, 1), new(.03f, .54f), .. Arc(.25f, .31f, .25f, .31f, 130, -155)]]),
            '6' => (B, [[new(.36f, 1), .. Arc(.25f, .29f, .25f, .29f, 155, 515)]]),
            '7' => (B, [[new(0, 1), new(.5f, 1), new(.16f, 0)]]),
            '8' => (B, [[.. Arc(.25f, .77f, .21f, .23f, 0, 360)], [.. Arc(.25f, .27f, .25f, .27f, 0, 360)]]),
            '9' => (B, [[new(.14f, 0), .. Arc(.25f, .71f, .25f, .29f, -25, 335)]]),
            ',' => (.06f, [[new(.05f, .02f), new(0, -.14f)]]),
            'm' => (.7f, [[new(0, 0), new(0, .65f)], [new(0, .4f), .. Arc(.175f, .47f, .175f, .18f, 180, 0), new(.35f, 0)], [new(.35f, .4f), .. Arc(.525f, .47f, .175f, .18f, 180, 0), new(.7f, 0)]]),
            // Großbuchstaben (Namen an Tankstellen, FuelBrand)
            'A' => (.6f, [[new(0, 0), new(.3f, 1), new(.6f, 0)], [new(.1f, .33f), new(.5f, .33f)]]),
            'B' => (B, [[new(0, 0), new(0, 1), new(.24f, 1), .. Arc(.24f, .76f, .22f, .24f, 90, -90), new(0, .52f)], [new(.24f, .52f), .. Arc(.24f, .26f, .26f, .26f, 90, -90), new(0, 0)]]),
            'C' => (.55f, [[.. Arc(.3f, .7f, .3f, .3f, 35, 180), .. Arc(.3f, .3f, .3f, .3f, 180, 325)]]),
            'D' => (.55f, [[new(0, 0), new(0, 1), new(.2f, 1), .. Arc(.2f, .65f, .35f, .35f, 90, 0), .. Arc(.2f, .35f, .35f, .35f, 0, -90), new(0, 0)]]),
            'E' => (.46f, [[new(.46f, 1), new(0, 1), new(0, 0), new(.46f, 0)], [new(0, .52f), new(.4f, .52f)]]),
            'F' => (.44f, [[new(.44f, 1), new(0, 1), new(0, 0)], [new(0, .52f), new(.38f, .52f)]]),
            'G' => (.58f, [[.. Arc(.3f, .7f, .3f, .3f, 35, 180), .. Arc(.3f, .3f, .3f, .3f, 180, 360), new(.6f, .48f), new(.34f, .48f)]]),
            'H' => (.54f, [[new(0, 0), new(0, 1)], [new(.54f, 0), new(.54f, 1)], [new(0, .52f), new(.54f, .52f)]]),
            'I' => (.02f, [[new(.01f, 0), new(.01f, 1)]]),
            'J' => (.4f, [[new(.4f, 1), new(.4f, .22f), .. Arc(.2f, .22f, .2f, .22f, 0, -170)]]),
            'K' => (.52f, [[new(0, 0), new(0, 1)], [new(.5f, 1), new(0, .4f)], [new(.17f, .6f), new(.52f, 0)]]),
            'L' => (.44f, [[new(0, 1), new(0, 0), new(.44f, 0)]]),
            'M' => (.68f, [[new(0, 0), new(0, 1), new(.34f, .3f), new(.68f, 1), new(.68f, 0)]]),
            'N' => (.55f, [[new(0, 0), new(0, 1), new(.55f, 0), new(.55f, 1)]]),
            'O' => (.6f, [[.. Arc(.3f, .7f, .3f, .3f, 0, 180), .. Arc(.3f, .3f, .3f, .3f, 180, 360), new(.6f, .7f)]]),
            'P' => (B, [[new(0, 0), new(0, 1), new(.24f, 1), .. Arc(.24f, .73f, .26f, .27f, 90, -90), new(0, .46f)]]),
            'Q' => (.6f, [[.. Arc(.3f, .7f, .3f, .3f, 0, 180), .. Arc(.3f, .3f, .3f, .3f, 180, 360), new(.6f, .7f)], [new(.38f, .22f), new(.62f, -.04f)]]),
            'R' => (.52f, [[new(0, 0), new(0, 1), new(.24f, 1), .. Arc(.24f, .74f, .26f, .26f, 90, -90), new(0, .48f)], [new(.26f, .48f), new(.52f, 0)]]),
            'S' => (B, [[.. Arc(.25f, .75f, .24f, .25f, 25, 270), .. Arc(.25f, .25f, .25f, .25f, 90, -155)]]),
            'T' => (.52f, [[new(0, 1), new(.52f, 1)], [new(.26f, 1), new(.26f, 0)]]),
            'U' => (.54f, [[new(0, 1), .. Arc(.27f, .27f, .27f, .27f, 180, 360), new(.54f, 1)]]),
            'V' => (.58f, [[new(0, 1), new(.29f, 0), new(.58f, 1)]]),
            'W' => (.8f, [[new(0, 1), new(.2f, 0), new(.4f, .75f), new(.6f, 0), new(.8f, 1)]]),
            'X' => (.55f, [[new(0, 0), new(.55f, 1)], [new(0, 1), new(.55f, 0)]]),
            'Y' => (.56f, [[new(0, 1), new(.28f, .48f), new(.56f, 1)], [new(.28f, .48f), new(.28f, 0)]]),
            'Z' => (.52f, [[new(0, 1), new(.52f, 1), new(0, 0), new(.52f, 0)]]),
            '-' => (.3f, [[new(0, .48f), new(.3f, .48f)]]),
            ' ' => (.25f, []),
            _ => throw new ArgumentOutOfRangeException(nameof(c), c, null),
        };
    }

    /// <summary>Zeichen 265: roter Ring, zwei schwarze Dreiecke, dazwischen die Höhe. Zeilen von oben, RGBA.</summary>
    public static byte[] Face(string text)
    {
        // Koordinaten: Halbmesser 1, y nach oben
        const float High = 0.44f, Stroke = 0.075f, Gap = 0.12f;
        var lines = new List<Vector2[]>(); float x = 0;
        foreach (char c in text)
        {
            if (c == 'm') x += Gap * 0.4f;
            float h = High * (c == 'm' ? 0.8f : 1); var (w, l) = Glyph(c);
            lines.AddRange(l.Select(p => p.Select(q => new Vector2(x + q.X * h, q.Y * h - High / 2)).ToArray()));
            x += w * h + Gap;
        }
        float shift = (x - Gap) / 2; var white = new Vector3(245, 245, 242); var red = new Vector3(190, 20, 28); var black = new Vector3(16, 16, 18);
        float Text(Vector2 p)
        {
            float d = float.MaxValue; p.X += shift;
            foreach (var l in lines)
                for (int i = 0; i + 1 < l.Length; i++)
                {
                    var ab = l[i + 1] - l[i]; float l2 = ab.LengthSquared();
                    d = MathF.Min(d, Vector2.Distance(p, l[i] + ab * (l2 < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - l[i], ab) / l2, 0, 1))));
                }
            return d - Stroke / 2;
        }
        Vector3 At(Vector2 p)
        {
            float r = p.Length(), y = MathF.Abs(p.Y);
            if (r > 0.965f) return white;
            if (r > 0.77f) return red;
            if (y is > 0.34f and < 0.62f && MathF.Abs(p.X) < (y - 0.34f) * 0.6f) return black;      // Spitzen zur Zahl
            return Text(p) < 0 ? black : white;
        }
        var res = new byte[Size * Size * 4]; const int Sub = 4;
        for (int py = 0; py < Size; py++)
            for (int px = 0; px < Size; px++)
            {
                var sum = Vector3.Zero;
                for (int k = 0; k < Sub * Sub; k++)
                    sum += At(new((px + (k % Sub + 0.5f) / Sub) * 2 / Size - 1, 1 - (py + (k / Sub + 0.5f) / Sub) * 2 / Size));
                sum /= Sub * Sub; int o = (py * Size + px) * 4;
                res[o] = (byte)MathF.Round(sum.X); res[o + 1] = (byte)MathF.Round(sum.Y); res[o + 2] = (byte)MathF.Round(sum.Z); res[o + 3] = 255;
            }
        return res;
    }
}
