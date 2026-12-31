// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Brücken in der Bauweise der deutschen Autobahnbrücken der SCS-Karte (ausgezählt an 1.61, alles aus dem Grundspiel):
/// Überbau als zweites Railing links ohne Versatz, Geländer je 1 m neben der Fahrbahn, Stützen unter dem Überbau.
/// Kurze Brücken sind ein Straßenstück mit Widerlagern an beiden Enden. Lange bestehen aus mehreren; das Spiel setzte an
/// jeden Stoß ein Widerlager, deshalb tragen sie nur das Mittelteil des Modells, außer kurzen Stücken an beiden Enden.
/// Darunter bleibt frei, was OSM hindurchführt (<see cref="Passages"/>).
/// </summary>
public static class Bridges
{
    /// <summary>Überbau und Lage der Stützen quer zur Vorlagenlinie (rechts positiv) mit ihrem Modell.</summary>
    sealed record Body(string Railing, string Pillar, float[] At);

    static readonly Body TwoLanes = new("dlc_it_13", "dlc_no_262", [1.8f]), ThreeLanes = new("dlc_it_4", "dlc_no_91", [-3.8f, 2.8f]);
    static Body For(Roads.Look look) => look.Type == "ger13" ? TwoLanes : ThreeLanes;

    const string Railing = "mod_ger_3";
    /// <summary>Stütze für mehr als <see cref="TallFrom"/> m Höhe (reicht in der SCS-Karte bis 49 m hinab).</summary>
    const string TallPillar = "dlc_no_90";
    const float TallFrom = 12f, PillarHeight = -0.35f;

    /// <summary>So viel (m) liegt das Gelände unter einer Brücke mindestens tiefer als die Fahrbahn: Überbau und etwas Luft.</summary>
    public const float Under = 1.9f;
    /// <summary>Längste Brücke aus einem Stück (SCS: bis rund 140 m) und Länge der Endstücke langer Brücken (m).</summary>
    const float Whole = 140f, EndPiece = 10f;
    /// <summary>So weit darf eine Brücke aus einem Stück neben bzw. über der Linie liegen (m).</summary>
    const float WholeAside = 0.2f, WholeHeight = 0.1f;

    /// <summary>Enden der Stücke einer Brücke (ohne ihren Anfang).</summary>
    public static List<float> Pieces(Roads.Line line, float from, float to)
    {
        if (to - from <= Whole && Roads.Follows(line, from, to, WholeAside, WholeHeight)) return [to];
        var res = new List<float>();
        float a = from > 0 ? from + EndPiece : from, b = to < line.Length ? to - EndPiece : to;
        if (a > from) res.Add(a);
        int n = Math.Max(1, (int)MathF.Ceiling((b - a) / Roads.MaxPiece));
        while (n < (b - a) / Roads.MinPiece && Enumerable.Range(0, n).Any(k => !Roads.Follows(line, a + (b - a) * k / n, a + (b - a) * (k + 1) / n))) n++;
        for (int k = 1; k <= n; k++) res.Add(k == n ? b : a + (b - a) * k / n);
        if (b < to) res.Add(to);
        return res;
    }

    /// <summary>Überbau und Geländer an ein Straßenstück; <paramref name="room"/>: Platz bis zur Gegenfahrbahn, auf der ganzen Brücke gleich.</summary>
    internal static void Dress(Road r, Roads.Line line, float from, float to, float room)
    {
        var (a, b) = Span(line, (from + to) / 2);
        bool whole = from <= a + 0.01f && to >= b - 0.01f, end = from <= a + 0.01f && a > 1 || to >= b - 0.01f && b < line.Length - 1;     // am Kartenrand kein Widerlager
        // links 1 m neben der Fahrbahn, bei wenig Platz knapp vor der Mitte zur Gegenfahrbahn
        float left = Math.Clamp(room / 2 - 0.1f, 0.1f, Roads.ShoulderWidth);
        r.Left.Railings.Models[0] = new Railing { Model = new Token(Railing), Offset = line.Look.Left + left };
        r.Left.Railings.Models[1] = new Railing { Model = new Token(For(line.Look).Railing), Offset = 0 };
        r.Left.Railings.CenterPartOnly = !whole && !end;
        r.Right.Railings.Models[0] = new Railing { Model = new Token(Railing), Offset = line.Look.Right + Roads.ShoulderWidth };
    }

    /// <summary>Anfang und Ende der Brücke an einer Stelle der Linie.</summary>
    static (float From, float To) Span(Roads.Line line, float at) =>
        line.Entry.Bridges.Where(b => at > b[0] && at < b[1]).Select(b => ((float)b[0], (float)b[1])).First();

    // ------------------------------------------------------------------ Stützen

    /// <summary>Brücken ab dieser Länge haben Stützen, die Felder sind höchstens so lang (niedrige und hohe Brücken); Platz
    /// bis zur Sohle eines unteren Wegs; halbe Maße der Stützen quer und längs (m).</summary>
    const float PillarsFrom = 60f, Field = 45f, TallField = 60f, Clear = 1f, HalfWidth = 2.7f, HalfDepth = 0.7f;

    /// <summary>Stützen unter allen Brücken einer Straße, in möglichst gleichen Feldern neben den unteren Wegen.</summary>
    public static int Pillars(Map map, Roads.Line line, Func<float, float, float, float> ground, Func<float, float, float> raw)
    {
        int count = 0;
        var body = For(line.Look);
        var lower = line.Entry.Crossings.Select(c => (Half: (float)c.Half, P: c.Points.Select(p => new Vector2((float)p[0], (float)p[2])).ToArray())).ToList();
        foreach (var bridge in line.Entry.Bridges)
        {
            float from = (float)bridge[0], length = (float)bridge[1] - from;
            if (length < PillarsFrom) continue;
            // Füße an einer Stelle: Lage, Richtung, Höhe über dem Gelände
            IEnumerable<(Vector3 P, Vector2 T, float H)> Feet(float at)
            {
                var (p, d) = line.Node(from + at); var t = Vector2.Normalize(new Vector2(d.X, d.Z));
                foreach (float x in body.At)
                {
                    var q = new Vector3(p.X - t.Y * x, p.Y, p.Z + t.X * x);
                    float h = raw(q.X, q.Z);
                    yield return (q, t, float.IsNaN(h) ? 0 : q.Y - ground(q.X, q.Z, h));
                }
            }
            bool Free(float at) => Feet(at).All(f => f.H > 3 && lower.All(l => !Blocked(f.P, f.T, l.P, l.Half + Clear)));
            var free = Enumerable.Range(0, (int)length + 1).Select(k => k > 5 && k < length - 5 && Free(k)).ToArray();
            bool tall = Enumerable.Range(0, (int)length / 5).SelectMany(k => Feet(k * 5)).Max(f => f.H) > TallFrom;
            foreach (int at in Even(free, length, tall ? TallField : Field))
                foreach (var (p, t, _) in Feet(at))
                {
                    var s = Sign.Add(map, p + new Vector3(0, PillarHeight, 0), tall ? TallPillar : body.Pillar);
                    s.Node.Rotation = MathEx.GetNodeRotation(new Vector3(t.X, 0, t.Y));
                    s.Collision = true;
                    s.ViewDistance = 1400;
                    map.AddSector(Map.GetSectorOfCoordinate(p));
                    count++;
                }
        }
        return count;
    }

    /// <summary>Steht der Fuß einer Stütze näher als <paramref name="room"/> an der Mitte eines unteren Wegs?</summary>
    static bool Blocked(Vector3 p, Vector2 t, Vector2[] way, float room)
    {
        var c = new Vector2(p.X, p.Z); var right = new Vector2(-t.Y, t.X);
        foreach (float x in new[] { -HalfWidth, 0, HalfWidth })
            foreach (float y in new[] { -HalfDepth, HalfDepth })
            {
                var q = c + right * x + t * y;
                for (int i = 0; i + 1 < way.Length; i++)
                    if (Vector2.Distance(q, Nearest(q, way[i], way[i + 1], out _)) < room) return true;
            }
        return false;
    }

    /// <summary>So wenige Stützen, dass kein Feld länger als <paramref name="field"/> ist, an freien Stellen, das längste Feld so
    /// kurz wie möglich. Geben die freien Stellen das nicht her, entscheidet das kürzestmögliche längste Feld.</summary>
    internal static List<int> Even(bool[] free, float length, float field)
    {
        List<int>? Reach(float max, int count)
        {
            var set = new List<int>(); float at = 0;
            while (length - at > max)
            {
                int k = (int)MathF.Min(at + max, free.Length - 1);
                while (k > at && !free[k]) k--;
                if (k <= at || set.Count == count) return null;
                set.Add(k); at = k;
            }
            return set;
        }
        float limit = field;
        while (Reach(limit, int.MaxValue) is null) limit++;
        int n = Reach(limit, int.MaxValue)!.Count;
        float best = limit;
        while (best > 1 && Reach(best - 0.5f, n) is not null) best -= 0.5f;
        return Reach(best, n)!;
    }

    internal static Vector2 Nearest(Vector2 p, Vector2 a, Vector2 b, out float u)
    {
        var d = b - a;
        u = d.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1);
        return a + d * u;
    }

    // ------------------------------------------------------------------ Durchfahrten

    /// <summary>Höchste erlaubte Geländehöhe in den Durchfahrten: ebene Sohle, daneben Böschung 1:1,5.</summary>
    internal sealed class Passages
    {
        const float Cell = 16f, Slope = 1.5f, Reach = 14f;
        readonly List<(Vector3 A, Vector3 B, float Half)> segs = [];
        readonly Dictionary<(int, int), List<int>> cells = [];

        public Passages(IEnumerable<CrossingEntry> crossings)
        {
            foreach (var c in crossings.Where(c => c.Lowers))
                for (int i = 0; i + 1 < c.Points.Count; i++)
                {
                    Vector3 V(double[] p) => new((float)p[0], (float)p[1], (float)p[2]);
                    var (a, b) = (V(c.Points[i]), V(c.Points[i + 1])); float r = (float)c.Half + Reach;
                    for (int x = (int)MathF.Floor((MathF.Min(a.X, b.X) - r) / Cell); x <= (int)MathF.Floor((MathF.Max(a.X, b.X) + r) / Cell); x++)
                        for (int z = (int)MathF.Floor((MathF.Min(a.Z, b.Z) - r) / Cell); z <= (int)MathF.Floor((MathF.Max(a.Z, b.Z) + r) / Cell); z++)
                        {
                            if (!cells.TryGetValue((x, z), out var l)) cells[(x, z)] = l = [];
                            l.Add(segs.Count);
                        }
                    segs.Add((a, b, (float)c.Half));
                }
        }

        public float Level(float x, float z)
        {
            float y = float.PositiveInfinity; var p = new Vector2(x, z);
            foreach (int i in cells.GetValueOrDefault(((int)MathF.Floor(x / Cell), (int)MathF.Floor(z / Cell))) ?? [])
            {
                var (a, b, half) = segs[i];
                float d = Vector2.Distance(p, Nearest(p, new(a.X, a.Z), new(b.X, b.Z), out float u));
                if (d < half + Reach) y = MathF.Min(y, a.Y + (b.Y - a.Y) * u + MathF.Max(0, d - half) / Slope);
            }
            return y;
        }

        /// <summary>Rechtecke für feine Geländereihen.</summary>
        public List<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects() =>
            [.. segs.Select(s =>
            {
                var r = new Vector2(s.Half + Reach);
                var (a, b) = (new Vector2(s.A.X, s.A.Z), new Vector2(s.B.X, s.B.Z));
                return (Vector2.Min(a, b) - r, Vector2.Max(a, b) + r, true);
            })];
    }
}
