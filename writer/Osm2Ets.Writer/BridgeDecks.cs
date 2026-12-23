// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Körper und Stützen der Brücken. Schmale Brücken (<see cref="BridgeBodyType.Drop"/>): Die Brüstung des Körpers ist so hoch,
/// dass ein Geländer darauf halb in ihr verschwände. Der Körper hängt deshalb an einem eigenen Straßenstück ohne Verkehr und
/// ohne Karteneintrag, das um Drop tiefer unter der Fahrbahn liegt; die Fahrbahn selbst trägt nur das Geländer. Allein stehende
/// Stücke mit diesem Körper gibt es auch in der SCS-Karte. Unter schmalen und unter langen Brücken stehen Stützen (<see cref="BridgePillar"/>)
/// neben den unteren Straßen und in weiten Feldern, als eigene Objekte: nur so sind Lage und Höhe frei wählbar (Modelle an
/// der Straße stehen in festem Abstand und hängen fest an der Fahrbahnhöhe).
/// </summary>
public static class BridgeDecks
{
    public sealed record Result(int Narrow, int Decks, int Supported, int Pillars);

    /// <summary>Abstand der Stellen, an denen eine Stütze stehen kann (m).</summary>
    const float Step = 0.25f;
    /// <summary>Weniger Platz zwischen Stützenkopf und Boden braucht keine Stütze (m).</summary>
    const float MinHeight = 1.5f;

    readonly record struct Lower(Vector3 A, Vector3 B, float Left, float Right);
    readonly record struct Spot(float S, Vector3 P, Vector2 Dir);

    /// <param name="styles">Stil je Straßenstück der Karte; Brücken mit tieferem Körper oder Stützen tragen <see cref="ResolvedStyle.Deck"/>.</param>
    /// <param name="prefabs">Fahrbahnen in Prefabs, die wie die Straßenstücke darunter liegen können, mit ihrem Stil.</param>
    public static Result Apply(Map map, IReadOnlyDictionary<Road, ResolvedStyle> styles,
                               IEnumerable<(RoadEntry Road, ResolvedStyle Style)> prefabs, Ground? ground)
    {
        var parts = styles.Where(kv => kv.Value.Deck is not null && map.MapItems.ContainsKey(kv.Key.Uid)).ToDictionary(kv => kv.Key, kv => kv.Value.Deck!);
        if (parts.Count == 0) return new(0, 0, 0, 0);
        bool Same(Road a, object? b) => b is Road r && !ReferenceEquals(a, r) && parts.TryGetValue(r, out var t) && ReferenceEquals(t, parts[a]);
        List<Lower>? below = null;
        int narrow = 0, decks = 0, supported = 0, pillars = 0;
        foreach (var first in parts.Keys.Where(r => !Same(r, r.Node.BackwardItem)).ToList())
        {
            var type = parts[first];
            var chain = new List<Road> { first };
            while (Same(chain[^1], chain[^1].ForwardNode.ForwardItem) && !chain.Contains((Road)chain[^1].ForwardNode.ForwardItem))
                chain.Add((Road)chain[^1].ForwardNode.ForwardItem);
            if (type.Drop > 0) { narrow++; decks += Deck(map, chain, styles, type); }
            if (type.Pillar is { } p && Pillars(map, chain, p, below ??= Collect(map, styles, prefabs), ground) is > 0 and var n) { supported++; pillars += n; }
        }
        return new(narrow, decks, supported, pillars);
    }

    /// <summary>Straßenstücke mit dem Körper, deckungsgleich unter der Fahrbahn.</summary>
    static int Deck(Map map, List<Road> chain, IReadOnlyDictionary<Road, ResolvedStyle> styles, BridgeBodyType type)
    {
        var down = new Vector3(0, -type.Drop, 0);
        var made = new List<Road>();
        foreach (var r in chain)
        {
            var st = styles[r] with
            {
                Deck = null, Railing = null, Body = type.Railing, BodyOffset = type.Offset, BodyRight = type.Side == "right", BodyParapet = true,
                TerrainLeft = 0, TerrainRight = 0, AiVehicles = false, ShowInUiMap = false, GpsAvoid = true, Secret = false,
            };
            var d = made.Count == 0 ? Road.Add(map, r.Node.Position + down, r.ForwardNode.Position + down, st.RoadType, 0, 0)
                                    : made[^1].Append(r.ForwardNode.Position + down, st.RoadType, 0, 0);
            MapWriter.ApplyStyle(d, st);
            map.AddSector(Map.GetSectorOfCoordinate((d.Node.Position + d.ForwardNode.Position) / 2f));
            made.Add(d);
        }
        // erst zum Schluss: Anhängen und Auflösung rechnen Drehungen und Längen neu
        for (int i = 0; i < chain.Count; i++)
        {
            made[i].Node.Rotation = chain[i].Node.Rotation;
            made[i].ForwardNode.Rotation = chain[i].ForwardNode.Rotation;
            made[i].Length = chain[i].Length;
        }
        return made.Count;
    }

    /// <summary>Straßenstücke auf ihrer gebauten Kurve (die Sehne läge bis über einen Meter daneben) und die Fahrbahnen der Prefabs.</summary>
    static List<Lower> Collect(Map map, IReadOnlyDictionary<Road, ResolvedStyle> styles, IEnumerable<(RoadEntry Road, ResolvedStyle Style)> prefabs)
    {
        var res = new List<Lower>();
        foreach (var (r, st) in styles)
        {
            if (!map.MapItems.ContainsKey(r.Uid)) continue;
            int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(r.Node.Position, r.ForwardNode.Position) / 4));
            var (l, rt) = TerrainClearance.Edges(st); var a = r.Node.Position;
            for (int i = 1; i <= n; i++) { var b = AreaCheck.Hermite(r, i / (float)n).P; res.Add(new(a, b, l, rt)); a = b; }
        }
        foreach (var (r, st) in prefabs)
            for (int i = 0; i < r.Points.Count - 1; i++)
                res.Add(new(MapWriter.ToVector(r.Points[i]), MapWriter.ToVector(r.Points[i + 1]), st.EdgeLeft, st.Width / 2 + st.ModelCenter));
        return res;
    }

    /// <summary>Je eine Stütze außen neben den unteren Straßen, bei weiten Feldern weitere dazwischen.</summary>
    static int Pillars(Map map, List<Road> chain, BridgePillar spec, List<Lower> below, Ground? ground)
    {
        var line = Sample(chain);
        float len = line[^1].S;
        if (len < spec.MinLength) return 0;
        var lo = new Vector2(line.Min(q => q.P.X), line.Min(q => q.P.Z)) - new Vector2(60); var hi = new Vector2(line.Max(q => q.P.X), line.Max(q => q.P.Z)) + new Vector2(60);
        var near = below.Where(b => MathF.Max(b.A.X, b.B.X) > lo.X && MathF.Min(b.A.X, b.B.X) < hi.X && MathF.Max(b.A.Z, b.B.Z) > lo.Y && MathF.Min(b.A.Z, b.B.Z) < hi.Y).ToList();
        // je Stelle der Brücke die Lagen (At), an denen Platz ist
        var free = line.Select(q => spec.At.Where(x => !Blocked(q, x, spec, near)).ToList()).ToArray();
        bool Whole(int i) => free[i].Count == spec.At.Count;
        var set = new SortedDictionary<float, (Spot Q, List<float> At)>();
        void Try(int i)
        {
            if (i < 0 || i >= line.Count || free[i].Count == 0) return;
            var q = line[i];
            if (q.S < spec.MinEnd || len - q.S < spec.MinEnd) return;
            float top = q.P.Y + spec.Height - spec.Top;
            if (ground?.At(new(q.P.X, q.P.Z)) is { } g && top - g < MinHeight) return;
            set[q.S] = (q, free[i]);
        }
        float Height(Vector3 q) => q.Y - (ground?.At(new(q.X, q.Z)) ?? near.Select(n => MathF.Min(n.A.Y, n.B.Y)).Append(q.Y).Min());
        float span = spec is { Tall: not null, TallSpan: { } ts } && line.Where((_, i) => i % 20 == 0).Any(q => Height(q.P) > spec.MaxHeight) ? ts : spec.MaxSpan;
        int a = Array.FindIndex(free, f => f.Count < spec.At.Count), b = Array.FindLastIndex(free, f => f.Count < spec.At.Count);
        if (a >= 0) { Try(a - 1); Try(b + 1); }
        // Felder: Brückenende – Stützen – Brückenende
        var at = new List<float> { 0 }; at.AddRange(set.Keys); at.Add(len);
        for (int k = 0; k < at.Count - 1; k++)
        {
            float gap = at[k + 1] - at[k]; int n = (int)MathF.Ceiling(gap / span);
            for (int j = 1; j < n; j++)
            {
                float s = at[k] + gap * j / n;
                int Nearest(float reach, Func<int, bool> ok)
                {
                    int best = -1;
                    for (int i = 0; i < line.Count; i++)
                        if (MathF.Abs(line[i].S - s) < reach && (best < 0 || MathF.Abs(line[i].S - s) < MathF.Abs(line[best].S - s)) && ok(i)) best = i;
                    return best;
                }
                // ganze Achse nahe der Mitte; läuft ein Weg längs unter der Brücke, die Stützen neben ihm
                int m = Nearest(gap / n / 4, Whole);
                if (m < 0) m = Nearest(gap / n / 2, i => free[i].Count > 0);
                Try(m);
            }
        }
        // eine Brücke, ein Stützenmodell: die höchste Stütze entscheidet
        var feet = set.Values.SelectMany(v => v.At.Select(x => (P: v.Q.P + new Vector3(-v.Q.Dir.Y, 0, v.Q.Dir.X) * x, v.Q.Dir))).ToList();
        bool tall = spec.Tall is not null && feet.Any(f => Height(f.P) > spec.MaxHeight);
        foreach (var (p, dir) in feet)
        {
            var s = Sign.Add(map, p + new Vector3(0, spec.Height, 0), tall ? spec.Tall! : spec.Model);
            s.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
            s.Collision = true; s.WaterReflection = true;
            s.ViewDistance = tall ? spec.TallViewDistance : spec.ViewDistance;
            Kdop.Pillars.Add(s);
            map.AddSector(Map.GetSectorOfCoordinate(p));
        }
        return feet.Count;
    }

    static List<Spot> Sample(List<Road> chain)
    {
        var res = new List<Spot>(); float s = 0;
        foreach (var r in chain)
        {
            int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(r.Node.Position, r.ForwardNode.Position) / Step));
            for (int i = res.Count == 0 ? 0 : 1; i <= n; i++)
            {
                var (p, right) = AreaCheck.Hermite(r, i / (float)n);
                if (res.Count > 0) s += Vector2.Distance(new(p.X, p.Z), new(res[^1].P.X, res[^1].P.Z));
                res.Add(new(s, p, new Vector2(right.Y, -right.X)));
            }
        }
        return res;
    }

    /// <summary>Stünde eine Stütze hier, x m neben der Straßenlinie, näher als <see cref="BridgePillar.Clear"/> am Rand einer
    /// unteren Straße?</summary>
    static bool Blocked(Spot q, float x, BridgePillar spec, List<Lower> near)
    {
        var c = new Vector2(q.P.X, q.P.Z); var side = new Vector2(-q.Dir.Y, q.Dir.X);
        foreach (var l in near)
        {
            var a = new Vector2(l.A.X, l.A.Z); var ab = new Vector2(l.B.X, l.B.Z) - a; float len = ab.Length();
            if (len < 1e-3f) continue;
            var right = new Vector2(-ab.Y, ab.X) / len;
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j += 2)
                {
                    var p = c + side * (x + i * spec.Width / 2) + q.Dir * (j * spec.Depth / 2);
                    float t = Math.Clamp(Vector2.Dot(p - a, ab) / (len * len), 0, 1);
                    if (q.P.Y - (l.A.Y + (l.B.Y - l.A.Y) * t) < Underpasses.MinClear) continue;
                    var d = p - (a + ab * t);
                    if (d.Length() < (Vector2.Dot(p - a, right) > 0 ? l.Right : l.Left) + spec.Clear) return true;
                }
        }
        return false;
    }
}
