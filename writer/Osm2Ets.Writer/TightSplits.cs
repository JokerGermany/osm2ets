// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Zu enge Gabelungen: Eine Zweirichtungsstraße teilt sich an einem Knoten in zwei Einbahnstraßen (Hin und
/// Rück), die in OSM noch ein Stück dicht nebeneinander laufen (z. B. die Rampe am Bindlacher Berg). Im Spiel
/// überlagern sich dort beide Modelle und das Gabel-Prefab. Der Teilungspunkt wandert deshalb dorthin, wo die
/// beiden Linien so weit auseinander liegen, dass ihre Modelle (Reichweite je Seite, <see cref="ParallelClearance.Reach"/>)
/// plus <see cref="Gap"/> m nebeneinander passen (höchstens <see cref="MaxShift"/> m); bis dahin läuft die
/// Zweirichtungsstraße auf der Mittellinie weiter. Die Verlängerung beginnt am tatsächlichen Ende der
/// Zweirichtungsstraße und in ihrer Richtung und geht über <see cref="Blend"/> m in einem Bogen (Hermite) in die
/// Mittellinie über – nach der Mittenverschiebung (<see cref="LaneCentering"/>) liegen die drei Enden nicht mehr
/// auf einem Punkt, sonst entstand dort ein seitlicher Versatz von 1–2 m (Schlenker). Die letzten
/// <see cref="EndStraight"/> m laufen gerade in Richtung der Winkelhalbierenden der beiden Einbahnstraßen: Das
/// Gabel-Prefab bekommt einen geraden Einlauf, sonst knickte die Straße 8 m dahinter um bis zu 20° ab.
/// Aus: OSM2ETS_NO_TIGHTSPLIT=1.
/// </summary>
public static class TightSplits
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_TIGHTSPLIT") != "1";
    public const float Gap = 1f, MaxShift = 200f, Step = 2f, MaxAngleDeg = 35f, Blend = 30f, EndStraight = 16f, MaxStartDeg = 45f;

    public static int Apply(List<RoadEntry> roads, Func<RunEntry, float> reach, List<string> warnings)
    {
        if (!Enabled) return 0;
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
        {
            if (r.Start?.Kind == "node" && r.Start.OsmNode is long a) (ends.TryGetValue(a, out var l) ? l : ends[a] = []).Add((r, true));
            if (r.End?.Kind == "node" && r.End.OsmNode is long b) (ends.TryGetValue(b, out var l2) ? l2 : ends[b] = []).Add((r, false));
        }
        int n = 0;
        foreach (var (node, list) in ends)
        {
            if (list.Count != 3 || TwinMerge.Splits.Contains(node)) continue;      // dort liegt die Teilung schon fest
            var two = list.Where(e => !(e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).Oneway).ToList();
            var one = list.Where(e => (e.AtStart ? e.R.Runs[0] : e.R.Runs[^1]).Oneway).ToList();
            if (two.Count != 1 || one.Count != 2) continue;
            var outE = one.FirstOrDefault(e => e.AtStart); var inE = one.FirstOrDefault(e => !e.AtStart);
            if (outE.R is null || inE.R is null || outE.R == inE.R) continue;
            var A = outE.R; var B = inE.R;
            if (A.Runs[0].Bridge || A.Runs[0].Tunnel || B.Runs[^1].Bridge || B.Runs[^1].Tunnel) continue;
            // A ab Knoten, B rückwärts ab Knoten
            var pa = A.Points.Select(P3).ToList();
            var pb = Enumerable.Reverse(B.Points).Select(P3).ToList();
            var da = pa[1] - pa[0]; var db = pb[1] - pb[0];
            if (Vector2.Dot(Vector2.Normalize(new Vector2(da.X, da.Z)), Vector2.Normalize(new Vector2(db.X, db.Z))) < MathF.Cos(MaxAngleDeg * MathF.PI / 180)) continue;
            float need = reach(A.Runs[0]) + reach(B.Runs[^1]) + Gap;
            float la = Length(pa), lb = Length(pb), lim = MathF.Min(MaxShift, MathF.Min(la, lb) - 15);
            float sStar = -1;
            for (float s = 0; s <= lim; s += Step)
                if (Distance2(At(pa, s), At(pb, s)) >= need) { sStar = s; break; }
            if (sStar < 5) continue;      // passt schon (oder nie bis zur Grenze)
            // Zweirichtungsstraße bis s* verlängern: vom Ende von T in seiner Richtung (Hermite-Bogen, Blend m) auf
            // die Mittellinie, auf ihr weiter und die letzten EndStraight m gerade in Richtung der Winkelhalbierenden
            // von A und B bei s* (dort sitzt das Gabel-Prefab; sein gerader Einlauf passt dann ohne Knick)
            var T = two[0];
            var tp = T.R.Points;
            var tEnd = P3(T.AtStart ? tp[0] : tp[^1]);
            var tBack = tEnd;
            for (int k = 1; k < tp.Count && Distance2(tBack, tEnd) < 5; k++) tBack = P3(T.AtStart ? tp[k] : tp[^(k + 1)]);
            Vector3 Mid(float s) => (At(pa, s) + At(pb, s)) / 2;
            Vector2 Flat(Vector3 v) => new(v.X, v.Z);
            Vector2 MidDir(float s) => Unit(Flat(Mid(MathF.Min(s + Step / 2, sStar))) - Flat(Mid(MathF.Max(s - Step / 2, 0))));
            var bis = Unit(Unit(Flat(At(pa, sStar)) - Flat(At(pa, sStar - Step))) + Unit(Flat(At(pb, sStar)) - Flat(At(pb, sStar - Step))));
            if (bis == Vector2.Zero) bis = MidDir(sStar);
            var m2 = Flat(Mid(sStar));
            float le = MathF.Min(EndStraight, sStar / 3), sE = sStar - le;           // ab sE gerade
            var p0 = Flat(tEnd);
            var d0 = Unit(p0 - Flat(tBack));
            bool smooth = d0 != Vector2.Zero && Vector2.Dot(d0, MidDir(0)) >= MathF.Cos(MaxStartDeg * MathF.PI / 180);
            var off = p0 - Flat(Mid(0));
            float sA = Blend, sB = sE - Blend;                                       // Mittellinie zwischen sA und sB
            bool single = sB <= sA;
            var mid = new List<Vector3>();
            for (float s = Step; s <= sStar + 0.01f; s += Step)
            {
                var c = Mid(s);
                Vector2 q;
                if (s >= sE) q = m2 - bis * (sStar - s);
                else if (single)
                    q = smooth ? Hermite(p0, d0, m2 - bis * le, bis, s / sE)
                               : Hermite(Flat(Mid(0)) + off, MidDir(0), m2 - bis * le, bis, s / sE) ;
                else if (s < sA)
                    q = smooth ? Hermite(p0, d0, Flat(Mid(sA)), MidDir(sA), s / sA)
                               : Flat(c) + off * (1 - Smooth(s / sA));
                else if (s <= sB) q = Flat(c);
                else q = Hermite(Flat(Mid(sB)), MidDir(sB), m2 - bis * le, bis, (s - sB) / (sE - sB));
                float w = Smooth(MathF.Min(1, s / MathF.Max(Blend, Step)));
                mid.Add(new Vector3(q.X, tEnd.Y + (c.Y - tEnd.Y) * w, q.Y));
            }
            var add = mid.Select(v => new double[] { v.X, v.Y, v.Z }).ToList();
            if (T.AtStart)
            {
                add.Reverse();
                T.R.Points.InsertRange(0, add);
                foreach (var run in T.R.Runs) { if (run != T.R.Runs[0]) run.From += add.Count; run.To += add.Count; }
            }
            else
            {
                T.R.Points.AddRange(add);
                T.R.Runs[^1].To += add.Count;
            }
            var m = mid[^1];
            Cut(A, true, sStar, m);
            Cut(B, false, sStar, m);
            warnings.Add($"Info: Knoten {node}: Gabelung {A.Id}/{B.Id} zu eng – Teilung {sStar:0} m weiter, {T.R.Id} verlängert");
            n++;
        }
        return n;
    }

    /// <summary>Straße am Knotenende um s kürzen, das neue Ende liegt auf m (der Mittellinie).</summary>
    static void Cut(RoadEntry r, bool atStart, float s, Vector3 m)
    {
        var pts = atStart ? r.Points : Enumerable.Reverse(r.Points).ToList();
        float acc = 0; int k = 0;
        while (k + 1 < pts.Count && acc + Vector3.Distance(P3(pts[k]), P3(pts[k + 1])) <= s) { acc += Vector3.Distance(P3(pts[k]), P3(pts[k + 1])); k++; }
        // Punkte 0..k entfallen (k ≥ 0), neuer erster Punkt m, nächster Punkt bleibt pts[k+1]
        var keep = pts.Skip(k + 1).ToList();
        keep.Insert(0, [m.X, m.Y, m.Z]);
        int removed = pts.Count - keep.Count;       // Indexverschiebung
        if (atStart)
        {
            r.Points = keep;
            foreach (var run in r.Runs) { run.From = Math.Max(0, run.From - removed); run.To -= removed; }
        }
        else
        {
            keep.Reverse();
            r.Points = keep;
            int last = keep.Count - 1;
            foreach (var run in r.Runs) { run.To = Math.Min(run.To, last); }
        }
        r.Runs.RemoveAll(x => x.To <= x.From);
        if (atStart) r.Runs[0].From = 0; else r.Runs[^1].To = r.Points.Count - 1;
    }

    static Vector3 P3(double[] p) => new((float)p[0], (float)p[1], (float)p[2]);
    static Vector2 Unit(Vector2 v) => v.LengthSquared() > 1e-8f ? Vector2.Normalize(v) : Vector2.Zero;
    static float Smooth(float u) => u * u * (3 - 2 * u);

    /// <summary>Kubischer Hermite-Bogen von a (Richtung ta) nach b (Richtung tb), Tangentenlänge = Sehne.</summary>
    static Vector2 Hermite(Vector2 a, Vector2 ta, Vector2 b, Vector2 tb, float u)
    {
        float c = Vector2.Distance(a, b), u2 = u * u, u3 = u2 * u;
        return (2 * u3 - 3 * u2 + 1) * a + (u3 - 2 * u2 + u) * c * ta + (-2 * u3 + 3 * u2) * b + (u3 - u2) * c * tb;
    }
    static float Length(List<Vector3> p) { float l = 0; for (int i = 1; i < p.Count; i++) l += Vector3.Distance(p[i - 1], p[i]); return l; }
    static Vector3 At(List<Vector3> p, float s)
    {
        for (int i = 1; i < p.Count; i++)
        {
            float d = Vector3.Distance(p[i - 1], p[i]);
            if (s <= d) return Vector3.Lerp(p[i - 1], p[i], d > 0 ? s / d : 0);
            s -= d;
        }
        return p[^1];
    }
    static float Distance2(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
