// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.Models.Ppd;

namespace Osm2Ets.Writer;

/// <summary>
/// Firmen mit einem großen Haus, für das ETS2 ein Depot mit eigenem Haus hat (<see cref="DepotDef.Body"/>: Möbelhaus, Gießerei): Das Depot kommt
/// an die Stelle des Gebäudes aus OSM, gerade zu ihm und mit der Ladenfront zum Parkplatz – statt daneben oder zum Teil darauf. Das Gebäude
/// selbst entfällt. Die Zufahrt führt von einer Straße auf der Fläche (Einmündung) oder über die Straße hinein zu einem der Tore, in Bögen.
/// </summary>
public static partial class Junctions
{
    /// <summary>Gebäude, an dessen Stelle das Depot kommt: OSM-Kennung, Rechteck seines größten Teils, Seite mit Parkplatz oder Straße, alle Teile.</summary>
    private sealed record Original(string Osm, Yards.Box Box, Vector2? Door, List<BuildingEntry> Parts)
    {
        public float Area => (float)Parts.Sum(b => b.Area);
    }

    /// <summary>So weit (m) darf das Haus des Depots neben dem aus OSM stehen; Schrittweite der Suche.</summary>
    public const float HouseShift = 40f, HouseStep = 2f;
    /// <summary>Zufahrt: gerade ab der Straße bzw. vor dem Tor (m), kleinster Radius, größter Knick zwischen beiden (Grad), größte Länge.</summary>
    public const float HouseLead = 12f, HouseGateLead = 8f, HouseCurve = 12f, HouseTurn = 75f, HouseReach = 90f;
    /// <summary>Wertung (m Abstand vom Gebäude aus OSM) je Meter Zufahrt, je 57° Knick, je m² eines anderen Gebäudes darunter, je Stufe in der Liste.</summary>
    const float HouseWay = 0.3f, HouseBend = 20f, HouseOther = 0.02f, HouseRank = 10f;

    private static Original? OriginalOf(List<Vector2> poly)
    {
        var g = GarageBuildings.Where(b => b.Length > 0 && b.Width > 0 && Inside(new((float)b.Center[0], (float)b.Center[1]), poly))
            .GroupBy(b => b.Osm.Split('/')[0]).MaxBy(x => x.Sum(b => b.Area));
        if (g is null) return null;
        var top = g.MaxBy(b => b.Area)!; float a = (float)(top.Angle * Math.PI / 180);
        var box = new Yards.Box(new((float)top.Center[0], (float)top.Center[1]), new(MathF.Cos(a), MathF.Sin(a)), (float)top.Length / 2, (float)top.Width / 2);
        // die Seite, vor der der Parkplatz oder die Straße liegt
        Vector2? door = null;
        if (OsmBuildings.MarketDoorOf(top, CarParkAreas) is { } at && at - box.C is var d && d.LengthSquared() > 1)
        {
            float u = Vector2.Dot(d, box.U) / box.HL, v = Vector2.Dot(d, box.V) / box.HW;
            door = MathF.Abs(u) > MathF.Abs(v) ? box.U * MathF.Sign(u) : box.V * MathF.Sign(v);
        }
        return new(g.Key, box, door, [.. g]);
    }

    /// <summary>Verschiebungen (m) längs der Achsen des Gebäudes, nach Weite geordnet.</summary>
    static readonly (float A, float B, float D)[] HouseShifts = [.. from a in Enumerable.Range(-(int)(HouseShift / HouseStep), 2 * (int)(HouseShift / HouseStep) + 1)
                                                                     from b in Enumerable.Range(-(int)(HouseShift / HouseStep), 2 * (int)(HouseShift / HouseStep) + 1)
                                                                     let d = MathF.Sqrt(a * a + b * b) * HouseStep where d <= HouseShift orderby d select (a * HouseStep, b * HouseStep, d)];

    /// <summary>Weg von <paramref name="p"/> (Richtung <paramref name="dir"/>, <paramref name="lead"/> m gerade) zum Tor <paramref name="e"/> (aus dem
    /// Depot heraus <paramref name="outW"/>, davor <see cref="HouseGateLead"/> m gerade), dazwischen ein Bogen: die Punkte nach p, Länge und Knick
    /// (rad); null, wenn der Bogen zu eng wäre.</summary>
    internal static (Vector2[] Path, float Length, float Turn)? PathToGate(Vector2 p, Vector2 dir, float lead, Vector2 e, Vector2 outW)
    {
        var a = p + dir * lead; var b = e + outW * HouseGateLead; var s = b - a; float l = s.Length();
        if (l < 1) return Vector2.Dot(dir, -outW) > 0.99f ? ([e], Vector2.Distance(p, e), 0) : null;
        float k1 = MathF.Abs(GapAngle(dir, s / l)), k2 = MathF.Abs(GapAngle(s / l, -outW)), most = HouseTurn * MathF.PI / 180;
        if (k1 > most || k2 > most) return null;
        if (k1 + k2 < 0.1f) return ([e], Vector2.Distance(p, e), k1 + k2);
        // Hermite-Bogen von a nach b; Radius aus drei Nachbarpunkten
        int n = Math.Max(3, (int)MathF.Round(l / 5)) ; var pts = new List<Vector2>(); const int Fine = 4;
        Vector2 H(float t) { float t2 = t * t, t3 = t2 * t; return (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * l * dir + (-2 * t3 + 3 * t2) * b - (t3 - t2) * l * outW; }
        var q = Enumerable.Range(0, n * Fine + 1).Select(i => H(i / (float)(n * Fine))).ToArray(); float len = 0;
        for (int i = 1; i < q.Length; i++)
        {
            len += Vector2.Distance(q[i - 1], q[i]);
            if (i + 1 == q.Length) break;
            var u = q[i] - q[i - 1]; var v = q[i + 1] - q[i]; float turn = MathF.Abs(GapAngle(u, v));
            if (turn > 1e-4f && (u.Length() + v.Length()) / 2 / turn < HouseCurve) return null;
        }
        if (lead > 0.5f) pts.Add(a);
        for (int i = 1; i < n; i++) pts.Add(q[i * Fine]);
        pts.Add(b); pts.Add(e);
        return ([.. pts], lead + len + HouseGateLead, k1 + k2);
    }

    /// <summary>
    /// Beste Stelle für eines der Depots mit eigenem Haus (<paramref name="defs"/>, bevorzugte zuerst): das Haus möglichst dort, wo das Gebäude aus
    /// OSM steht, gerade zu ihm; der Umriss auf der Fläche, frei von bleibenden Straßen, das Gelände eben genug (wie <see cref="BestDepotSpot"/>).
    /// </summary>
    private static (DepotDef Def, Spot Spot, Original Of)? HouseSpot(List<RoadEntry> roads, List<Vector2> poly, IReadOnlyList<DepotDef> defs, Dictionary<DepotDef, DepotShape> shapes,
        Dictionary<(int, int), List<(Vector2 P, float Clear, RoadEntry? Road)>> grid, List<List<Vector2>> stations, TerrainGridEntry? dem, bool gated, string label)
    {
        if (defs.Count == 0 || OriginalOf(poly) is not { } of) return null;
        var yields = new Dictionary<RoadEntry, bool>();
        bool Yield(RoadEntry? x) => x is not null && (yields.TryGetValue(x, out var y) ? y : yields[x] = Yields(x, poly, roads, gated));
        bool Cleared(RoadEntry? x) => Yield(x) && x!.Runs.All(q => q.Highway == "service" || DepotMinor(q));
        // nur Straßen, die auf der Fläche weiterführen, nicht die eines Nachbarn entlang der Grenze
        var gates = gated ? GateRoads(roads, poly).Where(g => Yield(g.R) || g.R.Points.Any(q => PolyDepth(P(q), poly) >= GateDepth)).ToList() : [];
        var tees = TeePlaces(roads, poly, gated);
        float px0 = poly.Min(v => v.X) - 60, px1 = poly.Max(v => v.X) + 60, pz0 = poly.Min(v => v.Y) - 60, pz1 = poly.Max(v => v.Y) + 60;
        var lots = LotsNear(px0, px1, pz0, pz1);
        var others = GarageBuildings.Where(b => b.Osm.Split('/')[0] != of.Osm && b.Center[0] > px0 && b.Center[0] < px1 && b.Center[1] > pz0 && b.Center[1] < pz1).ToList();
        (DepotDef Def, Spot Spot, Original Of)? best = null; float bestScore = float.MaxValue; int rank = -1;
        var why = DepotDebug ? new Dictionary<string, int>() : null;
        void No(string k) { if (why is not null) why[k] = why.GetValueOrDefault(k) + 1; }
        foreach (var group in defs.Where(d => shapes.ContainsKey(d) && of.Area >= d.Least).GroupBy(d => d.Prefab.Unit))
        {
            rank++;
            var def = group.First(); var outline = shapes[def].Outline; var (bx0, bz0, bx1, bz1) = def.Body!.Value;
            var mid = new Vector2(bx0 + bx1, bz0 + bz1) / 2; var half = new Vector2(bx1 - bx0, bz1 - bz0) / 2;
            var local = new List<Vector2>(); var ol = outline.ToList();
            for (float x = ol.Min(v => v.X) + 4; x < ol.Max(v => v.X); x += 8) for (float z = ol.Min(v => v.Y) + 4; z < ol.Max(v => v.Y); z += 8) if (Inside(new(x, z), ol)) local.Add(new(x, z));
            for (int k = 0; k < 4; k++)
            {
                float th = MathF.Atan2(of.Box.U.Y, of.Box.U.X) + k * MathF.PI / 2; Vector2 ux = Rot(th, Vector2.UnitX), uz = Rot(th, Vector2.UnitY); var c0 = of.Box.C;
                if (def.Front is { } f)
                {
                    var fw = Rot(th, f);
                    if (of.Door is { } door && Vector2.Dot(fw, door) < 0.7f) continue;
                    // Ladenfront bündig mit der des Gebäudes
                    c0 += fw * (MathF.Abs(Vector2.Dot(fw, of.Box.U)) * of.Box.HL + MathF.Abs(Vector2.Dot(fw, of.Box.V)) * of.Box.HW - MathF.Abs(f.X) * half.X - MathF.Abs(f.Y) * half.Y);
                }
                foreach (var (sa, sb, sd) in HouseShifts)
                {
                    float score = sd + rank * HouseRank;
                    if (score >= bestScore) break;
                    var at = c0 + ux * sa + uz * sb;
                    Vector2 W(Vector2 v) => at + Rot(th, v - mid);
                    var zone = outline.Select(W).ToArray();
                    int inside = 0; var samples = local.Select(W).ToList();
                    foreach (var s in samples) if (Inside(s, poly)) inside++;
                    if (inside < DepotInside * samples.Count) { No("nicht auf der Fläche"); continue; }
                    score += 200f * (1 - (float)inside / samples.Count);
                    if (score >= bestScore) { No("schlechter"); continue; }
                    if (RoadHit(zone, grid, default, 0, default, Yield)) { No("Straße im Depot"); continue; }
                    var ring = zone.ToList(); bool onLot = false;
                    foreach (var (area, pts) in lots)
                    {
                        float on = pts.Count(q => Inside(q, ring)) / (float)pts.Length;
                        onLot |= on > LotShare && area >= LotKeep && area * (1 - on) < LotRest;
                        score += LotPenalty * on;
                    }
                    if (onLot) { No("auf einem Parkplatz"); continue; }
                    foreach (var b in others) score += HouseOther * OsmBuildings.Overlap(ring, b);
                    if (score >= bestScore) { No("schlechter"); continue; }
                    if (stations.Any(st => samples.Any(s => Inside(s, st)) || st.Any(v => Inside(v, ring)))) { No("Tank-/Rastanlage"); continue; }
                    var hs = dem is null ? [] : samples.Select(s => dem.HeightAt(s.X, s.Y)).Where(h => !float.IsNaN(h)).ToList();
                    if (hs.Count > 0)
                    {
                        if (hs.Max() - hs.Min() > DepotMaxRelief + MainSideRelief) { No($"Gelände {hs.Max() - hs.Min():0} m"); continue; }
                        score += ReliefPenalty * MathF.Max(0, hs.Max() - hs.Min() - DepotGoodRelief);
                    }
                    if (score >= bestScore) { No("schlechter"); continue; }
                    // die Zufahrt: zu jedem Tor von einer Einmündung oder über eine Straße hinein
                    foreach (var d in group)
                    {
                        var e = W(shapes[d].Entrance); var outW = Rot(th, shapes[d].Out);
                        void Way(RoadEntry r, double s, bool tee, bool atStart, Vector2 p, Vector2 dir, float lead, float y, float extra)
                        {
                            float dist = Vector2.Distance(p, e);
                            if (dist > HouseReach || Vector2.Dot(p - e, outW) < HouseGateLead - 1 || score + extra + HouseWay * dist >= bestScore) return;
                            if (PathToGate(p, dir, lead, e, outW) is not { } way) { No("Zufahrt zu eng"); return; }
                            if (tee && way.Length < DepotAccess - 0.5f) { No("Zufahrt zu kurz"); return; }
                            float sc = score + extra + HouseWay * way.Length + HouseBend * way.Turn;
                            if (sc >= bestScore) return;
                            if (hs.Count > 0 && MathF.Abs(hs.Average() - y) > DepotMaxOffset + MainSideRelief / 2) { No("Höhe der Zufahrt"); return; }
                            // die Straße selbst hält Abstand: bei einer Einmündung ganz, sonst der Teil, der bleibt
                            double len = Interchanges.ArcLengthOf(r), from = tee || atStart ? 0 : s, to = tee || !atStart ? len : s;
                            for (double t = from; t <= to; t += 2)
                            {
                                var q = PointAlong(r, true, (float)t);
                                if (Inside(q, ring) || DistToPoly(q, ring) < DepotRoadClear) { No("Zufahrtsstraße im Depot"); return; }
                            }
                            var a = p; bool first = true;
                            foreach (var q in way.Path)
                            {
                                if (q != e && Vector2.Distance(q, e) > 3 && (Inside(q, ring) || DistToPoly(q, ring) < 3) || !first && gated && q != e && PolyDepth(q, poly) < 0) { No("Zufahrt durchs Depot"); return; }
                                if (Vector2.Distance(a, q) > 0.5f && CorridorHit(Corridor(a, q, 5f), grid, x => x == r || Cleared(x))) { No("Straße kreuzt die Zufahrt"); return; }
                                a = q; first = false;
                            }
                            if (tee && CorridorHit(Corridor(p, p + dir * HouseLead, DepotTeeHalf), grid, x => x == r || Cleared(x))) { No("Kreuzung an der Einmündung"); return; }
                            bestScore = sc;
                            best = (d, new Spot(r, s, !tee, atStart, 0, -outW, zone, y, sc) { Inside = (float)inside / samples.Count, EntranceAt = e, Path = tee ? way.Path : null, Link = tee ? null : way.Path }, of);
                        }
                        foreach (var t in tees)
                            if (Vector2.DistanceSquared(t.P, e) < HouseReach * HouseReach)
                                Way(t.R, t.S, true, false, t.P, Vector2.Dot(e - t.P, t.N) > 0 ? t.N : -t.N, HouseLead, t.Y, HostPenalty(t.R, t.S, false));
                        foreach (var (r, keepStart, _) in gates)
                        {
                            // die Straße hinein bleibt bis s und führt von dort zum Tor; kurz vor ihrem Ende übernimmt die Zufahrt ab dort
                            double len = Interchanges.ArcLengthOf(r);
                            for (double t = Math.Min(HouseLead, len); ; t = Math.Min(t + LinkStep, len))
                            {
                                double s = keepStart ? t : len - t; var p = PointAlong(r, true, (float)s);
                                var tan = PointAlong(r, true, (float)Math.Min(len, s + 1)) - PointAlong(r, true, (float)Math.Max(0, s - 1));
                                if (tan.LengthSquared() > 1e-4f) Way(r, s, false, keepStart, p, Vector2.Normalize(keepStart ? tan : -tan), 0, HeightAt(r, true, (float)s), WayPenalty * (float)(len - t));
                                if (t >= len) break;
                            }
                        }
                    }
                }
            }
        }
        if (why is not null) Console.Error.WriteLine($"HOUSEDBG {label} {of.Osm} {of.Area:0} m², Tür {of.Door} ({(best is null ? "nichts" : $"{best.Value.Def.Prefab.Unit} Tor {best.Value.Def.Entrance}, Wertung {bestScore:0}, {best.Value.Spot.Host.Id} s={best.Value.Spot.S:0}, Tor bei {best.Value.Spot.EntranceAt}")}): "
            + $"{tees.Count} Einmündungen, {gates.Count} Straßen hinein; " + string.Join("; ", why.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"{kv.Key} {kv.Value}")));
        return best;
    }

    /// <summary>Stellen für eine Einmündung bei der Fläche (alle 2 m): Zweirichtungsstraße 1+1 des Navi-Netzes, dort gerade und ohne Brücke, mit Platz
    /// bis zur nächsten Kreuzung; führt eine Straße in die Fläche, nur auf ihr (<see cref="GateDepth"/>), Service-Wege nur bei der Fläche.</summary>
    private static List<(RoadEntry R, double S, Vector2 P, Vector2 N, float Y)> TeePlaces(List<RoadEntry> roads, List<Vector2> poly, bool gated)
    {
        var ends = new Dictionary<long, List<RoadEntry>>(); var res = new List<(RoadEntry, double, Vector2, Vector2, float)>();
        foreach (var r in roads)
            foreach (var e in new[] { r.Start, r.End })
                if (e?.OsmNode is long id) (ends.TryGetValue(id, out var l) ? l : ends[id] = []).Add(r);
        const float Main = 18f;      // durchgehende Arme der kleinen Einmündung
        foreach (var r in roads)
        {
            if (r.Closed || r.Points.Count < 2 || MapWriter.IsRail(r) || r.Role == MappingConfig.VisibleRole || r.Runs.Any(x => x.Access is not null || x.Oneway || DepotMinor(x))) continue;
            if (r.Points.All(q => DistToPoly(P(q), poly) > HouseReach && !Inside(P(q), poly))) continue;
            double len = Interchanges.ArcLengthOf(r); float a = NeedRoom(r.Start, ends), b = NeedRoom(r.End, ends);
            for (double s = a; s <= len - b; s += 2)
            {
                var run = RunAtArc(r, s);
                if (Class21(run) != 1 || run.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link") continue;
                if (new[] { -Main, 0f, Main }.Any(o => RunAtArc(r, Math.Clamp(s + o, 0, len)) is { Bridge: true } or { Tunnel: true })) continue;
                var p = PointAlong(r, true, (float)s); float depth = PolyDepth(p, poly);
                if (gated ? depth < GateDepth : depth < (run.Highway == "service" ? -15 : -40)) continue;
                var d0 = p - PointAlong(r, true, (float)Math.Max(0, s - Main)); var d1 = PointAlong(r, true, (float)Math.Min(len, s + Main)) - p;
                if (d0.LengthSquared() < 1 || d1.LengthSquared() < 1 || MathF.Abs(GapAngle(d0, d1)) > StraightThroughDeg * MathF.PI / 180) continue;
                var t = Vector2.Normalize(Vector2.Normalize(d0) + Vector2.Normalize(d1));
                res.Add((r, s, p, new(-t.Y, t.X), HeightAt(r, true, (float)s)));
            }
        }
        return res;
    }

    /// <summary>Platz (m) für eine Einmündung ab dem Ende einer Straße: an einer Kreuzung mit Prefab mehr als an einem freien Ende.</summary>
    private static float NeedRoom(EndInfo? e, Dictionary<long, List<RoadEntry>> ends) =>
        e?.OsmNode is long id && ends.TryGetValue(id, out var l) && l.Count >= 3 && l.Count(r => r.Runs.All(x => !DepotMinor(x))) >= 3 ? DepotNeedPrefab : GasNeedFree;
}
