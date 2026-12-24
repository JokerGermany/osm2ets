// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Tor, Schranke oder Drehkreuz aus OSM (barrier=gate, lift_gate, full-height_turnstile).</summary>
public sealed class GateEntry
{
    public string Osm { get; set; } = "";
    public string Kind { get; set; } = "";
    public double[] Position { get; set; } = [0, 0];
}

/// <summary>Modell eines Tors (Zuordnung "gates"): sign oder model wie bei <see cref="StreetItemSpec"/>, oder gate.</summary>
public sealed class GateSpec
{
    public string? Sign { get; set; }
    public string? Model { get; set; }
    public string? Look { get; set; }
    public string? Variant { get; set; }
    /// <summary>Farbe des Modells (ab 1, 0 = keine).</summary>
    public int Color { get; set; }
    /// <summary>Drehung (Grad im Uhrzeigersinn) gegen die Fahrtrichtung.</summary>
    public float Turn { get; set; }
    /// <summary>Lage quer zur Straße (m, rechts positiv) ab der Mitte; mit <see cref="Beside"/> ab dem rechten Rand.</summary>
    public float Offset { get; set; }
    public bool Beside { get; set; }
    /// <summary>Statt sign und model: Gate-Item (gate_model.sii), dauerhaft offen, mit der Straße in der Mitte.</summary>
    public string? Gate { get; set; }
    /// <summary>Durchfahrt (m) des Gate-Items und wie weit (m ab der Mitte) es offen nach rechts reicht.</summary>
    public float Opening { get; set; } = 10;
    public float Reach { get; set; } = 20;
    /// <summary>Drehtor: Länge (m) des Flügels; er hängt am linken Pfosten und steht offen nach vorn neben der Straße.</summary>
    public float Swing { get; set; }
    public ushort ViewDistance { get; set; } = 400;

    internal void Validate(string name, List<string> errors)
    {
        if (new[] { Sign, Model, Gate }.Count(x => x is not null) != 1) errors.Add($"{name}: genau eins von sign, model und gate erwartet");
        StyleSpec.CheckToken(Gate, $"{name}.gate", errors);
        StyleSpec.CheckToken(Sign, $"{name}.sign", errors); StyleSpec.CheckToken(Model, $"{name}.model", errors);
        StyleSpec.CheckToken(Look, $"{name}.look", errors); StyleSpec.CheckToken(Variant, $"{name}.variant", errors);
        if (Color is < 0 or > 15) errors.Add($"{name}.color: 0–15 erwartet");
        if (Opening is < 3 or > 30 || Reach < Opening / 2 || Reach > 60 || Swing is < 0 or > 20) errors.Add($"{name}: opening 3–30, reach opening/2–60 und swing 0–20 erwartet");
        if (Offset is < -20 or > 20) errors.Add($"{name}.offset: −20–20 erwartet");
    }
}

/// <summary>
/// Tore und Schranken aus OSM quer über den Straßen der Karte. Wo man fahren kann, darf nichts den Weg versperren: Dort steht die Schranke
/// offen neben der Fahrbahn (<c>lift_gate_open</c>) und das Tor offen darüber (<c>gate_open</c>, bei wenig Platz <c>gate_open_narrow</c>), ebenso auf einem gesperrten Weg, der befahrbare Straßen verbindet. Auf Straßen, die nur zu sehen sind, auf anderen gesperrten Wegen und in
/// Zäunen ohne Straße stehen beide geschlossen. Drehkreuze (<see cref="Turnstile"/>) stehen nur im Zaun oder auf Fußwegen. Aus: OSM2ETS_NO_GATES=1.
/// </summary>
internal static class Gates
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_GATES") != "1";
    /// <summary>Höchstabstand (m) zur Straßenmitte bzw. zur Linie des Zauns; Aside: Straße, die den Zaun neben dem Tor kreuzt; Lücke im Zaun beiderseits eines Tors.</summary>
    public const float OnRoad = 3f, OnFence = 1f, Aside = 12f, FenceGap = 2.5f, TurnstileGap = 1f;
    /// <summary>Art der mannshohen Drehkreuze: nur für Fußgänger, nie auf einer Straße; der Zaun reicht bis <see cref="TurnstileGap"/> heran, auch über den Fußweg.</summary>
    public const string Turnstile = "full-height_turnstile";
    public readonly record struct Opening(Vector2 At, float Gap, bool Walk);
    /// <summary>So weit (m) rückt ein Tor auf der Straße aus einer Kreuzung heraus.</summary>
    public const int MaxMove = 12;
    /// <summary>So viel (m) höher oder tiefer als die Straße darf der Boden unter einem aufgeschobenen Tor liegen.</summary>
    public const float GateStep = 1f;

    public sealed record Result(int Closed, int Open, int LeftOut, int Elsewhere, int Blocked, List<MapItem> Items);
    static Vector2 P(double[] p) => new((float)p[0], (float)p[^1]);

    /// <summary>Tore in Zäunen ohne Straße der Karte hindurch: dort lässt <see cref="Walls"/> eine Lücke (an einer Straße bleibt der Zaun ohnehin offen).</summary>
    public static List<Opening> InFences(List<GateEntry> gates, List<WallEntry> walls, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
        => gates.Select(g => (P: P(g.Position), Walk: g.Kind == Turnstile)).Where(g => FenceAt(g.P, walls) is not null
            && (g.Walk ? RoadAt(g.P, [], roads, styles, foot: false) is null : RoadAt(g.P, walls, roads, styles) is not { D: > OnRoad }))
            .Select(g => new Opening(g.P, g.Walk ? TurnstileGap : FenceGap, g.Walk)).ToList();

    sealed record Place(float D, Vector2 Q, float Y, Vector2 Dir, ResolvedStyle St, RunEntry? Run, RoadEntry R, float S);

    /// <summary>Straße am Tor. Im Zaun auch eine, die ihn bis <see cref="Aside"/> daneben kreuzt: Auf der Karte liegen Zufahrten oft etwas versetzt.</summary>
    static Place? RoadAt(Vector2 p, List<WallEntry> walls, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, bool? foot = null)
    {
        Place? on = null, by = null; var fence = FenceAt(p, walls);
        foreach (var r in roads)
        {
            if (MapWriter.IsRail(r) || !styles.TryGetValue(r, out var st)) continue;
            float s0 = 0, len = 0;
            for (int i = 0; i + 1 < r.Points.Count && i < st.Length; i++, s0 += len)
            {
                Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]); len = Vector2.Distance(a, b); float far = fence is null ? OnRoad : Aside + MaxMove;
                if (len < 1e-3f || MathF.Min(a.X, b.X) > p.X + far || MathF.Max(a.X, b.X) < p.X - far || MathF.Min(a.Y, b.Y) > p.Y + far || MathF.Max(a.Y, b.Y) < p.Y - far) continue;
                var dir = (b - a) / len; int k = i; var run = r.Runs.FirstOrDefault(x => x.From <= k && k < x.To);
                if (foot is { } only && (run is not null && Headroom.Foot(run)) != only) continue;
                Place Make(float d, float t) => new(d, Vector2.Lerp(a, b, t), (float)(r.Points[k][1] + (r.Points[k + 1][1] - r.Points[k][1]) * t), dir, st[k], run, r, s0 + len * t);
                bool across = fence is not { } al || MathF.Abs(Vector2.Dot(al, dir)) < 0.7f;
                var (q, t) = Foot(p, a, b); float d = Vector2.Distance(p, q);
                if (d <= OnRoad && (across || d < 1) && !(on?.D <= d)) on = Make(d, t);
                // Schnitt mit der Linie des Zauns; an ihren Enden darf die Straße wegen der Kreuzungsfläche fehlen
                if (fence is not { } f || !across || run is not null && Headroom.Foot(run)) continue;
                float det = dir.X * f.Y - dir.Y * f.X, u = ((p.X - a.X) * f.Y - (p.Y - a.Y) * f.X) / det;
                float lo = i == 0 ? -MaxMove : 0, hi = i + 2 == r.Points.Count ? len + MaxMove : len; if (u < lo || u > hi) continue;
                float side = Vector2.Distance(p, a + dir * u); if (side <= Aside && !(by?.D <= side)) by = Make(MathF.Max(side, OnRoad + 0.01f), Math.Clamp(u / len, 0, 1));
            }
        }
        return on ?? by;
    }

    static Vector2? FenceAt(Vector2 p, List<WallEntry> walls)
    {
        foreach (var w in walls.Where(w => w.Barrier is "fence" or "wall"))
            for (int i = 0; i + 1 < w.Points.Count; i++)
                if (Foot(p, P(w.Points[i]), P(w.Points[i + 1])) is var (q, _) && Vector2.Distance(p, q) <= OnFence && P(w.Points[i + 1]) != P(w.Points[i])) return Vector2.Normalize(P(w.Points[i + 1]) - P(w.Points[i]));
        return null;
    }
    static readonly float[] Steps = [0, .. Enumerable.Range(1, MaxMove).SelectMany(i => new float[] { i, -i })];
    static (Vector2 Q, float Y, Vector2 Dir, ResolvedStyle St)? Along(RoadEntry r, ResolvedStyle[] st, float s)
    {
        for (int i = 0; s >= 0 && i + 1 < r.Points.Count && i < st.Length; i++)
        {
            Vector2 a = P(r.Points[i]), b = P(r.Points[i + 1]); float len = Vector2.Distance(a, b);
            if (len > 0 && s <= len + 1e-3f) return (Vector2.Lerp(a, b, s / len), (float)(r.Points[i][1] + (r.Points[i + 1][1] - r.Points[i][1]) * s / len), (b - a) / len, st[i]);
            s -= len;
        }
        return null;
    }
    static (Vector2 Q, float T) Foot(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1); return (a + ab * t, t);
    }

    static bool Driven(RunEntry x) => x.Role != MappingConfig.VisibleRole;

    /// <summary>Führt der Weg vom Tor (<paramref name="s"/> m ab dem Anfang) in beide Richtungen über befahrbare Stücke auf frei befahrbare Straßen?</summary>
    static bool Connects(RoadEntry road, float s, List<RoadEntry> roads)
    {
        bool Leads(bool toEnd)
        {
            var seen = new HashSet<RoadEntry> { road }; var todo = new Stack<(RoadEntry R, bool ToEnd, float From)>(); todo.Push((road, toEnd, s));
            while (todo.TryPop(out var c))
            {
                float at = 0; var arc = new List<float> { 0 };
                for (int i = 1; i < c.R.Points.Count; i++) arc.Add(at += Vector2.Distance(P(c.R.Points[i - 1]), P(c.R.Points[i])));
                var rest = c.R.Runs.Where(x => c.ToEnd ? arc[x.To] > c.From : arc[x.From] < c.From).ToList(); if (!c.ToEnd) rest.Reverse();
                bool open = true;
                foreach (var x in rest) { if (!Driven(x)) { open = false; break; } if (x.Access is null) return true; }
                if (!open || (c.ToEnd ? c.R.End : c.R.Start) is not { Kind: "node", OsmNode: long node }) continue;
                foreach (var o in roads)
                    if (!MapWriter.IsRail(o) && !seen.Contains(o))
                        foreach (bool start in new[] { true, false })
                            if ((start ? o.Start : o.End) is { Kind: "node" } e && e.OsmNode == node && seen.Add(o)) todo.Push((o, start, start ? -1 : float.MaxValue));
            }
            return false;
        }
        return Leads(true) && Leads(false);
    }

    public static Result Apply(Map map, List<GateEntry> gates, Dictionary<string, GateSpec> specs, List<WallEntry> walls, List<RoadEntry> roads,
        Dictionary<RoadEntry, ResolvedStyle[]> styles, IEnumerable<JunctionLane> lanes, List<Curve> fences, Ground ground, List<BuildingEntry>? buildings = null)
    {
        int closed = 0, open = 0, leftOut = 0, elsewhere = 0, blocked = 0; var items = new List<MapItem>(); var done = new List<Vector2>();
        var prefabs = lanes.ToList();
        var boxes = (buildings ?? []).Select(b => { float a = (float)(b.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); return (C: P(b.Center), U: u, L: (float)b.Length / 2, W: (float)b.Width / 2); }).ToList();
        // auf einer Fahrbahn (auch einer Kreuzung) oder in einem Haus? own: die Straße des Tors, deren Rand der Pfosten berühren darf
        bool InWay(Vector2 q, RoadEntry own) => boxes.Any(b => { var d = q - b.C; return MathF.Abs(Vector2.Dot(d, b.U)) < b.L && MathF.Abs(Vector2.Dot(d, new(-b.U.Y, b.U.X))) < b.W; })
            || prefabs.Any(l => Enumerable.Range(0, Math.Max(0, l.Lane.Points.Count - 1)).Any(i => Vector2.Distance(q, Foot(q, P(l.Lane.Points[i]), P(l.Lane.Points[i + 1])).Q) < l.Edge + 0.3f))
            || roads.Any(o => styles.TryGetValue(o, out var st) && Enumerable.Range(0, Math.Min(st.Length, o.Points.Count - 1)).Any(i =>
                Vector2.Distance(q, Foot(q, P(o.Points[i]), P(o.Points[i + 1])).Q) < st[i].Width / 2 + MathF.Abs(st[i].ModelCenter) - (o == own ? 0.1f : 0)));
        foreach (var g in gates)
        {
            var p = P(g.Position);
            bool walk = g.Kind == Turnstile;
            if (walk && RoadAt(p, [], roads, styles, foot: false) is not null) { leftOut++; continue; }
            var path = walk ? RoadAt(p, [], roads, styles, foot: true) : null;
            var on = !walk ? RoadAt(p, walls, roads, styles) : FenceAt(p, walls) is null ? path : null;
            GateSpec? spec; Vector2 at, dir; float y; bool isOpen = false;
            if (on is { } road)
            {
                // Weg quert nur daneben einen Fußweg der Karte: kein Tor darauf
                if (road.Run is { } fr && Headroom.Foot(fr) && !walk && FenceAt(p, walls) is null) { elsewhere++; continue; }
                bool free = !walk && road.Run is { } x && Driven(x) && (x.Access is null && road.St.Secret != true || x.Access is not null && Connects(road.R, road.S, roads));
                if (!specs.TryGetValue(free ? g.Kind + "_open" : g.Kind, out spec)) { leftOut++; continue; }
                // in einer Kreuzung läge es quer über den Armen: auf der Straße aus ihrer Fläche heraus
                bool found = false; at = dir = default; y = 0;
                var tries = new List<GateSpec> { spec }; if (free && specs.TryGetValue(g.Kind + "_open_narrow", out var narrow)) tries.Add(narrow);
                foreach (var one in tries)
                {
                    spec = one;
                    foreach (var (way, hand) in Steps.SelectMany(w => spec.Gate is not null ? new[] { (w, 1), (w, -1) } : [(w, 1)]))
                    {
                        if (Along(road.R, styles[road.R], road.S + way) is not { } h || h.St != road.St) continue;
                        // rechts der Linie: in Fahrtrichtung nach Süden (+z) liegt Westen
                        var right = new Vector2(-h.Dir.Y, h.Dir.X); dir = h.Dir;
                        if (spec.Gate is not null) { right *= hand; dir *= hand; }
                        var mid = h.Q + right * (h.St.ModelCenter * (spec.Gate is not null ? hand : 1));
                        at = mid + right * (spec.Offset + (spec.Beside ? h.St.Width / 2 : 0));
                        y = spec.Beside && ground.At(at) is { } gy && MathF.Abs(gy - h.Y) < 1 ? MathF.Max(gy, h.Y - 0.3f) : h.Y;
                        var c = at;
                        if (spec.Gate is not null)
                        {
                            // linker Pfosten, rechter Pfosten und das aufgeschobene Tor; hand −1: umgedreht, es liegt links der Straße
                            int steps = (int)MathF.Ceiling(spec.Reach - spec.Opening / 2);
                            if (found = Enumerable.Range(0, steps + 1).Select(i => MathF.Min(spec.Opening / 2 + i, spec.Reach)).Prepend(-spec.Opening / 2)
                                .Select(o => mid + right * o)
                                .Concat(Enumerable.Range(1, (int)spec.Swing).Select(k => mid - right * spec.Opening / 2 + h.Dir * (hand * k)))
                                .All(q => !InWay(q, road.R) && !(ground.At(q) is { } gy && MathF.Abs(gy - h.Y) > GateStep))) break;
                            continue;
                        }
                        if (found = !prefabs.Any(l => Enumerable.Range(0, Math.Max(0, l.Lane.Points.Count - 1)).Any(i => Vector2.Distance(c, Foot(c, P(l.Lane.Points[i]), P(l.Lane.Points[i + 1])).Q) < l.Edge + 0.3f))) break;
                    }
                    if (found) break;
                }
                if (!found) { blocked++; continue; }
                isOpen = free;
            }
            else if (FenceAt(p, walls) is { } along && specs.TryGetValue(g.Kind, out spec) && !spec.Beside && ground.At(p) is { } gy
                     && fences.Any(c => Vector2.Distance(p, Foot(p, new(c.Node.Position.X, c.Node.Position.Z), new(c.ForwardNode.Position.X, c.ForwardNode.Position.Z)).Q) < FenceGap + 2))
            {
                dir = new(-along.Y, along.X); at = p + new Vector2(-dir.Y, dir.X) * spec.Offset; y = path is null ? gy : MathF.Max(gy, path.Y);
            }
            else { elsewhere++; continue; }
            if (Junctions.InDepot(at, 0, rows: false) || done.Any(q => Vector2.Distance(q, at) < 2)) { blocked++; continue; }
            done.Add(at); if (isOpen) open++; else closed++;
            float turn = spec.Turn * MathF.PI / 180; var f = new Vector3(dir.X * MathF.Cos(turn) - dir.Y * MathF.Sin(turn), 0, dir.X * MathF.Sin(turn) + dir.Y * MathF.Cos(turn));
            SingleNodeItem it;
            var pos = new Vector3(at.X, y, at.Y);
            if (spec.Gate is { } unit)
            {
                var o = Gate.Add(map, pos, unit, GateType.AlwaysOpen); o.ViewDistance = spec.ViewDistance; it = o;
            }
            else if (spec.Sign is { } sign)
            {
                var s = Sign.Add(map, pos, sign); s.ViewDistance = spec.ViewDistance; if (spec.Look is { } l) s.Look = l; if (spec.Variant is { } v) s.Variant = v; s.ItemFile = ItemFile.Base; it = s;
            }
            else
            {
                var m = Model.Add(map, pos, spec.Model!, spec.Variant ?? "default", spec.Look ?? "default"); m.ViewDistance = spec.ViewDistance; m.ColorVariant = (TruckLib.Nibble)spec.Color; m.ItemFile = ItemFile.Base; it = m;
            }
            it.Node.Rotation = TruckLib.MathEx.GetNodeRotation(f); items.Add(it);
        }
        return new(closed, open, leftOut, elsewhere, blocked, items);
    }
}
