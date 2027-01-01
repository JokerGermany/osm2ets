// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text;

namespace Osm2Ets.Writer;

/// <summary>Eigene Texturen und Materialien: unkomprimierte .dds mit Verkleinerungsstufen, .tobj und .mat.</summary>
internal static class Textures
{
    /// <summary>Schreibt name.dds, .tobj und .mat; <paramref name="folder"/> ist der Pfad des Ordners im Mod, <paramref name="rgba"/> ein Quadrat.</summary>
    public static void Save(string dir, string folder, string name, int size, byte[] rgba)
    {
        File.WriteAllBytes(Path.Combine(dir, name + ".dds"), Dds(size, rgba));
        File.WriteAllBytes(Path.Combine(dir, name + ".tobj"), Tobj($"/{folder}/{name}.dds"));
        File.WriteAllText(Path.Combine(dir, name + ".mat"), Mat($"/{folder}/{name}.tobj"), new UTF8Encoding(false));
    }

    /// <summary>Glattes Material mit gekachelter Textur.</summary>
    static string Mat(string tobj) => $$"""
        effect : "eut2.dif.spec.rfx" {
        	additional_ambient : 0.000000
        	diffuse : { 1.000000 , 1.000000 , 1.000000 }
        	reflection : 0.000000
        	shininess : 20.000000
        	specular : { 0.050000 , 0.050000 , 0.050000 }
        	texture : "texture_base" {
        		source : "{{tobj}}"
        		u_address : repeat
        		v_address : repeat
        	}
        }

        """.ReplaceLineEndings("\n");

    static byte[] Tobj(string dds)
    {
        byte[] head = [1, 10, 177, 112, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 3, 3, 3, 0, 2, 2, 0, 0, 0, 0, 0, 1, 0, 0];
        return [.. head, .. BitConverter.GetBytes((ulong)dds.Length), .. Encoding.ASCII.GetBytes(dds)];
    }

    static byte[] Dds(int size, byte[] rgba)
    {
        int levels = 1 + (int)Math.Log2(size);
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write("DDS "u8);
        foreach (int x in new[] { 124, 0x2100F, size, size, size * 4, 0, levels }) w.Write(x);
        for (int i = 0; i < 11; i++) w.Write(0);
        foreach (uint x in new[] { 32u, 0x41u, 0u, 32u, 0xFF0000u, 0xFF00u, 0xFFu, 0xFF000000u, 0x401008u, 0u, 0u, 0u, 0u }) w.Write(x);
        for (int n = size; ; n /= 2)
        {
            for (int i = 0; i < n * n * 4; i += 4) { w.Write(rgba[i + 2]); w.Write(rgba[i + 1]); w.Write(rgba[i]); w.Write(rgba[i + 3]); }
            if (n == 1) break;
            int h = n / 2; var half = new byte[h * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < h; x++)
                    for (int c = 0; c < 4; c++) { int o = (y * 2 * n + x * 2) * 4 + c; half[(y * h + x) * 4 + c] = (byte)((rgba[o] + rgba[o + 4] + rgba[o + n * 4] + rgba[o + n * 4 + 4] + 2) / 4); }
            rgba = half;
        }
        w.Flush();
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ Beton

    public const int ConcreteSize = 512;

    /// <summary>Sichtbeton einer Kachel von 5 m: vier Schalungstafeln mit Fugen und Ankerlöchern, fleckig, mit leichten Laufspuren. Geht an allen Seiten in sich über.</summary>
    public static byte[] Concrete()
    {
        const int N = ConcreteSize, Panel = N / 2; const float Px = 5f / N;
        var rnd = new Random(8080030); var res = new byte[N * N * 4];
        // glattes Rauschen −1…1 mit a × b Zellen je Kachel
        Func<int, int, float> Noise(int a, int b)
        {
            var v = new float[a * b]; for (int i = 0; i < v.Length; i++) v[i] = 2 * (float)rnd.NextDouble() - 1;
            return (x, y) =>
            {
                float fx = (float)x * a / N, fy = (float)y * b / N; int i = (int)fx, j = (int)fy; float u = fx - i, w = fy - j; u *= u * (3 - 2 * u); w *= w * (3 - 2 * w);
                float V(int p, int q) => v[(q % b) * a + p % a];
                return (V(i, j) * (1 - u) + V(i + 1, j) * u) * (1 - w) + (V(i, j + 1) * (1 - u) + V(i + 1, j + 1) * u) * w;
            };
        }
        Func<int, int, float> large = Noise(5, 5), middle = Noise(17, 17), small = Noise(64, 64), streaks = Noise(90, 4);
        float[] tone = [2.5f, -2, -1.5f, 3];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int px = x % Panel, py = y % Panel;
                float g = tone[x / Panel + 2 * (y / Panel)] + 5 * large(x, y) + 4 * middle(x, y) + 3 * small(x, y) + 3 * streaks(x, y) + 9 * ((float)rnd.NextDouble() - 0.5f);
                float joint = MathF.Min(MathF.Min(px, Panel - 1 - px), MathF.Min(py, Panel - 1 - py)) * Px;     // m bis zur Fuge
                if (joint < 0.012f) g -= 26; else if (joint < 0.03f) g -= 6;
                // je Tafel vier Ankerlöcher
                float hx = MathF.Abs(MathF.Abs(px - Panel / 2f) - Panel / 4f), hy = MathF.Abs(MathF.Abs(py - Panel / 2f) - Panel / 4f), hole = MathF.Sqrt(hx * hx + hy * hy) * Px;
                if (hole < 0.03f) g -= 34; else if (hole < 0.045f) g -= 9;
                int o = (y * N + x) * 4;
                res[o] = (byte)Math.Clamp(125 + g, 0, 255); res[o + 1] = (byte)Math.Clamp(122 + g, 0, 255); res[o + 2] = (byte)Math.Clamp(115 + g, 0, 255); res[o + 3] = 255;
            }
        return res;
    }
}
