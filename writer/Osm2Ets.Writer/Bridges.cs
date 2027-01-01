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
    /// <summary>Überbau und Lage der Stützen quer zur Vorlagenlinie (rechts positiv) mit ihrem Modell; Parapet: hat schon eine Brüstung.</summary>
    sealed record Body(string Railing, string Pillar, float[] At, bool Parapet = false);

    static readonly Body TwoLanes = new("dlc_it_13", "dlc_no_262", [1.8f]), ThreeLanes = new("dlc_it_4", "dlc_no_91", [-3.8f, 2.8f]);
    static readonly Body FourLanes = new("dlc_it_5", "dlc_no_91", [-3.6f, 7.1f]);
    static readonly Body Country = new("dlc_it_10", "dlc_no_262", [0]), Narrow = new("dlc_balt_38", "dlc_no_262", [0], true);
    static readonly Body Ramp = new("dlc_it_7", "dlc_no_262", [-1.5f]), TwoLanesNarrow = new("dlc_it_9", "dlc_no_262", [0]);
    static Body For(Roads.Look look) => look.Type switch { "ger13" => TwoLanes, "ger16" or "ger17" => ThreeLanes, "ger18" => FourLanes, "ger1" or "ger24" or "ger25" or "ger29" => Country, "ger2" or "ger2a" => Ramp, "ger9" => TwoLanesNarrow, _ => Narrow };

    /// <summary>Überbau aus Prefabs (<see cref="Decks"/>): gleichmäßig verteilte Stützen unter der ganzen Breite.</summary>
    static Body Own(Roads.Look look, bool tall)
    {
        float width = look.Left + look.Right; int n = Math.Max(1, (int)MathF.Round(width / (tall ? 14f : 10f)));
        return new("", "dlc_no_262", [.. Enumerable.Range(0, n).Select(k => width * (k + 0.5f) / n - look.Left)]);
    }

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
        if (to - from <= Whole && Roads.Follows(line, from, to, WholeAside, WholeHeight) || to - from < 2 * EndPiece + Roads.MinPiece) return [to];
        var res = new List<float>();
        float a = from > 0 || line.Joined(false) ? from + EndPiece : from, b = to < line.Length || line.Joined(true) ? to - EndPiece : to;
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
        var (a, b) = Extent(line, (from + to) / 2);
        bool whole = from <= a + 0.01f && to >= b - 0.01f;
        // am Kartenrand kein Widerlager
        bool end = from <= a + 0.01f && (a > 1 || line.Joined(false)) || to >= b - 0.01f && (b < line.Length - 1 || line.Joined(true));
        // links 1 m neben der Fahrbahn, bei wenig Platz knapp vor der Mitte zur Gegenfahrbahn
        float left = Math.Clamp(room / 2 - 0.1f, 0.1f, 1f);
        r.Left.Railings.Models[0] = new Railing { Model = new Token(Railing), Offset = line.Deck.Left + left };
        r.Left.Railings.Models[1] = new Railing { Model = new Token(For(line.Deck).Railing), Offset = 0 };
        r.Left.Railings.CenterPartOnly = !whole && !end;
        if (For(line.Deck).Parapet) r.Left.Railings.Models[0] = default;
        else r.Right.Railings.Models[0] = new Railing { Model = new Token(Railing), Offset = line.Deck.Right + 1 };
    }

    /// <summary>Anfang und Ende der Brücke an einer Stelle der Linie.</summary>
    static (float From, float To) Extent(Roads.Line line, float at) =>
        line.Entry.Bridges.Where(b => at > b[0] && at < b[1]).Select(b => ((float)b[0], (float)b[1])).First();

    // ------------------------------------------------------------------ Stützen

    /// <summary>Brücken ab dieser Länge haben Stützen, die Felder sind höchstens so lang (niedrige und hohe Brücken); Platz
    /// bis zur Sohle eines unteren Wegs; halbe Maße der Stützen quer und längs (m).</summary>
    const float PillarsFrom = 60f, Field = 45f, TallField = 60f, Clear = 1f, HalfWidth = 2.7f, HalfDepth = 0.7f;

    /// <summary>Brücke mit Stützen: Lage je Meter (Vorlagenlinie, Richtung), freie Stellen, hoch oder niedrig.</summary>
    sealed class Span
    {
        public readonly Roads.Line Line; public readonly float From, Length; public readonly bool Tall;
        Body body; readonly Func<Vector3, float> height; readonly bool[] free;
        public float Max => Tall ? TallField : Field;

        public Span(Roads.Line line, float from, float length, Func<Vector3, float> height)
        {
            (Line, From, Length, this.height, body) = (line, from, length, height, For(line.Deck));
            Tall = Enumerable.Range(0, (int)length / 5).Max(k => height(At(k * 5).P)) > TallFrom;
            if (line.Entry.Ghost) body = Own(line.Look, Tall);
            var lower = line.Entry.Crossings.Select(c => (Half: (float)c.Half, P: c.Points.Select(p => new Vector2((float)p[0], (float)p[2])).ToArray())).ToList();
            free = [.. Enumerable.Range(0, (int)length + 1).Select(k => k > 5 && k < length - 5 &&
                Feet(k).All(f => height(f.P) > 3 && lower.All(l => !Blocked(f.P, f.T, l.P, l.Half + Clear))))];
        }

        public (Vector3 P, Vector2 T) At(float at) { var (p, d) = Line.Node(From + at); return (p, Vector2.Normalize(new Vector2(d.X, d.Z))); }

        /// <summary>Unter hohen Brücken steht eine Stütze mittig unter dem Überbau, sonst wie bei SCS.</summary>
        public IEnumerable<(Vector3 P, Vector2 T)> Feet(float at)
        {
            var (p, t) = At(at);
            foreach (float x in Tall && !Line.Entry.Ghost ? [body.At.Average()] : body.At) yield return (new(p.X - t.Y * x, p.Y, p.Z + t.X * x), t);
        }

        public string Model => Tall ? TallPillar : body.Pillar;
        public bool Free(float at) => at >= 0 && at < free.Length && free[(int)MathF.Round(at) < free.Length ? (int)MathF.Round(at) : (int)at];
        public List<int> Alone() => Even(free, Length, Max);

        /// <summary>Stelle dieser Brücke quer zu einem Punkt; NaN, wenn er nicht neben ihr liegt.</summary>
        public float Beside(Vector3 p)
        {
            float best = float.MaxValue, res = float.NaN;
            for (int k = 0; k <= Length; k++)
            {
                var (q, t) = At(k); var d = new Vector2(p.X - q.X, p.Z - q.Z);
                if (d.LengthSquared() < best) { best = d.LengthSquared(); res = MathF.Abs(Vector2.Dot(d, t)) < 1.5f ? k : float.NaN; }
            }
            return best < 30 * 30 ? res : float.NaN;
        }
    }

    /// <summary>Stützen unter allen Brücken in möglichst gleichen Feldern neben den unteren Wegen. Die Brücken beider
    /// Richtungsfahrbahnen haben gemeinsame Achsen; gehen damit die Felder nicht auf (schräge Wege), jede ihre eigenen.</summary>
    internal static int Pillars(Map map, IEnumerable<Roads.Line> lines, Func<float, float, float, float> ground, Func<float, float, float> raw)
    {
        float Height(Vector3 p) { float h = raw(p.X, p.Z); return float.IsNaN(h) ? 0 : p.Y - ground(p.X, p.Z, h); }
        var spans = lines.SelectMany(l => l.Entry.Bridges.Where(b => b[1] - b[0] >= PillarsFrom)
                         .Select(b => new Span(l, (float)b[0], (float)(b[1] - b[0]), Height))).ToList();
        int count = 0;
        void Set(Span s, float at)
        {
            foreach (var (p, t) in s.Feet(at))
            {
                var sign = Sign.Add(map, p + new Vector3(0, PillarHeight, 0), s.Model);
                sign.Node.Rotation = MathEx.GetNodeRotation(new Vector3(t.X, 0, t.Y));
                sign.Collision = true;
                sign.ViewDistance = 1400;
                map.AddSector(Map.GetSectorOfCoordinate(p));
                count++;
            }
        }
        var done = new HashSet<Span>();
        foreach (var a in spans)
        {
            if (!done.Add(a)) continue;
            var b = spans.FirstOrDefault(s => !done.Contains(s) && s.Line != a.Line && s.Tall == a.Tall && !float.IsNaN(s.Beside(a.At(a.Length / 2).P)));
            if (b is not null && Common(a, b) is { } axes)
            {
                done.Add(b);
                foreach (var (x, y) in axes) { if (!float.IsNaN(x)) Set(a, x); if (!float.IsNaN(y)) Set(b, y); }
            }
            else foreach (int at in a.Alone()) Set(a, at);
        }
        return count;
    }

    /// <summary>Gemeinsame Achsen zweier Brücken über ihre Gesamtlänge (NaN: Achse liegt außerhalb der einen); null, wenn ein
    /// Feld zu lang würde.</summary>
    static List<(float A, float B)>? Common(Span a, Span b)
    {
        const int Beyond = 60;
        // Stellen entlang a, auch vor und hinter ihr, mit der Stelle quer dazu auf b
        var at = Enumerable.Range(-Beyond, (int)a.Length + 1 + 2 * Beyond).Where(k => a.From + k >= 0 && a.From + k <= a.Line.Length)
            .Select(k => (A: k >= 0 && k <= a.Length ? k : float.NaN, B: b.Beside(a.At(k).P))).ToList();
        int first = at.FindIndex(k => !float.IsNaN(k.A) || !float.IsNaN(k.B)), last = at.FindLastIndex(k => !float.IsNaN(k.A) || !float.IsNaN(k.B));
        at = at[first..(last + 1)];
        // am Ende der einen Brücke braucht sie keine Stütze, auch wenn die andere noch weiterläuft
        static float Inside(float k, Span s) => k > 10 && k < s.Length - 10 ? k : float.NaN;
        at = [.. at.Select(k => (Inside(k.A, a), Inside(k.B, b)))];
        bool Ok(float k, Span s) => float.IsNaN(k) || s.Free(k);
        var free = at.Select(k => !(float.IsNaN(k.A) && float.IsNaN(k.B)) && Ok(k.A, a) && Ok(k.B, b)).ToArray();
        var set = Even(free, at.Count - 1, a.Max);
        float prev = 0;
        foreach (int k in set.Append(at.Count - 1)) { if (k - prev > a.Max + 0.5f) return null; prev = k; }
        return [.. set.Select(k => at[k])];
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

    /// <summary>Höchste erlaubte Geländehöhe in den Durchfahrten: ebene Sohle und <see cref="Beside"/> m daneben, dann Böschung 1:1,5.</summary>
    internal sealed class Passages
    {
        const float Cell = 16f, Slope = 1.5f, Reach = 14f, Beside = 1f;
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
                if (d < half + Reach) y = MathF.Min(y, a.Y + (b.Y - a.Y) * u + MathF.Max(0, d - half - Beside) / Slope);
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
