using System.Globalization;
using System.Numerics;
using System.Reflection;
using TruckLib.Models.Ppd;
using TruckLib.ScsMap;
using Sign = TruckLib.ScsMap.Sign;

namespace Osm2Ets.Writer;

/// <summary>
/// Begrenzungskörper (k-DOP) aller Karten-Items. TruckLib schreibt nur Platzhalter (eine Box von 1 bis 2 m am
/// Kartenursprung); richtig berechnet sie sonst erst der Editor mit „Map → Recompute map“. Das Spiel fragt mit ihnen
/// ab, was in Sichtweite liegt („vis_query“ im Log) – ohne den Editor-Schritt ist die Karte aus der ZIP nicht so
/// geladen, wie sie gemeint ist.
/// Format laut den Editor-Karten acker, wald, feldwege und autobahnauffahrt: fünf Achsen x, y, z, (x+z)/2, (x−z)/2;
/// die Diagonalen leitet der Editor aus den Ecken der achsparallelen Box ab. Hier ebenso, die achsparallele Box aus
/// Knoten, Kurvenbogen, Geländeseiten, .ppd-Punkten bzw. Modellmaßen mit großzügigen Rändern: zu groß kostet beim
/// Abfragen nur Rechenzeit, zu klein ließe Teile vorzeitig verschwinden. Die Ränder sind an den Editor-Karten geprüft
/// (Befehl <c>kdopcheck</c>: die Editor-Box muss in unserer liegen).
/// </summary>
public static class Kdop
{
    private static readonly PropertyInfo? KdopProp =
        typeof(MapItem).GetProperty("Kdop", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? NodesMethod =
        typeof(MapItem).GetMethod("GetItemNodes", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>Halbe Fahrbahnbreite samt Bankett/Leitplanke, großzügig (Autobahn-Richtungsfahrbahn ≈ 7–8 m).</summary>
    public const float RoadHalfWidth = 16f;
    /// <summary>Ausbuchtung des Kurvenbogens zwischen zwei Knoten, als Anteil der Sehne.</summary>
    public const float Bulge = 0.25f;

    /// <summary>Box im Modellraum (vor Skalierung) je gesetztem Modell – von den Stellen, die Modelle setzen
    /// (Gebäude aus dem Katalog, Bäume).</summary>
    public static readonly Dictionary<Model, (Vector3 Min, Vector3 Max)> ModelBoxes = [];

    /// <summary>Stützen unter Brücken: reichen von ihrem Knoten bis zu 50 m hinunter.</summary>
    public static readonly HashSet<Sign> Pillars = [];

    public static void Reset() { ModelBoxes.Clear(); Pillars.Clear(); }

    /// <summary>Kann TruckLib-intern auf die Begrenzungskörper zugegriffen werden (Reflection)?</summary>
    public static bool Available => KdopProp is not null && NodesMethod is not null;

    public static KdopBounds? Get(MapItem it) => KdopProp?.GetValue(it) as KdopBounds;

    public static List<INode> NodesOf(MapItem it) =>
        NodesMethod?.Invoke(it, null) is IEnumerable<INode> e ? e.Where(n => n is not null).ToList() : [];

    /// <summary>Setzt die Begrenzungskörper aller Items. Rückgabe: Zahl der gesetzten, −1 ohne Zugriff.</summary>
    public static int Apply(Map map, Func<Prefab, PrefabDescriptor?>? ppdOf = null)
    {
        if (!Available) return -1;
        int n = 0;
        foreach (var it in map.MapItems.Values)
        {
            if (Get(it) is not { } k || Box(it, ppdOf) is not { } b) continue;
            Set(k, b.Lo, b.Hi);
            n++;
        }
        return n;
    }

    public static void Set(KdopBounds k, Vector3 lo, Vector3 hi)
    {
        k.Minimums[0] = lo.X; k.Maximums[0] = hi.X;
        k.Minimums[1] = lo.Y; k.Maximums[1] = hi.Y;
        k.Minimums[2] = lo.Z; k.Maximums[2] = hi.Z;
        k.Minimums[3] = (lo.X + lo.Z) / 2; k.Maximums[3] = (hi.X + hi.Z) / 2;
        k.Minimums[4] = (lo.X - hi.Z) / 2; k.Maximums[4] = (hi.X - lo.Z) / 2;
    }

    private struct Acc
    {
        public Vector3 Lo, Hi;
        public bool Any;
        public void Add(Vector3 p)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) return;
            if (!Any) { Lo = Hi = p; Any = true; }
            else { Lo = Vector3.Min(Lo, p); Hi = Vector3.Max(Hi, p); }
        }
        public void Pad(float h, float down, float up)
        {
            Lo -= new Vector3(h, down, h);
            Hi += new Vector3(h, up, h);
        }
        /// <summary>Punkt mit waagrechtem Rand (Quadrat ± h um p).</summary>
        public void AddH(Vector3 p, float h)
        {
            Add(p - new Vector3(h, 0, h));
            Add(p + new Vector3(h, 0, h));
        }
    }

    private static float Chord(INode a, INode b) => Vector3.Distance(a.Position, b.Position);

    private static float Size(EdgeTerrain? t) => t is null ? 0f : MathF.Max(0f, t.Size);

    /// <summary>
    /// Gelände einer Seite in die Box: geformtes Gelände über die Quad-Ecken (Offsets = Lage zum ersten Knoten),
    /// sonst über die Geländebreite um die Knoten. Die Offsets stehen je nach Stelle in Weltachsen (Geländestreifen
    /// nach Osten, ShapeRoadSide Modus C/D) oder im lokalen System des Stücks (x entlang, z quer) – daher ohne
    /// <paramref name="exact"/> ein Kreis um den ersten Knoten mit der größten waagrechten Reichweite der Offsets,
    /// der beide Lesarten abdeckt. Liefert die Höhenspanne der Quad-Ecken mit.
    /// </summary>
    private static void AddSide(ref Acc a, INode first, INode second, EdgeTerrain? t, float around, bool exact)
    {
        float size = Size(t);
        if (size <= 0) return;
        var origin = first.Position;
        var q = t!.QuadData;
        if (q?.Offsets is { Count: > 0 } offs)
        {
            if (exact)
                foreach (var o in offs) a.AddH(origin + o.Data, 3f);
            else
            {
                float reach = 0;
                foreach (var o in offs)
                {
                    reach = MathF.Max(reach, MathF.Sqrt(o.Data.X * o.Data.X + o.Data.Z * o.Data.Z));
                    a.Add(new Vector3(origin.X, origin.Y + o.Data.Y, origin.Z));
                }
                a.AddH(origin, reach + 3f);
            }
            // alle Ecken außer Reihe 0 (am Rand der Fahrbahn) belegt: das Gelände steht vollständig in den Offsets;
            // sonst liegen die übrigen Ecken dort, wo das Spiel sie aus Breite und Profil setzt (Editor-Karte acker)
            if (offs.Count >= (q.Cols + 1) * q.Rows) return;
        }
        // ohne Quads: Geländebreite um beide Knoten (Editor-Karte acker: bis 1,5 m darüber hinaus)
        a.AddH(first.Position, around + size + 3f);
        a.AddH(second.Position, around + size + 3f);
    }

    private static Vector2 XZ(Vector3 v) => new(v.X, v.Z);

    /// <summary>Achsparallele Box eines Items (Spielkoordinaten) oder null ohne Knoten.</summary>
    public static (Vector3 Lo, Vector3 Hi)? Box(MapItem it, Func<Prefab, PrefabDescriptor?>? ppdOf = null)
    {
        var nodes = NodesOf(it);
        var a = new Acc();
        foreach (var nd in nodes) a.Add(nd.Position);
        if (!a.Any) return null;
        switch (it)
        {
            case Road r:
            {
                float bulge = Bulge * Chord(r.Node, r.ForwardNode);
                a.AddH(r.Node.Position, RoadHalfWidth + bulge);
                a.AddH(r.ForwardNode.Position, RoadHalfWidth + bulge);
                AddSide(ref a, r.Node, r.ForwardNode, r.Left?.Terrain, RoadHalfWidth + bulge, exact: false);
                AddSide(ref a, r.Node, r.ForwardNode, r.Right?.Terrain, RoadHalfWidth + bulge, exact: false);
                // senkrecht großzügig: Brückenpfeiler, Böschungen, Bäume am Rand (Editor-Karten: bis 15 m unter
                // dem tieferen Knoten, bis 19 m darüber)
                a.Pad(0f, 60f + bulge, 40f + bulge);
                break;
            }
            case Terrain t:
            {
                float bulge = Bulge * Chord(t.Node, t.ForwardNode);
                // Geländestreifen aus TerrainFill laufen genau nach Osten: Offsets dann in Weltachsen
                var d = t.ForwardNode.Position - t.Node.Position;
                bool east = d.X > 0 && MathF.Abs(d.Z) < 0.01f;
                a.AddH(t.Node.Position, 3f + bulge);
                a.AddH(t.ForwardNode.Position, 3f + bulge);
                AddSide(ref a, t.Node, t.ForwardNode, t.Left?.Terrain, 3f + bulge, east);
                AddSide(ref a, t.Node, t.ForwardNode, t.Right?.Terrain, 3f + bulge, east);
                a.Pad(0f, 30f + bulge, 40f + bulge);
                break;
            }
            case Prefab p:
                PrefabBox(ref a, p, ppdOf);
                break;
            case Model m:
                if (ModelBoxes.TryGetValue(m, out var mb))
                {
                    ModelBox(ref a, m, mb);
                    a.Pad(1f, 1f, 1f);
                }
                else a.Pad(50, 60, 60);
                break;
            case Curve c:
                a.Pad(10 + Bulge * Chord(c.Node, c.ForwardNode), 20, 45);
                break;
            case Buildings b:
                a.Pad(25 + Bulge * Chord(b.Node, b.ForwardNode), 20, 50);
                break;
            case Sign s:
                a.Pad(20, Pillars.Contains(s) ? 60 : 20, 20);
                break;
            case CityArea ca:
                a.Pad(MathF.Max(ca.Width, ca.Height) + 10, 50, 50);
                break;
            case TrafficArea or Trigger or MapArea:
                a.Pad(5, 110, 110);
                break;
            default:
                a.Pad(20, 30, 30);
                break;
        }
        return (a.Lo, a.Hi);
    }

    private static void PrefabBox(ref Acc a, Prefab p, Func<Prefab, PrefabDescriptor?>? ppdOf)
    {
        float terr = 0f;
        if (p.PrefabNodes is { } pn) foreach (var n in pn) terr = MathF.Max(terr, Size(n?.Terrain));
        var d = ppdOf?.Invoke(p) ?? PrefabFootprint.Descriptor(p);
        if (d is not null)
        {
            var local = new List<Vector2>();
            foreach (var n in d.Nodes) local.Add(XZ(n.Position));
            foreach (var c in d.NavCurves) { local.Add(XZ(c.StartPosition)); local.Add(XZ(c.EndPosition)); }
            foreach (var mp in d.MapPoints) local.Add(XZ(mp.Position));
            foreach (var sp in d.SpawnPoints) local.Add(XZ(sp.Position));
            foreach (var tp in d.TriggerPoints) local.Add(XZ(tp.Position));
            foreach (var s in d.Semaphores) local.Add(XZ(s.Position));
            if (PrefabFootprint.ToWorld(p, d, local) is { } world)
            {
                float y = (a.Lo.Y + a.Hi.Y) / 2;
                foreach (var w in world) a.Add(new Vector3(w.X, y, w.Y));
                a.Pad(40 + terr, 40 + terr / 2, 40 + terr / 2);
                return;
            }
        }
        // ohne .ppd oder ohne passende Knoten: großzügig um die Knoten
        a.Pad(80 + terr, 40 + terr / 2, 40 + terr / 2);
    }

    private static void ModelBox(ref Acc a, Model m, (Vector3 Min, Vector3 Max) b)
    {
        var s = m.Scale;
        if (s == Vector3.Zero) s = Vector3.One;
        var q = m.Node.Rotation;
        var p = m.Node.Position;
        for (int i = 0; i < 8; i++)
        {
            var c = new Vector3((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z) * s;
            a.Add(p + Vector3.Transform(c, q));
        }
    }

    /// <summary>
    /// Prüft unsere Boxen an einer im Editor nachgerechneten Karte: je Item muss die Editor-Box (achsparallel, Achsen
    /// 0–2) in unserer liegen (Toleranz <paramref name="tol"/> m). Rückgabe: Zeilen je Item-Typ.
    /// </summary>
    public static List<string> Check(Map map, Func<Prefab, PrefabDescriptor?>? ppdOf, float tol = 0.5f)
    {
        var lines = new List<string>();
        if (!Available) { lines.Add("kein Zugriff auf die Begrenzungskörper (TruckLib-Version?)"); return lines; }
        var inv = CultureInfo.InvariantCulture;
        foreach (var g in map.MapItems.Values.GroupBy(i => i.GetType().Name).OrderBy(g => g.Key))
        {
            int n = 0, ok = 0, placeholder = 0;
            double ratio = 0;
            string worst = "";
            float worstD = 0;
            foreach (var it in g)
            {
                if (Get(it) is not { } k || Box(it, ppdOf) is not { } b) continue;
                var eLo = new Vector3(k.Minimums[0], k.Minimums[1], k.Minimums[2]);
                var eHi = new Vector3(k.Maximums[0], k.Maximums[1], k.Maximums[2]);
                if (eHi.X - eLo.X <= 1.01f && eLo.X >= 0.99f && eLo.X <= 1.01f) { placeholder++; continue; }
                n++;
                float d = 0; string axis = "";
                void Cmp(float mine, float ed, string ax, bool low)
                {
                    float over = low ? mine - ed : ed - mine;
                    if (over > d) { d = over; axis = ax; }
                }
                Cmp(b.Lo.X, eLo.X, "x-", true); Cmp(b.Hi.X, eHi.X, "x+", false);
                Cmp(b.Lo.Y, eLo.Y, "y-", true); Cmp(b.Hi.Y, eHi.Y, "y+", false);
                Cmp(b.Lo.Z, eLo.Z, "z-", true); Cmp(b.Hi.Z, eHi.Z, "z+", false);
                if (d <= tol) ok++;
                if (d > worstD) { worstD = d; worst = string.Create(inv, $"{axis} {d:0.0} m bei {it.Uid:X} ({(it is Model mo ? mo.Name.ToString() : it is Prefab pf ? pf.Model.ToString() : it is Road rd ? rd.RoadType.ToString() : "")})"); }
                float ea = MathF.Max(1f, (eHi.X - eLo.X) * (eHi.Z - eLo.Z)), ma = (b.Hi.X - b.Lo.X) * (b.Hi.Z - b.Lo.Z);
                ratio += ma / ea;
            }
            if (n == 0 && placeholder == 0) continue;
            string area = n > 0 ? string.Create(inv, $", Fläche im Mittel {ratio / n:0.0}×") : "";
            string ph = placeholder > 0 ? $", {placeholder} Platzhalter" : "";
            string gap = worstD > tol ? $", größte Lücke {worst}" : "";
            lines.Add($"{g.Key,-14} {n,6} geprüft, {ok,6} enthalten{area}{ph}{gap}");
        }
        return lines;
    }
}
