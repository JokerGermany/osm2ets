// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Unterführungen als Tunnel: Die Straße darüber und ihr Damm laufen unverändert weiter, der untere Weg führt durch eine Röhre mit einer Stirnwand an
/// jedem Ende. Röhre und Wände sind ein eigenes Modell je Tunnel (Maße nach der Straße, Höhen nach dem Gelände), hier gerechnet, samt Textur;
/// nichts davon stammt aus dem Spiel.
/// Das Gelände bleibt überall eine Fläche, nur an der Stirnwand hat es zwei Höhen: davor den Einschnitt der Straße, dahinter die Böschung des Damms.
/// <see cref="Field"/> gibt beide vor. Die Felder des flächigen Geländes, die quer durch die Wand liefen, werden gelöscht (Material
/// <see cref="TerrainQuadData.QuadErase"/>, so auch in der SCS-Karte); auf beiden Seiten schließt je ein Geländestück bündig an die Wand an.
/// </summary>
public static class Tunnels
{
    public const string Folder = "model/osm2ets", DefFile = "def/world/model.osm2ets.sii";
    const string Concrete = "concrete";
    internal const string ConcreteMaterial = $"/{Folder}/{Concrete}.mat";

    /// <summary>Böschung am Portal 1:1,5; ebener Streifen neben dem Bankett (m). Auch in osm2ets/tunnels.py.</summary>
    internal const float Slope = 1.5f, Flat = 0.5f;
    /// <summary>Stellen so dicht vor der Wand (m) liegen noch davor.</summary>
    internal const float Eps = 0.03f;
    /// <summary>Auf so viel Metern vor und hinter der Wand geht das Gelände in das übrige über; weiter als <see cref="Far"/> m von ihr gilt keine Regel.</summary>
    const float Fade = 12f, Far = 32f;
    /// <summary>Die Böschung beginnt so viel (m) über der vollen Überdeckung. So weit (m) reichen feine Felder und Geländestücke über die Enden der Wand
    /// hinaus, mehr als ein gelöschtes Feld.</summary>
    const float Crown = 0.2f, Spare = 4f;

    // ------------------------------------------------------------------ Lage

    /// <summary>Ende eines Tunnels: Mitte der Öffnung auf der Vorlagenlinie, Richtung in den Berg und quer dazu nach rechts, Höhe der Fahrbahn, Abstand
    /// der Bankettränder rechts und links und Höhe der Decke samt Überdeckung über der Fahrbahn.</summary>
    internal sealed class Portal(Vector3 p, Vector2 into, float right, float left, float cover)
    {
        public readonly Vector2 P = new(p.X, p.Z), In = into, Side = new(-into.Y, into.X);
        public readonly float Y = p.Y, Right = right, Left = left, Top = p.Y + cover + Crown;
        /// <summary>So weit seitlich der Mitte (m) ist die Einschnittböschung so hoch wie die Überdeckung.</summary>
        public readonly float End = MathF.Max(right, left) + Flat + (cover + Crown) * Slope;
        /// <summary>Hält links bzw. rechts eine weitere Straße vor der Wand die Böschung niedrig?</summary>
        public bool TightLeft, TightRight;
        /// <summary>Enden der Stirnwand links und rechts der Mitte (m), gesetzt von <see cref="Field.Measure"/>.</summary>
        public float WallLeft, WallRight;

        /// <summary>So weit seitlich der Mitte (m) trennt die Wand höchstens das Gelände.</summary>
        public float Last(float v) => (v < 0 ? TightLeft : TightRight) ? End : End + 6;

        /// <summary>Zu den Enden der Wand hin laufen die Höhen davor und dahinter zusammen: 0 neben der Öffnung, 1 ab <see cref="Last"/>. Wo die Böschung
        /// von selbst bis an den Hang reicht, erst dort; neben einer weiteren Straße gleich hinter der Öffnung.</summary>
        public float Join(float v)
        {
            float last = Last(v), begin = last > End ? End - 1 : MathF.Max(Right, Left) + 1, k = Math.Clamp((MathF.Abs(v) - begin) / (last - begin), 0, 1);
            return k * k * (3 - 2 * k);
        }

        /// <summary>Meter vom nächsten Ende der Wand nach außen; negativ: neben ihr.</summary>
        public float Beyond(float v) => v < 0 ? -v - WallLeft : v - WallRight;

        /// <summary>Meter hinter der Wand (negativ: davor) und rechts der Mitte.</summary>
        public float U(Vector2 q) => Vector2.Dot(q - P, In);
        public float V(Vector2 q) => Vector2.Dot(q - P, Side);
        public Vector2 At(float u, float v) => P + In * u + Side * v;

        /// <summary>Höhe der Einschnittböschung neben der Straße.</summary>
        public float Bank(float v) => Y + MathF.Max(0, (v > 0 ? v - Right : -v - Left) - Flat) / Slope;

        /// <summary>Liegt eine Fahrbahn dieser Höhe auf der Ebene des Tunnels (sonst darüber)?</summary>
        public bool Low(float y) => y < (Y + Top) / 2;

        /// <summary>Trennt die Wand die beiden Stellen?</summary>
        public bool Between(Vector2 p, Vector2 q)
        {
            float a = U(p), b = U(q), v = V(p), w = V(q);
            if (MathF.Abs(v) >= Last(v) || (a > Eps ? b > 0.3f : b <= 0.3f)) return false;
            float at = MathF.Abs(a - b) < 1e-3f ? w : v + (w - v) * Math.Clamp(a / (a - b), 0, 1);
            return MathF.Abs(at) < Last(at);
        }
    }

    /// <summary>Tunnel einer Straße zwischen zwei Knoten.</summary>
    internal sealed class Tube
    {
        public readonly TunnelEntry Entry;
        /// <summary>Vorlagenlinie in der Röhre, wie das Spiel sie zeichnet.</summary>
        public readonly (Vector3 P, Vector2 T)[] Axis;
        /// <summary>Ränder der Fahrbahn und Innenseiten der Wände links und rechts der Vorlagenlinie.</summary>
        public readonly float RoadLeft, RoadRight, WallLeft, WallRight;
        public readonly Portal[] Portals;
        public float Clear => (float)Entry.Clear;
        public float Cover => (float)(Entry.Clear + Entry.Cover);
        /// <summary>Dicke der Wände (m), nur fürs Gelände darüber.</summary>
        const float Thick = 0.5f;
        /// <summary>Gehstreifen neben der Fahrbahn; Fuß- und Radwege haben keinen.</summary>
        public readonly bool Kerbs;

        public Tube(TunnelEntry entry, bool kerbs, Roads.Look look, List<(Vector3 P, Vector3 T)> nodes)
        {
            (Entry, Kerbs) = (entry, kerbs);
            var axis = new List<(Vector3, Vector2)>();
            for (int i = 0; i + 1 < nodes.Count; i++)
            {
                int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(nodes[i].P, nodes[i + 1].P) / 2.5f));
                for (int k = i == 0 ? 0 : 1; k <= n; k++)
                {
                    var (p, d) = Roads.Piece(nodes[i], nodes[i + 1], k / (float)n);
                    axis.Add((p, Vector2.Normalize(new Vector2(d.X, d.Z))));
                }
            }
            Axis = [.. axis];
            (RoadLeft, RoadRight) = (look.Left, look.Right);
            float beside = Kerbs ? look.Rim + 0.1f : 0.3f, least = Kerbs ? 0 : 1.25f;
            (WallLeft, WallRight) = (MathF.Max(look.Left + beside, least), MathF.Max(look.Right + beside, least));
            float l = look.Left + look.Rim, r = look.Right + look.Rim;
            Portals = [new(Axis[0].P, Axis[0].T, r, l, Cover), new(Axis[^1].P, -Axis[^1].T, l, r, Cover)];
        }

        /// <summary>Nächste Stelle der Röhre, wenn der Punkt zwischen beiden Portalen liegt: Höhe der Fahrbahn und Abstand von der Außenwand.</summary>
        public (float Floor, float Aside)? Beside(Vector2 p)
        {
            if (Portals[0].U(p) <= Eps || Portals[1].U(p) <= Eps) return null;
            float best = float.MaxValue; (float, float)? res = null;
            for (int i = 0; i + 1 < Axis.Length; i++)
            {
                Vector2 a = new(Axis[i].P.X, Axis[i].P.Z), b = new(Axis[i + 1].P.X, Axis[i + 1].P.Z);
                float d = Vector2.Distance(p, Bridges.Nearest(p, a, b, out float u));
                if (d >= best) continue;
                best = d; var t = b - a; bool right = -(p - a).X * t.Y + (p - a).Y * t.X > 0;
                res = (Axis[i].P.Y + (Axis[i + 1].P.Y - Axis[i].P.Y) * u, d - (right ? WallRight : WallLeft) - Thick);
            }
            return res;
        }
    }

    // ------------------------------------------------------------------ Gelände

    /// <summary>Alle Tunnel mit ihren Regeln fürs Gelände.</summary>
    internal sealed class Field
    {
        const float Cell = 32f, Range = 48f;
        public readonly List<Tube> Tubes = [];
        readonly Dictionary<(int, int), List<Tube>> cells = [];
        static readonly List<Tube> None = [];

        public void Add(Tube t)
        {
            Tubes.Add(t);
            var seen = new HashSet<(int, int)>();
            foreach (var (p, _) in t.Axis)
                for (int i = (int)MathF.Floor((p.X - Range) / Cell); i <= (int)MathF.Floor((p.X + Range) / Cell); i++)
                    for (int j = (int)MathF.Floor((p.Z - Range) / Cell); j <= (int)MathF.Floor((p.Z + Range) / Cell); j++)
                        if (seen.Add((i, j))) { if (!cells.TryGetValue((i, j), out var l)) cells[(i, j)] = l = []; l.Add(t); }
        }

        List<Tube> At(Vector2 p) => cells.Count == 0 ? None : cells.GetValueOrDefault(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell))) ?? None;

        /// <summary>Stellt fest, neben welchen Portalen eine weitere Straße liegt; <paramref name="near"/>: Fahrbahnen in Reichweite eines Punkts.</summary>
        public void Settle(Func<Vector2, List<Roads.Hit>> near)
        {
            bool Tight(Portal q, float v) => near(q.At(-2 * Eps, v)).Exists(h => q.Low(h.Y) && h.Y + MathF.Max(0, h.Edge - Flat) / Slope < q.Top - 0.5f);
            foreach (var q in Tubes.SelectMany(t => t.Portals)) (q.TightLeft, q.TightRight) = (Tight(q, -q.End), Tight(q, q.End));
        }

        /// <summary>Setzt die Enden der Stirnwände: wo das Gelände davor und dahinter (fast) gleich hoch liegt; <paramref name="ground"/>: sichtbare Höhe.</summary>
        public void Measure(Func<float, float, float> ground)
        {
            foreach (var q in Tubes.SelectMany(t => t.Portals))
            {
                float Height(float u, float v) { var p = q.At(u, v); return ground(p.X, p.Y); }
                float End(int way)
                {
                    float v = (way > 0 ? q.Right : q.Left) + 0.5f, last = q.Last(way);
                    while (v < last && Height(2 * Eps, way * v) - Height(-2 * Eps, way * v) > 0.25f) v = MathF.Min(v + 0.25f, last);
                    return v;
                }
                (q.WallLeft, q.WallRight) = (End(-1), End(1));
            }
        }

        /// <summary>So viel (m) liegt das flächige Gelände an einer Stirnwand unter den Geländestücken, die dort an sie anschließen (<see cref="Patch"/>).</summary>
        public float Under(Vector2 p)
        {
            float deep = 0;
            foreach (var t in At(p))
                foreach (var q in t.Portals) deep = MathF.Max(deep, 0.15f * Math.Clamp(MathF.Min(Deep - 1 - MathF.Abs(q.U(p)), Spare - 0.5f - q.Beyond(q.V(p))) / 1.5f, 0, 1));
            return deep;
        }

        /// <summary>Was hinter einer Stirnwand auf der Ebene des Tunnels liegt, zählt für das Gelände auf der anderen Seite nicht.</summary>
        public void Part(Vector2 p, List<Roads.Hit> near)
        {
            foreach (var t in At(p))
                foreach (var q in t.Portals) near.RemoveAll(h => q.Low(h.Y) && q.Between(p, h.Q));
        }

        /// <summary>Anteil, mit dem neben einer Stirnwand die Höhe ohne sie gilt (<see cref="Portal.Join"/>).</summary>
        public float Join(Vector2 p)
        {
            float k = 0;
            foreach (var t in At(p))
                foreach (var q in t.Portals) k = MathF.Max(k, q.Join(q.V(p)) * Math.Clamp((Roads.Reach - MathF.Abs(q.U(p))) / 4, 0, 1));
            return k;
        }

        /// <summary>Sichtbare Geländehöhe an den Portalen und über der Röhre; <paramref name="g"/>: Höhe nach den Regeln der Straßen, <paramref name="h"/>:
        /// ohne sie. Vor der Wand und neben ihr begrenzt die Einschnittböschung der unteren Straßen das Gelände, hinter ihr steigt es höchstens 1:1,5
        /// über die Decke an, außer wo die obere Straße es trägt.</summary>
        public float Shape(Vector2 p, List<Roads.Hit> near, float g, float h)
        {
            foreach (var t in At(p))
            {
                foreach (var q in t.Portals)
                {
                    float u = q.U(p), v = q.V(p), aside = MathF.Abs(v);
                    if (MathF.Abs(u) > Far || aside > Far) continue;
                    float w = Math.Clamp(1 - MathF.Abs(u) / Fade, 0, 1);
                    if (w > 0 && near.Exists(n => q.Low(n.Y)))
                    {
                        float b = Roads.Index.Blend(near.Where(n => !q.Low(n.Y)), h), lo = float.MinValue, hi = float.MaxValue;
                        foreach (var n in near)
                            if (q.Low(n.Y)) { float s = MathF.Max(0, n.Edge - Flat) / Slope; lo = MathF.Max(lo, n.Y - s); hi = MathF.Min(hi, n.Y + s); }
                        b = lo > hi ? (lo + hi) / 2 : Math.Clamp(b, lo, hi);
                        g += (b - g) * w;
                    }
                    if (u <= Eps) continue;
                    float most = MathF.Max(q.Top, q.Bank(v)) + u / Slope;
                    foreach (var n in near) if (!q.Low(n.Y)) most = MathF.Max(most, n.Y - MathF.Max(0, n.Edge - Flat) / Slope);
                    g = MathF.Min(g, most);
                }
                if (t.Beside(p) is not { Aside: < Far } c) continue;
                float cover = c.Floor + t.Cover - MathF.Max(0, c.Aside) / Slope;
                foreach (var n in near) if (n.Y > c.Floor + t.Cover / 2) cover = MathF.Min(cover, n.Y + MathF.Max(0, n.Edge - Flat) / Slope);
                g = MathF.Max(g, cover);
            }
            return g;
        }

        /// <summary>So tief darf das flächige Gelände über einer Röhre höchstens liegen, damit es nicht in sie hineinragt (−∞: keine Röhre).</summary>
        public float Roof(Vector2 p)
        {
            float y = float.NegativeInfinity;
            foreach (var t in At(p))
                if (t.Beside(p) is { Aside: < 1 } c) y = MathF.Max(y, c.Floor + t.Clear + (t.Cover - t.Clear) / 2);
            return y;
        }

        /// <summary>Weg (m) von einer Stelle in Richtung <paramref name="n"/> bis zur nächsten Stirnwand: Weiter reicht kein Geländestreifen.</summary>
        public float Wall(Vector2 p, Vector2 n)
        {
            float best = float.PositiveInfinity;
            foreach (var t in At(p))
                foreach (var q in t.Portals)
                {
                    float u = q.U(p), d = Vector2.Dot(n, q.In);
                    if (MathF.Abs(u) < 0.05f || u * d >= 0) continue;
                    float way = -u / d;
                    if (q.V(p + n * way) is var v && MathF.Abs(v) < q.Last(v)) best = MathF.Min(best, way);
                }
            return best;
        }

        /// <summary>Endet an der Stelle <paramref name="p"/> ein Weg an einer Stirnwand, liegt der letzte Querschnitt seines Geländestreifens genau an ihr,
        /// auch wenn er schräg auf sie zuläuft: Richtung <paramref name="n"/>, auf die Wand gedreht.</summary>
        public Vector2 Against(Vector2 p, Vector2 n)
        {
            foreach (var t in At(p))
                foreach (var q in t.Portals) if (MathF.Abs(q.U(p)) < 0.1f && MathF.Abs(q.V(p)) < 1) return q.Side * MathF.Sign(Vector2.Dot(n, q.Side));
            return n;
        }

        /// <summary>Abstand zur nächsten Stirnwand (m), für Bäume.</summary>
        public float Distance(Vector2 p)
        {
            float d = float.PositiveInfinity;
            foreach (var t in At(p))
                foreach (var q in t.Portals) { float v = MathF.Max(0, q.Beyond(q.V(p))); d = MathF.Min(d, MathF.Sqrt(q.U(p) * q.U(p) + v * v)); }
            return d;
        }

        /// <summary>Liegt die Stelle an einer Stirnwand? Dort sind Stufen im Gelände gewollt und seine Felder höchstens 2 m lang (<see cref="ZoneRects"/>).</summary>
        public bool AtWall(float x, float z)
        {
            var p = new Vector2(x, z);
            foreach (var t in At(p)) foreach (var q in t.Portals) if (MathF.Abs(q.U(p)) < 5 && MathF.Abs(q.V(p)) < q.Last(q.V(p)) + Spare) return true;
            return false;
        }

        /// <summary>Rechtecke für feine Geländereihen: an den Stirnwänden und über der Röhre.</summary>
        public IEnumerable<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects()
        {
            foreach (var t in Tubes)
            {
                foreach (var q in t.Portals)
                    for (float v = -q.Last(-1) - Spare; v <= q.Last(1) + Spare; v += 4) { var c = q.At(0, v); yield return (c - new Vector2(7), c + new Vector2(7), true); }
                for (int i = 0; i < t.Axis.Length; i += 3) { var c = new Vector2(t.Axis[i].P.X, t.Axis[i].P.Z); yield return (c - new Vector2(13), c + new Vector2(13), false); }
            }
        }
    }

    // ------------------------------------------------------------------ Karte

    /// <summary>Gesetzter Tunnel mit seinem Modell.</summary>
    public sealed class Site
    {
        internal Tube Tube = null!;
        /// <summary>Name im Editor.</summary>
        internal string Label = "";
        internal List<ModelFile.Piece> Pieces = [];
        public string Name { get; internal set; } = "";
        public Token Unit => "o2" + Name;
        public Vector3 At { get; internal set; }
    }

    public sealed record Result(List<Site> Sites, int Erased, float Metres, float Highest);

    /// <summary>Löscht die Geländefelder an den Stirnwänden, schließt beide Seiten an sie an und setzt die Modelle. Nach allen anderen Geländestücken aufrufen.</summary>
    /// <param name="fill">Höhe des flächigen Geländes ohne <see cref="Field.Under"/>.</param>
    /// <param name="ground">Sichtbare Höhe.</param>
    public static Result Emit(Map map, Roads.Index roads, Func<float, float, float> fill, Func<float, float, float> ground)
    {
        var field = roads.Tunnels; var res = new Result([], 0, 0, 0);
        if (field.Tubes.Count == 0) return res;
        int erased = Erase(map, field);
        float metres = 0, highest = 0; var names = new HashSet<string>();
        foreach (var t in field.Tubes)
        {
            foreach (var q in t.Portals)
            {
                Patch(map, q, +1, fill); Patch(map, q, -1, fill);
            }
            var at = Grid(t.Axis[t.Axis.Length / 2].P);
            var s = new Site { Tube = t, At = at, Name = Unique("t", t.Entry.Osm, names), Label = $"tunnel w{t.Entry.Osm}", Pieces = Mesh(t, at, ground, out float high) };
            highest = MathF.Max(highest, high);
            for (int i = 0; i + 1 < t.Axis.Length; i++) metres += Vector3.Distance(t.Axis[i].P, t.Axis[i + 1].P);
            Place(map, s);
            res.Sites.Add(s);
        }
        return res with { Erased = erased, Metres = metres, Highest = highest };
    }

    /// <summary>Ursprung eines Modells auf 1/256 m, so speichert die Karte einen Knoten.</summary>
    internal static Vector3 Grid(Vector3 p) => new(MathF.Truncate(p.X * 256) / 256, MathF.Truncate(p.Y * 256) / 256, MathF.Truncate(p.Z * 256) / 256);

    /// <summary>Setzt ein Modell in die Karte.</summary>
    internal static void Place(Map map, Site s)
    {
        var m = Model.Add(map, s.At, s.Unit, "default", "default");
        m.ViewDistance = 1400;
        var all = s.Pieces.SelectMany(p => p.Vertices).Select(v => v.Position).ToList();
        Kdop.ModelBoxes[m] = (all.Aggregate(Vector3.Min), all.Aggregate(Vector3.Max));
        map.AddSector(Map.GetSectorOfCoordinate(s.At));
    }

    /// <summary>Gelände dicht vor und hinter der Stirnwand, <paramref name="v"/> m rechts der Mitte.</summary>
    static (float Hill, float Cut) Levels(Portal q, float v, Func<float, float, float> ground)
    {
        float G(float u) { var p = q.At(u, v); return ground(p.X, p.Y); }
        return (MathF.Max(G(HalfWall), G(2 * Eps)), MathF.Min(G(-HalfWall), G(-2 * Eps)));
    }

    /// <summary>Kennung aus der Nummer des OSM-Wegs; liegt er in zwei Stücken vor, mit angehängtem Buchstaben.</summary>
    internal static string Unique(string kind, long osm, HashSet<string> names)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz"; string s = "";
        for (long v = Math.Abs(osm); v > 0; v /= 36) s = digits[(int)(v % 36)] + s;
        string name = kind + s; for (char c = 'a'; !names.Add(name); c++) name = kind + s + c;
        return name;
    }

    /// <summary>Geländefelder löschen, die beiderseits einer Stirnwand liegen.</summary>
    static int Erase(Map map, Field field)
    {
        int n = 0;
        var portals = field.Tubes.SelectMany(t => t.Portals).ToList();
        void Side(EdgeTerrain side, Vector3 origin, bool strip)
        {
            var g = side.QuadData;
            if (side.Size <= 0 || g.Offsets.Count == 0 || g.Quads.Count != g.Cols * g.Rows || !portals.Exists(q => Vector2.Distance(q.P, new(origin.X, origin.Z)) < 300)) return;
            Vector3 lo = origin + g.Offsets.Select(o => o.Data).Aggregate(Vector3.Min) - new Vector3(Far), hi = origin + g.Offsets.Select(o => o.Data).Aggregate(Vector3.Max) + new Vector3(Far);
            var close = portals.Where(q => q.P.X > lo.X && q.P.X < hi.X && q.P.Y > lo.Z && q.P.Y < hi.Z).ToList();
            if (close.Count == 0) return;
            var at = new Dictionary<(int, int), Vector2>(g.Offsets.Count);
            foreach (var o in g.Offsets) at[(o.X, o.Y)] = new(origin.X + o.Data.X, origin.Z + o.Data.Z);
            // Reihe 0 eines Streifens setzt das Spiel an den Modellrand, die ersten beiden Reihen sind gleich breit
            if (strip)
                for (int i = 0; i <= g.Cols; i++)
                    if (!at.ContainsKey((i, 0)) && at.TryGetValue((i, 1), out var p1) && at.TryGetValue((i, 2), out var p2)) at[(i, 0)] = 2 * p1 - p2;
            for (int i = 0; i < g.Cols; i++)
                for (int j = 0; j < g.Rows; j++)
                {
                    if (!at.TryGetValue((i, j), out var p0) || !at.TryGetValue((i + 1, j), out var p1) || !at.TryGetValue((i + 1, j + 1), out var p2) || !at.TryGetValue((i, j + 1), out var p3)) continue;
                    Vector2[] c = [p0, p1, p2, p3];
                    if (!close.Exists(q => c.Min(q.U) < Eps && c.Max(q.U) > Eps && c.Min(q.V) < q.WallRight && c.Max(q.V) > -q.WallLeft)) continue;
                    int k = g.BrushMaterials.FindIndex(m => m.Name == TerrainQuadData.QuadErase);
                    if (k < 0) { if (g.BrushMaterials.Count >= 16) continue; g.BrushMaterials.Add(new Material(TerrainQuadData.QuadErase)); k = g.BrushMaterials.Count - 1; }
                    // neu anlegen: TruckLib verodert neue Werte mit den alten
                    g.Quads[i * g.Rows + j] = new TerrainQuad { MainMaterial = (Nibble)k };
                    n++;
                }
        }
        foreach (var t in map.MapItems.Values.OfType<Terrain>())
            foreach (var side in new[] { t.Left.Terrain, t.Right.Terrain }) Side(side, t.Node.Position, false);
        foreach (var r in map.MapItems.Values.OfType<Road>())
            foreach (var side in new[] { r.Left.Terrain, r.Right.Terrain }) Side(side, r.Node.Position, true);
        foreach (var p in map.MapItems.Values.OfType<Prefab>())
            foreach (var node in p.PrefabNodes.Take(p.Nodes.Count)) Side(node.Terrain, p.Nodes[0].Position, true);
        return n;
    }

    /// <summary>Tiefe der Geländestücke an den Stirnwänden (m).</summary>
    const float Deep = 6f;

    /// <summary>Geländestück, das bündig an der Wand beginnt; <paramref name="way"/>: +1 dahinter im Berg, −1 davor. Jenseits der Enden der Wand treffen
    /// sich die Stücke beider Seiten, der übrige Rand liegt knapp unter dem flächigen Gelände.</summary>
    static void Patch(Map map, Portal q, int way, Func<float, float, float> fill)
    {
        float left = -q.WallLeft, right = q.WallRight;
        // die Reihe an der Wand steht auf ihr, zählt aber zu ihrer Seite
        Vector3 At(float u, float v)
        {
            float Height(float u) { var s = q.At(u, v); return fill(s.X, s.Y); }
            var p = q.At(u, v); bool open = u == 0 && (v <= left || v >= right);
            return new(p.X, open ? (Height(-2 * Eps) + Height(2 * Eps)) / 2 : Height(way * MathF.Max(MathF.Abs(u), 2 * Eps)), p.Y);
        }
        // rechts der Laufrichtung liegt das Gelände
        var (a, b) = (At(0, way > 0 ? right + Spare : left - Spare), At(0, way > 0 ? left - Spare : right + Spare));
        var t = Terrain.Add(map, a, b, TerrainFill.Material(), 0, Deep);
        t.Boundary = false; t.IgnoreCutPlanes = true; t.ViewDistance = 1000;
        t.Left.Terrain.Noise = TerrainNoise.Percent0; t.Right.Terrain.Noise = TerrainNoise.Percent0;
        t.StepSize = StepSize.Meters2; t.Recalculate();
        var g = t.Right.Terrain.QuadData; g.Offsets.Clear();
        var rows = TerrainFill.RowDistances(Deep); int cols = g.Cols;
        if (rows.Count != g.Rows + 1 || cols < 5) throw new InvalidOperationException($"Gelände am Portal: {cols} Spalten, {g.Rows} Reihen");
        // Spalten genau an den Enden der Wand, dahinter je zwei
        float[] at = [left - Spare, left - Spare / 2, .. Enumerable.Range(0, cols - 3).Select(i => i == cols - 4 ? right : left + (right - left) * i / (cols - 4)), right + Spare / 2, right + Spare];
        for (int j = 0; j < rows.Count; j++)
            for (int i = 0; i <= cols; i++)
            {
                var p = At(way * rows[j], at[way > 0 ? cols - i : i]) - a;
                if (i == 0 || i == cols || j == rows.Count - 1) p.Y -= 0.05f;
                g.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = p });
            }
        map.AddSector(Map.GetSectorOfCoordinate((a + b) / 2));
    }

    // ------------------------------------------------------------------ Modell

    /// <summary>Abmessungen (m): Voute zwischen Wand und Decke, Höhe der Gehstreifen und Länge ihrer Anfahrschrägen, halbe Dicke der Stirnwand, Brüstung
    /// über dem Gelände, Höhe und Überstand ihres Gesimses, Kachel der Textur.</summary>
    const float Haunch = 0.35f, Kerb = 0.12f, Ramp = 0.8f, HalfWall = 0.25f, Parapet = 0.35f, Band = 0.45f, Proud = 0.1f, Tile = 5f;

    /// <summary>Netz eines Tunnels ab <paramref name="at"/> in den Achsen der Karte: feste Körper und sichtbarer Beton.</summary>
    static List<ModelFile.Piece> Mesh(Tube t, Vector3 at, Func<float, float, float> ground, out float highest)
    {
        var solid = new ModelFile.Piece(ModelFile.Solid, Materials.BuiltIn.Solid, 0);
        var seen = new ModelFile.Piece(ModelFile.Visible, ConcreteMaterial, 1);
        // Viereck a-b-c-d; light: Helligkeit an den Ecken (1: wie im Freien)
        void Quad(Vector3[] p, Vector3 n, Vector2[] uv, float[]? light = null, bool body = true)
        {
            int f = seen.Vertices.Count, g = solid.Vertices.Count;
            for (int i = 0; i < 4; i++)
            {
                uint c = (uint)Math.Clamp(128 * (light?[i] ?? 1), 0, 255);
                seen.Vertices.Add(new(p[i] - at, n, 0xFF000000 | c << 16 | c << 8 | c, uv[i]));
                if (body) solid.Vertices.Add(new(p[i] - at, n, 0xFF000000));
            }
            seen.Add(f, f + 1, f + 2); seen.Add(f, f + 2, f + 3);
            if (body) { solid.Add(g, g + 1, g + 2); solid.Add(g, g + 2, g + 3); }
        }

        Bore(t, Quad);
        highest = 0;
        foreach (var (q, near, far) in new[] { (t.Portals[0], t.WallRight, t.WallLeft), (t.Portals[1], t.WallLeft, t.WallRight) })
            highest = MathF.Max(highest, Front(t, q, near, far, ground, Quad));
        return [solid, seen];
    }

    /// <summary>Innenseite der Röhre: Gehstreifen, Wände, Vouten, Decke; außen eine zweite Haut, damit sie von jeder Seite Schatten wirft.</summary>
    static void Bore(Tube t, Action<Vector3[], Vector3, Vector2[], float[]?, bool> quad)
    {
        const float Low = -0.05f;
        float h = t.Clear, l = t.WallLeft, r = t.WallRight, e = t.Kerbs ? Kerb : Low;
        // Querschnitt von links unten nach rechts unten: (rechts der Vorlagenlinie, über der Fahrbahn)
        List<Vector2> inner = [new(-l, e), new(-l, h - Haunch), new(Haunch - l, h), new(r - Haunch, h), new(r, h - Haunch), new(r, e)];
        if (t.Kerbs) inner = [new(-t.RoadLeft, Low), new(-t.RoadLeft, e), .. inner, new(t.RoadRight, e), new(t.RoadRight, Low)];
        else inner.Add(new(-l, e));         // Boden unter dem Weg
        float o = 0.4f, top = h + (t.Cover - h) * 0.4f;
        Vector2[] outer = [new(r + o, -0.3f), new(r + o, top), new(-l - o, top), new(-l - o, -0.3f)];

        // Querschnitte: einer vor jedem Portal, bündig mit der Vorderseite der Stirnwand
        var at = new List<(Vector3 P, Vector2 T)>(t.Axis);
        Vector3 before = Vector3.Normalize(at[0].P - at[1].P), behind = Vector3.Normalize(at[^1].P - at[^2].P);
        at.Insert(0, (at[0].P - new Vector3(at[0].T.X, 0, at[0].T.Y) * HalfWall, at[0].T));
        at.Add((at[^1].P + new Vector3(at[^1].T.X, 0, at[^1].T.Y) * HalfWall, at[^1].T));
        var s = new float[at.Count];
        for (int i = 1; i < s.Length; i++) s[i] = s[i - 1] + Vector3.Distance(at[i - 1].P, at[i].P);
        static Vector3 World((Vector3 P, Vector2 T) a, Vector2 q) => new(a.P.X - a.T.Y * q.X, a.P.Y + q.Y, a.P.Z + a.T.X * q.X);
        // nach innen dunkler, oben und in den Ecken etwas mehr
        float Light(int i, Vector2 q) => (1 - 0.5f * Math.Clamp(MathF.Min(s[i], s[^1] - s[i]) / 14, 0, 1)) * (1 - 0.15f * Math.Clamp(q.Y / h, 0, 1));
        void Strip(IReadOnlyList<Vector2> profile, bool body)
        {
            float w = 0;
            for (int k = 0; k + 1 < profile.Count; k++)
            {
                Vector2 a = profile[k], b = profile[k + 1], d = Vector2.Normalize(b - a); float next = w + Vector2.Distance(a, b);
                for (int i = 0; i + 1 < at.Count; i++)
                {
                    // rechts des Umlaufs liegt die sichtbare Seite
                    var n = Vector3.Normalize(new Vector3(-at[i].T.Y * d.Y, -d.X, at[i].T.X * d.Y));
                    quad([World(at[i], a), World(at[i + 1], a), World(at[i + 1], b), World(at[i], b)], n,
                         [new(s[i] / Tile, -w / Tile), new(s[i + 1] / Tile, -w / Tile), new(s[i + 1] / Tile, -next / Tile), new(s[i] / Tile, -next / Tile)],
                         [Light(i, a), Light(i + 1, a), Light(i + 1, b), Light(i, b)], body);
                }
                w = next;
            }
        }
        Strip(inner, true); Strip(outer, false);
        // Anfahrschrägen vor den Gehstreifen
        if (!t.Kerbs) return;
        foreach (var (end, way) in new[] { (at[0], before), (at[^1], behind) })
            foreach (var (wall, road) in new[] { (-l, -t.RoadLeft), (r, t.RoadRight) })
            {
                var far = (end.P + way * Ramp, end.T); var up = Vector3.Normalize(way * (e - Low) + Vector3.UnitY * Ramp);
                quad([World(far, new(wall, Low)), World(far, new(road, Low)), World(end, new(road, e)), World(end, new(wall, e))], up,
                     [new(0, 0), new(0.2f, 0), new(0.2f, 0.16f), new(0, 0.16f)], null, true);
                var side = new Vector3(-end.T.Y, 0, end.T.X) * -MathF.Sign(road);
                quad([World(far, new(road, Low)), World(end, new(road, Low)), World(end, new(road, e)), World(end, new(road, e))], side,
                     [new(0, 0), new(0.16f, 0), new(0.16f, 0.03f), new(0.16f, 0.03f)], null, true);
            }
    }

    /// <summary>Stirnwand mit Öffnung, Brüstung und Gesims, so breit, bis das Gelände davor und dahinter gleich hoch liegt. Rückgabe: ihre Höhe.</summary>
    /// <param name="right">Innenseiten der Röhre rechts und links, in den Berg hinein gesehen.</param>
    static float Front(Tube t, Portal q, float right, float left, Func<float, float, float> ground, Action<Vector3[], Vector3, Vector2[], float[]?, bool> quad)
    {
        float Ceiling(float v) => q.Y + t.Clear - MathF.Max(0, MathF.Max(v - (right - Haunch), -left + Haunch - v));
        bool Open(float v) => v > -left + 1e-3f && v < right - 1e-3f;

        // Stützstellen: alle 0,75 m, dazu die Ecken der Öffnung
        var at = new SortedSet<float> { -left, Haunch - left, right - Haunch, right };
        foreach (var (way, from, to) in new[] { (-1, left, q.WallLeft), (1, right, q.WallRight) })
        {
            int n = Math.Max(1, (int)MathF.Ceiling((to - from) / 0.75f));
            for (int k = 1; k <= n; k++) at.Add(way * (from + (to - from) * k / n));
        }
        var x = at.ToArray(); var levels = x.Select(v => Levels(q, v, ground)).ToArray(); float[] hill = [.. levels.Select(l => l.Hill)], cut = [.. levels.Select(l => l.Cut)];
        // an den Enden läuft die Brüstung ins Gelände aus
        var top = x.Select((_, i) => hill[i] + Parapet * Math.Clamp((hill[i] - cut[i]) / 0.8f, 0, 1)).ToArray();

        Vector3 P(float u, float v, float y) { var p = q.At(u, v); return new(p.X, y, p.Y); }
        Vector3 front = new(-q.In.X, 0, -q.In.Y), side = new(q.Side.X, 0, q.Side.Y); var up = Vector3.UnitY;
        Vector2 Uv(float a, float y) => new(a / Tile, -(y - q.Y) / Tile);
        float[] bright = [1.12f, 1.12f, 1.12f, 1.12f];          // Gesims
        void Face(float u, int i, float y0, float y1, float z0, float z1, Vector3 n, float[]? light = null) =>
            quad([P(u, x[i], y0), P(u, x[i + 1], z0), P(u, x[i + 1], z1), P(u, x[i], y1)], n, [Uv(x[i], y0), Uv(x[i + 1], z0), Uv(x[i + 1], z1), Uv(x[i], y1)], light, true);
        for (int i = 0; i + 1 < x.Length; i++)
        {
            bool open = Open((x[i] + x[i + 1]) / 2);
            float a = open ? Ceiling(x[i]) : cut[i] - 0.6f, b = open ? Ceiling(x[i + 1]) : cut[i + 1] - 0.6f;
            Face(-HalfWall, i, a, top[i], b, top[i + 1], front);
            // Gesims: steht vorn etwas vor; an den Enden so niedrig wie die Wand
            float ga = MathF.Min(Band, top[i] - a), gb = MathF.Min(Band, top[i + 1] - b);
            Face(-HalfWall - Proud, i, top[i] - ga, top[i], top[i + 1] - gb, top[i + 1], front, bright);
            quad([P(-HalfWall - Proud, x[i], top[i] - ga), P(-HalfWall - Proud, x[i + 1], top[i + 1] - gb), P(-HalfWall, x[i + 1], top[i + 1] - gb), P(-HalfWall, x[i], top[i] - ga)],
                 -up, [new(0, 0), new(0.1f, 0), new(0.1f, 0.02f), new(0, 0.02f)], [0.6f, 0.6f, 0.6f, 0.6f], false);
            quad([P(-HalfWall - Proud, x[i], top[i]), P(-HalfWall - Proud, x[i + 1], top[i + 1]), P(HalfWall, x[i + 1], top[i + 1]), P(HalfWall, x[i], top[i])], up,
                 [new(x[i] / Tile, 0), new(x[i + 1] / Tile, 0), new(x[i + 1] / Tile, 0.12f), new(x[i] / Tile, 0.12f)], bright, true);
            Face(HalfWall, i, hill[i] - 0.5f, top[i], hill[i + 1] - 0.5f, top[i + 1], -front);
        }
        foreach (var (i, n) in new[] { (0, -side), (x.Length - 1, side) })
            quad([P(-HalfWall - Proud, x[i], cut[i] - 0.6f), P(HalfWall, x[i], cut[i] - 0.6f), P(HalfWall, x[i], top[i]), P(-HalfWall - Proud, x[i], top[i])], n,
                 [new(0, 0), new(0.1f, 0), new(0.1f, 0.2f), new(0, 0.2f)], null, true);
        return Enumerable.Range(0, x.Length).Max(i => top[i] - cut[i]);
    }

    // ------------------------------------------------------------------ Dateien

    /// <summary>Schreibt Modelle, Textur und Definition in den Mod; die eines früheren Laufs verschwinden.</summary>
    public static void Write(string modRoot, IReadOnlyList<Site> sites)
    {
        var dir = Path.Combine(modRoot, Path.Combine(Folder.Split('/'))); var def = Path.Combine(modRoot, Path.Combine(DefFile.Split('/')));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        if (File.Exists(def)) File.Delete(def);
        if (sites.Count == 0) return;
        Directory.CreateDirectory(dir); Directory.CreateDirectory(Path.GetDirectoryName(def)!);
        Textures.Save(dir, Folder, Concrete, Textures.ConcreteSize, Textures.Concrete());
        var sii = new StringBuilder("SiiNunit\n{\n# Tunnel und Brücken, erzeugt von osm2ets\n");
        foreach (var s in sites)
        {
            ModelFile.Save(Path.Combine(dir, s.Name), s.Pieces);
            sii.Append($"model_def : model.{s.Unit}\n{{\n\tmodel_desc: \"/{Folder}/{s.Name}.pmd\"\n\tname: \"osm2ets {s.Label}\"\n\tcategory: \"osm2ets\"\n}}\n\n");
        }
        File.WriteAllText(def, sii.Append("}\n").ToString(), new UTF8Encoding(false));
    }
}
