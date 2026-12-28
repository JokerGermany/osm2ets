// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Parkplätze auf Firmenflächen (Zwischenformat: car_parks, amenity=parking ebenerdig, auch Kundenparkplätze): Die
/// OSM-Fläche bekommt den Untergrund nach surface (Bodenbedeckung, <see cref="Landcover"/>), darauf liegen Blöcke der
/// Stellplatz-Markierung „parked cars 02 empty“ (model.778 aus model.base_vehicle.sii, Grundspiel: zwei Reihen à
/// 16 Plätze Rücken an Rücken, 10,2 × 40,4 m, ein flaches Decal 4 cm über dem Ursprung). Blöcke stehen in Reihen an
/// der Längsseite der Fläche, quer dazu mit Fahrgassen dazwischen; nur ganz auf der Fläche, frei von Depots und Höfen,
/// Gebäuden, Straßen und Prefab-Spuren. Unter den Blöcken wird das Gelände eingeebnet (<see cref="Yards.Flats"/>).
/// Dazu Reihen an den Fahrgassen und Rändern (<see cref="LineCurve"/>), Reihen im freien Inneren, Lkw zwischen den Fahrgassen großer
/// Plätze (<see cref="TruckPool"/>) und Autos längs in schmalen Streifen am Straßenrand. Aus: OSM2ETS_NO_CARPARKS=1.
/// <para>Ungeprüft: Aussehen der Markierung und der Untergründe im Spiel; Maße aus der .pmg (ETS2 1.62).</para>
/// </summary>
public static class CarParks
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_CARPARKS") is null;
    /// <summary>Stellplatz-Markierung: Kürzel, Variante, Look, Bounding-Box (Modellkoordinaten: x quer, y Höhe, z lang).</summary>
    public const string Token = "778", Variant = "default", Look = "default";
    public static readonly Vector3 ModelMin = new(-5.10f, 0.0f, -20.18f), ModelMax = new(5.10f, 0.05f, 20.18f);
    /// <summary>Block quer und lang, Fahrgasse zwischen zwei Blöcken (m).</summary>
    public const float BlockW = 10.2f, BlockL = 40.36f, Aisle = 6.5f;
    /// <summary>Abstand zum Rand der Fläche, zu Fahrbahnrändern, Gebäuden, Depots/Höfen, Prefab-Spuren (m).</summary>
    public const float EdgeClear = 0.5f, RoadClear = 1.5f, BuildingClear = 1f, ZoneClear = 1f, LaneClear = 3f;
    /// <summary>Auf-/Abtrag unter einem Block höchstens (m); Höhe des Depots übernehmen bis (m).</summary>
    public const float MaxEarth = 1.5f, DepotSnap = 1f;
    /// <summary>Auf Plätzen ab so viel m² mindestens so weit (m) vom Rand: Auf-/Abtrag höchstens (m).</summary>
    public const float InnerLot = 3000f, InnerRim = 8f, InnerEarth = 3.5f;
    /// <summary>Raster der Suche: Versatz längs/quer (m).</summary>
    public const float Step = 2f;
    /// <summary>Freies Inneres auffüllen ab so viel m² Platz, Reihen dort mit mindestens so vielen Stellplätzen.</summary>
    public const float FillArea = 500f; public const int FillStalls = 3;

    /// <summary>Geparkte Autos: Hookup aus dem Pool „traffic.parked.car.common“ je Stellplatz, Knoten an der Front des
    /// Autos (wie SCS, z. B. Eindhoven). Das Spiel setzt dort zur Laufzeit ein Auto oder keins, je nach Tageszeit und
    /// Kontext (Gewerbe: tagsüber mehr als nachts, siehe <see cref="ContextRule"/>).</summary>
    public const string CarPool = "traffic.parked.car.common";
    /// <summary>Parkplätze ab so viel m², die nicht für Kunden sind: schräge Lkw-Plätze zum Durchfahren zwischen zwei parallelen Fahrgassen
    /// (Markierung und Maße wie auf Rastplätzen, <see cref="RestParking.TruckCurve"/>), ein Feld je so viel m², mit mindestens
    /// <see cref="TruckRow"/> Plätzen. Jeder <see cref="TrailerEvery"/>-te hat nur einen Auflieger. Belegtes Rechteck (m), freie halbe
    /// Fahrgasse (m). Zwischen den Autos dort jeder <see cref="VanEvery"/>-te ein Transporter.</summary>
    public const string TruckPool = RestParking.TruckPool, TrailerPool = "traffic.parked.trailer", VanPool = "traffic.parked.van";
    public const float TruckLot = 6000f, TruckL = 16.5f, TruckW = 2.6f, TruckLane = 2.2f;
    public const int TrailerEvery = 4, VanEvery = 7, TruckRow = 4;
    /// <summary>Schmale Streifen neben der Straße (im Mittel höchstens so breit, m): Autos längs, je so viel m.</summary>
    public const float KerbWidth = 4f, KerbSlot = 6f, KerbCarL = 4.6f, KerbCarW = 1.8f;
    /// <summary>Parkbucht am Fahrbahnrand: Abstand der Autos zur Fahrbahn; so weit (m) neben dem Rand des Asphalts gehört sie zur Straße; so weit seitlich der Autos
    /// führen die Spuren einer Kreuzung vorbei; so weit ragen sie höchstens aus ihr heraus; bis zu dieser Breite (m) stehen die Autos nur längs.</summary>
    public const float KerbClear = 0.2f, KerbFollow = 5f, KerbLane = 2.1f, KerbOver = 0.3f, KerbParallel = 3.2f;
    /// <summary>So weit (m) reicht die Bucht unter den Asphalt, so weit über das Ende der Straße hinaus; so weit darf ihr Umriss neben deren Bogen liegen.</summary>
    const float KerbLap = 0.4f, KerbEnd = 2f, KerbBend = 0.15f;
    /// <summary>Kontext-Fläche über dem Parkplatz: „[context][zone] Commercial zone - small (car parks at shops, offices,...)“.</summary>
    public const string ContextRule = "commerce_s";
    /// <summary>Stellplätze im Block: 2 Reihen à 16, 2,5 m breit (Linien bei z = −20 … 20), Reihen x ±0,18…5,1 (aus der
    /// .pmg); Abstand der Autofront zur Mittellinie (m).</summary>
    public const int BlockStalls = 16;
    public const float StallW = 2.5f, FrontGap = 0.5f;
    /// <summary>Randreihe: Markierung als Kurve „at parking lines“ (curve.at_2i00j, base.scs), Variante d0_p_l – Grundlinie
    /// entlang der Kurve, Plätze links davon (in Fahrtrichtung der Kurve), 3,06 m breit, 5,05 m tief; Anfangsstück 0,218 m
    /// (erste Trennlinie), je Platz ein Mittelstück, der letzte Platz ist das Endstück (aus der .pmg). Wie in Eindhoven:
    /// Farbe 1 (weiß), Sichtweite 200, Autos vorwärts eingeparkt mit der Front 0,3 m vor der Grundlinie.</summary>
    public const string LineCurve = "at_2i00j", LineStart = "d0_p_l_s", LineCenter = "d0_p_l", LineEnd = "d0_p_l_e";
    public const float LineStallW = 3.06f, LineStartL = 0.218f, LineFront = 0.3f;
    public const int RowStalls = 5, MinStalls = 2;
    public static float RowLen(int stalls) => LineStartL + stalls * LineStallW;
    public const float RowL = LineStartL + RowStalls * LineStallW, RowDepth = 5.05f, RowGap = 0.5f;
    public static bool HookupsEnabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PARKED_CARS") is null;
    /// <summary>Service-Wege ohne service=*, die überwiegend auf einer Parkplatzfläche liegen (Zufahrt mitten durch
    /// den Parkplatz): Lauf mit service "car_park_road" (mapping: schmale Fahrbahn), damit daneben Stellplätze passen.
    /// OSM2ETS_NO_PARK_ROADS=1 schaltet ab.</summary>
    public static int MarkParkRoads(List<RoadEntry> roads, List<CarParkEntry> parks, List<BuildingEntry>? buildings = null)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_PARK_ROADS") == "1" || parks.Count == 0) return 0;
        MovedNodes.Clear();
        var rings = parks.Select(p => p.Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray()).ToList();
        Grown.Clear();
        int n = 0;
        foreach (var r in roads)
            foreach (var run in r.Runs)
            {
                if (run.Highway != "service" || run.Service is not null || run.Oneway || run.Lanes > 1) continue;
                float inside = 0, all = 0;
                for (int k = run.From; k < run.To; k++)
                {
                    var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]); var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                    float l = Vector2.Distance(a, b); all += l;
                    if (rings.Any(g => InRing(g, (a + b) / 2))) inside += l;
                }
                if (all > 0 && inside >= 0.5f * all)
                {
                    run.Service = "car_park_road"; n++;
                    // Fläche mit Zufahrt mitten hindurch rundum etwas größer: Platz für Reihen auf beiden Seiten
                    for (int pi = 0; pi < parks.Count; pi++)
                        if (!Grown.Contains(parks[pi].OsmWay) && parks[pi].Points.Count >= 3 && InRing(rings[pi], new Vector2((float)r.Points[(run.From + run.To) / 2][0], (float)r.Points[(run.From + run.To) / 2][2])))
                        if (ParkGrow > 0) { Grow(parks[pi], ParkGrow); rings[pi] = parks[pi].Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray(); Grown.Add(parks[pi].OsmWay); }
                    CenterOnPark(r, run, rings, roads, buildings ?? []);
                }
            }
        return n;
    }
    /// <summary>Größte seitliche Verschiebung (m) einer Parkplatz-Zufahrt.</summary>
    public const float ParkRoadShift = 6f;
    /// <summary>Halbe Fahrbahn (m) einer Parkplatz-Zufahrt (ger4).</summary>
    public const float ParkRoadHalf = 2.25f;
    /// <summary>Halbe sichtbare Fahrbahn (m) einer einspurigen Einbahn-Zufahrt (ger5), aus Editor-Bildern gemessen.</summary>
    public const float OneWayHalf = 2.4f;
    /// <summary>So nah (m) an einer schmalen Straße und längs zu ihr gilt eine OSM-Fahrgasse als durch sie gebaut.</summary>
    public const float AisleBuilt = 6f;
    /// <summary>Überstand (m, negativ) der Reihen beim durchgehenden Packen an einer Kante; die Fläche wächst mit.</summary>
    public const float PackEdge = -0.75f;
    /// <summary>Lagen (m, nach innen) der Reihenrückseite zur Flächenkante beim durchgehenden Packen.</summary>
    public static readonly float[] EdgeOffsets = [0.1f, -0.1f, -0.3f, -0.45f, -0.6f];
    /// <summary>So weit (m) reicht der Parkplatz-Untergrund hinter einer Reihe bis an einen Fußweg.</summary>
    public const float PathStrip = 1.5f;
    /// <summary>Mindestabstand (m) einer Reihe an der Zufahrt zu schmalen Straßen. Kleiner als der Sollabstand 0,55,
    /// damit leichte Knicke der Zufahrt die Reihe nicht verdrängen.</summary>
    public const float AisleRowClear = 0.3f;
    /// <summary>Freie Tiefe (m) vor einer Randreihe, wenn eine schmale Zufahrt davor liegt: bis in die Fahrbahn.</summary>
    public const float RoadAisle = 2f;
    /// <summary>Abstand (m) dicht gesetzter Reihen zur Spurmitte von Kreuzungs-Prefabs (halbe Spur + Rand).</summary>
    public const float AisleLaneClear = 2f;
    /// <summary>Abstand (m) einer Reihe zur Achse eines Fußwegs, der längs an ihr vorbeiführt.</summary>
    public const float FootwayAlong = 0.4f;
    /// <summary>Abstand (m) einer Reihe zur Achse eines Fußwegs, der sie quer trifft (halbe Wegbreite 1,1 + Rand).</summary>
    public const float FootwayCross = 1.2f;
    /// <summary>Abstand (m) zwischen dicht gepackten Reihen an einer Zufahrt/Gasse.</summary>
    public const float PackGap = 0.3f;
    /// <summary>Halbe Breite (m) einer OSM-Fahrgasse auf dem Parkplatz (nur Asphalt, keine Straße).</summary>
    public const float AisleHalf = 3f;
    /// <summary>So schmal (halbe Breite) wird eine Gasse, damit zwei Reihen zwischen zwei Gassen passen; mit dem Abstand der Reihen bleiben 6 m.</summary>
    public const float AisleHalfLeast = 2.46f;
    /// <summary>So nah (m) kommen Doppelreihen der Linie einer Gasse, wenn die Gasse bis zur Reihe gegenüber mindestens AisleClear (m) breit bleibt.</summary>
    public const float AisleHalfOff = 1.2f, AisleClear = 4.5f;
    /// <summary>Reihe an einer Kante, vor der eine OSM-Fahrgasse zu nah liegt: Die Gasse darf dort bis auf diese Breite (m) an die nächste Reihe
    /// heran, ihre Linie so nah (m) an die Plätze. GapAisle: beim Füllen der Lücken danach.</summary>
    public const float NarrowAisle = 4.2f, GapAisle = 3.8f, NarrowLine = 0.6f;
    /// <summary>An den Rändern darf die OSM-Linie der Gasse sogar so weit (m) in die Plätze hineinragen, wenn davor die Breite frei ist.</summary>
    public const float LineInRow = 0.9f;
    /// <summary>Lücken schließen (<c>CloseUp</c>): So lang (m) muss eine Lücke mindestens sein (und so nah schließt ein einzelner
    /// Platz an eine Reihe an), so weit rückt eine Reihe höchstens, in solchen Schritten.
    /// OSM2ETS_NO_SLIDE=1 schaltet ab.</summary>
    public const float SlideGap = 1f, SlideMost = 3f, SlideStep = 0.1f;
    public static bool SlideEnabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SLIDE") != "1";
    /// <summary>So viele Plätze muss ein Rand gewinnen, damit gegenüber der letzte Platz einer Reihe weicht.</summary>
    public const int SwapGain = 3;
    /// <summary>So weit (m) bleiben Reihen am Rand von der Stelle weg, an der eine OSM-Fahrgasse den Parkplatz verlässt.</summary>
    public const float ExitClear = 2.1f;
    /// <summary>So weit (m) bleibt vor den Plätzen frei, die eine Reihe bis in die Ecke verlängern.</summary>
    public const float CornerExit = 3.5f;
    /// <summary>Reihen am Fußweg (<c>FootRows</c>): halbe Breite des Fußwegs und Abstand dazu, wie weit er hinter der Reihe liegen und wie weit die neue Reihe über
    /// sie hinausreichen darf, größte Abweichung von einer Geraden, Gasse davor (nur an der engsten Stelle), so viele Plätze müssen dazukommen.</summary>
    public const float FootHalf = 1.5f, FootEdge = 0.2f, FootBehind = 5f, FootSpan = 9f, FootBow = 0.6f, FootAisle = 3.4f;
    public const int FootGain = 2;
    /// <summary>So weit (m) rücken Reihen eines schmalen Streifens hinter eine Kante zurück, wenn vorn eine Kreuzung hineinragt
    /// (<c>BackRows</c>), und so schmal (m, im Mittel) ist ein solcher Streifen höchstens; Abstand (m) zu abbiegenden Spuren daneben;
    /// so weit (m) hinter den Plätzen darf das Gelände höchstens so viel (m) von der Fläche abweichen.</summary>
    public const float BackMost = 2.25f, BackWidth = 6f, BackMouth = 2.5f, BackFlat = 1.5f, BackEarth = 0.7f;
    /// <summary>So viel (m) darf eine Reihe um die Ecke neben der Ausfahrt des äußersten Platzes stehen.</summary>
    public const float FootTurn = 0.6f;
    /// <summary>Abstand (m) einer Reihe am Fußweg zu den Reihen daneben: Die Plätze haben selbst Luft.</summary>
    public const float FootGap = 0.05f;
    /// <summary>Weg höchstens so weit (m) vor der Ausfahrt einer Reihe in der Ecke, um die er biegt.</summary>
    public const float CornerReach = 6f;
    /// <summary>So nah (m) hinter einer Kante liegt der Rand einer Fahrgasse, zu der sich die Plätze an der Kante öffnen.</summary>
    public const float OutsideLane = 3f;
    public static bool AislesEnabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_AISLE_ROWS") != "1";
    /// <summary>Halbe Breite (m), mit der ein Fußweg für Reihen zählt (plus 0,5 Zuschlag = 1 m zur Achse).</summary>
    public const float FootwayRowHalf = 0f;
    /// <summary>Mindestlänge (m) einer Fortsetzung, damit das gemeinsame Ende mitwandern darf.</summary>
    public const float LooseMinLen = 30f;
    /// <summary>Auslauf (m) der Verschiebung zu festen Enden und Glättungsdurchgänge.</summary>
    public const float ParkTaper = 10f, ParkFixedLen = 8f; public const int ParkSmooth = 4;
    /// <summary>So viel (m) je Seite ist ein Gebäudemodell meist größer als sein OSM-Rechteck.</summary>
    public const float BuildingGrow = 1f;
    static readonly HashSet<long> MovedNodes = [];
    static readonly HashSet<long> Grown = [];
    /// <summary>Vergrößerung (m) einer Parkplatzfläche mit Zufahrt mitten hindurch, rundum.</summary>
    public const float ParkGrow = 0f;
    /// <summary>Umriss rundum um d nach außen versetzen (Gehrung, Ecken höchstens 2·d).</summary>
    static void Grow(CarParkEntry p, float d)
    {
        var P = p.Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToList();
        if (P.Count > 3 && Vector2.Distance(P[0], P[^1]) < 0.01f) P.RemoveAt(P.Count - 1);
        int n = P.Count; float area2 = 0;
        for (int i = 0; i < n; i++) area2 += P[i].X * P[(i + 1) % n].Y - P[(i + 1) % n].X * P[i].Y;
        float sgn = area2 > 0 ? 1 : -1;   // Außennormale je Kante
        var outp = new List<double[]>();
        for (int i = 0; i < n; i++)
        {
            var a = P[(i - 1 + n) % n]; var b = P[i]; var c = P[(i + 1) % n];
            Vector2 N(Vector2 u, Vector2 v) { var t = Vector2.Normalize(v - u); return new Vector2(t.Y, -t.X) * sgn; }
            var m = N(a, b) + N(b, c); float l = m.Length();
            var off = l < 1e-4f ? N(b, c) * d : m / l * MathF.Min(d / MathF.Max(Vector2.Dot(m / l, N(b, c)), 0.5f), 2 * d);
            var q = b + off; outp.Add([q.X, q.Y]);
        }
        // fast konvexe Fläche: konvexe Hülle der um d versetzten Kanten – ohne Zacken an kurzen Kanten und Kerben
        float Area(IList<Vector2> R) { float a = 0; for (int i = 0; i < R.Count; i++) a += R[i].X * R[(i + 1) % R.Count].Y - R[(i + 1) % R.Count].X * R[i].Y; return MathF.Abs(a) / 2; }
        var hull0 = Hull(P);
        if (Area(hull0) <= 1.2f * Area(P))
        {
            var cand = new List<Vector2>();
            for (int i = 0; i < n; i++)
            {
                var a = P[i]; var b = P[(i + 1) % n]; if (Vector2.Distance(a, b) < 1e-3f) continue;
                var t = Vector2.Normalize(b - a); var nn = new Vector2(t.Y, -t.X) * sgn * d;
                cand.Add(a + nn); cand.Add(b + nn);
            }
            var h = Hull(cand);
            if (h.Count >= 3) { outp = h.Select(q => new double[] { q.X, q.Y }).ToList(); }
        }
        outp.Add((double[])outp[0].Clone());
        p.Points = outp;
    }
    static List<Vector2> Hull(List<Vector2> pts)
    {
        var P = pts.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (P.Count < 3) return P;
        float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var H = new List<Vector2>();
        foreach (var q in P) { while (H.Count >= 2 && Cross(H[^2], H[^1], q) <= 0) H.RemoveAt(H.Count - 1); H.Add(q); }
        int lo = H.Count + 1;
        for (int i = P.Count - 2; i >= 0; i--) { var q = P[i]; while (H.Count >= lo && Cross(H[^2], H[^1], q) <= 0) H.RemoveAt(H.Count - 1); H.Add(q); }
        H.RemoveAt(H.Count - 1);
        return H;
    }
    /// <summary>Abstand (m) Achse der Zufahrt – Rand der Fläche, den eine Randreihe neben ihr braucht: halbe Fahrbahn
    /// 2,25 + Abstand 0,5 + Reihe RowDepth + zweimal EdgeClear + 0,1 + Reserve.</summary>
    public const float ParkRowNeed = 2.25f + 0.55f + RowDepth - 0.3f + 0.1f;
    /// <summary>Abstand (m) einer Reihe an der Zufahrt zum Flächenrand (Markierung darf bis fast an den Rand).</summary>
    public const float RoadRowEdge = -0.45f;   // halbe Fahrbahn, Abstand, Reihe, Rand
    /// <summary>Zufahrt auf dem Parkplatz quer zur Fahrtrichtung in die Mitte der Fläche rücken (höchstens
    /// ParkRoadShift, Enden bleiben, zu ihnen hin auf 10 m auslaufend): ist eine Seite breiter, haben danach beide Seiten
    /// Platz für Stellplatz-Reihen.</summary>
    static void CenterOnPark(RoadEntry r, RunEntry run, List<Vector2[]> rings, List<RoadEntry> roads, List<BuildingEntry> buildings)
    {
        if (Environment.GetEnvironmentVariable("OSM2ETS_NO_PARK_CENTER") == "1") return;
        // Abschnitte des Laufs auf höchstens 5 m teilen, damit die Verschiebung der Fläche folgen kann
        {
            var pts = new List<double[]>(); var map = new int[r.Points.Count];
            for (int k = 0; k < r.Points.Count; k++)
            {
                map[k] = pts.Count; pts.Add(r.Points[k]);
                if (k + 1 >= r.Points.Count || k < run.From || k >= run.To) continue;
                var a = r.Points[k]; var b = r.Points[k + 1];
                double len = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[2] - a[2]) * (b[2] - a[2]));
                int m = (int)Math.Ceiling(len / 5);
                for (int j = 1; j < m; j++)
                {
                    double f = (double)j / m;
                    pts.Add([a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f, a[2] + (b[2] - a[2]) * f]);
                }
            }
            foreach (var x in r.Runs) { x.From = map[x.From]; x.To = x.To < map.Length ? map[x.To] : pts.Count - 1; }
            r.Points = pts;
        }
        int last = r.Points.Count - 1;
        var P = r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToArray();
        var arc = new float[P.Length];
        for (int k = 1; k < P.Length; k++) arc[k] = arc[k - 1] + Vector2.Distance(P[k - 1], P[k]);
        var shifts = new Vector2[P.Length];
        var paths = roads.Where(o => o != r && o.Runs.All(x => x.Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian"))
            .SelectMany(o => Enumerable.Range(0, o.Points.Count - 1).Select(k => (new Vector2((float)o.Points[k][0], (float)o.Points[k][2]), new Vector2((float)o.Points[k + 1][0], (float)o.Points[k + 1][2]))))
            .Where(sg => Vector2.Distance(sg.Item1, P[P.Length / 2]) < 120).ToList();
        // Gebäude (OSM-Rechteck, 1 m größer wie das Modell) begrenzen die Seite ebenfalls, mit 1 m Abstand
        var walls = new List<(Vector2, Vector2)>();
        foreach (var b in buildings)
        {
            var c = new Vector2((float)b.Center[0], (float)b.Center[1]);
            if (Vector2.Distance(c, P[P.Length / 2]) > 120) continue;
            float ang = (float)(b.Angle * Math.PI / 180);
            var u = new Vector2(MathF.Cos(ang), MathF.Sin(ang)); var v = new Vector2(-u.Y, u.X);
            float hl = (float)b.Length / 2 + BuildingGrow, hw = (float)b.Width / 2 + BuildingGrow;
            var q = new[] { c + u * hl + v * hw, c - u * hl + v * hw, c - u * hl - v * hw, c + u * hl - v * hw };
            for (int i = 0; i < 4; i++) walls.Add((q[i], q[(i + 1) % 4]));
        }
        // Enden, an denen nur Fuß-/Radwege hängen, dürfen mitwandern (deren Ende folgt); sonst bleiben sie fest
        // … oder nur die Fortsetzung derselben Parkplatz-Zufahrt (Knoten nur durch einen angehängten Fußweg geteilt)
        bool Loose(EndInfo? e) => e?.Kind == "node" && e.OsmNode is long id && !MovedNodes.Contains(id)
            && roads.Where(o => o != r && (o.Start?.OsmNode == id || o.End?.OsmNode == id))
                    .All(o => o.Runs.All(x => x.Highway is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian" or "steps")
                              || o.Runs.Any(x => x.Highway == "service" && x.Service is null or "car_park_road" && x.OsmWays.Intersect(run.OsmWays).Any())
                                 && Interchanges.ArcLengthOf(o) >= LooseMinLen)   // kurze Fortsetzung zu einer Kreuzung: Ende bleibt fest
            && roads.Count(o => o != r && (o.Start?.OsmNode == id || o.End?.OsmNode == id) && o.Runs.Any(x => x.Highway == "service")) <= 1;
        if (r.Start?.OsmNode is long sid0 && MovedNodes.Contains(sid0) || r.End?.OsmNode is long eid0 && MovedNodes.Contains(eid0)) { }
        bool looseS = Loose(r.Start), looseE = Loose(r.End);
        float a0 = looseS ? -1e9f : 0, a1 = looseE ? 1e9f : arc[last];
        for (int k = Math.Max(run.From, looseS ? 0 : 1); k <= Math.Min(run.To, looseE ? last : last - 1); k++)
        {
            var ring = rings.FirstOrDefault(g => InRing(g, P[k]));
            if (ring is null) continue;
            var t = Vector2.Normalize(P[Math.Min(k + 1, last)] - P[Math.Max(k - 1, 0)]); var nn = new Vector2(-t.Y, t.X);
            // Fuß-/Radwege neben der Zufahrt begrenzen die Seite wie der Rand der Fläche (halbe Wegbreite 1,5 m)
            float ringL = RayToRing(ring, P[k], nn), ringR = RayToRing(ring, P[k], -nn);
            float dl = MathF.Min(MathF.Min(ringL, RayToPaths(paths, P[k], nn) - 1.5f), RayToPaths(walls, P[k], nn) - BuildingClear),
                  dr = MathF.Min(MathF.Min(ringR, RayToPaths(paths, P[k], -nn) - 1.5f), RayToPaths(walls, P[k], -nn) - BuildingClear);
            if (float.IsInfinity(dl) || float.IsInfinity(dr)) continue;
            // Verschiebung s (nach links positiv): links bleibt dl−s, rechts dr+s. Die Reihe kommt an den Rand der Fläche,
            // die Zufahrt rückt dicht daneben: so bleibt auf der anderen Seite (Fußweg, Gebäude) so viel Platz wie möglich.
            // Begrenzt der Flächenrand beide oder keine Seite, rückt sie zur schmaleren; reicht die Breite nicht für zwei
            // Reihen, bekommt die breitere Seite eine ganze Reihe
            const float need = ParkRowNeed, keep = 3f;
            bool edgeL = dl >= ringL - 0.01f, edgeR = dr >= ringR - 0.01f;
            bool towardLeft = edgeL != edgeR ? edgeL : dl <= dr;
            float sh;
            if (dl + dr >= 2 * need) sh = towardLeft ? dl - need : need - dr;
            else sh = dl >= dr ? Math.Min(0, dl - need) : Math.Max(0, need - dr);
            // zwischen zwei Hindernissen, die näher als 2 · keep beieinander liegen (Häuser, Fußweg): in der Mitte hindurch
            sh = dl + dr < 2 * keep ? (dl - dr) / 2 : Math.Clamp(sh, -(dr - keep), dl - keep);
            sh = Math.Clamp(sh, -ParkRoadShift, ParkRoadShift);
            float taper = Math.Clamp((Math.Min(arc[k] - a0, a1 - arc[k]) - ParkFixedLen) / ParkTaper, 0, 1);
            shifts[k] = nn * sh * taper;
        }
        // Verschiebungen glätten (nur innen, Enden bleiben wie berechnet): keine Knicke am Übergang zu festen Enden
        for (int it = 0; it < ParkSmooth; it++)
        {
            var sm = (Vector2[])shifts.Clone();
            for (int k = 1; k < last; k++)
                if (shifts[k] != Vector2.Zero || shifts[k - 1] != Vector2.Zero || shifts[k + 1] != Vector2.Zero)
                    sm[k] = (shifts[k - 1] + 2 * shifts[k] + shifts[k + 1]) / 4;
            for (int k = 0; k <= last; k++) if (Math.Min(arc[k] - a0, a1 - arc[k]) < ParkFixedLen) sm[k] = Vector2.Zero;
            shifts = sm;
        }
        for (int k = 0; k <= last; k++)
        {
            if (shifts[k] == Vector2.Zero) continue;
            var old = (r.Points[k][0], r.Points[k][2]);
            r.Points[k][0] += shifts[k].X; r.Points[k][2] += shifts[k].Y;
            if (k == 0 && r.Start?.OsmNode is long sn) MovedNodes.Add(sn);
            if (k == last && r.End?.OsmNode is long en) MovedNodes.Add(en);
            if (k == 0 || k == last)   // angehängte Wege mitnehmen
                foreach (var o in roads.Where(o => o != r))
                    foreach (var q in new[] { o.Points[0], o.Points[^1] })
                        if (Math.Abs(q[0] - old.Item1) < 0.01 && Math.Abs(q[2] - old.Item2) < 0.01) { q[0] = r.Points[k][0]; q[2] = r.Points[k][2]; }
        }
        r.LengthM = Interchanges.ArcLengthOf(r);
    }
    static float RayToPaths(List<(Vector2, Vector2)> segs, Vector2 o, Vector2 d)
    {
        float best = float.PositiveInfinity;
        foreach (var (a, b) in segs)
        {
            var e = b - a; float den = d.X * e.Y - d.Y * e.X;
            if (MathF.Abs(den) < 1e-6f) continue;
            var w = a - o;
            float t = (w.X * e.Y - w.Y * e.X) / den, u = (w.X * d.Y - w.Y * d.X) / den;
            if (t > 0 && u >= 0 && u <= 1) best = MathF.Min(best, t);
        }
        return best;
    }
    static float RayToRing(Vector2[] ring, Vector2 o, Vector2 d)
    {
        float best = float.PositiveInfinity;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Length]; var e = b - a;
            float den = d.X * e.Y - d.Y * e.X;
            if (MathF.Abs(den) < 1e-6f) continue;
            var w = a - o;
            float t = (w.X * e.Y - w.Y * e.X) / den, u = (w.X * d.Y - w.Y * d.X) / den;
            if (t > 0 && u >= 0 && u <= 1) best = MathF.Min(best, t);
        }
        return best;
    }
    internal static readonly bool RowDebug = Environment.GetEnvironmentVariable("OSM2ETS_ROWDBG") is not null;
    public static bool RowsEnabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_CARPARK_ROWS") is null;

    public sealed record Block(Yards.Box Box, float Level, CarParkEntry Park);
    public static readonly List<Block> Placed = [];

    /// <summary>Hookup für ein geparktes Auto (oder ein anderes Fahrzeug): Knoten an der Front, Blick in Richtung <paramref name="dir"/>,
    /// geneigt wie der Platz (<paramref name="grad"/>).</summary>
    static Hookup AddCar(Map map, Vector2 front, Vector2 dir, float level, string pool = CarPool, Vector2 grad = default)
    {
        var h = Hookup.Add(map, new Vector3(front.X, level - TerrainFill.FillDrop, front.Y), pool);
        h.Node.Rotation = RestParking.On(dir, grad);
        h.NodeAlignment = HookupNodeAlignment.Front;
        h.FixedSeed = true;
        return h;
    }

    /// <summary>Bodenbedeckung (Art in <see cref="Landcover.Materials"/>) nach OSM-surface; ohne Angabe Asphalt.</summary>
    public static string KindFor(string? surface) => (surface ?? "").Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "" or "asphalt" or "paved" or "chipseal" => "carpark_asphalt",
        "paving_stones" or "paving_stones:30" or "paving_stones:lanes" or "bricks" => "carpark_paving",
        "sett" or "cobblestone" or "unhewn_cobblestone" or "cobblestone:flattened" => "carpark_sett",
        "concrete" or "concrete:plates" or "concrete:lanes" => "carpark_concrete",
        "grass_paver" => "carpark_grasspaver",
        "gravel" or "fine_gravel" or "compacted" or "pebblestone" or "unpaved" => "carpark_gravel",
        "dirt" or "ground" or "earth" or "mud" or "sand" => "carpark_dirt",
        "grass" => "carpark_grass",
        _ => "carpark_asphalt",
    };

    /// <summary>Untergrund mit aufgemalten Stellplatzlinien?</summary>
    static bool Marked(string kind) => kind is not ("carpark_gravel" or "carpark_dirt" or "carpark_grass" or "carpark_grasspaver");

    internal static bool InRing(IReadOnlyList<Vector2> r, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>Längsrichtung der Fläche: Richtung der Kanten, nach Länge gewichtet (modulo 90°).</summary>
    static Vector2 MainAxis(IReadOnlyList<Vector2> ring)
    {
        double sx = 0, sy = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var d = ring[i] - ring[j]; double l = d.Length();
            if (l < 1e-3) continue;
            double a = Math.Atan2(d.Y, d.X) * 4;        // Vierfachwinkel: parallele und senkrechte Kanten zählen gleich
            sx += l * Math.Cos(a); sy += l * Math.Sin(a);
        }
        double ang = Math.Atan2(sy, sx) / 4;
        return new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
    }

    /// <summary>Linien in fast gerade Stücke teilen: an Knicken über 25° und an den Punkten <paramref name="joints"/>.</summary>
    static List<List<Vector2>> Straight(IEnumerable<List<Vector2>> lines, List<Vector2> joints)
    {
        var pieces = new List<List<Vector2>>();
        foreach (var pts in lines)
        {
            var cur = new List<Vector2> { pts[0] };
            for (int k = 1; k < pts.Count; k++)
            {
                if (cur.Count >= 2 && joints.Any(j => Vector2.Distance(j, cur[^1]) < 1f)) { pieces.Add(cur); cur = [cur[^1]]; }
                if (cur.Count >= 2)
                {
                    var d0 = Vector2.Normalize(cur[^1] - cur[^2]); var d1 = pts[k] - cur[^1];
                    if (d1.Length() > 1e-3f && Vector2.Dot(d0, Vector2.Normalize(d1)) < MathF.Cos(25 * MathF.PI / 180))
                    { pieces.Add(cur); cur = [cur[^1]]; }
                }
                cur.Add(pts[k]);
            }
            if (cur.Count >= 2) pieces.Add(cur);
        }
        return pieces;
    }

    /// <summary>Feld mit schrägen Lkw-Plätzen: Anfang der Grundlinie, Richtung entlang, zur Gasse gegenüber, Zahl der Plätze.</summary>
    internal readonly record struct TruckBay(Vector2 O, Vector2 U, Vector2 N, int Stalls)
    {
        /// <summary>Rechteck, das der Lkw auf Platz <paramref name="j"/> belegt.</summary>
        public Yards.Box Stall(int j) => new(O + U * ((j + 0.5f) * RestParking.TruckW) + (U + N) * (RestParking.TruckDepth / 2), Vector2.Normalize(U + N), TruckL / 2, TruckW / 2);
    }

    /// <summary>Lkw-Felder zwischen zwei parallelen Gassen, die so weit auseinanderliegen, dass die schrägen Plätze und auf jeder Seite
    /// <see cref="TruckLane"/> m dazwischenpassen und zwischen denen keine weitere verläuft; die größten Felder zuerst.</summary>
    internal static List<TruckBay> TruckBays(List<List<Vector2>> lanes, int max, Func<Yards.Box, bool> free)
    {
        const float need = RestParking.TruckDepth + 2 * TruckLane, most = need + 6, step = 0.5f;
        int per = (int)(RestParking.TruckW / step);
        // nächste andere Gasse auf dem Strahl p + v·t (t > 0)
        (List<Vector2>? L, float T) Next(List<Vector2> own, Vector2 p, Vector2 v)
        {
            (List<Vector2>? L, float T) best = (null, float.PositiveInfinity);
            foreach (var l in lanes)
                for (int k = 1; k < l.Count && l != own; k++)
                {
                    var e = l[k] - l[k - 1]; float den = v.X * e.Y - v.Y * e.X;
                    if (MathF.Abs(den) < 1e-6f) continue;
                    var w = l[k - 1] - p; float t = (w.X * e.Y - w.Y * e.X) / den, s = (w.X * v.Y - w.Y * v.X) / den;
                    if (t > 0.5f && t < best.T && s >= 0 && s <= 1) best = (l, t);
                }
            return best;
        }
        var bays = new List<TruckBay>();
        foreach (var a in lanes)
            foreach (var (from, to) in new[] { (a[0], a[^1]), (a[^1], a[0]) })
                foreach (float side in new[] { 1f, -1f })
                {
                    float len = Vector2.Distance(from, to);
                    if (len < TruckRow * RestParking.TruckW + RestParking.TruckDepth) continue;
                    var u = (to - from) / len; var n = new Vector2(-u.Y, u.X) * side;
                    // je Lage des ersten Platzes: Abstand der Grundlinie von der Gasse, NaN = kein Platz
                    var off = new float[(int)(len / step)];
                    for (int i = 0; i < off.Length; i++)
                    {
                        off[i] = float.NaN;
                        var mid = from + u * (i * step + (RestParking.TruckW + RestParking.TruckDepth) / 2);
                        var (l, t) = Next(a, mid, n);
                        if (l is null || t < need || t > most || MathF.Abs(Vector2.Dot(Vector2.Normalize(l[^1] - l[0]), u)) < 0.985f) continue;
                        float o = (t - RestParking.TruckDepth) / 2;
                        if (free(new TruckBay(from + u * (i * step) + n * o, u, n, 1).Stall(0))) off[i] = o;
                    }
                    TruckBay best = default;
                    for (int i = 0; i < off.Length; i++)
                    {
                        int k = 0; float sum = 0;
                        while (i + k * per < off.Length && !float.IsNaN(off[i + k * per])) { sum += off[i + k * per]; k++; }
                        if (k > best.Stalls) best = new(from + u * (i * step) + n * (sum / k), u, n, k);
                    }
                    if (best.Stalls >= TruckRow) bays.Add(best);
                }
        // jedes Feld kommt von beiden Gassen und in beiden Richtungen vor: das größte behalten
        var res = new List<TruckBay>();
        foreach (var b in bays.OrderByDescending(b => b.Stalls))
        {
            if (res.Count >= max) break;
            if (!res.Any(o => Enumerable.Range(0, o.Stalls).Any(i => Enumerable.Range(0, b.Stalls).Any(j => o.Stall(i).Overlaps(b.Stall(j), 0.5f))))) res.Add(b);
        }
        return res;
    }

    /// <summary>Enden der Fußwege, die auf einem Parkplatz um eine Ecke biegen und nach wenigen Metern an der Fahrgasse enden: Eckpunkt und Ende laut OSM.</summary>
    public static List<(RoadEntry R, bool AtStart, Vector2 Corner, Vector2 End)> PathCorners(List<RoadEntry> roads, List<CarParkEntry> parks)
    {
        var rings = parks.Select(k => k.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray()).Where(r => r.Length >= 4).ToList();
        var res = new List<(RoadEntry, bool, Vector2, Vector2)>();
        foreach (var r in roads.Where(r => rings.Count > 0 && r.Points.Count >= 3 && r.Runs.All(Overlaps.IsFoot) && !r.Runs.Any(x => x.Bridge || x.Tunnel)))
            foreach (bool st in new[] { true, false })
            {
                var l = (st ? r.Points : Enumerable.Reverse(r.Points)).Select(p => new Vector2((float)p[0], (float)p[2])).ToList();
                // Zwischenpunkte auf der Geraden zählen nicht als Ecke
                int k = 1; while (k + 1 < l.Count && Turn(l[k] - l[0], l[k + 1] - l[k]) < 20) k++;
                if (k + 1 >= l.Count || Turn(l[k] - l[0], l[k + 1] - l[k]) is < 45 or > 120 || Vector2.Distance(l[0], l[k]) is < 5 or > 16) continue;
                if (rings.Any(g => InRing(g, l[0]) && InRing(g, Vector2.Lerp(l[0], l[k], 0.7f)))) res.Add((r, st, l[k], l[0]));
            }
        return res;
    }

    static float Turn(Vector2 a, Vector2 b) => a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f ? 0 : MathF.Abs(MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) * 180 / MathF.PI;

    /// <summary>Am Haus vorbeigelegt, schneiden diese Wege ihre Ecke in einem Bogen ab, und daneben fehlt ein Stellplatz. Der Weg läuft geradeaus bis auf die
    /// Linie des letzten Stücks laut OSM und biegt dort um die Ecke.</summary>
    public static int RestoreCorners(List<(RoadEntry R, bool AtStart, Vector2 Corner, Vector2 End)> corners)
    {
        const float Near = 0.92f; int n = 0;
        foreach (var (r, st, corner, end) in corners)
        {
            Vector2 At(double[] p) => new((float)p[0], (float)p[2]);
            var l = st ? [.. r.Points] : Enumerable.Reverse(r.Points).ToList(); if (Vector2.Distance(At(l[0]), end) > 1) continue;
            var d = Vector2.Normalize(corner - end); var side = new Vector2(-d.Y, d.X);
            // erster Punkt, der weit genug hinter der Ecke liegt, dass der Weg dort wieder gerade läuft
            int k = l.FindIndex(p => MathF.Abs(Vector2.Dot(At(p) - end, side)) > 5); if (k < 2 || k + 1 >= l.Count) continue;
            Vector2 a = At(l[k]), u = a - At(l[k + 1]); if (u.LengthSquared() < 0.01f) continue; u = Vector2.Normalize(u);
            float x = u.X * d.Y - u.Y * d.X; if (MathF.Abs(x) < 0.7f) continue;
            // fast rechtwinklig laut OSM: ganz, dann passen die Stellplätze auf beiden Seiten bis an ihn heran
            if (MathF.Abs(Vector2.Dot(u, d)) < 0.26f) { d = Vector2.Normalize(d - u * Vector2.Dot(u, d)); x = u.X * d.Y - u.Y * d.X; }
            float t = ((end.X - a.X) * d.Y - (end.Y - a.Y) * d.X) / x; if (t < 2 * Near || t > 12) continue;
            var q = a + u * t; if (Vector2.Distance(q, end) < 2 * Near + 1.5f || Vector2.Dot(q - end, d) < 0) continue;
            double y0 = l[0][1], y1 = l[k][1]; float len = Vector2.Distance(q, end) + t;
            double[] P(Vector2 v, float s) => [v.X, y0 + (y1 - y0) * s / len, v.Y];
            var np = new List<double[]> { l[0], P(q - d * Near, Vector2.Distance(q, end) - Near), P(q - u * Near, Vector2.Distance(q, end) + Near) }; np.AddRange(l.Skip(k));
            int old = l.Count, gone = old - np.Count;
            if (r.Runs.Count > 1 && (st ? r.Runs[0].To < k : r.Runs[^1].From > old - 1 - k)) continue;
            if (st) r.Runs = [.. r.Runs.Select((z, i) => z.Span(i == 0 ? 0 : z.From - gone, z.To - gone))]; else r.Runs[^1] = r.Runs[^1].Span(r.Runs[^1].From, np.Count - 1);
            if (!st) np.Reverse(); r.Points = np; r.LengthM = Interchanges.ArcLengthOf(r); n++;
        }
        return n;
    }

    /// <summary>Gelände auf der freien Fläche alle 4 m; auf einem Streifen, der dafür zu schmal ist, jeden Meter.</summary>
    static List<(Vector2 P, float H)> Heights(Vector2[] ring, TerrainGridEntry grid, List<Vector2[]> zones)
    {
        var min = new Vector2(ring.Min(p => p.X), ring.Min(p => p.Y)); var max = new Vector2(ring.Max(p => p.X), ring.Max(p => p.Y));
        var res = new List<(Vector2, float)>();
        foreach (var (step, from) in new[] { (4f, 0f), (1f, 0.5f) })
        {
            for (float x = min.X + from; x <= max.X; x += step)
                for (float z = min.Y + from; z <= max.Y; z += step)
                {
                    var q = new Vector2(x, z);
                    if (!InRing(ring, q) || zones.Any(zn => InRing(zn, q))) continue;
                    float h = grid.HeightAt(x, z);
                    if (!float.IsNaN(h)) res.Add((q, h));
                }
            if (res.Count > 0) break;
        }
        return res;
    }

    /// <summary>Höhe des Platzes: Median des Geländes auf der freien Fläche, nahe der Depothöhe deren Höhe.</summary>
    static float? LevelOf(Vector2[] ring, TerrainGridEntry grid, List<Vector2[]> zones, float depotY)
    {
        var hs = Heights(ring, grid, zones).Select(q => q.H).ToList();
        if (hs.Count == 0) return null;
        hs.Sort();
        float level = hs[hs.Count / 2];
        return MathF.Abs(level - depotY) <= DepotSnap ? depotY : level;   // NaN (kein Depot): level
    }

    /// <summary>Höhe eines Parkplatzes ohne Depot: Ausgleichsebene durch das Gelände (der Platz folgt dem Hang) und die Ränder
    /// der Straßen, die an ihm entlangführen (<paramref name="edges"/>), bei weniger als <see cref="SlopeMin"/> m Unterschied
    /// waagrecht – ohne Straßen im Median, sonst im Mittel.</summary>
    static Yards.Flat? PlaneOf(Vector2[] ring, TerrainGridEntry grid, List<Vector2[]> zones, List<(Vector2 P, float H)> edges)
    {
        if (LevelOf(ring, grid, zones, float.NaN) is not { } med) return null;
        var q = Heights(ring, grid, zones).Select(e => (e.P, e.H, W: 1f)).ToList();
        q.AddRange(edges.Select(e => (e.P, e.H, EdgeWeight)));
        float sum = q.Sum(b => b.W);
        var c = q.Aggregate(Vector2.Zero, (a, b) => a + b.P * b.W) / sum;
        var area = new Yards.Box(c, Vector2.UnitX, 0, 0);
        double sxx = 0, szz = 0, sxz = 0, sxh = 0, szh = 0, mh = q.Sum(b => (double)b.H * b.W) / sum;
        if (edges.Count > 0) med = (float)mh;
        foreach (var (v, h, w) in q) { var d = v - c; sxx += w * d.X * d.X; szz += w * d.Y * d.Y; sxz += w * d.X * d.Y; sxh += w * d.X * (h - mh); szh += w * d.Y * (h - mh); }
        double det = sxx * szz - sxz * sxz;
        if (det < 1e-3) return new(area, med);
        var g = new Vector2((float)((sxh * szz - szh * sxz) / det), (float)((szh * sxx - sxh * sxz) / det));
        float range = ring.Max(v => Vector2.Dot(g, v)) - ring.Min(v => Vector2.Dot(g, v));
        if (range < SlopeMin || g.Length() > SlopeMax) return new(area, med);
        return new(area, (float)mh, g);
    }
    /// <summary>Höhe eines Parkplatzes: am Depot wie dessen Hof (<see cref="LevelOf"/>), sonst nach dem Gelände. Liegt mehr als ein
    /// Drittel der Straßenränder an einem Platz abseits des Depots um <see cref="EdgeStep"/> höher oder tiefer, folgt er ihnen –
    /// sonst stünde eine Stufe längs der Straße. Straßen, die mehr als <see cref="EdgeMax"/> höher oder tiefer liegen, führen nur vorbei.</summary>
    internal static Yards.Flat? HeightOf(Vector2[] ring, TerrainGridEntry grid, List<Vector2[]> zones, Junctions.DepotPlan? depot, List<(Vector2 P, float H)> edges)
    {
        bool apart = depot is null || !depot.Zone.Any(new Yards.FlatRing(ring, _ => 0).Near) && !ring.Any(new Yards.FlatRing(depot.Zone, _ => 0).Near);
        // nur ein Platz am Depot liegt eben wie dessen Hof; ein großer am Hang hätte sonst nur in der Mitte die Höhe des Geländes
        var plane = apart ? PlaneOf(ring, grid, zones, [])
            : LevelOf(ring, grid, zones, depot!.Y) is { } level ? new Yards.Flat(new Yards.Box(ring[0], Vector2.UnitX, 0, 0), level) : null;
        if (plane is not { } f) return plane;
        edges = edges.Where(e => MathF.Abs(e.H - f.At(e.P)) < EdgeMax).ToList();
        if (Environment.GetEnvironmentVariable("OSM2ETS_PARKDBG") == "1") Console.Error.WriteLine(FormattableString.Invariant($"PLATZ ({ring[0].X:0},{ring[0].Y:0}) Depot {depot is not null}, {edges.Count} Randpunkte, daneben {edges.Count(e => MathF.Abs(e.H - f.At(e.P)) > EdgeStep)}, Neigung {f.Grad.Length():0.000} → {PlaneOf(ring, grid, zones, edges)?.Grad.Length() ?? 0:0.000}"));
        // Stufe an den Rändern: was über StepFree m hinausgeht, im Quadrat
        float Step(Yards.Flat p) => edges.Sum(e => MathF.Max(0, MathF.Abs(e.H - p.At(e.P)) - StepFree) is var d ? d * d : 0);
        if (3 * edges.Count(e => MathF.Abs(e.H - f.At(e.P)) > EdgeStep) <= edges.Count)
        {
            // nur ein Teil der Ränder liegt daneben, der aber weit (Fahrgasse, die am Ende des Platzes abfällt): mit ihnen geneigt, wenn die Stufe dadurch viel kleiner wird
            if (!apart || edges.Count(e => MathF.Abs(e.H - f.At(e.P)) > EdgeStep) < StepPoints || PlaneOf(ring, grid, zones, edges) is not { } tilted) return plane;
            return Step(tilted) < 0.6f * Step(f) ? tilted : plane;
        }
        return apart ? PlaneOf(ring, grid, zones, edges) : plane;
    }

    /// <summary>Ab so viel Höhenunterschied (m) folgt ein Parkplatz ohne Depot dem Gelände, höchstens mit diesem Gefälle.</summary>
    public const float SlopeMin = 0.5f, SlopeMax = 0.08f;
    /// <summary>Ränder von Straßen höchstens so weit (m) neben dem Platz ziehen ihn auf ihre Höhe; ein Punkt (alle 2 m) wiegt so
    /// viel wie so viele Geländepunkte (alle 4 m): Ein schmaler Streifen am Fahrbahnrand folgt der Straße, ein großer Platz kaum.</summary>
    const float EdgeNear = 2f, EdgeWeight = 3f, EdgeStep = 0.4f, EdgeMax = 2f, StepFree = 0.15f;
    /// <summary>So viele Randpunkte (alle 2 m) müssen mindestens daneben liegen.</summary>
    const int StepPoints = 6;
    /// <summary>Höhe der Plätze je OSM-Weg, aus <see cref="ShortenEntries"/> (dort liegen die Straßen fest).</summary>
    static readonly Dictionary<long, Yards.Flat> Planes = [];

    /// <summary>Punkte auf den Rändern der Straßen am und auf dem Platz; ohne Brücken, Fußwege und seine eigenen Einfahrten (die
    /// enden auf seiner Höhe).</summary>
    static List<(Vector2 P, float H)> RoadEdges(Vector2[] ring, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        var res = new List<(Vector2, float)>();
        var area = new Yards.FlatRing(ring, _ => 0); var lo = area.Min - new Vector2(20); var hi = area.Max + new Vector2(20);
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st)) continue;
            foreach (var run in r.Runs)
            {
                if (run.Bridge || run.Tunnel || run.Service == "parking_entry" || run.Highway is "footway" or "path" or "cycleway" or "steps" or "pedestrian") continue;
                for (int k = run.From; k < run.To && k < r.Points.Count - 1 && k < st.Length; k++)
                {
                    var a = MapWriter.ToVector(r.Points[k]); var b = MapWriter.ToVector(r.Points[k + 1]); var u = new Vector2(b.X - a.X, b.Z - a.Z); float len = u.Length();
                    if (len < 0.1f || MathF.Max(a.X, b.X) < lo.X || MathF.Min(a.X, b.X) > hi.X || MathF.Max(a.Z, b.Z) < lo.Y || MathF.Min(a.Z, b.Z) > hi.Y) continue;
                    var right = new Vector2(-u.Y, u.X) / len; var (l, rt) = TerrainClearance.Edges(st[k]); int n = Math.Max(1, (int)(len / 2));
                    for (int i = 0; i < n; i++)
                    {
                        var p = Vector3.Lerp(a, b, (i + 0.5f) / n);
                        foreach (float off in new[] { -l, rt })
                            if (new Vector2(p.X, p.Z) + right * off is var e && area.Distance(e) <= EdgeNear) res.Add((e, p.Y));
                    }
                }
            }
        }
        return res;
    }

    /// <summary>Mittellinie eines Parkplatzes, der ein Streifen für eine Fahrgasse mit je einer Reihe an beiden Längsseiten
    /// ist (Breite 14,6–19 m auf ganzer Länge), sonst null. OSM zeichnet die Gasse dort oft neben der Mitte.</summary>
    internal static List<Vector2>? StripLane(Vector2[] ring)
    {
        var u = MainAxis(ring); var v = new Vector2(-u.Y, u.X);
        float Ext(Vector2 a) => ring.Max(p => Vector2.Dot(p, a)) - ring.Min(p => Vector2.Dot(p, a));
        if (Ext(v) > Ext(u)) (u, v) = (v, u);
        float t0 = ring.Min(p => Vector2.Dot(p, u)), t1 = ring.Max(p => Vector2.Dot(p, u));
        if (t1 - t0 < StripMin) return null;
        float s0 = ring.Min(p => Vector2.Dot(p, v)) - 1;
        var mid = new List<Vector2>(); int n = 0, ok = 0;
        for (float t = t0 + 0.5f; t <= t1 - 0.5f; t += 4)
        {
            var o = u * t + v * s0;
            // Schnitte der Querlinie mit dem Umriss
            var hits = new List<float>();
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i]; var e = ring[(i + 1) % ring.Length] - a;
                float den = v.X * e.Y - v.Y * e.X;
                if (MathF.Abs(den) < 1e-6f) continue;
                var w = a - o;
                float d = (w.X * e.Y - w.Y * e.X) / den, f = (w.X * v.Y - w.Y * v.X) / den;
                if (f >= 0 && f < 1) hits.Add(d);
            }
            n++;
            if (hits.Count != 2) continue;
            float wid = MathF.Abs(hits[1] - hits[0]);
            if (wid < 2 * RowDepth + 4.5f || wid > 2 * RowDepth + 9) continue;
            ok++; mid.Add(o + v * ((hits[0] + hits[1]) / 2));
        }
        return n > 0 && ok >= 0.85f * n && mid.Count >= 2 ? mid : null;
    }
    public const float StripMin = 25;

    /// <summary>Parkplatzeinfahrten (service=parking_entry), die die Pipeline mit einem anderen Weg zu einer Straße verbunden
    /// hat (Feldweg hinter dem Parkplatz), als eigene Straße abtrennen: beide enden dort frei auf dem Platz.</summary>
    const long SplitNode = -3_000_000;
    public static int SplitEntries(List<RoadEntry> roads)
    {
        int n = 0;
        for (int k = 0; k < roads.Count; k++)
        {
            var r = roads[k];
            if (r.Closed || r.Runs.Count < 2 || !r.Runs.Any(x => x.Service == "parking_entry")) continue;
            if (r.Runs.All(x => x.Service == "parking_entry"))
            {
                // in OSM mehrere Wege hintereinander: eine Einfahrt
                if (r.Runs.All(x => !x.Bridge && !x.Tunnel && x.Surface == r.Runs[0].Surface))
                {
                    var one = r.Runs[0].Span(r.Runs[0].From, r.Runs[^1].To); one.OsmWays = [.. r.Runs.SelectMany(x => x.OsmWays).Distinct()];
                    r.Runs = [one];
                }
                continue;
            }
            int i = r.Runs.FindIndex(x => x.Service == "parking_entry");
            int cutRun = i > 0 ? i : r.Runs.FindIndex(x => x.Service != "parking_entry");
            // geht am Ende der Gasse ein befahrbarer Weg weiter, bleibt es eine Straße: die Ecke dazwischen wird ausgerundet (CornerRounding)
            if (r.Runs[i > 0 ? i - 1 : cutRun].Highway is not ("track" or "path" or "footway" or "cycleway")) continue;
            int c = r.Runs[cutRun].From;
            if (c <= 0 || c >= r.Points.Count - 1) continue;
            var far = new RoadEntry
            {
                Id = r.Id + "e", Chain = r.Chain, Piece = r.Piece, Start = new EndInfo { Kind = "node", OsmNode = SplitNode - 2 * n }, End = r.End,
                Points = r.Points.Skip(c).Select(p => (double[])p.Clone()).ToList(),
                Runs = r.Runs.Skip(cutRun).Select(x => x.Span(x.From - c, x.To - c)).ToList(),
            };
            r.Points = r.Points.Take(c + 1).ToList(); r.Runs = r.Runs.Take(cutRun).ToList();
            r.End = new EndInfo { Kind = "node", OsmNode = SplitNode - 2 * n - 1 };   // eigener Knoten: Ende bleibt liegen
            foreach (var x in new[] { r, far }) { x.Role = x.Runs[0].Role is { Length: > 0 } role ? role : r.Role; x.LengthM = Interchanges.ArcLengthOf(x); }
            roads.Add(far); n++;
        }
        return n;
    }

    /// <summary>Eine Parkplatzeinfahrt (service=parking_entry) muss so weit (m) hinter den Rand der Fläche reichen, …</summary>
    public const float EntryInside = 2f;
    /// <summary>… mindestens so lang sein (m) und höchstens so steil auf die Höhe des Platzes führen.</summary>
    public const float EntryMin = 6f, EntryGrade = 0.06f;
    /// <summary>Reicht der Arm des Kreuzungs-Prefabs schon auf den Platz: nur noch so viel Straße (m) dahinter.</summary>
    public const float EntryStub = 3f;
    /// <summary>Parkplatz ohne Depot: Abstand (m) der Reihen zu den Spuren eines Kreuzungs-Prefabs (dessen Fahrbahn drückt
    /// das Gelände daneben nach unten) und Tiefe (m) der ebenen Fläche hinter den Reihen.</summary>
    public const float MouthFront = 1.1f;
    public const float MouthClear = 4f, RowBehind = 1.5f;
    /// <summary>Abstand (m) der eingeebneten Gasse vom Ende dieses Arms.</summary>
    public const float ArmClear = 9f;
    /// <summary>Halbe Breite (m) der eingeebneten Gasse, die eine gekürzte Einfahrt fortsetzt.</summary>
    public const float LaneFlatHalf = 3f;
    /// <summary>Weggelassene Stücke gekürzter Einfahrten: die Gasse bleibt für die Reihen frei und wird eben.</summary>
    static readonly List<(Vector2 A, Vector2 B, float Half)> CutLanes = [];

    /// <summary>Liegt ein Punkt auf einem der Parkplätze?</summary>
    public static Func<Vector2, bool> OnPark(List<CarParkEntry> parks)
    {
        var rings = parks.Where(p => p.Points.Count > 3).Select(p => p.Points.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray()).Select(r => (Ring: r, Lo: r.Aggregate(Vector2.Min), Hi: r.Aggregate(Vector2.Max))).ToList();
        return p => rings.Any(r => p.X >= r.Lo.X && p.Y >= r.Lo.Y && p.X <= r.Hi.X && p.Y <= r.Hi.Y && InRing(r.Ring, p));
    }

    /// <summary>Umrisse der Parkbuchten am Fahrbahnrand und die Höhe der Straße daneben (Stellen längs ihrer Achse), aus <see cref="KerbBays"/>.</summary>
    static readonly List<Vector2[]> Bays = [];
    static readonly Dictionary<long, (Vector2 U, List<(float T, float Y)> Line, bool Parallel)> Kerbs = [];
    /// <summary>Liegt der Punkt in einer Parkbucht am Fahrbahnrand? Dort steht kein Schild.</summary>
    public static bool InBay(Vector2 p) => Bays.Any(b => InRing(b, p));

    /// <summary>Parkbuchten (<see cref="CarParkEntry.Parking"/>, höchstens <see cref="KerbWidth"/> breit) an den Rand des Asphalts ihrer Straße rücken, auch
    /// neben der durchgehenden Fahrbahn einer Kreuzung (<paramref name="plans"/>): Die Fahrbahn ist in der Karte oft breiter und läge sonst über einem Teil der
    /// Bucht, oder sie läuft hinter einer Kreuzung ein paar Meter neben ihrer Linie, und dazwischen bliebe Gras. Der Streifen folgt ihr und endet, wo sie in der
    /// Karte endet. Vor <see cref="ShortenEntries"/>; gibt die Zahl der gerückten zurück.</summary>
    public static int KerbBays(List<CarParkEntry> parks, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles, IReadOnlyList<Junctions.Plan>? plans = null)
    {
        Bays.Clear(); Kerbs.Clear(); int n = 0;
        var lines = new List<(Vector3 A, Vector3 B, float Left, float Right)>();
        foreach (var r in roads)
        {
            if (r.Closed || MapWriter.IsRail(r) || !styles.TryGetValue(r, out var st)) continue;
            for (int k = 0; k + 1 < r.Points.Count && k < st.Length; k++)
                if (r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) is { Bridge: false, Tunnel: false } run && !Overlaps.IsFoot(run) && run.Highway is not ("track" or "steps") && TerrainClearance.Paved(st[k]) is var (l, rt))
                    lines.Add((MapWriter.ToVector(r.Points[k]), MapWriter.ToVector(r.Points[k + 1]), l, rt));
        }
        foreach (var p in plans ?? [])
        {
            if (p.Def.Through.Length != 2 || p.Def.Through.Any(t => t >= p.NodePos.Length) || Junctions.IsDepot(p.Def)) continue;
            int i = Enumerable.Range(0, Math.Min(p.Arms.Length, p.NodeOf.Length)).FirstOrDefault(i => p.Def.Through.Contains(p.NodeOf[i]) && styles.ContainsKey(p.Arms[i].Road), -1); if (i < 0) continue;
            var road = p.Arms[i].Road; var run = Junctions.StartsAt(road, p.NodePos[p.NodeOf[i]]) ? road.Runs[0] : road.Runs[^1]; if (Overlaps.IsFoot(run) || run.Highway is "track" or "steps") continue;
            var (l, rt) = TerrainClearance.Paved(styles[road][run == road.Runs[0] ? 0 : ^1]); float half = MathF.Min(l, rt);     // die Kreuzung hat keinen Gehweg am Rand
            lines.Add((p.NodePos[p.Def.Through[0]], p.NodePos[p.Def.Through[1]], half, half));
        }
        foreach (var park in parks)
        {
            var ring = park.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
            if (ring.Length > 1 && Vector2.Distance(ring[0], ring[^1]) < 0.01f) ring = ring[..^1];
            if (park.Parking is null || ring.Length < 3) continue;
            Vector2 min = ring.Aggregate(Vector2.Min) - new Vector2(12), max = ring.Aggregate(Vector2.Max) + new Vector2(12), u = Vector2.Zero;
            foreach (var a in ring) foreach (var b in ring) if ((b - a).LengthSquared() > u.LengthSquared()) u = b - a;
            // wie tief sie im Mittel ist; auf einer tieferen stehen die Autos quer
            float around = ring.Select((q, i) => Vector2.Distance(q, ring[(i + 1) % ring.Length])).Sum(), deep = MeanWidth(ring) * around / 2 / u.Length(); if (deep is not (> 0 and <= KerbWidth)) continue;
            u = Vector2.Normalize(u); var v = new Vector2(-u.Y, u.X); var edges = ring.Select((a, i) => (A: a, B: ring[(i + 1) % ring.Length])).Where(e => Vector2.Distance(e.A, e.B) > KerbWidth / 2).ToList();
            // je Meter der Straßen daneben: Mitte, Richtung zur Bucht, deren nahe Kante, ihr Abstand zum Rand des Asphalts, Höhe; getrennt nach den beiden Seiten
            var at = new[] { new List<(Vector2 On, Vector2 N, float Off, float T, float Y)>(), new List<(Vector2 On, Vector2 N, float Off, float T, float Y)>() };
            foreach (var (a, b, left, right) in lines)
            {
                Vector2 p = new(a.X, a.Z), d = new Vector2(b.X, b.Z) - p; float len = d.Length();
                if (len < 0.05f || MathF.Max(a.X, b.X) < min.X || MathF.Min(a.X, b.X) > max.X || MathF.Max(a.Z, b.Z) < min.Y || MathF.Min(a.Z, b.Z) > max.Y) continue;
                d /= len; int m = Math.Max(1, (int)MathF.Round(len));
                for (int i = 0; i <= m; i++)
                {
                    var s = new Platforms.Station(p + d * (len * i / m), 0, d);
                    if (Platforms.Cut(ring, s) is not { } c) continue;
                    var side = s.Right * c.Side; float edge = c.Side > 0 ? right : left; var on = s.P + side * c.Near;
                    if (c.Near >= edge + KerbFollow || edges.Count == 0) continue;
                    // nur eine Straße, die an ihr entlangführt, keine, die sie kreuzt
                    var beside = edges.MinBy(e => Distance(on, e.A, e.B)); if (MathF.Abs(Vector2.Dot(Vector2.Normalize(beside.B - beside.A), d)) < 0.9f) continue;
                    at[Vector2.Dot(side, v) > 0 ? 1 : 0].Add((on, side, c.Near - edge, Vector2.Dot(on, u), a.Y + (b.Y - a.Y) * i / m));
                }
            }
            if (at.Where(l => l.Count >= KerbSlot).OrderBy(l => l.Select(q => MathF.Abs(q.Off)).Order().ElementAt(l.Count / 2)).FirstOrDefault() is not { } near) continue;
            near = [.. near.OrderBy(q => q.T)];
            // sie endet mit der Straße
            var cut = Clip(Clip([.. ring], u, near[0].T - KerbEnd), -u, -near[^1].T - KerbEnd); if (cut.Count < 3) continue;
            Vector2 Move(Vector2 p)
            {
                var l = near.OrderBy(q => Vector2.DistanceSquared(q.On, p)).Take(5).ToList();
                // die Kante an der Straße reicht ein Stück unter den Asphalt
                return p - l[0].N * (l.Average(q => q.Off) + (Vector2.Dot(p - l[0].On, l[0].N) < 0.3f ? KerbLap : 0));
            }
            var moved = new List<Vector2>();
            for (int i = 0; i < cut.Count; i++)
            {
                var (a, b) = (cut[i], cut[(i + 1) % cut.Count]); int m = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 3));
                moved.AddRange(Thin([.. Enumerable.Range(0, m + 1).Select(k => Move(Vector2.Lerp(a, b, (float)k / m)))], KerbBend).SkipLast(1));
            }
            Kerbs[park.OsmWay] = (u, [.. near.Select(q => (q.T, q.Y))], deep <= KerbParallel); Bays.Add([.. moved]);
            park.Points = [.. moved.Append(moved[0]).Select(q => new double[] { q.X, q.Y })]; n++;
        }
        return n;
    }

    /// <summary>Teil der Fläche, der in Richtung <paramref name="u"/> hinter <paramref name="from"/> liegt.</summary>
    static List<Vector2> Clip(List<Vector2> ring, Vector2 u, float from)
    {
        var res = new List<Vector2>();
        for (int i = 0; i < ring.Count; i++)
        {
            Vector2 a = ring[i], b = ring[(i + 1) % ring.Count]; float ta = Vector2.Dot(a, u) - from, tb = Vector2.Dot(b, u) - from;
            if (ta >= 0) res.Add(a);
            if (ta >= 0 != tb >= 0) res.Add(Vector2.Lerp(a, b, ta / (ta - tb)));
        }
        return res;
    }
    static float Distance(Vector2 p, Vector2 a, Vector2 b) { var d = b - a; return Vector2.Distance(p, a + d * Math.Clamp(Vector2.Dot(p - a, d) / MathF.Max(d.LengthSquared(), 1e-6f), 0, 1)); }

    /// <summary>Von einer Punktfolge die Enden und, was mehr als <paramref name="tol"/> m neben der Geraden dazwischen liegt.</summary>
    static List<Vector2> Thin(List<Vector2> l, float tol)
    {
        if (l.Count < 3) return l;
        var u = l[^1] - l[0]; float len = MathF.Max(u.Length(), 1e-3f); int at = 0; float worst = 0;
        for (int i = 1; i + 1 < l.Count; i++) if (MathF.Abs((l[i].X - l[0].X) * u.Y - (l[i].Y - l[0].Y) * u.X) / len is var e && e > worst) (worst, at) = (e, i);
        return worst <= tol ? [l[0], l[^1]] : [.. Thin(l[..(at + 1)], tol), .. Thin(l[at..], tol).Skip(1)];
    }

    /// <summary>Eben unter einem Auto in einer Parkbucht: so hoch und geneigt wie die Straße daneben; null ohne Straße.</summary>
    static Yards.Flat? KerbFlat(long osmWay, Yards.Box box)
    {
        if (!Kerbs.TryGetValue(osmWay, out var kerb) || kerb.Line.Count == 0) return null;
        float Y(Vector2 p)
        {
            float t = Vector2.Dot(p, kerb.U); var l = kerb.Line; int i = l.FindIndex(q => q.T >= t);
            return i < 0 ? l[^1].Y : i == 0 || l[i].T - l[i - 1].T < 1e-3f ? l[i].Y : l[i - 1].Y + (l[i].Y - l[i - 1].Y) * (t - l[i - 1].T) / (l[i].T - l[i - 1].T);
        }
        float a = Y(box.C - box.U * box.HL), b = Y(box.C + box.U * box.HL);
        return new(box, (a + b) / 2, box.U * ((b - a) / (2 * box.HL)));
    }

    /// <summary>Mittlere Breite einer länglichen Fläche: Inhalt durch halben Umfang.</summary>
    static float MeanWidth(Vector2[] ring)
    {
        float area = 0, around = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) { area += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y; around += Vector2.Distance(ring[i], ring[j]); }
        return around > 0 ? MathF.Abs(area) / around : 0;
    }

    /// <summary>Parkplatzeinfahrten kurz hinter dem Rand der Fläche enden lassen, als Rampe auf die Höhe des Platzes; der
    /// Rest ist Asphalt wie die übrigen Gassen. Vor dem Schreiben der Straßen, nach allen Änderungen ihrer Lage.
    /// Aus: OSM2ETS_FULL_ENTRY=1.</summary>
    public static int ShortenEntries(IntermediateFile input, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        CutLanes.Clear(); FlatLanes.Clear(); ShortEntries.Clear(); Planes.Clear();
        if (!Enabled || input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid || Environment.GetEnvironmentVariable("OSM2ETS_FULL_ENTRY") == "1") return 0;
        // die Prefabs stehen noch nicht: Depots in ihrer geplanten Lage
        var zones = Junctions.DepotPlans.Where(d => d.Zone.Length >= 3).Select(d => d.Zone).ToList();
        int n = 0; var gone = new HashSet<RoadEntry>();
        foreach (var park in input.CarParks)
        {
            var depot = park.Company == 0 ? null : Junctions.DepotPlans.FirstOrDefault(d => !d.IsGarage && d.Site.OsmWay == park.Company);
            if (park.Points.Count < 4) continue;
            var ring = park.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
            if (Vector2.Distance(ring[0], ring[^1]) < 0.01f) ring = ring[..^1];
            if (HeightOf(ring, grid, zones, depot, RoadEdges(ring, roads, styles)) is not { } level) continue;
            Planes[park.OsmWay] = level;
            var strip = StripLane(ring);
            foreach (var r in roads)
            {
                if (gone.Contains(r) || r.Runs.Count != 1 || r.Runs[0].Service != "parking_entry" || r.Points.Count < 2 || !styles.TryGetValue(r, out var st) || st.Length != r.Points.Count - 1) continue;
                Vector2 V(int k) => new((float)r.Points[k][0], (float)r.Points[k][2]);
                int last = r.Points.Count - 1;
                // genau ein Ende auf dem Platz, und dort hängt nichts anderes
                bool in0 = InRing(ring, V(0)), in1 = InRing(ring, V(last));
                bool rev = in0 && !in1, whole = false;
                if (!in0 && !in1) continue;
                if (in0 && in1)     // der Arm des Kreuzungs-Prefabs oder der Rand der Zufahrt, von der sie abzweigt, reicht schon auf die Fläche
                {
                    bool p0 = r.Start?.Kind is "prefab" or "trimmed", p1 = r.End?.Kind is "prefab" or "trimmed";
                    if (p0 == p1) continue;
                    rev = p1; whole = (rev ? r.End : r.Start)!.Kind == "trimmed";
                }
                int free = rev ? 0 : last;
                if (roads.Any(o => o != r && !o.Runs.All(x => x.Highway is "track" or "footway" or "path" or "cycleway") && o.Points.Any(q => Vector2.Distance(new((float)q[0], (float)q[2]), V(free)) < 0.5f))) continue;
                var pts = rev ? Enumerable.Reverse(r.Points).ToList() : r.Points.ToList();
                var sty = rev ? Enumerable.Reverse(st).ToArray() : st;
                // Neben der Zufahrt braucht es keinen Stummel: Er läge als Rechteck für sich auf dem Platz
                if (whole)
                {
                    for (int k = 1; k < pts.Count; k++)
                    {
                        var (a, b) = (new Vector2((float)pts[k - 1][0], (float)pts[k - 1][2]), new Vector2((float)pts[k][0], (float)pts[k][2]));
                        if (Vector2.Distance(a, b) > 0.05f) { CutLanes.Add((a, b, MathF.Min(ParkRoadHalf, sty[k - 1].Width / 2 + MathF.Abs(sty[k - 1].Offset)))); FlatLanes.Add((a, b)); }
                    }
                    gone.Add(r); n++; continue;
                }
                // Länge bis zum Rand der Fläche
                var arc = new float[pts.Count]; float cross = 0; bool seen = false;
                Vector2 W(int k) => new((float)pts[k][0], (float)pts[k][2]);
                for (int k = 1; k < pts.Count; k++)
                {
                    arc[k] = arc[k - 1] + Vector2.Distance(W(k - 1), W(k));
                    for (float f = 0; !seen && f <= 1; f += 0.05f)
                        if (InRing(ring, Vector2.Lerp(W(k - 1), W(k), f))) { seen = true; cross = arc[k - 1] + f * (arc[k] - arc[k - 1]); }
                }
                float cut = in0 && in1 ? EntryStub : MathF.Max(cross + EntryInside, EntryMin);
                int s1 = 1; while (s1 < pts.Count - 1 && arc[s1] < cut) s1++;
                float surf = level.At(W(s1)) - TerrainFill.FillDrop + EntryLift;
                cut = MathF.Max(cut, MathF.Abs((float)pts[0][1] - surf) / EntryGrade);
                if (cut > arc[^1] - 3) continue;
                int seg = 1; while (arc[seg] < cut) seg++;
                // kein Stummel unter 2 m am Ende
                if (cut - arc[seg - 1] < 2 && seg > 1) { cut = arc[seg - 1]; seg--; }
                else if (arc[seg] - cut < 1) cut = arc[seg];
                float t = (cut - arc[seg - 1]) / MathF.Max(1e-3f, arc[seg] - arc[seg - 1]);
                double[] end = [.. pts[seg - 1].Zip(pts[seg], (a, b) => a + (b - a) * t)];
                var from = new Vector2((float)end[0], (float)end[2]);
                int cuts0 = CutLanes.Count;
                for (int k = seg; k < pts.Count; k++)
                {
                    var to = W(k);
                    if (strip is null && Vector2.Distance(from, to) > 0.05f) CutLanes.Add((from, to, MathF.Min(ParkRoadHalf, sty[k - 1].Width / 2 + MathF.Abs(sty[k - 1].Offset))));
                    from = to;
                }
                var lap = new Vector2((float)end[0], (float)end[2]);
                if (strip is not null)
                    for (int k = 1; k < strip.Count; k++) CutLanes.Add((strip[k - 1], strip[k], ParkRoadHalf));
                // eben nur mit Abstand zum Arm des Kreuzungs-Prefabs (sonst läge das Gelände über seiner Fahrbahn)
                FlatLanes.AddRange(CutLanes.Skip(cuts0).Select(l => (l.A, l.B)).Where(l => !(in0 && in1) || Vector2.Distance((l.A + l.B) / 2, W(0)) > ArmClear));
                if (!(in0 && in1)) FlatLanes.Add((lap, lap + Vector2.Normalize(W(seg - 1) - lap) * MathF.Min(LaneFlatLap, cut / 2)));
                ShortEntries.Add(r);
                float y0 = (float)pts[0][1];
                var keep = pts.Take(seg).Select(q => (double[])q.Clone()).Append(end).ToList();
                for (int k = 1; k < keep.Count; k++)      // weich auslaufende Rampe
                {
                    float u = MathF.Min(1, (k == keep.Count - 1 ? cut : arc[k]) / cut);
                    keep[k][1] = y0 + (surf - y0) * u;
                }
                var ks = sty.Take(seg).ToArray();
                if (rev) { keep.Reverse(); Array.Reverse(ks); }
                r.Points = keep; styles[r] = ks;
                r.Runs[0].From = 0; r.Runs[0].To = keep.Count - 1;
                r.LengthM = Interchanges.ArcLengthOf(r);
                n++;
            }
        }
        roads.RemoveAll(gone.Contains); foreach (var r in gone) styles.Remove(r);
        return n;
    }
    /// <summary>So viel (m) liegt das Ende einer Einfahrt über dem Asphalt des Platzes (Fahrbahn sichtbar, keine Kante).</summary>
    public const float EntryLift = 0.04f;
    /// <summary>Abstand (m) des Füllgeländes unter Fahrbahn und Straßengelände einer gekürzten Einfahrt.</summary>
    public const float EntryMargin = 0.06f, EntryTerrainMargin = 0.03f;
    /// <summary>So weit (m) vor dem Ende der Einfahrt beginnt die ebene Gasse schon unter der Rampe.</summary>
    public const float LaneFlatLap = 4f;
    /// <summary>Gekürzte Einfahrten.</summary>
    public static readonly HashSet<RoadEntry> ShortEntries = [];
    /// <summary>Eingeebnete Gassen: die weggelassenen Stücke und das Ende der Rampe.</summary>
    static readonly List<(Vector2 A, Vector2 B)> FlatLanes = [];

    /// <summary>Breite (m) des Gehwegs am Fahrbahnrand (ger_sw_3m_a) samt Bordstein; so genau folgt die Kante der Fläche ihm.</summary>
    public const float WalkWide = 3.2f, WalkFit = 0.2f, WalkLap = 0.15f;

    /// <summary>Außenkante des Gehwegs neben der Straßenlinie (m): Fahrstreifen 4,5 m + shoulder_space aus road_look + 3 m Gehweg; bei „ger road 1“
    /// liegt der Bordstein damit weiter außen als die sichtbare Fahrbahn ohne Gehweg. Andere Typen: Breite aus der Zuordnung.</summary>
    internal static float WalkEdge(string? type, float width) => type switch { "ger1" => 8.35f, "ger3" => 8.1f, _ => width / 2 + WalkWide };

    /// <summary>Wie weit ein Punkt auf Gehweg oder Fahrbahn liegt (0: daneben), wohin er rückt und die Richtung der Straße dort.</summary>
    static (float Deep, Vector2 To, Vector2 Along) OnWalk(Vector2 p, List<(Vector2 A, Vector2 B, Vector2 Out, float Reach)> walks)
    {
        (float Deep, Vector2 To, Vector2 Along) most = (0, p, default);
        foreach (var (a, b, o, reach) in walks)
        {
            var d = b - a; float len = d.Length(), t = Vector2.Dot(p - a, d) / len, off = Vector2.Dot(p - a, o);
            if (t < -0.3f || t > len + 0.3f || off < 0 || off >= reach) continue;
            if (reach - off > most.Deep) most = (reach - off, p + o * (reach - off), d / len);
        }
        return most;
    }

    /// <summary>Umriss für die Reihen: Kanten längs eines Gehwegs rücken als Ganzes so weit zurück, wie er höchstens hineinragt, und bleiben gerade.</summary>
    internal static Vector2[] StraightBehind(Vector2[] ring, List<(Vector2 A, Vector2 B, Vector2 Out, float Reach)> walks)
    {
        int n = ring.Length; var line = new (Vector2 P, Vector2 U, Vector2 Move)[n];
        for (int i = 0; i < n; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % n]; float len = Vector2.Distance(a, b); var u = len > 1e-3f ? (b - a) / len : Vector2.UnitX;
            var inn = new Vector2(-u.Y, u.X); if (!InRing(ring, (a + b) / 2 + inn * 0.1f)) inn = -inn;
            float deep = 0;
            for (float t = 0.5f; t < len; t += 0.5f)
                if (OnWalk(a + u * t, walks) is { Deep: > 0 } w && MathF.Abs(Vector2.Dot(w.Along, u)) > 0.9f && Vector2.Dot(w.To - a - u * t, inn) > 0) deep = MathF.Max(deep, w.Deep);
            line[i] = (a + inn * deep, u, inn * deep);
        }
        var res = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            var (p, u, m) = line[(i + n - 1) % n]; var (q, v, k) = line[i]; float cross = u.X * v.Y - u.Y * v.X;
            res[i] = MathF.Abs(cross) > 0.17f ? p + u * (((q.X - p.X) * v.Y - (q.Y - p.Y) * v.X) / cross) : ring[i] + (m.LengthSquared() > k.LengthSquared() ? m : k);
        }
        return res;
    }

    /// <summary>Umriss einer Fläche hinter den Gehwegen, die in ihren Rand ragen: Punkte darauf rücken an dessen Außenkante. null, wenn keiner hineinragt.</summary>
    internal static Vector2[]? BehindWalks(Vector2[] ring, List<(Vector2 A, Vector2 B, Vector2 Out, float Reach)> walks)
    {
        var lo = new Vector2(ring.Min(p => p.X), ring.Min(p => p.Y)) - new Vector2(15); var hi = new Vector2(ring.Max(p => p.X), ring.Max(p => p.Y)) + new Vector2(15);
        var near = walks.Where(w => MathF.Max(w.A.X, w.B.X) > lo.X && MathF.Min(w.A.X, w.B.X) < hi.X && MathF.Max(w.A.Y, w.B.Y) > lo.Y && MathF.Min(w.A.Y, w.B.Y) < hi.Y).ToList();
        if (near.Count == 0) return null;
        var pts = new List<Vector2>(); bool any = false;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Length]; int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b)));
            for (int k = 0; k < n; k++) { var (deep, to, _) = OnWalk(Vector2.Lerp(a, b, (float)k / n), near); any |= deep > WalkFit; pts.Add(to); }
        }
        if (!any) return null;
        // wieder lange gerade Kanten: von zwei weit entfernten Punkten aus nur behalten, was mehr als WalkFit abweicht
        int far = Enumerable.Range(0, pts.Count).MaxBy(i => Vector2.Distance(pts[0], pts[i]));
        List<Vector2> Thin(List<Vector2> l)
        {
            if (l.Count < 3) return l;
            var u = l[^1] - l[0]; float len = MathF.Max(u.Length(), 1e-3f); int at = 0; float worst = 0;
            for (int i = 1; i + 1 < l.Count; i++)
            {
                float e = MathF.Abs((l[i].X - l[0].X) * u.Y - (l[i].Y - l[0].Y) * u.X) / len;
                if (e > worst) (worst, at) = (e, i);
            }
            return worst <= WalkFit ? [l[0], l[^1]] : [.. Thin(l[..(at + 1)]), .. Thin(l[at..]).Skip(1)];
        }
        var res = Thin(pts[..(far + 1)]); res.AddRange(Thin([.. pts[far..], pts[0]]).Skip(1).SkipLast(1));
        return res.Count >= 3 ? [.. res] : null;
    }

    /// <summary>Parkplätze planen und setzen (nach <see cref="Yards.Plan"/>, vor Gebäuden und Gelände): Untergrund als
    /// Bodenbedeckung, Blöcke als Modelle, eingeebnete Flächen und Depot-Zonen (Gebäude und Bäume halten Abstand).</summary>
    public static int Plan(Map map, IntermediateFile input, List<RoadEntry> roads, Dictionary<RoadEntry, ResolvedStyle[]>? styles,
                           List<string> warnings)
    {
        if (input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid) return 0;
        var inv = CultureInfo.InvariantCulture;
        var lanes = PrefabFootprint.All(map);
        var buildings = input.Buildings.Select(b =>
        {
            float a = (float)b.Angle * MathF.PI / 180f;
            return new Yards.Box(new Vector2((float)b.Center[0], (float)b.Center[1]), new Vector2(MathF.Cos(a), MathF.Sin(a)),
                                 (float)b.Length / 2, (float)b.Width / 2);
        }).ToList();
        var segs = new List<(Vector2 A, Vector2 B, float YA, float YB, float Half, bool Minor, bool Elevated)>();
        foreach (var r in roads)
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                var run = r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? (r.Runs.Count > 0 ? r.Runs[^1] : null);
                string hw = run?.Highway ?? "";
                float half = styles is not null && styles.TryGetValue(r, out var st) && k < st.Length
                    ? st[k].Width / 2 + MathF.Abs(st[k].Offset) : 4f;
                // „ger road 1 one way“ (Drive-in, Einbahn-Zufahrt): in der Zuordnung 6,5 m samt Seitenrand, die sichtbare
                // Fahrbahn misst im Editor nur rund 4,8 m
                if (styles is not null && styles.TryGetValue(r, out var st5) && k < st5.Length && st5[k].RoadType == "ger5" && hw == "service")
                    half = MathF.Min(half, OneWayHalf);
                // Fußweg: Markierung darf bis an seinen Rand (eigentlich ~2 m breit, Modell 3 m) – mit dem Zuschlag 0,5 unten 1 m
                if (hw is "footway" or "path" or "cycleway" or "bridleway" or "pedestrian") half = MathF.Min(half, FootwayRowHalf);
                segs.Add((new Vector2((float)r.Points[k][0], (float)r.Points[k][2]), new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]),
                          (float)r.Points[k][1], (float)r.Points[k + 1][1], half,
                          hw is "footway" or "path" or "cycleway" or "bridleway" or "steps" or "pedestrian" or "track"
                          || run?.Service == "car_park_road"    // Zufahrt auf dem Parkplatz: Reihen bis an den Rand (Fahrgasse)
                          || hw == "service" && run?.Service is null or "parking_entry" or "drive-through",   // schmale Zufahrten ebenso
                          run is { Bridge: true } or { Tunnel: true }));
            }
        // Gehweg am Fahrbahnrand (OSM sidewalk=*): Die Straße liegt in der Karte oft näher am Platz als in OSM, dann endet er an ihrem Gehweg
        var walks = new List<(Vector2 A, Vector2 B, Vector2 Out, float Reach)>();
        if (styles is not null)
            foreach (var r in roads)
                for (int k = 0; k + 1 < r.Points.Count; k++)
                {
                    var run = r.Runs.FirstOrDefault(x => x.From <= k && k < x.To);
                    if (run?.Sidewalk is not { } side || run.Bridge || run.Tunnel || !styles.TryGetValue(r, out var st) || k >= st.Length) continue;
                    var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]); var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                    if (Vector2.Distance(a, b) < 0.05f) continue;
                    var d = Vector2.Normalize(b - a); var right = new Vector2(-d.Y, d.X); float reachW = WalkEdge(st[k].RoadType, st[k].Width);
                    if (side is "right" or "both") walks.Add((a, b, right, reachW + st[k].Offset));
                    if (side is "left" or "both") walks.Add((a, b, -right, reachW - st[k].Offset));
                }
        // gekürzte Einfahrten: für die Reihen gilt die Spur weiter wie eine Zufahrt
        foreach (var (a, b, half) in CutLanes) segs.Add((a, b, float.NaN, float.NaN, half, true, false));
        var zones = Junctions.DepotZones.Select(z => z.ToArray()).ToList();
        int parks = 0, total = 0, totalRows = 0, cars = 0, aislesUsed = 0, walked = 0;
        var notes = new List<string>();
        foreach (var park in input.CarParks)
        {
            // Parkplätze einer Firma ohne Depot wie solche ohne Firma
            var depot = park.Company == 0 ? null : Junctions.DepotPlans.FirstOrDefault(d => !d.IsGarage && d.Placed is not null && d.Site.OsmWay == park.Company);
            if (park.Points.Count < 4) continue;
            var ring = park.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToArray();
            if (Vector2.Distance(ring[0], ring[^1]) < 0.01f) ring = ring[..^1];      // Schlusspunkt nur einmal
            var pave = ring;
            if (BehindWalks(ring, walks) is { } behind)
            {
                // der Asphalt folgt dem Gehweg, die Reihen einer geraden Kante dahinter
                ring = StraightBehind(ring, walks); pave = behind; walked++;
                park.Points = [.. pave.Append(pave[0]).Select(p => new double[] { p.X, p.Y })];
            }
            var min = new Vector2(ring.Min(p => p.X), ring.Min(p => p.Y)); var max = new Vector2(ring.Max(p => p.X), ring.Max(p => p.Y));
            string kind = KindFor(park.Surface);
            // Untergrund auf der ganzen Fläche (das Depot-Prefab hat sein eigenes Gelände)
            var ground = new LandcoverEntry
            {
                Osm = $"carpark{park.OsmWay}", Kind = kind,
                Outer = [.. pave.Append(pave[0]).Select(p => new double[] { p.X, p.Y })],
            };
            input.Landcover.Add(ground);
            var rowGround = new List<Vector2[]>();     // Flächen unter den Reihen: der Umriss wächst kantenweise mit
            parks++;
            TerrainFill.FineAreas.Add(pave);
            // Kontext „kleine Gewerbezone“: geparkte Autos tagsüber häufiger als nachts
            if (HookupsEnabled)
            {
                float yA = grid.HeightAt(ring[0].X, ring[0].Y);
                var tpoly = ring.Select(p => new Vector3(p.X, float.IsNaN(yA) ? depot?.Y ?? 0 : grid.HeightAt(p.X, p.Y) is var h && !float.IsNaN(h) ? h : yA, p.Y)).ToList();
                double sa = 0;
                for (int i = 0; i < tpoly.Count; i++) { var p = tpoly[i]; var q = tpoly[(i + 1) % tpoly.Count]; sa += (double)p.X * q.Z - (double)q.X * p.Z; }
                if (sa < 0) tpoly.Reverse();
                TrafficArea.Add(map, tpoly, ContextRule);
            }
            // Hindernisse in der Nähe
            const float reach = BlockL;
            var nearBox = new Yards.Box((min + max) / 2, Vector2.UnitX, (max.X - min.X) / 2 + reach, (max.Y - min.Y) / 2 + reach);
            var nb = buildings.Where(b => nearBox.Contains(b.C)).ToList();
            var nl = lanes.Where(q => nearBox.Contains(q)).ToList();
            var ns = segs.Where(s => nearBox.Hits(s.A, s.B, 0)).ToList();
            var nw = walks.Where(w => nearBox.Hits(w.A, w.B, 0)).ToList();
            var nz = zones.Where(z => z.Any(q => nearBox.Contains(q)) || InRing(z, nearBox.C)).ToList();
            if ((Planes.TryGetValue(park.OsmWay, out var known) ? known : HeightOf(ring, grid, nz, depot, [])) is not { } level) { notes.Add($"w{park.OsmWay}: kein Gelände"); continue; }

            float lotArea = 0;
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) lotArea += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
            lotArea = MathF.Abs(lotArea) / 2;
            var aisleSegs = new List<(Vector2 A, Vector2 B)>();
            // Fahrgasse, die als Straße gebaut ist (parking_entry): dort gilt die Straße in ihrer tatsächlichen Lage und Breite,
            // sonst hielten die Reihen zusätzlich Abstand zur unsichtbaren OSM-Linie daneben
            bool Built(Vector2 a, Vector2 b)
            {
                var m = (a + b) / 2; var d = Vector2.Normalize(b - a);
                foreach (var g in ns)
                {
                    if (!g.Minor || g.Elevated || g.Half <= 1) continue;
                    var e = g.B - g.A; float l2 = e.LengthSquared();
                    if (l2 < 1e-4f) continue;
                    // längs daneben: als diese Straße gebaut; quer: das Ende einer einmündenden Gasse auf der Fahrbahn
                    bool along = MathF.Abs(Vector2.Dot(e / MathF.Sqrt(l2), d)) >= 0.82f;
                    if (Vector2.Distance(m, g.A + e * Math.Clamp(Vector2.Dot(m - g.A, e) / l2, 0, 1)) < (along ? AisleBuilt : g.Half + 0.3f)) return true;
                }
                return false;
            }
            foreach (var al in park.Aisles)
                for (int k = 0; k + 1 < al.Count; k++)
                {
                    var a = new Vector2((float)al[k][0], (float)al[k][1]); var b = new Vector2((float)al[k + 1][0], (float)al[k + 1][1]);
                    int parts = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 2));
                    for (int j = 0; j < parts; j++)
                    {
                        var q0 = Vector2.Lerp(a, b, j / (float)parts); var q1 = Vector2.Lerp(a, b, (j + 1) / (float)parts);
                        if (Vector2.Distance(q0, q1) > 1e-3f && !Built(q0, q1)) aisleSegs.Add((q0, q1));
                    }
                }
            float mouthNow = MouthClear;
            Yards.Box? footStrip = null; var footGround = new List<Vector2[]>();      // Streifen zwischen der Fläche und einem Fußweg, für FootRows
            bool On(Vector2 q) => InRing(ring, q) || footStrip is { } more && more.Contains(q);
            bool Free(Yards.Box b, float edge = EdgeClear, float lane = AisleHalf, Vector2? ahead = null, bool kerb = false)
            {
                if (AislesEnabled) foreach (var sg in aisleSegs) if (b.Hits(sg.A, sg.B, lane)) return false;
                // ganz auf der Fläche (Rand und Inneres im 2-m-Raster)
                for (float a = -b.HL - edge; a <= b.HL + edge + 0.01f; a += 2)
                    for (float c = -b.HW - edge; c <= b.HW + edge + 0.01f; c += 2)
                        if (!On(b.C + b.U * a + b.V * c)) return false;
                foreach (var c in b.Corners(edge)) if (!On(c)) return false;
                foreach (var o in nb) if (b.Overlaps(o, BuildingClear)) return false;
                if (nw.Count > 0 && b.Corners().Append(b.C + b.V * b.HW).Append(b.C - b.V * b.HW).Any(q => OnWalk(q, nw).Deep > WalkLap)) return false;
                // Reihe am Rand eines Platzes: neben einer Einfahrt viel Abstand, zu einer Spur, die nur davor (ahead: Ausfahrt der Reihe) vorbeiführt, wenig
                if (kerb) { foreach (var q in nl) if (b.Local(q) is var l && MathF.Abs(l.X) <= b.HL + MouthClear && MathF.Abs(l.Y) <= b.HW + KerbLane) return false; }
                else if (depot is null && edge < 0 && lane > NarrowLine && ahead is { } fw)
                {
                    foreach (var q in nl) { var l = b.Local(q); if (MathF.Abs(l.X) <= b.HL + mouthNow && MathF.Abs(l.Y) <= b.HW + (Vector2.Dot(q - b.C, fw) > 0 ? MouthFront : mouthNow)) return false; }
                }
                else foreach (var q in nl) if (b.Contains(q, lane <= NarrowLine ? RoadClear : depot is null ? MouthClear : edge < 0 ? AisleLaneClear : LaneClear)) return false;
                foreach (var zn in nz)
                {
                    foreach (var q in zn) if (b.Contains(q, ZoneClear)) return false;
                    foreach (var q in b.Corners()) if (InRing(zn, q)) return false;
                    for (int i = 0, j = zn.Length - 1; i < zn.Length; j = i++) if (b.Hits(zn[j], zn[i], ZoneClear)) return false;
                }
                foreach (var s in ns)
                {
                    if (s.Elevated) continue;
                    // weggelassenes Stück einer Einfahrt (nur Asphalt), das längs vor einer Reihe am Rand vorbeiführt: wie eine Fahrgasse
                    if (lane < 0 && float.IsNaN(s.YA) && Vector2.Distance(s.A, s.B) > 0.1f && MathF.Abs(Vector2.Dot(Vector2.Normalize(s.B - s.A), b.U)) > 0.9f)
                    {
                        if (b.Hits(s.A, s.B, lane)) return false;
                        continue;
                    }
                    // Fußweg (Half 0): längs neben der Reihe bis FootwayAlong an die Achse, quer dazu die ganze Wegbreite frei
                    bool foot = s.Half <= FootwayRowHalf && s.Minor, across = foot && Vector2.Distance(s.A, s.B) > 0.1f
                        && MathF.Abs(Vector2.Dot(Vector2.Normalize(s.B - s.A), b.U)) < 0.7f;
                    // in einer Parkbucht stehen die Autos dicht neben der Straße, an der sie liegt
                    bool beside = kerb && !foot && Vector2.Distance(s.A, s.B) > 0.1f && MathF.Abs(Vector2.Dot(Vector2.Normalize(s.B - s.A), b.U)) > 0.9f;
                    float clear = beside ? KerbClear : across ? FootwayCross : foot ? FootwayAlong : s.Minor ? edge < 0 ? AisleRowClear : 0.5f : RoadClear;
                    if (b.Near(s.A, s.B, s.Half + clear)) return false;
                }
                return true;
            }
            // Gelände unter dem Block und Böschung zu Straßen daneben (wie bei den Höfen). Mitten auf einem großen Platz darf es weiter
            // danebenliegen: Der Platz ist eben, das Geländemodell dort oft älter
            bool Ground(Yards.Box b)
            {
                bool inner = lotArea >= InnerLot && b.Corners(InnerRim).All(q => InRing(ring, q));
                for (float a = -b.HL; a <= b.HL + 0.01f; a += 4)
                    for (float c = -b.HW; c <= b.HW + 0.01f; c += 4)
                    {
                        var q = b.C + b.U * a + b.V * c;
                        float h = grid.HeightAt(q.X, q.Y);
                        if (float.IsNaN(h) || MathF.Abs(h - level.At(q)) > (inner ? InnerEarth : MaxEarth)) return false;
                    }
                foreach (var s in ns)
                {
                    if (s.Minor || s.Elevated) continue;
                    float sl = Vector2.Distance(s.A, s.B);
                    int k = Math.Max(1, (int)MathF.Ceiling(sl / 2));
                    for (int i = 0; i <= k; i++)
                    {
                        float t = (float)i / k;
                        var q = Vector2.Lerp(s.A, s.B, t);
                        float gap = MathF.Max(b.Distance(q) - s.Half - Yards.FlatMargin, 0);
                        if (gap > 20) continue;
                        if (MathF.Abs(level.At(b.C) - (s.YA + (s.YB - s.YA) * t)) > gap * Yards.MaxBank + Yards.BankTol) return false;
                    }
                }
                return true;
            }

            // Lkw zuerst: in Feldern zwischen zwei parallelen Fahrgassen
            var trucks = new List<Yards.Box>();
            bool working = lotArea >= TruckLot && park.Access is not ("customers" or "permissive" or "permit");
            if (working && HookupsEnabled && RowsEnabled && AislesEnabled)
            {
                var lines = park.Aisles.Select(al => al.Select(q => new Vector2((float)q[0], (float)q[1])).ToList())
                    .Concat(roads.Where(r => r.Runs.All(x => x.Highway == "service")).Select(r => r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList())
                        .Where(l => l.Any(q => InRing(ring, q)))).ToList();
                foreach (var bay in TruckBays(Straight(lines, []), Math.Max(1, (int)(lotArea / TruckLot)), b =>
                             b.Corners().All(q => InRing(ring, q)) && Free(b, -TruckL, TruckLane) && Ground(b)))
                {
                    var h = Vector2.Normalize(bay.U + bay.N); float pitch = RestParking.TruckW, deep = RestParking.TruckDepth;
                    for (int j = 0; j < bay.Stalls; j++)
                    {
                        var b = bay.Stall(j); trucks.Add(b);
                        List<Vector2> zone = [.. b.Corners()];
                        Junctions.DepotZones.Add(zone); Junctions.ParkRowZones.Add(zone);
                        var front = bay.O + bay.U * ((j + 0.5f) * pitch) + (bay.U + bay.N) * RestParking.TruckFront;
                        Junctions.ParkRowItems[zone] = [AddCar(map, front, h, level.At(front), j % TrailerEvery == 2 ? TrailerPool : TruckPool, level.Grad)];
                    }
                    var mb = new Yards.Box(bay.O + bay.U * (bay.Stalls * pitch / 2) + (bay.U + bay.N) * (deep / 2), bay.U, (bay.Stalls * pitch + deep) / 2 + 1, deep / 2 + 1);
                    Yards.Flats.Add(new(mb, level.At(mb.C), level.Grad));
                    if (Marked(kind)) RestParking.TruckLines(map, bay.O, bay.U, bay.N, bay.Stalls, p => level.At(p) - TerrainFill.FillDrop, level.Grad, (uint)park.OsmWay);
                }
            }
            // Raster: Blöcke längs aneinander, quer mit Fahrgasse; Richtung längs oder quer zur Fläche, Versatz in
            // Schritten – die Lage mit den meisten Blöcken gewinnt
            var axis = MainAxis(ring);
            var mid = (min + max) / 2;
            float diag = Vector2.Distance(min, max) / 2 + BlockL;
            List<Yards.Box> best = [];
            foreach (var u in new[] { axis, new Vector2(-axis.Y, axis.X) })
            {
                var v = new Vector2(-u.Y, u.X);
                float pitchV = BlockW + Aisle;
                for (float ou = 0; ou < BlockL; ou += Step)
                    for (float ov = 0; ov < pitchV; ov += Step)
                    {
                        var got = new List<Yards.Box>();
                        for (float a = -diag + ou; a <= diag; a += BlockL)
                            for (float c = -diag + ov; c <= diag; c += pitchV)
                            {
                                var bc = mid + u * a + v * c;
                                if (!InRing(ring, bc)) continue;
                                var box = new Yards.Box(bc, u, BlockL / 2, BlockW / 2);
                                if (level.Grad == Vector2.Zero && Free(box) && Ground(box) && !trucks.Any(t => box.Overlaps(t, 1))) got.Add(box);   // starres Modell: nur auf ebenen Plätzen
                            }
                        if (got.Count > best.Count) best = got;
                    }
            }
            foreach (var box in best)
            {
                Placed.Add(new Block(box, level.Level, park));
                Yards.Flats.Add((box, level.Level));
                var poly = box.Corners().ToList();
                Junctions.DepotZones.Add(poly);
                var item = Model.Add(map, new Vector3(box.C.X, level.Level - TerrainFill.FillDrop, box.C.Y), Token, Variant, Look);
                item.Node.Rotation = OsmBuildings.Facing(box.U);
                Kdop.ModelBoxes[item] = (ModelMin, ModelMax);
                item.ViewDistance = 400;
                // je Stellplatz ein Hookup: Autos vorwärts eingeparkt, Front zur Mittellinie
                if (HookupsEnabled)
                    foreach (var side in new[] { -1f, 1f })
                        for (int k = 0; k < BlockStalls; k++)
                        {
                            float along = -BlockStalls * StallW / 2 + StallW * (k + 0.5f);
                            var front = box.C + box.U * along + box.V * (side * (0.18f + FrontGap));
                            AddCar(map, front, -box.V * side, level.Level);
                            cars++;
                        }
            }
            total += best.Count;
            // Randreihen: entlang der Kanten der Fläche Reihen à fünf Plätze, Fahrgasse nach innen frei (nicht auf
            // Blöcken, Gebäuden, Depots); Modelle gemischt, fest je Fläche
            int rows = 0, kerbs = 0;
            // befestigte Flächen daneben: Höfe von Supermärkten und Autohäusern, andere Parkplätze
            var paved = input.Buildings.Where(b => b.Site is { Count: > 2 }).Select(b => b.Site!).Concat(input.CarParks.Where(p => p != park && p.Points.Count > 2).Select(p => p.Points))
                .Select(l => l.Select(q => new Vector2((float)q[0], (float)q[1])).ToArray()).Where(l => l.Any(q => nearBox.Contains(q)) || nearBox.Corners().Any(q => InRing(l, q))).ToList();
            if (RowsEnabled)
            {
                var taken = best.Concat(trucks).ToList();
                // eigene Fahrgassen der gesetzten Reihen; beim Auffüllen des Inneren kommt dort keine weitere hin
                List<Yards.Box> own = [], kept = [], corner = [];     // corner: Ausfahrt der angestückelten Plätze
                // Ein- und Ausfahrten: wo eine Fahrgasse über den Rand führt
                var exits = new List<Vector2>();
                foreach (var g in aisleSegs)
                    if (InRing(ring, g.A) != InRing(ring, g.B))
                    {
                        var (o, i) = InRing(ring, g.A) ? (g.B, g.A) : (g.A, g.B);
                        for (int k = 0; k < 12; k++) { var m = (o + i) / 2; if (InRing(ring, m)) i = m; else o = m; }
                        exits.Add(i);
                    }
                var placedRows = new List<(Vector2 C, Vector2 U, Vector2 N, int Stalls)>();
                // was je Reihe gesetzt ist, damit sie sich kürzen lässt (Aisles: ihre Gasse in own)
                var undo = new Dictionary<Yards.Box, (Func<int, float, bool, bool> Shorter, Func<Vector2, bool, bool> Move, Action Remove, bool Edge, int Stalls)>();
                float narrowNow = NarrowAisle;
                var pinned = new HashSet<Yards.Box>();     // Reihen mit Ausfahrt nach außen: bleiben, wo sie stehen
                bool PlaceRow(Vector2 c, Vector2 u, Vector2 n, bool roadAisle, string label, int stalls = RowStalls, bool commit = true, bool tight = false, float tightEdge = RoadRowEdge, bool narrow = false, float line = NarrowLine)
                {
                        if (Kerbs.TryGetValue(park.OsmWay, out var kerb) && kerb.Parallel) return false;     // schmale Parkbucht: Autos längs, keine Querreihen bis ins Gras dahinter
                        float depth = RowDepth, rl = RowLen(stalls);
                        var box = new Yards.Box(c, u, rl / 2, depth / 2);
                        var aisle = new Yards.Box(c + n * (depth / 2 + Aisle / 2), u, rl / 2, Aisle / 2);
                        // liegt eine schmale Zufahrt in der Gasse, ist sie die Gasse: Reihen dahinter stören nicht
                        bool viaRoad = !roadAisle && ns.Any(g => g.Minor && g.Half > 1 && !g.Elevated && aisle.Hits(g.A, g.B, 0));
                        if (tight && !viaRoad) return false;
                        var need = viaRoad ? new Yards.Box(c + n * (depth / 2 + RoadAisle / 2), u, rl / 2, RoadAisle / 2) : aisle;
                        if (narrow) need = new Yards.Box(c + n * (depth / 2 + narrowNow / 2), u, rl / 2 - (footStrip is null ? 0 : FootTurn), narrowNow / 2);
                        string? why = taken.Any(o => box.Overlaps(o, footStrip is null ? RowGap / 2 : FootGap) || !roadAisle && need.Overlaps(o, 0)) || kept.Any(o => box.Overlaps(o, 0)) || corner.Any(o => box.Overlaps(o, 0)) || narrow && exits.Any(p => box.Contains(p, ExitClear)) ? "belegt"
                            : !Free(box, tight || narrow ? tightEdge : roadAisle ? RoadRowEdge : EdgeClear, narrow ? line : AisleHalf, n) ? "nicht frei" : !Ground(box) ? "Gelände"
                            : roadAisle || tight ? null
                            : nb.Any(o => need.Overlaps(o, 0)) || nz.Any(zn => need.Corners().Any(q => InRing(zn, q)) || zn.Any(q => need.Contains(q))) ? "Gasse blockiert"
                            : need.Corners().Count(q => InRing(ring, q)) < 2 ? "Gasse außerhalb" : null;
                        if (why is not null) { if (RowDebug && commit) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} {label}: {why}"); return false; }
                        if (!commit) return true;
                        taken.Add(box); placedRows.Add((c, u, n, stalls));
                        if (!roadAisle && !viaRoad) own.Add(narrow ? need : aisle);
                        if (narrow && line < 0) corner.Add(need);     // eine Reihe am Rand: Später Verlängertes darf ihr nicht die Ausfahrt verstellen
                        rows++;
                        // ohne Depot folgt der Platz dem Gelände: ebene Fläche auch ein Stück hinter der Reihe, sonst fällt sie
                        // schon unter den Autos zur Straße daneben ab
                        float behind = depot is null ? RowBehind : 0;
                        var flat = new Yards.Box(c - n * (behind / 2), u, rl / 2, (depth + behind) / 2);
                        Yards.Flats.Add(new(flat, level.At(flat.C), level.Grad));
                        // Untergrund unter der ganzen Reihe; liegt hinten ein Fußweg an, bis an ihn heran (sonst bleibt
                        // zwischen Weg und Fläche ein Grasstreifen unter den Autos)
                        {
                            var back = new Yards.Box(c - n * (depth / 2 + PathStrip / 2), u, rl / 2, PathStrip / 2);
                            bool path = ns.Any(g => g.Minor && g.Half <= FootwayRowHalf && back.Hits(g.A, g.B, 1.5f));
                            float grow = path ? PathStrip : 0.2f;
                            var under = new Yards.Box(c - n * (grow / 2), u, rl / 2 + 0.3f, (depth + grow) / 2).Corners().ToArray();
                            rowGround.Add(under); if (footStrip is not null) footGround.Add(under);
                        }
                        var ground = rowGround[^1]; var flatEntry = Yards.Flats[^1];
                        List<Vector2> zone = [.. box.Corners()];
                        Junctions.DepotZones.Add(zone); Junctions.ParkRowZones.Add(zone);
                        var rowItems = new List<MapItem>(); Junctions.ParkRowItems[zone] = rowItems;
                        // Markierung: Kurve auf der Grundlinie (Rand der Reihe), Plätze links davon = nach innen
                        var f = new Vector2(-n.Y, n.X);
                        var baseMid = c - n * (depth / 2);
                        var p0 = baseMid - f * (rl / 2); var p1 = baseMid + f * (rl / 2);
                        float Gy(Vector2 q) => level.At(q) - TerrainFill.FillDrop;
                        if (Marked(kind))      // Schotter, Erde, Gras: Autos ohne Linien
                        {
                        var cv = Curve.Add(map, new Vector3(p0.X, Gy(p0), p0.Y), new Vector3(p1.X, Gy(p1), p1.Y), LineCurve);
                        rowItems.Add(cv);
                        var sc = cv.Subcurves[0];
                        sc.FirstPart = LineStart; sc.CenterPartVariation = LineCenter; sc.LastPart = LineEnd;
                        sc.Look = "default"; sc.Stretch = 1; sc.Scale = 1;
                        sc.Seed = (uint)(park.OsmWay * 31 + rows);
                        cv.ColorVariant = (Nibble)1;
                        cv.UseLinearPath = true;
                        cv.Collision = true; cv.Shadows = true;
                        cv.ViewDistance = 200;
                        }
                        // Autos vorwärts eingeparkt: Front kurz vor der Grundlinie, Blick zum Rand
                        if (HookupsEnabled)
                            for (int k = 0; k < stalls; k++)
                            {
                                var front = p0 + f * (LineStartL + LineStallW * (k + 0.5f)) + n * LineFront;
                                cars++;
                                rowItems.Add(AddCar(map, front, -n, level.At(front), working && (cars * 5 + park.OsmWay) % VanEvery == 0 ? VanPool : CarPool, level.Grad));
                            }
                        undo[box] = ((st, side, doit) => PlaceRow(c + u * (side * (rl - RowLen(st)) / 2), u, n, roadAisle, label + " gekürzt", st, doit, tight, tightEdge, narrow, line),
                            (by, doit) => PlaceRow(c + by, u, n, roadAisle, label.EndsWith(" gerückt") ? label : label + " gerückt", stalls, doit, tight, tightEdge, narrow, line), () =>
                        {
                            foreach (var item in rowItems) map.Delete(item);
                            cars -= HookupsEnabled ? stalls : 0; rows--;
                            taken.Remove(box); placedRows.Remove((c, u, n, stalls)); own.Remove(narrow ? need : aisle); rowGround.Remove(ground); Yards.Flats.Remove(flatEntry);
                            Junctions.DepotZones.Remove(zone); Junctions.ParkRowZones.Remove(zone); Junctions.ParkRowItems.Remove(zone); undo.Remove(box);
                        }, narrow && line < 0, stalls);
                        return true;
                }
                // Halbe Breite der Gasse: Fehlt zwischen ihr und der nächsten etwas Platz für zwei Reihen Rücken an Rücken, werden beide schmaler
                // Liegen ihre Linien noch dichter beisammen, rücken die Reihen über sie hinaus zur Mitte hin weg, wenn auf der anderen Seite der Gasse
                // bis zur nächsten Reihe genug frei bleibt (AisleClear): In OSM liegt die Linie oft nicht mitten zwischen den Reihen
                float LaneFor(Vector2 at, Vector2 to, float half, Vector2 u, float rl)
                {
                    if (half != AisleHalf) return half;
                    float most = 2 * (AisleHalf + 0.55f + RowDepth) + RowGap / 2 + 0.05f, best = most;
                    // auch die Gassen, die als Einfahrt begannen und deren Rest nur noch Untergrund ist (CutLanes)
                    foreach (var (a, b) in aisleSegs.Concat(ns.Where(g => float.IsNaN(g.YA)).Select(g => (g.A, g.B))))
                    {
                        var e = b - a; float l = e.Length();
                        if (l < 1e-3f || MathF.Abs(Vector2.Dot(e, to)) > 0.1f * l) continue;
                        float k = Vector2.Dot(at - a, e) / (l * l), d = Vector2.Dot(a + e * k - at, to);
                        if (k is >= 0 and <= 1 && d > 2 * RowDepth) best = MathF.Min(best, d);
                    }
                    float lane = AisleHalf - (most - best) / 2;
                    if (lane >= AisleHalfLeast) return lane;
                    if (lane < AisleHalfOff) return half;
                    var open = new Yards.Box(at + to * (lane + 0.55f - AisleClear / 2), u, rl / 2, AisleClear / 2);
                    return taken.Any(o => open.Overlaps(o, 0)) || open.Corners().Any(q => !InRing(ring, q)) ? half : lane;
                }
                // zuerst Reihen beiderseits einer Zufahrt (service car_park_road) oder einer OSM-Fahrgasse
                // (service=parking_aisle, nur Asphalt): die Linie ist die Fahrgasse; entlang nach Bogenlänge, Reihe nur
                // wo die Linie auf Reihenlänge fast gerade ist
                void RowsAlong(List<Vector2> pts, Func<float, bool> onPark, float half, string id, int minK)
                {
                    var acc = new List<float> { 0 };
                    for (int k = 1; k < pts.Count; k++) acc.Add(acc[^1] + Vector2.Distance(pts[k - 1], pts[k]));
                    Vector2 At(float d)
                    {
                        for (int k = 1; k < pts.Count; k++)
                            if (acc[k] >= d) { float f = (d - acc[k - 1]) / Math.Max(1e-3f, acc[k] - acc[k - 1]); return pts[k - 1] + (pts[k] - pts[k - 1]) * f; }
                        return pts[^1];
                    }
                    float lenR = acc[^1];
                    // Reihe mit st Plätzen, linkes Ende bei s (Bogenlänge): prüfen oder setzen
                    bool Try(float side, float s0, int st, bool commit)
                    {
                        float rl = RowLen(st), t = s0 + rl / 2;
                        if (s0 < 0 || s0 + rl > lenR) return false;
                        if (!onPark(s0) || !onPark(s0 + rl)) return false;
                        var p0 = At(s0); var p1 = At(s0 + rl); var pm = At(t);
                        float chord = Vector2.Distance(p0, p1);
                        if (chord < rl * 0.97f) return false;
                        var uu = (p1 - p0) / chord;
                        var mid0 = (p0 + p1) / 2; var m = new Vector2(-uu.Y, uu.X);
                        float bulge = Vector2.Dot(pm - mid0, m) * side;
                        float lane = LaneFor(mid0, m * side, half, uu, rl);
                        var cc = mid0 + m * side * (Math.Max(0, bulge) + lane + 0.55f + RowDepth / 2);
                        if (!InRing(ring, cc)) return false;
                        var probe = new Yards.Box(cc, uu, rl / 2, RowDepth / 2);
                        if (aisleSegs.Any(sg => probe.Hits(sg.A, sg.B, MathF.Min(AisleHalf + 0.3f, lane < half ? lane + 0.5f : 99)))) return false;
                        // näher an der Linie, als eine Gasse breit ist: Sie zählt dann nicht als Fahrbahn, aber vor einer Einmündung bleibt der Platz frei
                        bool off = half == AisleHalf && lane < AisleHalfLeast;
                        if (off)
                        {
                            // steht die Reihe dahinter schon: genau Rücken an Rücken mit ihr, sonst klafften Lücken, wo die Linien nicht ganz parallel sind
                            var back = m * side; float push = float.NegativeInfinity; Vector2 along = uu;
                            foreach (var o in placedRows)
                            {
                                if (Vector2.Dot(o.N, back) < 0.998f || MathF.Abs(Vector2.Dot(o.C - cc, uu)) > (rl + RowLen(o.Stalls)) / 2) continue;
                                float d = RowDepth + RowGap / 2 + 0.02f - Vector2.Dot(o.C - cc, o.N);
                                if (MathF.Abs(d) < SlideGap && d > push) (push, along, back) = (d, Vector2.Dot(o.U, uu) < 0 ? -o.U : o.U, o.N);
                            }
                            if (push > float.NegativeInfinity) { cc -= back * push; uu = along; m = back * side; probe = new Yards.Box(cc, uu, rl / 2, RowDepth / 2); }
                            var open = new Yards.Box(cc - back * (RowDepth + AisleClear) / 2, uu, rl / 2, AisleClear / 2);
                            if (taken.Any(o => open.Overlaps(o, 0)) || nl.Any(q => probe.Contains(q, MouthClear))) return false;
                        }
                        return PlaceRow(cc, uu, -m * side, true, $"{id} s{side} n{st} t={t:0}", st, commit, narrow: off, line: off ? -LineInRow : NarrowLine);
                    }
                    // dicht gepackt: am ersten freien Platz so viele Plätze wie gehen (bis 5) als Reihe, die nächste
                    // Reihe direkt dahinter; ein einzelner Platz nur als Fortsetzung einer Reihe (Lücke füllen)
                    foreach (var side in new[] { 1f, -1f })
                    {
                        float lastEnd = float.NegativeInfinity;
                        for (float s0 = 0; s0 + RowLen(1) <= lenR; )
                        {
                            int k = 0;
                            for (int st = RowStalls; st >= 1; st--)
                                if (Try(side, s0, st, false)) { k = st; break; }
                            bool adj = s0 - lastEnd < 1.0f;
                            if (k >= minK || k >= 1 && adj)
                            {
                                Try(side, s0, k, true);
                                lastEnd = s0 + RowLen(k);
                                s0 = lastEnd + PackGap;
                            }
                            else s0 += 0.05f;
                        }
                    }
                }
                void RoadAndAisleRows(int minK)
                {
                // Zufahrten auf dem Platz: schmal gebaute (car_park_road) und einspurige Einbahnwege (Umfahrung des Platzes)
                static bool Loop(RunEntry? x) => x is { Highway: "service", Service: null, Oneway: true, Bridge: false, Tunnel: false };
                foreach (var rd in roads.Where(rr => rr.Runs.Any(x => x.Service is "car_park_road" or "parking_entry" || Loop(x))))
                {
                    var pts = rd.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList();
                    if (!Enumerable.Range(1, pts.Count - 1).Any(k => nearBox.Hits(pts[k - 1], pts[k], 0))) continue;      // Zufahrt eines anderen Platzes
                    var acc0 = new List<float> { 0 };
                    for (int k = 1; k < pts.Count; k++) acc0.Add(acc0[^1] + Vector2.Distance(pts[k - 1], pts[k]));
                    Vector2 At0(float d)
                    {
                        int k = 1; while (k < pts.Count - 1 && acc0[k] < d) k++;
                        return Vector2.Lerp(pts[k - 1], pts[k], Math.Clamp((d - acc0[k - 1]) / MathF.Max(1e-3f, acc0[k] - acc0[k - 1]), 0, 1));
                    }
                    RowsAlong(pts, d =>
                    {
                        int k = 1; while (k < pts.Count - 1 && acc0[k] < d) k++;
                        var run = rd.Runs.FirstOrDefault(x => x.From <= k - 1 && k - 1 < x.To);
                        return run?.Service == "car_park_road" || run?.Service == "parking_entry" && InRing(ring, At0(d)) || Loop(run);
                    }, rd.Runs.Any(Loop) ? OneWayHalf : ParkRoadHalf, $"Zufahrt {rd.Id}", minK);
                }
                if (AislesEnabled)
                {
                    // je gerades Stück einer Gasse (fast gleiche Richtung zusammengefasst), längste zuerst: die Reihen
                    // stehen so an den langen Seiten eines Gassenrings, Rücken an Rücken, nicht quer in den Ecken.
                    // Knoten, an denen eine andere Gasse anschließt, teilen ebenfalls (ein Stück je Seite eines Rings)
                    var joints = park.Aisles.SelectMany(al => new[] { al[0], al[^1] }).Select(q => new Vector2((float)q[0], (float)q[1])).ToList();
                    var pieces = Straight(park.Aisles.Select(al => al.Select(q => new Vector2((float)q[0], (float)q[1])).ToList()), joints);
                    float Len(List<Vector2> l) { float a = 0; for (int k = 1; k < l.Count; k++) a += Vector2.Distance(l[k - 1], l[k]); return a; }
                    int pi2 = 0;
                    foreach (var pc in pieces.OrderByDescending(Len))
                    {
                        RowsAlong(pc, _ => true, AisleHalf, $"Gasse {pi2++}", minK);
                        aislesUsed++;
                    }
                }
                }
                // Reihen an geraden Kanten. outward: Vor der Kante liegt außen eine sichtbare Fahrgasse, die Plätze öffnen sich zu ihr, sofern dahinter
                // noch eine Reihe Platz hat (Streifen von einer Reihe Tiefe füllen die übrigen Regeln); Rücken an Rücken dahinter gleich die Reihe
                // zur Gasse auf dem Platz. Sonst: nach innen über eine schmale Gasse
                void EdgeRows(bool outward, int least = FillStalls, bool swap = false)
                {
                    var besideLanes = !outward ? [] : roads.Where(rr => rr.Runs.All(x => x is { Highway: "service", Service: null, Role: MappingConfig.VisibleRole, Bridge: false, Tunnel: false }))
                        .SelectMany(rr => rr.Points.Zip(rr.Points.Skip(1), (p, q) => (A: new Vector2((float)p[0], (float)p[2]), B: new Vector2((float)q[0], (float)q[2]))))
                        .Where(g => nearBox.Hits(g.A, g.B, 0)).ToList();
                    if (outward && besideLanes.Count == 0) return;
                    for (int i = 0; i < ring.Length; i++) EdgeRow(i, outward ? besideLanes : null, least, swap, true);
                }
                // Reihen an der Kante i, zwischen from und to entlang der Kante; Anzahl der Plätze, die dazukommen
                int EdgeRow(int i, List<(Vector2 A, Vector2 B)>? besideLanes, int least, bool swap, bool commit, float from = 0, float to = float.MaxValue)
                {
                    bool outward = besideLanes is not null;
                    var a = ring[i]; var b = ring[(i + 1) % ring.Length]; float len = Vector2.Distance(a, b);
                    // kurze Kanten nur in einer Kurve des Rands (beide Nachbarn knicken weniger als 45° ab): ein, zwei Plätze je Kante, möglichst mittig
                    bool bend = false;
                    if (len < RowLen(FillStalls))
                    {
                        bend = !outward && len >= RowLen(1);
                        foreach (var (p, q) in new[] { (ring[(i + ring.Length - 1) % ring.Length], a), (b, ring[(i + 2) % ring.Length]) })
                            bend &= Vector2.Distance(p, q) > 0.1f && Vector2.Dot(Vector2.Normalize(q - p), (b - a) / len) > 0.7f;
                        if (!bend) return 0;
                    }
                    var u = (b - a) / len; var n = new Vector2(-u.Y, u.X);
                    if (!InRing(ring, (a + b) / 2 + n * 0.5f)) n = -n;
                    bool LaneAhead(Vector2 c, float rl) => aisleSegs.Concat(ns.Where(g => float.IsNaN(g.YA)).Select(g => (g.A, g.B))).Any(g => new Yards.Box(c + n * (RowDepth + NarrowAisle - LineInRow - 0.1f) / 2, u, rl / 2, (NarrowAisle + LineInRow + 0.1f) / 2).Hits(g.A, g.B, 0));
                    bool Put(float s0, int st, float off, bool set)
                    {
                        float rl = RowLen(st); var e = a + u * (s0 + rl / 2);
                        if (s0 + rl > len + 0.01f || s0 < from || s0 + rl > to) return false;
                        var c = e + n * (off + RowDepth / 2);
                        if (!outward) return LaneAhead(c, rl) && PlaceRow(c, u, n, false, $"schmal {i} n{st} s={s0:0.0}", st, set, tightEdge: PackEdge, narrow: true, line: -LineInRow);
                        // auf ganzer Länge liegt die Gasse daneben, auch an beiden Enden
                        foreach (float t in new[] { -rl / 2, 0, rl / 2 })
                            if (!InRing(ring, e + u * t * 0.9f + n * (2 * RowDepth + 1)) || !besideLanes!.Any(g =>
                                new Yards.Box(e + u * t - n * (ParkRoadHalf + OutsideLane) / 2, u, 0.5f, (ParkRoadHalf + OutsideLane) / 2).Hits(g.A, g.B, 0))) return false;
                        if (!PlaceRow(c, u, -n, true, $"außen {i} n{st} s={s0:0.0}", st, set)) return false;
                        if (set) pinned.Add(taken[^1]);
                        var back = c + n * (RowDepth + RowGap / 2 + 0.02f);
                        if (set && LaneAhead(back, rl)) PlaceRow(back, u, n, false, $"dahinter {i} n{st} s={s0:0.0}", st, tightEdge: PackEdge, narrow: true);
                        return true;
                    }
                    if (bend)
                    {
                        for (int st = 2; st >= 1; st--)
                        {
                            float free = len - RowLen(st);
                            for (float d = 0; d <= free / 2; d += 0.1f)
                                if (Put(free / 2 - d, st, 0.1f, commit) || Put(free / 2 + d, st, 0.1f, commit)) return st;
                        }
                        return 0;
                    }
                    int Pack(float off, bool set)
                    {
                        int sum = 0; float lastEnd = float.NegativeInfinity;
                        for (float s0 = MathF.Max(0, from); s0 + RowLen(1) <= MathF.Min(len, to); )
                        {
                            int k = 0;
                            for (int st = RowStalls; st >= 1; st--) if (Put(s0, st, off, false)) { k = st; break; }
                            if (k >= least || k >= 1 && s0 - lastEnd < 1f) { if (set) Put(s0, k, off, true); sum += k; lastEnd = s0 + RowLen(k); s0 = lastEnd + PackGap; }
                            else s0 += 0.1f;
                        }
                        return sum;
                    }
                    // Steht der letzte Platz einer Reihe gegenüber im Weg, weicht er, wenn dadurch am Rand mindestens SwapGain dazukommen
                    if (swap)
                    {
                        var strip = new Yards.Box((a + b) / 2 + n * (RowDepth + GapAisle / 2 + 0.1f), u, len / 2, GapAisle / 2);
                        foreach (var (row, x) in undo.Where(t => !t.Value.Edge && strip.Overlaps(t.Key, 0)).ToList())
                            foreach (float side in new[] { -1f, 1f })
                            {
                                int before = Pack(0.1f, false);
                                taken.Remove(row);
                                bool ok = x.Stalls == 1 || x.Shorter(x.Stalls - 1, side, false);
                                var shorter = new Yards.Box(row.C + row.U * (side * (RowLen(x.Stalls) - RowLen(Math.Max(1, x.Stalls - 1))) / 2), row.U, RowLen(Math.Max(1, x.Stalls - 1)) / 2, RowDepth / 2);
                                if (ok && x.Stalls > 1) taken.Add(shorter);
                                int after = ok ? Pack(0.1f, false) : 0;
                                if (ok && x.Stalls > 1) taken.Remove(shorter);
                                taken.Add(row);
                                if (after - before < SwapGain) continue;
                                x.Remove(); if (x.Stalls > 1) x.Shorter(x.Stalls - 1, side, true);
                                if (RowDebug) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} Tausch an Kante {i}: {after} statt {before} Plätze für einen");
                                break;
                            }
                    }
                    // eine gerade Linie je Kante: so weit hinein, wie es die meisten Plätze bringt
                    var (most, at) = (outward ? new[] { 0.1f, 0.35f, 0.6f, 0.85f } : [0.1f]).Select(o => (Pack(o, false), o)).MaxBy(t => (t.Item1, -t.o));
                    if (most > 0 && commit) Pack(at, true);
                    return most;
                }
                // Reihen bis in die Ecke verlängern: ein bis drei Plätze in derselben Linie, wo sie noch auf die Fläche passen.
                // corners: nur bis in eine Ecke, hinter der die Fläche endet
                void Extend(bool corners)
                {
                    foreach (var (c, u, n, stalls) in placedRows.ToList())
                        foreach (float side in new[] { -1f, 1f })
                            for (int st = 3; st >= 1; st--)
                            {
                                var e = c + u * (side * (RowLen(stalls) / 2 + RowGap / 2 + 0.02f + RowLen(st) / 2));
                                if (corners && InRing(ring, e + u * (side * (RowLen(st) / 2 + LineStallW / 2)))) continue;
                                if (!PlaceRow(e, u, n, false, $"verlängert n{st}", st, tightEdge: PackEdge, narrow: true)) continue;
                                corner.Add(new(e + n * (RowDepth / 2 + CornerExit / 2), u, RowLen(st) / 2, CornerExit / 2 - 0.05f));
                                break;
                            }
                }
                // Reihen an einem Weg neben dem Platz bis in die Ecke, in der er abbiegt: Dort liegt zwischen Reihe und Weg noch ein Stück Asphalt
                void AlongCorner()
                {
                    bool Paved(Vector2 q) => InRing(ring, q) || paved.Any(p => InRing(p, q));
                    foreach (var (c, u, n, stalls) in placedRows.ToList())
                        foreach (float side in new[] { -1f, 1f })
                        {
                            var at = c; int have = stalls;
                            for (int round = 0; round < 3; round++)
                            {
                                int got = 0;
                                for (int st = 3; st >= 1 && got == 0; st--)
                                {
                                    var e = at + u * (side * (RowLen(have) / 2 + RowGap / 2 + 0.02f + RowLen(st) / 2));
                                    var exit = new Yards.Box(e + n * (RowDepth / 2 + RoadAisle / 2), u, RowLen(st) / 2 - 0.05f, RoadAisle / 2);
                                    if (InRing(ring, exit.C) || taken.Any(o => exit.Overlaps(o, 0)) || nb.Any(o => exit.Overlaps(o, 0)) || !exit.Corners(-0.5f).All(Paved)
                                        || !ns.Any(g => g.Minor && g.Half > 1 && !g.Elevated && exit.Near(g.A, g.B, CornerReach))) continue;
                                    if (!PlaceRow(e, u, n, true, $"Ecke n{st}", st, tightEdge: PackEdge, narrow: true)) continue;
                                    corner.Add(exit); pinned.Add(taken[^1]); at = e; got = st;
                                }
                                if (got == 0) break;
                                have = got;
                            }
                        }
                }
                // Lücke, in der knapp ein Platz fehlt: Die Reihen daneben rücken auf ihrer Linie zusammen (samt denen dahinter), wenn dadurch Plätze dazukommen
                void CloseUp()
                {
                    // was jede Reihe rücken muss, damit row um d in Richtung dir rückt; null, wenn etwas im Weg steht
                    List<(Yards.Box Row, Vector2 By)>? Chain(Yards.Box row, Vector2 dir, float d)
                    {
                        var chain = new List<(Yards.Box Row, Vector2 By)> { (row, dir * d) };
                        for (int k = 0; k < chain.Count; k++)
                        {
                            var (at, by) = chain[k]; var moved = at with { C = at.C + by }; float far = by.Length();
                            foreach (var o in taken.Where(o => chain.All(x => x.Row != o) && moved.Overlaps(o, RowGap / 2)).ToList())
                            {
                                float same = Vector2.Dot(o.U, dir); if (!undo.ContainsKey(o) || pinned.Contains(o) || MathF.Abs(same) < 0.99f) return null;
                                float push = Vector2.Dot(moved.C - o.C, dir) + moved.HL + o.HL + PackGap;
                                if (push <= 0 || push > far + PackGap || Vector2.Dot(o.C - at.C, dir) < at.HL) return null;      // steht daneben, nicht dahinter
                                chain.Add((o, o.U * (same > 0 ? push : -push)));
                            }
                        }
                        bool ok = true; foreach (var (x, _) in chain) taken.Remove(x);
                        int have = taken.Count;
                        foreach (var (x, by) in chain) { if (!undo[x].Move(by, false)) { ok = false; break; } taken.Add(x with { C = x.C + by }); }
                        taken.RemoveRange(have, taken.Count - have); taken.AddRange(chain.Select(x => x.Row));
                        return ok ? chain : null;
                    }
                    int Count(List<(Yards.Box Row, Vector2 By)> moved, Func<bool, List<(Yards.Box Row, Vector2 By)>, int> fill)
                    {
                        foreach (var (x, _) in moved) taken.Remove(x);
                        int have = taken.Count; taken.AddRange(moved.Select(x => x.Row with { C = x.Row.C + x.By }));
                        int n = fill(false, moved); taken.RemoveRange(have, taken.Count - have); taken.AddRange(moved.Select(x => x.Row));
                        return n;
                    }
                    // neue Plätze in der Linie der Reihe, an ihrem Ende in Richtung toward. wide: an derselben Fahrgasse und mit vollem Abstand zu allen Gassen
                    Func<bool, List<(Yards.Box Row, Vector2 By)>, int> InLine(Yards.Box row, Vector2 toward, bool wide = false) => (set, moved) =>
                    {
                        var n = placedRows.First(p => p.C == row.C + (set ? moved.FirstOrDefault(x => x.Row == row).By : default)).N;
                        var from = row.C + moved.FirstOrDefault(x => x.Row == row).By + toward * (row.HL + RowGap / 2 + 0.02f);
                        for (int st = RowStalls; st >= 1; st--)
                        {
                            var e = from + toward * (RowLen(st) / 2);
                            if (wide)
                            {
                                bool Lane(float t) => aisleSegs.Any(g => new Yards.Box(e + row.U * t + n * (RowDepth / 2 + AisleHalf), row.U, 0.2f, AisleHalf).Hits(g.A, g.B, 0));
                                if (!Lane(-RowLen(st) / 2) || !Lane(RowLen(st) / 2) || !PlaceRow(e, row.U, n, true, $"Lücke n{st}", st, set)) continue;
                                return st;
                            }
                            if (!PlaceRow(e, row.U, n, false, $"Lücke n{st}", st, set, tightEdge: PackEdge, narrow: true)) continue;
                            if (set) corner.Add(new(e + n * (RowDepth / 2 + CornerExit / 2), row.U, RowLen(st) / 2, CornerExit / 2 - 0.05f));
                            return st;
                        }
                        return 0;
                    };
                    bool Open(List<(Yards.Box Row, Vector2 Dir)> beside, Func<bool, List<(Yards.Box Row, Vector2 By)>, int>[] fills, string where)
                    {
                        beside = [.. beside.Where(x => undo.ContainsKey(x.Row) && !pinned.Contains(x.Row))]; if (beside.Count == 0) return false;
                        int now = fills.Max(f => Count([], f));
                        // wie weit jede höchstens rücken kann
                        var most = beside.Select(x => { float d = 0; while (d + SlideStep <= SlideMost && Chain(x.Row, x.Dir, d + SlideStep) is not null) d += SlideStep; return d; }).ToArray();
                        foreach (var set in beside.Count == 2 ? new[] { new[] { 0 }, [1], [0, 1] } : [[0]])
                        {
                            var by = set.Select(k => most[k]).ToArray(); if (by.Any(d => d == 0)) continue;
                            List<(Yards.Box Row, Vector2 By)> All() => [.. set.SelectMany((k, j) => by[j] == 0 ? [] : Chain(beside[k].Row, beside[k].Dir, by[j])!).DistinctBy(x => x.Row)];
                            var all = All(); var (best, fill) = fills.Select(f => (N: Count(all, f), F: f)).MaxBy(x => x.N); if (best <= now) continue;
                            // nur so weit wie nötig
                            for (int j = 0; j < by.Length; j++)
                                for (float full = by[j], d = 0; d < full; d += SlideStep) { by[j] = d; if (Count(All(), fill) >= best) break; by[j] = full; }
                            var go = All().Select(x => (x.Row, x.By, How: undo[x.Row], Exit: corner.Where(o => MathF.Abs(o.HL - x.Row.HL) < 0.1f && MathF.Abs(x.Row.Local(o.C).X) < 0.1f && MathF.Abs(x.Row.Local(o.C).Y) < RowDepth + CornerExit).ToList())).ToList();
                            foreach (var x in go) x.How.Remove();
                            foreach (var x in go) { x.How.Move(x.By, true); foreach (var e in x.Exit) { corner.Remove(e); corner.Add(e with { C = e.C + x.By }); } }
                            int got = fill(true, [.. go.Select(x => (x.Row, x.By))]);
                            if (RowDebug) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} zusammengerückt {where}: {got} Plätze mehr, {string.Join(", ", go.Select(x => $"({x.Row.C.X:0}, {x.Row.C.Y:0}) um {x.By.Length():0.0} m"))}");
                            return true;
                        }
                        if (now == 0) return false;
                        // Platz ist auch ohne Rücken, nur war ein einzelner den Regeln davor zu wenig: Er schließt an eine Reihe an
                        int all0 = taken.Count; fills.MaxBy(f => Count([], f))!(true, []);
                        foreach (var x in taken.Skip(all0).Where(x => undo[x].Stalls < MinStalls && !taken.Any(o => o != x && x.Overlaps(o, SlideGap))).ToList()) undo[x].Remove();
                        if (RowDebug && taken.Count > all0) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} angeschlossen {where}: {string.Join(", ", taken.Skip(all0).Select(x => $"{undo[x].Stalls} bei ({x.C.X:0}, {x.C.Y:0})"))}");
                        return taken.Count > all0;
                    }
                    static Vector2 Along(Yards.Box row, Vector2 dir) => Vector2.Dot(row.U, dir) < 0 ? -row.U : row.U;
                    // Kanten: zwischen zwei Reihen (oder bis zur Ecke) klafft eine Lücke
                    for (int i = 0; i < ring.Length; i++)
                    {
                        var a = ring[i]; var b = ring[(i + 1) % ring.Length]; float len = Vector2.Distance(a, b); if (len < RowLen(1)) continue;
                        var u = (b - a) / len; var n = new Vector2(-u.Y, u.X); if (!InRing(ring, (a + b) / 2 + n * 0.5f)) n = -n;
                        var strip = new Yards.Box((a + b) / 2 + n * (0.1f + RowDepth / 2), u, len / 2, RowDepth / 2 - 0.2f);
                        for (int round = 0; round < 4; round++)
                        {
                            var at = taken.Where(o => strip.Overlaps(o, 0)).Select(o => (Row: o, Lo: o.Corners().Min(q => Vector2.Dot(q - a, u)), Hi: o.Corners().Max(q => Vector2.Dot(q - a, u)))).OrderBy(x => x.Lo).ToList();
                            bool any = false; float end = 0; Yards.Box? last = null;
                            for (int k = 0; k <= at.Count && !any; k++)
                            {
                                float lo = end, hi = k < at.Count ? at[k].Lo : len;
                                if (hi - lo >= SlideGap)
                                {
                                    var beside = new List<(Yards.Box Row, Vector2 Dir)>();
                                    // Reihe an der Nachbarkante um die Ecke: weicht von dieser Kante weg nach innen
                                    Vector2 Away(Yards.Box o, Vector2 dir) => Along(o, MathF.Abs(Vector2.Dot(o.U, u)) > 0.5f ? dir : n);
                                    if (last is { } l) beside.Add((l, Away(l, -u))); if (k < at.Count) beside.Add((at[k].Row, Away(at[k].Row, u)));
                                    // am liebsten in der Linie der Reihen daneben, sonst an der Kante
                                    any = Open(beside, [.. beside.Where(x => undo.ContainsKey(x.Row) && !pinned.Contains(x.Row) && MathF.Abs(Vector2.Dot(x.Row.U, u)) > 0.98f).Select(x => InLine(x.Row, -x.Dir)),
                                        (set, _) => EdgeRow(i, null, 1, false, set, lo - RowDepth / 2, hi + RowDepth / 2)], $"an Kante {i}");
                                }
                                if (k < at.Count && at[k].Hi > end) (end, last) = (at[k].Hi, at[k].Row);
                            }
                            if (!any) break;
                        }
                    }
                    // übrige Reihen: am Ende fehlt in ihrer Linie nur ein Stück für den nächsten Platz
                    foreach (var row in undo.Keys.Where(k => !pinned.Contains(k)).ToList())
                        foreach (float side in new[] { -1f, 1f })
                            for (int round = 0; round < 2 && undo.ContainsKey(row); round++)
                            {
                                var toward = row.U * side; var beyond = new Yards.Box(row.C + toward * (row.HL + (RowLen(1) + RowGap) / 2), row.U, (RowLen(1) + RowGap) / 2, RowDepth / 2 - 0.2f);
                                var next = taken.Where(o => o != row && beyond.Overlaps(o, 0)).ToList();
                                var beside = new List<(Yards.Box Row, Vector2 Dir)> { (row, -toward) };
                                if (next.Count == 1 && MathF.Abs(Vector2.Dot(next[0].U, toward)) > 0.98f) beside.Add((next[0], Along(next[0], toward)));
                                float free = next.Count == 0 ? RowLen(1) : next.Min(o => o.Corners().Min(q => Vector2.Dot(q - row.C, toward))) - row.HL;
                                if (free < SlideGap || !Open(beside, [InLine(row, toward, true)], "in der Linie")) break;
                            }
                }
                // Kurze Reihe an einer Kante, hinter der ein Fußweg schräg wegläuft: am Fußweg ausgerichtet passen in dieselbe Lücke oft mehr Plätze
                void FootRows()
                {
                    var foot = ns.Where(g => g.Minor && !g.Elevated && g.Half <= FootwayRowHalf && Vector2.Distance(g.A, g.B) > 0.1f).ToList(); if (foot.Count == 0) return;
                    foreach (var (row, old) in undo.Where(t => t.Value.Edge && t.Value.Stalls <= FillStalls).ToList())
                    {
                        if (!undo.ContainsKey(row)) continue;
                        // Fußweg hinter der Reihe (V zeigt irgendwohin: die Seite, auf der er liegt), als Gerade über die ganze Lücke
                        var by = foot.Where(g => MathF.Abs(Vector2.Dot(Vector2.Normalize(g.B - g.A), row.U)) > 0.9f && row.Distance((g.A + g.B) / 2) < FootBehind).ToList(); if (by.Count == 0) continue;
                        var at = by.Select(g => (g.A + g.B) / 2).MinBy(q => Vector2.Distance(q, row.C)); var n = Vector2.Dot(row.C - at, row.V) > 0 ? row.V : -row.V;
                        var span = by.SelectMany(g => new[] { g.A, g.B }).Concat(foot.SelectMany(g => new[] { g.A, g.B }).Where(q => row.Distance(q) < FootSpan)).Where(q => Vector2.Dot(row.C - q, n) > RowDepth / 2).OrderBy(q => Vector2.Dot(q - at, row.U)).ToList();
                        if (span.Count < 2) continue;
                        var a = span[0]; float len = Vector2.Distance(a, span[^1]); if (len < RowLen(2)) continue;
                        var u = (span[^1] - a) / len; var m = new Vector2(-u.Y, u.X); if (Vector2.Dot(m, n) < 0) m = -m;
                        float bow = span.Max(q => Vector2.Dot(q - a, m)); if (bow > FootBow) continue;
                        bool Put(float s0, int st, bool commit)
                        {
                            float rl = RowLen(st); if (s0 + rl > len) return false;
                            var c = a + u * (s0 + rl / 2) + m * (bow + FootHalf + FootEdge + RowDepth / 2);
                            // wie die Reihen am Rand: nur an einer Fahrgasse
                            var ahead = new Yards.Box(c + m * ((RowDepth + NarrowAisle) / 2 - LineInRow / 2), u, rl / 2, (NarrowAisle + LineInRow) / 2);
                            return (aisleSegs.Any(g => ahead.Hits(g.A, g.B, 0)) || ns.Any(g => float.IsNaN(g.YA) && ahead.Hits(g.A, g.B, 0)))
                                && PlaceRow(c, u, m, false, $"Fußweg n{st} s={s0:0.0}", st, commit, tightEdge: PackEdge, narrow: true, line: -LineInRow);
                        }
                        int Pack(bool commit)
                        {
                            int sum = 0;
                            for (float s0 = 0; s0 + RowLen(1) <= len; )
                            {
                                int k = 0; for (int st = RowStalls; st >= 1 && k == 0; st--) if (Put(s0, st, false)) k = st;
                                if (k == 0) { s0 += 0.1f; continue; }
                                if (commit) Put(s0, k, true);
                                sum += k; s0 += RowLen(k) + PackGap;
                            }
                            return sum;
                        }
                        int had = old.Stalls; float before = narrowNow; float deep = FootHalf + RowDepth;
                        footStrip = new Yards.Box(a + u * (len / 2) + m * (bow + FootHalf + (deep - FootHalf) / 2), u, len / 2, (deep - FootHalf) / 2);
                        taken.Remove(row); narrowNow = FootAisle; int fits = Pack(false); taken.Add(row);
                        if (RowDebug) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} Fußweg bei ({row.C.X:0}, {row.C.Y:0}): {fits} statt {had}, Länge {len:0.0}, Bogen {bow:0.00}");
                        if (fits >= had + FootGain) { old.Remove(); int got = Pack(true); if (RowDebug) Console.Error.WriteLine($"ROWDBG w{park.OsmWay} am Fußweg: {got} statt {had} Plätze bei ({row.C.X:0}, {row.C.Y:0})"); }
                        footStrip = null; narrowNow = before;
                    }
                }
                // Schmaler Streifen an einer Straße, in den eine Kreuzung hineinragt: Die Reihen rücken nach hinten ins Gras, der Asphalt wächst mit
                void BackRows()
                {
                    mouthNow = BackMouth;
                    for (int i = 0; i < ring.Length; i++)
                    {
                        var a = ring[i]; var b = ring[(i + 1) % ring.Length]; float len = Vector2.Distance(a, b); if (len < RowLen(MinStalls)) continue;
                        var u = (b - a) / len; var n = new Vector2(-u.Y, u.X); if (!InRing(ring, (a + b) / 2 + n * 0.5f)) n = -n;
                        footStrip = new Yards.Box((a + b) / 2 - n * (BackMost / 2), u, len / 2, BackMost / 2 + 0.05f);
                        bool Put(float s0, int st, float off, bool commit)
                        {
                            float rl = RowLen(st); if (s0 + rl > len) return false;
                            var c = a + u * (s0 + rl / 2) + n * (RowDepth / 2 - off);
                            // davor fährt jemand: Spur einer Kreuzung oder Zufahrt über die ganze Länge
                            foreach (float t in new[] { -rl / 2, 0, rl / 2 })
                            {
                                var ahead = new Yards.Box(c + u * t + n * (RowDepth + NarrowAisle) / 2, u, 1.5f, NarrowAisle / 2);
                                if (!nl.Any(q => ahead.Contains(q)) && !ns.Any(g => g.Minor && g.Half > 1 && !g.Elevated && ahead.Hits(g.A, g.B, 0))) return false;
                            }
                            // kein Fußweg vor den Plätzen und keine Böschung unter oder hinter ihnen
                            var front = new Yards.Box(c + n * (RowDepth + NarrowAisle) / 2, u, rl / 2, NarrowAisle / 2);
                            if (ns.Any(g => g.Minor && g.Half <= FootwayRowHalf && front.Hits(g.A, g.B, 0))) return false;
                            for (float t = -rl / 2; t <= rl / 2 + 0.01f; t += rl / 4)
                                for (float d = -RowDepth / 2 - BackFlat; d <= RowDepth / 2; d += 1)
                                    if (c + u * t + n * d is var q && MathF.Abs(grid.HeightAt(q.X, q.Y) - level.At(q)) is var h && !(h <= BackEarth)) return false;
                            return PlaceRow(c, u, n, false, $"hinten {i} n{st} s={s0:0.0} um {off:0.00}", st, commit, tightEdge: PackEdge, narrow: true, line: -LineInRow);
                        }
                        for (float s0 = 0; s0 + RowLen(1) <= len; )
                        {
                            int k = 0; float at = 0;
                            for (int st = RowStalls; st >= 1 && k == 0; st--) for (float off = 0; off <= BackMost + 0.01f && k == 0; off += 0.25f) if (Put(s0, st, off, false)) (k, at) = (st, off);
                            if (k == 0) { s0 += 0.1f; continue; }
                            Put(s0, k, at, true); s0 += RowLen(k) + PackGap;
                        }
                        footStrip = null;
                    }
                    mouthNow = MouthClear;
                }
                if (park.Company == 0) EdgeRows(true);
                // Gerade Außenkante mit schmaler Zufahrt davor: durchgehend an der Kante packen. Reihen, die der Straße
                // folgen, klaffen an der Außenseite ihrer Knicke auseinander.
                {
                    float ar = 0;
                    for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) ar += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
                    for (int i = 0; i < ring.Length; i++)
                    {
                        var a = ring[i]; var b = ring[(i + 1) % ring.Length];
                        float len = Vector2.Distance(a, b);
                        if (len < RowL) continue;
                        // Fußweg an der Kante: dort bestimmt er die Lage, die Reihen folgen besser der Zufahrt
                        var strip = new Yards.Box((a + b) / 2, (b - a) / len, len / 2, 2f);
                        if (ns.Any(g => g.Minor && g.Half <= FootwayRowHalf && strip.Hits(g.A, g.B, 0))) continue;
                        var u = (b - a) / len;
                        var n = ar > 0 ? new Vector2(-u.Y, u.X) : new Vector2(u.Y, -u.X);
                        if (!InRing(ring, (a + b) / 2 + n * 3)) n = -n;
                        float lastOff = EdgeOffsets[0];     // Lage der vorigen Reihe zuerst: eine gerade Linie
                        bool Put(float s0, int st, bool commit)
                        {
                            float rl = RowLen(st);
                            if (s0 + rl > len + 0.2f) return false;
                            foreach (float off in EdgeOffsets.OrderBy(o => MathF.Abs(o - lastOff)))
                                if (PlaceRow(a + u * (s0 + rl / 2) + n * (off + RowDepth / 2), u, n, false, $"Kante {i} n{st} s={s0:0.0}", st, commit, tight: true, tightEdge: PackEdge)) { if (commit) lastOff = off; return true; }
                            return false;
                        }
                        float lastEnd = float.NegativeInfinity;
                        for (float s0 = 0; s0 + RowLen(1) <= len + 0.2f; )
                        {
                            int k = 0;
                            for (int st = RowStalls; st >= 1; st--) if (Put(s0, st, false)) { k = st; break; }
                            if (k >= 3 || k >= 1 && s0 - lastEnd < 1f) { Put(s0, k, true); lastEnd = s0 + RowLen(k); s0 = lastEnd + PackGap; }
                            else s0 += 0.05f;
                        }
                    }
                }
                AlongCorner();
                RoadAndAisleRows(3);   // kurze 2er-Reihen erst nach den Randreihen, sonst verdrängen sie längere
                float area2 = 0;
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) area2 += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
                for (int i = 0; i + 1 < ring.Length; i++)
                {
                    var a = ring[i]; var b = ring[i + 1];
                    float len = Vector2.Distance(a, b);
                    if (len < RowLen(MinStalls) + 2 * EdgeClear) continue;
                    var u = (b - a) / len;
                    var n = area2 > 0 ? new Vector2(-u.Y, u.X) : new Vector2(u.Y, -u.X);   // nach innen
                    if (!InRing(ring, (a + b) / 2 + n * 3)) n = -n;
                    // fünf Plätze, wo sie passen; danach kürzere Reihen in die Lücken
                    for (int st = RowStalls; st >= MinStalls; st--)
                    {
                        float rl = RowLen(st);
                        for (float t = EdgeClear + rl / 2; t + rl / 2 + EdgeClear <= len; t += 0.25f)
                        {
                            float depth = RowDepth;
                            var c = a + u * t + n * (EdgeClear + 0.1f + depth / 2);
                            // sonst dicht an der Kante, wenn eine schmale Zufahrt davor liegt
                            if (!PlaceRow(c, u, n, false, $"e{i} n{st} t={t:0}", st)
                                && !PlaceRow(c - n * EdgeClear, u, n, false, $"e{i} n{st} t={t:0} dicht", st, tight: true)) continue;
                            t += rl + RowGap - 0.25f;
                        }
                    }
                }
                RoadAndAisleRows(MinStalls);
                // erst die Ecken, dann die Ränder, zuletzt die übrigen Enden: Sonst verstellt ein einzelner Platz mitten auf der Fläche den Rand
                Extend(true);
                EdgeRows(false);
                for (int pass = 0; pass < 2; pass++)
                {
                    narrowNow = GapAisle;     // Lücken am Rand zwischen schon gesetzten Reihen, vor dem Verlängern über den Knick zur nächsten Kante hinaus
                    EdgeRows(false, MinStalls, true);
                    narrowNow = NarrowAisle;
                    Extend(false);
                }
                FootRows();
                if (SlideEnabled) { narrowNow = GapAisle; CloseUp(); narrowNow = NarrowAisle; }
                if (park.Company == 0 && 2 * lotArea / ring.Select((q, i) => Vector2.Distance(q, ring[(i + 1) % ring.Length])).Sum() <= BackWidth) BackRows();
                // freies Inneres: Doppelreihen mit Fahrgassen dazwischen, längs oder quer zur Fläche, in der Lage mit den meisten Plätzen
                if (lotArea >= FillArea)
                {
                    kept.AddRange(own);
                    List<(Vector2 C, Vector2 U, Vector2 N, int Stalls)> fill = [];
                    int most = 0; float period = 2 * RowDepth + RowGap + Aisle;
                    foreach (var u in new[] { axis, new Vector2(-axis.Y, axis.X) })
                        for (float ov = 0; ov < period; ov += 1.5f)
                        {
                            var v = new Vector2(-u.Y, u.X);
                            var got = new List<(Vector2, Vector2, Vector2, int)>();
                            int t0 = taken.Count, k0 = kept.Count, sum = 0;
                            for (float c = -diag + ov; c <= diag; c += period)
                                foreach (float side in new[] { -1f, 1f })
                                    for (float a = -diag; a <= diag; )
                                    {
                                        int st = 0;
                                        for (int s = RowStalls; s >= FillStalls && st == 0; s--)
                                        {
                                            var rc = mid + u * (a + RowLen(s) / 2) + v * (c + side * (Aisle + RowDepth) / 2);
                                            if (!InRing(ring, rc) || !PlaceRow(rc, u, -v * side, false, "", s, false)) continue;
                                            st = s; got.Add((rc, u, -v * side, s)); sum += s;
                                            taken.Add(new(rc, u, RowLen(s) / 2, RowDepth / 2)); kept.Add(new(rc - v * (side * (RowDepth + Aisle) / 2), u, RowLen(s) / 2, Aisle / 2));
                                            a += RowLen(s) + RowGap;
                                        }
                                        if (st == 0) a += 1.5f;
                                    }
                            taken.RemoveRange(t0, taken.Count - t0); kept.RemoveRange(k0, kept.Count - k0);
                            if (sum > most) { most = sum; fill = got; }
                        }
                    foreach (var (c, u, n, st) in fill) PlaceRow(c, u, n, false, "innen", st);
                }
                // schmaler Streifen neben der Straße, zu flach für Querreihen: Autos längs hintereinander, am Umriss entlang auch um flache Knicke
                if (rows == 0 && best.Count == 0 && HookupsEnabled && (Kerbs.ContainsKey(park.OsmWay) || MeanWidth(ring) <= KerbWidth))
                {
                    var along = new float[ring.Length + 1]; for (int i = 0; i < ring.Length; i++) along[i + 1] = along[i] + Vector2.Distance(ring[i], ring[(i + 1) % ring.Length]);
                    Vector2 Rim(float s)
                    {
                        s = (s + along[^1]) % along[^1]; int i = 0; while (i + 1 < ring.Length && along[i + 1] <= s) i++;
                        return Vector2.Lerp(ring[i], ring[(i + 1) % ring.Length], (s - along[i]) / MathF.Max(along[i + 1] - along[i], 1e-3f));
                    }
                    for (float t = 0; t < along[^1]; )
                    {
                        Vector2 a = Rim(t - KerbCarL / 2), b = Rim(t + KerbCarL / 2), u = b - a; if (u.Length() < KerbCarL - 0.1f) { t += 0.5f; continue; }      // Ecke
                        u = Vector2.Normalize(u); var n = area2 > 0 ? new Vector2(-u.Y, u.X) : new Vector2(u.Y, -u.X);
                        // Mitte zwischen dieser und der gegenüberliegenden Kante
                        var e = (a + b) / 2; float wide = 0.3f + RayToRing(ring, e + n * 0.3f, n);
                        var box = new Yards.Box(e + n * (MathF.Min(wide, KerbWidth) / 2), u, KerbCarL / 2, KerbCarW / 2);
                        // auf der Höhe der Straße daneben; die Ebene durch den ganzen Streifen läge an einem Knick im Gefälle darunter oder darüber
                        var flat = KerbFlat(park.OsmWay, box);
                        if (wide > KerbWidth + 1 || !InRing(ring, box.C) || taken.Any(o => box.Overlaps(o, 0.5f)) || !Free(box, -KerbOver, kerb: true)
                            || (flat is { } on ? !(MathF.Abs(grid.HeightAt(box.C.X, box.C.Y) - on.At(box.C)) <= MaxEarth) : !Ground(box))) { t += 0.5f; continue; }
                        var floor = flat ?? new(box, level.At(box.C), level.Grad);
                        taken.Add(box); t += KerbSlot;
                        // in Fahrtrichtung der Straße daneben: Sie liegt links vom Auto
                        var road = ns.Where(s => !s.Elevated && s.Half > 1 && Vector2.Distance(s.A, s.B) > 0.1f).Select(s => { var d = s.B - s.A; var q = s.A + d * Math.Clamp(Vector2.Dot(box.C - s.A, d) / d.LengthSquared(), 0, 1); return q - box.C; })
                            .Where(d => MathF.Abs(Vector2.Dot(d, u)) < 0.5f * d.Length()).DefaultIfEmpty(Vector2.Zero).MinBy(d => d.LengthSquared());
                        var ahead = Vector2.Dot(road, new(u.Y, -u.X)) < 0 ? -u : u;
                        List<Vector2> zone = [.. box.Corners()];
                        Junctions.DepotZones.Add(zone); Junctions.ParkRowZones.Add(zone);
                        var front = box.C + ahead * (KerbCarL / 2);
                        Junctions.ParkRowItems[zone] = [AddCar(map, front, ahead, floor.At(front), CarPool, floor.Grad)];
                        Yards.Flats.Add(floor);
                        kerbs++; cars++;
                    }
                }
            }
            foreach (var (la, lb) in FlatLanes)      // Gasse in Fortsetzung einer gekürzten Einfahrt eben
                if (InRing(ring, (la + lb) / 2))
                {
                    float ll = Vector2.Distance(la, lb); var lu = (lb - la) / ll;
                    Yards.Flats.Add(new(new Yards.Box((la + lb) / 2, lu, ll / 2, LaneFlatHalf), level.At((la + lb) / 2), level.Grad));
                }
            var shape = ParkEdges.Grow(pave, rowGround.Where(g => !footGround.Contains(g)),
                ns.Where(s => s.Minor && !s.Elevated && s.Half > 1).Select(s => (s.A, s.B, MathF.Min(s.Half, ParkRoadHalf))));
            foreach (var g in footGround.Where(rowGround.Contains)) shape = ParkEdges.Attach(shape, g);
            ground.Outer = [.. shape.Append(shape[0]).Select(p => new double[] { p.X, p.Y })];
            ParkEdges.Shapes.Add(shape);
            TerrainFill.FineAreas.Add(shape);
            notes.Add(string.Create(inv, $"w{park.OsmWay} ({kind[8..]}{(park.Surface is null ? ", ohne surface" : "")}): {best.Count} Blöcke à 32 Plätze, {rows} Reihen bis {RowStalls} Plätze, {trucks.Count} Lkw, {kerbs} Autos längs, {(level.Grad == Vector2.Zero ? "eben" : "mit Gefälle")} auf {level.Level:0.0} m"));
            totalRows += rows;
        }
        if (walked > 0) warnings.Add($"Info: {walked} Parkplätze am Gehweg der Straße daneben abgeschnitten");
        if (parks > 0)
            warnings.Add($"Info: Parkplätze auf Firmenflächen oder mit eigener Einfahrt: {parks} mit Untergrund, {total} Stellplatz-Blöcke (parked cars 02 empty), {totalRows} Randreihen (at parking lines), {cars} Stellplätze mit geparkten Autos je nach Tageszeit ({CarPool}, Kontext {ContextRule}) – " + string.Join("; ", notes));
        return total;
    }
}
