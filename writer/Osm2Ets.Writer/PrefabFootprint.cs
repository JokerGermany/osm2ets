// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Fahrspuren gesetzter Prefabs in Weltkoordinaten (aus den Navigationskurven der .ppd),
/// damit das Füllgelände bis an die echte Prefab-Fläche reicht. Die Lage wird aus den
/// Knoten bestimmt: ppd-Knoten (lokal) ↔ Prefab-Knoten (Welt), starre 2D-Abbildung,
/// passende Reihenfolge (ChangeOrigin dreht sie) durch Ausprobieren.
/// </summary>
public static class PrefabFootprint
{
    private static readonly Dictionary<Prefab, PrefabDescriptor> Ppd = [];
    public static int Unfitted;

    public static void Register(Prefab pf, PrefabDescriptor ppd) => Ppd[pf] = ppd;
    public static void Reset() { Ppd.Clear(); Areas.Clear(); Pockets.Clear(); Tilted.Clear(); Flush.Clear(); Unfitted = 0; }

    /// <summary>
    /// Flächen-Prefabs ohne Fahrspuren in der .ppd (Firmen-Depots): Umriss in der Welt. Ihr Inneres zählt
    /// für das Gelände wie Spurpunkte (alle <see cref="AreaStep"/> m, Höhe = Prefab-Ebene − JunctionDrop):
    /// Füll- und Straßengelände bleiben unter dem Hof und schließen mit Böschungen an seinen Rand an.
    /// </summary>
    private static readonly List<(Prefab Pf, List<Vector2> Zone)> Areas = [];
    public const float AreaStep = 4f;
    public static void RegisterArea(Prefab pf, List<Vector2> zone, Func<Vector2, float>? ground = null)
    {
        Areas.Add((pf, zone));
        if (ground is null || Descriptor(pf) is not { } ppd || !Fit(pf, ppd, out var rot, out var tr)) return;
        Pockets.Add((pf, zone, p => ground(Rot(-rot, p - tr)), new(zone.Min(v => v.X), zone.Min(v => v.Y)), new(zone.Max(v => v.X), zone.Max(v => v.Y))));
        TerrainFill.FineAreas.Add([.. zone]);
    }
    /// <summary>Höfe, die stellenweise tiefer liegen als ihre Tore (Laderampen).</summary>
    private static readonly List<(Prefab Pf, List<Vector2> Zone, Func<Vector2, float> Ground, Vector2 Min, Vector2 Max)> Pockets = [];
    /// <summary>So weit (m) neben dem Umriss liegt das Gelände schon unten: Der Rand des Hofs ist eine Mauer, davor bliebe sonst Gras auf dem Asphalt.</summary>
    public const float PocketRim = 1f, PocketReach = 2f;

    /// <summary>Höchste Geländehöhe an einer Stelle, an der ein Hof tiefer liegt als seine Tore; +∞ sonst. Sonst gilt unter ihm die Höhe der Tore
    /// (<see cref="AreaPoints"/>), und das Gras stünde vor den Rampen bis 1,5 m hoch auf dem Hof.</summary>
    public static float Pocket(Map map, float x, float z)
    {
        float h = float.PositiveInfinity; var p = new Vector2(x, z);
        foreach (var (pf, zone, ground, min, max) in Pockets)
        {
            if (x < min.X - PocketRim || x > max.X + PocketRim || z < min.Y - PocketRim || z > max.Y + PocketRim || !map.MapItems.ContainsKey(pf.Uid)) continue;
            var q = p;
            if (!InPoly(p, zone))
            {
                q = Nearest(p, zone);
                if (Vector2.Distance(p, q) > PocketRim) continue;
            }
            // tiefer als alles bis PocketReach m daneben: Die Eckpunkte des Geländes liegen 1–2 m auseinander, der Asphalt darüber deckt es zu
            float g = 0;
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) { var n = q + new Vector2(i, j) * PocketReach; if (i == 0 && j == 0 || InPoly(n, zone)) g = MathF.Min(g, ground(n)); }
            if (g > -0.05f) continue;
            var (h0, slope, o) = Plane(pf);
            h = MathF.Min(h, h0 + Vector2.Dot(slope, p - o) + g - JunctionDrop);
        }
        return h;

        static Vector2 Nearest(Vector2 p, List<Vector2> zone)
        {
            var best = zone[0];
            for (int i = 0; i < zone.Count; i++)
            {
                var a = zone[i]; var ab = zone[(i + 1) % zone.Count] - a; float l2 = ab.LengthSquared();
                var q = a + ab * (l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1));
                if (Vector2.DistanceSquared(p, q) < Vector2.DistanceSquared(p, best)) best = q;
            }
            return best;
        }
    }

    private static List<Vector3> AreaPoints(Map map)
    {
        var res = new List<Vector3>();
        foreach (var (pf, zone) in Areas)
        {
            if (!map.MapItems.ContainsKey(pf.Uid) || zone.Count < 3) continue;
            var (h0, g, o) = Plane(pf);
            float H(Vector2 p) => h0 + Vector2.Dot(g, p - o) - JunctionDrop;
            float x0 = zone.Min(v => v.X), x1 = zone.Max(v => v.X), z0 = zone.Min(v => v.Y), z1 = zone.Max(v => v.Y);
            for (float x = x0 + AreaStep / 2; x < x1; x += AreaStep)
                for (float z = z0 + AreaStep / 2; z < z1; z += AreaStep)
                {
                    var p = new Vector2(x, z);
                    if (InPoly(p, zone)) res.Add(new Vector3(p.X, H(p), p.Y));
                }
            // Rand alle 2 m, 1 m nach innen (der Rand selbst ist Zaun/Böschung des Modells)
            var c = zone.Aggregate(Vector2.Zero, (a, v) => a + v) / zone.Count;
            for (int k = 0; k < zone.Count; k++)
            {
                var a = zone[k]; var b = zone[(k + 1) % zone.Count];
                int n = Math.Max(1, (int)(Vector2.Distance(a, b) / 2f));
                for (int j = 0; j < n; j++)
                {
                    var p = a + (b - a) * ((float)j / n);
                    var q = p + Vector2.Normalize(c - p) * 1f;
                    res.Add(new Vector3(q.X, H(q), q.Y));
                }
            }
        }
        return res;
    }

    private static bool InPoly(Vector2 p, List<Vector2> poly)
    {
        bool c = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
        return c;
    }
    public static PrefabDescriptor? Descriptor(Prefab pf) => Ppd.TryGetValue(pf, out var d) ? d : null;

    /// <summary>
    /// Wie <see cref="All"/>, mit Höhe: Ebene durch die Prefab-Knoten (das Prefab ist starr
    /// geneigt) plus die lokale Spurhöhe der .ppd. Früher inverse Abstandsgewichtung der
    /// Knotenhöhen – bei zwei Knoten weit von linear (ein Drittel des Wegs: 80 % Gewicht auf dem
    /// nahen Knoten), auf 2,5 % Gefälle bis 0,2 m zu hoch: Füllgelände durch den Prefab-Asphalt.
    /// </summary>
    /// <summary>Spurhöhe relativ zu den Knoten (aus: OSM2ETS_LANE_ABSY=1).</summary>
    public static bool UseNodeRelative = Environment.GetEnvironmentVariable("OSM2ETS_LANE_ABSY") != "1";

    public static List<Vector3> All3(Map map) => Lanes3(map, true);

    /// <summary>Wie <see cref="Centres3"/>, nur Autobahn-Anschluss-Prefabs.</summary>
    public static List<Vector3> Kits3(Map map) => Lanes3(map, false, pf => Interchanges.ShoulderOf(pf.Model) > 0);

    /// <summary>Seitenstreifen der Anschluss-Prefabs: ihr Rand liegt 5,75–6,5 m rechts der äußeren Spurmitte (gemessen, ch_4202l,
    /// ch_4202j), eine Sperrscheibe reicht 3 m – so weit (m) rechts jeder Spur liegt deshalb eine zweite.
    /// Aus: OSM2ETS_NO_KITSHOULDER=1.</summary>
    public static float KitShoulder = Environment.GetEnvironmentVariable("OSM2ETS_NO_KITSHOULDER") == "1" ? 0 : 3.5f;

    /// <summary>Nur die Spurmitten (bei Anschluss-Prefabs auch ihr Seitenstreifen, <see cref="KitShoulder"/>), Höhe wie bei <see cref="All3"/>.</summary>
    public static List<Vector3> Centres3(Map map) => Lanes3(map, false);

    /// <summary>Punkte bis so weit (m) hinter einer Knotenlinie bekommen diese als Grenze (= Radius der Sperrscheibe).</summary>
    public const float BoundReach = 3f;
    /// <summary>Seitlich so weit (m) neben dem Knoten gilt seine Linie (breiteste Arme etwa ±10 m).</summary>
    public const float BoundLateral = 12f;

    /// <summary>
    /// Spurmitten wie <see cref="Centres3"/>, dazu je Punkt die Knotenlinie, hinter der er bis
    /// <see cref="BoundReach"/> m liegt (N: Knoten, A: Richtung ins Prefab; sonst A = 0). Die Sperrscheibe
    /// eines solchen Punkts reichte über die Linie hinaus neben die angeschlossene Straße: Deren
    /// Straßengelände fehlte auf den letzten Metern vor dem Prefab (schwarze Keile am Rand, z. B.
    /// zwischen Autohof-T und Kreuzung), bei schmalen Straßen an breiteren Prefab-Armen auf beiden Seiten.
    /// Ein Prefab liegt ganz innerhalb seiner Knotenlinien.
    /// </summary>
    public static List<(Vector3 P, Vector2 N, Vector2 A)> Centres3Bounded(Map map)
    {
        var res = new List<(Vector3, Vector2, Vector2)>();
        foreach (var (pf, ppd) in Ppd.ToList())
        {
            if (!map.MapItems.ContainsKey(pf.Uid)) continue;
            float drop = Interchanges.ShoulderOf(pf.Model) <= 0 && !Flush.Contains(pf) ? JunctionDrop : 0f;
            if (!Fit(pf, ppd, out var rot, out var tr)) continue;
            var pts = LanesOf(pf, ppd, 0f, Interchanges.ShoulderOf(pf.Model) > 0 ? KitShoulder : 0f);
            if (pts is null) continue;
            var (h0, g, o) = Plane(pf);
            float ny = UseNodeRelative ? ppd.Nodes.Average(k => k.Position.Y) : 0f;
            var lines = new List<(Vector2 N, Vector2 A, Vector2 Q)>();
            foreach (var nd in ppd.Nodes)
            {
                var dl = new Vector2(nd.Direction.X, nd.Direction.Z);
                if (dl.LengthSquared() < 1e-8f) continue;
                dl = Vector2.Normalize(dl);
                // Richtung ins Prefab: aus den Kurven an diesem Knoten (Tangente am Knotenende, vom Knoten weg)
                float sum = 0;
                foreach (int ci in nd.InputLines.Concat(nd.OutputLines))
                {
                    if (ci < 0 || ci >= ppd.NavCurves.Count) continue;
                    var c = ppd.NavCurves[ci];
                    var chord = c.EndPosition - c.StartPosition;
                    bool atStart = Vector3.DistanceSquared(c.StartPosition, nd.Position) <= Vector3.DistanceSquared(c.EndPosition, nd.Position);
                    var t3 = atStart ? Dir(c.StartRotation, chord) : -Dir(c.EndRotation, chord);
                    sum += Vector2.Dot(new Vector2(t3.X, t3.Z), dl);
                }
                if (sum == 0) continue;
                if (sum < 0) dl = -dl;
                var nw = Rot(rot, new Vector2(nd.Position.X, nd.Position.Z)) + tr;
                var aw = Vector2.Normalize(Rot(rot, dl));
                lines.Add((nw, aw, new Vector2(-aw.Y, aw.X)));
            }
            foreach (var (p, ly) in pts)
            {
                Vector2 bn = default, ba = default; float bs = float.MaxValue;
                foreach (var (nw, aw, q) in lines)
                {
                    var r = p - nw; float sd = Vector2.Dot(r, aw);
                    if (sd < -0.5f || sd >= BoundReach || sd >= bs || MathF.Abs(Vector2.Dot(r, q)) > BoundLateral) continue;
                    bs = sd; bn = nw; ba = aw;
                }
                res.Add((new Vector3(p.X, h0 + Vector2.Dot(g, p - o) + ly - ny - drop, p.Y), bn, ba));
            }
        }
        foreach (var p in AreaPoints(map)) res.Add((p, default, default));
        return res;
    }

    private static List<Vector3> Lanes3(Map map, bool sides, Func<Prefab, bool>? where = null)
    {
        var res = new List<Vector3>();
        foreach (var (pf, ppd) in Ppd.ToList())
        {
            if (!map.MapItems.ContainsKey(pf.Uid)) continue;
            if (where?.Invoke(pf) == false) continue;
            float side = Interchanges.ShoulderOf(pf.Model);
            // Kreuzungs-Prefabs (kein Anschluss-Kit): Spurmitten ±JunctionSide (4,5 m) dazu, damit die
            // Kreisscheiben die ganze Fahrbahn samt Rand decken – sonst lag Füllgelände an den
            // Armen über dem Asphalt (mod_ger_67 an der A 70, x 1743, z −2505)
            // dazu tiefer: die Modellfläche fällt zu den Rändern und Ecken hin ab (Quergefälle), mit
            // nur 0,18 m Abstand zur Knotenebene kam die Erde in Innenecken durch (mod_ger_67, x 1768, z −2540)
            float drop = 0f;
            if (side <= 0 && Flush.Contains(pf)) side = MathF.Min(NarrowSide, JunctionSide);
            else if (side <= 0) { side = Junctions.IsNarrowPart(pf) ? MathF.Min(NarrowSide, JunctionSide) : JunctionSide; drop = JunctionDrop; }
            var pts = LanesOf(pf, ppd, sides ? side : 0f, !sides && Interchanges.ShoulderOf(pf.Model) > 0 ? KitShoulder : 0f);
            if (pts is null) continue;
            var (h0, g, o) = Plane(pf);
            // Die Ebene geht durch die Knoten; Spurhöhen relativ zur mittleren Knotenhöhe der .ppd
            // (sonst zählt z. B. bei mod_ger_29 – alle Knoten 0,22 m über Null – der Versatz doppelt
            // und das Gelände darf 0,2 m über der Fahrbahn liegen)
            float ny = UseNodeRelative ? ppd.Nodes.Average(k => k.Position.Y) : 0f;
            foreach (var (p, ly) in pts)
                res.Add(new Vector3(p.X, h0 + Vector2.Dot(g, p - o) + ly - ny - drop, p.Y));
        }
        if (where is null) res.AddRange(AreaPoints(map));
        return res;
    }

    /// <summary>So weit (m) reicht die Fläche der kleinen Kreuzungen und Übergänge neben ihre Spurmitten (gemessen an den Modellen,
    /// auf 0,1 m aufgerundet); große Kreuzungen, Ampeln und Universal-Prefabs bis 7,6 m, meist unter 6 m.</summary>
    static readonly Dictionary<TruckLib.Token, float> SmallReach = new Dictionary<string, float>
    {
        ["mod_ger_42"] = 2.0f, ["ger_14006"] = 2.3f, ["ch_4202a"] = 2.4f, ["dlc_blke_173"] = 2.8f, ["mod_ger_46"] = 3.2f, ["ch_4203b"] = 3.3f,
        ["ch_42029"] = 3.4f, ["2y01o"] = 3.9f, ["mod_ger_63"] = 4.0f, ["mod_ger_45"] = 4.3f, ["mod_ger_47"] = 4.3f, ["at_2i02y"] = 4.4f,
    }.ToDictionary(e => (TruckLib.Token)e.Key, e => e.Value);
    public const float DefaultReach = 6f;
    public static float SurfaceReach(TruckLib.Token model) => OwnReach.TryGetValue(model, out float own) ? own : SmallReach.GetValueOrDefault(model, DefaultReach);
    /// <summary>Ebenso für eigene Prefabs (<see cref="OwnTees"/>).</summary>
    internal static readonly Dictionary<TruckLib.Token, float> OwnReach = [];

    /// <summary>Je Prefab die Spurmitten und die Punkte <paramref name="side"/> m links und rechts davon (ohne Höhe).</summary>
    public static List<(Prefab Pf, List<Vector2> Points)> Beside(Map map, float side, Func<Prefab, bool> where) =>
        [.. Ppd.ToList().Where(e => map.MapItems.ContainsKey(e.Key.Uid) && where(e.Key))
               .Select(e => (e.Key, LanesOf(e.Key, e.Value, side)?.Select(q => q.P).ToList() ?? [])).Where(e => e.Item2.Count > 2)];

    /// <summary>
    /// Neigungsebene eines Prefabs aus seinen Knoten: Höhe = h0 + g·(p − o). Bei zwei Knoten
    /// nur längs der Verbindung (quer eben, außer <see cref="Tilted"/>), sonst kleinste Quadrate.
    /// </summary>
    /// <param name="flat">Höhen der Knoten im Prefab selbst abziehen (Bahnübergang: Gleisknoten 0,3 m unter der Fahrbahn), sonst kippte es danach.</param>
    public static (float H0, Vector2 G, Vector2 O) Plane(Prefab pf, bool flat = false)
    {
        var n = pf.Nodes.Select(k => k.Position).ToArray();
        if (flat && Ppd.TryGetValue(pf, out var own) && own.Nodes.Count == n.Length) for (int i = 0; i < n.Length; i++) n[i].Y -= own.Nodes[(pf.Origin + i) % n.Length].Position.Y - own.Nodes[pf.Origin].Position.Y;
        var o = new Vector2(n.Average(v => v.X), n.Average(v => v.Z));
        float h0 = n.Average(v => v.Y);
        if (n.Length < 2) return (h0, Vector2.Zero, o);
        if (n.Length == 2)
        {
            var d = new Vector2(n[1].X - n[0].X, n[1].Z - n[0].Z);
            float l2 = d.LengthSquared();
            if (l2 < 1e-6f) return (h0, Vector2.Zero, o);
            var across = Tilted.TryGetValue(pf, out var s) ? s - d * (Vector2.Dot(s, d) / l2) : Vector2.Zero;
            return (h0, d * ((n[1].Y - n[0].Y) / l2) + across, o);
        }
        // h − h0 = gx·dx + gz·dz (Normalgleichungen)
        double sxx = 0, sxz = 0, szz = 0, sxh = 0, szh = 0;
        foreach (var v in n)
        {
            double dx = v.X - o.X, dz = v.Z - o.Y, dh = v.Y - h0;
            sxx += dx * dx; sxz += dx * dz; szz += dz * dz; sxh += dx * dh; szh += dz * dh;
        }
        double det = sxx * szz - sxz * sxz;
        if (Math.Abs(det) < 1e-6) return (h0, Vector2.Zero, o);
        return (h0, new Vector2((float)((sxh * szz - szh * sxz) / det), (float)((szh * sxx - sxh * sxz) / det)), o);
    }

    public static int PitchFixed;
    /// <summary>Prefabs der Rastplätze und mehrspuriger Einbahnstraßen mit dem Gefälle ihrer Ebene (auch quer).</summary>
    public static readonly Dictionary<Prefab, Vector2> Tilted = [];
    /// <summary>Prefabs der Rastplätze: ihre Modelle sind bis zum Rand ganz eben und haben keine Böschung – das Gelände schließt bündig an
    /// (<see cref="RestParking"/>), statt wie unter anderen Kreuzungen tiefer zu liegen.</summary>
    public static readonly HashSet<Prefab> Flush = [];

    /// <summary>
    /// Knotendrehungen aller Prefabs: Gierung bleibt, Neigung = Gefälle der Prefab-Ebene in
    /// Knotenrichtung. Das Spiel setzt ein Prefab nach der Drehung seines Ursprungsknotens; bei
    /// zwei aneinanderhängenden Prefabs (Aufweitung → Teilung) behielt der gemeinsame Knoten die
    /// Drehung aus TruckLib mit umgekehrter Neigung – das Teilungs-Prefab kippte im Spiel nach
    /// oben, seine Ausgänge lagen 1,9 m höher als geschrieben, die angeschlossenen Straßen samt
    /// Gelände mit ihnen (Wände entlang Rampe und Hauptfahrbahn hinter der Ausfahrt).
    /// </summary>
    public static void FixPitch(Map map)
    {
        PitchFixed = 0;
        foreach (var pf in map.MapItems.Values.OfType<Prefab>().ToList())
        {
            if (pf.Nodes.Count < 2) continue;
            var (_, g, _) = Plane(pf, flat: true);
            bool tilted = Tilted.TryGetValue(pf, out var slope);
            foreach (var nd in pf.Nodes)
            {
                var f = Vector3.Transform(-Vector3.UnitZ, nd.Rotation);
                var fh = new Vector2(f.X, f.Z);
                if (fh.LengthSquared() < 1e-8f) continue;
                fh = Vector2.Normalize(fh);
                if (tilted)
                {
                    // Ursprungsknoten eines Nachbar-Prefabs: der bestimmt dessen Lage
                    if (nd != pf.Nodes[0] && map.MapItems.Values.OfType<Prefab>().Any(o => o != pf && o.Nodes[0] == nd)) continue;
                    // mit Querneigung: rechts vom Knoten die Höhe der Prefab-Ebene (die Straße daran beginnt genauso geneigt)
                    nd.Rotation = Quaternion.CreateFromYawPitchRoll(MathF.Atan2(-fh.Y, fh.X) - MathF.PI / 2,
                        MathF.Atan(Vector2.Dot(slope, fh)), MathF.Atan(Vector2.Dot(slope, new Vector2(-fh.Y, fh.X))));
                    PitchFixed++;
                    continue;
                }
                float want = Vector2.Dot(g, fh);
                float have = f.Y / MathF.Sqrt(f.X * f.X + f.Z * f.Z);
                if (MathF.Abs(want - have) < 1e-3f) continue;
                nd.Rotation = TruckLib.MathEx.GetNodeRotation(Vector3.Normalize(new Vector3(fh.X, want, fh.Y)));
                PitchFixed++;
            }
        }
    }

    /// <summary>Prefabs, deren Ursprungsknoten nicht in die Richtung schaut, die ihre .ppd dort verlangt. Das Spiel legt ein Prefab allein
    /// nach diesem Knoten; die übrigen Knoten in der Karte stünden dann neben dem Modell.</summary>
    public static List<Prefab> TurnedOrigins(Map map)
    {
        var res = new List<Prefab>();
        foreach (var (pf, ppd) in Ppd.ToList())
        {
            if (!map.MapItems.ContainsKey(pf.Uid) || pf.Nodes.Count < 2 || !Fit(pf, ppd, out var rot, out var tr)) continue;
            var o = new Vector2(pf.Nodes[0].Position.X, pf.Nodes[0].Position.Z);
            var n = ppd.Nodes.MinBy(k => Vector2.DistanceSquared(Rot(rot, new Vector2(k.Position.X, k.Position.Z)) + tr, o))!;
            var want = Rot(rot, new Vector2(n.Direction.X, n.Direction.Z)); var have = Vector3.Transform(-Vector3.UnitZ, pf.Nodes[0].Rotation);
            if (Vector2.Dot(want, new Vector2(have.X, have.Z)) < 0.9f * want.Length()) res.Add(pf);
        }
        return res;
    }

    /// <summary>
    /// Autobahn-Anschluss-Prefabs: zusätzliche Spurpunkte so weit neben jeder Spur (m). Ihr Modell
    /// hat neben der äußeren Spur einen Seitenstreifen; mit nur 3 m um die Spurmitte lag das
    /// Gelände dort bis 0,8 m über dem Rand (A 9, Aufweitung vor der Ausfahrt zur A 70). Beim
    /// dreispurigen Satz reichten 2,5 m nicht (Rand bis 0,9 m darüber); 4,5 m bei hw2 gäben an
    /// der A 70 (x = 4234, z = -1841) neue Wände.
    /// </summary>
    public const float ShoulderOffset = 2.5f, ShoulderOffset3 = 4.5f;
    /// <summary>Zusätzliche Tiefe des Füllgeländes unter Kreuzungs-Prefabs (m; OSM2ETS_JUNCTION_DROP).</summary>
    public static float JunctionDrop = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_JUNCTION_DROP"), System.Globalization.CultureInfo.InvariantCulture, out var jd) ? jd : 0.3f;
    /// <summary>Seitlicher Zusatz für Kreuzungs-Prefabs (m; OSM2ETS_JUNCTION_SIDE, 0 = aus).</summary>
    public static float JunctionSide = float.TryParse(Environment.GetEnvironmentVariable("OSM2ETS_JUNCTION_SIDE"), System.Globalization.CultureInfo.InvariantCulture, out var js) ? js : 4.5f;

    /// <summary>Wie <see cref="JunctionSide"/>, an Übergängen und Schotter-Gabelungen (Rand höchstens 3 m neben der Spur).</summary>
    public const float NarrowSide = 3f;

    private static List<(Vector2 P, float LocalY)>? LanesOf(Prefab pf, PrefabDescriptor ppd, float side = 0f, float right = 0f)
    {
        if (!Fit(pf, ppd, out var rot, out var tr)) return null;
        var pts = new List<(Vector2, float)>();
        (Vector2, float) W(Vector3 l) => (Rot(rot, new Vector2(l.X, l.Z)) + tr, l.Y);
        foreach (var c in ppd.NavCurves)
        {
            var a = c.StartPosition; var b = c.EndPosition;
            float len = Vector3.Distance(a, b);
            var ta = Dir(c.StartRotation, b - a) * len;
            var tb = Dir(c.EndRotation, b - a) * len;
            int n = Math.Max(2, (int)(len / 2f) + 1);
            for (int i = 0; i <= n; i++)
            {
                float t = (float)i / n, t2 = t * t, t3 = t2 * t;
                var p = (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * ta + (-2 * t3 + 3 * t2) * b + (t3 - t2) * tb;
                pts.Add(W(p));
                if (side > 0 || right > 0)
                {
                    var d = (6 * t2 - 6 * t) * a + (3 * t2 - 4 * t + 1) * ta + (-6 * t2 + 6 * t) * b + (3 * t2 - 2 * t) * tb;
                    var q = new Vector3(-d.Z, 0, d.X);
                    if (q.LengthSquared() > 1e-8f)
                    {
                        q = Vector3.Normalize(q);
                        if (side > 0) { pts.Add(W(p + q * side)); pts.Add(W(p - q * side)); }
                        if (right > 0) pts.Add(W(p + q * right));
                    }
                }
            }
        }
        return pts;
    }

    /// <summary>Spurlinien (Mitte und ±<paramref name="side"/>) eines noch nicht gesetzten Prefabs aus
    /// seiner .ppd und den geplanten Weltlagen seiner Knoten (gleiche Reihenfolge wie in der .ppd).</summary>
    public static List<List<Vector3>> LinesFromNodes(PrefabDescriptor ppd, IReadOnlyList<Vector3> world, float side)
    {
        var res = new List<List<Vector3>>();
        int n = ppd.Nodes.Count;
        if (n < 2 || world.Count != n) return res;
        var L = new Vector2[n]; var Wp = new Vector2[n];
        for (int i = 0; i < n; i++) { var l = ppd.Nodes[i].Position; L[i] = new(l.X, l.Z); Wp[i] = new(world[i].X, world[i].Z); }
        var cl = L.Aggregate(Vector2.Zero, (a, v) => a + v) / n;
        var cw = Wp.Aggregate(Vector2.Zero, (a, v) => a + v) / n;
        float sxx = 0, sxy = 0;
        for (int i = 0; i < n; i++) { var a = L[i] - cl; var b = Wp[i] - cw; sxx += a.X * b.X + a.Y * b.Y; sxy += a.X * b.Y - a.Y * b.X; }
        float ang = MathF.Atan2(sxy, sxx);
        var tr = cw - Rot(ang, cl);
        float y = world.Average(v => v.Y);
        Vector3 W(Vector3 l) { var p = Rot(ang, new Vector2(l.X, l.Z)) + tr; return new Vector3(p.X, y, p.Y); }
        foreach (var c in ppd.NavCurves)
        {
            var a = c.StartPosition; var b = c.EndPosition;
            float len = Vector3.Distance(a, b);
            var ta = Dir(c.StartRotation, b - a) * len;
            var tb = Dir(c.EndRotation, b - a) * len;
            int m = Math.Max(2, (int)(len / 2f) + 1);
            var mid = new List<Vector3>(); var lft = new List<Vector3>(); var rgt = new List<Vector3>();
            for (int i = 0; i <= m; i++)
            {
                float t = (float)i / m, t2 = t * t, t3 = t2 * t;
                var p = (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * ta + (-2 * t3 + 3 * t2) * b + (t3 - t2) * tb;
                var d = (6 * t2 - 6 * t) * a + (3 * t2 - 4 * t + 1) * ta + (-6 * t2 + 6 * t) * b + (3 * t2 - 2 * t) * tb;
                var q = new Vector3(-d.Z, 0, d.X);
                q = q.LengthSquared() > 1e-8f ? Vector3.Normalize(q) * side : Vector3.Zero;
                mid.Add(W(p)); lft.Add(W(p + q)); rgt.Add(W(p - q));
            }
            res.Add(mid); res.Add(lft); res.Add(rgt);
        }
        return res;
    }

    /// <summary>Spurpunkte nur der Anschluss-Prefabs (Autobahn-Ausfahrten/-Einfahrten).</summary>
    public static List<Vector2> KitLanes(Map map)
    {
        var res = new List<Vector2>();
        foreach (var (pf, ppd) in Ppd.ToList())
        {
            if (!map.MapItems.ContainsKey(pf.Uid)) continue;
            float side = Interchanges.ShoulderOf(pf.Model);
            if (side <= 0 && Junctions.LongMain(pf.Model)) side = ShoulderOffset;
            if (side <= 0) continue;
            var pts = LanesOf(pf, ppd, side);
            if (pts is null) continue;
            res.AddRange(pts.Select(p => p.P));
        }
        return res;
    }

    public static List<Vector2> All(Map map, Func<Prefab, bool>? where = null)
    {
        var pts = new List<Vector2>();
        Unfitted = 0;
        foreach (var (pf, ppd) in Ppd)
        {
            if (!map.MapItems.ContainsKey(pf.Uid) || where is not null && !where(pf)) continue;
            if (!Fit(pf, ppd, out var rot, out var tr)) { Unfitted++; continue; }
            Vector2 W(Vector3 l) => Rot(rot, new Vector2(l.X, l.Z)) + tr;
            foreach (var c in ppd.NavCurves)
            {
                var a = c.StartPosition; var b = c.EndPosition;
                float len = Vector3.Distance(a, b);
                var ta = Dir(c.StartRotation, b - a) * len;
                var tb = Dir(c.EndRotation, b - a) * len;
                int n = Math.Max(2, (int)(len / 2f) + 1);
                for (int i = 0; i <= n; i++)
                {
                    float t = (float)i / n, t2 = t * t, t3 = t2 * t;
                    var p = (2 * t3 - 3 * t2 + 1) * a + (t3 - 2 * t2 + t) * ta + (-2 * t3 + 3 * t2) * b + (t3 - t2) * tb;
                    pts.Add(W(p));
                }
            }
        }
        return pts;
    }

    // Fahrtrichtung aus der Rotation; Vorzeichen so, dass sie grob zum Kurvenende zeigt
    private static Vector3 Dir(Quaternion q, Vector3 chord)
    {
        var d = Vector3.Transform(-Vector3.UnitZ, q);
        if (Vector3.Dot(d, chord) < 0) d = -d;
        return d.LengthSquared() > 1e-6f ? Vector3.Normalize(d) : Vector3.Normalize(chord + new Vector3(1e-6f));
    }

    private static Vector2 Rot(float ang, Vector2 v) =>
        new(v.X * MathF.Cos(ang) - v.Y * MathF.Sin(ang), v.X * MathF.Sin(ang) + v.Y * MathF.Cos(ang));

    /// <summary>Lokale .ppd-Punkte (x, z) eines gesetzten Prefabs in Weltkoordinaten (null, wenn die Knoten nicht passen).</summary>
    public static List<Vector2>? ToWorld(Prefab pf, PrefabDescriptor ppd, IEnumerable<Vector2> local)
    {
        if (!Fit(pf, ppd, out var rot, out var tr)) return null;
        return local.Select(v => Rot(rot, v) + tr).ToList();
    }

    /// <summary>Umriss des Modells (Asphalt samt Rand) aus den Geländepunkten der .ppd: Jeder Knoten nennt den Rand bis zum nächsten
    /// Knoten; aneinandergehängt ergeben sie den ganzen Umriss. null ohne Geländepunkte.</summary>
    public static List<Vector2>? Outline(Prefab pf)
    {
        if (Descriptor(pf) is not { } ppd) return null;
        // Bahnübergang: Geländepunkte nur an den Ecken (die Teile liegen getrennt) – Streifen der Straße von Knoten 0 bis 2
        if (Junctions.IsLevelCrossing(pf.Model.ToString()) && ppd.Nodes.Count >= 3)
        {
            Vector3 a = ppd.Nodes[0].Position, b = ppd.Nodes[2].Position; var d = Vector2.Normalize(new Vector2(b.X - a.X, b.Z - a.Z)); var n = new Vector2(-d.Y, d.X) * Junctions.CrossingHalf(pf.Model.ToString());
            Vector2 p = new(a.X, a.Z), q = new(b.X, b.Z);
            return ToWorld(pf, ppd, [p - n, p + n, q + n, q - n]);
        }
        var parts = ppd.Nodes.Select(n => n.TerrainPoints.Values.FirstOrDefault(l => l.Count > 1)?.Select(p => new Vector2(p.Position.X, p.Position.Z)).ToList())
            .Where(l => l is not null).Select(l => l!).ToList();
        if (parts.Count < 2) return null;
        var ring = new List<Vector2>(parts[0]); parts.RemoveAt(0);
        while (parts.Count > 0)
        {
            var next = parts.MinBy(l => Vector2.DistanceSquared(l[0], ring[^1]))!;
            ring.AddRange(next); parts.Remove(next);
        }
        return ToWorld(pf, ppd, ring);
    }

    /// <summary>Knotenzuordnung zuerst nach Prefab.Origin (aus: OSM2ETS_FIT_NO_ORIGIN=1).</summary>
    public static bool UseOriginShift = Environment.GetEnvironmentVariable("OSM2ETS_FIT_NO_ORIGIN") is null;
    private static bool Fit(Prefab pf, PrefabDescriptor ppd, out float rot, out Vector2 tr)
    {
        rot = 0; tr = Vector2.Zero;
        int n = ppd.Nodes.Count;
        if (n < 2 || pf.Nodes.Count != n) return false;
        float bestErr = float.MaxValue;
        for (int shift = 0; shift < n; shift++)
        {
            var L = new Vector2[n]; var Wp = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                var l = ppd.Nodes[i].Position; L[i] = new Vector2(l.X, l.Z);
                var w = pf.Nodes[(i - shift + n) % n].Position; Wp[i] = new Vector2(w.X, w.Z);
            }
            var cl = L.Aggregate(Vector2.Zero, (s, v) => s + v) / n;
            var cw = Wp.Aggregate(Vector2.Zero, (s, v) => s + v) / n;
            float sxx = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                var a = L[i] - cl; var b = Wp[i] - cw;
                sxx += a.X * b.X + a.Y * b.Y;
                sxy += a.X * b.Y - a.Y * b.X;
            }
            float ang = MathF.Atan2(sxy, sxx);
            var t = cw - Rot(ang, cl);
            float err = 0;
            for (int i = 0; i < n; i++) err = MathF.Max(err, Vector2.Distance(Rot(ang, L[i]) + t, Wp[i]));
            // Knotenreihenfolge der .ppd bevorzugen: bei Prefabs, deren Knoten auf einer Linie liegen
            // (z. B. mod_ger_38, beide Knoten bei x = 0), passt die um 180° gedrehte Zuordnung
            // ebenso gut – dann lägen die Spuren gespiegelt
            // Bevorzugt wird die Zuordnung aus dem Origin des Prefabs (ChangeOrigin dreht die Knotenliste);
            // sonst lagen z. B. die Spuren der Tankstelle (2 Knoten) um 180° gedreht auf der Hauptstraße.
            int pref = UseOriginShift ? pf.Origin % n : 0;
            if (err < bestErr - (shift == pref ? 0f : 0.1f) || (shift == pref && err < bestErr + 0.1f)) { bestErr = err; rot = ang; tr = t; }
        }
        return bestErr < 1.5f;
    }
}
