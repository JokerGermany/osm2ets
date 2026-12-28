// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Bahnsteig aus OSM (railway=platform) neben einem Gleis der Karte.</summary>
public sealed class PlatformEntry
{
    public string Osm { get; set; } = "";
    public string? Ref { get; set; }
    /// <summary>Höhe (m) über Schienenoberkante (height=*); null = nicht angegeben.</summary>
    public double? Height { get; set; }
    public string? Surface { get; set; }
    /// <summary>Ausstattung laut OSM.</summary>
    public bool Shelter { get; set; }
    public bool Bench { get; set; }
    public bool Bin { get; set; }
    public bool Lit { get; set; }
    /// <summary>Umriss [x, z]; der Anfang ist nicht wiederholt.</summary>
    public List<double[]> Ring { get; set; } = [];
}

/// <summary>Kurvenmodell, aus dem der Körper eines Bahnsteigs besteht, mit seinem Querschnitt in Originalgröße.</summary>
public sealed class PlatformLayer
{
    /// <summary>Token aus curve_model.sii, Variante und die Teile am Anfang und Ende.</summary>
    public string Model { get; set; } = "";
    public string Variation { get; set; } = "";
    public string? Start { get; set; }
    public string? End { get; set; }
    public string Look { get; set; } = "default";
    /// <summary>Farbe des Modells (ab 1, 0 = keine).</summary>
    public int Color { get; set; }
    /// <summary>So weit (m) reicht das Modell links und rechts der Kurve, über und unter sie. Links liegt das Gleis.</summary>
    public float Left { get; set; }
    public float Right { get; set; }
    public float Up { get; set; }
    public float Down { get; set; }

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Model, $"{name}.model", errors); StyleSpec.CheckToken(Variation, $"{name}.variation", errors);
        StyleSpec.CheckToken(Start, $"{name}.start", errors); StyleSpec.CheckToken(End, $"{name}.end", errors); StyleSpec.CheckToken(Look, $"{name}.look", errors);
        if (Color is < 0 or > 15) errors.Add($"{name}.color: 0–15 erwartet");
        if (Left + Right <= 0.2f || Up + Down <= 0.05f) errors.Add($"{name}: left, right, up und down (m, Querschnitt des Modells) erwartet");
    }
}

/// <summary>Bahnsteige (Zuordnung "platforms").</summary>
public sealed class PlatformSpec
{
    /// <summary>Obere Lage, auf die Breite des Bahnsteigs gestreckt, und der Körper darunter, in so vielen Lagen, wie bis zum Boden nötig sind.</summary>
    public PlatformLayer Top { get; set; } = new();
    public PlatformLayer Base { get; set; } = new();
    /// <summary>Höhe (m) über Schienenoberkante ohne height=*; Schienenoberkante über der Straßenlinie des Gleises.</summary>
    public float Height { get; set; } = 0.55f;
    public float RailTop { get; set; }
    /// <summary>Abstand (m) der Kante von der Gleismitte; schmalster Bahnsteig, wo eine Straße den Platz begrenzt.</summary>
    public float Gap { get; set; } = 1.7f;
    public float MinWidth { get; set; } = 1.5f;
    public ushort ViewDistance { get; set; } = 600;
    /// <summary>Belag (terrain_mat.*) je OSM surface, „default“ ohne oder bei unbekannter Angabe; "" = der des Modells (Gras).</summary>
    public Dictionary<string, string> Surfaces { get; set; } = [];
    internal string SurfaceOf(string? surface) => (surface is not null && Surfaces.TryGetValue(surface.Split(':', ';')[0], out var s) ? s : null) ?? Surfaces.GetValueOrDefault("default", "");
    /// <summary>Ausstattung nach shelter, bench, bin und lit=yes: turn gegen die Richtung zum Gleis, clearance = Abstand des Knotens von der Hinterkante.</summary>
    public StreetItemSpec? Shelter { get; set; }
    public StreetItemSpec? Bench { get; set; }
    public StreetItemSpec? Bin { get; set; }
    public StreetItemSpec? Lamp { get; set; }

    internal void Validate(string name, List<string> errors)
    {
        Top.Validate($"{name}.top", errors); Base.Validate($"{name}.base", errors);
        Shelter?.Validate($"{name}.shelter", errors); Bench?.Validate($"{name}.bench", errors); Bin?.Validate($"{name}.bin", errors); Lamp?.Validate($"{name}.lamp", errors);
        foreach (var (k, m) in Surfaces) if (m != "") StyleSpec.CheckToken(m, $"{name}.surfaces.{k}", errors);
        if (Height is < 0.1f or > 1.5f) errors.Add($"{name}.height: 0,1–1,5 erwartet");
        if (Gap is < 1 or > 4) errors.Add($"{name}.gap: 1–4 erwartet");
        if (MinWidth is < 0.5f or > 10) errors.Add($"{name}.min_width: 0,5–10 erwartet");
    }
}

/// <summary>
/// Bahnsteige aus OSM als Kurven neben dem gebauten Gleis: Die Kante läuft mit <see cref="PlatformSpec.Gap"/> neben der Gleismitte her, Breite und Länge kommen
/// aus dem Umriss. Eine fertige Vorlage gibt es im Spiel nicht (rail_platform_01_de ist nur ein Dach, die italienischen haben eins auf ganzer
/// Länge); SCS stapelt dafür wie hier Bordstein-Kurven. Ausbuchtungen im Umriss sind Plätze für Wartehäuschen; steht laut OSM eins da und ist der
/// Bahnsteig zu schmal, bekommt er dahinter eine.
/// <see cref="Plan"/> läuft vor Gebäuden, Bäumen und Gelände (sie halten Abstand, das Gelände ragt nicht hinein), <see cref="Build"/> auf dem fertigen Boden.
/// Aus: OSM2ETS_NO_PLATFORMS=1.
/// </summary>
internal static class Platforms
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PLATFORMS") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_PLATFORMDBG") == "1";
    /// <summary>Kante in OSM höchstens so weit (m) von der Gleismitte; bis <see cref="SnapMax"/> gilt der Abstand aus der Zuordnung (OSM ist nicht genauer).</summary>
    public const float Beside = 4.5f, SnapMax = 3f;
    /// <summary>Kürzestes Stück, Lücke im Umriss, die nicht zählt, Abstand zu Fahrbahnen und vom Ende des Gleises, größte Breite (m).</summary>
    public const float MinLength = 10f, Hole = 3f, RoadClear = 0.3f, TrackEnd = 2f, MaxWidth = 12f;
    /// <summary>Abstand (m) der Lampen und Bänke; Länge und Tiefe eines Wartehäuschens, freier Weg davor; ab so viel mehr Breite ist es eine Bucht.</summary>
    public const float LampStep = 25f, BenchStep = 60f, HutLength = 5.2f, HutDepth = 2f, Pass = 1.1f, BayMin = 0.7f;
    /// <summary>Die Lagen greifen so weit (m) ineinander; die unteren stehen so weit zurück; so tief stecken sie im Boden; höchstens so viele.</summary>
    const float Lap = 0.02f, Inset = 0.03f, Sink = 0.1f; const int MaxLayers = 4;
    const float Piece = 25f, PathTol = 0.02f, Cell = 32f;

    /// <summary>Stelle am Gleis: Gleismitte, Höhe der Straßenlinie, Laufrichtung.</summary>
    internal readonly record struct Station(Vector2 P, float Y, Vector2 Dir)
    {
        public Vector2 Right => new(-Dir.Y, Dir.X);
        public Vector2 At(float right) => P + Right * right;
        public Station Back => this with { Dir = -Dir };
    }

    /// <summary>Geplanter Bahnsteig rechts der Stellen <paramref name="Line"/> (rund 1 m Abstand), von <paramref name="Near"/> bis Near + Width neben der Gleismitte,
    /// <paramref name="Rise"/> über der Gleislinie. Bays: Buchten dahinter (Stellen von–bis, Tiefe); Main: trägt das Wartehäuschen.</summary>
    internal sealed record Slab(PlatformEntry Entry, List<Station> Line, float Near, float Width, float Rise, bool Island, List<(int From, int To, float Depth)> Bays, bool Main)
    {
        public float Rear => Near + Width;
        public Vector2[] Ring { get; } =
        [
            .. Line.Select(s => s.At(Near)),
            .. Enumerable.Range(0, Line.Count).Reverse().Select(i => Line[i].At(Near + Width + Bays.Where(b => b.From <= i && i <= b.To).Select(b => b.Depth).DefaultIfEmpty(0).Max())),
        ];
        public float Length => Line.Zip(Line.Skip(1), (a, b) => Vector2.Distance(a.P, b.P)).Sum();
    }

    public static readonly List<Slab> Slabs = [];
    static readonly Dictionary<(int, int), List<Slab>> cells = [];

    public sealed record Result(int Placed, float Length, List<string> Skipped);
    public sealed record Built(int Curves, int Shelters, int Benches, int Bins, int Lamps);

    public static void Reset() { Slabs.Clear(); cells.Clear(); }

    static Vector2 P(double[] p) => new((float)p[0], (float)p[^1]);

    // ------------------------------------------------------------------ Gleise

    /// <summary>Mitten aller gebauten Gleise, rund alle Meter; Stücke, die aneinander anschließen, in einer Linie.</summary>
    static List<List<Station>> Tracks(List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, IReadOnlyDictionary<RoadEntry, Road> first, IReadOnlyDictionary<RoadEntry, Road> last)
    {
        var lines = new List<List<Station>>();
        foreach (var r in roads.Where(MapWriter.IsRail))
        {
            if (!first.TryGetValue(r, out var start) || !last.TryGetValue(r, out var end) || !styles.TryGetValue(r, out var st) || st.Length == 0) continue;
            foreach (float off in (r.Runs[0].Lanes ?? 1) >= 2 ? new[] { Junctions.RailPairHalf, -Junctions.RailPairHalf } : [0f])
            {
                var l = new List<Station>();
                for (var rd = start; rd is not null; rd = ReferenceEquals(rd, end) ? null : rd.ForwardNode.ForwardItem as Road)
                {
                    int n = Math.Max(1, (int)MathF.Round(Vector3.Distance(rd.Node.Position, rd.ForwardNode.Position)));
                    for (int k = l.Count == 0 ? 0 : 1; k <= n; k++)
                    {
                        var (p, right) = AreaCheck.Hermite(rd, k / (float)n);
                        l.Add(new(new Vector2(p.X, p.Z) + right * (st[0].ModelCenter + off), p.Y, new(right.Y, -right.X)));
                    }
                }
                if (l.Count > 1) lines.Add(l);
            }
        }
        return Chained(lines);
    }

    /// <summary>Dasselbe vor dem Bau, nach den Linien der Gleise.</summary>
    static List<List<Station>> Tracks(List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        var lines = new List<List<Station>>();
        foreach (var r in roads.Where(MapWriter.IsRail))
        {
            if (r.Points.Count < 2 || !styles.TryGetValue(r, out var st) || st.Length == 0) continue;
            foreach (float off in (r.Runs[0].Lanes ?? 1) >= 2 ? new[] { Junctions.RailPairHalf, -Junctions.RailPairHalf } : [0f])
            {
                var l = new List<Station>();
                for (int i = 0; i + 1 < r.Points.Count; i++)
                {
                    Vector3 a = MapWriter.ToVector(r.Points[i]), b = MapWriter.ToVector(r.Points[i + 1]); var d = new Vector2(b.X - a.X, b.Z - a.Z); float len = d.Length();
                    if (len < 0.01f) continue;
                    d /= len; int n = Math.Max(1, (int)MathF.Round(len));
                    for (int k = l.Count == 0 ? 0 : 1; k <= n; k++) { var p = Vector3.Lerp(a, b, k / (float)n); l.Add(new(new Vector2(p.X, p.Z) + new Vector2(-d.Y, d.X) * (st[0].ModelCenter + off), p.Y, d)); }
                }
                if (l.Count > 1) lines.Add(l);
            }
        }
        return Chained(lines);
    }

    static List<List<Station>> Chained(List<List<Station>> lines)
    {
        static List<Station> Turned(List<Station> l) => [.. Enumerable.Reverse(l).Select(s => s.Back)];
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < lines.Count && !again; i++)
                for (int j = i + 1; j < lines.Count && !again; j++)
                    foreach (var (a, b) in new[] { (lines[i], lines[j]), (lines[j], lines[i]), (lines[i], Turned(lines[j])), (Turned(lines[i]), lines[j]) })
                        if (Vector2.Distance(a[^1].P, b[0].P) < 1 && Vector2.Dot(a[^1].Dir, b[0].Dir) > 0.95f)
                        {
                            lines[i] = [.. a, .. b.Skip(1)]; lines.RemoveAt(j); again = true;
                            break;
                        }
        }
        return lines;
    }

    // ------------------------------------------------------------------ Planung

    /// <summary>Wo der Umriss quer zum Gleis liegt: Seite (1 rechts, −1 links), Abstand der nahen und der fernen Kante; null daneben.</summary>
    internal static (int Side, float Near, float Far)? Cut(Vector2[] ring, Station s)
    {
        var us = new List<float>(); var r = s.Right;
        for (int i = 0; i < ring.Length; i++)
        {
            Vector2 a = ring[i], e = ring[(i + 1) % ring.Length] - a, w = a - s.P; float den = r.X * e.Y - r.Y * e.X;
            if (MathF.Abs(den) < 1e-6f) continue;
            float f = (w.X * r.Y - w.Y * r.X) / den;
            if (f >= 0 && f < 1) us.Add((w.X * e.Y - w.Y * e.X) / den);
        }
        us.Sort();
        (int, float, float)? best = null; float least = float.MaxValue;
        for (int k = 0; k + 1 < us.Count; k += 2)
        {
            float a = us[k], b = us[k + 1]; int side = a + b > 0 ? 1 : -1;
            float near = MathF.Max(0, side > 0 ? a : -b), far = side > 0 ? b : -a;        // ein Umriss über dem Gleis beginnt an der Gleismitte
            if (near < least) (best, least) = ((side, near, far), near);
        }
        return best;
    }

    static float Median(IEnumerable<float> v) { var a = v.Order().ToList(); return a[a.Count / 2]; }

    /// <summary>Zusammenhängende Bereiche [von, bis] mit ok, Lücken bis <paramref name="hole"/> Stellen eingeschlossen.</summary>
    static List<(int From, int To)> Spans(int n, Func<int, bool> ok, int hole)
    {
        var res = new List<(int From, int To)>();
        for (int i = 0; i < n; i++)
            if (ok(i))
            {
                if (res.Count > 0 && i - res[^1].To <= hole + 1) res[^1] = (res[^1].From, i); else res.Add((i, i));
            }
        return res;
    }

    public static Result Plan(List<PlatformEntry> entries, PlatformSpec spec, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles,
        IReadOnlyDictionary<RoadEntry, Road> first, IReadOnlyDictionary<RoadEntry, Road> last) => Plan(entries, spec, roads, styles, () => Tracks(roads, styles, first, last));

    static Result Plan(List<PlatformEntry> entries, PlatformSpec spec, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, Func<List<List<Station>>> trackLines)
    {
        Reset();
        var skipped = new List<string>(); int placed = 0;
        if (!Enabled || entries.Count == 0) return new(0, 0, skipped);
        var tracks = trackLines();
        var segs = new List<(Vector2 A, Vector2 B, float Half, bool Foot)>(); var grid = new Dictionary<(int, int), List<int>>();
        foreach (var r in roads.Where(r => !MapWriter.IsRail(r) && styles.ContainsKey(r)))
            for (int i = 0; i + 1 < r.Points.Count && i < styles[r].Length; i++)
            {
                var st = styles[r][i]; Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]), d = b - a;
                if (d.LengthSquared() < 1e-4f || r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) is not { Tunnel: false, Bridge: false } run) continue;
                var side = Vector2.Normalize(new Vector2(-d.Y, d.X)) * st.ModelCenter;
                segs.Add((a + side, b + side, StreetItems.Half(st), Overlaps.IsFoot(run)));
                Vector2 lo = Vector2.Min(a, b) - new Vector2(8), hi = Vector2.Max(a, b) + new Vector2(8);
                for (int x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell); x++)
                    for (int z = (int)MathF.Floor(lo.Y / Cell); z <= (int)MathF.Floor(hi.Y / Cell); z++)
                        (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(segs.Count - 1);
            }
        IEnumerable<(Vector2 A, Vector2 B, float Half, bool Foot)> Around(Vector2 p) => (grid.GetValueOrDefault(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell))) ?? []).Select(k => segs[k]);
        static float Dist(Vector2 p, Vector2 a, Vector2 b) { var d = b - a; return Vector2.Distance(p, a + d * Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0, 1)); }

        foreach (var e in entries)
        {
            var ring = e.Ring.Select(P).ToArray();
            if (ring.Length < 3) continue;
            string at = FormattableString.Invariant($"{e.Osm} ({ring.Average(q => q.X):0}, {ring.Average(q => q.Y):0})");
            Vector2 min = ring.Aggregate(Vector2.Min) - new Vector2(20), max = ring.Aggregate(Vector2.Max) + new Vector2(20);
            // das Gleis, neben dem er am längsten liegt; bei gleicher Länge das nähere
            (List<Station> Line, List<(int Side, float Near, float Far)?> Cuts, int Side, float Score)? best = null;
            foreach (var line in tracks)
            {
                if (!line.Any(s => s.P.X > min.X && s.P.X < max.X && s.P.Y > min.Y && s.P.Y < max.Y)) continue;
                var cuts = line.Select((s, i) => i < TrackEnd || i >= line.Count - TrackEnd ? null : Cut(ring, s) is var c && c?.Near <= Beside ? c : null).ToList();
                foreach (int side in new[] { 1, -1 })
                    if (cuts.Where(c => c?.Side == side).Select(c => c!.Value.Near).ToList() is { Count: > 0 } n && n.Count - 3 * Median(n) is var score && (best is null || score > best.Value.Score)) best = (line, cuts, side, score);
            }
            if (best is not var (track, cut, way, _)) { skipped.Add($"{at}: kein Gleis daneben"); continue; }
            // Laufrichtung so, dass der Bahnsteig rechts liegt
            var rail = way > 0 ? track : [.. Enumerable.Reverse(track).Select(s => s.Back)];
            var on = cut.Select(c => c?.Side == way ? c : null).ToList(); if (way < 0) on.Reverse();
            var own = on.Where(c => c is not null).Select(c => c!.Value).ToList();
            float median = Median(own.Select(c => c.Near)), near = median <= SnapMax ? spec.Gap : median;
            float osmWidth = Median(own.Select(c => c.Far - c.Near)), width = Math.Clamp(osmWidth, spec.MinWidth, MaxWidth);
            // Gleis auf der anderen Seite: Mittelbahnsteig, bis an dessen Kante
            var others = tracks.Where(t => t != track).SelectMany(t => t).Where(s => s.P.X > min.X && s.P.X < max.X && s.P.Y > min.Y && s.P.Y < max.Y).ToList();
            var facing = new List<float>(); int seen = 0;
            for (int i = 0; i < rail.Count; i += 3)
            {
                if (on[i] is not { } c) continue;
                seen++; var s = rail[i];
                float d = others.Where(q => MathF.Abs(Vector2.Dot(q.P - s.P, s.Dir)) < 0.8f).Select(q => Vector2.Dot(q.P - s.P, s.Right)).Where(q => q > c.Near + 1 && q <= c.Far + SnapMax).DefaultIfEmpty(0).Min();
                if (d > 0) facing.Add(d);
            }
            bool island = facing.Count > 0.7f * seen && facing.Min() - near - spec.Gap >= spec.MinWidth;
            if (island) width = MathF.Min(MaxWidth, facing.Min() - near - spec.Gap);

            float reach = spec.Gap - 0.05f;
            bool Hit(Vector2 p) => Around(p).Any(q => !q.Foot && Dist(p, q.A, q.B) < q.Half + RoadClear) || others.Any(q => Vector2.DistanceSquared(q.P, p) < reach * reach) || Junctions.InDepot(p, RoadClear);
            // ein Weg quer über den Bahnsteig (Zugang zum Gleis) lässt eine Lücke; einer, der an ihm endet oder auf ihm entlangläuft, nicht
            bool Crossed(Station s, float w) => Around(s.At(near + w / 2)).Any(q =>
            {
                if (!q.Foot || MathF.Abs(Vector2.Dot(Vector2.Normalize(q.B - q.A), s.Dir)) > 0.85f) return false;
                float a = Vector2.Dot(q.A - s.P, s.Right), b = Vector2.Dot(q.B - s.P, s.Right), la = Vector2.Dot(q.A - s.P, s.Dir), lb = Vector2.Dot(q.B - s.P, s.Dir);
                if (MathF.Min(a, b) > near + 0.5f || MathF.Max(a, b) < near + w - 0.5f) return false;
                float t = (near + w / 2 - a) / (b - a); return MathF.Abs(la + (lb - la) * t) < q.Half + RoadClear;
            });
            // so breit, wie es die Straßen daneben über die größte Länge erlauben
            var free = new float[rail.Count];
            for (int i = 0; i < rail.Count; i++)
                if (on[i] is not null) while (free[i] < width && !Hit(rail[i].At(near + MathF.Min(width, free[i] + 0.25f)))) free[i] = MathF.Min(width, free[i] + 0.25f);
            List<(int From, int To)> parts = []; float w = width, score0 = 0;
            for (float t = width; t >= spec.MinWidth - 1e-3f; t -= 0.25f)
            {
                var p = Spans(rail.Count, i => on[i] is not null && free[i] >= t - 1e-3f && !Crossed(rail[i], t), (int)Hole).Where(q => q.To - q.From >= MinLength).ToList();
                // Lücken im Umriss zählen nicht, Hindernisse schon
                p = [.. p.SelectMany(q => Spans(q.To - q.From + 1, k => on[q.From + k] is null || free[q.From + k] >= t - 1e-3f && !Crossed(rail[q.From + k], t), 0).Select(r => (r.From + q.From, r.To + q.From))).Where(q => q.Item2 - q.Item1 >= MinLength)];
                float score = p.Sum(q => q.To - q.From) * (0.4f + 0.6f * t / width);
                if (score > score0) (parts, w, score0) = (p, t, score);
            }
            if (parts.Count == 0) { skipped.Add($"{at}: kein Platz"); continue; }
            var main = parts.MaxBy(q => q.To - q.From);
            foreach (var q in parts)
            {
                int n = q.To - q.From + 1; var line = rail.GetRange(q.From, n);
                // Buchten im Umriss, dazu eine für das Wartehäuschen, wenn der Bahnsteig für beides zu schmal ist
                bool Room(int a, int b, float depth) => a >= 1 && b < n - 1 && Enumerable.Range(a, b - a + 1).All(k => !Hit(line[k].At(near + w + depth)) && !Hit(line[k].At(near + w + depth / 2)));
                var bays = new List<(int From, int To, float Depth)>();
                float Extra(int k) => on[q.From + k] is { } c ? c.Far - c.Near - osmWidth : 0;
                if (!island)
                {
                    foreach (var (a, b) in Spans(n, k => Extra(k) >= BayMin, 1))
                        if (b - a is >= 2 and <= 20 && Median(Enumerable.Range(a, b - a + 1).Select(Extra)) is var depth && Room(a, b, depth)) bays.Add((a, b, depth));
                    float need = HutDepth + Pass - w; int half = (int)MathF.Ceiling(HutLength / 2);
                    if (q == main && e.Shelter && spec.Shelter is not null && need > 0.1f && !bays.Any(b => b.To - b.From >= HutLength - 1.2f))
                        for (int step = 0, mid = n / 2; step <= n / 2 - half; step = step > 0 ? -step : -step + 4)
                            if (Room(mid + step - half, mid + step + half, need)) { bays.Add((mid + step - half, mid + step + half, need)); break; }
                }
                var slab = new Slab(e, line, near, w, spec.RailTop + (float)(e.Height ?? spec.Height), island, bays, q == main);
                Slabs.Add(slab);
                if (Debug) Console.Error.WriteLine(FormattableString.Invariant($"PLATFORM {e.Osm} ({line[0].P.X:0.0},{line[0].P.Y:0.0})→({line[^1].P.X:0.0},{line[^1].P.Y:0.0}) {slab.Length:0} m, {w:0.00} m breit (OSM {osmWidth:0.00}, Abstand {median:0.00}), Buchten {string.Join(" ", bays.Select(b => FormattableString.Invariant($"{b.From}-{b.To}:{b.Depth:0.0}")))}{(island ? ", Mittelbahnsteig" : "")}"));
            }
            placed++;
        }
        foreach (var s in Slabs)
        {
            Vector2 lo = s.Ring.Aggregate(Vector2.Min) - new Vector2(CapReach), hi = s.Ring.Aggregate(Vector2.Max) + new Vector2(CapReach);
            for (int x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell); x++)
                for (int z = (int)MathF.Floor(lo.Y / Cell); z <= (int)MathF.Floor(hi.Y / Cell); z++)
                    (cells.TryGetValue((x, z), out var l) ? l : cells[(x, z)] = []).Add(s);
        }
        return new(placed, Slabs.Sum(s => s.Length), skipped);
    }

    // ------------------------------------------------------------------ Zugänge

    /// <summary>Ein Fußweg endet am Bahnsteig, wenn sein offenes Ende höchstens so weit (m) neben ihm liegt; er reicht dann so weit in ihn hinein, knapp unter
    /// seiner Oberfläche, und steigt davor mit <see cref="RampSlope"/>, wo der Platz reicht.</summary>
    public const float AccessReach = 2.5f, AccessIn = 0.4f, AccessSink = 0.03f, AccessBack = 5f, RampSlope = 0.08f, RampLeast = 2f;

    /// <summary>Fußwege, die an einem Bahnsteig enden (<see cref="MarkWays"/>): An der Straße gekürzt dürfen sie kurz sein, entfallen aber nicht.</summary>
    public static readonly HashSet<RoadEntry> Ways = [];
    public static void MarkWays(List<PlatformEntry> entries, List<RoadEntry> roads)
    {
        Ways.Clear(); if (!Enabled) return;
        var rings = entries.Select(e => e.Ring.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray()).Where(r => r.Length > 2).ToList(); if (rings.Count == 0) return;
        foreach (var r in roads.Where(r => r.Points.Count > 1 && r.Runs.All(Overlaps.IsFoot)))
            if (rings.Any(g => Distance(g, P(r.Points[0])) <= AccessReach || Distance(g, P(r.Points[^1])) <= AccessReach)) Ways.Add(r);
    }

    /// <summary>Fußwege, die an einem Bahnsteig enden (Pipeline: platform_ways), bis an ihn heran und auf seine Höhe führen: von vorn auf die Mitte seines
    /// Endes, von der Seite an die Hinterkante. In OSM enden sie an seinem Umriss, er selbst liegt neben dem gebauten Gleis und bis 1,5 m höher als der Weg. Vor dem Schreiben der Straßen;
    /// gibt die Zahl der Wege zurück.</summary>
    public static int Reach(List<PlatformEntry> entries, PlatformSpec spec, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        if (!Enabled || entries.Count == 0) return 0;
        Plan(entries, spec, roads, styles, () => Tracks(roads, styles));
        var slabs = Slabs.ToList(); Reset();
        if (slabs.Count == 0) return 0;
        var use = roads.SelectMany(r => new[] { r.Start, r.End }).Where(e => e is { Kind: "node", OsmNode: not null }).GroupBy(e => e!.OsmNode!.Value).ToDictionary(g => g.Key, g => g.Count());
        bool Open(EndInfo? e) => e is null or { Kind: "cut" } or { Kind: "node", OsmNode: null } || e is { Kind: "node", OsmNode: long id } && use.GetValueOrDefault(id) < 2;
        int n = 0;
        foreach (var r in roads)
        {
            if (r.Closed || r.Points.Count < 2 || !styles.ContainsKey(r) || !r.Runs.All(x => Overlaps.IsFoot(x) && !x.Bridge && !x.Tunnel)) continue;
            foreach (bool atStart in new[] { true, false })
            {
                if (!Open(atStart ? r.Start : r.End)) continue;
                var end = P(r.Points[atStart ? 0 : ^1]);
                if (slabs.Select(s => (S: s, D: Distance(s.Ring, end))).MinBy(q => q.D) is not { D: <= AccessReach } hit) continue;
                var line = hit.S.Line; int i = Enumerable.Range(0, line.Count).MinBy(k => Vector2.DistanceSquared(line[k].P, end));
                double len = Interchanges.ArcLengthOf(r); var to = end - Junctions.PointAlong(r, true, (float)(atStart ? Math.Min(AccessBack, len) : Math.Max(0, len - AccessBack)));
                // von vorn: Der Weg kommt am Ende des Bahnsteigs in dessen Richtung an (ein Knick auf dem letzten Meter zählt nicht)
                bool front = (i < 2 || i > line.Count - 3) && to.LengthSquared() > 0.01f && MathF.Abs(Vector2.Dot(Vector2.Normalize(to), line[i].Dir)) > 0.7f;
                if (front) i = i < 2 ? 0 : line.Count - 1;
                var at = front ? line[i].At(hit.S.Near + hit.S.Width / 2) + line[i].Dir * (i == 0 ? AccessIn : -AccessIn) : line[i].At(hit.S.Rear - MathF.Min(AccessIn, hit.S.Width / 2));
                RampTo(r, styles, atStart, new(at.X, line[i].Y + hit.S.Rise - AccessSink, at.Y), Open(atStart ? r.End : r.Start) ? 0 : RampLeast);
                n++;
            }
        }
        return n;
    }

    /// <summary>Ende eines Wegs an diese Stelle legen und das Stück davor als Rampe; <paramref name="keep"/> m am anderen Ende bleiben, wie sie sind.</summary>
    static void RampTo(RoadEntry r, Dictionary<RoadEntry, ResolvedStyle[]> styles, bool atStart, Vector3 to, float keep)
    {
        var st = styles[r].ToList(); int At(int k) => atStart ? k : r.Points.Count - 1 - k;
        // Stützpunkte dicht vor dem Ende entfallen (nicht an einem Wechsel der Eigenschaften)
        while (r.Points.Count > 2 && Vector2.Distance(P(r.Points[At(1)]), P(r.Points[At(0)])) < 1.5f && (atStart ? r.Runs[0].To > 1 : r.Runs[^1].From < r.Points.Count - 2))
        {
            int i = At(1); r.Points.RemoveAt(i); st.RemoveAt(atStart ? 0 : st.Count - 1);
            foreach (var x in r.Runs) { if (x.From >= i) x.From--; if (x.To >= i) x.To--; }
        }
        r.Points[At(0)] = [to.X, to.Y, to.Z];
        float total = 0; for (int k = 0; k + 1 < r.Points.Count; k++) total += Vector2.Distance(P(r.Points[k]), P(r.Points[k + 1]));
        // so weit davor beginnt sie: Höhe dort und Länge passen zusammen
        float Y(float d) { for (int k = 0; k + 1 < r.Points.Count; k++) { float l = Vector2.Distance(P(r.Points[At(k)]), P(r.Points[At(k + 1)])); if (d <= l || k + 2 == r.Points.Count) { double a = r.Points[At(k == 0 ? 1 : k)][1], b = r.Points[At(k + 1)][1]; return (float)(a + (b - a) * Math.Clamp(d / Math.Max(l, 0.01f), 0, 1)); } d -= l; } return to.Y; }
        float most = MathF.Max(RampLeast, total - keep), len = RampLeast;
        while (len < most && MathF.Abs(to.Y - Y(len)) > RampSlope * len) len += 0.25f;
        len = MathF.Min(len, most); float foot = Y(len), acc = 0;
        for (int k = 0; k + 1 < r.Points.Count; k++)
        {
            float l = Vector2.Distance(P(r.Points[At(k)]), P(r.Points[At(k + 1)]));
            if (acc + l < len - 1 && k + 2 < r.Points.Count) { acc += l; r.Points[At(k + 1)][1] = to.Y + (foot - to.Y) * acc / len; continue; }
            if (acc + l > len + 1)
            {
                Vector2 a = P(r.Points[At(k)]), b = P(r.Points[At(k + 1)]), q = Vector2.Lerp(a, b, (len - acc) / l); int i = atStart ? k + 1 : At(k);
                r.Points.Insert(i, [q.X, foot, q.Y]); st.Insert(i - 1, st[i - 1]);
                foreach (var x in r.Runs) { if (x.From >= i) x.From++; if (x.To >= i) x.To++; }
            }
            break;
        }
        styles[r] = [.. st]; r.LengthM = Interchanges.ArcLengthOf(r);
    }

    // ------------------------------------------------------------------ Rücksicht der anderen

    /// <summary>Abstand (m) zum Umriss, 0 darin.</summary>
    static float Distance(Vector2[] ring, Vector2 p)
    {
        if (Pitches.InRing(ring, p)) return 0;
        float best = float.MaxValue;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var d = ring[i] - ring[j]; float t = d.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - ring[j], d) / d.LengthSquared(), 0, 1);
            best = MathF.Min(best, Vector2.DistanceSquared(p, ring[j] + d * t));
        }
        return MathF.Sqrt(best);
    }

    static List<Slab> Around(Vector2 p) => cells.Count > 0 && cells.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l) ? l : none;
    static readonly List<Slab> none = [];

    /// <summary>Liegt der Punkt auf einem Bahnsteig oder näher als <paramref name="margin"/> m (höchstens <see cref="CapReach"/>) daran?</summary>
    public static bool Near(Vector2 p, float margin) => Around(p).Any(s => Distance(s.Ring, p) <= margin);

    static float Top(Slab s, Vector2 p) => s.Line.MinBy(q => Vector2.DistanceSquared(q.P, p)).Y + s.Rise;

    /// <summary>Höhe der Oberfläche, wenn der Punkt auf einem Bahnsteig liegt.</summary>
    public static float? FloorAt(Vector2 p) => Around(p).Where(s => Pitches.InRing(s.Ring, p)).Select(s => (float?)Top(s, p)).FirstOrDefault();

    /// <summary>So weit (m) neben dem Bahnsteig wird Gelände, das höher als seine Oberfläche liegt, gesenkt; Böschung und Luft darunter.</summary>
    const float CapReach = 8f, CapSlope = 0.7f, CapAir = 0.1f;

    /// <summary>Obergrenze für das Geländeraster: Am Hang ragte der Boden sonst durch den Bahnsteig.</summary>
    public static Func<float, float, float, float>? Post(Func<float, float, float, float>? inner) => Slabs.Count == 0 ? inner : (x, z, h) =>
    {
        if (inner is not null) h = inner(x, z, h);
        var p = new Vector2(x, z);
        foreach (var s in Around(p))
            if (Distance(s.Ring, p) is var d && d < CapReach) h = MathF.Min(h, Top(s, p) - CapAir + CapSlope * MathF.Max(0, d - 0.5f));
        return h;
    };

    // ------------------------------------------------------------------ Bau

    /// <summary>Bahnsteige bauen und ausstatten. <paramref name="lamps"/>: in OSM gemappte Laternen; wo eine auf dem Bahnsteig steht, kommen keine dazu.</summary>
    public static Built Build(Map map, PlatformSpec spec, Ground ground, IReadOnlyList<Vector2> lamps)
    {
        int curves = 0, shelters = 0, benches = 0, bins = 0, lights = 0;
        foreach (var s in Slabs)
        {
            string cover = spec.SurfaceOf(s.Entry.Surface);
            Body(s.Line, s.Near, s.Width, s.Rise, cover);
            foreach (var (from, to, depth) in s.Bays)
            {
                float wide = MathF.Max(s.Width, depth + 0.2f);          // reicht unter den Bahnsteig, dort knapp tiefer
                Body(s.Line.GetRange(from, to - from + 1), s.Rear + depth - wide, wide, s.Rise - 0.01f, cover);
            }
            Furnish(s);
        }
        return new(curves, shelters, benches, bins, lights);

        void Body(List<Station> line, float near, float width, float rise, string cover)
        {
            // bis zum tiefsten Boden darunter
            float deep = 0;
            foreach (var q in line)
                foreach (float u in new[] { near, near + width / 2, near + width })
                    deep = MathF.Max(deep, ground.At(q.At(u)) is { } y ? q.Y + rise - y + Sink : rise + 0.45f);
            float scale = width / (spec.Top.Left + spec.Top.Right), done = (spec.Top.Up + spec.Top.Down) * scale;
            curves += Chain(line, spec.Top, near + spec.Top.Left * scale, rise - spec.Top.Up * scale, scale, 0, cover);
            float below = (width - 2 * Inset) / (spec.Base.Left + spec.Base.Right), thick = (spec.Base.Up + spec.Base.Down) * below;
            for (int k = 0; k < MaxLayers && done < deep; k++)
            {
                done -= Lap;
                curves += Chain(line, spec.Base, near + Inset + spec.Base.Left * below, rise - done - spec.Base.Up * below, below, Inset, cover);
                done += thick;
            }
        }

        // Kurve neben dem Gleis: seitlicher Abstand und Höhe gegen die Gleislinie
        int Chain(List<Station> line, PlatformLayer layer, float side, float up, float scale, float trim, string cover)
        {
            var q = line.Select(s => { var p = s.At(side); return new Vector3(p.X, s.Y + up, p.Y); }).ToList();
            Vector3 Dir(int i) => Vector3.Normalize(q[Math.Min(i + 1, q.Count - 1)] - q[Math.Max(i - 1, 0)]);
            if (trim > 0) { q[0] += Dir(0) * trim; q[^1] -= Dir(q.Count - 1) * trim; }
            float total = 0; for (int i = 0; i + 1 < q.Count; i++) total += Vector3.Distance(q[i], q[i + 1]);
            var idx = new List<int>();
            for (int n = Math.Max(1, (int)MathF.Ceiling(total / Piece)); ; n++)
            {
                idx = [.. Enumerable.Range(0, n + 1).Select(k => (int)MathF.Round(k * (q.Count - 1) / (float)n)).Distinct()];
                if (n >= q.Count / 6 || Enumerable.Range(0, idx.Count - 1).All(k => Fits(idx[k], idx[k + 1]))) break;
            }
            bool Fits(int a, int b)
            {
                float l = Vector3.Distance(q[a], q[b]); Vector3 ta = Dir(a) * l, tb = Dir(b) * l;
                for (int i = a + 1; i < b; i++)
                {
                    float t = (i - a) / (float)(b - a), t2 = t * t, t3 = t2 * t;
                    var d = (2 * t3 - 3 * t2 + 1) * q[a] + (t3 - 2 * t2 + t) * ta + (3 * t2 - 2 * t3) * q[b] + (t3 - t2) * tb - q[i]; var u = Dir(i);
                    if ((d - u * Vector3.Dot(d, u)).Length() > PathTol) return false;
                }
                return true;
            }
            var cur = Curve.Add(map, q[idx[0]], q[idx[1]], layer.Model); var chain = new List<Curve> { cur };
            for (int k = 2; k < idx.Count; k++) chain.Add(cur = cur.Append(q[idx[k]], cloneSettings: true));
            for (int k = 0; k < chain.Count; k++)
            {
                var c = chain[k]; var sc = c.Subcurves[0];
                sc.CenterPartVariation = layer.Variation; sc.Look = layer.Look; sc.FirstPart = k == 0 ? layer.Start ?? "" : ""; sc.LastPart = k == chain.Count - 1 ? layer.End ?? "" : "";
                sc.Stretch = 1; sc.Scale = scale; if (cover != "") sc.TerrainMaterial = cover; sc.Seed = (uint)(k + 1); c.ColorVariant = (TruckLib.Nibble)layer.Color;
                c.Node.Rotation = TruckLib.MathEx.GetNodeRotation(Dir(idx[k])); c.ForwardNode.Rotation = TruckLib.MathEx.GetNodeRotation(Dir(idx[k + 1]));
                c.Length = 0; for (int i = idx[k]; i < idx[k + 1]; i++) c.Length += Vector3.Distance(q[i], q[i + 1]);
                c.Collision = true; c.Shadows = true; c.ViewDistance = spec.ViewDistance;
                map.AddSector(Map.GetSectorOfCoordinate((c.Node.Position + c.ForwardNode.Position) / 2f));
            }
            return chain.Count;
        }

        // Wartehäuschen in der größten Bucht (sonst in der Mitte), Lampen und Bänke in gleichen Abständen an der Hinterkante, bei Mittelbahnsteigen in der Mitte
        void Furnish(Slab s)
        {
            var line = s.Line; int n = line.Count; var used = new List<(float A, float B)>();
            float rear = s.Island ? s.Near + s.Width / 2 + 0.4f : s.Rear;
            void Put(StreetItemSpec item, float t, float right)
            {
                int i = Math.Clamp((int)t, 0, n - 2); var p = Vector2.Lerp(line[i].At(right), line[i + 1].At(right), t - i);
                StreetItems.Set(map, item, new Vector3(p.X, float.Lerp(line[i].Y, line[i + 1].Y, t - i) + s.Rise, p.Y), -line[i].Right);
            }
            // freie Stelle für ein Objekt mit dieser halben Länge möglichst nah an t
            float? Spot(float t, float half)
            {
                for (float d = 0; d < 12; d = d > 0 ? -d : -d + 0.5f)
                    if (t + d - half > 1 && t + d + half < n - 2 && !used.Any(u => t + d - half < u.B && t + d + half > u.A)) { used.Add((t + d - half, t + d + half)); return t + d; }
                return null;
            }
            if (s.Main && s.Entry.Shelter && spec.Shelter is { } hut)
            {
                var bay = s.Bays.Where(b => b.To - b.From >= HutLength - 1.2f).OrderByDescending(b => b.Depth).FirstOrDefault();
                if ((bay.Depth > 0 || s.Width >= HutDepth + 0.6f) && Spot(bay.Depth > 0 ? (bay.From + bay.To) / 2f : n / 2f, HutLength / 2) is { } t) { Put(hut, t, (s.Island ? s.Near + s.Width / 2 + HutDepth / 2 : s.Rear + bay.Depth) - hut.Clearance); shelters++; }
            }
            foreach (var b in s.Bays) used.Add((b.From - 0.5f, b.To + 0.5f));
            if (s.Entry.Lit && spec.Lamp is { } lamp && !lamps.Any(p => Pitches.InRing(s.Ring, p)))
                for (int k = 0, m = Math.Max(1, (int)MathF.Round(n / LampStep)); k < m; k++)
                    if (Spot((k + 0.5f) * n / m, 0.4f) is { } t) { Put(lamp, t, rear - lamp.Clearance); lights++; }
            var seats = new List<float>();
            if (s.Entry.Bench && spec.Bench is { } bench)
                for (int k = 0, m = Math.Max(1, (int)MathF.Round(n / BenchStep)); k < m; k++)
                    if (Spot((k + 0.3f) * n / m, 1f) is { } t) { Put(bench, t, rear - bench.Clearance); benches++; seats.Add(t); }
            if (s.Entry.Bin && spec.Bin is { } bin)
                foreach (float t0 in seats.Count > 0 ? seats : [n * 0.4f])
                    if (Spot(t0 + 1.6f, 0.4f) is { } t) { Put(bin, t, rear - bin.Clearance); bins++; }
        }
    }
}
