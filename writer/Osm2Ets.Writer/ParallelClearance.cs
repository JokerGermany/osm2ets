// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Nebenstraßen, die dicht neben einer anderen Straße herlaufen (in OSM oft nur wenige Meter Abstand, im Spiel
/// sind die Modelle breiter), in größerem Bogen führen (<see cref="Bend"/>), bis zwischen den Fahrbahnrändern
/// (Reichweite des Modells, <see cref="Reach"/>) <see cref="Gap"/> m frei sind – mit 1 m berührten sich im Spiel noch die Ränder.
/// Gilt für alle Rollen (auch Sichtstücke): auf höheren Stufen werden sie befahrbar.
/// Verschoben wird die Straße der niedrigeren Klasse (bei gleicher Klasse keine), nur wo beide fast parallel laufen
/// (≤ <see cref="MaxAngleDeg"/>°) und auf gleicher Höhe liegen (≤ <see cref="MaxDy"/> m); Brücken, Tunnel und Gleise bleiben.
/// Zu den Enden der Straße hin klingt die Verschiebung über <see cref="Fade"/> m aus – dort hängen Kreuzungen und
/// Prefabs. Höchstens <see cref="MaxShift"/> m. Aus: OSM2ETS_NO_PARALLEL=1.
/// </summary>
public static class ParallelClearance
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARALLEL") != "1";
    public const float Gap = 5f, MaxAngleDeg = 30f, MaxDy = 3f, Fade = 20f, MaxShift = 15f;
    /// <summary>Grünstreifen neben einem Kreisverkehr mindestens (m).</summary>
    public const float RingGap = 2f;

    /// <summary>Ein Kreisverkehr bleibt immer rund: die anderen Straßen weichen ihm aus.</summary>
    static int Rank(RunEntry x) => x.Roundabout == true ? 10 : Rank(x.Highway);
    static int Rank(string hw) => hw switch
    {
        "motorway" or "trunk" => 9,
        "motorway_link" or "trunk_link" => 8,
        "primary" or "primary_link" => 7,
        "secondary" or "secondary_link" => 6,
        "tertiary" or "tertiary_link" => 5,
        "unclassified" or "residential" or "living_street" or "road" => 4,
        "service" => 3,
        "track" => 2,
        _ => 1,
    };

    /// <summary>Verschieben vor der Kreuzungsplanung (Breiten aus der Zuordnung). Je Straße: Linie auf ≤
    /// <see cref="Step"/> m verdichten; jeder Punkt, der einer fast parallelen Straße höherer Klasse auf gleicher
    /// Höhe zu nahe ist, bekommt als Ziel ihren nächsten Punkt plus Normalenabstand (beide halben Breiten +
    /// <see cref="Gap"/>) auf seiner Seite – so entsteht eine Parallelkurve, also ein größerer Bogen. Außerhalb der
    /// engen Stelle klingt die Verschiebung über <see cref="Fade"/> m Bogenlänge linear aus, ebenso zu den
    /// Straßenenden hin (Kreuzungen, Prefabs). Liegen auf beiden Seiten zu nahe Straßen, bleibt der Punkt.
    /// Rückgabe: (verschobene Straßen, eingeklemmte Meter).</summary>
    /// <param name="edges">Linker und rechter Modellrand neben der Straßenlinie (m); neben einem Kreisverkehr zählen sie statt der breiteren Seite.</param>
    public static (int Moved, double Squeezed) Bend(List<RoadEntry> roads, Func<RunEntry, float> halfWidth, Func<RunEntry, (float Left, float Right)>? edges = null)
    {
        if (!Enabled) return (0, 0);
        var segs = new List<(RoadEntry R, Vector2 A, Vector2 B, float Y, float Half, int Rank, RunEntry Run)>();
        foreach (var r in roads)
            foreach (var run in r.Runs)
            {
                if (run.Bridge || run.Tunnel) continue;
                for (int k = run.From; k < run.To; k++)
                    segs.Add((r, P(r.Points[k]), P(r.Points[k + 1]), (float)r.Points[k][1], halfWidth(run), Rank(run), run));
            }
        const float cell = 50f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < segs.Count; i++)
        {
            var sg = segs[i];
            for (int x = (int)MathF.Floor((MathF.Min(sg.A.X, sg.B.X) - 25) / cell); x <= (int)MathF.Floor((MathF.Max(sg.A.X, sg.B.X) + 25) / cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(sg.A.Y, sg.B.Y) - 25) / cell); z <= (int)MathF.Floor((MathF.Max(sg.A.Y, sg.B.Y) + 25) / cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(i);
        }
        float cosMax = MathF.Cos(MaxAngleDeg * MathF.PI / 180);
        int moved = 0; double squeezed = 0;
        // Ziel für Punkt p (Richtung dir, Hälfte half, Klasse rank, Höhe y); null = frei, NaN = eingeklemmt
        Vector2? Target(RoadEntry r, Vector2 p, Vector2 dir, float half, int rank, float y, RunEntry run)
        {
            if (!grid.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell)), out var cand)) return null;
            Vector2? best = null; float bestNeed = 0; Vector2 side = Vector2.Zero; bool both = false;
            foreach (int j in cand)
            {
                var o = segs[j];
                if (o.R == r || o.Rank <= rank || MathF.Abs(o.Y - y) > MaxDy) continue;
                var ab = o.B - o.A; float l2 = ab.LengthSquared();
                if (l2 < 1e-4f || MathF.Abs(Vector2.Dot(Vector2.Normalize(ab), dir)) < cosMax) continue;
                // nur seitlich daneben, nicht vor/hinter dem Stück (sonst schob die Fortsetzung am Knoten längs weg)
                float t = Vector2.Dot(p - o.A, ab) / l2;
                if (t < 0 || t > 1) continue;
                var q = o.A + ab * t;
                float d = Vector2.Distance(p, q), want = half + o.Half + Gap;
                if (edges is not null && o.Run.Roundabout == true)
                {
                    // dicht am Kreisverkehr vorbei: mit den Rändern, die einander zugewandt sind, sonst holte die Straße zu weit aus
                    static float Side(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;      // > 0: v rechts von u
                    var (ol, or) = edges(o.Run); var (rl, rr) = edges(run);
                    want = (Side(ab, p - q) > 0 ? or : ol) + (Side(dir, q - p) > 0 ? rr : rl) + RingGap;
                }
                if (d >= want || d < 0.05f) continue;
                if (OneWayForks.Together(r, o.R, p)) continue;        // laufen an der Gabel auseinander
                var away = (p - q) / d;
                if (side != Vector2.Zero && Vector2.Dot(side, away) < 0) both = true;
                side = away;
                if (want - d > bestNeed) { bestNeed = want - d; best = q + away * want; }
            }
            return both ? new Vector2(float.NaN) : best;
        }
        // einfache Knoten: genau zwei Enden befahrbarer Straßen (Feld-/Fußwege zählen nicht, sie werden später
        // gekürzt) und kein Prefab – dort läuft die Verschiebung durch, statt zum Ende hin auszuklingen
        var ends = new Dictionary<long, List<(RoadEntry R, bool AtStart)>>();
        foreach (var r in roads)
            foreach (var st in new[] { true, false })
                if ((st ? r.Start : r.End) is { Kind: "node", OsmNode: long id })
                    (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add((r, st));
        bool Minor(RoadEntry r, bool st) => Rank((st ? r.Runs[0] : r.Runs[^1]).Highway) <= 2;
        var joints = ends.Where(kv => kv.Value.Count(e => !Minor(e.R, e.AtStart)) == 2
                                      && kv.Value.All(e => !e.R.Runs.Any(x => x.Bridge || x.Tunnel)))
                         .ToDictionary(kv => kv.Key, kv => kv.Value);
        bool FreeEnd(RoadEntry r, bool st) => (st ? r.Start : r.End) is { Kind: "node", OsmNode: long id } && joints.ContainsKey(id)
                                               && !Minor(r, st);
        bool DanglingNear(RoadEntry r, bool st)
        {
            var e = st ? r.Start : r.End;
            if (e is { Kind: "node", OsmNode: long id } && ends.TryGetValue(id, out var l) && l.Count > 1) return false;
            var p = P(st ? r.Points[0] : r.Points[^1]);
            var run = st ? r.Runs[0] : r.Runs[^1];
            if (!grid.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell)), out var cand)) return false;
            foreach (int j in cand)
            {
                var o = segs[j];
                if (o.R == r || o.Rank <= Rank(run)) continue;
                var ab = o.B - o.A; float l2 = ab.LengthSquared();
                if (l2 < 1e-4f) continue;
                var q = o.A + ab * Math.Clamp(Vector2.Dot(p - o.A, ab) / l2, 0, 1);
                if (Vector2.Distance(p, q) < halfWidth(run) + o.Half + Gap + Fade) return true;
            }
            return false;
        }
        var jobs = new Dictionary<RoadEntry, Job>();
        Job Prepare(RoadEntry r)
        {
            var pts = new List<double[]> { r.Points[0] };
            var map = new int[r.Points.Count];
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var a = r.Points[k]; var b = r.Points[k + 1];
                int m = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(P(a), P(b)) / Step));
                for (int j = 1; j < m; j++)
                {
                    double t = j / (double)m;
                    pts.Add([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]);
                }
                map[k + 1] = pts.Count;
                pts.Add(b);
            }
            int n = pts.Count;
            var arc = new float[n];
            for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(P(pts[i - 1]), P(pts[i]));
            return new Job(pts, map, arc, new Vector2[n]);
        }
        foreach (var r in roads)
        {
            // ein Gleis läuft auf seiner Linie weiter, auch dicht neben einem Weg
            if (r.Points.Count < 2 || MapWriter.IsRail(r) || r.Runs.Any(x => x.Bridge || x.Tunnel)) continue;
            var job = Prepare(r);
            var (pts, map, arc, shift) = job;
            int n = pts.Count;
            int[] oldOf = new int[n];
            for (int k = 0, i = 0; i < n; i++) { while (k + 1 < map.Length && map[k + 1] <= i) k++; oldOf[i] = Math.Min(k, r.Points.Count - 2); }
            var raw = new Vector2?[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                var run = r.Runs.FirstOrDefault(x => oldOf[i] >= x.From && oldOf[i] < x.To) ?? r.Runs[^1];
                var d0 = P(pts[Math.Min(i + 1, n - 1)]) - P(pts[Math.Max(i - 1, 0)]);
                if (d0.LengthSquared() < 1e-6f) continue;
                var tg = Target(r, P(pts[i]), Vector2.Normalize(d0), halfWidth(run), Rank(run), (float)pts[i][1], run);
                if (tg is { } v && float.IsNaN(v.X)) { squeezed += i > 0 ? arc[i] - arc[i - 1] : 0; continue; }
                if (tg is { } w) { raw[i] = w - P(pts[i]); any = true; }
            }
            if (!any) continue;
            // Stichweg, der frei an einer Straße höherer Klasse endet (gekürzt am Fahrbahnrand): nicht verbiegen,
            // sonst lag sein Ende nach dem Kürzen wieder über dem Seitenstreifen
            if (DanglingNear(r, true) || DanglingNear(r, false)) continue;
            bool freeS = FreeEnd(r, true), freeE = FreeEnd(r, false);
            // ausklingen: je Punkt die größte über Fade linear abgeschwächte Verschiebung eines engen Punkts
            for (int i = 0; i < n; i++)
            {
                Vector2 best = Vector2.Zero;
                for (int j = 0; j < n; j++)
                {
                    if (raw[j] is not { } v) continue;
                    float f = 1 - MathF.Abs(arc[i] - arc[j]) / Fade;
                    if (f > 0 && (v * f).LengthSquared() > best.LengthSquared()) best = v * f;
                }
                float endFade = MathF.Min(1, MathF.Min(freeS ? Fade : arc[i], freeE ? Fade : arc[^1] - arc[i]) / Fade);
                shift[i] = best * endFade;
                if (shift[i].Length() > MaxShift) shift[i] = Vector2.Normalize(shift[i]) * MaxShift;
            }
            jobs[r] = job;
        }
        // an einfachen Knoten: gemeinsame Verschiebung (Mittel beider Enden), über Fade m in beide Straßen
        // eingeblendet; Feld-/Fußwege, die dort enden, wandern mit
        foreach (var (_, list) in joints)
        {
            var main = list.Where(e => !Minor(e.R, e.AtStart)).ToList();
            if (!main.Any(e => jobs.ContainsKey(e.R))) continue;
            Vector2 End(RoadEntry r, bool st) => jobs.TryGetValue(r, out var j) ? j.Shift[st ? 0 : ^1] : Vector2.Zero;
            var J = (End(main[0].R, main[0].AtStart) + End(main[1].R, main[1].AtStart)) / 2;
            foreach (var (r, st) in list)
            {
                if (r.Points.Count < 2 || r.Runs.Any(x => x.Bridge || x.Tunnel)) continue;
                if (!jobs.ContainsKey(r) && (DanglingNear(r, true) || DanglingNear(r, false))) continue;
                if (!jobs.TryGetValue(r, out var job)) jobs[r] = job = Prepare(r);
                var c = J - job.Shift[st ? 0 : ^1];
                for (int i = 0; i < job.Shift.Length; i++)
                {
                    float d = st ? job.Arc[i] : job.Arc[^1] - job.Arc[i];
                    job.Shift[i] += c * MathF.Max(0, 1 - d / Fade);
                }
            }
        }
        foreach (var (r, (pts, map, _, shift)) in jobs)
        {
            if (shift.All(v => v.LengthSquared() < 1e-6f)) continue;
            for (int i = 0; i < pts.Count; i++)
            {
                pts[i] = (double[])pts[i].Clone();
                pts[i][0] += shift[i].X; pts[i][2] += shift[i].Y;
            }
            // Abschnitte auf die neuen Indizes
            foreach (var run in r.Runs) { run.From = map[run.From]; run.To = map[run.To]; }
            r.Points = pts;
            moved++;
        }
        return (moved, squeezed);
    }

    public const float Step = 4f;

    private sealed record Job(List<double[]> Pts, int[] Map, float[] Arc, Vector2[] Shift);

    /// <summary>Wie weit das Modell höchstens seitlich von der OSM-Linie reicht (beide Seiten gleich angenommen):
    /// breitere Seite ab Linie plus Versatz und Modellmitte. Mit der halben Breite allein lag z. B. die
    /// Autobahnrampe (ger2: Versatz 2,2 m, Modellmitte −1,5 m) noch am Wirtschaftsweg an.</summary>
    public static float Reach(ResolvedStyle st) =>
        MathF.Max(st.EdgeLeft, st.Width - st.EdgeLeft) + MathF.Abs(st.Offset) + MathF.Abs(st.ModelCenter);

    static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
}
