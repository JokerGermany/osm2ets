// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Flächiges Gelände zwischen den Straßen: Terrain-Items (Geländestreifen ohne
/// Fahrbahn) in West-Ost-Reihen. Höhe entlang der Reihe aus dem Geländeraster des
/// Zwischenformats; quer dazu ist jeder Streifen eben (ETS2-Profil), deshalb können
/// zwischen zwei Reihen am Hang kleine Stufen entstehen (bei 40 m Abstand und 4 %
/// Gefälle etwa 0,8 m).
/// Wo Straßen, ihre Geländestreifen oder Prefabs liegen, bleibt das Feld frei.
/// </summary>
public static class TerrainFill
{
    /// <summary>Stücke kürzer als ihre Schrittweite, auf feinere Schritte gesetzt.</summary>
    public static int ShortPieces;
    public const float RowSpacing = 40f;   // Abstand der Reihen (m)
    /// <summary>So weit neben der Fahrbahn bleibt das Füllgelände weg (Rest überlappt das Straßengelände).</summary>
    public const float MaskTerrain = 2f;
    /// <summary>So weit reicht das Füllgelände unter das Straßengelände (m).</summary>
    public const float FillOverlap = 8f;
    public static bool FillUnderRoads = Environment.GetEnvironmentVariable("OSM2ETS_FILL_MASKROADS") is null;
    /// <summary>Höhenstaffel: Straße &gt; Straßengelände (−5 cm) &gt; Füllgelände (−15 cm), kein Flimmern bei Überlappung.</summary>
    public const float RoadTerrainDrop = 0.05f;
    public static float FillDrop = EnvF("OSM2ETS_FILL_DROP", 0.15f);
    public static float NearFlat = EnvF("OSM2ETS_RT_FLAT", 3f), NearBlend = EnvF("OSM2ETS_RT_BLEND", 10f);
    /// <summary>Schmale Seiten mit gestauchtem Verlauf (aus: OSM2ETS_RT_NOCOMPRESS).</summary>
    public static bool CompressNarrow = Environment.GetEnvironmentVariable("OSM2ETS_RT_NOCOMPRESS") is null;
    /// <summary>Größte mittlere Neigung des Straßengeländes ab dem flachen Streifen (0 = aus).</summary>
    public static float MaxSlope = EnvF("OSM2ETS_RT_MAXSLOPE", 1.0f);
    public static int SlopeLimited;
    /// <summary>In Zwickeln (andere Straße näher als GoreDist): kurzer Übergang.</summary>
    public static float GoreFlat = 1.5f, GoreBlend = 2.5f, GoreDist = 14f, GoreFull = 8f;
    /// <summary>Nur bei kleinem Höhenunterschied Raster–Fahrbahn (Zwickel auf einer Ebene);
    /// sonst (Damm, Einschnitt, Brückenrampe) entstünde eine Kante.</summary>
    public static float GoreMaxDh = 1.0f;
    /// <summary>Zwischen zwei Straßen: Gelände als gerade Rampe von der eigenen zur fremden Fahrbahnhöhe,
    /// wenn sich beide höchstens so viel unterscheiden (sonst Raster). Aus: OSM2ETS_RT_NOGAP.</summary>
    public static float GapMaxDh = EnvF("OSM2ETS_GAP_MAXDH", 3f);
    /// <summary>Bis zu diesem Höhenunterschied (m) läuft Straßengelände zu einem tieferen Anschluss-Prefab hinunter; darüber liegt eher eine Brücke.</summary>
    public const float KitMaxDh = 6f;
    /// <summary>Rampe zwischen zwei Fahrbahnen, wo die andere höchstens etwa 78° von der eigenen Querrichtung abweicht (aus:
    /// OSM2ETS_RAMP_ANYWHERE=1). Liegt sie weiter seitlich, gilt die Rampe nur bis AsideFull m Unterschied zwischen Raster und
    /// Fahrbahn und klingt bis AsideNone m aus.</summary>
    const float BetweenCos = 0.2f, AsideFull = 0.8f, AsideNone = 1.6f;
    static readonly bool OnlyBetween = Environment.GetEnvironmentVariable("OSM2ETS_RAMP_ANYWHERE") != "1";
    public static bool GapRamp = Environment.GetEnvironmentVariable("OSM2ETS_RT_NOGAP") is null;
    public static int GapRamped;
    /// <summary>Straßengelände-Punkte, die als Rampe an ein höheres bzw. tieferes Prefab laufen.</summary>
    public static int PrefabRamped;
    public static bool PrefabRamp = Environment.GetEnvironmentVariable("OSM2ETS_RT_NOPREFABRAMP") is null;
    /// <summary>
    /// Ebene Flächen neben Straßen (Firmenhöfe, <see cref="Yards"/>): Abstand eines Punkts zur ebenen Fläche
    /// (m, 0 innen). Straßengelände geht bis an ihren Rand ganz ins Raster über (dort eben): nach allen anderen
    /// Regeln zur Rasterhöhe gezogen, mit dem Gewicht (1 − Abstand/<see cref="FlatReach"/>) · r/(r + Abstand)
    /// (r: Abstand vom eigenen Fahrbahnrand). Sonst endete das Gelände einer nahen Straße am Hof noch zwischen
    /// Fahrbahn- und Hofhöhe, und das Füllgelände im Hof folgte ihm (Böschungen von <see cref="CoverCap"/>).
    /// </summary>
    public static Func<float, float, float>? FlatNear;
    /// <summary>Wie <see cref="FlatNear"/>, nur die Hofflächen selbst (ohne Zufahrten): Abstand für das
    /// Füllgelände – dort weder Boden noch Decke der Prefabs (<see cref="RoadCap"/>), daneben höchstens mit
    /// <see cref="CoverCap.Slope"/>.</summary>
    public static Func<float, float, float>? FlatAreaNear;
    public static float FlatReach = 10f;
    /// <summary>So nah an der ebenen Fläche gilt schon ihr Rand (gekürzte Spalten enden <see cref="TerrainClearance.EdgeClear"/> davor).</summary>
    public const float FlatSnap = 0.25f;
    public static int FlatRamped;
    /// <summary>Je Spalte kürzen: Reihen enden kurz vor dem Modell einer anderen Straße (an
    /// zusammenlaufenden Fahrbahnen ist die Lücke je Spalte verschieden). Aus: OSM2ETS_RT_NOCLAMP.</summary>
    public static bool ClampColumns = Environment.GetEnvironmentVariable("OSM2ETS_RT_NOCLAMP") is null;
    /// <summary>Gekürzte Spalten: Nachbarn höchstens so viel länger je m Abstand (0 = aus, OSM2ETS_CLAMP_TAPER).</summary>
    public static float ClampTaper = EnvF("OSM2ETS_CLAMP_TAPER", 1f);
    public static int ColumnsClamped;
    /// <summary>
    /// Innenseite enger Krümmungen: jede Spalte endet kurz (<see cref="FoldMargin"/>) vor dem Schnittpunkt
    /// ihres Strahls mit dem der Nachbarspalte, statt dass <see cref="FoldFreeSize"/> die ganze Seite
    /// kürzt – an einer kurzen Krümmung direkt vor einem Prefab fiel sonst das Gelände einer Seite bis auf
    /// 1 m weg. Aus: OSM2ETS_NO_LOCALFOLD=1.
    /// </summary>
    public static bool LocalFold = Environment.GetEnvironmentVariable("OSM2ETS_NO_LOCALFOLD") is null;
    public const float FoldMargin = 0.9f;
    public static int FoldLimited;
    private static float EnvF(string n, float d) =>
        float.TryParse(Environment.GetEnvironmentVariable(n), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;
    /// <summary>Füllstücke verketten (alt, OSM2ETS_FILL_CHAIN=1) – siehe Emit.</summary>
    /// <summary>Füllgelände nahe Fahrbahnen nicht höher als die Fahrbahn (aus: OSM2ETS_FILL_NOCAP).</summary>
    public static bool UseCap = Environment.GetEnvironmentVariable("OSM2ETS_FILL_NOCAP") is null;
    private static RoadCap? Cap;
    /// <summary>Obergrenze aus den geschriebenen Fahrbahnen und dem Straßengelände (siehe <see cref="CoverCap"/>).</summary>
    private static CoverCap? CoverLimit;
    /// <summary>Höchste Höhe des Füllgeländes unter einem Hof, der stellenweise tiefer liegt (<see cref="PrefabFootprint.Pocket"/>); gilt zuletzt.</summary>
    public static Func<float, float, float>? Pocket;
    private static float FH(TerrainGridEntry grid, float x, float z)
    {
        float h = FH0(grid, x, z);
        return Pocket is null || float.IsNaN(h) ? h : MathF.Min(h, Pocket(x, z) + FillDrop);
    }
    private static float FH0(TerrainGridEntry grid, float x, float z)
    {
        if (CoverLimit is null) return Cap is null ? grid.HeightAt(x, z) : Cap.Height(grid, x, z);
        // Raster (Prefab-Boden), dann Fahrbahnen/Straßengelände (CoverCap), zuletzt Brücken- und
        // Prefab-Decke – die darf eine Böschung nach unten nicht überstimmen
        float g = grid.HeightAt(x, z);
        float h = Cap is null ? g : Cap.Base(grid, x, z);
        if (float.IsNaN(h)) return h;
        // ebene Hoffläche: Boden und Decke der Prefabs heben bzw. senken sie nicht, daneben höchstens mit
        // der Böschungsneigung (ihre Ränder um die Spuren sind für grobe Füllquads bemessen; im Hof liegen
        // feine Reihen, und der Hof hält Abstand zu den Spuren)
        float fa = FlatAreaNear?.Invoke(x, z) ?? float.PositiveInfinity;
        if (h > g + fa * CoverCap.Slope) h = g + fa * CoverCap.Slope;
        h = CoverLimit.Limit(x, z, h - FillDrop) + FillDrop;
        return Cap is null ? h : MathF.Max(Cap.Ceil(x, z, h), h - fa * CoverCap.Slope);
    }
    /// <summary>Alle gesetzten Füllstücke (für <see cref="CoverCap.Settle"/>).</summary>
    private static readonly List<Terrain> placedFill = [];
    public static bool Chain = Environment.GetEnvironmentVariable("OSM2ETS_FILL_CHAIN") is not null;
    /// <summary>Mittellinie (Zeile 0) mit eigenen Höhenpunkten belegen, wie in der SCS-Karte
    /// (dort ~7,5 % aller Offsets in Zeile 0). Aus: OSM2ETS_FILL_NOROW0.</summary>
    public static bool Row0 = Environment.GetEnvironmentVariable("OSM2ETS_FILL_NOROW0") is null;
    public const float PrefabLaneRadius = 2f;
    public const float FineSpacing = 1f;   // Reihenabstand für die Reste neben Straßen (m)
    public const float Overlap = 2f;       // jede Seite reicht so weit über die Nachbarreihe (keine Lücken)
    public const float Sample = 2.5f;       // Abtastung entlang der Reihe (m)
    public const float MaxPiece = 200f;    // längstes Terrain-Stück (m)
    private const float MaskCell = 2f;

    /// <summary>Höhenpunkte quer setzen (ungeprüft im Spiel); sonst ebene Streifen wie v17.</summary>
    public static bool Shape = Environment.GetEnvironmentVariable("OSM2ETS_NOSHAPE") is null;
    /// <summary>Straßengelände breit (bis zur Nachbarstraße) und an das Höhenraster angepasst.</summary>
    public static bool WideRoadTerrain = Environment.GetEnvironmentVariable("OSM2ETS_NARROW") is null;
    /// <summary>Annahme: Offsets des Straßengeländes zählen ab Straßenmitte (true) oder ab Geländebeginn (false).</summary>
    public static bool RoadEdgeInData = false;
    public static int Mismatch;
    /// <summary>Seiten, bei denen das Raster eine Zeile mehr hat als angenommen (äußerste Zeile bleibt unverformt).</summary>
    public static int RowShort;
    public static double Uncovered;
    /// <summary>Kein Füllgelände, wo das wahr ist (<see cref="Viewshed"/>).</summary>
    public static Func<float, float, bool>? Hidden;

    public sealed record Result(int Items, int Rows, double AreaKm2);

    public static Result Build(Map map, TerrainGridEntry grid, List<RoadEntry> roads,
                               Dictionary<RoadEntry, ResolvedStyle[]> styles,
                               List<(Vector3[] Nodes, float HalfWidth)> prefabs,
                               List<Vector2>? prefabLanes = null, CoverCap? cover = null)
    {
        CoverLimit = cover;
        placedFill.Clear();
        // Zellen mit Prefab-Spuren: Füllstücke dort mit feinem Raster (siehe Emit)
        PrefabCells.Clear(); FinePieces = 0; ZonePieces = 0; ShortPieces = 0;
        DebugCount?.Clear();
        FineWaterCells.Clear();
        if (FinePrefabLanes is not null)
            foreach (var c in FinePrefabLanes) PrefabCells.Add(((int)MathF.Floor(c.X / PrefabCell), (int)MathF.Floor(c.Y / PrefabCell)));
        // Flächen mit eigenem Untergrund (Parkplätze): feines Raster, sonst malen 16-m-Quads Zacken über den Rand
        foreach (var ring in FineAreas)
        {
            if (ring.Length < 3) continue;
            int i0 = (int)MathF.Floor(ring.Min(q => q.X) / PrefabCell), i1 = (int)MathF.Floor(ring.Max(q => q.X) / PrefabCell);
            int j0 = (int)MathF.Floor(ring.Min(q => q.Y) / PrefabCell), j1 = (int)MathF.Floor(ring.Max(q => q.Y) / PrefabCell);
            for (int i = i0; i <= i1; i++) for (int j = j0; j <= j1; j++) PrefabCells.Add((i, j));
        }
        CoverCap.ConeLowered = 0; CoverCap.ConeRaised = 0; CoverCap.CoverLowered = 0;
        // mit CoverCap begrenzen Fahrbahnen das Füllgelände über ihre tatsächliche Oberfläche;
        // RoadCap nur noch für Brücken (Überbau) und Prefabs
        Cap = UseCap ? RoadCap.Build(roads, styles, prefabs, roadsToo: cover is null) : null;
        RoadCap.Lowered = 0; RoadCap.Raised = 0;
        float x0 = (float)grid.Origin[0], z0 = (float)grid.Origin[1];
        float x1 = x0 + (float)grid.Cell * (grid.Nx - 1), z1 = z0 + (float)grid.Cell * (grid.Nz - 1);
        int mw = (int)((x1 - x0) / MaskCell) + 1, mh = (int)((z1 - z0) / MaskCell) + 1;
        var mask = new bool[mw * mh];
        // von keiner Straße aus sichtbar (Viewshed): kein Füllgelände
        if (Hidden is { } hidden)
            for (int j = 0; j < mh; j++)
                for (int i = 0; i < mw; i++)
                    if (hidden(x0 + i * MaskCell, z0 + j * MaskCell)) mask[j * mw + i] = true;

        void Mark(Vector2 c, float r)
        {
            int i0 = Math.Max(0, (int)((c.X - r - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)((c.X + r - x0) / MaskCell) + 1);
            int j0 = Math.Max(0, (int)((c.Y - r - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)((c.Y + r - z0) / MaskCell) + 1);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (Vector2.Distance(new Vector2(x0 + i * MaskCell, z0 + j * MaskCell), c) <= r) mask[j * mw + i] = true;
        }
        // breit: Fahrbahnen aus den tatsächlich geschriebenen Straßenstücken (Hermite-Kurve)
        if (WideRoadTerrain && !FillUnderRoads)
        {
            var widthOf = new Dictionary<string, float>();
            foreach (var st in styles.Values) foreach (var x in st) widthOf[x.RoadType] = MathF.Max(widthOf.GetValueOrDefault(x.RoadType), x.Width);
            foreach (var rd in map.MapItems.Values.OfType<Road>())
            {
                float hw = widthOf.GetValueOrDefault(rd.RoadType.ToString(), 8f) / 2;
                var a = new Vector2(rd.Node.Position.X, rd.Node.Position.Z); var b = new Vector2(rd.ForwardNode.Position.X, rd.ForwardNode.Position.Z);
                float L = Vector2.Distance(a, b); if (L < 1e-3f) continue;
                Vector2 T(Quaternion q) { var v = Vector3.Transform(-Vector3.UnitZ, q); var t = new Vector2(v.X, v.Z); if (t.LengthSquared() < 1e-6f) t = b - a; t = Vector2.Normalize(t); return Vector2.Dot(t, b - a) < 0 ? -t : t; }
                var ta = T(rd.Node.Rotation); var tb = T(rd.ForwardNode.Rotation);
                for (float s2 = 0; s2 <= L; s2 += MaskCell / 2)
                {
                    float t = s2 / L, t2 = t * t, t3 = t2 * t;
                    var c = (2*t3-3*t2+1)*a + (t3-2*t2+t)*L*ta + (-2*t3+3*t2)*b + (t3-t2)*L*tb;
                    Mark(c, hw);
                }
            }
        }
        // Straße + eigene Geländestreifen (seitenrichtig), 1 m Rand
        // Füllgelände liegt 15 cm unter Straße und Straßengelände und darf darunter durchlaufen –
        // auch unter Brücken: dort liegt das Raster auf Bodenhöhe (Brücken zählen im Raster nicht).
        // Nur mit OSM2ETS_FILL_MASKBRIDGES werden Brücken/Tunnel wie früher ausgespart.
        if (WideRoadTerrain && FillUnderRoads && Environment.GetEnvironmentVariable("OSM2ETS_FILL_MASKBRIDGES") is not null)
            foreach (var r in roads)
                foreach (var run in r.Runs.Where(x => x.Bridge || x.Tunnel))
                    for (int k = run.From; k < run.To && k < r.Points.Count - 1; k++)
                    {
                        var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]);
                        var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                        float L = Vector2.Distance(a, b);
                        for (float s2 = 0; s2 <= L; s2 += MaskCell / 2) Mark(Vector2.Lerp(a, b, L > 0 ? s2 / L : 0), styles[r][k].Width / 2 + 3);
                    }
        foreach (var r in WideRoadTerrain ? [] : roads)
        {
            var st = styles[r];
            for (int k = 0; k < r.Points.Count - 1; k++)
            {
                var a = new Vector2((float)r.Points[k][0], (float)r.Points[k][2]);
                var b = new Vector2((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]);
                var dir = b - a; float len = dir.Length();
                if (len < 1e-3f) continue;
                dir /= len;
                var right = new Vector2(-dir.Y, dir.X);
                float hw = st[k].Width / 2;
                // Füllgelände darf 3 m über den Geländestreifen der Straße reichen (keine Lücke)
                float cap = WideRoadTerrain ? 0 : MaskTerrain;   // breit: Straßengelände nicht doppelt belegen
                float wl = hw + MathF.Min(MathF.Max(0, st[k].TerrainLeft - 6), cap), wr = hw + MathF.Min(MathF.Max(0, st[k].TerrainRight - 6), cap);   // 6 m Überlappung
                for (float s = 0; s <= len; s += MaskCell / 2)
                {
                    var c = a + dir * s;
                    for (float o = -wl; o <= wr; o += MaskCell / 2)
                        Mark(c + right * o, MaskCell * 0.75f);
                }
            }
        }
        // breit: tatsächlich geschriebenes Straßengelände aus den Höhenpunkten in die Maske
        // (statt aus den geplanten Breiten – die stimmen an Knoten/Kurven nicht immer)
        if (WideRoadTerrain && !FillUnderRoads)
            foreach (var rd in map.MapItems.Values.OfType<Road>())
                foreach (var side in new[] { rd.Left.Terrain, rd.Right.Terrain })
                    MarkSide(rd, side);
        void MarkSide(Road rd, RoadTerrain side)
        {
            var q = side.QuadData;
            if (q.Offsets.Count == 0) return;
            var rowsD = RowDistances(side.Size);
            var v = new Dictionary<(int, int), Vector2>();
            foreach (var o in q.Offsets) v[(o.X, o.Y)] = new Vector2(rd.Node.Position.X + o.Data.X, rd.Node.Position.Z + o.Data.Z);
            int jmax = 1;
            for (int j = 1; j < rowsD.Count; j++) if (rowsD[j] <= side.Size - FillOverlap) jmax = j;
            // Zeile 0 ≈ Fahrbahnrand: Zeile 1 nach innen fortsetzen genügt, Fahrbahn markiert die Straßenmaske
            for (int j = 1; j < jmax; j++)
                for (int i = 0; i < q.Cols; i++)
                    if (v.TryGetValue((i, j), out var p00) && v.TryGetValue((i + 1, j), out var p10) &&
                        v.TryGetValue((i + 1, j + 1), out var p11) && v.TryGetValue((i, j + 1), out var p01))
                        MarkQuad(p00, p10, p11, p01);
        }
        void MarkQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float minx = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)), maxx = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
            float minz = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)), maxz = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
            int i0 = Math.Max(0, (int)((minx - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)((maxx - x0) / MaskCell) + 1);
            int j0 = Math.Max(0, (int)((minz - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)((maxz - z0) / MaskCell) + 1);
            static float Cr(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
            bool InTri(Vector2 p, Vector2 t0, Vector2 t1, Vector2 t2)
            {
                float d1 = Cr(t0, t1, p), d2 = Cr(t1, t2, p), d3 = Cr(t2, t0, p);
                return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
            }
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    var pt = new Vector2(x0 + i * MaskCell, z0 + j * MaskCell);
                    if (InTri(pt, a, b, c) || InTri(pt, a, c, d)) mask[j * mw + i] = true;
                }
        }
        // Prefabs: wo die Fahrspuren bekannt sind, nur diese (je Punkt 4 m Radius);
        // sonst grob Strecken Knoten → Mitte
        if (WideRoadTerrain && FillUnderRoads) { }   // auch unter Prefabs durchlaufen (15 cm tiefer)
        else if (prefabLanes is { Count: > 0 })
            foreach (var c in prefabLanes) Mark(c, PrefabLaneRadius);
        else
        foreach (var (nodes, hw) in prefabs)
        {
            var c3 = nodes.Aggregate(Vector3.Zero, (s, n) => s + n) / nodes.Length;
            var c = new Vector2(c3.X, c3.Z);
            foreach (var n in nodes)
            {
                var a = new Vector2(n.X, n.Z);
                float len = Vector2.Distance(a, c);
                for (float s2 = 0; s2 <= len; s2 += MaskCell / 2)
                    Mark(Vector2.Lerp(a, c, len > 0 ? s2 / len : 0), hw);
            }
            Mark(c, hw);
        }

        bool Free(float x, float z)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            if (i < 0 || j < 0 || i >= mw || j >= mh) return false;
            return !mask[j * mw + i];
        }
        // Umgebung der Anschluss-Prefabs: grobe Reihen enden davor (zone), die Zonen-Reihen reichen
        // ZoneMargin darüber hinaus (zoneFill) – sonst Lücken zwischen beiden
        var zone = new bool[mw * mh];
        var zoneFill = new bool[mw * mh];
        // Ufer der Wasserflächen: eigene Zone mit breiteren Zonen-Reihen (ExtraZoneSpacing)
        var wzoneFill = new bool[mw * mh];
        bool prefabZone = ZoneReach > 0 && FinePrefabLanes is { Count: > 0 };
        bool waterZone = ExtraZoneRects is { Count: > 0 };
        bool useZone = prefabZone || waterZone;
        void MarkZone(List<Vector2> pts, float reach, bool[] zoneFill)
        {
            float rf = reach + ZoneMargin;
            foreach (var c in pts)
            {
                int i0 = Math.Max(0, (int)((c.X - rf - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)((c.X + rf - x0) / MaskCell) + 1);
                int j0 = Math.Max(0, (int)((c.Y - rf - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)((c.Y + rf - z0) / MaskCell) + 1);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        float d2 = Vector2.DistanceSquared(new Vector2(x0 + i * MaskCell, z0 + j * MaskCell), c);
                        if (d2 <= rf * rf) zoneFill[j * mw + i] = true;
                        if (d2 <= reach * reach) zone[j * mw + i] = true;
                    }
            }
        }
        if (prefabZone) MarkZone(FinePrefabLanes!, ZoneReach, zoneFill);
        if (waterZone)
            foreach (var (lo, hi, fineRect) in ExtraZoneRects!)
            {
                // fein (2-m-Raster längs): Becken neben anderem Wasser (Damm), kleine Becken, Schwimmbecken
                if (fineRect)
                    for (int i = (int)MathF.Floor((lo.X - ZoneMargin) / PrefabCell); i <= (int)MathF.Floor((hi.X + ZoneMargin) / PrefabCell); i++)
                        for (int j = (int)MathF.Floor((lo.Y - ZoneMargin) / PrefabCell); j <= (int)MathF.Floor((hi.Y + ZoneMargin) / PrefabCell); j++)
                            FineWaterCells.Add((i, j));
                int i0 = Math.Max(0, (int)MathF.Floor((lo.X - ZoneMargin - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)MathF.Ceiling((hi.X + ZoneMargin - x0) / MaskCell));
                int j0 = Math.Max(0, (int)MathF.Floor((lo.Y - ZoneMargin - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)MathF.Ceiling((hi.Y + ZoneMargin - z0) / MaskCell));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        wzoneFill[j * mw + i] = true;
                        float x = x0 + i * MaskCell, z = z0 + j * MaskCell;
                        if (x >= lo.X && x <= hi.X && z >= lo.Y && z <= hi.Y) zone[j * mw + i] = true;
                    }
            }
        bool InZone(float x, float z)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            return i >= 0 && j >= 0 && i < mw && j < mh && zone[j * mw + i];
        }
        bool InZoneFill(float x, float z, bool[] zf)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            return i >= 0 && j >= 0 && i < mw && j < mh && zf[j * mw + i];
        }
        // Breite einer Zonen-Reihe zur Seite: bis zone (ZoneHalf bzw. ExtraZoneHalf), sonst so weit frei (mindestens 0,5 m)
        float ZoneExtent(float x, float z, float sign, float most)
        {
            foreach (var e in new[] { most, 1f, 0.5f })
                if (e <= most && Free(x, z + sign * e) && Free(x, z + sign * MathF.Min(e, 0.5f))) return e;
            return 0;
        }
        bool coarse = true;
        float half = RowSpacing / 2 + Overlap;
        float spacing = RowSpacing;
        // freie Breite nach Norden (−z, links bei Fahrt nach Osten) bzw. Süden (+z, rechts)
        float Extent(float x, float z, float sign)
        {
            float e = 0;
            for (float d = 1; d <= half; d += 1) { if (!Free(x, z + sign * d) || (coarse && InZone(x, z + sign * d))) break; e = d; }
            return e;
        }

        var material = Material();
        int items = 0, rows = 0; double area = 0;
        var perPass = new Dictionary<float, int>();
        var covered = new bool[mw * mh];
        var full = new bool[mw * mh];   // tatsächlich bedeckt (ohne Rücknahme), für die feinen Reihen
        bool Covered(float x, float z)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            return i < 0 || j < 0 || i >= mw || j >= mh || covered[j * mw + i];
        }
        void Mark2(bool[] arr, float xa, float xb, float zn, float zs)
        {
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)MathF.Floor((xb - x0) / MaskCell));
            int j0 = Math.Max(0, (int)MathF.Ceiling((zn - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)MathF.Floor((zs - z0) / MaskCell));
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) arr[j * mw + i] = true;
        }
        bool Full(float x, float z)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell), j = (int)MathF.Round((z - z0) / MaskCell);
            return i < 0 || j < 0 || i >= mw || j >= mh || full[j * mw + i];
        }
        // streng: nur bedeckt, wenn auch die Nachbarzellen in z (abgerundet und aufgerundet) bedeckt
        // sind – mit gerundeter Zelle galt eine Reihe 1 m hinter einem Stückrand schon als bedeckt
        bool FullStrict(float x, float z)
        {
            int i = (int)MathF.Round((x - x0) / MaskCell);
            int ja = (int)MathF.Floor((z - z0) / MaskCell), jb = (int)MathF.Ceiling((z - z0) / MaskCell);
            if (i < 0 || ja < 0 || i >= mw || jb >= mh) return true;
            return full[ja * mw + i] && full[jb * mw + i];
        }
        // feines Bedeckungsraster (FineCell, an Abtastung und Restreihen ausgerichtet): eine Zelle gilt
        // nur als bedeckt, wenn sie ganz in einem gesetzten Stück liegt. Die 2-m-Zellen von full
        // galten an Stückrändern als bedeckt, auch wenn bis 1 m fehlte – zwischen zwei Stücken
        // (Rand bei −3158 und −3157,2) blieb so ein Streifen ohne Gelände (schwarz im Editor).
        float fx0 = x0 + 10, fz0 = z0 + RowSpacing / 2 + 10 - FineSpacing / 2;
        int fw = Math.Max(1, (int)((x1 - fx0) / FineCell) + 1), fh = Math.Max(1, (int)((z1 - fz0) / FineCell) + 1);
        int fwords = (fw + 63) >> 6;
        var fine = FineCoverage ? new ulong[(long)fwords * fh] : [];
        void MarkFine(float xa, float xb, float zn, float zs)
        {
            if (!FineCoverage) return;
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - fx0) / FineCell - 1e-3f)), i1 = Math.Min(fw, (int)MathF.Floor((xb - fx0) / FineCell + 1e-3f));
            int j0 = Math.Max(0, (int)MathF.Ceiling((zn - fz0) / FineCell - 1e-3f)), j1 = Math.Min(fh, (int)MathF.Floor((zs - fz0) / FineCell + 1e-3f));
            for (int j = j0; j < j1; j++)
            {
                long b = (long)j * fwords;
                for (int i = i0; i < i1;)
                {
                    int w = i >> 6, s = i & 63, e = Math.Min(64, s + (i1 - i));
                    ulong m = e == 64 ? ~0UL << s : ((1UL << e) - 1) & (~0UL << s);
                    fine[b + w] |= m;
                    i += e - s;
                }
            }
        }
        bool FineCovered(int i, int j) => i < 0 || j < 0 || i >= fw || j >= fh || (fine[(long)j * fwords + (i >> 6)] & (1UL << (i & 63))) != 0;
        void Cover(float xa, float xb, float zn, float zs)
        {
            // nur Zellen, deren Mitte im Stück liegt (abgerundeter Anfang zählte bis 2 m davor als
            // bedeckt – an den vielen Stückenden um die Anschluss-Prefabs blieben so Lücken)
            int i0 = Math.Max(0, (int)MathF.Ceiling((xa - x0) / MaskCell)), i1 = Math.Min(mw - 1, (int)((xb - x0) / MaskCell));
            int j0 = Math.Max(0, (int)((zn - z0) / MaskCell)), j1 = Math.Min(mh - 1, (int)((zs - z0) / MaskCell));
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) covered[j * mw + i] = true;
        }
        // Durchgang 0: Reihen alle RowSpacing m. Weitere Durchgänge mit versetzten Reihen füllen
        // nur noch, was frei UND noch nicht bedeckt ist (z. B. neben Straßen, deren Mittellinie
        // eine Hauptreihe blockiert hat).
        // letzter Durchgang: feine Reihen (FineSpacing) für die Reste neben Straßen (Treppenstufen)
        // Durchgang −2 (nur mit Zone): Reihen im festen Abstand ZoneSpacing um die Anschluss-Prefabs,
        // unabhängig von der Bedeckung (die 1-m-Restreihen ließen dort alle paar Meter 1 m frei)
        foreach (float offset in new[] { 0f, RowSpacing / 2, RowSpacing / 4, 3 * RowSpacing / 4, -2f, -3f, -1f })
        {
        DebugPass = offset;
        bool waterPass = offset == -3f;
        bool zonePass = offset == -2f || waterPass;
        if (offset == -2f && !prefabZone || waterPass && !waterZone) continue;
        if (offset < 0) coarse = false;
        var zf = waterPass ? wzoneFill : zoneFill;
        float zoneHalf = waterPass ? ExtraZoneHalf : ZoneHalf;
        if (zonePass) spacing = waterPass ? ExtraZoneSpacing : ZoneSpacing;
        else if (offset < 0) { spacing = FineSpacing; half = FineSpacing / 2 + 1; }
        for (float z = z0 + RowSpacing / 2 + 10 + Math.Max(offset, 0); z < z1 - RowSpacing / 2 - 10; z += spacing)
        {
            var run = new List<(float X, float L, float R)>();
            void Flush()
            {
                if (run.Count >= 2)
                {
                    // Bedeckung nach den tatsächlich gesetzten Stücken (Breite = Minimum je Stück)
                    ZonePiece = zonePass;
                    WaterZonePiece = waterPass;
                    if (useZone && PadEnds)
                    {
                        // Stückenden um eine (Zone) bzw. eine halbe Abtastung verlängern, wo frei: ein
                        // Stück endet an einer Abtaststelle, das der Nachbarreihe beginnt erst an der
                        // nächsten – an den vielen Enden um die Anschluss-Prefabs blieben so Lücken
                        // bis 2,5 m (schwarze Streifen im Editor)
                        float pad = zonePass ? Sample : Sample / 2;
                        var (fx, fl, fr) = run[0]; var (lx, ll, lr) = run[^1];
                        if (Free(fx - pad, z)) run.Insert(0, (fx - pad, fl, fr));
                        if (Free(lx + pad, z)) run.Add((lx + pad, ll, lr));
                    }
                    int before = items;
                    items += Emit(map, grid, run, z, material, ref area, (xa, xb, l, r) =>
                    {
                        Cover(xa, xb, z - l + 2, z + r - 2);
                        Mark2(full, xa, xb, z - l, z + r);
                        MarkFine(xa, xb, z - l, z + r);
                    });
                    perPass[offset] = perPass.GetValueOrDefault(offset) + items - before;
                }
                run.Clear();
            }
            bool any = false;
            if (offset == -1f && FineCoverage)
            {
                // Restreihe nach Bedarf: Abschnitt zwischen zwei Abtaststellen setzen, wenn darin eine
                // freie Zelle der beiden Zellreihen dieser Reihe (±FineSpacing/2) noch nicht bedeckt
                // ist und beide Abtaststellen ein Stück tragen (frei, je Seite ≥ 1 m)
                var xs = new List<(float X, bool Ok, float L, float R)>();
                for (float x = x0 + 10; x < x1 - 10; x += Sample)
                {
                    bool ok = Free(x, z);
                    float l = ok ? Extent(x, z, -1) : -1, r = ok ? Extent(x, z, +1) : -1;
                    xs.Add((x, ok && l >= 1 && r >= 1 && !float.IsNaN(grid.HeightAt(x, z)), l, r));
                }
                int jr = 2 * (int)MathF.Round((z - fz0 - FineSpacing / 2) / FineSpacing);
                int per = (int)MathF.Round(Sample / FineCell);
                for (int k = 0; k + 1 < xs.Count; k++)
                {
                    bool need = false;
                    if (xs[k].Ok && xs[k + 1].Ok)
                    {
                        int ib = (int)MathF.Round((xs[k].X - fx0) / FineCell);
                        for (int j = jr; j <= jr + 1 && !need; j++)
                            for (int i = ib; i < ib + per && !need; i++)
                                if (!FineCovered(i, j) && Free(fx0 + (i + 0.5f) * FineCell, fz0 + (j + 0.5f) * FineCell)) need = true;
                    }
                    if (!need) { Flush(); continue; }
                    if (run.Count == 0) run.Add((xs[k].X, xs[k].L, xs[k].R));
                    run.Add((xs[k + 1].X, xs[k + 1].L, xs[k + 1].R));
                    any = true;
                }
                Flush();
                if (any) rows++;
                continue;
            }
            for (float x = x0 + 10; x < x1 - 10; x += Sample)
            {
                bool ok; float l, r;
                if (ZoneProbe is { } zp && MathF.Abs(x - zp.X) < 1.3f && MathF.Abs(z - zp.Y) < 1.1f)
                    Console.Error.WriteLine($"ZP pass {offset} x {x:0.0} z {z:0.0} free {Free(x, z)} zone {InZone(x, z)} zfill {InZoneFill(x, z, zf)} cov {Covered(x, z)} full {Full(x, z)} zext {ZoneExtent(x, z, -1, zoneHalf)}/{ZoneExtent(x, z, 1, zoneHalf)} ext {Extent(x, z, -1)}/{Extent(x, z, 1)} h {grid.HeightAt(x, z)}");
                if (zonePass)
                {
                    ok = InZoneFill(x, z, zf) && Free(x, z);
                    l = ok ? ZoneExtent(x, z, -1, zoneHalf) : -1; r = ok ? ZoneExtent(x, z, +1, zoneHalf) : -1;
                    if (l < 0.5f || r < 0.5f || float.IsNaN(grid.HeightAt(x, z))) { Flush(); continue; }
                }
                else
                {
                    ok = Free(x, z) && (offset == 0 || !Covered(x, z)) && (offset >= 0 || !(useZone && PadEnds ? FullStrict(x, z) : Full(x, z))) && (!coarse || !InZone(x, z));
                    l = ok ? Extent(x, z, -1) : -1; r = ok ? Extent(x, z, +1) : -1;
                    if (l < 1 || r < 1 || float.IsNaN(grid.HeightAt(x, z))) { Flush(); continue; }
                }
                run.Add((x, l, r)); any = true;
            }
            Flush();
            if (any) rows++;
        }
        }
        if (Environment.GetEnvironmentVariable("OSM2ETS_MASKDUMP") is { } md)
        {
            var pp = md.Split(',').Select(float.Parse).ToArray();   // x,z,halbe Größe
            int ci = (int)((pp[0] - x0) / MaskCell), cj = (int)((pp[1] - z0) / MaskCell), r = (int)(pp[2] / MaskCell);
            using var w = new StreamWriter("maskdump.pgm");
            w.Write($"P2 {2 * r} {2 * r} 2\n");
            for (int j = cj - r; j < cj + r; j++)
            {
                for (int i = ci - r; i < ci + r; i++)
                {
                    int k = j * mw + i; bool ok = i >= 0 && j >= 0 && i < mw && j < mh;
                    w.Write(!ok ? "0 " : mask[k] ? "1 " : full[k] ? "2 " : "0 ");
                }
                w.Write("\n");
            }
        }
        cover?.Settle(placedFill);
        int free = 0, open = 0;
        for (int k = 0; k < mask.Length; k++) if (!mask[k]) { free++; if (!full[k]) open++; }
        Uncovered = free > 0 ? open / (double)free : 0;
        if (Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null)
        {
            Console.Error.WriteLine("FILLPASS " + string.Join(" ", perPass.Select(kv => $"{kv.Key}:{kv.Value}")));
            if (DebugCount is not null)
                Console.Error.WriteLine("FILLVERT " + string.Join(" ", DebugCount.Select(kv => $"{kv.Key}:{kv.Value.Offsets / 1000}k/{kv.Value.Quads / 1000}k")));
        }
        return new Result(items, rows, area / 1e6);
    }

    /// <summary>
    /// Füllstücke nahe Spuren von Anschluss-Prefabs mit 4-m-Raster statt 16 m (aus: OSM2ETS_FILL_COARSE_PREFAB=1).
    /// Prefabs haben kein eigenes Straßengelände; das Füllgelände reicht bis an ihren Rand. Mit
    /// 16-m-Spalten quer zum Rand lief ein Hang (Einschnitt) über bis zu 16 m linear bis unter das
    /// Prefab und lag über dessen Seitenstreifen bis 0,8 m hoch („Sanddünen“ an der Ausfahrt
    /// A 9 → A 70).
    /// </summary>
    public static bool FineNearPrefabs = Environment.GetEnvironmentVariable("OSM2ETS_FILL_COARSE_PREFAB") != "1";
    /// <summary>Spurpunkte der Prefabs, neben denen das feine Raster gilt (nur Anschluss-Prefabs:
    /// an Kreuzungs-Prefabs kleiner Straßen brachte es nichts, an einer Stelle aber Gelände über
    /// einer Straße).</summary>
    public static List<Vector2>? FinePrefabLanes;
    /// <summary>
    /// So nah an Spuren von Anschluss-Prefabs (m) nur feine Reihen (1 m) mit 2-m-Raster. Prefabs haben
    /// kein eigenes Straßengelände; mit den groben Reihen (bis 6 m quer, 3–4 m längs) folgte der Rand
    /// des Füllgeländes am Prefab der Rasterteilung: am Hang eine Zackenlinie über dem Seitenstreifen
    /// (Dreieck A 70/A 9, Periode der 6-m-Reihen). 0 = aus (OSM2ETS_FILL_ZONE).
    /// </summary>
    public static float ZoneReach = EnvF("OSM2ETS_FILL_ZONE", 8f);
    /// <summary>Weitere Rechtecke (min, max) mit feinen Zonen-Reihen: um Wasserflächen (<see cref="Water"/>) folgt das
    /// Gelände sonst nicht der Uferlinie. Rechtecke statt Abstand zum Ufer: die groben Reihen enden dann an Kanten
    /// parallel zu ihnen und behalten ihre Breite – an krummen Zonenrändern zerfielen sie in viele Stücke mit
    /// Restlücken (bei den Teichen der Testkarte 9000 zusätzliche Restreihen).</summary>
    public static List<(Vector2 Min, Vector2 Max, bool Fine)>? ExtraZoneRects;
    /// <summary>Zonen-Reihen dort: Abstand und halbe Breite (Reihen bei 0, 1, 2, 3, 5 m quer).</summary>
    public const float ExtraZoneSpacing = 9.5f, ExtraZoneHalf = 5f;
    /// <summary>Zonen-Reihen: Abstand und halbe Breite (überlappen je 0,25 m), Überstand über die Zone.</summary>
    public const float ZoneSpacing = 2f, ZoneHalf = 1.25f, ZoneMargin = 3f;
    /// <summary>Raster der Zonen-Stücke 2 m statt 4 m (aus: OSM2ETS_FILL_ZONE_STEP4=1).</summary>
    public static bool ZoneStep2 = Environment.GetEnvironmentVariable("OSM2ETS_FILL_ZONE_STEP4") != "1";
    private static bool ZonePiece;
    /// <summary>Zonen-Stück am Wasser: 4-m-Raster (die Reihen quer liegen 1 m auseinander; 2 m längs brachten
    /// am Ufer kaum etwas, kosteten aber doppelt so viele Höhenpunkte).</summary>
    private static bool WaterZonePiece;
    /// <summary>Zonen-Stücke am Wasser ohne die Höhenprüfung (±0,4 m linear) beim Zusammenfassen: ihre Form geben die
    /// Höhenpunkte aller Zeilen vor (auch Zeile 0, <see cref="Row0"/>). Mit der Prüfung zerfiel jede Zonen-Reihe an
    /// jeder Rinne in mehrere Stücke (Testkarte, Teiche und Bäche: 30 775 statt 5 962 Zonen-Stücke).
    /// Aus: OSM2ETS_FILL_WATERLINEAR=1.</summary>
    public static bool WaterZoneFree = Environment.GetEnvironmentVariable("OSM2ETS_FILL_WATERLINEAR") != "1";
    /// <summary>Mit OSM2ETS_DEBUG: Höhenpunkte und Quads je Durchgang (FILLVERT).</summary>
    private static readonly Dictionary<float, (long Offsets, long Quads)>? DebugCount =
        Environment.GetEnvironmentVariable("OSM2ETS_DEBUG") is not null ? [] : null;
    private static float DebugPass;
    /// <summary>Stückenden verlängern (nur mit Zone; aus: OSM2ETS_FILL_NOPAD=1).</summary>
    public static bool PadEnds = Environment.GetEnvironmentVariable("OSM2ETS_FILL_NOPAD") != "1";
    /// <summary>Restreihen nach feinem Bedeckungsraster statt nach den 2-m-Zellen (aus: OSM2ETS_FILL_FINECOV=0).</summary>
    public static bool FineCoverage = Environment.GetEnvironmentVariable("OSM2ETS_FILL_FINECOV") != "0";
    private const float FineCell = 0.5f;
    private static readonly Vector2? ZoneProbe = Environment.GetEnvironmentVariable("OSM2ETS_ZONEPROBE") is { } zpv
        ? new Vector2(float.Parse(zpv.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(zpv.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture)) : null;
    public static int ZonePieces;
    private const float PrefabCell = 8f, PrefabReach = 10f;
    private static readonly HashSet<(int, int)> PrefabCells = [];
    /// <summary>Umrisse (x, z), über denen das Füllgelände feine Quads bekommt (Parkplatz-Untergrund).</summary>
    public static readonly List<Vector2[]> FineAreas = [];
    private static readonly HashSet<(int, int)> FineWaterCells = [];
    public static int FinePieces;

    private static bool InCells(HashSet<(int, int)> cells, float xa, float xb, float za, float zb)
    {
        if (cells.Count == 0) return false;
        for (int i = (int)MathF.Floor(xa / PrefabCell); i <= (int)MathF.Floor(xb / PrefabCell); i++)
            for (int j = (int)MathF.Floor(za / PrefabCell); j <= (int)MathF.Floor(zb / PrefabCell); j++)
                if (cells.Contains((i, j))) return true;
        return false;
    }

    private static bool NearPrefab(float xa, float xb, float za, float zb)
    {
        if (PrefabCells.Count == 0) return false;
        int i0 = (int)MathF.Floor((xa - PrefabReach) / PrefabCell), i1 = (int)MathF.Floor((xb + PrefabReach) / PrefabCell);
        int j0 = (int)MathF.Floor((za - PrefabReach) / PrefabCell), j1 = (int)MathF.Floor((zb + PrefabReach) / PrefabCell);
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
                if (PrefabCells.Contains((i, j))) return true;
        return false;
    }

    private static int Emit(Map map, TerrainGridEntry grid, List<(float X, float L, float R)> run, float z,
                            Token material, ref double area, Action<float, float, float, float> placed)
    {
        // Knoten gierig so weit wie möglich setzen: Höhe linear (±0,4 m), Breiten fast gleich,
        // höchstens MaxPiece m – spart viele Items auf flachem, freiem Feld
        var hs = new float[run.Count];
        for (int i = 0; i < run.Count; i++) hs[i] = FH(grid, run[i].X, z);
        float H(int i) => hs[i];
        var idx = new List<int> { 0 };
        int start = 0;
        while (start < run.Count - 1)
        {
            int best = start + 1;
            for (int end = start + 2; end < run.Count && run[end].X - run[start].X <= MaxPiece; end++)
            {
                bool ok = true;
                float lmin = float.MaxValue, lmax = 0, rmin = float.MaxValue, rmax = 0;
                for (int i = start; i <= end && ok; i++)
                {
                    float u = (run[i].X - run[start].X) / (run[end].X - run[start].X);
                    if (!(WaterZonePiece && WaterZoneFree && Shape && Row0) && MathF.Abs(H(start) + (H(end) - H(start)) * u - H(i)) > 0.4f) ok = false;
                    lmin = MathF.Min(lmin, run[i].L); lmax = MathF.Max(lmax, run[i].L);
                    rmin = MathF.Min(rmin, run[i].R); rmax = MathF.Max(rmax, run[i].R);
                }
                if (!ok || lmax - lmin > 4 || rmax - rmin > 4) break;
                best = end;
            }
            idx.Add(best);
            start = best;
        }
        if (run[idx[^1]].X - run[idx[0]].X < 2) return 0;

        Terrain? t = null;
        int n = 0;
        for (int k = 0; k < idx.Count - 1; k++)
        {
            int a = idx[k], b = idx[k + 1];
            float l = float.MaxValue, r = float.MaxValue;
            for (int i = a; i <= b; i++) { l = MathF.Min(l, run[i].L); r = MathF.Min(r, run[i].R); }
            placed(run[a].X, run[b].X, l, r);
            var pa = new Vector3(run[a].X, H(a) - FillDrop, z);
            var pb = new Vector3(run[b].X, H(b) - FillDrop, z);
            // Jedes Stück eigenständig (nicht per Append verkettet): TruckLib mittelt an einem
            // gemeinsamen Knoten die Richtung beider Nachbarstücke. Wechselt die Steigung dort
            // stark (Böschung neben Straße), wölbt sich die Mittellinie des Stücks als Hermite-
            // Kurve meterhoch auf – der „Keil“ auf der A 70 an der B 85 (bis ~3 m über der Fahrbahn).
            // Eigenständig zeigt jeder Knoten entlang der eigenen Sehne.
            t = Chain ? (t is null ? Terrain.Add(map, pa, pb, material, l, r) : t.Append(pb, material, l, r))
                      : Terrain.Add(map, pa, pb, material, l, r);
            t.Boundary = false;
            t.IgnoreCutPlanes = true;   // Prefabs schneiden sonst Gelände in ihrer Umgebung weg
            t.ViewDistance = 1000;
            t.Left.Terrain.Noise = TerrainNoise.Percent0;
            t.Right.Terrain.Noise = TerrainNoise.Percent0;
            placedFill.Add(t);
            // gröberes Raster (16 m statt 4 m): flaches Feld braucht keine feinen Quads
            // kurze Stücke brauchen feinere Schritte, sonst nur eine Rasterspalte (= unsichtbar)
            float plen = pb.X - pa.X;
            // kurze Stücke: Standard-Schrittweite und eben (ohne Höhenpunkte) – mit eigenen
            // Höhenpunkten wurden sie im Editor teils nicht gezeichnet
            bool fine = FineNearPrefabs && NearPrefab(pa.X, pb.X, z - l, z + r);
            bool water2 = WaterZonePiece && ZoneStep2 && InCells(FineWaterCells, pa.X, pb.X, z - l, z + r);
            t.StepSize = ZonePiece && ZoneStep2 && (!WaterZonePiece || water2) ? StepSize.Meters2 : fine || WaterZonePiece ? StepSize.Meters4 : StepSize.Meters16;
            // Stück kürzer als die Schrittweite: das Spiel zeichnet es als schwarze Fläche („Terrain item is
            // too short“) – feinere Schritte
            int shapeStep = fine ? 4 : 16;
            if (t.StepSize == StepSize.Meters16 && plen < 16) { t.StepSize = plen < 4 ? StepSize.Meters2 : StepSize.Meters4; shapeStep = plen < 4 ? 2 : 4; ShortPieces++; }
            else if (t.StepSize == StepSize.Meters4 && plen < 4) { t.StepSize = StepSize.Meters2; shapeStep = 2; ShortPieces++; }
            if (fine) FinePieces++;
            if (ZonePiece) ZonePieces++;
            t.Recalculate();
            if (Shape)
            {
                if (ShapeSide(t.Left.Terrain, grid, pa, pb, l, -1, shapeStep) < 0) Mismatch++;
                if (ShapeSide(t.Right.Terrain, grid, pa, pb, r, +1, shapeStep) < 0) Mismatch++;
            }
            if (DebugCount is not null)
            {
                var (o0, q0) = DebugCount.GetValueOrDefault(DebugPass);
                DebugCount[DebugPass] = (o0 + t.Left.Terrain.QuadData.Offsets.Count + t.Right.Terrain.QuadData.Offsets.Count,
                                         q0 + t.Left.Terrain.QuadData.Quads.Count + t.Right.Terrain.QuadData.Quads.Count);
            }
            map.AddSector(Map.GetSectorOfCoordinate((pa + pb) / 2));
            area += (pb.X - pa.X) * (l + r);
            n++;
        }
        return n;
    }

    /// <summary>Geländematerial, das auch neue Straßen bekommen (Gras).</summary>
    internal static Token Material() => new(Road.Add(new Map(), Vector3.Zero, new Vector3(10, 0, 0), "ger1", 1, 1)
                                                .Right.Terrain.QuadData.BrushMaterials[0].Name.ToString());

    /// <summary>Feste Reihenbreiten des Spiels quer zur Streifenrichtung (map-docs, „Quad Info Struct“).</summary>
    private static readonly float[] RowSizes = [1, 1, 1, 2, 6, 6, 10, 10, 10, 20, 40, 50, 50, 50, 100];

    /// <summary>Abstände der Rasterzeilen von der Mittellinie für eine Geländebreite.</summary>
    internal static List<float> RowDistances(float size)
    {
        var d = new List<float> { 0 };
        float acc = 0;
        foreach (var r in RowSizes)
        {
            if (acc >= size - 1e-3f) break;
            acc = MathF.Min(acc + r, size);
            d.Add(acc);
        }
        return d;
    }

    /// <summary>
    /// Höhenpunkte eines Streifens auf das Geländeraster legen. Laut map-docs speichert ein
    /// Offset die ABSOLUTE Lage des Rasterpunkts relativ zum Anfangsknoten (nicht eine
    /// Verschiebung). Zeilenabstände nach RowSizes, Spalten im Abstand der Schrittweite.
    /// Die Streifen laufen genau nach Osten (+x); links = Norden (−z), rechts = Süden (+z).
    /// </summary>
    internal static int ShapeSide(RoadTerrain side, TerrainGridEntry grid, Vector3 pa, Vector3 pb, float size, float zSign, float step)
    {
        var q = side.QuadData;
        q.Offsets.Clear();
        var rowsD = RowDistances(size);
        int rows = q.Rows, cols = q.Cols;
        if (rows < 1 || cols < 1 || size <= 0) return 0;
        if (rowsD.Count != rows + 1 && rowsD.Count != rows) return -1;  // Raster passt nicht zur Annahme
        float len = pb.X - pa.X;
        int n = 0;
        if (rowsD.Count == rows) RowShort++;
        // QuadData.Cols/Rows zählen Quads; die Eckpunkte laufen 0..Cols bzw. 0..Rows
        // (so auch in der SCS-Originalkarte). Früher fehlte die letzte Spalte → Wand am Stückende.
        for (int j = Row0 ? 0 : 1; j < rowsD.Count; j++)
            for (int i = 0; i <= cols; i++)
            {
                float x = len * i / cols;
                float z = pa.Z + zSign * rowsD[j];
                float h = FH(grid, pa.X + x, z);
                if (float.IsNaN(h)) continue;
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(x, h - FillDrop - pa.Y, zSign * rowsD[j]) });
                n++;
            }
        return n;
    }

    /// <summary>
    /// Wie ShapeSide, aber für das Gelände eines Straßenstücks beliebiger Richtung.
    /// Annahme (ungeprüft): Offsets im lokalen System des Stücks (x entlang der Sehne,
    /// z quer, links negativ). Höhe wird am Weltpunkt neben der Straße abgefragt.
    /// </summary>
    internal static int ShapeRoadSide(RoadTerrain side, TerrainGridEntry grid, Vector3 pa, Vector3 pb, float size, float zSign, float edge, Vector2? tA = null, Vector2? tB = null, Func<float, float, float, (float Dist, float Height, bool Bridge, Vector2 At)>? other = null, Vector3? dA = null, Vector3? dB = null, Func<Vector2, Vector2, float, float>? rayFree = null,
                                       Func<float, float, (float Dist, float Height)>? prefabNear = null, float rollA = 0, float rollB = 0, Func<float, float, (float Dist, float Height)>? kitNear = null, float lift = 0)
    {
        var q = side.QuadData;
        q.Offsets.Clear();
        if (size <= 0) return 0;
        var rowsD = RowDistances(size);
        int rows = q.Rows, cols = q.Cols;
        if (rows < 1 || cols < 1) return 0;
        if (rowsD.Count != rows + 1 && rowsD.Count != rows) return -1;
        if (rowsD.Count == rows) RowShort++;
        var a = new Vector2(pa.X, pa.Z); var b = new Vector2(pb.X, pb.Z);
        float len = Vector2.Distance(a, b);
        if (len < 1e-3f) return 0;
        var f = (b - a) / len;
        // Mittellinie wie im Spiel: Hermite-Kurve mit den Knotentangenten (Länge = Sehne)
        var ta = tA ?? f; var tb = tB ?? f;
        Vector2 C(float t) { float t2 = t * t, t3 = t2 * t; return (2*t3-3*t2+1)*a + (t3-2*t2+t)*len*ta + (-2*t3+3*t2)*b + (t3-t2)*len*tb; }
        Vector2 Dn(float t)
        {
            float t2 = t * t;
            var d = (6*t2-6*t)*a + (3*t2-4*t+1)*len*ta + (-6*t2+6*t)*b + (3*t2-2*t)*len*tb;
            return d.LengthSquared() > 1e-8f ? Vector2.Normalize(d) : f;
        }
        bool world = Mode is 'C' or 'D';
        // Fahrbahn wie im Spiel als 3D-Hermite-Kurve (Knotendrehung samt Neigung, Tangentenlänge =
        // Knotenabstand): Höhe und Lage. Mit der Sehnenhöhe lag das Gelände dort, wo die Kurve
        // durchhängt (Gefällewechsel), bis über 10 cm zu hoch – am Rand über dem Asphalt.
        bool curve3 = world && dA is not null && dB is not null && UseHermiteHeight;
        float len3 = Vector3.Distance(pa, pb);
        Vector3 C3(float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return (2*t3-3*t2+1)*pa + (t3-2*t2+t)*len3*dA!.Value + (-2*t3+3*t2)*pb + (t3-t2)*len3*dB!.Value;
        }
        Vector2 D3(float t)
        {
            float t2 = t * t;
            var d = (6*t2-6*t)*pa + (3*t2-4*t+1)*len3*dA!.Value + (-6*t2+6*t)*pb + (3*t2-2*t)*len3*dB!.Value;
            var d2 = new Vector2(d.X, d.Z);
            return d2.LengthSquared() > 1e-8f ? Vector2.Normalize(d2) : f;
        }
        int n = 0;
        // je Spalte: freie Breite bis zum Modell einer anderen Straße (Strahl vom eigenen Rand nach außen)
        var free = new float[cols + 1];
        for (int i = 0; i <= cols; i++)
        {
            free[i] = float.MaxValue;
            if (rayFree is null || !world) continue;
            float u = (float)i / cols;
            Vector2 c, nrm;
            if (curve3) { var c3 = C3(u); c = new Vector2(c3.X, c3.Z); var tg = D3(u); nrm = new Vector2(-tg.Y, tg.X); }
            else { c = C(u); var tg = Dn(u); nrm = new Vector2(-tg.Y, tg.X); }
            var dir = nrm * zSign;
            float g = rayFree(c + dir * edge, dir, size);
            if (g < size) { free[i] = MathF.Max(0, g - TerrainClearance.EdgeClear); ColumnsClamped++; }
        }
        if (LocalFold && world && rayFree is not null && cols > 0)
        {
            var ep = new Vector2[cols + 1]; var en = new Vector2[cols + 1];
            for (int i = 0; i <= cols; i++)
            {
                float u = (float)i / cols;
                Vector2 c, nrm;
                if (curve3) { var c3 = C3(u); c = new Vector2(c3.X, c3.Z); var tg = D3(u); nrm = new Vector2(-tg.Y, tg.X); }
                else { c = C(u); var tg = Dn(u); nrm = new Vector2(-tg.Y, tg.X); }
                en[i] = nrm * zSign; ep[i] = c + en[i] * edge;
            }
            static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;
            for (int i = 0; i < cols; i++)
            {
                var r = ep[i + 1] - ep[i];
                float den = Cross(en[i], en[i + 1]);
                if (MathF.Abs(den) < 1e-6f) continue;
                float ai = Cross(r, en[i + 1]) / den, bi = Cross(r, en[i]) / den;
                if (ai <= 0 || bi <= 0 || (ai >= size && bi >= size)) continue;
                free[i] = MathF.Min(free[i], FoldMargin * ai);
                free[i + 1] = MathF.Min(free[i + 1], FoldMargin * bi);
                FoldLimited++;
            }
        }
        // Nachbarspalten nicht viel länger als eine gekürzte: sonst wechseln kurze und volle
        // Spalten ab, und der Rand des Straßengeländes wird am Hang eine Zackenlinie (Dreieck A 70/A 9).
        // Höchstens ClampTaper m mehr je m Spaltenabstand (beide Richtungen).
        if (rayFree is not null && ClampTaper > 0 && cols > 0)
        {
            float colLen = Vector2.Distance(new Vector2(pa.X, pa.Z), new Vector2(pb.X, pb.Z)) / cols;
            float step = ClampTaper * MathF.Max(colLen, 0.1f);
            for (int i = 1; i <= cols; i++) free[i] = MathF.Min(free[i], free[i - 1] + step);
            for (int i = cols - 1; i >= 0; i--) free[i] = MathF.Min(free[i], free[i + 1] + step);
        }
        // Schmale Seiten (unter NearFlat + NearBlend): Verlauf gestaucht, damit der Außenrand die
        // Rasterhöhe erreicht. Sonst endete das Straßengelände auf Fahrbahnhöhe – bei einem Damm
        // über, im Einschnitt unter dem anschließenden Füllgelände (Kante bis einige Meter).
        float flat = NearFlat, blend = NearBlend;
        if (CompressNarrow && size < NearFlat + NearBlend)
        {
            float sc = size / (NearFlat + NearBlend);
            flat *= sc; blend *= sc;
        }
        // Höhe der ersten gekürzten Reihe je Spalte: alle weiteren gekürzten Reihen bekommen dieselbe
        // (sie liegen nur 1 cm auseinander – verschiedene Höhen wären eine senkrechte Wand)
        var clampH = new float[cols + 1];
        Array.Fill(clampH, float.NaN);
        for (int j = 1; j < rowsD.Count; j++)
            for (int i = 0; i <= cols; i++)
            {
                float u = (float)i / cols;
                // gekürzte Reihen nicht exakt aufeinander (Fläche 0, Normale unbestimmt), sondern je 1 cm
                // versetzt – bei höchstens 10 Reihen reicht das bis an den fremden Rand (EdgeClear 0,1 m)
                float dd = rowsD[j];
                bool clamped = dd > free[i];
                if (clamped)
                {
                    int first = j; while (first > 1 && rowsD[first - 1] > free[i]) first--;
                    dd = free[i] + 0.01f * (j - first);
                }
                float d = edge + dd;
                Vector2 c, nrm; float x;
                float roadY = pa.Y + (pb.Y - pa.Y) * u;
                if (curve3) { var c3 = C3(u); c = new Vector2(c3.X, c3.Z); roadY = c3.Y; var tg = D3(u); nrm = new Vector2(-tg.Y, tg.X); x = 0; }
                else if (world) { c = C(u); var tg = Dn(u); nrm = new Vector2(-tg.Y, tg.X); x = 0; }
                else { x = len * u; c = a + f * x; nrm = new Vector2(-f.Y, f.X); }
                roadY += (rollA + (rollB - rollA) * u) * zSign * edge + lift;      // quer geneigt (an geneigten Prefabs): Höhe des Fahrbahnrands oder des Gehwegs
                var w = c + nrm * (zSign * d);
                float h = grid.HeightAt(w.X, w.Y);
                if (float.IsNaN(h)) continue;
                float hGrid = h;
                // erste NearFlat m auf Straßenhöhe, bis NearFlat+NearBlend m ins Raster übergehen.
                // Kurz halten: in Zwickeln zwischen zwei Straßen (Gabelung) zieht sonst jedes
                // Straßengelände zur eigenen Fahrbahnhöhe – dort, wo sich beide überlappen,
                // entsteht eine Stufe (dunkler Keil). Das Raster hält die Straßenhöhe nahe der
                // Straße ohnehin (terrain.py: core 6 m).
                // Abstand vom eigenen Rand nach dem Kürzen (dd): gekürzte Reihen liegen 1 cm auseinander
                // und müssen gleich hoch sein – mit der ungekürzten Reihenlage bekamen die äußeren
                // Reihen die Rasterhöhe, die inneren die Fahrbahnhöhe: senkrechte Wand (v79)
                float tt = Math.Clamp((dd - flat) / blend, 0, 1);
                // Prefab deutlich höher daneben (auf einem Damm, ohne eigenes Straßengelände): gerade
                // Rampe bis an seinen Rand. Sonst endete das Gelände dort 3–4 m unter dem Prefab (an der
                // Zusammenführung vor der A-70-Brücke über die Gemeindeverbindung: Mulde mit Wänden
                // neben dem Prefab). Nicht unter Brücken (prefabNear liefert dort nichts) und nicht zu
                // tieferen Prefabs (eine Kreuzung unter der A 70 zog sonst den Damm daneben herunter).
                if (prefabNear is not null && PrefabRamp)
                {
                    var (pd, ph) = prefabNear(w.X, w.Y);
                    if (!float.IsNaN(ph) && pd < GoreDist && ph - roadY >= GapMaxDh)
                    {
                        float k = Math.Clamp((GoreDist - pd) / (GoreDist - GoreFull), 0, 1);
                        float hr = roadY + (h - roadY) * tt;
                        float rj = d - edge;
                        float hg = roadY + (ph - roadY) * (rj / MathF.Max(rj + pd, 1e-3f));
                        h = hr + (hg - hr) * k;
                        PrefabRamped++;
                        goto shaped;
                    }
                }
                // tieferes Anschluss-Prefab daneben (Autobahn unter einem Weg am Hang): Böschung bis an seinen Rand hinunter, sonst
                // endete das Gelände als Wand auf oder an seinem Seitenstreifen
                if (kitNear is not null)
                {
                    var (pd, ph) = kitNear(w.X, w.Y);
                    if (!float.IsNaN(ph) && pd < GoreDist && roadY - ph >= GapMaxDh && roadY - ph < KitMaxDh)
                    {
                        float k = Math.Clamp((GoreDist - pd) / (GoreDist - GoreFull), 0, 1), hr = roadY + (h - roadY) * tt;
                        h = hr + (MathF.Min(hr, roadY + (ph - roadY) * (dd / MathF.Max(dd + pd, 1e-3f))) - hr) * k;
                        PrefabRamped++;
                        goto shaped;
                    }
                }
                if (other is not null)
                {
                    var (od, oh, ob, oa) = other(w.X, w.Y, roadY);
                    if (od < GoreDist)
                    {
                        float k = Math.Clamp((GoreDist - od) / (GoreDist - GoreFull), 0, 1), ramp = k;
                        // liegt die andere Fahrbahn überhaupt jenseits dieser Stelle? An der Flanke einer Einmündung liegen beide
                        // Arme nebeneinander; eine Rampe „dazwischen“ hielt das Gelände dort auf Fahrbahnhöhe, auch wenn der Hang
                        // dahinter abfällt (Grube von 4,6 m neben der A 70)
                        var toOther = oa - w;
                        if (OnlyBetween && Vector2.Dot(toOther, nrm * zSign) <= BetweenCos * toOther.Length())
                            ramp *= Math.Clamp((AsideNone - MathF.Abs(h - roadY)) / (AsideNone - AsideFull), 0, 1);
                        if (GapRamp && ramp > 0 && !ob && !float.IsNaN(oh) && MathF.Abs(oh - roadY) < GapMaxDh)
                        {
                            // zwischen zwei Fahrbahnen: gerade Rampe von der eigenen zur fremden Höhe.
                            // Das Gelände der anderen Straße liegt von ihrer Seite her auf derselben
                            // Ebene – keine Stufe in der Mitte (Mittelstreifen, Rampe neben der
                            // Hauptfahrbahn) und kein sichtbares Füllgelände dazwischen.
                            float hr = roadY + (h - roadY) * tt;
                            float rj = d - edge;
                            float hg = roadY + (oh - roadY) * (rj / MathF.Max(rj + od, 1e-3f));
                            h = hr + (hg - hr) * ramp;
                            GapRamped++;
                            goto shaped;
                        }
                        if (MathF.Abs(h - roadY) < GoreMaxDh)
                        {
                            // Zwickel: nahe einer anderen Straße schneller ins Raster (das beide Straßen
                            // stetig verbindet), sonst Stufe zwischen zwei Straßengeländen
                            float tg = Math.Clamp((dd - GoreFlat) / GoreBlend, 0, 1);
                            float t2 = tt + (MathF.Max(tt, tg) - tt) * k;
                            if (t2 > tt) RoadCap.RoadTerrainLowered++;
                            tt = t2;
                        }
                    }
                }
                h = roadY + (h - roadY) * tt;
                // nie steiler als MaxSlope ab dem flachen Streifen (Rest übernimmt das Füllgelände)
                if (MaxSlope > 0)
                {
                    float lim = MaxSlope * MathF.Max(0, dd - flat);
                    float dh0 = Math.Clamp(h - roadY, -lim, lim);
                    if (dh0 != h - roadY) SlopeLimited++;
                    h = roadY + dh0;
                }
            shaped:
                // ebene Fläche daneben (FlatNear): an ihrem Rand ganz auf Rasterhöhe, davor mit wachsendem Gewicht –
                // nach allen anderen Regeln (auch die Rampe zu einer Nachbarfahrbahn zog den Rand sonst vom Hof weg)
                if (FlatNear is not null)
                {
                    float fd = MathF.Max(FlatNear(w.X, w.Y) - FlatSnap, 0), wf = (1 - fd / FlatReach) * dd / MathF.Max(dd + fd, 1e-3f);
                    if (wf > 0) { h += (hGrid - h) * wf; FlatRamped++; }
                }
                if (clamped)
                {
                    if (float.IsNaN(clampH[i])) clampH[i] = h; else h = clampH[i];
                }
                h -= RoadTerrainDrop;
                var off = world
                    ? new Vector3(w.X - pa.X, h - pa.Y, w.Y - pa.Z)        // Weltachsen ab Anfangsknoten
                    : new Vector3(x, h - pa.Y, zSign * d);                 // lokal
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = off });
                n++;
            }
        return n;
    }

    /// <summary>Querneigung einer Straße an einem ihrer Knoten: Höhe je m nach rechts, in Richtung <paramref name="along"/> gesehen. Nur
    /// an geneigten Prefabs (<see cref="PrefabFootprint.Tilted"/>) ungleich 0; dazwischen dreht das Spiel gleichmäßig.</summary>
    internal static float Roll(Quaternion q, Vector3 along)
    {
        var r = Vector3.Transform(Vector3.UnitX, q); float h = MathF.Sqrt(r.X * r.X + r.Z * r.Z);
        float s = h < 1e-6f || MathF.Abs(r.Y) < 1e-4f ? 0 : r.Y / h;
        return Vector3.Dot(Vector3.Transform(-Vector3.UnitZ, q), along) < 0 ? -s : s;
    }

    /// <summary>Größte Breite, bis zu der keine Quad-Zeile umklappt (Kreuzprodukt wechselt Vorzeichen).</summary>
    internal static float FoldFreeSize(Road rd, RoadTerrain side, float zSign, float edge, Vector2? tA, Vector2? tB, Vector3? dA = null, Vector3? dB = null)
    {
        var q = side.QuadData;
        if (q.Offsets.Count == 0 || side.Size <= 0) return side.Size;
        var rowsD = RowDistances(side.Size);
        var p0 = new Vector2(rd.Node.Position.X, rd.Node.Position.Z);
        var v = new Dictionary<(int, int), Vector2>();
        foreach (var o in q.Offsets) v[(o.X, o.Y)] = p0 + new Vector2(o.Data.X, o.Data.Z);
        // Zeile 0 = Fahrbahnrand auf der Kurve
        var a = p0; var b = new Vector2(rd.ForwardNode.Position.X, rd.ForwardNode.Position.Z);
        float len = Vector2.Distance(a, b); if (len < 1e-3f) return side.Size;
        var f = (b - a) / len; var ta = tA ?? f; var tb = tB ?? f;
        var pa3 = rd.Node.Position; var pb3 = rd.ForwardNode.Position; float len3 = Vector3.Distance(pa3, pb3);
        bool curve3 = dA is not null && dB is not null && UseHermiteHeight;
        for (int i = 0; i <= q.Cols; i++)
        {
            float t = (float)i / q.Cols, t2 = t * t, t3 = t2 * t;
            Vector2 c, d;
            if (curve3)
            {
                var c3 = (2*t3-3*t2+1)*pa3 + (t3-2*t2+t)*len3*dA!.Value + (-2*t3+3*t2)*pb3 + (t3-t2)*len3*dB!.Value;
                var d3 = (6*t2-6*t)*pa3 + (3*t2-4*t+1)*len3*dA!.Value + (-6*t2+6*t)*pb3 + (3*t2-2*t)*len3*dB!.Value;
                c = new Vector2(c3.X, c3.Z); d = new Vector2(d3.X, d3.Z);
            }
            else
            {
                c = (2*t3-3*t2+1)*a + (t3-2*t2+t)*len*ta + (-2*t3+3*t2)*b + (t3-t2)*len*tb;
                d = (6*t2-6*t)*a + (3*t2-4*t+1)*len*ta + (-6*t2+6*t)*b + (3*t2-2*t)*len*tb;
            }
            d = d.LengthSquared() > 1e-8f ? Vector2.Normalize(d) : f;
            v[(i, 0)] = c + new Vector2(-d.Y, d.X) * (zSign * edge);
        }
        for (int j = 0; j < rowsD.Count - 1; j++)
            for (int i = 0; i < q.Cols; i++)
            {
                if (!v.TryGetValue((i, j), out var p00) || !v.TryGetValue((i + 1, j), out var p10) ||
                    !v.TryGetValue((i, j + 1), out var p01) || !v.TryGetValue((i + 1, j + 1), out var p11)) continue;
                var e1 = p10 - p00; var e2 = p01 - p00; var e3 = p11 - p10; var e4 = p11 - p01;
                float c1 = e1.X * e2.Y - e1.Y * e2.X, c2 = e3.X * (p10 - p11 + e3 * 0).Y; // Platzhalter
                float s1 = (e1.X * e2.Y - e1.Y * e2.X) * zSign;
                float s2 = ((p11 - p10).X * (p10 - p00).Y - (p11 - p10).Y * (p10 - p00).X) * -zSign;
                float s3 = ((p11 - p01).X * (p01 - p00).Y - (p11 - p01).Y * (p01 - p00).X) * zSign;
                // je Spalte gekürzte Reihen fallen zusammen (Fläche 0) – das ist kein Umklappen
                bool collapsed = ClampColumns && ((p01 - p00).LengthSquared() < 4e-4f || (p11 - p10).LengthSquared() < 4e-4f);
                if (collapsed) continue;
                if (s1 <= 0 || s2 <= 0 || (p11 - p01).LengthSquared() < 1e-4f || Vector2.Dot(p10 - p00, p11 - p01) <= 0)
                    return MathF.Max(0, MathF.Floor(rowsD[j]));
            }
        return side.Size;
    }

    /// <summary>Straßengelände folgt der Hermite-Höhe der Fahrbahn (aus: OSM2ETS_RT_CHORD).</summary>
    public static bool UseHermiteHeight = Environment.GetEnvironmentVariable("OSM2ETS_RT_CHORD") is null;

    /// <summary>Testvariante: A lokal ab Geländebeginn, B lokal ab Straßenmitte, C Weltachsen.</summary>
    [ThreadStatic] public static char Mode;
}
