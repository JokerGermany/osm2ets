// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Firmenhöfe: Die Abstellplätze einer Firma (Abladen und Auflieger) stehen nicht im Depot-Prefab, sondern
/// nebeneinander in einer Reihe auf einem eigenen, eingeebneten Hof auf der OSM-Firmenfläche, mit Hofbelag und
/// einer Zufahrt von einer Straße der Karte. Das Prefab bleibt für Einfahrt, Firmenpunkt und die Auswahl
/// „Trailer delivery“ (das Firmen-Item hängt als Slave-Item daran).
/// <para>Im Spiel geprüft (v349/v351-Tests mit einem Testhof): Navi, Einparken, Abliefern samt Bewertung und das
/// Annehmen von Aufträgen klappen mit Plätzen 70 m neben dem Prefab. Bedingungen: Auflieger-Plätze vorn in der
/// Liste (<see cref="Junctions.OrderSpawnPoints"/>), Plätze auf Geländehöhe, und vor jedem Auflieger-Platz eben
/// und frei – beim Auftragsstart stellt das Spiel den Lkw 14–22 m davor (in Richtung des Platzes).</para>
/// <para>Lage: Unter allen Rechtecken auf der Fläche (Mitte im 4-m-Raster, Richtung in 15°-Schritten) frei von
/// Gebäuden, Depots, Kreuzungs-Prefabs, Straßen, Gleisen und Wasser, mit einer Zufahrt bis <see cref="AccessMax"/> m
/// zu einer Straße des Netzes gewinnt das nächste am Firmenpunkt mit wenig Erdarbeit. Ohne passende Stelle bleiben
/// die Plätze im Prefab. Aus: OSM2ETS_NO_YARDS=1.</para>
/// <para>Mit Objekt-Katalog (<see cref="Props"/>) liegt hinter den Plätzen ein Lagerstreifen mit Containern, Paletten,
/// Baustoffen … nach der Art der Firma (<see cref="YardProps"/>); passt der längere Hof nicht, bleibt er ohne.</para>
/// </summary>
public static class Yards
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_YARDS") is null;
    /// <summary>Abstand der Plätze quer (m).</summary>
    public const float Spacing = 5f;
    /// <summary>Hof hinter der Knotenreihe (Heck der Auflieger) und davor (Auflieger, Lkw, Rangieren), seitlich (m).</summary>
    public const float Back = 4f, Front = 34f, Side = 6f;
    /// <summary>Lagerstreifen hinter dem Hof für Container, Paletten usw. (m; nur mit Objekt-Katalog
    /// <see cref="Props"/>; ist dafür kein Platz, bleibt der Hof ohne ihn).</summary>
    public const float StoreDepth = 4f;
    /// <summary>Objekt-Katalog (props.jsonc); null: keine Objekte, kein Lagerstreifen.</summary>
    public static PropCatalog? Props;
    /// <summary>Abstand zu OSM-Gebäuden (größer als <see cref="OsmBuildings.DepotGap"/>: Gebäude daneben bleiben stehen),
    /// zu Depots und Wasser, zu Fahrspuren anderer Prefabs (m).</summary>
    public const float BuildingClear = 4f, Clear = 3f, LaneClear = 8f;
    /// <summary>Hofmitte höchstens so weit vom Firmenpunkt (m).</summary>
    public const float MaxDistance = 250f;
    /// <summary>Geländeunterschied unter dem Hof und Auf-/Abtrag höchstens (m).</summary>
    public const float MaxRelief = 6f, MaxEarth = 3.5f;
    /// <summary>Zufahrt vom Hofrand zum Fahrbahnrand höchstens, halbe Breite, Steigung höchstens.</summary>
    public const float AccessMax = 60f, AccessHalf = 4f, MaxRampGrade = 0.10f;
    /// <summary>Übergang ins Gelände (m).</summary>
    public const float Blend = 10f;
    /// <summary>Raster der Suche (m, Grad).</summary>
    public const float Step = 4f, AngleStep = 15f;
    /// <summary>Knoten knapp über dem eingeebneten Gelände (Füllgelände liegt noch etwas tiefer).</summary>
    public const float SpotLift = 0.05f;
    /// <summary>Eben auch so weit um Hof und Zufahrt (m); dort endet das Straßengelände.</summary>
    public const float FlatMargin = 1f;
    /// <summary>Böschung zu Straßen neben dem Hof (vom Fahrbahnrand bis an den ebenen Rand) höchstens 1 : 1,
    /// mit etwas Spiel (m).</summary>
    public const float MaxBank = 1f, BankTol = 0.3f;

    /// <summary>Gedrehtes Rechteck: Mitte, Richtung U (Längsachse), halbe Länge und Breite.</summary>
    public readonly record struct Box(Vector2 C, Vector2 U, float HL, float HW)
    {
        public Vector2 V => new(-U.Y, U.X);
        public Vector2 Local(Vector2 p) { var d = p - C; return new(Vector2.Dot(d, U), Vector2.Dot(d, V)); }
        public bool Contains(Vector2 p, float m = 0) { var l = Local(p); return MathF.Abs(l.X) <= HL + m && MathF.Abs(l.Y) <= HW + m; }
        public Vector2[] Corners(float m = 0) =>
        [
            C + U * (HL + m) + V * (HW + m), C - U * (HL + m) + V * (HW + m),
            C - U * (HL + m) - V * (HW + m), C + U * (HL + m) - V * (HW + m),
        ];
        /// <summary>Abstand außerhalb (0 innen).</summary>
        public float Distance(Vector2 p)
        {
            var l = Local(p);
            float dx = MathF.Max(MathF.Abs(l.X) - HL, 0), dy = MathF.Max(MathF.Abs(l.Y) - HW, 0);
            return MathF.Sqrt(dx * dx + dy * dy);
        }
        public bool Overlaps(Box o, float m)
        {
            foreach (var ax in new[] { U, V, o.U, o.V })
            {
                float ra = MathF.Abs(Vector2.Dot(U, ax)) * (HL + m) + MathF.Abs(Vector2.Dot(V, ax)) * (HW + m);
                float rb = MathF.Abs(Vector2.Dot(o.U, ax)) * o.HL + MathF.Abs(Vector2.Dot(o.V, ax)) * o.HW;
                if (MathF.Abs(Vector2.Dot(o.C - C, ax)) > ra + rb) return false;
            }
            return true;
        }
        /// <summary>Kommt die Strecke a–b dem Rechteck näher als m (echter Abstand, auch schräg an den Ecken)?</summary>
        public bool Near(Vector2 a, Vector2 b, float m)
        {
            if (!Hits(a, b, m)) return false;
            if (Hits(a, b, 0)) return true;
            var me = this;
            float Out(Vector2 w) { var l = me.Local(w); return new Vector2(MathF.Max(0, MathF.Abs(l.X) - me.HL), MathF.Max(0, MathF.Abs(l.Y) - me.HW)).Length(); }
            if (Out(a) < m || Out(b) < m) return true;
            var d = b - a; float l2 = d.LengthSquared();
            if (l2 < 1e-9f) return false;
            foreach (var c in Corners())
                if (Vector2.Distance(c, a + d * Math.Clamp(Vector2.Dot(c - a, d) / l2, 0, 1)) < m) return true;
            return false;
        }
        /// <summary>Schneidet die Strecke a–b das um m vergrößerte Rechteck?</summary>
        public bool Hits(Vector2 a, Vector2 b, float m)
        {
            var la = Local(a); var lb = Local(b);
            float hx = HL + m, hy = HW + m;
            float t0 = 0, t1 = 1; var d = lb - la;
            return Clip(-d.X, la.X + hx, ref t0, ref t1) && Clip(d.X, hx - la.X, ref t0, ref t1) && Clip(-d.Y, la.Y + hy, ref t0, ref t1) && Clip(d.Y, hy - la.Y, ref t0, ref t1);
        }
        static bool Clip(float p, float q, ref float t0, ref float t1)
        {
            if (MathF.Abs(p) < 1e-9f) return q >= 0;
            float r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
    }

    /// <summary>Geplanter Hof: Fläche, Zufahrt (vom Hofrand F zum Fahrbahnrand R), Höhe; <c>BackDepth</c>: Hinterkante
    /// bis zur Knotenreihe (mit Lagerstreifen <see cref="Back"/> + <see cref="StoreDepth"/>).</summary>
    public sealed record Yard(Junctions.DepotPlan Depot, Box Area, Vector2 F, Vector2 R, float Level, float RoadY,
                              RoadEntry RoadEntry, float Relief, float Earth, float Distance, int Spots, float BackDepth = Back)
    {
        public bool Store => BackDepth > Back + 0.01f;
        /// <summary>Objekte im Lagerstreifen (nach <see cref="Plan"/>).</summary>
        public List<YardProps.Placed> Items { get; } = [];
        public string Road => RoadEntry.Id;
        public float AccessLength => Vector2.Distance(F, R);
        public Box Access
        {
            get
            {
                var d = R - F; float len = d.Length();
                var u = len > 1e-3f ? d / len : Area.U;
                return new Box((F + R) / 2, u, len / 2, AccessHalf);
            }
        }
    }

    public static readonly List<Yard> Placed = [];
    /// <summary>Weitere eingeebnete Flächen ohne Zufahrt (Stellplatz-Blöcke der Parkplätze, <see cref="CarParks"/>):
    /// im Gelände wie ein Hof behandelt (eben, Übergang, Straßengelände endet davor).</summary>
    public static readonly List<Flat> Flats = [];
    /// <summary>Ebene Fläche: Höhe <paramref name="Level"/> in ihrer Mitte, optional mit Gefälle (m je m) – Parkplatz am
    /// Hang.</summary>
    public readonly record struct Flat(Box Area, float Level, Vector2 Grad = default)
    {
        public float At(Vector2 p) => Level + Vector2.Dot(Grad, p - Area.C);
        public static implicit operator Flat((Box Area, float Level) t) => new(t.Area, t.Level);
    }
    /// <summary>Die Flächen je Rasterzelle, samt allen bis <see cref="Reach"/> m daneben: Die Stellplatz-Blöcke der Parkplätze sind Tausende,
    /// und das Gelände fragt an Millionen Punkten.</summary>
    sealed class FlatIndex
    {
        public const float Reach = 64f, Cell = 64f;
        readonly Dictionary<(int, int), List<Flat>> cells = [];
        readonly List<Flat> all;
        static readonly List<Flat> none = [];
        public FlatIndex(List<Flat> flats)
        {
            all = flats;
            foreach (var f in flats)
            {
                var cs = f.Area.Corners(Reach);
                for (int i = (int)MathF.Floor(cs.Min(c => c.X) / Cell); i <= (int)MathF.Floor(cs.Max(c => c.X) / Cell); i++)
                    for (int j = (int)MathF.Floor(cs.Min(c => c.Y) / Cell); j <= (int)MathF.Floor(cs.Max(c => c.Y) / Cell); j++)
                    {
                        if (!cells.TryGetValue((i, j), out var l)) cells[(i, j)] = l = [];
                        l.Add(f);
                    }
            }
        }
        /// <summary>Alle Flächen höchstens <paramref name="reach"/> m neben p (und einige weiter weg), in der Reihenfolge der Liste.</summary>
        public List<Flat> Near(Vector2 p, float reach) => reach > Reach ? all
            : cells.TryGetValue(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell)), out var l) ? l : none;
        public bool Holds(List<Flat> flats) => all.Count == flats.Count && (all.Count == 0 || all[0] == flats[0] && all[^1] == flats[^1]);
    }
    static FlatIndex? index;
    static FlatIndex Index() => index is { } x && x.Holds(Flats) ? x : index = new(Flats.ToList());

    /// <summary>Weitere geformte Flächen mit beliebigem Umriss (Parkplätze auf Rastplätzen, <see cref="RestParking"/>); ein
    /// Rechteck aus <see cref="Flats"/> darin hat Vorrang.</summary>
    public static readonly List<FlatRing> Rings = [];
    /// <summary>Fläche mit Umriss und vorgegebener Höhe; daneben auf <paramref name="Soft"/> m Übergang ins Gelände.</summary>
    public sealed record FlatRing(Vector2[] Ring, Func<Vector2, float> At, float Soft = Blend)
    {
        public readonly Vector2 Min = new(Ring.Min(p => p.X), Ring.Min(p => p.Y)), Max = new(Ring.Max(p => p.X), Ring.Max(p => p.Y));
        /// <summary>Weiter weg als <paramref name="m"/> (nach dem umgebenden Rechteck)?</summary>
        public bool Far(Vector2 p, float m) => p.X < Min.X - m || p.X > Max.X + m || p.Y < Min.Y - m || p.Y > Max.Y + m;
        /// <summary>Innen oder höchstens so weit daneben, wie der Übergang ins Gelände reicht?</summary>
        public bool Near(Vector2 p) => !Far(p, Soft) && Distance(p) < Soft;
        /// <summary>Abstand außerhalb (0 innen).</summary>
        public float Distance(Vector2 p)
        {
            if (InRing(Ring, p)) return 0;
            float best = float.MaxValue;
            for (int i = 0, j = Ring.Length - 1; i < Ring.Length; j = i++)
            {
                var e = Ring[i] - Ring[j]; float l2 = e.LengthSquared();
                float t = l2 < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - Ring[j], e) / l2, 0, 1);
                best = MathF.Min(best, Vector2.DistanceSquared(p, Ring[j] + e * t));
            }
            return MathF.Sqrt(best);
        }
        /// <summary>Freie Länge des Strahls o + dir·t bis <see cref="FlatMargin"/> vor den Umriss (0, wenn er dort beginnt).</summary>
        public float Entry(Vector2 o, Vector2 dir, float maxD)
        {
            if (Distance(o) <= FlatMargin) return 0;
            float best = float.MaxValue;
            for (int i = 0, j = Ring.Length - 1; i < Ring.Length; j = i++)
            {
                var e = Ring[i] - Ring[j]; var w = Ring[j] - o;
                float den = dir.X * e.Y - dir.Y * e.X;
                if (MathF.Abs(den) < 1e-7f) continue;
                float t = (w.X * e.Y - w.Y * e.X) / den, f = (w.X * dir.Y - w.Y * dir.X) / den;
                if (t > 0 && f >= 0 && f <= 1) best = MathF.Min(best, t);
            }
            return MathF.Min(maxD, MathF.Max(0, best - FlatMargin));
        }
    }
    /// <summary>Gibt es eingeebnete Flächen (Höfe, <see cref="Flats"/> oder <see cref="Rings"/>)?</summary>
    public static bool Any => Placed.Count > 0 || Flats.Count > 0 || Rings.Count > 0;
    /// <summary>Spalten von Straßengelände, die vor einem Hof enden (<see cref="RayFree"/>).</summary>
    public static int RaysClamped;
    /// <summary>Straßen, an denen eine Hofzufahrt endet: Ziel für die Sackgassen-Netze (<see cref="DeadEnds"/>).</summary>
    public static readonly HashSet<RoadEntry> AccessRoads = [];

    static float HalfWidth(RoadEntry r, int seg, Dictionary<RoadEntry, ResolvedStyle[]>? styles)
    {
        if (styles is not null && styles.TryGetValue(r, out var st) && seg < st.Length)
            return st[seg].Width / 2 + MathF.Abs(st[seg].Offset);
        string hw = RunAt(r, seg)?.Highway ?? "";
        return hw switch
        {
            "motorway" or "trunk" => 12f,
            "motorway_link" or "trunk_link" or "primary" or "secondary" or "tertiary" => 5f,
            "footway" or "path" or "cycleway" or "bridleway" or "steps" or "track" => 2.5f,
            _ => 4f,
        };
    }

    static RunEntry? RunAt(RoadEntry r, int seg) =>
        r.Runs.Count == 0 ? null : r.Runs.FirstOrDefault(x => x.From <= seg && seg < x.To) ?? r.Runs[^1];

    static bool Minor(string hw) => hw is "footway" or "path" or "cycleway" or "bridleway" or "steps" or "pedestrian" or "track";

    static bool InRing(IReadOnlyList<Vector2> r, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>Höfe für alle gesetzten Firmen-Depots planen (nach <see cref="Junctions.FinishDepots"/>, vor Gebäuden
    /// und Gelände). Trägt die Höfe als Depot-Zonen (Gebäude, Bäume, Parkplätze halten Abstand) und als Bodenbedeckung
    /// „yard“ ein und verlegt die Abstellplätze. Rückgabe: Anzahl Höfe.</summary>
    public static int Plan(Map map, IntermediateFile input, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]>? styles,
                           List<string> warnings)
    {
        Placed.Clear(); AccessRoads.Clear();
        if (!Enabled || input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid) return 0;
        var lanes = PrefabFootprint.All(map);
        var lanes3 = PrefabFootprint.All3(map);
        var buildings = input.Buildings.Select(b =>
        {
            float a = (float)b.Angle * MathF.PI / 180f;
            return new Box(new Vector2((float)b.Center[0], (float)b.Center[1]), new Vector2(MathF.Cos(a), MathF.Sin(a)),
                           (float)b.Length / 2, (float)b.Width / 2);
        }).ToList();
        var water = input.Water.Where(w => w.Outer.Count >= 3).Select(w => w.Outer.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray()).ToList();
        var waterways = input.Waterways.Where(w => w.Points.Count >= 2)
            .Select(w => (Pts: w.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray(), Half: (float)w.Width / 2)).ToList();
        // Straßenstücke (Achse, halbe Breite, Höhe, ob als Zufahrtsziel geeignet)
        var segs = new List<(Vector2 A, Vector2 B, float YA, float YB, float Half, RoadEntry Road, bool Target, bool Minor, bool Elevated)>();
        foreach (var r in roads)
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var run = RunAt(r, k);
                string hw = run?.Highway ?? "";
                bool elevated = run is { Bridge: true } || run is { Tunnel: true };
                bool target = r.Role is not ("core" or "link" or "rail" or "visible") && !Minor(hw)
                              && hw is not ("motorway" or "motorway_link" or "trunk" or "trunk_link") && !elevated;
                segs.Add((new Vector2((float)r.Points[k][0], (float)r.Points[k][2]), new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]),
                          (float)r.Points[k][1], (float)r.Points[k + 1][1], HalfWidth(r, k, styles), r, target, Minor(hw), elevated));
            }
        var depotZones = Junctions.DepotZones.Select(z => z.ToArray()).ToList();
        var inv = CultureInfo.InvariantCulture;

        foreach (var d in Junctions.DepotPlans)
        {
            if (d.IsGarage || d.Placed is null) continue;
            // Supermarkt, Depots mit eigenem Haus: haben ihre Laderampen im Prefab – kein eigener Hof daneben (wirkte wie eine zweite Verladestelle)
            if (d.Def.Kind == "retail" || d.Def.Body is not null) continue;
            var company = d.Placed.SlaveItems.OfType<Company>().FirstOrDefault();
            if (company is null || company.SpawnPoints.Count == 0) continue;
            var plot = d.Site.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
            var plotL = plot.ToList();
            bool gated = d.Site.Gated;
            // Firmenfläche mit Straße hinein: Zufahrt nur zu einer Straße mindestens GateDepth m auf der Fläche, ganz
            // auf der Fläche (keine Einfahrt von einer Straße außen herum)
            bool GateOk(Vector2 f, Vector2 p)
            {
                if (Junctions.PolyDepth(p, plotL) < Junctions.GateDepth) return false;
                float l = Vector2.Distance(f, p);
                for (float a = 0; a <= l; a += 2) if (!InRing(plot, Vector2.Lerp(f, p, l < 1e-3f ? 0 : a / l))) return false;
                return true;
            }
            string site = $"Firmenfläche w{d.Site.OsmWay} ({d.Def.Prefab.Unit})";
            if (plot.Length < 3) { warnings.Add($"Info: Hof: {site}: keine Fläche – Plätze bleiben im Prefab"); continue; }
            int n = company.SpawnPoints.Count;
            bool store = Props is { Models.Count: > 0 };
            float hw = (n - 1) * Spacing / 2 + Side, hlMax = (Back + (store ? StoreDepth : 0) + Front) / 2;
            var cp = new Vector2(company.Node.Position.X, company.Node.Position.Z);
            var min = new Vector2(plot.Min(p => p.X), plot.Min(p => p.Y)); var max = new Vector2(plot.Max(p => p.X), plot.Max(p => p.Y));
            // Hindernisse in der Nähe vorab auswählen
            float reach = MathF.Sqrt(hlMax * hlMax + hw * hw) + AccessMax + 20;
            bool Near(Vector2 p) => p.X > min.X - reach && p.X < max.X + reach && p.Y > min.Y - reach && p.Y < max.Y + reach;
            // Strecke durch das erweiterte Rechteck (lange Straßenstücke, Ufer: beide Enden können weit weg sein)
            var near = new Box((min + max) / 2, Vector2.UnitX, (max.X - min.X) / 2 + reach, (max.Y - min.Y) / 2 + reach);
            bool NearSeg(Vector2 a, Vector2 b) => near.Hits(a, b, 0);
            bool NearRing(Vector2[] r) => InRing(r, near.C) || r.Zip(r.Skip(1).Append(r[0])).Any(e => NearSeg(e.First, e.Second));
            var nb = buildings.Where(b => Near(b.C)).ToList();
            var nl = lanes.Where(Near).ToList();
            var nl3 = lanes3.Where(q => Near(new Vector2(q.X, q.Z))).ToList();
            var ns = segs.Where(s => NearSeg(s.A, s.B)).ToList();
            var nw = water.Where(NearRing).ToList();
            var nww = waterways.Where(w => w.Pts.Zip(w.Pts.Skip(1)).Any(e => NearSeg(e.First, e.Second))).ToList();
            var nz = depotZones.Where(NearRing).ToList();
            var others = Placed.SelectMany(y => new[] { y.Area, y.Access }).ToList();

            bool Free(Box b, float bClear, bool access, RoadEntry? targetRoad)
            {
                foreach (var o in nb) if (b.Overlaps(o, bClear)) return false;
                foreach (var o in others) if (b.Overlaps(o, Clear)) return false;
                foreach (var q in nl) if (b.Contains(q, access ? 2f : LaneClear)) return false;
                foreach (var z in nz)
                {
                    foreach (var q in z) if (b.Contains(q, Clear)) return false;
                    foreach (var q in b.Corners()) if (InRing(z, q)) return false;
                    for (int i = 0, j = z.Length - 1; i < z.Length; j = i++) if (b.Hits(z[j], z[i], Clear)) return false;
                }
                foreach (var w in nw)
                {
                    foreach (var q in w) if (b.Contains(q, Clear)) return false;
                    if (InRing(w, b.C) || b.Corners().Any(q => InRing(w, q))) return false;
                    for (int i = 0, j = w.Length - 1; i < w.Length; j = i++) if (b.Hits(w[j], w[i], Clear)) return false;
                }
                foreach (var (pts, half) in nww)
                    for (int i = 0; i + 1 < pts.Length; i++) if (b.Hits(pts[i], pts[i + 1], half + Clear)) return false;
                foreach (var s in ns)
                {
                    if (access && (s.Road == targetRoad || s.Minor)) continue;   // Zufahrt endet an der Straße, quert Wege
                    if (b.Hits(s.A, s.B, s.Half + (access ? 0.5f : Clear))) return false;
                }
                return true;
            }

            // Böschung zu Straßen neben dem Hof: Höhenunterschied höchstens MaxBank × Abstand vom Fahrbahnrand bis an
            // den ebenen Rand (das Straßengelände läuft dort gerade auf Hofhöhe, TerrainFill.FlatNear); zu Prefab-Spuren
            // (samt Randpunkten) höchstens mit der Böschung des Füllgeländes (TerrainFill.FlatAreaNear)
            bool Banks(Box b, float level)
            {
                foreach (var q in nl3)
                {
                    float gap = MathF.Max(b.Distance(new Vector2(q.X, q.Z)) - FlatMargin, 0);
                    if (MathF.Abs(level - q.Y) > gap * CoverCap.Slope + BankTol) return false;
                }
                float rad = MathF.Sqrt(b.HL * b.HL + b.HW * b.HW) + 20;
                foreach (var s in ns)
                {
                    if (s.Minor || s.Elevated) continue;
                    float sl = Vector2.Distance(s.A, s.B);
                    if (Vector2.Distance(s.A, b.C) > rad + sl && Vector2.Distance(s.B, b.C) > rad + sl) continue;
                    int k = Math.Max(1, (int)MathF.Ceiling(sl / 2));
                    for (int i = 0; i <= k; i++)
                    {
                        float t = (float)i / k;
                        float gap = MathF.Max(b.Distance(Vector2.Lerp(s.A, s.B, t)) - s.Half - FlatMargin, 0);
                        if (MathF.Abs(level - (s.YA + (s.YB - s.YA) * t)) > gap * MaxBank + BankTol) return false;
                    }
                }
                return true;
            }

            // mit Lagerstreifen, sonst ohne
            var best = store ? Search(Back + StoreDepth) : null;
            best ??= Search(Back);
            Yard? Search(float back)
            {
                float hl = (back + Front) / 2;
                Yard? best = null; float bestScore = float.MaxValue;
                for (float ang = 0; ang < 360; ang += AngleStep)
                {
                    float ar = ang * MathF.PI / 180f;
                    var u = new Vector2(MathF.Cos(ar), MathF.Sin(ar));
                    for (float x = min.X; x <= max.X; x += Step)
                        for (float z = min.Y; z <= max.Y; z += Step)
                        {
                            var c = new Vector2(x, z);
                            float dist = Vector2.Distance(c, cp);
                            if (dist > MaxDistance || !InRing(plot, c)) continue;
                            var box = new Box(c, u, hl, hw);
                            if (box.Corners().Count(q => InRing(plot, q)) < 3) continue;
                            // großteils auf der Fläche
                            int inside = 0, total = 0;
                            var hs = new List<float>();
                            for (float a = -hl; a <= hl + 0.01f; a += 3)
                                for (float bq = -hw; bq <= hw + 0.01f; bq += 3)
                                {
                                    var q = c + u * a + box.V * bq;
                                    total++;
                                    if (InRing(plot, q)) inside++;
                                    float h = grid.HeightAt(q.X, q.Y);
                                    if (!float.IsNaN(h)) hs.Add(h);
                                }
                            if (inside < 0.9f * total || hs.Count < total) continue;
                            float relief = hs.Max() - hs.Min();
                            if (relief > MaxRelief) continue;
                            if (!Free(box, BuildingClear, false, null)) continue;
                            // Zufahrt: vom Mittelpunkt der Vorderkante zur nächsten geeigneten Straße (höchstens 60° schräg)
                            var f = c + u * hl;
                            (Vector2 R, float Y, RoadEntry Road, float Len)? acc = null;
                            foreach (var s in ns)
                            {
                                if (!s.Target) continue;
                                var ab = s.B - s.A; float l2 = ab.LengthSquared();
                                if (l2 < 1e-4f) continue;
                                float t = Math.Clamp(Vector2.Dot(f - s.A, ab) / l2, 0, 1);
                                var p = s.A + ab * t;
                                var dv = p - f; float dl = dv.Length();
                                if (dl < 1e-3f) continue;
                                float len = dl - s.Half;                                       // bis zum Fahrbahnrand
                                if (len < 2f || len > AccessMax || Vector2.Dot(dv / dl, u) < 0.5f) continue;
                                if (acc is { } a0 && a0.Len <= len) continue;
                                if (gated && !GateOk(f, p)) continue;
                                acc = (f + dv / dl * len, s.YA + (s.YB - s.YA) * t, s.Road, len);
                            }
                            if (acc is not { } ac) continue;
                            var accBox = new Box((f + ac.R) / 2, Vector2.Normalize(ac.R - f), ac.Len / 2, AccessHalf);
                            if (!Free(accBox, 1f, true, ac.Road)) continue;
                            // Höhe: Mittel des Geländes, so nah an der Straße, dass die Zufahrt nicht zu steil wird
                            float level = hs.Average();
                            float maxDy = MaxRampGrade * ac.Len;
                            level = Math.Clamp(level, ac.Y - maxDy, ac.Y + maxDy);
                            float earth = hs.Max(h => MathF.Abs(h - level));
                            if (earth > MaxEarth) continue;
                            float score = dist + 3 * earth + 0.3f * ac.Len + relief;
                            if (score >= bestScore || !Banks(box, level)) continue;
                            bestScore = score;
                            best = new Yard(d, box, f, ac.R, level, ac.Y, ac.Road, relief, earth, dist, n, back);
                        }
                }
                return best;
            }
            if (best is null)
            {
                warnings.Add($"Info: Hof: {site}: kein Platz auf der Fläche (frei, eben, mit Zufahrt bis {AccessMax:0} m" +
                             (gated ? $" zu einer Straße mind. {Junctions.GateDepth:0} m auf der Firmenfläche" : "") + ") – Plätze bleiben im Prefab");
                continue;
            }
            Placed.Add(best);
            AccessRoads.Add(best.RoadEntry);
            MoveSpawns(company, best);
            // Lagerstreifen: Objekte nach der Art der Firma (fest je Fläche)
            if (best.Store && Props is { } cat)
            {
                best.Items.AddRange(YardProps.Layout(best.Area, best.Level, YardProps.SetFor(d.Kind), cat, (int)(d.Site.OsmWay % int.MaxValue)));
                YardProps.Add(map, best.Items);
            }
            // Gebäude, Bäume und Parkplätze halten Abstand wie zu einem Depot; Hofbelag als Bodenbedeckung
            foreach (var b in new[] { best.Area, best.Access })
            {
                var poly = b.Corners().ToList();
                Junctions.DepotZones.Add(poly);
                input.Landcover.Add(new LandcoverEntry
                {
                    Osm = $"yard{Placed.Count}", Kind = "yard",
                    Outer = [.. poly.Append(poly[0]).Select(p => new double[] { p.X, p.Y })],
                });
            }
            if (Environment.GetEnvironmentVariable("OSM2ETS_YARDJSON") is { } yj)
                File.AppendAllText(yj, System.Text.Json.JsonSerializer.Serialize(new
                {
                    site = d.Site.OsmWay, plot = plot.Select(q => new[] { q.X, q.Y }), zone = d.Zone.Select(q => new[] { q.X, q.Y }),
                    area = best.Area.Corners().Select(q => new[] { q.X, q.Y }), access = best.Access.Corners().Select(q => new[] { q.X, q.Y }),
                    company = new[] { cp.X, cp.Y }, road = best.Road,
                    spots = Enumerable.Range(0, company.SpawnPoints.Count).Select(i => new[] { company.SpawnPoints[i].Node.Position.X, company.SpawnPoints[i].Node.Position.Z }),
                    props = best.Items.Select(it => new { token = it.Model.Token, variant = it.Model.Variant, look = it.Look, y = it.Origin.Y,
                                                          box = it.Footprint.Corners().Select(q => new[] { q.X, q.Y }) }),
                }) + "\n");
            string storeNote = best.Store
                ? $", Lagerstreifen hinten mit {best.Items.Count} Objekten ({YardProps.SetFor(d.Kind)}: " +
                  string.Join(", ", best.Items.GroupBy(i => $"{i.Model.Token}/{i.Model.Variant}").Select(g => $"{g.Count()}× {g.Key}")) + ")"
                : store ? ", ohne Lagerstreifen (kein Platz)" : "";
            warnings.Add(string.Create(inv, $"Info: Hof: {site}: {n} Plätze auf {best.Area.HL * 2:0} × {best.Area.HW * 2:0} m, Mitte {best.Distance:0} m vom Firmenpunkt, " +
                $"eingeebnet auf {best.Level:0.0} m (Gelände {best.Relief:0.0} m Unterschied, Auf-/Abtrag bis {best.Earth:0.0} m), Zufahrt {best.AccessLength:0} m zu {best.Road} " +
                $"({MathF.Abs(best.Level - best.RoadY) / MathF.Max(best.AccessLength, 1) * 100:0} %{(gated ? ", Straße auf der Firmenfläche" : "")})") + storeNote);
        }
        return Placed.Count;
    }

    /// <summary>Abstellplätze in eine Reihe auf dem Hof: Abladen (leicht, mittel, schwer), dann die Auflieger-Plätze;
    /// Knoten <see cref="Yard.BackDepth"/> m vor der Hinterkante, Fahrtrichtung zur Zufahrt (der Lkw steht davor).</summary>
    static void MoveSpawns(Company company, Yard y)
    {
        var list = Enumerable.Range(0, company.SpawnPoints.Count).Select(i => company.SpawnPoints[i])
            .OrderBy(s => s.DepotType == CompanyDepotType.Load ? 1 : 0).ThenBy(s => (int)s.Difficulty).ToList();
        var u = y.Area.U; var v = y.Area.V;
        var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-u.X, -u.Y));
        for (int k = 0; k < list.Count; k++)
        {
            var p = y.Area.C - u * (y.Area.HL - y.BackDepth) + v * ((k - (list.Count - 1) / 2f) * Spacing);
            list[k].Node.Move(new Vector3(p.X, y.Level + SpotLift, p.Y));
            list[k].Node.Rotation = rot;
        }
    }

    /// <summary>Höhe des Geländes nach den Höfen: im Hof eben, auf der Zufahrt gleichmäßig vom Hof zur Straße, darum
    /// <see cref="Blend"/> m Übergang (stärkster Einfluss gewinnt). Als letzte Nachbearbeitung des Rasters.</summary>
    public static Func<float, float, float, float> Post(Func<float, float, float, float>? inner)
    {
        var yards = Placed.ToList();
        var flats = new FlatIndex(Flats.ToList());
        var rings = Rings.ToList();
        return (x, z, h) =>
        {
            if (inner is not null) h = inner(x, z, h);
            var p = new Vector2(x, z);
            float bestW = 0, bestH = h;
            foreach (var f in flats.Near(p, Blend + 1))
            {
                float df = f.Area.Distance(p) - 1f;
                float wf = df <= 0 ? 1 : Math.Clamp(1 - df / Blend, 0, 1);
                if (wf > bestW) { bestW = wf; bestH = f.At(p); }
            }
            if (bestW < 1)
                foreach (var f in rings)
                {
                    if (f.Far(p, f.Soft + 1f)) continue;
                    float df = f.Distance(p) - 1f;
                    float wf = df <= 0 ? 1 : Math.Clamp(1 - df / f.Soft, 0, 1);
                    if (wf > bestW) { bestW = wf; bestH = f.At(p); }
                }
            foreach (var y in yards)
            {
                float dy = y.Area.Distance(p) - 1f;                 // 1 m Rand eben
                float wy = dy <= 0 ? 1 : Math.Clamp(1 - dy / Blend, 0, 1);
                if (wy > bestW) { bestW = wy; bestH = y.Level; }
                var ab = y.Access;
                float da = ab.Distance(p) - 1f;
                float wa = da <= 0 ? 1 : Math.Clamp(1 - da / Blend, 0, 1);
                if (wa > bestW)
                {
                    float t = Math.Clamp(Vector2.Dot(p - y.F, ab.U) / MathF.Max(2 * ab.HL, 1e-3f), 0, 1);
                    bestW = wa; bestH = y.Level + (y.RoadY - y.Level) * t;
                }
            }
            return bestW > 0 ? h + (bestH - h) * bestW : h;
        };
    }

    /// <summary>Rechtecke für feinere Füllreihen (<see cref="TerrainFill.ExtraZoneRects"/>).</summary>
    public static IEnumerable<(Vector2 Min, Vector2 Max, bool Fine)> ZoneRects() =>
        Placed.SelectMany(y => new[] { y.Area, y.Access }).Concat(Flats.Select(f => f.Area)).Select(b =>
        {
            var cs = b.Corners(2f);
            return (new Vector2(cs.Min(q => q.X), cs.Min(q => q.Y)), new Vector2(cs.Max(q => q.X), cs.Max(q => q.Y)), false);
        }).Concat(Rings.Select(r => (r.Min - new Vector2(2), r.Max + new Vector2(2), false)));

    /// <summary>Abstand zur ebenen Fläche eines Hofs (Hof und Zufahrt samt <see cref="FlatMargin"/>; 0 innen) –
    /// für das Straßengelände (<see cref="TerrainFill.FlatNear"/>).</summary>
    public static float FlatDistance(float x, float z)
    {
        var p = new Vector2(x, z);
        float best = float.MaxValue;
        foreach (var y in Placed)
        {
            if (Vector2.Distance(p, y.Area.C) > y.Area.HL + y.Area.HW + y.AccessLength + TerrainFill.FlatReach + FlatMargin) continue;
            best = MathF.Min(best, MathF.Max(y.Area.Distance(p) - FlatMargin, 0));
            best = MathF.Min(best, MathF.Max(y.Access.Distance(p) - FlatMargin, 0));
        }
        foreach (var (fa, _, _) in Index().Near(p, TerrainFill.FlatReach + FlatMargin))
        {
            if (Vector2.Distance(p, fa.C) > fa.HL + fa.HW + TerrainFill.FlatReach + FlatMargin) continue;
            best = MathF.Min(best, MathF.Max(fa.Distance(p) - FlatMargin, 0));
        }
        foreach (var r in Rings)
            if (best > 0 && !r.Far(p, TerrainFill.FlatReach + FlatMargin)) best = MathF.Min(best, MathF.Max(r.Distance(p) - FlatMargin, 0));
        return best;
    }

    /// <summary>Abstand zur ebenen Hoffläche (ohne Zufahrt; samt <see cref="FlatMargin"/>; 0 innen) – für das
    /// Füllgelände (<see cref="TerrainFill.FlatAreaNear"/>). <see cref="Flats"/> weiter weg als <see cref="FlatIndex.Reach"/> zählen nicht (das
    /// Füllgelände begrenzt damit nur Böschungen).</summary>
    public static float AreaDistance(float x, float z)
    {
        var p = new Vector2(x, z);
        float best = float.MaxValue;
        foreach (var y in Placed) best = MathF.Min(best, MathF.Max(y.Area.Distance(p) - FlatMargin, 0));
        foreach (var (fa, _, _) in Index().Near(p, FlatIndex.Reach)) best = MathF.Min(best, MathF.Max(fa.Distance(p) - FlatMargin, 0));
        // weiter weg genügt der Abstand zum umgebenden Rechteck (er ist höchstens so groß wie der echte)
        foreach (var r in Rings)
            if (best > 0) best = MathF.Min(best, MathF.Max((r.Far(p, 20) ? Vector2.Distance(p, Vector2.Clamp(p, r.Min, r.Max)) : r.Distance(p)) - FlatMargin, 0));
        return best;
    }

    /// <summary>Freie Länge eines Strahls vom Rand einer Straße bis zur ebenen Fläche eines Hofs (Spalten des
    /// Straßengeländes enden davor, seine großen Quads hingen sonst schräg hinein). Über die eigene Zufahrt läuft
    /// das Gelände der Zielstraße weiter (es folgt dort der Rampe).</summary>
    public static float RayFree(Vector2 o, Vector2 dir, float maxD, RoadEntry owner)
    {
        float best = maxD;
        foreach (var y in Placed)
        {
            if (Vector2.Distance(o, y.Area.C) > maxD + y.Area.HL + y.Area.HW + y.AccessLength + FlatMargin) continue;
            best = MathF.Min(best, Entry(y.Area, o, dir, maxD));
            if (!ReferenceEquals(owner, y.RoadEntry)) best = MathF.Min(best, Entry(y.Access, o, dir, maxD));
        }
        foreach (var (fa, _, _) in Index().Near(o, maxD + FlatMargin))
        {
            if (Vector2.Distance(o, fa.C) > maxD + fa.HL + fa.HW + FlatMargin) continue;
            best = MathF.Min(best, Entry(fa, o, dir, maxD));
        }
        foreach (var r in Rings)
            if (!r.Far(o, maxD + FlatMargin)) best = MathF.Min(best, r.Entry(o, dir, best));
        if (best < maxD) RaysClamped++;
        return best;
    }

    /// <summary>Abstand, ab dem der Strahl o + dir·t (0 ≤ t ≤ maxD) im um <see cref="FlatMargin"/> vergrößerten
    /// Rechteck liegt (0, wenn er darin beginnt; maxD, wenn er es nicht trifft).</summary>
    static float Entry(Box b, Vector2 o, Vector2 dir, float maxD)
    {
        var la = b.Local(o); var d = new Vector2(Vector2.Dot(dir, b.U), Vector2.Dot(dir, b.V)) * maxD;
        float hx = b.HL + FlatMargin, hy = b.HW + FlatMargin;
        float t0 = 0, t1 = 1;
        foreach (var (p, q) in new[] { (-d.X, la.X + hx), (d.X, hx - la.X), (-d.Y, la.Y + hy), (d.Y, hy - la.Y) })
        {
            if (MathF.Abs(p) < 1e-9f) { if (q < 0) return maxD; continue; }
            float r = q / p;
            if (p < 0) { if (r > t1) return maxD; if (r > t0) t0 = r; }
            else { if (r < t0) return maxD; if (r < t1) t1 = r; }
        }
        return t0 * maxD;
    }

    /// <summary>Kontrolle am geschriebenen Gelände (Füll- und Straßengelände): Höhen der Eckpunkte im Hof gegen
    /// die Hofhöhe. Erwartet: Füllgelände <see cref="TerrainFill.FillDrop"/> darunter, kein Straßengelände.</summary>
    public static IEnumerable<string> CheckWritten(Map map)
    {
        int n = Placed.Count;
        var fill = new (float Lo, float Hi, int N)[n]; var road = new (float Lo, float Hi, int N)[n];
        for (int k = 0; k < n; k++) { fill[k] = (float.MaxValue, float.MinValue, 0); road[k] = (float.MaxValue, float.MinValue, 0); }
        void Side(Vector3 pa, RoadTerrain? side, (float Lo, float Hi, int N)[] acc)
        {
            if (side?.QuadData is not { } q) return;
            foreach (var o in q.Offsets)
            {
                var w = pa + o.Data;   // Weltachsen ab dem Anfangsknoten (Füllgelände, Straßengelände Modus C/D)
                var p = new Vector2(w.X, w.Z);
                for (int k = 0; k < n; k++)
                {
                    if (!Placed[k].Area.Contains(p)) continue;
                    float dh = w.Y - Placed[k].Level;
                    acc[k] = (MathF.Min(acc[k].Lo, dh), MathF.Max(acc[k].Hi, dh), acc[k].N + 1);
                }
            }
        }
        float reach = Placed.Count == 0 ? 0 : Placed.Max(y => y.Area.HL + y.Area.HW) + TerrainFill.MaxPiece + 100;
        foreach (var it in map.MapItems.Values)
        {
            if (it is not (Terrain or Road)) continue;
            var node = it is Terrain t0 ? t0.Node : ((Road)it).Node;
            var c = new Vector2(node.Position.X, node.Position.Z);
            if (!Placed.Any(y => Vector2.Distance(c, y.Area.C) < reach)) continue;
            if (it is Terrain t) { Side(t.Node.Position, t.Left?.Terrain, fill); Side(t.Node.Position, t.Right?.Terrain, fill); }
            else if (it is Road r) { Side(r.Node.Position, r.Left?.Terrain, road); Side(r.Node.Position, r.Right?.Terrain, road); }
        }
        var inv = CultureInfo.InvariantCulture;
        for (int k = 0; k < n; k++)
        {
            var y = Placed[k];
            string F((float Lo, float Hi, int N) a) => a.N == 0 ? "–" : string.Create(inv, $"{a.Lo:+0.00;−0.00;0.00}…{a.Hi:+0.00;−0.00;0.00} m");
            yield return string.Create(inv, $"Info: Hof w{y.Depot.Site.OsmWay}: Gelände im Hof gegen die Hofhöhe {y.Level:0.00} m: " +
                $"Füllgelände {F(fill[k])} ({fill[k].N} Punkte), Straßengelände {F(road[k])} ({road[k].N} Punkte); Plätze {SpotLift:0.00} m darüber");
        }
    }
}
