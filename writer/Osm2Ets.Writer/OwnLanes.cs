// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.Models.Ppd;
using BlinkerType = TruckLib.Models.Ppd.BlinkerType;

namespace Osm2Ets.Writer;

/// <summary>
/// Fahrspuren einer eigenen Kreuzung (<see cref="OwnShape"/>). Jede Spur folgt der Mitte ihres Arms bis kurz vor die Stelle, an der sie die Spur schneidet,
/// in die abgebogen wird, und geht dort in einem Bogen über. Der Bogen beginnt nicht vor der Ausrundung der Ecke, um die er führt, und bleibt so auf der Fahrbahn.
/// Aufbau (Verweise, Gabel-, Einmündungs- und Kreuzungspunkte, Netz fürs Navi) wie bei den Kreuzungen des Spiels.
/// </summary>
internal static class OwnLanes
{
    /// <summary>Gemeinsames Stück je Arm; längstes Stück einer Kurve; Halbmesser der Bögen (m); schärfste Kehre (Grad), die noch eine Verbindung bekommt.</summary>
    internal const float Stub = 1f, Piece = 11f, Round = 10f, MostTurn = 168f;
    /// <summary>So viele Kurven hat ein Weg höchstens: Eine Verbindung im Navi-Netz fasst acht, die letzte ist das Stück am Knoten.</summary>
    const int Most = 7;
    /// <summary>Wege quer über die Straße mit weniger Richtungsänderung (Grad) schwenken von Mündung zu Mündung.</summary>
    const float Straight = 25f;

    static Vector2 Left(Vector2 d) => new(d.Y, -d.X);
    static float Angle(Vector2 a, Vector2 b) => MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));       // > 0: rechts (x Ost, z Süd)

    /// <summary>Weg von Knoten I nach J als Kurven: Anfang, Ende, Richtungen.</summary>
    internal sealed record Way(int I, int J, float Turn, List<(Vector2 A, Vector2 Da, Vector2 B, Vector2 Db)> Parts);

    /// <summary>Alle Wege einer Kreuzung (ohne die gemeinsamen Stücke an den Knoten).</summary>
    internal static List<Way> Ways(OwnShape s)
    {
        var arms = s.Nodes; var res = new List<Way>();
        (Vector2 C, Vector2 D, float Lane) At(int i, float u)       // u m hinter dem Knoten, Richtung in die Kreuzung
        {
            var b = arms[i]; if (b == s.A) return (s.M.At(s.SA + u), s.M.Dir(s.SA + u), s.LaneAt(s.SA + u)); if (b == s.B) return (s.M.At(s.SB - u), -s.M.Dir(s.SB - u), s.LaneAt(s.SB - u));
            return (b.Line.At(b.A - u), -b.Line.Dir(b.A - u), b.K.Lane);
        }
        Vector2 In(int i, float u) { var (c, d, l) = At(i, u); return c - Left(d) * l; } Vector2 Out(int i, float u) { var (c, d, l) = At(i, u); return c + Left(d) * l; }
        Vector2 DirIn(int i, float u) => Vector2.Normalize(In(i, u + 0.2f) - In(i, u - 0.2f)); Vector2 DirOut(int i, float u) => Vector2.Normalize(Out(i, u - 0.2f) - Out(i, u + 0.2f));
        // eine Kehre nach links schneidet die andere Spur erst jenseits der Mitte
        float Reach(int i) => (arms[i] == s.A || arms[i] == s.B ? s.SB - s.SA : arms[i].A) + 14;
        // Stelle, an der die Ausrundung der Ecke zum Nachbarn j beginnt
        float Corner(int i, int j)
        {
            OwnShape.Branch a = arms[i], b = arms[j]; bool ta = a == s.A || a == s.B, tb = b == s.A || b == s.B;
            if (ta) { var c = a == s.A ? b.Back : b.Fore; return a == s.A ? c.M - c.T - s.SA : s.SB - c.M - c.T; }
            var e = tb ? b == s.A ? a.Back : a.Fore : a.Back.M < b.Back.M ? a.Fore : a.Back; return !tb && a.Hand != b.Hand ? Stub : a.A - e.D - e.T;
        }
        int Pieces(int i, float from, float to)
        {
            if (MathF.Abs(to - from) < 0.3f) return 0; float turn = 0; for (int k = 1; k <= 8; k++) turn += MathF.Abs(Angle(At(i, from + (to - from) * (k - 1) / 8).D, At(i, from + (to - from) * k / 8).D));
            return Math.Max(Math.Max(1, (int)MathF.Ceiling(MathF.Abs(to - from) / Piece)), (int)MathF.Ceiling(turn / 0.7f));
        }
        void Along(List<(Vector2, Vector2, Vector2, Vector2)> l, int i, float from, float to, bool inward, int n)
        {
            for (int k = 0; k < n; k++) { float a = from + (to - from) * k / n, b = from + (to - from) * (k + 1) / n; l.Add(inward ? (In(i, a), DirIn(i, a), In(i, b), DirIn(i, b)) : (Out(i, a), DirOut(i, a), Out(i, b), DirOut(i, b))); }
        }
        for (int i = 0; i < arms.Count; i++)
            for (int j = 0; j < arms.Count; j++)
            {
                if (i == j || !arms[i].In || !arms[j].Out) continue; var l = new List<(Vector2, Vector2, Vector2, Vector2)>(); bool ti = arms[i] == s.A || arms[i] == s.B, tj = arms[j] == s.A || arms[j] == s.B;
                if (ti && tj) { Along(l, i, Stub, s.SB - s.SA - Stub, true, Math.Clamp(Pieces(i, Stub, s.SB - s.SA - Stub), 1, Most)); res.Add(new(i, j, 0, l)); continue; }
                // Schnitt der beiden Spuren, der den Knoten am nächsten liegt
                const float Step = 0.5f; (float U, float V)? hit = null; int nu = (int)(Reach(i) / Step), nv = (int)(Reach(j) / Step);
                var pu = Enumerable.Range(0, nu + 1).Select(k => In(i, k * Step)).ToArray(); var pv = Enumerable.Range(0, nv + 1).Select(k => Out(j, k * Step)).ToArray();
                for (int a = 0; a < nu; a++) for (int b = 0; b < nv; b++)
                    {
                        if (hit is { } h0 && (a + b) * Step >= h0.U + h0.V || Vector2.DistanceSquared(pu[a], pv[b]) > 4) continue;
                        Vector2 r = pu[a + 1] - pu[a], q = pv[b + 1] - pv[b]; float den = r.X * q.Y - r.Y * q.X; if (MathF.Abs(den) < 1e-6f) continue;
                        var w = pv[b] - pu[a]; float t = (w.X * q.Y - w.Y * q.X) / den, v = (w.X * r.Y - w.Y * r.X) / den; if (t is >= 0 and <= 1 && v is >= 0 and <= 1) hit = ((a + t) * Step, (b + v) * Step);
                    }
                bool across = !ti && !tj && arms[i].Hand != arms[j].Hand; float turn, from, to;
                if (hit is { } h)
                {
                    turn = Angle(DirIn(i, h.U), DirOut(j, h.V)); float th = MathF.Abs(turn), want = MathF.Max(4, Round * MathF.Tan(MathF.Min(th, 2.8f) / 2)), ci = MathF.Max(Stub, Corner(i, j)), cj = MathF.Max(Stub, Corner(j, i));
                    float a = MathF.Min(want, h.U - ci), b = MathF.Min(want, h.V - cj); (a, b) = (MathF.Min(a, 2 * b), MathF.Min(b, 2 * a)); (from, to) = (h.U - a, h.V - b);
                    if (th * 180 / MathF.PI > MostTurn) continue; if (across && th < Straight * MathF.PI / 180 || a < 0.5f || b < 0.5f) hit = null;
                }
                else { turn = Angle(DirIn(i, Reach(i) / 2), DirOut(j, Reach(j) / 2)); from = to = 0; }
                if (hit is null)
                {
                    // von Mündung zu Mündung; zu einer Straße auf derselben Seite, deren Spur die eigene nicht schneidet, von Ecke zu Ecke
                    float Mouth(int k) => MathF.Max(Stub, arms[k] == s.A || arms[k] == s.B ? Corner(k, k == i ? j : i) : arms[k].A - arms[k].Mouth.D); (from, to) = across ? (Mouth(i), Mouth(j)) : (MathF.Max(Stub, Corner(i, j)), MathF.Max(Stub, Corner(j, i))); turn = Angle(DirIn(i, from), DirOut(j, to)); if (MathF.Abs(turn) * 180 / MathF.PI > MostTurn) continue;
                }
                bool two = MathF.Abs(turn) >= 1.75f; int ni = Pieces(i, Stub, from), nj = Pieces(j, to, Stub); while (ni + nj + (two ? 2 : 1) > Most) if (ni > nj) ni--; else nj--;
                Along(l, i, Stub, from, true, ni); if (ni == 0) from = Stub; if (nj == 0) to = Stub; Vector2 pa = In(i, from), da = DirIn(i, from), pb = Out(j, to), db = DirOut(j, to); var back = new List<(Vector2, Vector2, Vector2, Vector2)>(); Along(back, j, to, Stub, false, nj);
                if (!two) l.Add((pa, da, pb, db));
                else { var (c, dc) = Middle(pa, da, pb, db); l.Add((pa, da, c, dc)); l.Add((c, dc, pb, db)); }
                l.AddRange(back); res.Add(new(i, j, turn, l));
            }
        return res;
    }

    /// <summary>Mitte eines Bogens von mehr als 100°.</summary>
    static (Vector2 P, Vector2 D) Middle(Vector2 a, Vector2 da, Vector2 b, Vector2 db)
    {
        float turn = MathF.Abs(Angle(da, db)), h = Vector2.Distance(a, b) / (2 * MathF.Max(0.15f, MathF.Sin(turn / 2))) * 4 / 3 * MathF.Tan(turn / 4); Vector2 p = a + da * h, q = b - db * h;
        return ((a + 3 * p + 3 * q + b) / 8, Vector2.Normalize(b + q - p - a));
    }

    /// <summary>Spuren, Kreuzungspunkte, Navi-Netz und Kartenpunkte in die Beschreibung schreiben (Knoten stehen schon darin).</summary>
    internal static void Write(PrefabDescriptor ppd, OwnShape s, Func<Vector2, Vector3> local)
    {
        var arms = s.Nodes; int n = arms.Count; var curves = ppd.NavCurves; var ways = Ways(s);
        static Quaternion Q(Vector2 d) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-d.X, -d.Y));
        int Add(Vector2 a, Vector2 da, Vector2 b, Vector2 db, int ends, int starts, int nav, BlinkerType blink, int prio)
        {
            curves.Add(new NavCurve { Name = $"o2_{curves.Count}", LeadsToNodes = ((byte)ends, 1, (byte)starts, 1), StartPosition = local(a), EndPosition = local(b), StartRotation = Q(da), EndRotation = Q(db), Length = OwnTees.Bend(a, da, b, db), SemaphoreId = -1,
                NavNodeIndex = (uint)nav, AllowedVehicles = AllowedVehicles.AllVehicles, Blinker = blink, PriorityModifier = (TruckLib.Nibble)(byte)prio });
            return curves.Count - 1;
        }
        void Join(int a, int b) { curves[a].NextLines.Add(b); curves[b].PreviousLines.Add(a); }
        int[] input = [.. Enumerable.Repeat(-1, n)], output = [.. Enumerable.Repeat(-1, n)]; bool plain = arms.All(b => b.K.Gravel);
        for (int k = 0; k < n; k++)
        {
            Vector2 p = NodePos(s, k), d = Inward(s, k); float lane = arms[k].K.Lane; Vector2 i0 = p - Left(d) * lane, o0 = p + Left(d) * lane;
            if (ways.Where(w => w.I == k).ToList() is { Count: > 0 } go) { ppd.Nodes[k].InputLines[0] = input[k] = Add(i0, d, go[0].Parts[0].A, go[0].Parts[0].Da, go.Sum(w => 1 << w.J), 1 << k, n + k, BlinkerType.NoBlinker, 0); }
            if (ways.Where(w => w.J == k).ToList() is { Count: > 0 } come) { ppd.Nodes[k].OutputLines[0] = output[k] = Add(come[0].Parts[^1].B, come[0].Parts[^1].Db, o0, -d, 1 << k, come.Sum(w => 1 << w.I), k, BlinkerType.NoBlinker, 0); }
        }
        var chains = new List<(int I, int J, List<int> C)>();
        foreach (var w in ways)
        {
            bool ti = arms[w.I] == s.A || arms[w.I] == s.B, tj = arms[w.J] == s.A || arms[w.J] == s.B; bool right = w.Turn > 0, across = !ti && !tj && arms[w.I].Hand != arms[w.J].Hand;
            int prio = plain || ti && tj ? 12 : ti ? right ? 11 : 10 : across ? 6 : right ? 5 : 4; var blink = ti && tj || MathF.Abs(w.Turn) < 0.17f ? BlinkerType.NoBlinker : right ? BlinkerType.RightBlinker : BlinkerType.LeftBlinker;
            var c = w.Parts.Select(q => Add(q.A, q.Da, q.B, q.Db, 1 << w.J, 1 << w.I, w.J, blink, prio)).ToList(); Join(input[w.I], c[0]); for (int k = 1; k < c.Count; k++) Join(c[k - 1], c[k]); Join(c[^1], output[w.J]); chains.Add((w.I, w.J, c));
        }
        // Punkte, an denen sich Wege teilen, treffen oder kreuzen
        void Meet(IEnumerable<(int C, float At)> l, int kind) { bool first = true; foreach (var (c, at) in l) { ppd.Intersections.Add(OwnTees.Cross(c, at, 6, first ? 0x20u | (uint)kind : 0u)); first = false; } }
        foreach (var g in chains.GroupBy(x => x.I).Where(g => g.Count() > 1)) Meet(g.Select(x => (x.C[0], 0f)), 0x10000);
        foreach (var g in chains.GroupBy(x => x.J).Where(g => g.Count() > 1)) Meet(g.Select(x => (x.C[^1], curves[x.C[^1]].Length)), 0x20000);
        var pts = curves.Select(OwnTees.Points).ToList(); var box = pts.Select(l => (Lo: l.Select(q => q.P).Aggregate(Vector3.Min) - new Vector3(0.6f), Hi: l.Select(q => q.P).Aggregate(Vector3.Max))).ToList();
        bool Apart(int a, int b) => box[a].Lo.X > box[b].Hi.X || box[a].Lo.Z > box[b].Hi.Z || box[b].Lo.X > box[a].Hi.X || box[b].Lo.Z > box[a].Hi.Z;
        for (int x = 0; x < chains.Count; x++) for (int z = x + 1; z < chains.Count; z++)
            {
                if (chains[x].I == chains[z].I || chains[x].J == chains[z].J) continue; float best = 0.6f; (int, float, int, float)? hit = null;
                foreach (int a in chains[x].C) foreach (int b in chains[z].C) if (!Apart(a, b)) foreach (var (pa, sa) in pts[a]) foreach (var (pb, sb) in pts[b]) if (Vector3.Distance(pa, pb) is var dd && dd < best) (best, hit) = (dd, (a, sa, b, sb));
                if (hit is { } w) Meet([(w.Item1, w.Item2), (w.Item3, w.Item4)], 0);
            }
        // Netz: ein Knoten je Arm und einer je Einfahrt
        for (int k = 0; k < n; k++) { var nn = new NavNode { Type = NavNodeType.PhysicalNode, Index = (ushort)k }; if (input[k] >= 0) nn.Connections.Add(OwnTees.Link(n + k, curves[input[k]].Length, input[k])); ppd.NavNodes.Add(nn); }
        for (int k = 0; k < n; k++)
        {
            var nn = new NavNode { Type = NavNodeType.AiNode, Index = (ushort)Math.Max(input[k], 0) };
            foreach (var (_, j, c) in chains.Where(x => x.I == k)) nn.Connections.Add(OwnTees.Link(j, c.Sum(q => curves[q].Length) + curves[output[j]].Length, [.. c, output[j]]));
            ppd.NavNodes.Add(nn);
        }
        // Übersichtskarte: Mitte mit allen Armen
        for (int k = 0; k < n; k++) ppd.MapPoints.Add(OwnTees.Point(local(NodePos(s, k)), 0x300u | 1u << k, 0, n)); ppd.MapPoints.Add(OwnTees.Point(local(s.M.At(s.Mid)), 0x200u | (1u << n) - 1, 254, [.. Enumerable.Range(0, n)]));
    }

    internal static Vector2 NodePos(OwnShape s, int k) => s.Nodes[k] == s.A ? s.M.At(s.SA) : s.Nodes[k] == s.B ? s.M.At(s.SB) : s.Nodes[k].Line.At(s.Nodes[k].A);
    internal static Vector2 Inward(OwnShape s, int k) => s.Nodes[k] == s.A ? s.M.Dir(s.SA) : s.Nodes[k] == s.B ? -s.M.Dir(s.SB) : -s.Nodes[k].Line.Dir(s.Nodes[k].A);
}
