// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Durchfahrtshöhe unter Brücken: maxheight der unteren Straße, ohne Angabe <see cref="Min"/>. osm2ets legt die
/// untere Straße schon entsprechend tief. Hier ändern sich die Höhen aber noch einmal – waagrechte Kreuzungs-Prefabs, ein Bogen
/// zwischen zwei Prefabs, verteilte Steilstücke –, und die Straße unter der Brücke kam wieder hoch (A 70 bei Kulmbach: 2,8 m).
/// Dieser Durchgang rechnet beide Straßen als die Kurve, die das Spiel durch ihre Punkte legt, misst unter dem ganzen Brückenkörper
/// auf ganzer Fahrbahnbreite und senkt innere Punkte der unteren Straße, bis es passt. Brücken, Prefabs und Straßenenden bleiben.
/// Nicht für Fuß- und Radwege: Dort fährt niemand durch. Aus: OSM2ETS_NO_HEADROOM=1.
/// </summary>
internal static class Headroom
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_HEADROOM") != "1";
    /// <summary>Lichte Höhe ohne maxheight (m).</summary>
    public const float Min = 4.5f;
    /// <summary>Darüber hinaus gesenkt (m): Rundung, Knoten auf ganze Zentimeter.</summary>
    public const float Reserve = 0.05f;
    /// <summary>Näher (m) ist keine andere Ebene, sondern dieselbe Straße daneben.</summary>
    public const float Level = 2.2f;
    /// <summary>So nah (m) an einem vorhandenen Punkt kommt kein neuer dazu.</summary>
    const float Near = 3f;
    /// <summary>Freie Enden so nah (m) am Rand der gesenkten Straße gehen mit; auf der eigenen Straße läuft das über Fade m aus.</summary>
    const float Beside = 2f, Fade = 15f;

    /// <summary>Brücke mit Körper: halbe Breite und Unterkante unter der Fahrbahn (m).</summary>
    public sealed record Deck(RoadEntry Road, RunEntry Run, float Half, float Depth);
    /// <param name="Low">Stellen, an denen Prefabs oder Straßenenden mehr nicht zulassen: Ort, lichte Höhe, verlangte Höhe.</param>
    public sealed record Result(int Roads, float Most, List<(Vector3 At, float Clear, float Want)> Low);

    readonly record struct Sample(float S, Vector3 P, Vector2 Dir, int Seg, float T);

    static Vector3 V(double[] p) => MapWriter.ToVector(p);
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
    internal static bool Foot(RunEntry x) => x.Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian" or "steps";

    /// <summary>Straße als Kurve wie im Spiel, etwa jeden Meter: An inneren Punkten zeigt sie in die Mitte der beiden Stücke, an
    /// Prefabs waagrecht, sonst entlang des ersten bzw. letzten Stücks.</summary>
    static List<Sample> Curve(RoadEntry r, int from, int to)
    {
        var p = r.Points.Select(V).ToList(); int n = p.Count;
        Vector3 D(int i) => Vector3.Normalize(p[i + 1] - p[i]);
        Vector3 T(int i)
        {
            if (i > 0 && i < n - 1) return Vector3.Normalize(D(i - 1) + D(i));
            var d = i == 0 ? D(0) : D(n - 2);
            return (i == 0 ? r.Start : r.End)?.Kind == "prefab" ? Vector3.Normalize(d with { Y = 0 }) : d;
        }
        var res = new List<Sample>(); float s = 0;
        for (int i = from; i < to; i++)
        {
            Vector3 a = p[i], b = p[i + 1]; float len = Vector3.Distance(a, b); var t0 = T(i) * len; var t1 = T(i + 1) * len;
            int m = Math.Max(1, (int)MathF.Ceiling(len));
            for (int k = i == from ? 0 : 1; k <= m; k++)
            {
                float t = k / (float)m, t2 = t * t, t3 = t2 * t;
                var q = (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * t0 + (-2 * t3 + 3 * t2) * b + (t3 - t2) * t1;
                var d = Flat((6 * t2 - 6 * t) * (a - b) + (3 * t2 - 4 * t + 1) * t0 + (3 * t2 - 2 * t) * t1);
                res.Add(new(s + t * len, q, d.LengthSquared() > 1e-8f ? Vector2.Normalize(d) : Flat(D(i)), i, t));
            }
            s += len;
        }
        return res;
    }

    /// <summary>Decken: die geschriebenen Brücken als Bänder.</summary>
    sealed record Band(Deck Of, List<Sample> Line, Vector2 Lo, Vector2 Hi)
    {
        public float? Under(Vector3 q)
        {
            var p = Flat(q); float best = float.MaxValue, y = 0;
            for (int i = 0; i + 1 < Line.Count; i++)
            {
                Vector2 a = Flat(Line[i].P), ab = Flat(Line[i + 1].P) - a; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                float t = Vector2.Dot(p - a, ab) / l2;
                if (t < 0 && i == 0 || t > 1 && i + 2 == Line.Count) continue;
                t = Math.Clamp(t, 0, 1); float d = Vector2.Distance(p, a + ab * t);
                if (d < best) { best = d; y = Line[i].P.Y + (Line[i + 1].P.Y - Line[i].P.Y) * t; }
            }
            return best <= Of.Half && y - q.Y > Level ? y - Of.Depth : null;
        }
    }

    static List<Band> Bands(IEnumerable<Deck> decks) => decks.Where(d => d.Run.To > d.Run.From).Select(d =>
    {
        var line = Curve(d.Road, d.Run.From, d.Run.To); var pad = new Vector2(d.Half + 1);
        return new Band(d, line, new Vector2(line.Min(q => q.P.X), line.Min(q => q.P.Z)) - pad, new Vector2(line.Max(q => q.P.X), line.Max(q => q.P.Z)) + pad);
    }).ToList();

    /// <summary>Prüft, ob ein Punkt einer Fahrbahn unter einer der Brücken liegt.</summary>
    public static Func<Vector3, bool> Covered(IEnumerable<Deck> decks)
    {
        var bands = Bands(decks);
        return q => bands.Any(b => q.X > b.Lo.X && q.X < b.Hi.X && q.Z > b.Lo.Y && q.Z < b.Hi.Y && b.Under(q) is not null);
    }

    /// <param name="edges">Modellränder links und rechts der Linie je Straßenstück.</param>
    /// <param name="inserted">Meldet jeden neuen Punkt: Straße und Nummer des geteilten Stücks (dessen Stil gilt für beide Teile).</param>
    public static Result Apply(IReadOnlyList<RoadEntry> roads, IEnumerable<Deck> decks, Func<RoadEntry, int, (float L, float R)> edges,
                               Action<RoadEntry, int> inserted)
    {
        var low = new List<(Vector3, float, float)>();
        var bands = Enabled ? Bands(decks) : [];
        int changed = 0; float most = 0;
        foreach (var r in roads)
        {
            if (r.Points.Count < 2 || r.Runs.All(Foot)) continue;
            Vector2 lo = new((float)r.Points.Min(p => p[0]) - 8, (float)r.Points.Min(p => p[2]) - 8), hi = new((float)r.Points.Max(p => p[0]) + 8, (float)r.Points.Max(p => p[2]) + 8);
            var over = bands.Where(b => !ReferenceEquals(b.Of.Road, r) && b.Lo.X < hi.X && b.Hi.X > lo.X && b.Lo.Y < hi.Y && b.Hi.Y > lo.Y).ToList();
            if (over.Count == 0) continue;
            RunEntry Run(int seg) => r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? r.Runs[^1];

            // So viel (m) liegt die Straße an jeder Stelle zu hoch; null: keine Brücke darüber
            (Sample At, float Excess, float Clear, float Want)[] Check() => Curve(r, 0, r.Points.Count - 1).Select(q =>
            {
                var run = Run(q.Seg); float worst = float.NegativeInfinity, clear = 0, want = 0;
                if (!Foot(run))
                {
                    var (l, rt) = edges(r, q.Seg); var right = new Vector3(-q.Dir.Y, 0, q.Dir.X);
                    foreach (float w in new[] { -l, 0, rt })
                        foreach (var b in over)
                            if (b.Under(q.P + right * w) is { } u)
                            {
                                float need = (float)(run.Maxheight ?? Min), c = u - q.P.Y;
                                if (need - c > worst) (worst, clear, want) = (need - c, c, need);
                            }
                }
                return (q, worst, clear, want);
            }).ToArray();

            var now = Check();
            if (now.Max(x => x.Excess) <= 0) continue;
            var before = r.Points.Select(p => p[1]).ToList(); var was = now.Select(x => x.At).ToList();
            // Punkte an die Ränder des überdeckten Stücks und an die engste Stelle
            var at = new List<float>();
            for (int i = 0; i < now.Length; i++)
            {
                if (float.IsNegativeInfinity(now[i].Excess)) continue;
                int j = i; while (j + 1 < now.Length && !float.IsNegativeInfinity(now[j + 1].Excess)) j++;
                var part = now[i..(j + 1)];
                if (part.Max(x => x.Excess) > 0) { at.Add(part[0].At.S - 0.5f); at.Add(part[^1].At.S + 0.5f); at.Add(part.MaxBy(x => x.Excess).At.S); }
                i = j;
            }
            foreach (float s in at) Insert(r, s, before, inserted);
            bool Moves(int i) => i > 0 && i < r.Points.Count - 1 && !Run(i - 1).Bridge && !Run(i).Bridge && !Run(i - 1).Tunnel && !Run(i).Tunnel;
            for (int step = 0; step < 40; step++)
            {
                now = Check();
                var drop = new float[r.Points.Count];
                foreach (var x in now)
                {
                    float e = x.Excess + Reserve; if (x.Excess <= 0) continue;
                    int a = x.At.Seg; float wa = Moves(a) ? 1 - x.At.T : 0, wb = Moves(a + 1) ? x.At.T : 0, sum = wa * wa + wb * wb;
                    if (sum < 0.04f) continue;      // dicht an einem festen Punkt: da hilft nur der Nachbar
                    drop[a] = MathF.Max(drop[a], e * wa / sum); drop[a + 1] = MathF.Max(drop[a + 1], e * wb / sum);
                }
                if (drop.All(d => d <= 0)) break;
                for (int i = 0; i < drop.Length; i++) r.Points[i][1] -= MathF.Min(drop[i], 1f);
            }
            float down = (float)r.Points.Select((p, i) => before[i] - p[1]).Max();
            if (down > 0.01f)
            {
                changed++; most = MathF.Max(most, down);
                Follow(roads, r, was, edges);
            }
        }
        foreach (var r in roads.Where(r => r.Points.Count > 1 && !r.Runs.All(Foot)))
        {
            var over = bands.Where(b => !ReferenceEquals(b.Of.Road, r)).ToList(); (Vector3 P, float C, float W)? worst = null;
            Vector2 lo = new((float)r.Points.Min(p => p[0]), (float)r.Points.Min(p => p[2])), hi = new((float)r.Points.Max(p => p[0]), (float)r.Points.Max(p => p[2]));
            over = over.Where(b => b.Lo.X < hi.X && b.Hi.X > lo.X && b.Lo.Y < hi.Y && b.Hi.Y > lo.Y).ToList();
            if (over.Count == 0) continue;
            foreach (var q in Curve(r, 0, r.Points.Count - 1))
            {
                var run = r.Runs.FirstOrDefault(x => x.From <= q.Seg && q.Seg < x.To) ?? r.Runs[^1]; if (Foot(run)) continue;
                var (l, rt) = edges(r, q.Seg); var right = new Vector3(-q.Dir.Y, 0, q.Dir.X);
                foreach (float w in new[] { -l, 0, rt })
                    foreach (var b in over)
                        if (b.Under(q.P + right * w) is { } u)
                        {
                            float want = (float)(run.Maxheight ?? Min), c = u - q.P.Y;
                            if (c < want - 0.02f && (worst is not { } o || c - want < o.C - o.W)) worst = (q.P, c, want);
                        }
            }
            if (worst is { } f) low.Add((f.P, f.C, f.W));
        }
        return new(changed, most, low);
    }

    static void Insert(RoadEntry r, float at, List<double> before, Action<RoadEntry, int> inserted)
    {
        float s = 0;
        for (int i = 0; i + 1 < r.Points.Count; i++)
        {
            float len = Vector3.Distance(V(r.Points[i]), V(r.Points[i + 1]));
            if (at > s + Near && at < s + len - Near)
            {
                var line = Curve(r, i, i + 1); var q = line.MinBy(x => MathF.Abs(x.S - (at - s))).P;     // auf der Kurve, sonst knickt der Bogen
                r.Points.Insert(i + 1, [q.X, q.Y, q.Z]); before.Insert(i + 1, q.Y);
                foreach (var x in r.Runs) { if (x.From > i) x.From++; if (x.To > i) x.To++; }
                inserted(r, i);
                return;
            }
            s += len;
        }
    }

    /// <summary>Wege, die ohne Prefab am Rand der gesenkten Straße enden, gehen mit ihrem Ende mit.</summary>
    static void Follow(IReadOnlyList<RoadEntry> roads, RoadEntry r, List<Sample> was, Func<RoadEntry, int, (float L, float R)> edges)
    {
        var now = Curve(r, 0, r.Points.Count - 1);
        foreach (var o in roads)
        {
            if (ReferenceEquals(o, r) || o.Points.Count < 2) continue;
            foreach (bool start in new[] { true, false })
            {
                if ((start ? o.Start : o.End)?.Kind == "prefab" || (start ? o.Runs[0] : o.Runs[^1]).Bridge) continue;
                var e = V(o.Points[start ? 0 : ^1]);
                var a = was.MinBy(x => Vector2.DistanceSquared(Flat(x.P), Flat(e))); var (l, rt) = edges(r, Math.Min(a.Seg, r.Points.Count - 2));
                if (Vector2.Distance(Flat(a.P), Flat(e)) > MathF.Max(l, rt) + Beside || MathF.Abs(a.P.Y - e.Y) > 1f) continue;
                float down = a.P.Y - now.MinBy(x => Vector2.DistanceSquared(Flat(x.P), Flat(e))).P.Y; if (down < 0.03f) continue;
                float s = 0; var pts = start ? o.Points : Enumerable.Reverse(o.Points).ToList(); int last = (start ? o.End : o.Start)?.Kind == "prefab" ? pts.Count - 2 : pts.Count - 1;
                for (int i = 0; i <= last; i++)
                {
                    if (i > 0) s += Vector2.Distance(Flat(V(pts[i - 1])), Flat(V(pts[i])));
                    if (s >= Fade) break;
                    pts[i][1] -= down * (1 - s / Fade);
                }
            }
        }
    }
}
