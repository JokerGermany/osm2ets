// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Mesh = Osm2Ets.Writer.HeightSignModel.Mesh;

namespace Osm2Ets.Writer;

/// <summary>Farben einer Tankstellen-Marke (#RRGGBB).</summary>
public sealed class FuelBrandSpec
{
    public string Match { get; set; } = "";
    public string Band { get; set; } = "#E8E8E6";
    public string Stripe { get; set; } = "#3C6E8F";
    public string Plate { get; set; } = "#3C6E8F";
    public string Text { get; set; } = "#FFFFFF";
    /// <summary>Tafel hinter einem Bild aus logos.jsonc.</summary>
    public string LogoPlate { get; set; } = "#FFFFFF";
}

/// <summary>
/// Eigene Modelle für Tankstellen: Dach über den Zapfsäulen und Mast an der Straße, in den Farben der Marke und mit ihrem Namen in schlichter Schrift.
/// Die Zapfsäulen des Spiels (<see cref="FuelRoofs"/>) haben kein Dach, und seine Marken sind erfunden. Bilder von Logos liegen nicht bei; mit --logos
/// lädt der Writer sie wie bei den Firmen (<see cref="Logos"/>). Dateien: model/osm2ets/fuel_*.pmd/.pmg, def/world/model.osm2ets.sii.
/// </summary>
public static class FuelBrand
{
    public const string DefFile = "model.osm2ets.sii";
    /// <summary>Unterkante des Dachs (m, wie bei SCS), Höhe der Blende, Breite und Höhe des Masts.</summary>
    public const float Under = 5.0f, Fascia = 1.0f, TotemWidth = 2.0f, TotemHeight = 6.0f;
    const float Foot = -0.6f, Post = 0.16f;
    const int Size = 512;
    const string White = "#EDEDEA", Grey = "#9A9D9F";

    /// <summary>Ein Modell: Länge entlang x, Breite entlang z, Stützen [x, z]; ohne Maße der Mast.</summary>
    public sealed record Shape(string Label, FuelBrandSpec Colors, float Length, float Width, Vector2[] Posts)
    {
        public bool Mast => Length <= 0;
        /// <summary>Name aus dem Inhalt: Karten im selben Mod stören sich nicht.</summary>
        public string Token { get; } = "osm_f" + Hash(string.Create(CultureInfo.InvariantCulture,
            $"{Label}|{Colors.Band}{Colors.Stripe}{Colors.Plate}{Colors.Text}|{Length:0.0}x{Width:0.0}|{string.Join(";", Posts.Select(p => $"{p.X:0.0},{p.Y:0.0}"))}"));
        internal string PlateName => "fuel_plate_" + Hash($"{Label}|{Colors.Plate}{Colors.Text}{Colors.LogoPlate}");
        public (Vector3 Min, Vector3 Max) Bounds()
        {
            var h = Mast ? new Vector2(TotemWidth / 2, 0.25f) : new Vector2(Length, Width) / 2 + new Vector2(0.05f);
            return (new(-h.X, Foot, -h.Y), new(h.X, Mast ? TotemHeight : Under + Fascia, h.Y));
        }
    }

    static string Hash(string s)
    {
        uint h = 2166136261; foreach (byte b in Encoding.UTF8.GetBytes(s)) h = (h ^ b) * 16777619;
        var c = new char[6]; for (int i = 0; i < 6; i++) { c[i] = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(h % 36)]; h /= 36; }
        return new(c);
    }

    /// <summary>Marke zu brand/name aus OSM: ganze Wörter, sonst neutrale Farben.</summary>
    public static (string Label, FuelBrandSpec Colors) Find(IReadOnlyList<FuelBrandSpec>? brands, string? name)
    {
        var spec = name is null ? null : brands?.FirstOrDefault(b => $" {Junctions.Plain(name)} ".Contains($" {Junctions.Plain(b.Match)} "));
        return (Label(name), spec ?? new());
    }

    /// <summary>Schrift: Großbuchstaben, Ziffern, Leerzeichen und Strich; lange Namen nur das erste Wort.</summary>
    internal static string Label(string? name)
    {
        var s = (name ?? "").ToUpperInvariant().Replace("Ä", "AE").Replace("Ö", "OE").Replace("Ü", "UE").Replace("ß", "SS");
        s = Regex.Replace(Regex.Replace(s, "[^A-Z0-9 -]", " "), " +", " ").Trim();
        if (s.Length > 14) s = s.Split(' ')[0];
        return s.Length is 0 or > 14 ? "TANKSTELLE" : s;
    }

    public static Shape Canopy((string Label, FuelBrandSpec Colors) b, float length, float width, IEnumerable<Vector2> posts)
        => new(b.Label, b.Colors, MathF.Round(length, 1), MathF.Round(width, 1), [.. posts.Select(p => new Vector2(MathF.Round(p.X, 1), MathF.Round(p.Y, 1)))]);
    public static Shape Totem((string Label, FuelBrandSpec Colors) b) => new(b.Label, b.Colors, 0, 0, []);

    /// <summary>Teile mit ihrer Farbe; null: die Tafel.</summary>
    internal static List<(string? Color, Mesh Mesh)> Parts(Shape s)
    {
        Mesh band = new(), stripe = new(), white = new(), grey = new(), plate = new();
        // Vierseitiger Mantel und waagrechte Flächen
        static void Quad(Mesh m, Vector3 c, Vector3 r, Vector3 u, Vector3 n)
        {
            int a = m.Add(c - r - u, n, new(0, 1)), b = m.Add(c + r - u, n, new(1, 1)), d = m.Add(c + r + u, n, new(1, 0)), e = m.Add(c - r + u, n, new(0, 0));
            m.Tri(a, b, d); m.Tri(a, d, e);
        }
        static void Sides(Mesh m, Vector2 at, float hx, float hz, float y0, float y1)
        {
            foreach (var n in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            {
                var r = Vector3.Cross(Vector3.UnitY, n);
                Quad(m, new Vector3(at.X, (y0 + y1) / 2, at.Y) + n * (n.X != 0 ? hx : hz), r * (n.X != 0 ? hz : hx), Vector3.UnitY * ((y1 - y0) / 2), n);
            }
        }
        static void Flat(Mesh m, Vector2 at, float hx, float hz, float y, float up) =>
            Quad(m, new(at.X, y, at.Y), Vector3.UnitX * hx, -Vector3.UnitZ * (hz * up), Vector3.UnitY * up);
        void Plate(Vector3 c, Vector3 n, float w) => Quad(plate, c + n * 0.03f, Vector3.Cross(Vector3.UnitY, n) * (w / 2), Vector3.UnitY * (w / 4), n);

        if (s.Mast)
        {
            const float Hx = TotemWidth / 2, Hz = 0.18f, Low = 1.2f, Mid = TotemHeight - 1.6f;
            Sides(grey, default, Hx * 0.9f, Hz * 0.8f, Foot, Low); Sides(white, default, Hx, Hz, Low, Mid - 0.2f); Flat(white, default, Hx, Hz, Low, -1);
            Sides(stripe, default, Hx, Hz, Mid - 0.2f, Mid); Sides(band, default, Hx, Hz, Mid, TotemHeight); Flat(band, default, Hx, Hz, TotemHeight, 1);
            foreach (int k in new[] { 1, -1 }) Plate(new(0, (Mid + TotemHeight) / 2, k * Hz), Vector3.UnitZ * k, TotemWidth - 0.2f);
        }
        else
        {
            float hx = s.Length / 2, hz = s.Width / 2;
            Sides(stripe, default, hx, hz, Under, Under + 0.25f); Sides(band, default, hx, hz, Under + 0.25f, Under + Fascia);
            Flat(white, default, hx, hz, Under, -1); Flat(white, default, hx, hz, Under + Fascia, 1);
            foreach (var p in s.Posts) Sides(grey, p, Post, Post, Foot, Under);
            foreach (int k in new[] { 1, -1 })
            {
                Plate(new(0, Under + Fascia / 2, k * hz), Vector3.UnitZ * k, 1.8f);
                Plate(new(k * hx, Under + Fascia / 2, 0), Vector3.UnitX * k, 1.8f);
            }
        }
        return [.. new (string?, Mesh)[] { (null, plate), (s.Colors.Band, band), (s.Colors.Stripe, stripe), (White, white), (Grey, grey) }.Where(p => p.Item2.I.Count > 0)];
    }

    /// <summary>Schreibt Modelle, Bilder und die Definition aller Tankstellen-Modelle, die im Mod liegen (auch von anderen Karten). Rückgabe: Meldungen.</summary>
    public static List<string> Write(string modRoot, string defDir, IEnumerable<Shape> shapes, IReadOnlyList<Logos.Entry> logos, string cacheDir)
    {
        var notes = new List<string>(); var done = new HashSet<string>();
        var dir = Path.Combine([modRoot, .. HeightSignModel.Folder.Split('/')]); Directory.CreateDirectory(dir);
        string Texture(string name, int size, Func<byte[]> rgba)
        {
            if (done.Add(name))
            {
                File.WriteAllBytes(Path.Combine(dir, name + ".dds"), Logos.Dds(size, size, rgba(), mips: true));
                File.WriteAllBytes(Path.Combine(dir, name + ".tobj"), Logos.Tobj($"/{HeightSignModel.Folder}/{name}.dds", mips: true));
                File.WriteAllText(Path.Combine(dir, name + ".mat"), HeightSignModel.Mat(name), new UTF8Encoding(false));
            }
            return $"/{HeightSignModel.Folder}/{name}.mat";
        }
        byte[] PlateImage(Shape s)
        {
            var words = $" {Junctions.Plain(s.Label)} ";
            if (logos.FirstOrDefault(l => words.Contains($" {Junctions.Plain(l.Match)} ")) is { } logo)
                try
                {
                    var (w, h, rgba) = Logos.DecodePng(Logos.Fetch(logo.Source, cacheDir));
                    notes.Add($"„{s.Label}“: Logo aus {logo.Source}");
                    return OnPlate(Logos.Fit(w, h, rgba, Size - 40, Size / 2 - 40), Rgb(s.Colors.LogoPlate));
                }
                catch (Exception ex) { notes.Add($"„{s.Label}“: Logo nicht geladen ({ex.Message}), Schrift"); }
            else notes.Add($"„{s.Label}“: Farben und Schrift, kein Logo in der Liste");
            return Face(s.Label, Rgb(s.Colors.Plate), Rgb(s.Colors.Text));
        }
        foreach (var s in shapes)
        {
            var parts = Parts(s);
            var mats = parts.Select(p => p.Color is { } c ? Texture("fuel_color_" + c.TrimStart('#').ToLowerInvariant(), 8, () => Solid(Rgb(c)))
                : Texture(s.PlateName, Size, () => PlateImage(s))).ToArray();
            var file = Path.Combine(dir, "fuel_" + s.Token["osm_f".Length..]);
            File.WriteAllBytes(file + ".pmd", HeightSignModel.Pmd(mats));
            File.WriteAllBytes(file + ".pmg", HeightSignModel.Pmg([.. parts.Select(p => p.Mesh)]));
        }
        var world = Path.Combine(defDir, "world"); Directory.CreateDirectory(world);
        var all = Directory.EnumerateFiles(dir, "fuel_*.pmd").Select(f => Path.GetFileNameWithoutExtension(f)["fuel_".Length..]).Order(StringComparer.Ordinal);
        File.WriteAllText(Path.Combine(world, DefFile), "SiiNunit\n{\n# Tankstellen, erzeugt von osm2ets\n" + string.Concat(all.Select(k =>
            $"model_def : model.osm_f{k}\n{{\n\tmodel_desc: \"/{HeightSignModel.Folder}/fuel_{k}.pmd\"\n\tname: \"fuel station {k} (osm2ets)\"\n}}\n\n")) + "}\n", new UTF8Encoding(false));
        return notes;
    }

    internal static Vector3 Rgb(string hex)
    {
        int v = int.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new(v >> 16 & 255, v >> 8 & 255, v & 255);
    }

    static byte[] Solid(Vector3 c) => [.. Enumerable.Repeat(new[] { (byte)c.X, (byte)c.Y, (byte)c.Z, (byte)255 }, 64).SelectMany(x => x)];

    /// <summary>Bild (Rand 20) auf deckender Tafel; die Tafel ist doppelt so breit wie hoch, das Bild quadratisch: jede Zeile zweimal.</summary>
    static byte[] OnPlate(byte[] img, Vector3 back)
    {
        var res = new byte[Size * Size * 4]; const int W = Size - 40, H = Size / 2 - 40;
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++)
        {
            int sx = x - 20, sy = y / 2 - 20, o = (y * Size + x) * 4; var c = back;
            if (sx is >= 0 and < W && sy is >= 0 and < H)
            {
                int i = (sy * W + sx) * 4; c = Vector3.Lerp(back, new(img[i], img[i + 1], img[i + 2]), img[i + 3] / 255f);
            }
            (res[o], res[o + 1], res[o + 2], res[o + 3]) = ((byte)MathF.Round(c.X), (byte)MathF.Round(c.Y), (byte)MathF.Round(c.Z), 255);
        }
        return res;
    }

    /// <summary>Name in schlichter Schrift, so groß wie es passt.</summary>
    public static byte[] Face(string text, Vector3 back, Vector3 front)
    {
        const float Stroke = 0.17f, Gap = 0.3f; var lines = new List<Vector2[]>(); float x = 0;
        foreach (char ch in text)
        {
            var (w, l) = HeightSignModel.Glyph(ch);
            lines.AddRange(l.Select(p => p.Select(q => new Vector2(x + q.X, q.Y - 0.5f)).ToArray())); x += w + Gap;
        }
        float wide = x - Gap; foreach (var l in lines) for (int i = 0; i < l.Length; i++) l[i].X -= wide / 2;
        // Tafel 2 × 1: Schrift höchstens 0,55 hoch und 1,75 breit
        float scale = MathF.Min(0.55f, 1.75f / (wide + Stroke)); var res = new byte[Size * Size * 4];
        for (int py = 0; py < Size; py++) for (int px = 0; px < Size; px++)
        {
            var p = new Vector2((px + 0.5f) / Size * 2 - 1, 0.5f - (py + 0.5f) / Size) / scale; float d = float.MaxValue;
            foreach (var l in lines)
                for (int i = 0; i + 1 < l.Length; i++)
                {
                    var ab = l[i + 1] - l[i]; float l2 = ab.LengthSquared();
                    d = MathF.Min(d, Vector2.Distance(p, l[i] + ab * (l2 < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - l[i], ab) / l2, 0, 1))));
                }
            // Kante über etwa ein Bildpunkt geglättet
            float a = Math.Clamp(0.5f - (d - Stroke / 2) * scale * Size / 2, 0, 1); var c = Vector3.Lerp(back, front, a); int o = (py * Size + px) * 4;
            (res[o], res[o + 1], res[o + 2], res[o + 3]) = ((byte)MathF.Round(c.X), (byte)MathF.Round(c.Y), (byte)MathF.Round(c.Z), 255);
        }
        return res;
    }
}
