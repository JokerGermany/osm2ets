// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using Mesh = Osm2Ets.Writer.HeightSignModel.Mesh;

namespace Osm2Ets.Writer;

/// <summary>
/// Form einer eigenen Kreuzung (<see cref="OwnJunctions"/>): Umriss, Flächen und Gehwege aus den Linien ihrer Arme. Zwei Arme bilden die
/// durchgehende Straße, die übrigen münden links oder rechts in sie. Alles in der Ebene (x Ost, y = z Süd), Höhe 0.
/// </summary>
internal sealed class OwnShape
{
    /// <summary>Straßentyp eines Arms: halbe Asphaltbreite, Spurmitte neben der Straßenmitte (m), Schotter, Tangentenlänge der Ecken, engster Radius der
    /// Mittellinie im Prefab.</summary>
    internal sealed record Kind(float Half, float Lane, bool Gravel, float Corner, float Radius);
    internal static readonly Kind Wide = new(5.25f, 2.25f, false, 7f, 9.5f), Track = new(5f, 2.25f, false, 6f, 9.5f), Narrow = new(2.4f, 1.25f, false, 5.5f, 6.5f), Dirt = new(2.4f, 1.25f, true, 4.5f, 5.5f);
    /// <summary>Kennt der Generator diesen Straßentyp? Breiten und Spuren wie an den Armen der Prefabs des Spiels.</summary>
    internal static Kind? Of(string roadType) => roadType switch { "ger1" => Wide, "ger3" => Track, "ger4" => Narrow, "blke27" => Dirt, _ => null };

    /// <summary>So viel gerader Arm (m) liegt hinter den Ecken, wo es eng ist so viel; auf so vielen m wechselt die durchgehende Straße ihre Breite; so lang ist ein
    /// Arm mindestens; kleinste Tangentenlänge einer Ecke.</summary>
    internal const float Beyond = 1f, TightBeyond = 0.25f, WideTaper = 8f, Least = 4f, TightCorner = 0.8f;
    /// <summary>Spitzere Arme (Grad) passen nicht; so weit (m) reicht ein Arm höchstens.</summary>
    internal const float LeastDeg = 12f, Farthest = 45f;

    /// <summary>Ein Arm: Linie von der Mitte der Kreuzung nach außen.</summary>
    internal sealed class Branch
    {
        public required OwnTees.Line Line; public required Kind K;
        /// <summary>Fahrspuren zur Kreuzung hin und von ihr weg.</summary>
        public bool In = true, Out = true;
        /// <summary>So viel (m) hat der Arm von der Mitte aus Platz; so viel braucht er; so weit außen liegt sein Knoten.</summary>
        public float Room = Farthest, Need, A;
        // Seitenarm: auf welcher Seite der durchgehenden Straße (1 links), Ecken zu ihrem Anfang und zu ihrem Ende (Stelle auf ihr, Stelle auf dem Arm, Tangentenlänge)
        internal int Hand; internal (float M, float D, float T) Back, Fore; internal (float M, float D) Mouth;
        internal int Node;
        /// <summary>Zufahrt oder Feldweg an einer Straße mit Gehweg: Der Arm reicht, wenn Platz ist, bis hinter diesen.</summary>
        public bool Yields;
        /// <summary>Der Gehweg der durchgehenden Straße läuft über die Mündung durch, der Arm beginnt dahinter.</summary>
        public bool Over;
        /// <summary>So weit (m) reicht der Arm über den Rand der durchgehenden Straße hinaus.</summary>
        internal float Behind => A - MathF.Max(Back.D, Fore.D);
        public Vector2 Pos => Line.At(A); public Vector2 Dir => Line.Dir(A);
    }

    static Vector2 Left(Vector2 d) => new(d.Y, -d.X);

    internal required Branch A, B; internal required List<Branch> Sides;
    /// <summary>Durchgehende Straße vom Arm A zum Arm B; Mitte der Kreuzung, Anfang und Ende des Prefabs darauf.</summary>
    internal required OwnTees.Line M; internal float Mid, SA, SB, Taper = WideTaper;
    /// <summary>Arme im Uhrzeigersinn; Rand je Arm bis zum vorigen (rechts der Fahrt in die Kreuzung beginnend, wie an den Prefabs des Spiels).</summary>
    internal List<Branch> Nodes = []; internal List<Vector2>[] Border = [];
    internal List<Vector2> Ring = [];

    /// <summary>Halbe Breite der durchgehenden Straße; zum schmaleren Arm hin auf <see cref="Taper"/> m weniger.</summary>
    internal float Half(float s) => Between(s, A.K.Half, B.K.Half);
    internal float LaneAt(float s) => Between(s, A.K.Lane, B.K.Lane);
    float Between(float s, float a, float b)
    {
        if (A.K.Half == B.K.Half) return a;
        float t = A.K.Half > B.K.Half ? (s - Mid) / Taper : (s - Mid + Taper) / Taper; t = Math.Clamp(t, 0, 1); return a + (b - a) * t * t * (3 - 2 * t);
    }
    internal Vector2 Edge(float s, float hand) => M.At(s) + Left(M.Dir(s)) * hand * Half(s);

    /// <summary>Linie alle halbe Meter; Knicke sind auf ±w m verteilt, w so groß, dass der Bogen den Radius erreicht. Die Enden bleiben liegen.</summary>
    internal static OwnTees.Line Smooth(OwnTees.Line l, float radius, float from, float to)
    {
        int n = Math.Max(2, (int)MathF.Round(l.Length / 0.5f)); float h = l.Length / n; var q = Enumerable.Range(0, n + 1).Select(i => l.At(i * h)).ToArray(); OwnTees.Line res = l;
        for (float w = 2; w <= 14; w *= 1.3f)
        {
            int k = Math.Max(1, (int)MathF.Round(w / h)); var p = new Vector2[n + 1];
            for (int i = 0; i <= n; i++)
            {
                int m = Math.Min(k, Math.Min(i, n - i)); Vector2 sum = q[i] * (m + 1); float g = m + 1;
                for (int j = 1; j <= m; j++) { float f = m + 1 - j; sum += (q[i - j] + q[i + j]) * f; g += 2 * f; }
                p[i] = sum / g;
            }
            res = new OwnTees.Line(p, Enumerable.Range(0, n + 1).Select(i => l.Height(i * h)));
            if (Tightest(res, from, to) >= radius) break;
        }
        return res;
    }

    /// <summary>Engster Radius (m) einer Linie zwischen zwei Stellen, über 2 m gemessen.</summary>
    internal static float Tightest(OwnTees.Line l, float from, float to)
    {
        float worst = 0; from = MathF.Max(from, 1); to = MathF.Min(to, l.Length - 1);
        for (float s = from; s <= to; s += 0.5f) { Vector2 a = l.At(s) - l.At(s - 1), b = l.At(s + 1) - l.At(s); worst = MathF.Max(worst, MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b)))); }
        return worst < 1e-4f ? 1e4f : 1 / worst;
    }

    /// <summary>Stelle, an der eine Kante des Arms den Rand der durchgehenden Straße nach außen kreuzt und wenigstens <see cref="Clear"/> m draußen bleibt
    /// (ein Weg, der im Bogen zurückkommt, kreuzt ihn weiter hinten noch einmal).</summary>
    (float M, float D)? Cross(OwnTees.Line d, float hand, float edge, float max)
    {
        const float Step = 0.5f, Before = 3f; int na = Math.Max(1, (int)(M.Length / Step)), nb = Math.Max(1, (int)((max + Before) / Step));
        var a = Enumerable.Range(0, na + 1).Select(i => Edge(M.Length * i / na, hand)).ToArray(); float la = M.Length / na, lb = (max + Before) / nb;
        var b = Enumerable.Range(0, nb + 1).Select(i => -Before + i * lb).Select(s => d.At(s) + Left(d.Dir(s)) * edge).ToArray(); (float M, float D)? last = null;
        for (int j = 0; j < nb; j++)
        {
            if (last is { } l && j * lb - Before > l.D + Clear) return last;
            float near = float.MaxValue; Vector2 lo = Vector2.Min(b[j], b[j + 1]), hi = Vector2.Max(b[j], b[j + 1]);
            for (int i = 0; i < na; i++)
            {
                if (MathF.Max(a[i].X, a[i + 1].X) < lo.X || MathF.Min(a[i].X, a[i + 1].X) > hi.X || MathF.Max(a[i].Y, a[i + 1].Y) < lo.Y || MathF.Min(a[i].Y, a[i + 1].Y) > hi.Y) continue;
                Vector2 r = a[i + 1] - a[i], q = b[j + 1] - b[j]; float den = r.X * q.Y - r.Y * q.X; if (MathF.Abs(den) < 1e-7f) continue;
                var w = b[j] - a[i]; float t = (w.X * q.Y - w.Y * q.X) / den, v = (w.X * r.Y - w.Y * r.X) / den;
                if (t is >= 0 and <= 1 && v is >= 0 and <= 1 && MathF.Abs((i + t) * la - Mid) < near) { near = MathF.Abs((i + t) * la - Mid); last = ((i + t) * la, -Before + (j + v) * lb); }
            }
        }
        return last;
    }
    const float Clear = 5f;

    /// <summary>Form berechnen: Ecken so groß, wie der Platz der Arme (<see cref="Branch.Room"/>) erlaubt. null und der Grund, wenn eine kleiner würde als
    /// <paramref name="least"/> (Tangentenlänge in m); <paramref name="tight"/> ist der Arm, dem der Platz fehlt.</summary>
    internal static OwnShape? Compute(Branch a, Branch b, List<Branch> sides, OwnTees.Line m, float mid, float least, out string why, out Branch? tight)
    {
        var s = new OwnShape { A = a, B = b, Sides = sides, M = m, Mid = mid }; (why, tight) = s.Lay(least); return why == "" ? s : null;
    }

    (string Why, Branch? Tight) Lay(float least)
    {
        if (A.K.Half != B.K.Half) { var n = A.K.Half < B.K.Half ? A : B; Taper = Math.Clamp(n.Room - 0.5f, 3, WideTaper); }
        float lo = Mid - MathF.Min(A.Room, MathF.Max(Least, A.K.Half < B.K.Half ? Taper : 0)), hi = Mid + MathF.Min(B.Room, MathF.Max(Least, B.K.Half < A.K.Half ? Taper : 0)); string far = "";
        foreach (var d in Sides)
        {
            float reach = MathF.Min(d.Line.Length, Farthest), at = MathF.Min(reach, 12); var p = d.Line.At(at); var (s, _) = M.Near(p);
            d.Hand = Vector2.Dot(p - M.At(s), Left(M.Dir(s))) > 0 ? 1 : -1;
            if (Cross(d.Line, d.Hand, d.Hand * d.K.Half, reach + 4) is not { } back || Cross(d.Line, d.Hand, -d.Hand * d.K.Half, reach + 4) is not { } fore) return ("Kanten schneiden sich nicht", d);
            if (back.M >= fore.M - 0.5f) return ("Arm kreuzt den Rand verkehrt herum", null);
            // Tangentenlänge einer Ecke: nach den Straßen, höchstens so viel, wie der Seitenarm und die durchgehende Straße Platz haben
            (float T, Branch? Tight) Size((float M, float D) x, float along)
            {
                float phi = MathF.Acos(Math.Clamp(Vector2.Dot(M.Dir(x.M) * along, d.Line.Dir(MathF.Max(0, x.D))), -1, 1)); if (phi < LeastDeg * MathF.PI / 180) { far = "Arm läuft fast neben der Straße her"; return (0, null); }
                var main = along < 0 ? A : B; float want = (d.K.Corner + main.K.Corner) / 2, side = d.Room - x.D, ahead = main.Room - (x.M - Mid) * along, room = MathF.Min(side, ahead); return (MathF.Min(want, MathF.Max(room - Beyond, MathF.Min(room - TightBeyond, 2.5f))), side < ahead ? d : main);
            }
            var (tb, wb) = Size(back, -1); var (tf, wf) = Size(fore, 1); if (far != "") return (far, null); if (tb < least || tf < least) return ("zu wenig Platz", tb < tf ? wb : wf);
            d.Back = (back.M, back.D, tb); d.Fore = (fore.M, fore.D, tf);
            d.Mouth = Cross(d.Line, d.Hand, 0, reach + 4) is { } c && c.M > back.M - tb + 0.1f && c.M < fore.M + tf - 0.1f ? c : ((back.M + fore.M) / 2, MathF.Max(0, (back.D + fore.D) / 2));
        }
        // zwei Arme auf derselben Seite teilen sich den Platz dazwischen
        foreach (var g in Sides.GroupBy(d => d.Hand))
        {
            var l = g.OrderBy(d => d.Back.M).ToList();
            for (int i = 1; i < l.Count; i++)
            {
                float gap = l[i].Back.M - l[i - 1].Fore.M - 0.4f, sum = l[i].Back.T + l[i - 1].Fore.T; if (sum <= gap) continue; float q = MathF.Max(0, gap) / sum;
                l[i].Back.T *= q; l[i - 1].Fore.T *= q; if (l[i].Back.T < TightCorner || l[i - 1].Fore.T < TightCorner) return ("zwei Arme auf derselben Seite zu dicht", null);
            }
        }
        foreach (var d in Sides)
        {
            float After(float d0, float t, float room) => MathF.Min(d0 + t + Beyond, MathF.Max(room, d0 + t + TightBeyond));
            d.Need = MathF.Max(After(d.Back.D, d.Back.T, d.Room), After(d.Fore.D, d.Fore.T, d.Room)); if (d.Yields) d.Need = MathF.Max(d.Need, MathF.Min(d.Room, MathF.Max(d.Back.D, d.Fore.D) + WalkWidth + 0.3f)); lo = MathF.Min(lo, Mid - After(Mid - d.Back.M, d.Back.T, A.Room)); hi = MathF.Max(hi, Mid + After(d.Fore.M - Mid, d.Fore.T, B.Room));
        }
        A.Need = Mid - lo; B.Need = hi - Mid; return ("", null);
    }

    /// <summary>Knoten an ihre Plätze legen (<see cref="Branch.A"/>), Rand und Umriss zusammensetzen. null, wenn alles passt.</summary>
    internal string? Close()
    {
        SA = Mid - A.A; SB = Mid + B.A; Nodes = [A];
        var lefts = Sides.Where(d => d.Hand > 0).OrderBy(d => d.Back.M).ToList(); var rights = Sides.Where(d => d.Hand < 0).OrderBy(d => d.Back.M).ToList();
        Nodes.AddRange(lefts); Nodes.Add(B); Nodes.AddRange(Enumerable.Reverse(rights)); for (int i = 0; i < Nodes.Count; i++) Nodes[i].Node = i;
        Border = new List<Vector2>[Nodes.Count];
        // Teile einer Seite von A nach B, jedes von Knoten zu Knoten
        List<List<Vector2>> Side(int hand, List<Branch> arms)
        {
            var parts = new List<List<Vector2>>(); var cur = new List<Vector2>(); float from = SA;
            foreach (var d in arms)
            {
                cur.AddRange(Along(from, d.Back.M - d.Back.T, hand)); cur.AddRange(Corner(d, true)); cur.AddRange(Skirt(d, true)); parts.Add(cur);
                cur = Enumerable.Reverse(Skirt(d, false)).ToList(); cur.AddRange(Enumerable.Reverse(Corner(d, false))); from = d.Fore.M + d.Fore.T;
            }
            cur.AddRange(Along(from, SB, hand)); parts.Add(cur); return parts;
        }
        var l = Side(1, lefts); var r = Side(-1, rights);
        for (int i = 0; i < lefts.Count; i++) Border[lefts[i].Node] = Enumerable.Reverse(l[i]).ToList();
        Border[B.Node] = Enumerable.Reverse(l[^1]).ToList(); Border[A.Node] = r[0]; for (int i = 0; i < rights.Count; i++) Border[rights[i].Node] = r[i + 1];
        for (int i = 0; i < Border.Length; i++) Border[i] = Clean(Border[i]);
        // Umriss gegen den Uhrzeigersinn: Rand von A, dann der des Knotens, an dem er endet
        Ring = []; for (int k = 0, i = 0; k < Nodes.Count; k++, i = (i + Nodes.Count - 1) % Nodes.Count) Ring.AddRange(Border[i]);
        return Crosses(Ring) ? "Umriss überschneidet sich" : null;
    }

    static List<Vector2> Clean(List<Vector2> l) { var r = new List<Vector2> { l[0] }; for (int i = 1; i < l.Count; i++) if (Vector2.DistanceSquared(r[^1], l[i]) > 1e-4f) r.Add(l[i]); else if (i == l.Count - 1) r[^1] = l[i]; return r; }

    static float[] Steps(float a, float b, float step = 1f) { int n = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(b - a) / step - 1e-3f)); return [.. Enumerable.Range(0, n + 1).Select(k => a + (b - a) * k / n)]; }
    List<Vector2> Along(float a, float b, float hand) => [.. Steps(a, b).Select(s => Edge(s, hand))];
    static Vector2 SideEdge(Branch d, float s, bool back) => d.Line.At(s) + Left(d.Line.Dir(s)) * d.Hand * (back ? 1 : -1) * d.K.Half;
    /// <summary>Kante eines Seitenarms von der Ecke bis zu seinem Knoten.</summary>
    static List<Vector2> Skirt(Branch d, bool back) { var c = back ? d.Back : d.Fore; return [.. Steps(c.D + c.T, d.A).Select(s => SideEdge(d, s, back))]; }
    /// <summary>Ausrundung vom Rand der durchgehenden Straße zur Kante des Arms (ohne die Endpunkte).</summary>
    List<Vector2> Corner(Branch d, bool back)
    {
        var c = back ? d.Back : d.Fore; float sm = back ? c.M - c.T : c.M + c.T, sd = c.D + c.T;
        return Fillet(Edge(sm, d.Hand), M.Dir(sm) * (back ? 1 : -1), SideEdge(d, sd, back), d.Line.Dir(sd));
    }

    /// <summary>Bogen von p (Richtung dp) nach q (Richtung dq), einem Kreis so nah wie ein kubischer Bézier es kann; innere Punkte alle 12°.</summary>
    internal static List<Vector2> Fillet(Vector2 p, Vector2 dp, Vector2 q, Vector2 dq)
    {
        float turn = MathF.Acos(Math.Clamp(Vector2.Dot(dp, dq), -1, 1)), leg = Vector2.Distance(p, q) / (2 * MathF.Max(0.1f, MathF.Cos(turn / 2)));
        float h = leg * (turn < 0.05f ? 2f / 3 : 4f / 3 * MathF.Tan(turn / 4) / MathF.Tan(turn / 2)); Vector2 a = p + dp * h, b = q - dq * h; int n = Math.Clamp((int)MathF.Ceiling(turn * 180 / MathF.PI / 12), 2, 14);
        return [.. Enumerable.Range(1, n - 1).Select(k => k / (float)n).Select(t => { float u = 1 - t; return u * u * u * p + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * q; })];
    }

    internal static bool Crosses(List<Vector2> ring)
    {
        int n = ring.Count;
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                Vector2 a = ring[i], r = ring[(i + 1) % n] - a, c = ring[j], q = ring[(j + 1) % n] - c; float den = r.X * q.Y - r.Y * q.X; if (MathF.Abs(den) < 1e-9f) continue;
                var w = c - a; float t = (w.X * q.Y - w.Y * q.X) / den, u = (w.X * r.Y - w.Y * r.X) / den; if (t is > 1e-4f and < 1 - 1e-4f && u is > 1e-4f and < 1 - 1e-4f) return true;
            }
        return false;
    }

    /// <summary>Halbe Ausdehnung des Umrisses (m).</summary>
    internal float Farther => Ring.Max(q => Vector2.Distance(q, Ring[0])) / 2;
    internal bool Inside(Vector2 p) { bool c = false; for (int i = 0, j = Ring.Count - 1; i < Ring.Count; j = i++) if (Ring[i].Y > p.Y != Ring[j].Y > p.Y && p.X < (Ring[j].X - Ring[i].X) * (p.Y - Ring[i].Y) / (Ring[j].Y - Ring[i].Y) + Ring[i].X) c = !c; return c; }

    // ---- Flächen -----------------------------------------------------------------------------------------------------

    /// <summary>Lage des Asphalts im Bild (an mod_ger_63 und mod_ger_42 gemessen): je m quer 0,0682; breite Straßen von der Mitte 0,32 bis zum Rand 0,678, schmale nutzen
    /// die äußere Hälfte der Fahrspur (0,482 bis 0,646). Längs 18 m je Kachel. Schotter (at_2i02y): Mitte 0,625, je m quer 0,133, längs 8 m; Radspuren im Querschnitt.</summary>
    internal const float PerM = 0.0682f, TileV = 18f, DirtMid = 0.625f, DirtPerM = 0.1329f, DirtTile = 7.95f;
    static float MidU(float half) => 0.646f + (half - 2.4f) / 2.85f * 0.032f - PerM * half;
    static readonly (float D, float Y)[] Ruts = [(0, -0.05f), (0.6f, -0.1f), (2.08f, -0.1f), (2.4f, 0)];
    static float Rut(float d) { d = MathF.Abs(d); for (int i = 1; i < Ruts.Length; i++) if (d <= Ruts[i].D) return Ruts[i - 1].Y + (Ruts[i].Y - Ruts[i - 1].Y) * (d - Ruts[i - 1].D) / (Ruts[i].D - Ruts[i - 1].D); return 0; }
    /// <summary>Auf so vielen m laufen die Radspuren vom Anfang des Schotterwegs ins Ebene aus.</summary>
    const float RutFade = 2.5f;

    /// <summary>Sichtbare Flächen aus Asphalt und Schotter.</summary>
    internal (Mesh? Paved, Mesh? Dirt) Surfaces(Func<Vector2, Vector3> at)
    {
        Mesh paved = new() { Colour = 0x00808080, Part = "vis" }, dirt = new() { Part = "vis", Colour = 0xFF808080 };
        // durchgehende Straße; wechselt sie den Belag, hinter der letzten Ecke
        var stops = new SortedSet<float> { SA, SB }; foreach (var d in Sides) { stops.Add(d.Back.M - d.Back.T); stops.Add(d.Mouth.M); stops.Add(d.Fore.M + d.Fore.T); }
        float change = A.K.Gravel == B.K.Gravel ? float.NaN : B.K.Gravel ? MathF.Min(SB - 1, stops.Reverse().Skip(1).First() + 0.5f) : MathF.Max(SA + 1, stops.Skip(1).First() - 0.5f);
        if (!float.IsNaN(change)) stops.Add(change);
        var cut = stops.ToArray();
        for (int k = 0; k + 1 < cut.Length; k++)
        {
            if (cut[k + 1] - cut[k] < 1e-3f) continue;
            bool gravel = float.IsNaN(change) ? A.K.Gravel : (cut[k] + cut[k + 1]) / 2 > change ? B.K.Gravel : A.K.Gravel; var mesh = gravel ? dirt : paved; var ss = Steps(cut[k], cut[k + 1]);
            foreach (int hand in new[] { 1, -1 })
            {
                float[] rows = gravel ? [.. Ruts.Select(q => q.D / 2.4f)] : [0, 1]; int f = mesh.V.Count, w = rows.Length;
                foreach (float s in ss)
                {
                    float h = Half(s), fade = MathF.Max(A.K.Gravel ? 1 - (s - SA) / RutFade : 0, B.K.Gravel ? 1 - (SB - s) / RutFade : 0); var c = M.At(s); var n = Left(M.Dir(s)) * hand;
                    foreach (float x in rows)
                    {
                        var p = at(c + n * h * x); if (gravel && fade > 0) p.Y += Rut(h * x) * fade;
                        mesh.Add(p, Vector3.UnitY, gravel ? new(DirtMid + DirtPerM * h * x, (s - SA) / DirtTile) : new(MidU(h) + PerM * h * x, (s - SA) / TileV));
                    }
                }
                for (int i = 0; i + 1 < ss.Length; i++) for (int j = 0; j + 1 < w; j++) { int q = f + i * w + j; mesh.Tri(q, q + 1, q + w + 1); mesh.Tri(q, q + w + 1, q + w); }
            }
        }
        // Seitenarme: von ihrer Mittellinie geteilt, damit das Bild auf beiden Hälften von der Mitte zum Rand läuft
        foreach (var d in Sides)
        {
            var mesh = d.K.Gravel ? dirt : paved; float node = d.A, half = d.K.Half; var end = d.Line.At(node); var side = Left(d.Line.Dir(node)) * d.Hand;
            var spine = Steps(node, d.Mouth.D).Select(d.Line.At).ToList(); spine[^1] = Edge(d.Mouth.M, d.Hand);
            foreach (bool back in new[] { true, false })
            {
                // vom Knoten an der Kante entlang zur Straße, an deren Rand bis zur Mündung und auf der Mittellinie zurück
                var poly = Enumerable.Reverse(Skirt(d, back)).ToList(); poly.AddRange(Enumerable.Reverse(Corner(d, back)));
                poly.AddRange(Along(back ? d.Back.M - d.Back.T : d.Fore.M + d.Fore.T, d.Mouth.M, d.Hand)); poly.AddRange(Enumerable.Reverse(spine).Skip(1));
                if (d.K.Gravel) poly.AddRange(Ruts.Skip(1).Take(2).Select(q => end + side * (back ? 1 : -1) * q.D));      // Radspuren am Knoten
                poly = Clean(poly); if (Vector2.DistanceSquared(poly[0], poly[^1]) < 1e-4f) poly.RemoveAt(poly.Count - 1);
                int f = mesh.V.Count;
                foreach (var q in poly)
                {
                    var (s, off) = d.Line.Near(q); var p = at(q); if (d.K.Gravel) { float fade = 1 - (node - s) / RutFade; if (fade > 0 && off < half + 0.01f) p.Y += Rut(off) * fade; }
                    mesh.Add(p, Vector3.UnitY, d.K.Gravel ? new(MathF.Min(DirtMid + DirtPerM * off, 0.97f), (node - s) / DirtTile) : new(MathF.Min(MidU(half) + PerM * off, 0.72f), (node - s) / TileV));
                }
                foreach (var (a, b, c) in OwnTees.Triangles(poly)) mesh.Tri(f + a, f + b, f + c);
            }
        }
        return (paved.V.Count > 0 ? paved : null, dirt.V.Count > 0 ? dirt : null);
    }

    /// <summary>Weicher Rand eines Schotterwegs: 0,5 m breiter Streifen auf der Kante, am Asphalt auslaufend.</summary>
    internal Mesh? DirtEdge(Func<Vector2, Vector3> at)
    {
        var mesh = new Mesh { Part = "vis", Colour = 0xFF808080 };
        void Strip(List<Vector2> l, bool fadeEnd, float out1)
        {
            float v = 0; int f = mesh.V.Count;
            for (int i = 0; i < l.Count; i++)
            {
                if (i > 0) v += Vector2.Distance(l[i - 1], l[i]) / 11.3f; var d = Vector2.Normalize(l[Math.Min(i + 1, l.Count - 1)] - l[Math.Max(i - 1, 0)]); var n = Left(d) * out1; uint c = fadeEnd && i == l.Count - 1 ? 0x00808080 : 0xFF808080;
                mesh.Add(at(l[i] - n * 0.25f) + new Vector3(0, 0.005f, 0), Vector3.UnitY, new(0.933f, v), c); mesh.Add(at(l[i] + n * 0.25f) + new Vector3(0, 0.005f, 0), Vector3.UnitY, new(0.999f, v), c);
            }
            for (int i = 0; i + 1 < l.Count; i++) { int q = f + 2 * i; mesh.Tri(q, q + 1, q + 3); mesh.Tri(q, q + 3, q + 2); }
        }
        foreach (var d in Sides.Where(d => d.K.Gravel))
            foreach (bool back in new[] { true, false }) { var l = Enumerable.Reverse(Skirt(d, back)).ToList(); l.AddRange(Enumerable.Reverse(Corner(d, back))); l = Clean(l); if (l.Count > 1) Strip(l, true, (back ? -1 : 1) * d.Hand); }
        if (A.K.Gravel && B.K.Gravel)
            foreach (int hand in new[] { 1, -1 })
            {
                float from = SA; foreach (var d in Sides.Where(d => d.Hand == hand).OrderBy(d => d.Back.M)) { if (d.Back.M - d.Back.T - from > 0.3f) Strip(Along(from, d.Back.M - d.Back.T, hand), !d.K.Gravel, hand); from = d.Fore.M + d.Fore.T; }
                if (SB - from > 0.3f) Strip(Along(from, SB, hand), false, hand);
            }
        return mesh.V.Count > 0 ? mesh : null;
    }

    /// <summary>Netz ohne Bild unter der ganzen Fläche, auf dem die Räder stehen.</summary>
    internal Mesh Net(Func<Vector2, Vector3> at)
    {
        var net = new Mesh { Plain = true, Colour = 0xFF000000, Part = OwnTees.SolidPart }; foreach (var p in Ring) net.Add(at(p), Vector3.UnitY, default);
        foreach (var (a, b, c) in OwnTees.Triangles(Ring)) net.Tri(a, b, c); return net;
    }

    // ---- Gehwege -----------------------------------------------------------------------------------------------------

    /// <summary>Gehweg am Rand wie ger_sw_3m_a: 3 m breit, Bordstein 0,1 m hoch, davor 0,6 m dunkler Rinnstein.</summary>
    internal const float WalkWidth = 3f, KerbHeight = 0.1f, Gutter = 0.6f;

    /// <summary>Oberseite des Gehwegs (m) vor einer Zufahrt: auf Höhe der Straße, nur so viel darüber, dass er nicht mit ihr flimmert; auf so vielen m senkt er sich dorthin.</summary>
    internal const float Level = 0.02f, Lower = 1f;

    /// <summary>
    /// Vordere Kante des Gehwegs am Rand k und seine Höhe je Punkt. An einem Arm, über den er läuft (<see cref="Branch.Over"/>), biegt er nicht mit der Ecke ein, sondern
    /// folgt der durchgehenden Straße bis zur Mitte der Mündung, dort trifft er den der anderen Seite.
    /// </summary>
    internal (List<Vector2> P, List<float> Up) WalkLine(int k)
    {
        var b = Border[k]; List<Vector2> pts = [.. b]; var up = Enumerable.Repeat(KerbHeight, b.Count).ToList();
        foreach (bool first in new[] { true, false })
        {
            var d = Nodes[first ? k : (k + Nodes.Count - 1) % Nodes.Count]; if (d == A || d == B || !d.Over) continue;
            bool back = first == d.Hand > 0; float from = back ? d.Back.M - d.Back.T : d.Fore.M + d.Fore.T; var p = Edge(from, d.Hand); int cut = Enumerable.Range(0, pts.Count).MinBy(i => Vector2.DistanceSquared(pts[i], p));
            var ss = Steps(from, d.Mouth.M, 0.5f); var l = ss.Select(x => Edge(x, d.Hand)).ToList(); var h = ss.Select(x => KerbHeight + (Level - KerbHeight) * MathF.Min(1, MathF.Abs(x - from) / Lower)).ToList();
            if (first) { l.Reverse(); h.Reverse(); (pts, up) = ([.. l, .. pts.Skip(cut + 1)], [.. h, .. up.Skip(cut + 1)]); } else (pts, up) = ([.. pts.Take(cut), .. l], [.. up.Take(cut), .. h]);
        }
        return (pts, up);
    }

    /// <summary>Fläche des Gehwegs am Rand k.</summary>
    internal List<Vector2> WalkArea(int k) { var l = WalkLine(k).P; return [.. l, .. Enumerable.Reverse(Outer(l, WalkWidth))]; }
    /// <summary>Höhe seiner Oberseite an einem Punkt.</summary>
    internal float WalkTop(int k, Vector2 q) { var (l, up) = WalkLine(k); var line = new OwnTees.Line(l, up.Select(u => (double)u)); return (float)line.Height(line.Near(q).S); }

    /// <summary>Rand zum Gelände: Kante der Fahrbahn oder, mit Gehweg, dessen Außenkante; hinter einem durchlaufenden Gehweg die des Arms.</summary>
    internal List<(Vector2 P, float Up)> Rim(int k, bool walk)
    {
        if (!walk) return [.. OwnTees.Thin(Border[k]).Select(q => (q, 0f))];
        Branch a = Nodes[k], b = Nodes[(k + Nodes.Count - 1) % Nodes.Count]; bool Over(Branch d) => d != A && d != B && d.Over;
        if (!Over(a) && !Over(b)) return [.. OwnTees.Thin(Outer(Border[k], WalkWidth)).Select(q => (q, KerbHeight))];
        var (l, up) = WalkLine(k); var line = new OwnTees.Line(l, up.Select(u => (double)u)); var res = Outer(l, WalkWidth).Where(q => !Inside(q)).Select(q => (q, (float)line.Height(line.Near(q).S))).ToList();
        bool Behind(Vector2 q) { var (s, d) = M.Near(q); return d > Half(s) + WalkWidth; }
        if (Over(a)) res.InsertRange(0, Border[k].TakeWhile(Behind).Select(q => (q, 0f))); if (Over(b)) res.AddRange(Enumerable.Reverse(Border[k]).TakeWhile(Behind).Reverse().Select(q => (q, 0f)));
        return res;
    }

    /// <summary>Gehweg an seiner vorderen Kante (<see cref="WalkLine"/>): sichtbar mit Bordstein, dunkler Rinnstein davor, fester Körper (nur die Oberseite, wie im Spiel).</summary>
    internal static (Mesh Walk, Mesh Gutter, Mesh Solid) Pavement(List<Vector2> kerb, List<float> up, Func<Vector2, Vector3> at)
    {
        Mesh walk = new() { Part = "vis", Colour = 0xFF808080 }, gutter = new() { Part = "vis", Colour = 0xFF808080 }, solid = new() { Part = OwnTees.SolidPart, Colour = 0xFF808080 };
        var len = new List<float> { 0 }; for (int i = 1; i < kerb.Count; i++) len.Add(len[^1] + Vector2.Distance(kerb[i - 1], kerb[i]));
        Vector2 N(int i) => -Left(Vector2.Normalize(kerb[Math.Min(i + 1, kerb.Count - 1)] - kerb[Math.Max(i - 1, 0)]));
        // Up als Anteil der Bordsteinhöhe
        void Rows(Mesh m, (float Out, float Up, float V, uint C, bool Side)[] rows, Func<int, float, Vector2> uv, bool lowered)
        {
            int f = m.V.Count, w = rows.Length;
            for (int i = 0; i < kerb.Count; i++) foreach (var r in rows) { var n = N(i); m.Add(at(kerb[i] + n * r.Out) + new Vector3(0, lowered ? r.Up * up[i] / KerbHeight : r.Up, 0), r.Side ? new Vector3(-n.X, 0, -n.Y) : Vector3.UnitY, uv(i, r.V), r.C); }
            for (int i = 0; i + 1 < kerb.Count; i++) for (int j = 0; j + 1 < w; j++) { int q = f + i * w + j; m.Tri(q, q + 1, q + w + 1); m.Tri(q, q + w + 1, q + w); }
        }
        const uint Low = 0xFF404040, High = 0xFF878787; Rows(walk, [(0, 0, 1, Low, true), (0, 0.09f, 0.994f, High, true), (0.01f, KerbHeight, 0.993f, High, false), (0.1f, KerbHeight, 0.987f, 0xFF808080, false)], (i, v) => new(len[i] / 8, v), true);
        Rows(gutter, [(0, 0.01f, 0.008f, 0xFF808080, false), (-Gutter, 0.01f, 0.619f, 0xFF808080, false)], (i, u) => new(u, len[i] * 0.193f), false);
        var rim = Outer(kerb, WalkWidth); var line = new OwnTees.Line(kerb, up.Select(u => (double)u));
        void Top(Mesh m, float from)
        {
            int f = m.V.Count; void Put(Vector2 q) { var (s, d) = line.Near(q); m.Add(at(q) + new Vector3(0, (float)line.Height(s), 0), Vector3.UnitY, new(s / 8, 0.993f - 0.064f * MathF.Min(d, WalkWidth))); }
            // von Querschnitt zu Querschnitt, damit die Absenkung eben ist; in einer engen Ecke fehlen außen Punkte
            if (rim.Count == kerb.Count) { for (int i = 0; i < kerb.Count; i++) { Put(kerb[i] + N(i) * from); Put(rim[i]); } for (int i = 0; i + 1 < kerb.Count; i++) { int q = f + 2 * i; m.Tri(q, q + 1, q + 3); m.Tri(q, q + 3, q + 2); } return; }
            var ring = Enumerable.Range(0, kerb.Count).Select(i => kerb[i] + N(i) * from).Concat(Enumerable.Reverse(rim)).ToList(); foreach (var q in ring) Put(q);
            foreach (var (a, b, c) in OwnTees.Triangles(ring)) m.Tri(f + a, f + b, f + c);
        }
        Top(walk, 0.1f); Top(solid, 0); return (walk, gutter, solid);
    }

    /// <summary>Linie im Abstand off rechts (gegen den Uhrzeigersinn um die Kreuzung gelaufen: außen). In Ecken, die enger sind als der Abstand, reicht sie nur bis dorthin,
    /// wo der andere Schenkel näher liegt; dort treffen sich beide Hälften.</summary>
    internal static List<Vector2> Outer(List<Vector2> l, float off)
    {
        Vector2 N(int i) => -Left(Vector2.Normalize(l[Math.Min(i + 1, l.Count - 1)] - l[Math.Max(i - 1, 0)])); var line = new OwnTees.Line(l, Enumerable.Repeat(0.0, l.Count));
        // auch nicht über die Knotenlinie am anderen Ende hinaus
        bool Past(Vector2 q, int end) { int next = end == 0 ? 1 : end - 1; var o = q - l[end]; return Vector2.Dot(o, Vector2.Normalize(l[end] - l[next])) > 0.03f && Vector2.Dot(o, N(end)) is > 0 and var h && h < off + 0.1f; }
        var d = new float[l.Count]; for (int i = 0; i < l.Count; i++) { d[i] = off; for (float h = 0.25f; h < off + 0.01f; h += 0.125f) if (l[i] + N(i) * h is var q && (line.Near(q).D < h - 0.03f || i > 0 && Past(q, 0) || i < l.Count - 1 && Past(q, l.Count - 1))) { d[i] = h - 0.0625f; break; } }
        var o = Enumerable.Range(0, l.Count).Select(i => l[i] + N(i) * d[i]).ToList(); int from = -1, to = -1;
        for (int i = 0; i < o.Count; i++) for (int j = o.Count - 1; j > i + 1 && j - i > to - from; j--) if (d[i] < off && d[j] < off && Vector2.Distance(o[i], o[j]) < 0.35f) (from, to) = (i, j);
        if (to > from + 1) o.RemoveRange(from + 1, to - from - 1);
        return o;
    }
}
