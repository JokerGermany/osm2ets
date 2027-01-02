// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Straßen genau auf der OSM-Linie: Die Mitte der Fahrspuren liegt auf der glatten Linie des Zwischenformats
/// (<see cref="Line"/>), Straßenstücke des Spiels bilden sie nach (<see cref="Fit"/>). Das Gelände richtet sich nach der
/// Fahrbahn, nie umgekehrt (<see cref="Index"/>): neben ihr auf Fahrbahnhöhe, dann stetig in das Geländeraster.
/// Brücken siehe <see cref="Bridges"/>, Tunnel <see cref="Tunnels"/>.
/// </summary>
public static class Roads
{
    /// <summary>Straßenvorlage: Mitte der Fahrspuren (m rechts der Vorlagenlinie), linker und rechter Rand der Fahrbahn ab der
    /// Vorlagenlinie, Aussehen, Variante (Markierung) und Bankett. Die Maße stehen in osm2ets/road_types.py.</summary>
    public sealed record Look(string Type, float Center, float Left, float Right, string Surface, string Variant, string Shoulder)
    {
        /// <summary>Breite des Banketts (m).</summary>
        public float Rim { get; init; } = 1;
        /// <summary>Belag einer Vorlage alter Bauart (road_material.sii).</summary>
        public string Material { get; init; } = "";

        public static Look Of(IReadOnlyDictionary<string, RoadTypeEntry> types, string name) => types.TryGetValue(name, out var t)
            ? new(t.Template, (float)t.Centre, (float)t.Left, (float)t.Right, t.Surface, t.Variant, t.Shoulder) { Rim = (float)t.Rim, Material = t.Material }
            : throw new InvalidDataException($"Straßentyp '{name}' fehlt in road_types");
    }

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
    /// <summary>Das flächige Gelände liegt unter der Fahrbahn <see cref="Drop"/> m tiefer als sie, unter dem Geländestreifen daneben nur
    /// <see cref="Skin"/> m tiefer als er. Steigt das Gelände dort an, bleibt es unter einer Linie, die am Rand beginnt und mit <see cref="Rise"/>
    /// steigt, damit kein Viereck (bis 4 m) über die Fahrbahn ragt; zwischen <see cref="DropFull"/> und <see cref="DropEnd"/> läuft das aus.</summary>
    const float Drop = 1f, Skin = 0.1f, Rise = 0.25f, DropFull = 4f, DropEnd = 9f;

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

        public Line(RoadEntry e, IReadOnlyDictionary<string, RoadTypeEntry> types)
        {
            Entry = e;
            Look = Look.Of(types, e.Type);
            if (e.Beside is { } wider) Look = Look with { Left = Look.Left + (float)wider[0], Right = Look.Right + (float)wider[1] };
            Deck = types[e.Type].Deck is { Length: > 0 } deck ? Look.Of(types, deck) : Look;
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
            // an Kreuzungen und Übergängen ist die Richtung vorgegeben
            static Vector3 Slope(double[] d) => new Vector3((float)d[0], (float)d[1], (float)d[2]) / (float)Math.Sqrt(d[0] * d[0] + d[2] * d[2]);
            if (e.Start?.Direction is { } a) t[0] = Slope(a);
            if (e.End?.Direction is { } b) t[n - 1] = Slope(b);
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

        /// <summary>Schließt am Anfang bzw. Ende eine Kreuzung oder Straße an (sonst freies Ende oder Kartenrand)?</summary>
        public bool Joined(bool end) => (end ? Entry.End : Entry.Start) is not null;

        public bool Bridge(float at) => Entry.Bridges.Any(b => at > b[0] && at < b[1]);
        public TunnelEntry? Tunnel(float at) => Entry.Tunnels.Find(t => at > t.From && at < t.To);

        /// <summary>Stellen, an denen ein Stück enden muss: Anfang, Enden von Brücken und Tunneln, Ende.</summary>
        public List<float> Breaks()
        {
            var r = new List<float> { 0 };
            foreach (float b in Entry.Bridges.SelectMany(b => b).Concat(Entry.Tunnels.SelectMany(t => new[] { t.From, t.To })).Select(b => (float)b).Order())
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
            if (line.Bridge((at + end) / 2) && !line.Entry.Ghost) { res.AddRange(Bridges.Pieces(line, at, end)); continue; }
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

    /// <summary>Teilt die Stücke zusätzlich dort, wo neben der Straße der Boden wechselt: Der Außenrand des Banketts hat je Stück und Seite nur
    /// ein Material. Liegt schon ein Knoten zu nah, rückt er dorthin, wenn die Linie das zulässt. Wechsel unter <see cref="MinNarrow"/> m zählen nicht.</summary>
    internal static void Divide(Line line, List<float> nodes, Landcover.Index ground)
    {
        if (line.Length < 2 * MinNarrow) return;
        var fix = line.Breaks();
        foreach (float sign in new[] { -1f, 1f })
        {
            float edge = (sign < 0 ? line.Look.Left : line.Look.Right) + line.Look.Rim;
            (Token, float)? At(float s)
            {
                var (p, d) = line.Node(s); var n = Vector2.Normalize(new Vector2(-d.Z, d.X)) * sign;
                return ground.Beside(new Vector2(p.X, p.Z) + n * edge, n);
            }
            var runs = new List<(float From, (Token, float)? Mat)> { (0, At(0)) };
            for (float s = 1; s < line.Length; s++)
                if (!Equals(At(s), runs[^1].Mat))
                {
                    float a = s - 1, b = s;
                    for (int k = 0; k < 5; k++) { float c = (a + b) / 2; if (Equals(At(c), runs[^1].Mat)) a = c; else b = c; }
                    if (s - runs[^1].From < MinNarrow && runs.Count > 1) runs.RemoveAt(runs.Count - 1);
                    if (!Equals(At(s), runs[^1].Mat)) runs.Add((b, At(s)));
                }
            foreach (var (cut, _) in runs.Skip(1))
            {
                int i = nodes.FindIndex(x => x > cut);
                if (i < 1 || line.Bridge(cut) || line.Tunnel(cut) is not null) continue;
                float before = cut - nodes[i - 1], after = nodes[i] - cut;
                if (before >= MinNarrow && after >= MinNarrow) { nodes.Insert(i, cut); continue; }
                int near = before < after ? i - 1 : i;
                if (MathF.Min(before, after) < 0.3f || near == 0 || near == nodes.Count - 1 || fix.Any(f => MathF.Abs(f - nodes[near]) < 0.01f)) continue;
                float prev = nodes[near - 1], next = nodes[near + 1];
                if (cut - prev >= MinNarrow && next - cut >= MinNarrow && Follows(line, prev, cut) && Follows(line, cut, next)) nodes[near] = cut;
            }
        }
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

    /// <summary>Querschnitt der gebauten Fahrbahn: Vorlagenlinie, Richtung, Höhe, linker Rand samt Bankett, Abstand zum nächsten freien Ende der
    /// Straße.</summary>
    readonly record struct Section(Vector2 P, Vector2 T, float Y, float Left, float End);

    sealed record Part(int Road, Section[] Q, float Right, bool Bridge);

    /// <summary>Abstand eines Punkts zum Fahrbahnrand samt Bankett (negativ: auf der Fahrbahn), Höhe der Fahrbahn dort und
    /// Überstand über das Ende des Abschnitts (m, 0 = daneben), <paramref name="Q"/>: diese Stelle auf der Vorlagenlinie bzw. am Rand der Kreuzung,
    /// <paramref name="End"/>: Abstand zum nächsten freien Ende der Straße. Kreuzungen haben negative Nummern (<see cref="Index.Number"/>).</summary>
    internal readonly record struct Hit(int Road, float Edge, float Y, float Beyond, bool Bridge, Vector2 Q, float End = float.PositiveInfinity);

    /// <summary>Fahrbahnen und Knoten aller Straßen und die Kreuzungen mit den Regeln fürs Gelände.</summary>
    public sealed class Index
    {
        const float Cell = 16f, Step = 2.5f, Tile = 24f;
        /// <summary>Fahrbahnen mit weniger Höhenunterschied (m) liegen nebeneinander, sonst übereinander.</summary>
        const float Level = 2f;
        /// <summary>Straßen mit den Wegen ihrer Knoten und je Stück, ob es links ein Bankett hat.</summary>
        internal readonly List<(Line Line, List<float> Nodes, bool[] Shoulder)> Lines = [];
        /// <summary>Punkte, an denen mehrere Spalten eines Geländestreifens enden.</summary>
        internal readonly List<Vector3> Fans = [];
        readonly List<Part> parts = [];
        readonly Dictionary<(int, int), List<(int Part, int Seg)>> cells = [];
        static readonly List<(int Part, int Seg)> None = [];
        internal readonly List<JunctionArea> Junctions = [];
        readonly Dictionary<(int, int), List<int>> around = [];

        /// <summary>Nummer einer Kreuzung unter den Fahrbahnen: vor allen Straßen.</summary>
        internal static int Number(int junction) => -1 - junction;

        /// <summary>Senkt eine Geländehöhe in die Gewässer ab (x, z, h) → h.</summary>
        public Func<float, float, float, float> Wet = (_, _, h) => h;
        /// <summary>Durchfahrten unter den Brücken.</summary>
        readonly Bridges.Passages passages;
        internal readonly Tunnels.Field Tunnels = new();

        public Index(IReadOnlyList<RoadEntry> roads, IReadOnlyDictionary<string, RoadTypeEntry> types, IEnumerable<JunctionEntry>? junctions = null, Landcover.Index? ground = null)
        {
            passages = new(roads.SelectMany(r => r.Crossings));
            foreach (var j in junctions ?? [])
            {
                var area = new JunctionArea(j);
                if (j.Span is null) foreach (var c in Cells(area.Min - new Vector2(Reach), area.Max + new Vector2(Reach)))
                {
                    if (!around.TryGetValue(c, out var l)) around[c] = l = [];
                    l.Add(Junctions.Count);
                }
                Junctions.Add(area);
            }
            foreach (var line in roads.Select(e => new Line(e, types)))
            {
                var nodes = Fit(line);
                if (ground is not null && !line.Entry.Ghost) Divide(line, nodes, ground);
                Lines.Add((line, nodes, Enumerable.Repeat(true, nodes.Count - 1).ToArray()));
                foreach (var t in line.Entry.Tunnels)
                {
                    var inside = Enumerable.Range(0, nodes.Count - 1).Where(i => line.Tunnel((nodes[i] + nodes[i + 1]) / 2) == t).ToList();
                    if (inside.Count > 0) Tunnels.Add(new(t, !IsFoot(line.Entry), line.Look, [.. Enumerable.Range(inside[0], inside.Count + 1).Select(i => line.Node(nodes[i]))]));
                }
            }
            Rebuild();
            // Linkes Bankett nur, wo es nicht bis an die Gegenfahrbahn (samt deren Bankett) reicht
            var narrow = new List<(bool[] Shoulder, int Piece)>();
            for (int road = 0; road < Lines.Count; road++)
            {
                var (line, nodes, shoulder) = Lines[road];
                if (Soft(road)) continue;                                      // Vorlagen alter Bauart haben ihren Rand fest
                for (int i = 0; i < shoulder.Length; i++)
                {
                    var a = line.Node(nodes[i]); var b = line.Node(nodes[i + 1]);
                    for (int k = 0; k <= 20; k++)
                    {
                        var (p, d) = Piece(a, b, k / 20f); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
                        var edge = new Vector2(p.X, p.Z) + new Vector2(t.Y, -t.X) * (line.Look.Left + line.Look.Rim);
                        if (Near(edge, true).Any(n => n.Road >= 0 && n.Road != road && n.Edge < 0.3f && MathF.Abs(n.Y - p.Y) < Level)) { narrow.Add((shoulder, i)); break; }
                    }
                }
            }
            foreach (var (shoulder, i) in narrow) shoulder[i] = false;
            if (narrow.Count > 0) Rebuild();
            Tunnels.Settle(p => Near(p, false));
        }

        void Rebuild()
        {
            parts.Clear(); cells.Clear();
            for (int road = 0; road < Lines.Count; road++)
            {
                var (line, nodes, _) = Lines[road];
                int Kind(int piece) { float at = (nodes[piece] + nodes[piece + 1]) / 2; return line.Bridge(at) ? 1 : line.Tunnel(at) is null ? 0 : -1; }
                // zusammenhängende Stücke mit bzw. ohne Brücke; was im Tunnel liegt, formt kein Gelände
                for (int first = 0, i = 1; i < nodes.Count; i++)
                    if (i == nodes.Count - 1 || Kind(i) != Kind(first))
                    {
                        bool bridge = Kind(first) > 0; var look = bridge ? line.Deck : line.Look;
                        if (Kind(first) >= 0) Add(new(road, Sections(road, first, i, look), look.Right + look.Rim, bridge));
                        first = i;
                    }
            }
        }

        /// <summary>Querschnitte der Stücke zwischen zwei Knoten.</summary>
        Section[] Sections(int road, int from, int to, Look look)
        {
            var (line, nodes, shoulder) = Lines[road];
            var q = new List<Section>();
            float start = line.Joined(false) ? float.PositiveInfinity : 0, stop = line.Joined(true) ? float.PositiveInfinity : line.Length;
            for (int i = from; i < to; i++)
            {
                var a = line.Node(nodes[i]); var b = line.Node(nodes[i + 1]);
                float left = look.Left + (shoulder[i] ? look.Rim : 0);
                int n = Math.Max(1, (int)MathF.Ceiling((nodes[i + 1] - nodes[i]) / Step));
                for (int k = i == from ? 0 : 1; k <= n; k++)
                {
                    var (p, d) = Piece(a, b, k / (float)n); float at = nodes[i] + (nodes[i + 1] - nodes[i]) * k / n;
                    q.Add(new(new(p.X, p.Z), Vector2.Normalize(new(d.X, d.Z)), p.Y, left, MathF.Min(MathF.Abs(at - start), MathF.Abs(stop - at))));
                }
            }
            return [.. q];
        }

        void Add(Part part)
        {
            int id = parts.Count; parts.Add(part);
            float r = MathF.Max(part.Q.Max(q => q.Left), part.Right) + Reach;
            for (int k = 0; k + 1 < part.Q.Length; k++)
                foreach (var c in Cells(Vector2.Min(part.Q[k].P, part.Q[k + 1].P) - new Vector2(r), Vector2.Max(part.Q[k].P, part.Q[k + 1].P) + new Vector2(r)))
                {
                    if (!cells.TryGetValue(c, out var l)) cells[c] = l = [];
                    l.Add((id, k));
                }
        }

        static IEnumerable<(int, int)> Cells(Vector2 a, Vector2 b)
        {
            for (int i = (int)MathF.Floor(a.X / Cell); i <= (int)MathF.Floor(b.X / Cell); i++)
                for (int j = (int)MathF.Floor(a.Y / Cell); j <= (int)MathF.Floor(b.Y / Cell); j++) yield return (i, j);
        }

        /// <summary>Nächste Stelle jeder Fahrbahn und Kreuzung in Reichweite; ohne <paramref name="all"/> nur, was keine Stirnwand eines Tunnels abtrennt.</summary>
        List<Hit> Near(Vector2 p, bool bridges, bool all = false)
        {
            var res = new List<Hit>(); var cell = ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));
            if (around.TryGetValue(cell, out var js))
                foreach (int j in js)
                    if (Junctions[j].At(p, Reach) is { } a) res.Add(new(Number(j), a.Edge, a.Y, 0, false, a.Q, Junctions[j].End(p)));
            var l = cells.GetValueOrDefault(cell) ?? None;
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
                Vector2 t = Vector2.Normalize(qa.T + (qb.T - qa.T) * bestU), foot = qa.P + (qb.P - qa.P) * bestU, v = p - foot;
                float side = -v.X * t.Y + v.Y * t.X, along = Vector2.Dot(v, t);
                float edge = MathF.Max(side - part.Right, -side - qb.Left);
                bool start = best == 0 && bestU <= 0 && along < 0, end = best == part.Q.Length - 2 && bestU >= 1 && along > 0;
                float beyond = start || end ? MathF.Abs(along) : 0;
                if (beyond > 0) edge = edge > 0 ? MathF.Sqrt(edge * edge + beyond * beyond) : beyond;
                if (edge < Reach) res.Add(new(part.Road, edge, qa.Y + (qb.Y - qa.Y) * bestU, beyond, part.Bridge, foot, float.IsInfinity(qa.End) ? qa.End : qa.End + (qb.End - qa.End) * bestU));
            }
            if (!all && res.Count > 0) Tunnels.Part(p, res);
            return res;
        }

        /// <summary>Abstand zum nächsten Fahrbahnrand (Brücken eingeschlossen; negativ auf der Fahrbahn, sonst höchstens <see cref="Reach"/>).</summary>
        public float Distance(Vector2 p)
        {
            float d = Reach;
            foreach (var h in Near(p, true)) d = MathF.Min(d, h.Edge);
            return d;
        }

        /// <summary>So breit (m, höchstens <see cref="Side"/>) ist der Geländestreifen an der Stelle <paramref name="p"/> eines Fahrbahnrands in Richtung
        /// <paramref name="n"/>: bis ein anderer Rand näher liegt. Dort treffen sich die Streifen beider Seiten; liefen sie weiter, durchdrängen sie sich.
        /// Auch in engen Kurven und Ecken überschlägt er sich so nicht. Vor den Enden einer Straße liegt kein Streifen, dort läuft er durch. An der
        /// Stirnwand eines Tunnels endet er.</summary>
        internal float Room(Vector2 p, Vector2 n)
        {
            float side = Math.Clamp(Tunnels.Wall(p, n) - 0.08f, 0.1f, Side);
            // liegt die Stelle selbst schon auf einer Fläche (Bankett des nächsten Stücks), zählt deren Rand erst von dort an
            var start = Near(p, false).GroupBy(h => h.Road).ToDictionary(g => g.Key, g => MathF.Min(0, g.Min(h => h.Edge)));
            // und läuft der Streifen erst an der Stirnseite einer Kreuzung entlang, die hier breiter ist als die Straße, von deren Ecke an
            for (float t = 0.1f; t < 1.55f; t += 0.1f)
                foreach (var h in Near(p + n * t, false))
                    if (h.Road < 0 && h.Edge < 0.05f && start.TryGetValue(h.Road, out float s) && s > -t - 0.05f) start[h.Road] = -t;
            bool Free(float t) => Near(p + n * t, false).All(h => h.Beyond > 0 || h.Edge > 0.98f * t - 0.02f + start.GetValueOrDefault(h.Road));
            float a = 0, b = 0;
            while (b < side) { b = MathF.Min(b + 0.5f, side); if (!Free(b)) break; a = b; }
            if (a >= side) return side;
            while (b - a > 0.02f) { float c = (a + b) / 2; if (Free(c)) a = c; else b = c; }
            return MathF.Min(side, a + 0.05f);
        }

        /// <summary>Liegt ein Wasserlauf dieser halben Breite unter der Straße oder ihrer Böschung? Dort läuft er im Durchlass.</summary>
        public bool Covers(Vector2 p, float half) => Near(p, false).Any(n => n.Edge < Flat + Bank + half);

        /// <summary>Sichtbare Geländehöhe: am Fahrbahnrand Fahrbahnhöhe, dann stetig in die Rasterhöhe h; zwischen zwei
        /// Fahrbahnen stetig von der einen zur anderen.</summary>
        public float Ground(float x, float z, float h) => Surface(Near(new(x, z), false), x, z, h);

        /// <summary>Neben den Stirnwänden der Tunnel gehen beide Seiten ineinander über, hinter ihren Enden gilt nur noch das übrige Gelände.</summary>
        float Surface(List<Hit> near, float x, float z, float h)
        {
            float open = Tunnels.Join(new(x, z)), y = Surface(near, x, z, h, false);
            return open > 0 ? y + (Surface(Near(new(x, z), false, true), x, z, h, true) - y) * open : y;
        }

        float Surface(List<Hit> near, float x, float z, float h, bool open)
        {
            float g = near.Count == 0 ? h : Blend(near, h);
            if (!open) g = Tunnels.Shape(new(x, z), near, g, h);
            if (near.Count == 0) return Below(x, z, near, Wet(x, z, g));
            // Gewässer schneiden in den Damm ein, aber nie bis an die Fahrbahn
            return Below(x, z, near, g + (Wet(x, z, g) - g) * Math.Clamp((near.Min(n => n.Edge) - Flat) / Bank, 0, 1));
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
                    if (n.Road >= 0 && n.Road != road && MathF.Abs(n.Y - p.Y) < Level) room = MathF.Min(room, n.Edge);
            }
            return room;
        }

        internal static float Blend(IEnumerable<Hit> near, float h)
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

        /// <summary>Höhe des flächigen Geländes: unter der Fahrbahn und neben ihr tiefer als die sichtbare Höhe (<see cref="Drop"/>), damit es
        /// nirgends über sie ragt; am freien Ende einer Straße fast auf ihrer Höhe, dort liegt kein Geländestreifen davor. In einen Tunnel hängt es nicht.</summary>
        public float Fill(float x, float z, float h)
        {
            var near = Near(new(x, z), false);
            float y = Surface(near, x, z, h), drop = 0, fine = Tunnels.AtWall(x, z) ? 3 : 1;        // dort sind die Felder kleiner
            static float Fade(float edge) => Math.Clamp((DropEnd - edge) / (DropEnd - DropFull), 0, 1);
            foreach (var n in near)
                drop = MathF.Max(drop, n.Edge <= 0 ? Drop * Math.Clamp(n.End / DropFull, 0.05f, 1)
                    : MathF.Max(Skin * Fade(n.Edge), (y - n.Y - Rise * n.Edge) * Fade(n.Edge * fine)));
            return MathF.Max(y - drop, MathF.Min(Tunnels.Roof(new(x, z)), y - 0.03f));
        }

        /// <summary>Hat diese Straße statt eines Banketts einen weichen Rand? Bei Vorlagen alter Bauart (Trampelpfade) läuft ihr Belag in der ersten Reihe des
        /// Geländestreifens ins Gras aus.</summary>
        internal bool Soft(int road) => road >= 0 && road < Lines.Count && Lines[road].Line.Look.Material != "";

        /// <summary>Höhe eines Punkts im Geländestreifen der Straße <paramref name="own"/>, <paramref name="from"/> m neben ihrem Rand;
        /// die vorige Reihe liegt bei <paramref name="last"/> auf der Höhe <paramref name="y"/>. Erreicht der Streifen eine fremde Fahrbahn,
        /// läuft er in gerader Linie auf deren Rand zu und bleibt darunter (<paramref name="under"/>; <paramref name="top"/>: Höhe der eigenen Fahrbahn). Wo zwei Streifen
        /// übereinander liegen, etwas unter dem der vorher genannten Straße.</summary>
        internal float SideHeight(int own, float top, float x, float z, float h, float from, float last, float y, ref bool under, bool soft = false)
        {
            var near = Near(new(x, z), false);
            float ground = Surface(near, x, z, h), drop = from >= Side - 0.01f ? 0.1f : 0;      // Außenrand unter das flächige Gelände
            if (under) return MathF.Min(ground - 0.3f, y);
            foreach (var n in near)
            {
                if (n.Road == own) continue;
                if (top - n.Y > Level && n.Edge < MathF.Min(3, from))
                {
                    // tiefere Straße: schon neben ihr unter deren eigenen Geländestreifen, der bis zur Mitte zwischen beiden reicht
                    ground = MathF.Min(ground, n.Y - 0.5f);
                    continue;
                }
                // zwei Wege, die sich treffen: Der weiche Rand läuft knapp unter dem anderen durch
                if (soft && n.Edge < 1 && n.Road > own && Soft(n.Road) && MathF.Abs(top - n.Y) < 0.5f) { ground = MathF.Min(ground, n.Y - 0.06f); if (n.Edge < 0.1f) continue; }
                if (soft && n.Edge < 0.1f && n.Road < own && Soft(n.Road) && MathF.Abs(top - n.Y) < 0.5f) { ground = MathF.Min(ground, n.Y - 0.03f); continue; }
                if (n.Edge < 0.1f)
                {
                    float low = n.Y - 0.03f - 0.1f * MathF.Max(0, y - n.Y), gap = from + n.Edge - last;      // Rand der fremden Fahrbahn ab der vorigen Reihe
                    under = true;
                    return gap <= 0 ? low - 0.3f : MathF.Min(low, y + (low - y) * (from - last) / MathF.Max(gap, 0.1f));
                }
                if (n.Road < own) drop = MathF.Max(drop, 0.05f * Math.Clamp(Side - n.Edge, 0, 1));
            }
            return ground - drop;
        }

        /// <summary>Rechtecke entlang der Fahrbahnen für feine Geländereihen.</summary>
        public List<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects()
        {
            var res = passages.ZoneRects();
            res.AddRange(Tunnels.ZoneRects());
            foreach (var j in Junctions.Where(j => j.Shapes))
                for (float x = j.Min.X - Reach; x < j.Max.X + Reach; x += Tile)
                    for (float z = j.Min.Y - Reach; z < j.Max.Y + Reach; z += Tile)
                        if (j.At(new(x + Tile / 2, z + Tile / 2), Reach + Tile * 0.71f) is not null) res.Add((new(x, z), new(x + Tile, z + Tile), false));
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

    /// <summary>Straßen und Kreuzungen setzen; <paramref name="raw"/> liefert die Geländehöhe ohne Straßen und Gewässer.</summary>
    public static Result Emit(Map map, Index index, Func<float, float, float> raw, IReadOnlyList<Junctions.Site>? sites = null)
    {
        int bridges = 0; float aside = 0, radius = float.PositiveInfinity;
        var km = new Dictionary<string, float>();
        // Hilfslinien stehen hinter allen Straßen
        var lines = index.Lines.Where(l => !l.Line.Entry.Ghost).ToList();
        if (index.Lines.Take(lines.Count).Any(l => l.Line.Entry.Ghost)) throw new InvalidDataException("roads: Hilfslinien (ghost) müssen hinter allen Straßen stehen");
        var at = lines.Select(l => l.Nodes.Select(l.Line.Node).ToList()).ToList();
        var roads = lines.Select((l, id) => (l.Line.Entry, Made: Build(map, index, id, at[id]))).ToList();
        // Übergänge ohne Kreuzung teilen sich einen Knoten, die Kreuzungen hängen an den Enden ihrer Straßen
        foreach (var (e, made) in roads)
            if (e.End?.Road is { } next) made[^1].ForwardNode.Merge(roads[next].Made[0].Node);
        Junctions.Place(map, sites ?? [], roads);
        for (int id = 0; id < roads.Count; id++)
        {
            var made = roads[id].Made;
            // Richtungen der glatten Linie statt der von TruckLib gemittelten
            for (int i = 0; i < at[id].Count; i++)
            {
                var n = i < made.Count ? made[i].Node : made[^1].ForwardNode;
                n.Rotation = MathEx.GetNodeRotation(at[id][i].T);
                n.FreeRotation = true;
            }
        }
        for (int id = 0; id < roads.Count; id++)
        {
            var (e, made) = roads[id]; var (line, _, shoulder) = index.Lines[id];
            string key = e.Ref ?? e.Highway;
            km[key] = km.GetValueOrDefault(key) + line.Length / 1000;
            bridges += e.Bridges.Count;
            for (int i = 0; i < made.Count; i++)
            {
                var (look, a, b) = (line.Look, at[id][i], at[id][i + 1]);
                made[i].Recalculate();
                Shape(made[i].Left.Terrain, index, id, a, b, -1, look.Left + (shoulder[i] ? look.Rim : 0), raw);
                Shape(made[i].Right.Terrain, index, id, a, b, +1, look.Right + look.Rim, raw);
                radius = MathF.Min(radius, Radius(a, b));
            }
            foreach (var o in e.Points)
                if (Aside(line, at[id], o) is var d && d > aside) aside = d;
        }
        bridges += index.Lines.Skip(lines.Count).Sum(l => l.Line.Entry.Bridges.Count);
        Junctions.Shape(sites ?? [], index, raw);
        Meet(map, index.Fans);
        int pillars = Bridges.Pillars(map, index.Lines.Select(l => l.Line), index.Ground, raw);
        return new(roads.Sum(r => r.Made.Count), km, bridges, pillars, aside, radius);
    }

    /// <summary>Stücke einer Straße zwischen ihren Knoten.</summary>
    static List<Road> Build(Map map, Index index, int id, List<(Vector3 P, Vector3 T)> at)
    {
        var (line, nodes, shoulder) = index.Lines[id];
        var made = new List<Road>();
        for (int i = 0; i + 1 < at.Count; i++)
        {
            float mid = (nodes[i] + nodes[i + 1]) / 2; bool bridge = line.Bridge(mid);
            float size = bridge || line.Tunnel(mid) is not null ? 0 : Side; var look = bridge ? line.Deck : line.Look;
            var r = made.Count == 0 ? Road.Add(map, at[0].P, at[1].P, look.Type, size, size) : made[^1].Append(at[i + 1].P, look.Type, size, size);
            r.Right.Look = look.Surface;
            if (look.Variant != "") r.Right.Variant = look.Variant;
            r.Right.LeftEdge = shoulder[i] ? look.Shoulder : "";
            r.Right.RightEdge = look.Shoulder;
            if (look.Material != "") r.Material = look.Material;
            if (line.Entry.Closed) { r.AiVehicles = false; r.GpsAvoid = true; }
            if (IsFoot(line.Entry)) { r.ShowInUiMap = false; r.GpsAvoid = true; }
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
        return made;
    }

    /// <summary>Eckpunkte des Geländestreifens in Weltachsen ab dem Anfangsknoten; Reihe 0 setzt das Spiel an den Modellrand.</summary>
    static void Shape(RoadTerrain side, Index index, int id, (Vector3 P, Vector3 T) a, (Vector3 P, Vector3 T) b, float sign, float edge, Func<float, float, float> raw)
    {
        var q = side.QuadData;
        q.Offsets.Clear();
        if (side.Size <= 0) return;
        var rows = TerrainFill.RowDistances(side.Size);
        if (rows.Count != q.Rows + 1) throw new InvalidOperationException($"Geländestreifen: {q.Rows} Reihen, erwartet {rows.Count - 1}");
        var at = new (Vector3 P, Vector2 N)[q.Cols + 1];
        for (int i = 0; i <= q.Cols; i++)
        {
            var (p, d) = Piece(a, b, i / (float)q.Cols); var n = Vector2.Normalize(new Vector2(-d.Z, d.X)) * sign;
            if (i == 0 || i == q.Cols) n = index.Tunnels.Against(new(p.X, p.Z), n);
            at[i] = (p + new Vector3(n.X, 0, n.Y) * edge, n);
        }
        var share = Shares(index, at, rows);
        for (int i = 0; i < at.Length; i++) Column(q, index, id, i, at[i].P, at[i].N, share[i], rows, a.P, raw);
        Gather(q, [.. at.Select(p => p.P - a.P)], a.P, index.Fans);
    }

    /// <summary>Laufen mehrere Streifen auf dieselbe Stelle zu, etwa auf die Mitte einer Verkehrsinsel, treffen sich alle in einem Punkt.</summary>
    internal static void Meet(Map map, List<Vector3> fans)
    {
        const float Reach = 1.2f;
        static Vector2 Flat(Vector3 v) => new(v.X, v.Z);
        var centres = new List<Vector3>();
        foreach (var f in fans)
        {
            int k = centres.FindIndex(c => Vector2.Distance(Flat(c), Flat(f)) < Reach);
            if (k < 0) centres.Add(f); else centres[k] = (centres[k] + f) / 2;
        }
        var cells = centres.ToLookup(c => ((int)MathF.Floor(c.X / 4), (int)MathF.Floor(c.Z / 4)));
        var sides = map.MapItems.Values.OfType<Road>().SelectMany(r => new[] { (r.Node.Position, Q: r.Left.Terrain.QuadData, r.Left.Terrain.Size), (r.Node.Position, Q: r.Right.Terrain.QuadData, r.Right.Terrain.Size) })
            .Concat(map.MapItems.Values.OfType<Prefab>().SelectMany(p => p.PrefabNodes.Take(p.Nodes.Count).Select(n => (p.Nodes[0].Position, Q: n.Terrain.QuadData, n.Terrain.Size))));
        foreach (var (at, q, size) in sides.Where(s => s.Size > 0 && s.Q.Rows > 0))
            for (int k = 0; k < q.Offsets.Count; k++)
            {
                if (q.Offsets[k].Y != q.Rows) continue;
                var p = at + q.Offsets[k].Data; int x = (int)MathF.Floor(p.X / 4), z = (int)MathF.Floor(p.Z / 4);
                var near = Enumerable.Range(-1, 3).SelectMany(i => Enumerable.Range(-1, 3).SelectMany(j => cells[(x + i, z + j)]))
                    .Where(c => Vector2.Distance(Flat(c), Flat(p)) < Reach && MathF.Abs(c.Y - p.Y) < 0.5f).ToList();
                if (near.Count > 0) q.Offsets[k] = q.Offsets[k] with { Data = near.MinBy(c => Vector2.Distance(Flat(c), Flat(p))) - at };
            }
    }

    /// <summary>Wo Spalten zusammenlaufen (Inseln, Innenseiten von Bögen), enden sie in einem gemeinsamen Punkt. Sonst lägen dort schmale, steile oder
    /// umgeklappte Dreiecke, die das Spiel dunkel zeichnet. Die erste und die letzte Spalte gehören auch dem Nachbarstreifen und bleiben stehen.</summary>
    /// <param name="fans">Nimmt die Punkte auf, an denen mehrere Spalten enden (in Weltachsen).</param>
    internal static void Gather(TerrainQuadData q, Vector3[] rim, Vector3 origin, List<Vector3> fans, int first = 0)
    {
        int cols = rim.Length, last = q.Rows; if (last < 1 || cols < 3) return;
        var slot = new Dictionary<(int, int), int>();
        for (int k = 0; k < q.Offsets.Count; k++) slot[(q.Offsets[k].X - first, q.Offsets[k].Y)] = k;
        Vector3 Inner(int i) => last > 1 ? q.Offsets[slot[(i, last - 1)]].Data : rim[i];
        var own = Enumerable.Range(0, cols).Select(i => q.Offsets[slot[(i, last)]].Data).ToArray();
        var group = Enumerable.Range(0, cols).ToArray(); var end = own.ToArray();
        static Vector2 Flat(Vector3 v) => new(v.X, v.Z);
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        bool Bad(int i)
        {
            Vector2 r = Flat(rim[i + 1] - rim[i]), a = Flat(Inner(i)), b = Flat(Inner(i + 1)), c = Flat(end[i]), d = Flat(end[i + 1]);
            if (group[i] == group[i + 1]) return false;
            if (Vector2.Distance(c, d) < 0.35f * MathF.Min(r.Length(), 1)) return true;
            // gleiche Drehrichtung wie das Viereck am Rand, mit etwas Abstand zu entarteten Dreiecken
            float turn = MathF.Sign(Cross(r, Flat(own[i] - rim[i]) + Flat(own[i + 1] - rim[i + 1])));
            return turn * Cross(d - a, c - a) < 0.01f || turn * Cross(b - a, d - a) < 0;
        }
        for (int round = 0, left = 1; round < 200 && left > 0; round++)
        {
            left = 0;
            for (int i = 0; i + 1 < cols; i++)
            {
                if (!Bad(i)) continue;
                left++;
                int from = group[i], to = group[i + 1];
                var all = Enumerable.Range(0, cols).Where(k => group[k] == from || group[k] == to).ToList();
                var mean = all.Aggregate(Vector3.Zero, (s, k) => s + own[k]) / all.Count; float low = all.Min(k => own[k].Y);
                if (mean.Y - low > 0.4f) mean.Y = low;                 // neben einer tieferen Straße unter deren Streifen bleiben
                var point = all[0] == 0 ? own[0] : all[^1] == cols - 1 ? own[^1] : mean;
                if ((all[0] > 0 || all[^1] < cols - 1) && all.All(k => Vector2.Distance(Flat(own[k]), Flat(point)) < 2))
                {
                    foreach (int k in all) { end[k] = point; group[k] = from; }
                    continue;
                }
                // liegen die Enden zu weit auseinander, werden beide Spalten kürzer
                foreach (int g in new[] { from, to })
                    foreach (int k in Enumerable.Range(0, cols).Where(k => group[k] == g && k > 0 && k < cols - 1))
                        end[k] = own[k] = Vector3.Lerp(own[k], Inner(k), 0.05f);
                for (int k = 1; k < cols - 1; k++) if (group[k] == from || group[k] == to) group[k] = k;
            }
        }
        fans.AddRange(Enumerable.Range(0, cols).GroupBy(k => group[k]).Where(g => g.Count() > 3).Select(g => origin + end[g.First()]));
        for (int i = 0; i < cols; i++) q.Offsets[slot[(i, last)]] = q.Offsets[slot[(i, last)]] with { Data = end[i] };
    }

    /// <summary>Anteil der vollen Breite, den jede Spalte eines Streifens bekommt: so viel Platz ist (<see cref="Index.Room"/>), aber nie über die Stelle
    /// hinaus, an der sich benachbarte Spalten kreuzen. Dahinter wären die Dreiecke umgeklappt, und das Spiel zeichnet sie schwarz.</summary>
    internal static float[] Shares(Index index, (Vector3 P, Vector2 N)[] at, List<float> rows)
    {
        var res = at.Select(a => index.Room(new(a.P.X, a.P.Z), a.N) / Side).ToArray();
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        bool Folded(int i)
        {
            Vector2 a = new(at[i].P.X, at[i].P.Z), b = new(at[i + 1].P.X, at[i + 1].P.Z), along = b - a, n = at[i].N + at[i + 1].N;
            float turn = MathF.Sign(Cross(along, n));
            for (int j = 1; j < rows.Count - 1; j++)               // um die äußerste Reihe kümmert sich Gather
            {
                Vector2 a0 = a + at[i].N * rows[j - 1] * res[i], a1 = a + at[i].N * rows[j] * res[i], b0 = b + at[i + 1].N * rows[j - 1] * res[i + 1], b1 = b + at[i + 1].N * rows[j] * res[i + 1];
                if (MathF.Min(MathF.Min(Cross(b0 - a0, a1 - a0), Cross(b0 - a0, b1 - a0)), MathF.Min(Cross(b1 - a1, a1 - a0), Cross(b1 - a1, b1 - b0))) is var low
                    && MathF.Max(MathF.Max(Cross(b0 - a0, a1 - a0), Cross(b0 - a0, b1 - a0)), MathF.Max(Cross(b1 - a1, a1 - a0), Cross(b1 - a1, b1 - b0))) is var high
                    && (turn > 0 ? low < -1e-4f : high > 1e-4f)) return true;
            }
            return false;
        }
        // abwechselnd beide Nachbarn kürzen; was danach noch fehlt, füllt das Raster darunter
        for (int round = 0, folded = 1; round < 400 && folded > 0; round++)
        {
            folded = 0;
            for (int i = 0; i + 1 < at.Length; i++)
                if (Folded(i)) { folded++; if (res[i] >= res[i + 1]) res[i] *= 0.99f; else res[i + 1] *= 0.99f; }
        }
        return res;
    }

    /// <summary>Eine Spalte von Eckpunkten: von der Stelle <paramref name="p"/> am Rand in Richtung <paramref name="n"/>, die Reihen auf den freien
    /// Platz gestaucht (<see cref="Shares"/>), abgelegt ab <paramref name="origin"/>.</summary>
    internal static void Column(TerrainQuadData q, Index index, int own, int i, Vector3 p, Vector2 n, float share, List<float> rows, Vector3 origin, Func<float, float, float> raw)
    {
        float y = p.Y, size = rows[^1]; bool under = false, soft = index.Soft(own);
        // ein weicher Rand behält seine Breite, nur die Reihen dahinter werden gestaucht
        float At(int j) => !soft || j == 0 ? rows[j] * share : rows[1] + (rows[j] - rows[1]) * MathF.Max(0.2f, size * share - rows[1]) / (size - rows[1]);
        for (int j = 1; j < rows.Count; j++)
        {
            float d = At(j), x = p.X + n.X * d, z = p.Z + n.Y * d, h = raw(x, z);
            y = index.SideHeight(own, p.Y, x, z, float.IsNaN(h) ? p.Y : h, d, At(j - 1), y, ref under, soft);
            q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(x - origin.X, y - origin.Y, z - origin.Z) });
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
