using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Nebenstraßen (Wege, Zufahrten, kleine Straßen) seitlich von Autobahnen, Rampen und
/// Anschluss-Prefabs wegschieben, wenn ihre Fahrbahnen sich überdecken – etwa nachdem eine Rampe
/// in einem Bogen in ihr Prefab geführt wurde. Nur nicht verbundene Straßen auf gleicher Höhe;
/// angeschlossene Enden bleiben liegen (Verschiebung läuft zu ihnen hin aus).
/// Aus: OSM2ETS_NO_MINOR_PUSH=1.
/// </summary>
public static class MinorPush
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_MINOR_PUSH") != "1";
    public const float Gap = 0.5f;        // Luft zwischen den Modellrändern (m)
    /// <summary>Feldwege neben Straßen: sichtbarer Grünstreifen zwischen den Modellrändern (m).</summary>
    public const float TrackGap = 2.5f;
    public const float MaxPush = 12f;     // mehr nicht (sonst eher falsche Zuordnung)
    public const float MaxPushWalk = 5f;  // Gehwege: höchstens so weit
    public const float Taper = 40f;
    public static float Sample = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_PUSH_SAMPLE"), System.Globalization.CultureInfo.InvariantCulture, out var sp) ? sp : 8f; // Punktabstand der Nebenstraßen beim Prüfen (m)
    /// <summary>Seitenwechsel nur, wenn so viel vom Weg neben der Straße (Anteil der Punkte) eingeengt ist.</summary>
    public const float FlipShare = 0.25f;
    public const float MaxPushFlip = 20f; // auf die andere Seite einer Straße (Spalt zwischen zwei Rampen)       // Ein-/Auslauf der Verschiebung entlang der Straße (m)
    public static float MaxDz = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_PUSH_MAXDZ"), System.Globalization.CultureInfo.InvariantCulture, out var md) ? md : 6f;        // nur bei Höhenunterschied darunter (OSM2ETS_PUSH_MAXDZ)
    public const float Slope = 1.5f;      // Böschung zwischen den Rändern: so viele m Breite je m Höhe

    /// <summary>Auslauf der Verschiebung von Nebenstraßen an Kreuzungs-Prefabs (m); aus: OSM2ETS_PUSH_PREFABENDS=0.</summary>
    public const float PrefabTaper = 25f;
    public static bool PrefabEnds = Environment.GetEnvironmentVariable("OSM2ETS_PUSH_PREFABENDS") != "0";

    public const float MinParallel = 0.87f;  // |cos| des Winkels zur großen Straße (≤ 30°)
    public static int Moved;

    private static bool IsMajor(RoadEntry r) =>
        r.Runs.Any(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link");

    private static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);

    /// <summary>Feld-/Fußwege usw.: werden zuletzt von allen übrigen Straßen weggeschoben (tracks: true),
    /// damit z. B. ein Feldweg neben einer Zufahrt nicht auf deren Fahrbahn liegt.</summary>
    /// <summary>Strecke (m) um einen gemeinsamen Knoten, in der ein angeschlossener Weg nicht geschoben wird.</summary>
    public const float ConnectedFree = 12f;
    static bool NearSharedEnd(RoadEntry r, RoadEntry o, Vector2 p, float dist)
    {
        foreach (var (e, q) in new[] { (r.Start, r.Points[0]), (r.End, r.Points[^1]) })
            if (e?.Kind == "node" && e.OsmNode is long id && (o.Start?.OsmNode == id || o.End?.OsmNode == id)
                && Vector2.Distance(p, new Vector2((float)q[0], (float)q[2])) < dist) return true;
        return false;
    }
    /// <summary>Setzt der Weg <paramref name="r"/> die Straße <paramref name="o"/> an deren Ende geradeaus fort, ohne dass beide einen Knoten teilen (Fußwege haben an
    /// Feldwegen eigene)? Dann ist er in der Nähe dieses Endes angeschlossen – weggeschoben, lief er neben ihr aus.</summary>
    static bool GoesOnFrom(RoadEntry r, RoadEntry o, Vector2 p)
    {
        // Ende und Richtung hinaus
        static (Vector2 P, Vector2 Out) End(RoadEntry e, bool start) => start ? (P(e.Points[0]), Vector2.Normalize(P(e.Points[0]) - P(e.Points[1]))) : (P(e.Points[^1]), Vector2.Normalize(P(e.Points[^1]) - P(e.Points[^2])));
        foreach (bool a in new[] { true, false })
        {
            if ((a ? r.Start : r.End)?.Kind != "cut") continue;
            var me = End(r, a); if (Vector2.Distance(p, me.P) >= ConnectedFree) continue;
            foreach (bool b in new[] { true, false })
                if (End(o, b) is var end && Vector2.Distance(me.P, end.P) < 1 && Vector2.Dot(me.Out, end.Out) < -MinParallel) return true;
        }
        return false;
    }
    static float DistTo(Vector2 p, Vector2 a, Vector2 b) { var d = b - a; float l = d.LengthSquared(); return Vector2.Distance(p, l < 1e-6f ? a : a + d * Math.Clamp(Vector2.Dot(p - a, d) / l, 0, 1)); }
    private static bool IsMinor(RoadEntry r) => r.Runs.All(Junctions.IsMinorWay);

    private static bool IsMain(RoadEntry r) => r.Runs.Any(x => x.Highway is "motorway" or "trunk");
    private static bool IsLinkOnly(RoadEntry r) => r.Runs.All(x => x.Highway is "motorway_link" or "trunk_link");

    /// <summary>Rampen von Hauptfahrbahnen wegschieben (aus: OSM2ETS_NO_LINK_PUSH=1). In OSM ist eine
    /// Rampe getrennt eingezeichnet, solange eine Sperrfläche sie von der Autobahn trennt – oft nur
    /// 8 m Linienabstand, zu wenig für die Modelle (A 9 bei z −2530: 185 m² Überdeckung).</summary>
    public static bool LinkPush = Environment.GetEnvironmentVariable("OSM2ETS_NO_LINK_PUSH") != "1";

    /// <param name="junctions">Spurmitten der Kreuzungs-Prefabs: Feld- und Fußwege, die neben der Straße laufen, halten auch dort Abstand
    /// von der Fahrbahn; nicht die Wege, die an der Kreuzung hängen (ihre eigene Spur schöbe sie gleich dahinter hin und her).</param>
    public static void Apply(List<RoadEntry> roads, Func<RunEntry, (float HalfWidth, float Center)> style,
                             List<(Vector3[] Nodes, float HalfWidth)> prefabs, List<string> warnings, bool links = false, bool tracks = false, List<JunctionLane>? junctions = null)
    {
        Moved = 0;
        float gap = tracks ? TrackGap : Gap;
        if (links && !LinkPush) return;
        if (!Enabled) return;
        // Hindernisse: Segmente großer Straßen (Mitte des Modells) und Prefab-Sterne
        var obs = new List<(Vector2 A, Vector2 B, float Hw, float Y, RoadEntry? R)>();
        foreach (var r in roads.Where(x => tracks ? !IsMinor(x) : links ? IsMain(x) : IsMajor(x)))
            for (int i = 0; i < r.Points.Count - 1; i++)
            {
                var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
                var (hw, c) = style(run);
                var a = P(r.Points[i]); var b = P(r.Points[i + 1]);
                var d = b - a; if (d.LengthSquared() < 1e-6f) continue;
                var sh = new Vector2(-d.Y, d.X) / d.Length() * c;
                obs.Add((a + sh, b + sh, hw, (float)(r.Points[i][1] + r.Points[i + 1][1]) / 2, r));
            }
        var armsOf = new Dictionary<RoadEntry, HashSet<RoadEntry>>();
        if (tracks)
            foreach (var (r, edge, arms) in junctions ?? [])
            {
                if (arms is not null) armsOf[r] = arms;
                for (int i = 0; i < r.Points.Count - 1; i++)
                    if (Vector2.Distance(P(r.Points[i]), P(r.Points[i + 1])) > 0.01f)
                        obs.Add((P(r.Points[i]), P(r.Points[i + 1]), edge, (float)(r.Points[i][1] + r.Points[i + 1][1]) / 2, r));
            }
        foreach (var (nodes, hw) in links || tracks ? [] : prefabs)
        {
            var c = nodes.Aggregate(Vector3.Zero, (s, v) => s + v) / nodes.Length;
            foreach (var n in nodes) obs.Add((new Vector2(n.X, n.Z), new Vector2(c.X, c.Z), hw, (n.Y + c.Y) / 2, null));
        }
        // Gitter
        const float cell = 40f;
        var grid = new Dictionary<(int, int), List<int>>();
        for (int k = 0; k < obs.Count; k++)
        {
            var o = obs[k]; float pad = o.Hw + 15;
            for (int x = (int)MathF.Floor((MathF.Min(o.A.X, o.B.X) - pad) / cell); x <= (int)MathF.Floor((MathF.Max(o.A.X, o.B.X) + pad) / cell); x++)
                for (int z = (int)MathF.Floor((MathF.Min(o.A.Y, o.B.Y) - pad) / cell); z <= (int)MathF.Floor((MathF.Max(o.A.Y, o.B.Y) + pad) / cell); z++)
                    (grid.TryGetValue((x, z), out var l) ? l : grid[(x, z)] = []).Add(k);
        }
        var nodeOf = (RoadEntry r) => new[] { r.Start, r.End }.Where(e => e?.Kind == "node" && e.OsmNode is long).Select(e => e!.OsmNode!.Value).ToHashSet();
        float maxShift = 0;
        foreach (var r in roads)
        {
            if ((tracks ? !IsMinor(r) : links ? !IsLinkOnly(r) : IsMajor(r)) || r.Points.Count < 2) continue;
            // eigene Gehwege liegen am Fahrbahnrand: nur so weit, dass sie nicht auf der Fahrbahn liegen (wo die Straße in der Karte neben
            // ihrer Linie verläuft, etwa vor einer Kreuzung)
            bool walk = tracks && r.Runs.All(x => x.Service == "sidewalk");
            gap = walk ? 0 : tracks ? TrackGap : Gap;
            var mine = nodeOf(r);
            // ein abgeschnittenes Ende liegt auf einer großen Straße (gesperrte Zufahrt): Sie ist angeschlossen und wird später bis zum Rand
            // gekürzt; hier von ihr weggeschoben, bekam eine Verbindung zwischen zwei Rampen zwei Schlenker nach verschiedenen Seiten
            var onto = new HashSet<RoadEntry>();
            if (!links && !tracks)
                foreach (var (e, q, hw) in new[] { (r.Start, P(r.Points[0]), style(r.Runs[0]).HalfWidth), (r.End, P(r.Points[^1]), style(r.Runs[^1]).HalfWidth) })
                    if (e?.Kind == "cut" && grid.TryGetValue(((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell)), out var close))
                        foreach (var o in close.Select(k => obs[k]))
                            if (o.R is not null && DistTo(q, o.A, o.B) < o.Hw + hw) onto.Add(o.R);
            int n = r.Points.Count;
            var push = new Vector2[n];
            bool any = false;
            // Seite je großer Straße einheitlich wählen (Mehrheit der nahen Punkte), sonst würden
            // einzelne Punkte auf die andere Seite gedrückt und der Weg kreuzte die Straße
            var sideSum = new Dictionary<object, float>();
            // Durchgang 1 prüft, ob die gewählte Seite in ein anderes Hindernis drückt (Weg im
            // Spalt zwischen zwei Rampen); dann weicht er dieser Straße auf die andere Seite aus – aber nur, wenn
            // Durchgang 2 dort weniger Engstellen findet (ein Fußweg neben einer Straße mit zwei Fahrbahnen lief sonst
            // wegen einer einzigen Engstelle auf ganzer Länge zwischen oder hinter den Fahrbahnen)
            var conflict = new Dictionary<object, int>(); bool pinned = r.Start?.Kind == "node" || r.End?.Kind == "node";
            var flipped = new HashSet<object>();
            Dictionary<object, int>? before = null;
            for (int pass = 0; pass < 4; pass++)
            {
            if (pass == 2)
            {
                foreach (var (id, c) in conflict)
                    // nie über ein Gleis hinweg auf dessen andere Seite (der Weg kreuzte es sonst)
                    // und nicht wegen einer Engstelle auf einem langen Weg: der läge sonst auf ganzer Länge auf der falschen Seite
                    // und kreuzte die Straße an beiden Enden
                    if (!walk && c > 0 && sideSum.TryGetValue(id, out var sv0) && sv0 != 0 && c >= FlipShare * MathF.Abs(sv0) && !(id is RoadEntry rr && (MapWriter.IsRail(rr) || rr.Id == BridgeBodies.JunctionLineId)))
                    { sideSum[id] = -sv0; flipped.Add(id); }
                if (flipped.Count == 0) continue;
                before = conflict; conflict = [];
            }
            if (pass == 3 && before is not null)
                foreach (var id in flipped.ToList())
                {
                    if (conflict.GetValueOrDefault(id) < before[id]) continue;
                    sideSum[id] = -sideSum[id]; flipped.Remove(id);
                }
            for (int i = 0; i < n; i++)
            {
                var p = P(r.Points[i]);
                var run = r.Runs.FirstOrDefault(x => x.From <= Math.Min(i, n - 2) && Math.Min(i, n - 2) < x.To) ?? r.Runs[^1];
                var (hwMe, _) = style(run);
                var key = ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell));
                if (!grid.TryGetValue(key, out var cand)) continue;
                var tg = P(r.Points[Math.Min(i + 1, n - 1)]) - P(r.Points[Math.Max(i - 1, 0)]);
                if (tg.LengthSquared() < 1e-6f) continue;
                tg = Vector2.Normalize(tg);
                Vector2 best = Vector2.Zero; object? bestId = null;
                foreach (var k in cand)
                {
                    var o = obs[k];
                    // angeschlossen: nur nahe dem gemeinsamen Knoten nicht schieben (sonst liefe ein Fußweg, der an einer
                    // Straße beginnt, auf ganzer Länge über deren Fahrbahn, z. B. neben einem Drive-in)
                    if (!links && o.R is not null && nodeOf(o.R).Overlaps(mine)
                        && (!tracks || NearSharedEnd(r, o.R, p, ConnectedFree))) continue;
                    if (tracks && o.R is not null && GoesOnFrom(r, o.R, p)) continue;
                    if (o.R is not null && (onto.Contains(o.R) || armsOf.TryGetValue(o.R, out var arms) && arms.Contains(r))) continue;
                    float dz = MathF.Abs(o.Y - (float)r.Points[i][1]);
                    if (dz > MaxDz) continue;
                    var ab = o.B - o.A; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                    // nur nebeneinander laufende Straßen; Kreuzungen (Unter-/Überführung, in dieser
                    // Stufe weggelassene Querung) nicht verbiegen
                    if (o.R is not null && MathF.Abs(Vector2.Dot(tg, ab / MathF.Sqrt(l2))) < MinParallel) continue;
                    float u = Math.Clamp(Vector2.Dot(p - o.A, ab) / l2, 0, 1);
                    var q = o.A + ab * u; var dv = p - q; float d = dv.Length();
                    // bei Höhenunterschied Platz für eine Böschung (1 : Slope) lassen, sonst entsteht eine Wand
                    float need = o.Hw + hwMe + gap + Slope * dz - d;
                    if (need <= 0 || d < 1e-3f) continue;
                    if (o.R is null && Vector2.Distance(p, o.A) < 1f) continue;
                    object id = (object?)o.R ?? k;
                    var nrm = new Vector2(-ab.Y, ab.X) / MathF.Sqrt(l2);
                    float lat = Vector2.Dot(dv, nrm);
                    if (pass == 0) { sideSum[id] = (sideSum.TryGetValue(id, out var ss) ? ss : 0) + MathF.Sign(lat); continue; }
                    float side = sideSum.TryGetValue(id, out var sv) && sv != 0 ? MathF.Sign(sv) : MathF.Sign(lat);
                    // Abstand auf der gewählten Seite: liegt der Punkt drüben, muss er ganz herüber
                    float needSide = o.Hw + hwMe + gap + Slope * dz - side * lat;
                    if (needSide <= 0) continue;
                    var v = nrm * side * needSide;
                    if (v.Length() > best.Length()) { best = v; bestId = id; }
                }
                if (pass == 0) continue;
                if (pass < 3)
                {
                    // Es fehlt nur der Grünstreifen, die Ränder überdecken sich nicht: für einen Weg, der an Knoten hängt, kein Grund, auf die andere
                    // Seite zu wechseln – er kreuzte die Straße davor und dahinter (Feldweg zwischen einem Gleis und einer Zufahrtsschleife)
                    if (bestId is null || pinned && best.Length() <= gap) continue;
                    var np = p + best;
                    foreach (var k in cand)
                    {
                        var o = obs[k];
                        if (((object?)o.R ?? k).Equals(bestId) || (!links && o.R is not null && (onto.Contains(o.R) || nodeOf(o.R).Overlaps(mine)))) continue;
                        float dz = MathF.Abs(o.Y - (float)r.Points[i][1]);
                        if (dz > MaxDz) continue;
                        var ab = o.B - o.A; float l2 = ab.LengthSquared(); if (l2 < 1e-6f) continue;
                        float u = Math.Clamp(Vector2.Dot(np - o.A, ab) / l2, 0, 1);
                        if (o.Hw + hwMe + gap + Slope * dz - Vector2.Distance(np, o.A + ab * u) > 0.5f)
                        { conflict[bestId] = (conflict.TryGetValue(bestId, out var cc) ? cc : 0) + 1; break; }
                    }
                    continue;
                }
                float lim = bestId is not null && flipped.Contains(bestId) ? MaxPushFlip : MaxPush;
                if (best.Length() > (walk ? MaxPushWalk : lim)) best = Vector2.Zero;
                push[i] = best; any |= best != Vector2.Zero;
            }
            }
            if (!any) continue;
            // Hüllkurve über die Bogenlänge; an angeschlossenen Enden auf 0 auslaufen
            var s = new float[n];
            for (int i = 1; i < n; i++) s[i] = s[i - 1] + Vector2.Distance(P(r.Points[i - 1]), P(r.Points[i]));
            var sm = new Vector2[n];
            // … auch ein Ende, an dem er eine Straße fortsetzt
            bool Fixed(Vector2 q) => tracks && grid.TryGetValue(((int)MathF.Floor(q.X / cell), (int)MathF.Floor(q.Y / cell)), out var at)
                                     && at.Select(k => obs[k].R).Distinct().Any(o => o is not null && GoesOnFrom(r, o, q));
            bool onA = Fixed(P(r.Points[0])), onB = Fixed(P(r.Points[^1]));
            for (int i = 0; i < n; i++)
            {
                Vector2 v = Vector2.Zero;
                for (int j = 0; j < n; j++)
                {
                    if (push[j] == Vector2.Zero) continue;
                    float f = 1 - MathF.Abs(s[i] - s[j]) / Taper;
                    if (f <= 0) continue;
                    var c = push[j] * f;
                    if (c.Length() > v.Length()) v = c;
                }
                // auch an Prefabs: deren Knoten bleibt liegen, sonst knickt die Straße gleich dahinter (gemessen: 4 m Versatz auf 5 m)
                float Out(EndInfo? e, float d) => e?.Kind == "node" || (links || tracks) && e?.Kind == "prefab" ? Math.Clamp(d / Taper, 0, 1)
                    : e?.Kind == "prefab" && PrefabEnds ? Math.Clamp(d / PrefabTaper, 0, 1) : 1;
                float fixA = onA ? Math.Clamp(s[i] / Taper, 0, 1) : Out(r.Start, s[i]), fixB = onB ? Math.Clamp((s[^1] - s[i]) / Taper, 0, 1) : Out(r.End, s[^1] - s[i]);
                sm[i] = v * MathF.Min(fixA, fixB);
            }
            for (int i = 0; i < n; i++)
            {
                r.Points[i][0] += sm[i].X; r.Points[i][2] += sm[i].Y;
                maxShift = MathF.Max(maxShift, sm[i].Length());
            }
            Moved++;
        }
        if (Moved > 0) warnings.Add(links ? $"Info: {Moved} Rampen von Autobahnfahrbahnen weggeschoben, höchstens {maxShift:0.0} m"
                                          : tracks ? $"Info: {Moved} Feld-/Fußwege von anderen Straßen weggeschoben, höchstens {maxShift:0.0} m"
                                          : $"Info: {Moved} Nebenstraßen von Autobahnen/Prefabs weggeschoben, höchstens {maxShift:0.0} m");
    }
}
