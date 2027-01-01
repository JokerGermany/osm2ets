using System.Globalization;
using System.Numerics;
using System.Reflection;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Begrenzungskörper (k-DOP) aller Karten-Items. TruckLib schreibt nur Platzhalter (eine Box von 1 bis 2 m am
/// Kartenursprung); richtig berechnet sie sonst erst der Editor mit „Map → Recompute map“. Das Spiel fragt mit ihnen
/// ab, was in Sichtweite liegt („vis_query“ im Log) – ohne den Editor-Schritt ist die Karte aus der ZIP nicht so
/// geladen, wie sie gemeint ist.
/// Format laut den Editor-Karten acker, wald, feldwege und autobahnauffahrt: fünf Achsen x, y, z, (x+z)/2, (x−z)/2;
/// die Diagonalen leitet der Editor aus den Ecken der achsparallelen Box ab. Hier ebenso, die achsparallele Box aus
/// Knoten, Kurvenbogen, Geländeseiten bzw. Modellmaßen mit großzügigen Rändern: zu groß kostet beim
/// Abfragen nur Rechenzeit, zu klein ließe Teile vorzeitig verschwinden. Die Ränder sind an den Editor-Karten geprüft
/// (Befehl <c>kdopcheck</c>: die Editor-Box muss in unserer liegen).
/// </summary>
public static class Kdop
{
    private static readonly PropertyInfo? KdopProp =
        typeof(MapItem).GetProperty("Kdop", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo? NodesMethod =
        typeof(MapItem).GetMethod("GetItemNodes", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>Ausbuchtung des Kurvenbogens zwischen zwei Knoten, als Anteil der Sehne.</summary>
    public const float Bulge = 0.25f;

    /// <summary>Box im Modellraum (vor Skalierung) je gesetztem Modell – von den Stellen, die Modelle setzen
    /// (Bäume).</summary>
    public static readonly Dictionary<Model, (Vector3 Min, Vector3 Max)> ModelBoxes = [];

    /// <summary>Hülle je Prefab in Spielkoordinaten (Kreuzungen).</summary>
    public static readonly Dictionary<Prefab, (Vector3 Min, Vector3 Max)> PrefabBoxes = [];

    public static void Reset() { ModelBoxes.Clear(); PrefabBoxes.Clear(); }

    /// <summary>Kann TruckLib-intern auf die Begrenzungskörper zugegriffen werden (Reflection)?</summary>
    public static bool Available => KdopProp is not null && NodesMethod is not null;

    public static KdopBounds? Get(MapItem it) => KdopProp?.GetValue(it) as KdopBounds;

    public static List<INode> NodesOf(MapItem it) =>
        NodesMethod?.Invoke(it, null) is IEnumerable<INode> e ? e.Where(n => n is not null).ToList() : [];

    /// <summary>Setzt die Begrenzungskörper aller Items. Rückgabe: Zahl der gesetzten, −1 ohne Zugriff.</summary>
    public static int Apply(Map map)
    {
        if (!Available) return -1;
        int n = 0;
        foreach (var it in map.MapItems.Values)
        {
            if (Get(it) is not { } k || Box(it) is not { } b) continue;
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
    /// nach Osten) oder im lokalen System des Stücks (x entlang, z quer) – daher ohne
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
    public static (Vector3 Lo, Vector3 Hi)? Box(MapItem it)
    {
        var nodes = NodesOf(it);
        var a = new Acc();
        foreach (var nd in nodes) a.Add(nd.Position);
        if (!a.Any) return null;
        switch (it)
        {
            case Road r:
            {
                // Fahrbahn und Bankett liegen höchstens 10 m neben der Vorlagenlinie; darunter Platz für Brücken
                float around = 10f + Bulge * Chord(r.Node, r.ForwardNode);
                a.AddH(r.Node.Position, around);
                a.AddH(r.ForwardNode.Position, around);
                AddSide(ref a, r.Node, r.ForwardNode, r.Left?.Terrain, around, exact: true);
                AddSide(ref a, r.Node, r.ForwardNode, r.Right?.Terrain, around, exact: true);
                a.Pad(0f, 60f, 40f);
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
            case Prefab p when PrefabBoxes.TryGetValue(p, out var pb):
                a.Add(pb.Min); a.Add(pb.Max);
                foreach (var side in p.PrefabNodes)
                    foreach (var o in side.Terrain?.QuadData?.Offsets ?? []) a.Add(p.Nodes[0].Position + o.Data);
                a.Pad(3f, 30f, 40f);
                break;
            case Model m:
                if (ModelBoxes.TryGetValue(m, out var mb))
                {
                    ModelBox(ref a, m, mb);
                    a.Pad(1f, 1f, 1f);
                }
                else a.Pad(50, 60, 60);
                break;
            case Sign:
                a.Pad(10, 60, 10);      // Brückenstützen
                break;
            case Curve c:
                a.Pad(10 + Bulge * Chord(c.Node, c.ForwardNode), 20, 45);
                break;
            default:
                a.Pad(20, 30, 30);
                break;
        }
        return (a.Lo, a.Hi);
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
    public static List<string> Check(Map map, float tol = 0.5f)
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
                if (Get(it) is not { } k || Box(it) is not { } b) continue;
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
                if (d > worstD) { worstD = d; worst = string.Create(inv, $"{axis} {d:0.0} m bei {it.Uid:X} ({(it is Model mo ? mo.Name.ToString() : "")})"); }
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
