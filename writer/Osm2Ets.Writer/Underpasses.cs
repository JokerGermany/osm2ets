// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Unterführungen wie in der SCS-Karte: Unter einer Brücke, die eine Straße des Netzes (oder ein
/// Prefab) überquert, liegt das Gelände auf Höhe der unteren Fahrbahn; von beiden Brückenenden
/// fällt es als Böschung ab (Neigung <see cref="Slope"/>, steiler, wenn der Platz bis zur unteren
/// Fahrbahn nicht reicht), seitlich über den Brückenrand hinaus als Kegel. Umgesetzt als
/// Obergrenze der Rasterhöhe (<see cref="TerrainGridEntry.Post"/>) – Straßengelände und
/// Füllgelände folgen ihr. Die Böschung unter der Brücke bekommt Steinmaterial
/// (<see cref="StoneMaterial"/>, wie die Terrain-Stücke unter den Brückenenden in der SCS-Karte).
/// Vorher stieg das Gelände unter solchen Brücken bis an die Fahrbahn (Brücke überschüttet),
/// die untere Straße lief durch einen Schlitz.
/// </summary>
public sealed class Underpasses
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_UNDERPASS") is null;
    /// <summary>Kreuzt die untere Straße schräg, wandert sie zu den Brückenkanten hin seitlich (um den
    /// Abstand von der Linie · cot α). Die flache Sohle wird dann um diesen Versatz breiter, damit die
    /// Straße auch an den Kanten auf ihr liegt; die Böschungen bleiben parallel zu den Widerlagern
    /// (aus: OSM2ETS_UNDERPASS_NOSKEW).</summary>
    public static bool Skew = Environment.GetEnvironmentVariable("OSM2ETS_UNDERPASS_NOSKEW") is null;
    /// <summary>Höhenabstand Brücke – untere Fahrbahn, ab dem eine Kreuzung als Unterführung gilt (m).</summary>
    public const float MinClear = 3f;
    /// <summary>Böschungsneigung; 1 : 1,5 wie unter der SCS-Brücke (10 m Höhe auf 15 m).</summary>
    public static float Slope = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_ABUT_SLOPE"),
        NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0.67f;
    /// <summary>Steiler wird die Böschung nicht (≈ 72°), auch wenn der Platz fehlt.</summary>
    public const float MaxSlope = 3f;
    /// <summary>Gelände so weit unter der unteren Fahrbahn (m).</summary>
    public const float FloorDrop = 0.15f;
    /// <summary>Flach neben dem Modellrand der unteren Straße (m).</summary>
    public const float Shoulder = 1.5f;
    /// <summary>Über den Modellrand der Brücke hinaus flach (m), danach Kegel.</summary>
    public const float SideMargin = 2f;
    /// <summary>Am Brückenende höchstens bis so weit unter die Fahrbahn (m).</summary>
    public const float DeckDrop = 0.3f;
    /// <summary>Gelände überall unter der Fahrbahn der Brücke halten, wie sie in der Karte steht (aus: OSM2ETS_UNDERPASS_NODECK=1).</summary>
    public static bool UnderDeck = Environment.GetEnvironmentVariable("OSM2ETS_UNDERPASS_NODECK") != "1";
    /// <summary>Steinmaterial der Böschung (Token aus der SCS-Karte, Terrain unter Brückenenden).</summary>
    public static string StoneMaterial = Environment.GetEnvironmentVariable("OSM2ETS_ABUT_MATERIAL") ?? "175";
    /// <summary>Flach um einen Prefab-Spurpunkt (m): Punkte alle 2 m bis 4,5 m neben der Spur, Modellrand rund 1 m weiter.</summary>
    public const float PointFlat = 2f;
    /// <summary>Quads, deren höchste Ecke so weit über dem Boden der Unterführung liegt, gelten als Böschung.</summary>
    public const float PaveAbove = 0.4f;

    private sealed class Span
    {
        public required string Id;
        public required Vector2[] P;
        public required float[] Y;
        public required float[] Cum;
        public float Left, Right;   // flache Breite links/rechts der Linie (Modellrand + SideMargin)
        /// <summary>Untere Straßen: Kreuzung bei S (auf der Brückenlinie), Höhe Y, halbe Breite W der
        /// flachen Sohle längs der Brücke (ohne Bankett).</summary>
        public readonly List<(float S, float Y, float W)> Lower = [];
        public float SlopeA = Slope, SlopeB = Slope;
        public float Reach;          // seitliche Reichweite des Kegels über Left/Right hinaus
        public Vector2 Min, Max;
        public float Len => Cum[^1];
        /// <summary>Ebenerdige Abschnitte in der Nähe (auch die eigene Straße vor/hinter der Brücke):
        /// ihr Damm bleibt stehen – die Grenze steigt neben ihnen mit der Böschung an.</summary>
        public readonly List<(Vector2 A, Vector2 B, float YA, float YB, float Hw)> Support = [];
        /// <summary>Prefab-Spurpunkte neben oder vor der Brücke (nicht unter ihr): Auch ihr Damm bleibt stehen. Sonst
        /// schnitt der Kegel unter die Ecke einer Kreuzung am Brückenende, sie hing in der Luft.</summary>
        public readonly List<Vector3> SupportPoints = [];
        /// <summary>Untere Straßen: Diese Dämme dürfen nicht auf sie ragen.</summary>
        public readonly List<(Vector2 A, Vector2 B, float YA, float YB, float Hw)> LowerSegs = [];
        /// <summary>Fahrbahnhöhe der geschriebenen Brücke (Stelle S auf der Linie, aufsteigend). Zwischen Knoten mit verschiedener
        /// Neigung hängt sie durch oder wölbt sich – bis 0,7 m neben der geraden Verbindung.</summary>
        public readonly List<(float S, float Y)> Deck = [];
        public float? DeckAt(float s)
        {
            if (Deck.Count == 0) return null;
            int i = Deck.FindIndex(d => d.S >= s);
            if (i < 0) return Deck[^1].Y;
            if (i == 0) return Deck[0].Y;
            var (a, b) = (Deck[i - 1], Deck[i]);
            return b.S - a.S < 1e-3f ? MathF.Min(a.Y, b.Y) : a.Y + (b.Y - a.Y) * (s - a.S) / (b.S - a.S);
        }
    }

    private readonly List<Span> spans = [];
    public int Count => spans.Count;
    public IEnumerable<string> Ids => spans.Select(x => x.Id);
    public int Paved { get; private set; }

    /// <summary>Brückenlauf vor dem Setzen der Anschluss-Prefabs (Punkte kopiert).</summary>
    public sealed record BridgeShot(RoadEntry Road, RunEntry Run, List<Vector3> P);

    /// <summary>
    /// Brückenläufe merken, bevor Anschluss-Prefabs Teile der Straßen ersetzen. Liegt eine Brücke
    /// unter einem Prefab (z. B. Einmündung einer Rampe auf der Brücke), gibt es dort keinen
    /// Brückenlauf mehr – die Unterführung darunter entsteht aus diesem Abbild.
    /// </summary>
    public static List<BridgeShot> Snapshot(List<RoadEntry> roads)
    {
        var res = new List<BridgeShot>();
        foreach (var r in roads)
        {
            if (MapWriter.Validate(r, out var p, out _) is not null) continue;
            foreach (var run in r.Runs.Where(x => x.Bridge && x.To > x.From))
                res.Add(new BridgeShot(r, run, p.GetRange(run.From, run.To - run.From + 1).ToList()));
        }
        return res;
    }

    /// <param name="written">Punkte auf der Fahrbahn einer Straße, wie sie in der Karte steht (null: nicht gebaut).</param>
    public static Underpasses Build(List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, List<Vector3> prefabLanes,
                                    List<BridgeShot>? shots = null, Func<RunEntry, ResolvedStyle>? resolve = null, Func<RoadEntry, List<Vector3>?>? written = null)
    {
        var u = new Underpasses();
        var segs = new List<(RoadEntry R, Vector3 A, Vector3 B, float Hw, bool Bridge)>();
        var pts = new Dictionary<RoadEntry, List<Vector3>>();
        var bridgeSegs = new List<(Vector2 A, Vector2 B)>();
        foreach (var r in roads)
        {
            if (MapWriter.Validate(r, out var p, out var ros) is not null || !styles.TryGetValue(r, out var st)) continue;
            pts[r] = p;
            for (int i = 0; i < p.Count - 1; i++)
            {
                var sty = st[Math.Min(i, st.Length - 1)];
                var run = r.Runs[ros[i]];
                // halbe Breite um die Linie: der weitere der beiden Modellränder
                segs.Add((r, p[i], p[i + 1], sty.Width / 2 + MathF.Abs(sty.ModelCenter), run.Bridge || run.Tunnel));
                if (run.Bridge) bridgeSegs.Add((new Vector2(p[i].X, p[i].Z), new Vector2(p[i + 1].X, p[i + 1].Z)));
            }
        }
        foreach (var r in roads)
        {
            if (!pts.TryGetValue(r, out var p)) continue;
            var st = styles[r];
            foreach (var run in r.Runs.Where(x => x.Bridge))
            {
                int n = run.To - run.From + 1;
                if (n < 2) continue;
                float left = 0, right = 0;
                for (int i = run.From; i < run.To; i++)
                {
                    var sty = st[Math.Min(i, st.Length - 1)];
                    left = MathF.Max(left, sty.Width / 2 - sty.ModelCenter);
                    right = MathF.Max(right, sty.Width / 2 + sty.ModelCenter);
                }
                if (u.TryAdd($"{r.Id}[{run.From}-{run.To}]", r, p.GetRange(run.From, n), left, right, segs, prefabLanes) is not { } sp || !UnderDeck || written?.Invoke(r) is not { } w) continue;
                foreach (var q in w)
                    if (Project(sp, new Vector2(q.X, q.Z), out float s, out float v, out _) && MathF.Abs(v) < 3) sp.Deck.Add((s, q.Y));
                sp.Deck.Sort();
            }
        }
        // Brückenteile, die ein Anschluss-Prefab übernommen hat: kein Brückenlauf mehr in der Nähe
        if (shots is not null && resolve is not null)
        {
            foreach (var sh in shots)
            {
                var sty = resolve(sh.Run);
                float left = sty.Width / 2 - sty.ModelCenter, right = sty.Width / 2 + sty.ModelCenter;
                // 5 m: Die Zusatzspur-Straße einer Anschlussstelle liegt bis 4,5 m neben der Linie der
                // ursprünglichen Brücke (dreispuriger Prefab-Knoten) – sonst entstand daneben eine zweite,
                // versetzte Unterführung
                foreach (var part in Uncovered(sh.P, bridgeSegs, 5f, 4f))
                    u.TryAdd($"{sh.Road.Id}[{sh.Run.From}-{sh.Run.To}]/Prefab", sh.Road, part, left, right, segs, prefabLanes);
            }
        }
        return u;
    }

    /// <summary>Teilstücke der Linie, die weiter als <paramref name="tol"/> von jedem Segment entfernt
    /// liegen (je Meter geprüft), mindestens <paramref name="minLen"/> lang.</summary>
    private static List<List<Vector3>> Uncovered(List<Vector3> line, List<(Vector2 A, Vector2 B)> cover, float tol, float minLen)
    {
        var res = new List<List<Vector3>>();
        List<Vector3>? cur = null;
        float curLen = 0;
        for (int i = 0; i < line.Count - 1; i++)
        {
            var a = line[i]; var b = line[i + 1];
            float len = Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
            int n = Math.Max(1, (int)MathF.Ceiling(len));
            for (int k = 0; k <= n; k++)
            {
                if (k == 0 && i > 0) continue;
                var q = Vector3.Lerp(a, b, k / (float)n);
                var q2 = new Vector2(q.X, q.Z);
                bool covered = cover.Any(c => DistSeg(q2, c.A, c.B) <= tol);
                if (!covered)
                {
                    if (cur is null) { cur = [q]; curLen = 0; }
                    else { curLen += Vector2.Distance(new Vector2(cur[^1].X, cur[^1].Z), q2); cur.Add(q); }
                }
                else if (cur is not null)
                {
                    if (curLen >= minLen && cur.Count >= 2) res.Add(cur);
                    cur = null;
                }
            }
        }
        if (cur is not null && curLen >= minLen && cur.Count >= 2) res.Add(cur);
        return res;
    }

    private static float DistSeg(Vector2 q, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        float t = l2 > 0 ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
        return Vector2.Distance(q, a + ab * t);
    }

    /// <summary>Unterführung unter einer Brücke (Linie <paramref name="line"/>, Modellränder links/rechts),
    /// wenn eine Straße oder Prefab-Spur mindestens <see cref="MinClear"/> tiefer kreuzt.</summary>
    private Span? TryAdd(string id, RoadEntry self, List<Vector3> line, float left, float right,
                        List<(RoadEntry R, Vector3 A, Vector3 B, float Hw, bool Bridge)> segs, List<Vector3> prefabLanes)
    {
        int n = line.Count;
        if (n < 2) return null;
        var P = new Vector2[n]; var Y = new float[n]; var C = new float[n];
        for (int k = 0; k < n; k++)
        {
            var q = line[k];
            P[k] = new Vector2(q.X, q.Z); Y[k] = q.Y;
            if (k > 0) C[k] = C[k - 1] + Vector2.Distance(P[k - 1], P[k]);
        }
        var sp = new Span { Id = id, P = P, Y = Y, Cum = C, Left = left + SideMargin, Right = right + SideMargin };
        // untere Straßen: Schnitt der Linien in der Draufsicht
        foreach (var o in segs)
        {
            if (ReferenceEquals(o.R, self)) continue;
            var a = new Vector2(o.A.X, o.A.Z); var b = new Vector2(o.B.X, o.B.Z);
            for (int k = 0; k < n - 1; k++)
            {
                if (!Cross(P[k], P[k + 1], a, b, out float t, out float w)) continue;
                float yb = Y[k] + (Y[k + 1] - Y[k]) * t, yl = o.A.Y + (o.B.Y - o.A.Y) * w;
                if (yb - yl < MinClear) continue;
                var d1 = Vector2.Normalize(P[k + 1] - P[k]); var d2 = Vector2.Normalize(b - a);
                float half = o.Hw / SinOf(d1, d2);
                if (Skew) half += MathF.Max(sp.Left, sp.Right) * MathF.Abs(CotOf(d1, d2));
                sp.Lower.Add((C[k] + (C[k + 1] - C[k]) * t, yl, half));
                sp.LowerSegs.Add((a, b, o.A.Y, o.B.Y, o.Hw));
            }
        }
        // Prefab-Spuren unter der Brücke (je Meter längs die tiefste)
        var byS = new Dictionary<int, float>();
        foreach (var l in prefabLanes)
        {
            if (!Project(sp, new Vector2(l.X, l.Z), out float s0, out float v0, out float yd)) continue;
            if (v0 < -sp.Left || v0 > sp.Right || yd - l.Y < MinClear) continue;
            int key = (int)MathF.Round(s0);
            byS[key] = byS.TryGetValue(key, out var y0) ? MathF.Min(y0, l.Y) : l.Y;
        }
        foreach (var (key, y) in byS) sp.Lower.Add((key, y, 3f));
        if (sp.Lower.Count == 0) return null;   // Brücke über Tal/Fluss: nichts tun
        // Böschung je Ende: muss vom Brückenende bis an die flache Sohle reichen
        var first = sp.Lower.MinBy(x => x.S - x.W);
        var last = sp.Lower.MaxBy(x => x.S + x.W);
        sp.SlopeA = SlopeFor(Y[0] - DeckDrop - (first.Y - FloorDrop), first.S - first.W - Shoulder);
        sp.SlopeB = SlopeFor(Y[^1] - DeckDrop - (last.Y - FloorDrop), sp.Len - (last.S + last.W) - Shoulder);
        float floor = sp.Lower.Min(x => x.Y) - FloorDrop;
        sp.Reach = MathF.Max(0, (Y.Max() + 2f - floor) / Slope);
        float pad = MathF.Max(sp.Left, sp.Right) + sp.Reach;
        sp.Min = new Vector2(P.Min(q => q.X), P.Min(q => q.Y)) - new Vector2(pad);
        sp.Max = new Vector2(P.Max(q => q.X), P.Max(q => q.Y)) + new Vector2(pad);
        foreach (var o in segs)
        {
            if (o.Bridge) continue;
            var a = new Vector2(o.A.X, o.A.Z); var b = new Vector2(o.B.X, o.B.Z);
            float rr = o.Hw + Shoulder + (Y.Max() + 2f - floor) / Slope;
            if (MathF.Max(a.X, b.X) < sp.Min.X - rr || MathF.Min(a.X, b.X) > sp.Max.X + rr ||
                MathF.Max(a.Y, b.Y) < sp.Min.Y - rr || MathF.Min(a.Y, b.Y) > sp.Max.Y + rr) continue;
            sp.Support.Add((a, b, o.A.Y, o.B.Y, o.Hw));
        }
        foreach (var l in prefabLanes)
        {
            float rr = PointFlat + (l.Y - floor) / Slope;
            if (l.Y <= floor + MinClear || l.X < sp.Min.X - rr || l.X > sp.Max.X + rr || l.Z < sp.Min.Y - rr || l.Z > sp.Max.Y + rr) continue;
            // Prefab-Spuren unter dieser Brücke gehören zur Unterführung
            if (Project(sp, new Vector2(l.X, l.Z), out _, out float vl, out float yl2) && vl > -sp.Left && vl < sp.Right && yl2 - l.Y >= MinClear) continue;
            sp.SupportPoints.Add(l);
        }
        spans.Add(sp);
        if (Environment.GetEnvironmentVariable("OSM2ETS_UPROBE") is not null) Console.Error.WriteLine($"UNDERPASS {id} ({line[0].X:0},{line[0].Z:0})-({line[^1].X:0},{line[^1].Z:0}) lower {string.Join(" ", sp.Lower.Select(l => $"{l.S:0}/{l.Y:0.0}/{l.W:0}"))} slopeA {sp.SlopeA:0.00} slopeB {sp.SlopeB:0.00} len {sp.Len:0} support {sp.Support.Count}");
        return sp;
    }

    private static float SlopeFor(float drop, float room)
    {
        if (drop <= 0) return Slope;
        return Math.Clamp(drop / MathF.Max(room, 0.5f), Slope, MaxSlope);
    }

    /// <summary>Liegt (x, z) im Bereich einer Unterführung (unter einer Brücke oder in ihrem Kegel)?</summary>
    public bool Inside(float x, float z)
    {
        var q = new Vector2(x, z);
        foreach (var sp in spans)
        {
            if (q.X < sp.Min.X || q.Y < sp.Min.Y || q.X > sp.Max.X || q.Y > sp.Max.Y) continue;
            if (!Project(sp, q, out _, out float v, out _)) continue;
            if (MathF.Max(0, MathF.Max(v - sp.Right, -v - sp.Left)) <= sp.Reach) return true;
        }
        return false;
    }

    /// <summary>Obergrenze der Geländehöhe an (x, z); h unverändert außerhalb jeder Unterführung.</summary>
    public float Cap(float x, float z, float h)
    {
        var q = new Vector2(x, z);
        foreach (var sp in spans)
        {
            if (q.X < sp.Min.X || q.Y < sp.Min.Y || q.X > sp.Max.X || q.Y > sp.Max.Y) continue;
            if (!Project(sp, q, out float s, out float v, out _)) continue;
            float e = MathF.Max(0, MathF.Max(v - sp.Right, -v - sp.Left));
            if (e > sp.Reach) continue;
            // unter der Fahrbahn der Brücke, auch wo die Böschung vor dem Brückenende schon höher reicht
            float? deck = sp.DeckAt(s);
            float c = MathF.Min(Floor(sp, s), deck - DeckDrop ?? float.MaxValue) + Slope * e;
            if (c >= h) continue;
            // neben ebenerdigen Straßen (andere Richtungsfahrbahn, Fortsetzung hinter dem Brückenende)
            // nicht in deren Damm schneiden
            foreach (var (a, b, ya, yb, hw) in sp.Support)
            {
                var ab = b - a; float l2 = ab.LengthSquared();
                float t = l2 > 1e-6f ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
                float d = Vector2.Distance(q, a + ab * t);
                float sup = ya + (yb - ya) * t - FloorDrop - Slope * MathF.Max(0, d - hw - Shoulder);
                if (sup > c) c = sup;
            }
            float ps = float.MinValue;
            foreach (var l in sp.SupportPoints)
            {
                float top = MathF.Min(l.Y, h);
                if (top <= c || top <= ps) continue;
                float dx = q.X - l.X, dz = q.Y - l.Z, d2 = dx * dx + dz * dz, r = PointFlat + (l.Y - MathF.Max(c, ps)) / Slope;
                if (d2 >= r * r) continue;
                ps = MathF.Max(ps, l.Y - Slope * MathF.Max(0, MathF.Sqrt(d2) - PointFlat));
            }
            if (ps > c)
            {
                foreach (var (a, b, ya, yb, hw) in sp.LowerSegs)
                {
                    var ab = b - a; float l2 = ab.LengthSquared();
                    float t = l2 > 1e-6f ? Math.Clamp(Vector2.Dot(q - a, ab) / l2, 0, 1) : 0;
                    ps = MathF.Min(ps, ya + (yb - ya) * t - FloorDrop + MaxSlope * MathF.Max(0, Vector2.Distance(q, a + ab * t) - hw - Shoulder));
                }
                if (ps > c) c = ps;
            }
            if (deck is { } y && v > SideMargin - sp.Left && v < sp.Right - SideMargin) c = MathF.Min(c, y - FloorDrop);
            if (c < h) h = c;
        }
        return h;
    }

    /// <summary>Boden der Unterführung an der Stelle s: Sohle der unteren Straßen, zu den Enden Böschung.</summary>
    private static float Floor(Span sp, float s)
    {
        float best = float.MaxValue;
        foreach (var (sk, yk, wk) in sp.Lower)
        {
            float g = s < sk ? sp.SlopeA : sp.SlopeB;
            float c = yk - FloorDrop + g * MathF.Max(0, MathF.Abs(s - sk) - (wk + Shoulder));
            if (c < best) best = c;
        }
        return best;
    }

    /// <summary>|sin| des Winkels zwischen Brücke (d1) und unterer Straße (d2), höchstens bis 0,3 herab.</summary>
    internal static float SinOf(Vector2 d1, Vector2 d2) => MathF.Max(0.3f, MathF.Abs(d1.X * d2.Y - d1.Y * d2.X));

    /// <summary>Versatz der unteren Straße längs der Brücke je Meter quer (rechts positiv): cot des
    /// Kreuzungswinkels mit Vorzeichen (|sin| höchstens bis 0,3 herab wie <see cref="SinOf"/>).</summary>
    internal static float CotOf(Vector2 d1, Vector2 d2)
    {
        var right = new Vector2(-d1.Y, d1.X);
        float sin = Vector2.Dot(d2, right), cos = Vector2.Dot(d2, d1);
        float ssin = MathF.Max(0.3f, MathF.Abs(sin)) * (sin < 0 ? -1 : 1);
        return cos / ssin;
    }

    /// <summary>Lage von q zur Brückenlinie: Bogenlänge s ∈ [0, Länge], Abstand v (rechts positiv).</summary>
    private static bool Project(Span sp, Vector2 q, out float s, out float v, out float yDeck)
    {
        s = v = yDeck = 0;
        float best = float.MaxValue; int bestK = -1; float bestT = 0;
        for (int k = 0; k < sp.P.Length - 1; k++)
        {
            var a = sp.P[k]; var ab = sp.P[k + 1] - a;
            float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
            float t = Vector2.Dot(q - a, ab) / l2;
            float tc = Math.Clamp(t, 0, 1);
            float d = Vector2.Distance(q, a + ab * tc);
            if (d >= best) continue;
            best = d; bestK = k; bestT = t;
            float len = MathF.Sqrt(l2);
            var dir = ab / len;
            var right = new Vector2(-dir.Y, dir.X);
            s = sp.Cum[k] + len * tc;
            v = Vector2.Dot(q - (a + ab * tc), right);
            yDeck = sp.Y[k] + (sp.Y[k + 1] - sp.Y[k]) * tc;
        }
        // nur zwischen den Brückenenden: vor dem Anfang bzw. hinter dem Ende zählt nicht
        if (bestK < 0) return false;
        if (bestK == 0 && bestT < 0) return false;
        if (bestK == sp.P.Length - 2 && bestT > 1) return false;
        return true;
    }

    private static bool Cross(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1, out float t, out float u)
    {
        t = u = 0;
        var r = a1 - a0; var s = b1 - b0;
        float den = r.X * s.Y - r.Y * s.X;
        if (MathF.Abs(den) < 1e-8f) return false;
        var w = b0 - a0;
        t = (w.X * s.Y - w.Y * s.X) / den;
        u = (w.X * r.Y - w.Y * r.X) / den;
        return t >= 0 && t <= 1 && u >= 0 && u <= 1;
    }

    /// <summary>
    /// Steinmaterial auf die Böschungsquads des Straßengeländes unter Brücken (Reihen ab 1;
    /// Reihe 0 liegt am Modellrand und steht nicht in den Höhenpunkten). Reihenfolge der Quads
    /// wie in der SCS-Karte: Spalte für Spalte, je Spalte die Reihen nach außen.
    /// </summary>
    public int Pave(List<RoadEntry> roads, Dictionary<RoadEntry, Road> firstItem, Dictionary<RoadEntry, Road> lastItem)
    {
        int n = 0;
        var stone = new Token(StoneMaterial);
        foreach (var entry in roads)
        {
            if (!firstItem.TryGetValue(entry, out var it)) continue;
            for (var rd = it; rd is not null; rd = rd.ForwardNode.ForwardItem as Road)
            {
                foreach (var side in new[] { rd.Left.Terrain, rd.Right.Terrain })
                {
                    var q = side.QuadData;
                    if (side.Size <= 0 || q.Offsets.Count == 0 || q.Quads.Count != q.Cols * q.Rows) continue;
                    var at = new Dictionary<(int, int), Vector3>();
                    foreach (var o in q.Offsets) at[(o.X, o.Y)] = rd.Node.Position + o.Data;   // Weltachsen ab Anfangsknoten
                    int idx = -1;
                    for (int i = 0; i < q.Cols; i++)
                        for (int j = 1; j < q.Rows; j++)
                        {
                            if (!at.TryGetValue((i, j), out var p00) || !at.TryGetValue((i + 1, j), out var p10) ||
                                !at.TryGetValue((i, j + 1), out var p01) || !at.TryGetValue((i + 1, j + 1), out var p11)) continue;
                            if (!OnSlope(p00, p10, p01, p11)) continue;
                            if (idx < 0)
                            {
                                idx = q.BrushMaterials.FindIndex(m => m.Name == stone);
                                if (idx < 0) { q.BrushMaterials.Add(new Material(stone)); idx = q.BrushMaterials.Count - 1; }
                            }
                            int k = i * q.Rows + j;
                            var quad = q.Quads[k];
                            quad.MainMaterial = (Nibble)idx;
                            q.Quads[k] = quad;
                            n++;
                        }
                }
                if (rd == lastItem[entry]) break;
            }
        }
        Paved = n;
        return n;
    }

    /// <summary>Alle vier Ecken unter einer Brücke (im flachen Bereich) und das Quad auf der Böschung?</summary>
    private bool OnSlope(params Vector3[] c)
    {
        foreach (var sp in spans)
        {
            bool all = true; float lift = 0;
            foreach (var p in c)
            {
                var q = new Vector2(p.X, p.Z);
                if (q.X < sp.Min.X || q.Y < sp.Min.Y || q.X > sp.Max.X || q.Y > sp.Max.Y) { all = false; break; }
                if (!Project(sp, q, out float s, out float v, out _) || v > sp.Right || v < -sp.Left) { all = false; break; }
                // Höhe über der Sohle der nächstgelegenen unteren Straße
                var near = sp.Lower.MinBy(x => MathF.Abs(s - x.S));
                lift = MathF.Max(lift, p.Y - (near.Y - FloorDrop));
            }
            if (all && lift > PaveAbove) return true;
        }
        return false;
    }
}
