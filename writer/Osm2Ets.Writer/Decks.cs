// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Brücken, für deren Spurzahl das Spiel keine Straße und damit keinen Überbau hat: Die Fahrbahn besteht aus eigenen Prefabs (osm2ets/spans.py), hier
/// entsteht der Überbau darunter als Modell in der Breite der Fahrbahn – Platte mit Kappen, Geländer und Widerlager. Stützen und Gelände kommen wie
/// bei den übrigen Brücken aus <see cref="Bridges"/> und <see cref="Roads.Index"/>.
/// </summary>
public static class Decks
{
    /// <summary>Breite der Kappen, Höhe ihrer Oberkante, Höhe der Stirnseite, Dicke der Platte, so weit rückt ihre Unterseite ein (m).</summary>
    internal const float Cap = 1.25f, Kerb = 0.12f, Fascia = 0.5f, Thick = 1.5f, Inset = 1.2f;
    /// <summary>Oberkante der Fahrbahnplatte neben den Kappen, Geländer: Höhe, Abstand vom Rand der Kappe, Abstand der Pfosten, Zahl der Holme (m).</summary>
    const float Low = -0.05f, Rail = 1.05f, RailIn = 0.25f, Post = 2f; const int Bars = 5;
    /// <summary>Vorderkante der Widerlager hinter dem Ende der Brücke, Länge eines Modells, Abstand der Querschnitte, Kachel der Textur (m).</summary>
    const float Abutment = 1.2f, Part = 60f, Step = 2.5f, Tile = 5f;

    public sealed record Result(List<Tunnels.Site> Sites, int Bridges, float Metres);

    /// <summary>Setzt die Modelle aller Brücken aus Prefabs; <paramref name="ground"/>: sichtbare Geländehöhe.</summary>
    internal static Result Emit(Map map, Roads.Index roads, Func<float, float, float> ground)
    {
        var sites = new List<Tunnels.Site>(); int count = 0; float metres = 0; var names = new HashSet<string>();
        for (int id = 0; id < roads.Lines.Count; id++)
        {
            var line = roads.Lines[id].Line;
            if (!line.Entry.Ghost) continue;
            foreach (var b in line.Entry.Bridges)
            {
                float from = (float)b[0], to = (float)b[1]; int n = Math.Max(1, (int)MathF.Ceiling((to - from) / Part));
                // zwischen zwei Richtungsfahrbahnen teilen sich beide Brücken den Platz
                int piece = Math.Max(0, roads.Lines[id].Nodes.FindIndex(x => x > (from + to) / 2) - 1);
                float left = Math.Clamp(roads.RoomLeft(id, piece) / 2 - 0.05f, 0.35f, Cap);
                count++; metres += to - from;
                for (int k = 0; k < n; k++)
                {
                    float a = from + (to - from) * k / n, c = from + (to - from) * (k + 1) / n;
                    var at = Tunnels.Grid(line.Node((a + c) / 2).P);
                    var s = new Tunnels.Site { At = at, Name = Tunnels.Unique("b", line.Entry.Osm[0], names), Label = $"bridge w{line.Entry.Osm[0]}", Pieces = Mesh(line, a, c, left, k == 0, k == n - 1, at, ground) };
                    Tunnels.Place(map, s);
                    sites.Add(s);
                }
            }
        }
        return new(sites, count, metres);
    }

    /// <summary>Überbau von <paramref name="from"/> bis <paramref name="to"/>; <paramref name="left"/>: Breite der linken Kappe.</summary>
    static List<ModelFile.Piece> Mesh(Roads.Line line, float from, float to, float left, bool first, bool last, Vector3 at, Func<float, float, float> ground)
    {
        var body = new Concrete(at); var look = line.Look;
        float l = look.Left, r = look.Right, ol = -l - left, or = r + Cap, dl = MathF.Min(Inset, left + 0.4f);
        int n = Math.Max(1, (int)MathF.Ceiling((to - from) / Step));
        var s = Enumerable.Range(0, n + 1).Select(k => from + (to - from) * k / n).ToArray();
        var q = s.Select(x => Cut(line, x)).ToArray();
        static (Vector3 P, Vector2 T) Cut(Roads.Line line, float x) { var (p, d) = line.Node(x); return (p, Vector2.Normalize(new Vector2(d.X, d.Z))); }
        static Vector3 W((Vector3 P, Vector2 T) c, float x, float y) => new(c.P.X - c.T.Y * x, c.P.Y + y, c.P.Z + c.T.X * x);
        static Vector3 N((Vector3 P, Vector2 T) c, float x, float y) => Vector3.Normalize(new(-c.T.Y * x, y, c.T.X * x));

        void Strip(int i, Vector2 a, Vector2 b, Vector2 normal, float light, bool solid = true)
        {
            float w = Vector2.Distance(a, b) / Tile;
            body.Quad([W(q[i], a.X, a.Y), W(q[i + 1], a.X, a.Y), W(q[i + 1], b.X, b.Y), W(q[i], b.X, b.Y)], N(q[i], normal.X, normal.Y),
                      [new(s[i] / Tile, 0), new(s[i + 1] / Tile, 0), new(s[i + 1] / Tile, w), new(s[i] / Tile, w)], light, solid);
        }
        for (int i = 0; i < n; i++)
        {
            // Kappen: Bord, Oberseite, Stirnseite, dann schräg zur Unterseite der Platte
            Strip(i, new(-l, Low), new(-l, Kerb), new(1, 0), 1); Strip(i, new(r, Low), new(r, Kerb), new(-1, 0), 1);
            Strip(i, new(-l, Kerb), new(ol, Kerb), new(0, 1), 1.08f); Strip(i, new(r, Kerb), new(or, Kerb), new(0, 1), 1.08f);
            Strip(i, new(ol, Kerb), new(ol, -Fascia), new(-1, 0), 1); Strip(i, new(or, Kerb), new(or, -Fascia), new(1, 0), 1);
            Strip(i, new(ol, -Fascia), new(ol + dl, -Thick), new(-1, -1), 0.75f); Strip(i, new(or, -Fascia), new(or - Inset, -Thick), new(1, -1), 0.75f);
            Strip(i, new(ol + dl, -Thick), new(or - Inset, -Thick), new(0, -1), 0.6f);
            foreach (float x in new[] { ol + MathF.Min(RailIn, left / 2), or - RailIn })
            {
                // Holme aus je vier Flächen, der oberste als Handlauf; fest ist eine dünne Wand
                for (int k = 0; k < Bars; k++)
                {
                    float y = Kerb + 0.15f + (Rail - 0.15f) * k / (Bars - 1), h = k == Bars - 1 ? 0.04f : 0.015f;
                    Strip(i, new(x - h, y - h), new(x - h, y + h), new(-1, 0), 0.5f, false); Strip(i, new(x + h, y - h), new(x + h, y + h), new(1, 0), 0.5f, false);
                    Strip(i, new(x - h, y + h), new(x + h, y + h), new(0, 1), 0.6f, false); Strip(i, new(x - h, y - h), new(x + h, y - h), new(0, -1), 0.35f, false);
                }
                foreach (int side in new[] { -1, 1 })
                    body.Wall([W(q[i], x + side * 0.04f, Kerb), W(q[i + 1], x + side * 0.04f, Kerb), W(q[i + 1], x + side * 0.04f, Kerb + Rail), W(q[i], x + side * 0.04f, Kerb + Rail)], N(q[i], side, 0));
            }
        }
        int posts = Math.Max(1, (int)MathF.Round((to - from) / Post));
        for (int k = first ? 0 : 1; k <= posts; k++)
        {
            float u = Math.Clamp(from + (to - from) * k / posts, from + 0.05f, to - 0.05f); var a = Cut(line, u - 0.03f); var b = Cut(line, u + 0.03f);
            foreach (float x in new[] { ol + MathF.Min(RailIn, left / 2), or - RailIn })
            {
                Vector2[] uv = [new(0, 0), new(0.01f, 0), new(0.01f, 0.2f), new(0, 0.2f)]; const float h = 0.03f; var t = new Vector3(a.T.X, 0, a.T.Y);
                foreach (int side in new[] { -1, 1 }) body.Quad([W(a, x + side * h, Kerb), W(b, x + side * h, Kerb), W(b, x + side * h, Kerb + Rail), W(a, x + side * h, Kerb + Rail)], N(a, side, 0), uv, 0.5f, false);
                body.Quad([W(a, x - h, Kerb), W(a, x + h, Kerb), W(a, x + h, Kerb + Rail), W(a, x - h, Kerb + Rail)], -t, uv, 0.45f, false);
                body.Quad([W(b, x - h, Kerb), W(b, x + h, Kerb), W(b, x + h, Kerb + Rail), W(b, x - h, Kerb + Rail)], t, uv, 0.45f, false);
            }
        }
        if (first) { End(q[0], -1); Abut(from, 1); }
        if (last) { End(q[^1], 1); Abut(to, -1); }
        return body.Pieces;

        // Stirnseiten der Kappen und der Platte am Ende der Brücke
        void End((Vector3 P, Vector2 T) c, int way)
        {
            Vector2 Uv(Vector2 p) => new(p.X / Tile, -p.Y / Tile);
            void Face(Vector2 a, Vector2 b, Vector2 d, Vector2 e) =>
                body.Quad([W(c, a.X, a.Y), W(c, b.X, b.Y), W(c, d.X, d.Y), W(c, e.X, e.Y)], new Vector3(c.T.X, 0, c.T.Y) * way, [Uv(a), Uv(b), Uv(d), Uv(e)], 1);
            Face(new(ol, Kerb), new(-l, Kerb), new(-l, -Fascia), new(ol, -Fascia));
            Face(new(r, Kerb), new(or, Kerb), new(or, -Fascia), new(r, -Fascia));
            Face(new(-l, Low), new(r, Low), new(r, -Fascia), new(-l, -Fascia));
            Face(new(ol, -Fascia), new(or, -Fascia), new(or - Inset, -Thick), new(ol + dl, -Thick));
        }

        // Widerlager: Wand unter dem Überbau bis unter das Gelände, seitlich bis ans Ende der Brücke geschlossen
        void Abut(float end, int way)
        {
            var back = Cut(line, end); var front = Cut(line, Math.Clamp(end + way * Abutment, 0, line.Length)); var t = new Vector3(back.T.X, 0, back.T.Y) * way;
            int m = Math.Max(2, (int)MathF.Ceiling((or - ol) / 2));
            float Foot((Vector3 P, Vector2 T) c, float x) { var p = W(c, x, 0); float g = ground(p.X, p.Z) - p.Y; return MathF.Min(float.IsNaN(g) ? -Thick : g, -Thick) - 0.8f; }
            float foot = Enumerable.Range(0, m + 1).Min(k => Foot(front, ol + (or - ol) * k / m));
            for (int k = 0; k < m; k++)
            {
                float a = ol + (or - ol) * k / m, b = ol + (or - ol) * (k + 1) / m;
                body.Quad([W(front, a, foot), W(front, b, foot), W(front, b, -Fascia - 0.05f), W(front, a, -Fascia - 0.05f)], t,
                          [new(a / Tile, -foot / Tile), new(b / Tile, -foot / Tile), new(b / Tile, 0), new(a / Tile, 0)], 0.85f);
            }
            foreach (var (x, side) in new[] { (ol, -1), (or, 1) })
                body.Quad([W(back, x, foot), W(front, x, foot), W(front, x, -Fascia), W(back, x, -Fascia)], N(back, side, 0),
                          [new(0, -foot / Tile), new(Abutment / Tile, -foot / Tile), new(Abutment / Tile, 0), new(0, 0)], 0.95f);
        }
    }

    /// <summary>Netz aus Beton in den Achsen der Karte: fester Körper und sichtbare Flächen.</summary>
    sealed class Concrete(Vector3 at)
    {
        readonly ModelFile.Piece solid = new(ModelFile.Solid, Materials.BuiltIn.Solid, 0), seen = new(ModelFile.Visible, Tunnels.ConcreteMaterial, 1);
        public List<ModelFile.Piece> Pieces => [solid, seen];

        /// <summary>Viereck, von der Seite der Normalen <paramref name="n"/> aus sichtbar; <paramref name="light"/>: Helligkeit.</summary>
        public void Quad(Vector3[] p, Vector3 n, Vector2[] uv, float light, bool body = true)
        {
            uint c = (uint)Math.Clamp(128 * light, 0, 255);
            Add(seen, p, n, i => new(p[i] - at, n, 0xFF000000 | c << 16 | c << 8 | c, uv[i]));
            if (body) Wall(p, n);
        }

        /// <summary>Nur fest.</summary>
        public void Wall(Vector3[] p, Vector3 n) => Add(solid, p, n, i => new(p[i] - at, n, 0xFF000000));

        static void Add(ModelFile.Piece m, Vector3[] p, Vector3 n, Func<int, ModelFile.Vertex> vertex)
        {
            int f = m.Vertices.Count;
            for (int i = 0; i < 4; i++) m.Vertices.Add(vertex(i));
            // die Vorderseite liegt im Uhrzeigersinn
            bool turn = Vector3.Dot(Vector3.Cross(p[2] - p[0], p[3] - p[1]), n) > 0;
            if (turn) { m.Add(f, f + 2, f + 1); m.Add(f, f + 3, f + 2); } else { m.Add(f, f + 1, f + 2); m.Add(f, f + 2, f + 3); }
        }
    }
}
