// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Fuß- und Radwege an den Gehweg-Ecken eigener Kreuzungen (<see cref="OwnJunctions"/>): Sie enden an deren Rückseite, auf gleicher Höhe. Sonst liefen sie bis zum
/// Fahrbahnrand unter der Ecke hindurch oder lägen ein paar Zentimeter darauf; längs darüber laufende führt die Ecke weiter.
/// </summary>
internal static class WalkJoins
{
    /// <summary>So viel (m) liegt das Ende eines Wegs unter der Oberseite der Ecke; so steil darf er dorthin steigen, auf höchstens so vielen m.</summary>
    const float Flush = 0.02f, Steep = 0.1f, Ease = 10f;
    /// <summary>So lang (m) bleiben Reststücke mindestens; so weit vor einer Ecke darf ein Weg aufhören, um noch an sie anzuschließen.</summary>
    const float Least = 3f, Reach = 1.5f;
    const float Step = 0.1f;

    static Vector2 V(double[] p) => new((float)p[0], (float)p[2]);
    static float Length(RoadEntry r) { float s = 0; for (int i = 1; i < r.Points.Count; i++) s += Vector2.Distance(V(r.Points[i - 1]), V(r.Points[i])); return s; }

    /// <summary>Nach allen Schritten aufrufen, die Wege an Fahrbahnen heranführen. Rückgabe: Zahl der Anschlüsse.</summary>
    /// <param name="halfWidth">Halbe Breite einer Straße oder eines Wegs.</param>
    public static int Apply(List<RoadEntry> roads, List<(RoadEntry From, RoadEntry To)> pairs, List<JunctionLane> lanes, Func<RunEntry, float> halfWidth)
    {
        int joined = 0;
        foreach (var o in OwnJunctions.Sites.Values.Where(o => o.Walk.Any(w => w)))
        {
            var areas = Enumerable.Range(0, o.Walk.Length).Where(k => o.Walk[k]).Select(k => (K: k, Ring: o.Shape!.WalkArea(k))).ToList();
            bool On(Vector2 q) => areas.Any(a => CarParks.InRing(a.Ring, q));
            double Top(Vector2 q) => MapWriter.PlaneHeight(o.P.NodePos, new(q.X, 0, q.Y)) + o.Shape!.WalkTop(areas.OrderByDescending(a => CarParks.InRing(a.Ring, q)).ThenBy(a => a.Ring.Min(p => Vector2.DistanceSquared(p, q))).First().K, q) - Flush;
            Vector2 lo = new(areas.Min(a => a.Ring.Min(q => q.X)) - Reach, areas.Min(a => a.Ring.Min(q => q.Y)) - Reach), hi = new(areas.Max(a => a.Ring.Max(q => q.X)) + Reach, areas.Max(a => a.Ring.Max(q => q.Y)) + Reach);
            // Fahrbahnen in der Nähe: Unter ihnen bleibt ein Weg, wie er ist
            var streets = new List<(Vector2 A, Vector2 B, float Half)>(); void Street(Vector2 a, Vector2 b, float half) { if (MathF.Min(a.X, b.X) < hi.X + 20 && MathF.Max(a.X, b.X) > lo.X - 20 && MathF.Min(a.Y, b.Y) < hi.Y + 20 && MathF.Max(a.Y, b.Y) > lo.Y - 20) streets.Add((a, b, half)); }
            foreach (var r in roads.Where(r => !MapWriter.IsRail(r))) foreach (var x in r.Runs.Where(x => !Overlaps.IsFoot(x))) for (int i = x.From; i < x.To && i + 1 < r.Points.Count; i++) Street(V(r.Points[i]), V(r.Points[i + 1]), halfWidth(x));
            foreach (var l in lanes) for (int i = 0; i + 1 < l.Lane.Points.Count; i++) Street(V(l.Lane.Points[i]), V(l.Lane.Points[i + 1]), l.Edge);
            bool Under(Vector2 q) => o.Shape!.Inside(q) || streets.Any(s => Apart(q, s.A, s.B) < s.Half + 0.3f);

            foreach (var r in roads.Where(r => !r.Closed && r.Points.Count > 1 && r.Runs.All(x => Overlaps.IsFoot(x) && !x.Bridge && !x.Tunnel)
                && r.Points.Min(p => p[0]) < hi.X && r.Points.Max(p => p[0]) > lo.X && r.Points.Min(p => p[2]) < hi.Y && r.Points.Max(p => p[2]) > lo.Y).ToList())
            {
                // freie Strecke eines Wegs von einer Stelle aus vor (1) oder zurück (-1), höchstens Ease
                float Free(RoadEntry e, float at, int way) { float all = Length(e); for (float s = Step; s < Ease; s += Step) if (at + way * s < 0 || at + way * s > all || Under(Junctions.PointAlong(e, true, at + way * s))) return s - Step; return Ease; }
                bool Fits(float at, int way, float rest) => rest >= Least && Math.Abs(Top(Junctions.PointAlong(r, true, at)) - Junctions.HeightAt(r, true, at)) <= Steep * Free(r, at, way);

                // Er hört knapp vor der Ecke auf: bis auf sie verlängern
                foreach (bool atStart in new[] { true, false })
                {
                    if (pairs.Any(p => atStart ? p.To == r : p.From == r)) continue; var q = V(r.Points[atStart ? 0 : ^1]); var d = Vector2.Normalize(q - Junctions.PointAlong(r, atStart, 2)); if (On(q) || float.IsNaN(d.X)) continue;
                    float hit = Step; while (hit <= Reach && !On(q + d * hit)) hit += Step;
                    if (hit <= Reach && On(q + d * (hit + 0.6f)) && Fits(atStart ? 0 : Length(r), atStart ? 1 : -1, Length(r))) Longer(r, atStart, q + d * (hit + 0.6f), r.Points[atStart ? 0 : ^1][1]);
                }

                // Abschnitte auf den Ecken; was davor und dahinter kommt: 0 Gelände, 1 Fahrbahn, -1 sein Ende
                var at = Enumerable.Range(0, (int)(Length(r) / Step) + 1).Select(i => Junctions.PointAlong(r, true, i * Step)).ToArray(); var spans = new List<(int A, int B)>();
                for (int i = 0; i < at.Length; i++) if (On(at[i])) { if (spans.Count > 0 && (i - spans[^1].B) * Step < 0.5f) spans[^1] = (spans[^1].A, i); else spans.Add((i, i)); }
                int Beside(int i) => i < 0 || i >= at.Length ? -1 : o.Shape!.Inside(at[i]) ? 1 : 0;
                foreach (var (a, b) in Enumerable.Reverse(spans))
                {
                    int before = Beside(a - 3), after = Beside(b + 3); if (before != 0 && after != 0 || (b - a) * Step < 0.5f) continue;
                    // so viel bleibt davor und dahinter; auf der Fahrbahn beginnt der Rest erst 1 m weiter innen
                    float all = Length(r), front = before == 0 ? a * Step : before == 1 ? a * Step - 1 : 0, back = all - (after == 0 ? b * Step : after == 1 ? b * Step + 1 : all);
                    // ein Rest, der auf der Fahrbahn aufhört, ist nie zu sehen
                    if (before == 1 && Enumerable.Range(0, a - 2).All(i => Beside(i) == 1)) front = 0; if (after == 1 && Enumerable.Range(b + 3, at.Length - b - 3).All(i => Beside(i) == 1)) back = 0;
                    if (before == 0 && !Fits(a * Step, -1, front) || after == 0 && !Fits(b * Step, 1, back)) continue;
                    // das neue Ende ohne OSM-Knoten: Hinter Bordstein und Ecke mündet dort keine Straße mehr, die eine Sperrbake bräuchte (DeadEnds)
                    var far = back < Least ? null : new RoadEntry { Id = $"{r.Id}k{joined}", Chain = r.Chain, Piece = r.Piece, Role = r.Role, Start = new EndInfo { Kind = "trimmed" }, End = r.End, Points = [.. r.Points.Select(p => (double[])p.Clone())], Runs = [.. r.Runs.Select(x => x.Span(x.From, x.To))] };
                    for (int i = pairs.Count - 1; i >= 0; i--) if (pairs[i].From == r) { if (far is null) pairs.RemoveAt(i); else pairs[i] = (far, pairs[i].To); }
                    if (far is not null) { Overlaps.CutEnd(far, true, all - back); if (after == 0) End(far, true); roads.Insert(roads.IndexOf(r) + 1, far); }
                    if (front < Least) { roads.Remove(r); pairs.RemoveAll(p => p.To == r); break; }
                    Overlaps.CutEnd(r, false, all - front); r.End = new EndInfo { Kind = "trimmed" }; if (before == 0) End(r, false);
                }

                // Ende an der Rückseite auf Höhe der Ecke, von dort gerade darunter, bis die ganze Stirnseite unter ihr liegt
                void End(RoadEntry e, bool atStart)
                {
                    var q = V(e.Points[atStart ? 0 : ^1]); var d = Vector2.Normalize(q - Junctions.PointAlong(e, atStart, 2)); var side = new Vector2(d.Y, -d.X) * halfWidth(atStart ? e.Runs[0] : e.Runs[^1]);
                    Rise(e, atStart, Top(q) - e.Points[atStart ? 0 : ^1][1], Free(e, atStart ? 0 : Length(e), atStart ? 1 : -1));
                    float under = 0.3f; while (under < 6 && !(On(q + d * under + side) && On(q + d * under - side))) under += Step; if (under >= 6) under = 0.5f;
                    Longer(e, atStart, q + d * under, Top(q + d * under)); joined++;
                }
            }
        }
        return joined;
    }

    /// <summary>
    /// Wege, die an einer eigenen Kreuzung nur eine Zufahrt oder einen Feldweg queren, laufen auf Höhe der Fahrbahn über deren Mündung, statt darunter zu verschwinden.
    /// Rückgabe: Zahl der Mündungen.
    /// </summary>
    public static int Level(List<RoadEntry> roads, Func<RunEntry, float> halfWidth)
    {
        int places = 0;
        foreach (var o in OwnJunctions.Sites.Values.Where(o => Enumerable.Range(2, o.Shape!.Sides.Count).Any(i => OwnJunctions.IsTrackArm(o, i))))
            foreach (var r in roads.Where(r => !r.Closed && r.Points.Count > 1 && r.Runs.All(Overlaps.IsFoot)))
            {
                float far = o.Shape!.Farther * 2 + 5; if (r.Points.Min(p => p[0]) > o.Centre.X + far || r.Points.Max(p => p[0]) < o.Centre.X - far || r.Points.Min(p => p[2]) > o.Centre.Y + far || r.Points.Max(p => p[2]) < o.Centre.Y - far) continue;
                float half = halfWidth(r.Runs[0]), all = Length(r); int n = (int)(all / Step) + 1; var at = Enumerable.Range(0, n).Select(i => Junctions.PointAlong(r, true, i * Step)).ToArray(); var spans = new List<(int A, int B)>();
                for (int i = 0; i < n; i++) if (Vector2.Distance(at[i], o.Centre) < far && OwnJunctions.EntryAt(o, at[i], half) is not null) { if (spans.Count > 0 && i == spans[^1].B + 1) spans[^1] = (spans[^1].A, i); else spans.Add((i, i)); }
                double Top(float s) { var q = Junctions.PointAlong(r, true, s); return MapWriter.PlaneHeight(o.P.NodePos, new(q.X, 0, q.Y)) + OwnShape.Level + Flush; }
                foreach (var (a, b) in Enumerable.Reverse(spans))
                {
                    // nur wer daneben beginnt und aufhört: Wer auf die durchgehende Straße weiterläuft, bleibt unter ihr
                    bool Beside(int i) => i >= 0 && i < n && OwnJunctions.Off(o, at[i]) > half - 0.2f; if ((b - a) * Step < 1.5f || !Beside(a - 1) || !Beside(b + 1)) continue;
                    float from = a * Step, to = b * Step; if (r.Runs.Any(x => (x.Bridge || x.Tunnel) && Arc(r, x.From) < to + Ease && Arc(r, x.To) > from - Ease)) continue; double da = Top(from) - Junctions.HeightAt(r, true, from), db = Top(to) - Junctions.HeightAt(r, true, to); if (Math.Max(Math.Abs(da), Math.Abs(db)) > Steep * Ease) continue;
                    Insert(r, from); Insert(r, to); float s = 0;
                    for (int i = 0; i < r.Points.Count; i++)
                    {
                        if (i > 0) s += Vector2.Distance(V(r.Points[i - 1]), V(r.Points[i])); var p = (double[])r.Points[i].Clone();
                        if (s >= from - 0.6f && s <= to + 0.6f) p[1] = Top(s); else if (s < from) p[1] += da * MathF.Max(0, 1 - (from - s) / Ease); else p[1] += db * MathF.Max(0, 1 - (s - to) / Ease); r.Points[i] = p;
                    }
                    places++;
                }
            }
        return places;
    }

    static float Arc(RoadEntry r, int k) { float s = 0; for (int i = 1; i <= k && i < r.Points.Count; i++) s += Vector2.Distance(V(r.Points[i - 1]), V(r.Points[i])); return s; }

    /// <summary>Punkt an der Stelle s einfügen, wenn dort keiner in der Nähe liegt.</summary>
    static void Insert(RoadEntry r, float at)
    {
        float s = 0; int k = 1; while (k < r.Points.Count - 1 && s + Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k])) < at) s += Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k++]));
        float l = Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k])), t = at - s;
        if (t < MapWriter.MinSegment && t >= 0.6f && k > 1) r.Points[k - 1] = Along(r, k, t / l); else if (l - t < MapWriter.MinSegment && l - t >= 0.6f && k < r.Points.Count - 1) r.Points[k] = Along(r, k, t / l);
        else if (t >= MapWriter.MinSegment && l - t >= MapWriter.MinSegment) { r.Points.Insert(k, Along(r, k, t / l)); r.Runs = [.. r.Runs.Select(x => x.Span(x.From >= k ? x.From + 1 : x.From, x.To >= k ? x.To + 1 : x.To))]; }
    }
    static double[] Along(RoadEntry r, int k, float t) => [.. r.Points[k - 1].Zip(r.Points[k], (a, b) => a + (b - a) * t)];

    /// <summary>Das Ende eines Wegs um <paramref name="dy"/> heben, über <paramref name="reach"/> m auslaufend; dahinter bleibt er.</summary>
    static void Rise(RoadEntry r, bool atStart, double dy, float reach)
    {
        if (!atStart) Connector.Reverse(r); reach = MathF.Min(reach, Length(r));
        // ein Punkt an der Stelle, an der es ausläuft
        float s = 0; int k = 1; while (k < r.Points.Count && s + Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k])) < reach) s += Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k++]));
        if (k < r.Points.Count && Vector2.Distance(V(r.Points[k - 1]), V(r.Points[k])) is var l && reach - s >= MapWriter.MinSegment && l - (reach - s) >= MapWriter.MinSegment)
        {
            double t = (reach - s) / l; r.Points.Insert(k, [.. r.Points[k - 1].Zip(r.Points[k], (a, b) => a + (b - a) * t)]);
            r.Runs = [.. r.Runs.Select(x => x.Span(x.From >= k ? x.From + 1 : x.From, x.To >= k ? x.To + 1 : x.To))];
        }
        s = 0; for (int i = 0; i < r.Points.Count; i++) { if (i > 0) s += Vector2.Distance(V(r.Points[i - 1]), V(r.Points[i])); if (s >= reach) break; var p = (double[])r.Points[i].Clone(); p[1] += dy * (1 - s / reach); r.Points[i] = p; }
        if (!atStart) Connector.Reverse(r);
    }

    /// <summary>Einen Weg an einem Ende gerade bis <paramref name="to"/> verlängern.</summary>
    static void Longer(RoadEntry r, bool atStart, Vector2 to, double y)
    {
        double[] p = [to.X, y, to.Y];
        if (Vector2.Distance(V(r.Points[atStart ? 0 : ^1]), to) < 1.5f) r.Points[atStart ? 0 : ^1] = p;
        else if (atStart) { r.Points.Insert(0, p); r.Runs = [.. r.Runs.Select((x, k) => x.Span(k == 0 ? 0 : x.From + 1, x.To + 1))]; }
        else { r.Points.Add(p); r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, r.Points.Count - 1); }
        r.LengthM = Length(r);
    }

    static float Apart(Vector2 q, Vector2 a, Vector2 b) => Vector2.Distance(q, a + (b - a) * Math.Clamp(Vector2.Dot(q - a, b - a) / MathF.Max((b - a).LengthSquared(), 1e-6f), 0, 1));
}
