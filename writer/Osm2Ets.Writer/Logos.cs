using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Osm2Ets.Writer;

/// <summary>
/// Firmenlogos für Firmen mit echtem Namen (Option <c>--logos &lt;datei&gt;</c>, z. B. die mitgelieferte logos.jsonc).
/// Die Datei nennt je Firmenname nur die Bildquelle (URL oder lokale PNG-Datei) – die Logos selbst (Markenzeichen)
/// kommen nicht ins Repository. Beim Erzeugen lädt der Writer das PNG, setzt es mittig auf eine transparente Fläche
/// von <see cref="Width"/>×<see cref="Height"/> und schreibt es wie die SCS-Logos in das Mod:
/// material/ui/company/small/&lt;firma&gt;.mat (Effekt ui.rfx, Aufbau wie stokes.mat), .tobj und .dds (unkomprimiert
/// BGRA, ohne Mipmaps). Die Bildgröße der SCS-Logos ist nicht vermessen (deren .dds war nicht entpackbar).
/// </summary>
public static class Logos
{
    public const int Width = 256, Height = 128;

    public sealed record Entry(string Match, string Source);

    public static List<Entry> Load(string path)
    {
        var text = string.Join("\n", File.ReadAllLines(path).Select(l => Regex.Replace(l, @"^\s*//.*$", "")));
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return doc.RootElement.GetProperty("logos").EnumerateArray()
            .Select(e => new Entry(e.GetProperty("match").GetString()!, e.GetProperty("source").GetString()!)).ToList();
    }

    /// <summary>Eintrag zu einem Namen, nur ganze Wörter („jet“ passt nicht zu „Jetter“).</summary>
    public static Entry? Find(IEnumerable<Entry> entries, string name)
    {
        var words = $" {Junctions.Plain(name)} ";
        return entries.FirstOrDefault(x => words.Contains($" {Junctions.Plain(x.Match)} "));
    }

    /// <summary>Schreibt die Logos aller passenden Firmen; Rückgabe: geschriebene Logos, Meldungen.</summary>
    public static (int Written, List<string> Notes) Write(string modRoot, IEnumerable<Junctions.RealCompany> companies,
                                                           List<Entry> entries, string cacheDir)
    {
        var notes = new List<string>();
        int n = 0;
        foreach (var rc in companies)
        {
            var e = Find(entries, rc.Name);
            if (e is null) { notes.Add($"{rc.Token} „{rc.Name}“: kein Logo in der Liste"); continue; }
            try
            {
                var png = Fetch(e.Source, cacheDir);
                var (w, h, rgba) = DecodePng(png);
                var fit = Fit(w, h, rgba, Width, Height);
                var dir = Path.Combine(modRoot, "material", "ui", "company", "small");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, rc.Token + ".dds"), Dds(Width, Height, fit));
                File.WriteAllBytes(Path.Combine(dir, rc.Token + ".tobj"), Tobj($"/material/ui/company/small/{rc.Token}.dds"));
                File.WriteAllText(Path.Combine(dir, rc.Token + ".mat"), Mat(rc.Token), new UTF8Encoding(false));
                notes.Add($"{rc.Token} „{rc.Name}“: Logo aus {e.Source} ({w}×{h} → {Width}×{Height})");
                n++;
            }
            catch (Exception ex) { notes.Add($"{rc.Token} „{rc.Name}“: Logo nicht geladen ({ex.Message})"); }
        }
        return (n, notes);
    }

    internal static byte[] Fetch(string source, string cacheDir)
    {
        if (!source.StartsWith("http://") && !source.StartsWith("https://")) return File.ReadAllBytes(source);
        Directory.CreateDirectory(cacheDir);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16];
        var cached = Path.Combine(cacheDir, key + ".png");
        if (File.Exists(cached)) return File.ReadAllBytes(cached);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // Wikimedia verlangt einen aussagekräftigen User-Agent
        http.DefaultRequestHeaders.UserAgent.ParseAdd("osm2ets-writer/0.1 (+https://github.com/JokerGermany/osm2ets)");
        var bytes = http.GetByteArrayAsync(source).GetAwaiter().GetResult();
        File.WriteAllBytes(cached, bytes);
        return bytes;
    }

    public static string Mat(string token) =>
        "effect : \"ui.rfx\" {\n\ttexture : \"texture\" {\n\t\tsource : \"" + token + ".tobj\"\n" +
        "\t\tu_address : clamp\n\t\tv_address : clamp\n\t\tmip_filter : none\n\t}\n}\n";

    /// <summary>.tobj wie die SCS-Logos (Kopf 40 Bytes, danach Länge und Pfad der .dds).</summary>
    public static byte[] Tobj(string ddsPath, bool mips = false)
    {
        byte[] head = [1, 10, 177, 112, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                       1, 0, 0, 0, 2, 0, 3, 3, 2, 0, 2, 2, 0, 0, 0, 0, 0, 1, 0, 0];
        if (mips) head[28] = 3;     // Verkleinerungsstufen: Vorgabe des Spiels statt keine
        var p = Encoding.ASCII.GetBytes(ddsPath);
        var res = new byte[head.Length + 8 + p.Length];
        head.CopyTo(res, 0);
        BitConverter.GetBytes((ulong)p.Length).CopyTo(res, head.Length);
        p.CopyTo(res, head.Length + 8);
        return res;
    }

    /// <summary>Unkomprimierte DDS (A8R8G8B8). <paramref name="rgba"/>: Zeilen von oben. mips: mit allen Verkleinerungsstufen
    /// (nur quadratische Bilder mit einer Zweierpotenz als Seite, deckend).</summary>
    public static byte[] Dds(int w, int h, byte[] rgba, bool mips = false)
    {
        int levels = mips ? 1 + (int)MathF.Round(MathF.Log2(w)) : 1;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("DDS "));
        bw.Write(124); bw.Write(0x1 | 0x2 | 0x4 | 0x8 | 0x1000 | (mips ? 0x20000 : 0)); bw.Write(h); bw.Write(w); bw.Write(w * 4);
        bw.Write(0); bw.Write(mips ? levels : 0);
        for (int i = 0; i < 11; i++) bw.Write(0);
        bw.Write(32); bw.Write(0x1 | 0x40); bw.Write(0); bw.Write(32);
        bw.Write(0x00FF0000); bw.Write(0x0000FF00); bw.Write(0x000000FF); unchecked { bw.Write((int)0xFF000000); }
        bw.Write(mips ? 0x401008 : 0x1000); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        for (int l = 0; l < levels; l++)
        {
            for (int i = 0; i < w * h; i++)
            {
                bw.Write(rgba[i * 4 + 2]); bw.Write(rgba[i * 4 + 1]); bw.Write(rgba[i * 4]); bw.Write(rgba[i * 4 + 3]);
            }
            if (l + 1 == levels) break;
            var half = new byte[w * h];
            for (int y = 0; y < h / 2; y++) for (int x = 0; x < w / 2; x++) for (int c = 0; c < 4; c++)
            {
                int o = (y * 2 * w + x * 2) * 4 + c;
                half[(y * (w / 2) + x) * 4 + c] = (byte)((rgba[o] + rgba[o + 4] + rgba[o + w * 4] + rgba[o + w * 4 + 4] + 2) / 4);
            }
            rgba = half; w /= 2; h /= 2;
        }
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>Bild mittig und seitengerecht in tw×th einpassen (Flächenmittel, vormultipliziertes Alpha), Rest transparent.</summary>
    public static byte[] Fit(int w, int h, byte[] src, int tw, int th)
    {
        float s = MathF.Min((float)tw / w, (float)th / h);
        int dw = Math.Max(1, (int)MathF.Round(w * s)), dh = Math.Max(1, (int)MathF.Round(h * s));
        int ox = (tw - dw) / 2, oy = (th - dh) / 2;
        var dst = new byte[tw * th * 4];
        for (int y = 0; y < dh; y++)
            for (int x = 0; x < dw; x++)
            {
                float x0 = x / s, x1 = (x + 1) / s, y0 = y / s, y1 = (y + 1) / s;
                double r = 0, g = 0, b = 0, a = 0, wsum = 0;
                for (int sy = (int)y0; sy < Math.Min(h, (int)MathF.Ceiling(y1)); sy++)
                    for (int sx = (int)x0; sx < Math.Min(w, (int)MathF.Ceiling(x1)); sx++)
                    {
                        double wx = Math.Min(sx + 1, x1) - Math.Max(sx, x0), wy = Math.Min(sy + 1, y1) - Math.Max(sy, y0);
                        double wt = Math.Max(0, wx) * Math.Max(0, wy);
                        int i = (sy * w + sx) * 4;
                        double al = src[i + 3] / 255.0;
                        r += src[i] * al * wt; g += src[i + 1] * al * wt; b += src[i + 2] * al * wt; a += al * wt; wsum += wt;
                    }
                int o = ((y + oy) * tw + x + ox) * 4;
                if (wsum <= 0 || a <= 0) continue;
                dst[o] = (byte)Math.Round(r / a); dst[o + 1] = (byte)Math.Round(g / a); dst[o + 2] = (byte)Math.Round(b / a);
                dst[o + 3] = (byte)Math.Round(255 * a / wsum);
            }
        return dst;
    }

    /// <summary>PNG lesen (nicht interlaced; Graustufen, RGB, Palette, mit Alpha; Bittiefe 8, Palette auch 1/2/4).</summary>
    public static (int W, int H, byte[] Rgba) DecodePng(byte[] data)
    {
        if (data.Length < 8 || data[0] != 0x89 || data[1] != (byte)'P') throw new InvalidDataException("keine PNG-Datei");
        int pos = 8, w = 0, h = 0, depth = 0, ctype = 0, inter = 0;
        byte[]? pal = null, trns = null;
        using var idat = new MemoryStream();
        while (pos + 8 <= data.Length)
        {
            int len = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
            var type = Encoding.ASCII.GetString(data, pos + 4, 4);
            int d = pos + 8;
            switch (type)
            {
                case "IHDR":
                    w = (data[d] << 24) | (data[d + 1] << 16) | (data[d + 2] << 8) | data[d + 3];
                    h = (data[d + 4] << 24) | (data[d + 5] << 16) | (data[d + 6] << 8) | data[d + 7];
                    depth = data[d + 8]; ctype = data[d + 9]; inter = data[d + 12];
                    break;
                case "PLTE": pal = data[d..(d + len)]; break;
                case "tRNS": trns = data[d..(d + len)]; break;
                case "IDAT": idat.Write(data, d, len); break;
            }
            if (type == "IEND") break;
            pos = d + len + 4;
        }
        if (inter != 0) throw new InvalidDataException("PNG mit Zeilensprung (interlaced) nicht unterstützt");
        if (ctype != 3 && depth != 8) throw new InvalidDataException($"PNG-Bittiefe {depth} nicht unterstützt");
        int ch = ctype switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException($"PNG-Farbtyp {ctype}") };
        int bpp = Math.Max(1, ch * depth / 8);
        int stride = (w * ch * depth + 7) / 8;
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new byte[(stride + 1) * h];
        int read = 0;
        while (read < raw.Length) { int k = z.Read(raw, read, raw.Length - read); if (k <= 0) break; read += k; }
        var cur = new byte[stride]; var prev = new byte[stride];
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int f = raw[y * (stride + 1)];
            Array.Copy(raw, y * (stride + 1) + 1, cur, 0, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] = f switch
                {
                    1 => (byte)(cur[i] + a), 2 => (byte)(cur[i] + b), 3 => (byte)(cur[i] + ((a + b) >> 1)),
                    4 => (byte)(cur[i] + Paeth(a, b, c)), _ => cur[i]
                };
            }
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                switch (ctype)
                {
                    case 0: rgba[o] = rgba[o + 1] = rgba[o + 2] = cur[x]; rgba[o + 3] = 255; break;
                    case 4: rgba[o] = rgba[o + 1] = rgba[o + 2] = cur[x * 2]; rgba[o + 3] = cur[x * 2 + 1]; break;
                    case 2: rgba[o] = cur[x * 3]; rgba[o + 1] = cur[x * 3 + 1]; rgba[o + 2] = cur[x * 3 + 2]; rgba[o + 3] = 255; break;
                    case 6: Array.Copy(cur, x * 4, rgba, o, 4); break;
                    case 3:
                        int idx = depth == 8 ? cur[x] : (cur[x * depth / 8] >> (8 - depth - (x * depth) % 8)) & ((1 << depth) - 1);
                        rgba[o] = pal![idx * 3]; rgba[o + 1] = pal[idx * 3 + 1]; rgba[o + 2] = pal[idx * 3 + 2];
                        rgba[o + 3] = trns is not null && idx < trns.Length ? trns[idx] : (byte)255;
                        break;
                }
            }
            (cur, prev) = (prev, cur);
        }
        return (w, h, rgba);

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
