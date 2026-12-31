// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen genau auf der OSM-Linie: Die Mitte der Fahrspuren liegt auf der glatten Linie des Zwischenformats
/// (<see cref="Line"/>), Straßenstücke des Spiels bilden sie nach (<see cref="Fit"/>). Das Gelände richtet sich nach der
/// Fahrbahn, nie umgekehrt (<see cref="Index"/>): neben ihr auf Fahrbahnhöhe, dann stetig in das Geländeraster.
/// Brücken siehe <see cref="Bridges"/>.
/// </summary>
public static class Roads
{
    /// <summary>Straßenvorlage: Fahrspurmitte (m rechts der Vorlagenlinie), linker und rechter Modellrand ab der Vorlagenlinie.</summary>
    /// <remarks>Gemessen an den Vorlagenmodellen (ETS2 1.61): Spuren ger13 −4,45…4,65, ger16 −8,94…4,66 m, ger1 Rand ±5,25 m (aus
    /// dem Geländerabstand der SCS-Karte); an den Knoten der Kreuzungsmodelle ger4 und blke27 ±2,4, ger9 ±4,75, ger2 −5,5…2,5 m mit
    /// der Spur links der Vorlagenlinie. <paramref name="Surface"/>, <paramref name="Variant"/>
    /// (Markierung) und <paramref name="Shoulder"/> (Bankett, 1 m breit, eben) wie meist auf deutschen Straßen der SCS-Karte.</remarks>
    public sealed record Look(string Type, float Center, float Left, float Right, string Surface = "ger_1", string Variant = "", string Shoulder = "ger_sh_15")
    {
        /// <summary>Breite des Banketts (m).</summary>
        public float Rim { get; init; } = 1;
        /// <summary>Belag einer Vorlage alter Bauart (road_material.sii).</summary>
        public string Material { get; init; } = "";
    }

    static readonly Look TwoLanes = new("ger13", 0.1f, 4.5f, 8f), ThreeLanes = new("ger16", -2.14f, 9f, 8f),
        Country = new("ger1", 0, 5.25f, 5.25f, Variant: "broken_de"), Narrow = new("ger4", 0, 2.4f, 2.4f, Variant: "no_lanes"),
        Gravel = new("blke27", 0, 2.4f, 2.4f, "1_blke", "no_lanes", "blke_sh_dirt"),
        Ramp = new("ger2", -2.25f, 5.5f, 2.5f, Variant: "it_lin"), OneLane = Ramp with { Type = "ger2a" },
        TwoLanesNarrow = new("ger9", 0, 4.75f, 4.75f, Variant: "default"),
        Earth = new("un11_min_d", 0, 2.4f, 2.4f, "mud_01", "no_lines", "un_sh_15_d"), Path = new("un11_sw", 0, 1.5f, 1.5f, "asph_new_01", "no_lines", "un_sh_15"),
        // „narrow way walkers“: je Seite 0,4 m und 0,2 m Rand, Belag 32 = Erde
        Trail = new("look29", 0, 0.4f, 0.4f, "", "", "") { Rim = 0.2f, Material = "32" };

    /// <summary>Vorlage: Autobahn nach der Zahl durchgehender Spuren (mehr als drei hat keine deutsche Vorlage ohne Ausfahrt),
    /// Bundes-, Staats- und Kreisstraßen und Rampen als Landstraße, in einer Richtung mit einer oder zwei Spuren, alles darunter schmal.</summary>
    public static Look LookFor(RoadEntry e) =>
        e.Highway == "motorway" ? e.Lanes <= 2 ? TwoLanes : ThreeLanes :
        e.Highway is "trunk" or "primary" or "secondary" or "tertiary" || e.Highway.EndsWith("_link")
            ? !e.Oneway ? Country : e.Lanes >= 2 ? TwoLanesNarrow : e.Highway == "motorway_link" ? Ramp : OneLane
            : IsFoot(e) ? e.Paved ? Path : Trail : e.Paved ? Narrow : e.Ground ? Earth : Gravel;
    /// <summary>Fuß-, Rad- und Reitwege.</summary>
    static bool IsFoot(RoadEntry e) => e.Highway is "pedestrian" or "cycleway" or "footway" or "path" or "bridleway" or "steps";

    /// <summary>Größte Abweichung der Straßenstücke von der glatten Linie: seitlich, in der Höhe (m).</summary>
    public const float MaxAside = 0.05f, MaxHeight = 0.05f;
    /// <summary>Längstes und kürzestes Straßenstück (m).</summary>
    public const float MaxPiece = 100f, MinPiece = 10f;
    /// <summary>In engen Kurven, außer auf Autobahnen.</summary>
    const float MinNarrow = 5f;
    /// <summary>Geländestreifen je Seite (m) und so weit neben dem Rand liegt das Gelände auf Fahrbahnhöhe bzw. endet der
    /// Einfluss der Fahrbahn.</summary>
    public const float Side = 10f, Flat = 1.5f, Reach = 16f;
    /// <summary>So breit ist die Böschung zwischen Fahrbahnhöhe und einem Gewässer neben der Straße (m).</summary>
    const float Bank = 4f;
    /// <summary>Das flächige Gelände liegt unter der Fahrbahn so viel tiefer (m) und steigt zwischen <see cref="DropFull"/> und
    /// <see cref="DropEnd"/> neben ihrem Rand, unter dem Geländestreifen der Straße, wieder auf die sichtbare Höhe.</summary>
    const float Drop = 1f, DropFull = 4f, DropEnd = 9f, EndDrop = 0.3f;

    // ------------------------------------------------------------------ Linie

    /// <summary>Linie einer Straße aus dem Zwischenformat, nach dem Weg abgefragt.</summary>
    public sealed class Line
    {
        public readonly RoadEntry Entry;
        public readonly Look Look;
        /// <summary>Vorlage auf Brücken: Für Fuß- und Radwege gibt es keinen eigenen Überbau, sie führen über den der schmalen Straße.</summary>
        public readonly Look Deck;
        readonly Vector3[] p, t;
        readonly float[] s;
        public float Length => s[^1];

        public Line(RoadEntry e)
        {
            Entry = e;
            Look = LookFor(e);
            Deck = IsFoot(e) ? Narrow : Look;
            p = [.. e.Line.Select(q => new Vector3((float)q[0], (float)q[1], (float)q[2]))];
            int n = p.Length;
            if (n < 2) throw new InvalidDataException($"Straße {string.Join(",", e.Osm)}: Linie fehlt");
            s = new float[n]; t = new Vector3[n];
            for (int i = 1; i < n; i++) s[i] = s[i - 1] + Vector2.Distance(new(p[i - 1].X, p[i - 1].Z), new(p[i].X, p[i].Z));
            // Ableitung nach dem Weg; an den Enden über die Parabel der ersten bzw. letzten drei Punkte
            Vector3 D(int a, int b) => (p[b] - p[a]) / (s[b] - s[a]);
            for (int i = 1; i < n - 1; i++) t[i] = D(i - 1, i + 1);
            t[0] = n == 2 ? D(0, 1) : 2 * D(0, 1) - t[1];
            t[n - 1] = n == 2 ? D(0, 1) : 2 * D(n - 2, n - 1) - t[n - 2];
        }

        /// <summary>Lage und Ableitung am Weg <paramref name="at"/> (0…<see cref="Length"/>).</summary>
        public (Vector3 P, Vector3 T) Sample(float at)
        {
            at = Math.Clamp(at, 0, Length);
            int i = Array.BinarySearch(s, at);
            if (i < 0) i = ~i - 1;
            i = Math.Clamp(i, 0, p.Length - 2);
            float len = s[i + 1] - s[i];
            return Hermite(p[i], t[i] * len, p[i + 1], t[i + 1] * len, (at - s[i]) / len);
        }

        public bool Bridge(float at) => Entry.Bridges.Any(b => at > b[0] && at < b[1]);

        /// <summary>Stellen, an denen ein Stück enden muss: Anfang, Brückenenden, Ende.</summary>
        public List<float> Breaks()
        {
            var r = new List<float> { 0 };
            foreach (float b in Entry.Bridges.SelectMany(b => b).Select(b => (float)b).Order())
                if (b > r[^1] + 1 && b < Length - 1) r.Add(b);
            r.Add(Length);
            return r;
        }

        /// <summary>Knoten eines Straßenstücks: Vorlagenlinie (Fahrspurmitte minus <see cref="Look.Center"/>) mit Neigung.</summary>
        public (Vector3 P, Vector3 T) Node(float at)
        {
            var (q, d) = Sample(at);
            var flat = Vector2.Normalize(new Vector2(d.X, d.Z));
            return (new(q.X + flat.Y * Look.Center, q.Y, q.Z - flat.X * Look.Center), Vector3.Normalize(d));
        }
    }

    internal static (Vector3 P, Vector3 D) Hermite(Vector3 a, Vector3 ta, Vector3 b, Vector3 tb, float u) =>
        (HermiteSpline.Interpolate(a, b, ta, tb, u), HermiteSpline.Derivative(a, b, ta, tb, u));

    /// <summary>Kurve eines Straßenstücks wie im Spiel: Tangenten so lang wie der Knotenabstand.</summary>
    internal static (Vector3 P, Vector3 D) Piece((Vector3 P, Vector3 T) a, (Vector3 P, Vector3 T) b, float u)
    {
        float l = Vector3.Distance(a.P, b.P);
        return Hermite(a.P, a.T * l, b.P, b.T * l, u);
    }

    // ------------------------------------------------------------------ Stücke

    /// <summary>Teilt die Linie in möglichst lange Stücke, die nirgends mehr als <see cref="MaxAside"/> und
    /// <see cref="MaxHeight"/> von ihr abweichen. Rückgabe: Wege der Knoten.</summary>
    public static List<float> Fit(Line line)
    {
        var res = new List<float> { 0 };
        var breaks = line.Breaks();
        float min = line.Entry.Highway == "motorway" ? MinPiece : MinNarrow;
        for (int k = 0; k + 1 < breaks.Count; k++)
        {
            float at = breaks[k], end = breaks[k + 1];
            if (line.Bridge((at + end) / 2)) { res.AddRange(Bridges.Pieces(line, at, end)); continue; }
            while (end - at > 1e-3f)
            {
                float len = MathF.Min(MaxPiece, end - at);
                while (len > min && !Follows(line, at, at + len)) len = MathF.Max(min, len * 0.85f);
                float rest = end - at - len;
                if (rest > 0 && rest < min) len = rest + len < 1.5f * min ? end - at : (end - at) / 2;
                at = end - at - len < 1e-3f ? end : at + len;
                res.Add(at);
            }
        }
        return res;
    }

    /// <summary>Bleibt ein Stück von <paramref name="from"/> bis <paramref name="to"/> dicht genug an der Linie?</summary>
    internal static bool Follows(Line line, float from, float to, float maxAside = MaxAside, float maxHeight = MaxHeight)
    {
        var a = line.Node(from); var b = line.Node(to);
        int n = Math.Max(4, (int)((to - from) / 5));
        for (int i = 1; i < n; i++)
        {
            float u = i / (float)n;
            var (p, _) = Piece(a, b, u);
            var c = line.Node(from + (to - from) * u);
            var d = new Vector2(p.X - c.P.X, p.Z - c.P.Z); var t = Vector2.Normalize(new Vector2(c.T.X, c.T.Z));
            float along = Vector2.Dot(d, t);
            if (MathF.Abs(d.X * t.Y - d.Y * t.X) > maxAside || MathF.Abs(p.Y - c.P.Y - along * c.T.Y) > maxHeight) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ Gelände

    /// <summary>Querschnitt der gebauten Fahrbahn: Vorlagenlinie, Richtung, Höhe, linker Rand samt Bankett.</summary>
    readonly record struct Section(Vector2 P, Vector2 T, float Y, float Left);

    sealed record Part(int Road, Section[] Q, float Right, bool Bridge);

    /// <summary>Abstand eines Punkts zum Fahrbahnrand samt Bankett (negativ: auf der Fahrbahn), Höhe der Fahrbahn dort und
    /// Überstand über das Ende des Abschnitts (m, 0 = daneben).</summary>
    readonly record struct Hit(int Road, float Edge, float Y, float Beyond, bool Bridge);

    /// <summary>Fahrbahnen und Knoten aller Straßen mit den Regeln fürs Gelände.</summary>
    public sealed class Index
    {
        const float Cell = 16f, Step = 2.5f;
        /// <summary>Fahrbahnen mit weniger Höhenunterschied (m) liegen nebeneinander, sonst übereinander.</summary>
        const float Level = 2f;
        /// <summary>Straßen mit den Wegen ihrer Knoten und je Stück, ob es links ein Bankett hat.</summary>
        internal readonly List<(Line Line, List<float> Nodes, bool[] Shoulder)> Lines = [];
        readonly List<Part> parts = [];
        readonly Dictionary<(int, int), List<(int Part, int Seg)>> cells = [];

        /// <summary>Senkt eine Geländehöhe in die Gewässer ab (x, z, h) → h.</summary>
        public Func<float, float, float, float> Wet = (_, _, h) => h;
        /// <summary>Durchfahrten unter den Brücken.</summary>
        readonly Bridges.Passages passages;

        public Index(IReadOnlyList<RoadEntry> roads)
        {
            passages = new(roads.SelectMany(r => r.Crossings));
            foreach (var line in roads.Select(e => new Line(e)))
            {
                var nodes = Fit(line);
                Lines.Add((line, nodes, Enumerable.Repeat(true, nodes.Count - 1).ToArray()));
            }
            Rebuild();
            // Linkes Bankett nur, wo es nicht bis an die Gegenfahrbahn (samt deren Bankett) reicht
            var narrow = new List<(bool[] Shoulder, int Piece)>();
            for (int road = 0; road < Lines.Count; road++)
            {
                var (line, nodes, shoulder) = Lines[road];
                for (int i = 0; i < shoulder.Length; i++)
                {
                    var a = line.Node(nodes[i]); var b = line.Node(nodes[i + 1]);
                    for (int k = 0; k <= 20; k++)
                    {
                        var (p, d) = Piece(a, b, k / 20f); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
                        var edge = new Vector2(p.X, p.Z) + new Vector2(t.Y, -t.X) * (line.Look.Left + line.Look.Rim);
                        if (Near(edge, true).Any(n => n.Road != road && n.Edge < 0.3f && MathF.Abs(n.Y - p.Y) < Level)) { narrow.Add((shoulder, i)); break; }
                    }
                }
            }
            foreach (var (shoulder, i) in narrow) shoulder[i] = false;
            if (narrow.Count > 0) Rebuild();
        }

        void Rebuild()
        {
            parts.Clear(); cells.Clear();
            for (int road = 0; road < Lines.Count; road++)
            {
                var (line, nodes, _) = Lines[road];
                bool Bridge(int piece) => line.Bridge((nodes[piece] + nodes[piece + 1]) / 2);
                // zusammenhängende Stücke mit bzw. ohne Brücke
                for (int first = 0, i = 1; i < nodes.Count; i++)
                    if (i == nodes.Count - 1 || Bridge(i) != Bridge(first))
                    {
                        var look = Bridge(first) ? line.Deck : line.Look;
                        Add(new(road, Sections(road, first, i, look), look.Right + look.Rim, Bridge(first)));
                        first = i;
                    }
            }
        }

        /// <summary>Querschnitte der Stücke zwischen zwei Knoten.</summary>
        Section[] Sections(int road, int from, int to, Look look)
        {
            var (line, nodes, shoulder) = Lines[road];
            var q = new List<Section>();
            for (int i = from; i < to; i++)
            {
                var a = line.Node(nodes[i]); var b = line.Node(nodes[i + 1]);
                float left = look.Left + (shoulder[i] ? look.Rim : 0);
                int n = Math.Max(1, (int)MathF.Ceiling((nodes[i + 1] - nodes[i]) / Step));
                for (int k = i == from ? 0 : 1; k <= n; k++)
                {
                    var (p, d) = Piece(a, b, k / (float)n);
                    q.Add(new(new(p.X, p.Z), Vector2.Normalize(new(d.X, d.Z)), p.Y, left));
                }
            }
            return [.. q];
        }

        void Add(Part part)
        {
            int id = parts.Count; parts.Add(part);
            float r = MathF.Max(part.Q.Max(q => q.Left), part.Right) + Reach;
            for (int k = 0; k + 1 < part.Q.Length; k++)
            {
                var a = Vector2.Min(part.Q[k].P, part.Q[k + 1].P) - new Vector2(r); var b = Vector2.Max(part.Q[k].P, part.Q[k + 1].P) + new Vector2(r);
                for (int i = (int)MathF.Floor(a.X / Cell); i <= (int)MathF.Floor(b.X / Cell); i++)
                    for (int j = (int)MathF.Floor(a.Y / Cell); j <= (int)MathF.Floor(b.Y / Cell); j++)
                    {
                        if (!cells.TryGetValue((i, j), out var l)) cells[(i, j)] = l = [];
                        l.Add((id, k));
                    }
            }
        }

        /// <summary>Nächste Stelle jeder Fahrbahn in Reichweite.</summary>
        List<Hit> Near(Vector2 p, bool bridges)
        {
            var res = new List<Hit>();
            if (!cells.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l)) return res;
            for (int x = 0; x < l.Count;)
            {
                int id = l[x].Part; var part = parts[id];
                int best = -1; float bestD = float.MaxValue, bestU = 0;
                for (; x < l.Count && l[x].Part == id; x++)
                {
                    int k = l[x].Seg; var a = part.Q[k].P; var ab = part.Q[k + 1].P - a;
                    float u = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1), d = Vector2.DistanceSquared(p, a + u * ab);
                    if (d < bestD) { bestD = d; best = k; bestU = u; }
                }
                if (part.Bridge && !bridges) continue;
                var (qa, qb) = (part.Q[best], part.Q[best + 1]);
                var t = Vector2.Normalize(qa.T + (qb.T - qa.T) * bestU); var v = p - (qa.P + (qb.P - qa.P) * bestU);
                float side = -v.X * t.Y + v.Y * t.X, along = Vector2.Dot(v, t);
                float edge = MathF.Max(side - part.Right, -side - qb.Left);
                bool start = best == 0 && bestU <= 0 && along < 0, end = best == part.Q.Length - 2 && bestU >= 1 && along > 0;
                float beyond = start || end ? MathF.Abs(along) : 0;
                if (beyond > 0) edge = edge > 0 ? MathF.Sqrt(edge * edge + beyond * beyond) : beyond;
                if (edge < Reach) res.Add(new(part.Road, edge, qa.Y + (qb.Y - qa.Y) * bestU, beyond, part.Bridge));
            }
            return res;
        }

        /// <summary>Abstand zum nächsten Fahrbahnrand (Brücken eingeschlossen; negativ auf der Fahrbahn, sonst höchstens <see cref="Reach"/>).</summary>
        public float Distance(Vector2 p)
        {
            float d = Reach;
            foreach (var h in Near(p, true)) d = MathF.Min(d, h.Edge);
            return d;
        }

        /// <summary>Liegt ein Wasserlauf dieser halben Breite unter der Straße oder ihrer Böschung? Dort läuft er im Durchlass.</summary>
        public bool Covers(Vector2 p, float half) => Near(p, false).Any(n => n.Edge < Flat + Bank + half);

        /// <summary>Sichtbare Geländehöhe: am Fahrbahnrand Fahrbahnhöhe, dann stetig in die Rasterhöhe h; zwischen zwei
        /// Fahrbahnen stetig von der einen zur anderen.</summary>
        public float Ground(float x, float z, float h) => Surface(Near(new(x, z), false), x, z, h);

        float Surface(List<Hit> near, float x, float z, float h)
        {
            if (near.Count == 0) return Below(x, z, near, Wet(x, z, h));
            // Gewässer schneiden in den Damm ein, aber nie bis an die Fahrbahn
            float g = Blend(near, h), k = Math.Clamp((near.Min(n => n.Edge) - Flat) / Bank, 0, 1);
            return Below(x, z, near, g + (Wet(x, z, g) - g) * k);
        }

        /// <summary>Grenzen unter den Brücken: Das Gelände liegt unter dem Überbau und lässt die Durchfahrten frei. Neben der Straße
        /// steigt es höchstens 1:1 zu ihrem Rand an, unter der Brücke bis 3:1 zum Widerlager.</summary>
        float Below(float x, float z, List<Hit> near, float y)
        {
            float low = passages.Level(x, z), aside = Reach;
            foreach (var n in Near(new(x, z), true))
                if (n.Bridge && n.Beyond == 0)
                {
                    aside = MathF.Min(aside, n.Edge);
                    y = MathF.Min(y, n.Y - Bridges.Under + MathF.Max(0, n.Edge - 1.5f));
                }
            if (low >= y) return Beside(near, y);
            float steep = 3 - 2 * Math.Clamp(aside / 3, 0, 1);
            foreach (var n in near) low = MathF.Max(low, n.Y - steep * MathF.Max(0, n.Edge - 0.5f));
            return Beside(near, MathF.Min(y, low));
        }

        /// <summary>Von keinem Fahrbahnrand steigt das Gelände steiler als 3:1 an; so bleibt die tiefere von zwei Straßen frei.</summary>
        static float Beside(List<Hit> near, float y)
        {
            foreach (var n in near) y = MathF.Min(y, n.Y + 3 * MathF.Max(0, n.Edge));
            return y;
        }

        /// <summary>Platz links der Fahrbahn bis zur nächsten anderen Fahrbahn (m, höchstens <see cref="Reach"/>) über die Brücke, zu der ein Stück gehört.</summary>
        internal float RoomLeft(int road, int piece)
        {
            var (line, nodes, _) = Lines[road];
            float at = (nodes[piece] + nodes[piece + 1]) / 2, room = Reach;
            var bridge = line.Entry.Bridges.First(b => at > b[0] && at < b[1]);
            for (float s = (float)bridge[0]; s <= bridge[1]; s += Step)
            {
                var (p, d) = line.Node(s); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
                foreach (var n in Near(new Vector2(p.X, p.Z) + new Vector2(t.Y, -t.X) * line.Deck.Left, true))
                    if (n.Road != road && MathF.Abs(n.Y - p.Y) < Level) room = MathF.Min(room, n.Edge);
            }
            return room;
        }

        static float Blend(List<Hit> near, float h)
        {
            float sum = 1, y = h;
            foreach (var n in near)
            {
                float w = 1 - Math.Clamp((n.Edge - Flat) / (Reach - Flat), 0, 1);
                w = w * w * (3 - 2 * w);
                // am Rand unendlich großes Gewicht, sonst nach Abstand
                float g = w / (1 - w + 1e-4f);
                sum += g; y += g * n.Y;
            }
            return y / sum;
        }

        /// <summary>Höhe des flächigen Geländes: unter der Fahrbahn und dem inneren Teil ihres Geländestreifens tiefer als die
        /// sichtbare Höhe, damit es nirgends durchstößt.</summary>
        public float Fill(float x, float z, float h)
        {
            var near = Near(new(x, z), false);
            float drop = 0;
            foreach (var n in near)
                drop = MathF.Max(drop, (n.Beyond > 0 ? EndDrop : Drop) * Math.Clamp((DropEnd - n.Edge) / (DropEnd - DropFull), 0, 1));
            return Surface(near, x, z, h) - drop;
        }

        /// <summary>Höhe eines Punkts im Geländestreifen der Straße <paramref name="own"/>, <paramref name="from"/> m neben ihrem Rand;
        /// die vorige Reihe liegt bei <paramref name="last"/> auf der Höhe <paramref name="y"/>. Erreicht der Streifen eine fremde Fahrbahn,
        /// läuft er in gerader Linie auf deren Rand zu und darunter weiter (<paramref name="top"/>: Höhe der eigenen Fahrbahn). Wo zwei Streifen übereinander liegen, etwas unter dem der
        /// vorher genannten Straße.</summary>
        internal float SideHeight(int own, float top, float x, float z, float h, float from, float last, float y)
        {
            var near = Near(new(x, z), false);
            float ground = Surface(near, x, z, h), drop = from >= Side - 0.01f ? 0.1f : 0;      // Außenrand unter das flächige Gelände
            foreach (var n in near)
            {
                if (n.Road == own) continue;
                if (top - n.Y > Level && n.Edge < 3)
                {
                    // tiefere Straße: schon neben ihr unter deren eigenen Geländestreifen
                    ground = MathF.Min(ground, n.Y - 0.5f);
                    continue;
                }
                if (n.Edge < 0.1f)
                {
                    float under = n.Y - 0.03f - 0.1f * MathF.Max(0, y - n.Y), gap = from + n.Edge - last;      // Rand der fremden Fahrbahn ab der vorigen Reihe
                    return gap <= 0 ? under - 0.3f : MathF.Min(under, y + (under - y) * (from - last) / MathF.Max(gap, 0.1f));
                }
                if (n.Road < own) drop = MathF.Max(drop, 0.05f * Math.Clamp(Side - n.Edge, 0, 1));
            }
            return ground - drop;
        }

        /// <summary>Rechtecke entlang der Fahrbahnen für feine Geländereihen.</summary>
        public List<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects()
        {
            var res = passages.ZoneRects();
            foreach (var p in parts)
            {
                var r = new Vector2(MathF.Max(p.Q.Max(q => q.Left), p.Right) + Reach);
                for (int k = 0; k + 1 < p.Q.Length; k += 8)
                {
                    int e = Math.Min(k + 8, p.Q.Length - 1);
                    res.Add((Vector2.Min(p.Q[k].P, p.Q[e].P) - r, Vector2.Max(p.Q[k].P, p.Q[e].P) + r, false));
                }
            }
            return res;
        }
    }

    // ------------------------------------------------------------------ Karte

    /// <param name="Aside">Größter Abstand eines OSM-Punkts von der Fahrspurmitte (m).</param>
    public sealed record Result(int Items, Dictionary<string, float> Km, int Bridges, int Pillars, float Aside, float Radius);

    /// <summary>Straßen setzen; <paramref name="raw"/> liefert die Geländehöhe ohne Straßen und Gewässer.</summary>
    public static Result Emit(Map map, Index index, Func<float, float, float> raw)
    {
        int items = 0, bridges = 0; float aside = 0, radius = float.PositiveInfinity;
        var km = new Dictionary<string, float>();
        for (int id = 0; id < index.Lines.Count; id++)
        {
            var (line, nodes, shoulder) = index.Lines[id];
            var e = line.Entry;
            var at = nodes.Select(line.Node).ToList();
            bridges += e.Bridges.Count;
            string key = e.Ref ?? e.Highway;
            km[key] = km.GetValueOrDefault(key) + line.Length / 1000;
            var made = new List<Road>();
            for (int i = 0; i + 1 < at.Count; i++)
            {
                bool bridge = line.Bridge((nodes[i] + nodes[i + 1]) / 2);
                float size = bridge ? 0 : Side; var look = bridge ? line.Deck : line.Look;
                var r = made.Count == 0 ? Road.Add(map, at[0].P, at[1].P, look.Type, size, size) : made[^1].Append(at[i + 1].P, look.Type, size, size);
                r.Right.Look = look.Surface;
                if (look.Variant != "") r.Right.Variant = look.Variant;
                r.Right.LeftEdge = shoulder[i] ? look.Shoulder : "";
                r.Right.RightEdge = look.Shoulder;
                if (look.Material != "") r.Material = look.Material;
                if (IsFoot(e)) { r.ShowInUiMap = false; r.GpsAvoid = true; }
                r.ViewDistance = 1400;
                if (bridge) Bridges.Dress(r, line, nodes[i], nodes[i + 1], index.RoomLeft(id, i));
                foreach (var side in new[] { r.Left.Terrain, r.Right.Terrain })
                {
                    side.Noise = TerrainNoise.Percent0;
                    side.QuadData.BrushMaterials = [new Material(TerrainFill.Material())];
                }
                map.AddSector(Map.GetSectorOfCoordinate((at[i].P + at[i + 1].P) / 2));
                made.Add(r);
            }
            // Richtungen der glatten Linie statt der von TruckLib gemittelten
            for (int i = 0; i < at.Count; i++)
            {
                var n = i < made.Count ? made[i].Node : made[^1].ForwardNode;
                n.Rotation = MathEx.GetNodeRotation(at[i].T);
                n.FreeRotation = true;
            }
            for (int i = 0; i < made.Count; i++)
            {
                var look = line.Look;
                made[i].Recalculate();
                Shape(made[i].Left.Terrain, index, id, at[i], at[i + 1], -1, look.Left + (shoulder[i] ? look.Rim : 0), raw);
                Shape(made[i].Right.Terrain, index, id, at[i], at[i + 1], +1, look.Right + look.Rim, raw);
                radius = MathF.Min(radius, Radius(at[i], at[i + 1]));
            }
            foreach (var o in e.Points)
                if (Aside(line, at, o) is var d && d > aside) aside = d;
            items += made.Count;
        }
        int pillars = Bridges.Pillars(map, index.Lines.Select(l => l.Line), index.Ground, raw);
        return new(items, km, bridges, pillars, aside, radius);
    }

    /// <summary>Eckpunkte des Geländestreifens in Weltachsen ab dem Anfangsknoten; Reihe 0 setzt das Spiel an den Modellrand.</summary>
    static void Shape(RoadTerrain side, Index index, int id, (Vector3 P, Vector3 T) a, (Vector3 P, Vector3 T) b, float sign, float edge, Func<float, float, float> raw)
    {
        var q = side.QuadData;
        q.Offsets.Clear();
        if (side.Size <= 0) return;
        var rows = TerrainFill.RowDistances(side.Size);
        if (rows.Count != q.Rows + 1) throw new InvalidOperationException($"Geländestreifen: {q.Rows} Reihen, erwartet {rows.Count - 1}");
        for (int i = 0; i <= q.Cols; i++)
        {
            var (p, d) = Piece(a, b, i / (float)q.Cols); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
            float y = p.Y;
            for (int j = 1; j < rows.Count; j++)
            {
                float x = p.X - sign * t.Y * (edge + rows[j]), z = p.Z + sign * t.X * (edge + rows[j]), h = raw(x, z);
                y = index.SideHeight(id, p.Y, x, z, float.IsNaN(h) ? p.Y : h, rows[j], rows[j - 1], y);
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(x - a.P.X, y - a.P.Y, z - a.P.Z) });
            }
        }
    }

    static float Radius((Vector3 P, Vector3 T) a, (Vector3 P, Vector3 T) b)
    {
        float r = float.PositiveInfinity; const int N = 8;
        var last = new Vector2(a.T.X, a.T.Z); var from = a.P;
        for (int i = 1; i <= N; i++)
        {
            var (p, d) = Piece(a, b, i / (float)N); var t = new Vector2(d.X, d.Z);
            float turn = MathF.Abs(MathF.Atan2(last.X * t.Y - last.Y * t.X, Vector2.Dot(last, t)));
            if (turn > 1e-5f) r = MathF.Min(r, Vector3.Distance(from, p) / turn);
            last = t; from = p;
        }
        return r;
    }

    /// <summary>Seitlicher Abstand eines OSM-Punkts von der Fahrspurmitte der gebauten Stücke (NaN: nicht daneben).</summary>
    static float Aside(Line line, List<(Vector3 P, Vector3 T)> at, double[] point)
    {
        var q = new Vector2((float)point[0], (float)point[1]);
        float best = float.MaxValue, res = float.NaN, beyond = 0;
        for (int i = 0; i + 1 < at.Count; i++)
        {
            var mid = (at[i].P + at[i + 1].P) / 2;
            if (Vector2.Distance(q, new(mid.X, mid.Z)) > Vector3.Distance(at[i].P, at[i + 1].P) / 2 + 20) continue;
            for (int k = 0; k <= 50; k++)
            {
                var (p, d) = Piece(at[i], at[i + 1], k / 50f); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
                var v = q - new Vector2(p.X, p.Z); float far = v.LengthSquared();
                if (far < best) { best = far; beyond = MathF.Abs(Vector2.Dot(v, t)); res = MathF.Abs(-v.X * t.Y + v.Y * t.X - line.Look.Center); }
            }
        }
        return beyond < 2 ? res : float.NaN;
    }
}
