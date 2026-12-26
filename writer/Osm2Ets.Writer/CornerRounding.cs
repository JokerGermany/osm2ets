using System.Numerics;

namespace Osm2Ets.Writer;

/// <summary>
/// Rundet Ecken in grob gezeichneten OSM-Linien von Autobahnen, Kraftfahrstraßen und ihren
/// Rampen: statt eines Knicks am OSM-Knoten ein Kreisbogen (Punkte alle <see cref="Step"/> m).
/// Sonst zeigt ETS2 an jedem OSM-Knoten einen sichtbaren Knick im Fahrbahnrand.
/// </summary>
public static class CornerRounding
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_ROUND") is null;
    public const float MinTurnDeg = 1.0f, Step = 8f;
    public const float RadiusMain = 1500f, RadiusLink = 400f;

    public static int Apply(List<RoadEntry> roads)
    {
        if (!Enabled) return 0;
        int corners = 0;
        foreach (var r in roads)
        {
            if (r.Points.Count < 3 || r.Runs.Count == 0) continue;
            bool main = r.Runs.All(x => x.Highway is "motorway" or "trunk");
            bool link = r.Runs.All(x => x.Highway is "motorway" or "trunk" or "motorway_link" or "trunk_link");
            if (!link) continue;
            corners += Round(r, main ? RadiusMain : RadiusLink, Step);
        }
        return corners;
    }

    /// <summary>Aus: OSM2ETS_NO_CORNERS=1.</summary>
    public static bool UseCorners = Environment.GetEnvironmentVariable("OSM2ETS_NO_CORNERS") != "1";
    /// <summary>Radius (m) an Ecken der übrigen Straßen: befahrbare und Sichtstücke.</summary>
    public const float RadiusDriven = 14f, RadiusSight = 10f, RadiusWide = 20f;
    /// <summary>So weit (m) neben der Verbindung seiner Nachbarn liegt ein Eckpunkt mindestens: Das Spiel legt die Kurve durch die Punkte in
    /// Richtung dieser Verbindung, und das lange Stück daneben schwänge um ein Siebtel davon nach außen.</summary>
    public const float CornerHeight = 10f;

    /// <summary>Auch zwischen einer langen und einer kurzen Geraden (Versatz um zwei Ecken): Biegt die Straße um mindestens so viel Grad ab und
    /// schwänge das lange Stück mehr als <see cref="SwingMost"/> m neben seine Linie, wird gerundet; das kurze muss für einen Bogen reichen.</summary>
    public const float SwingTurn = 60f, SwingMost = 2f, SwingShort = 5f;
    static bool Swings(Vector2 a, Vector2 b, Vector2 c)
    {
        float l1 = Vector2.Distance(a, b), l2 = Vector2.Distance(b, c); if (MathF.Min(l1, l2) < SwingShort) return false;
        float th = MathF.Acos(Math.Clamp(Vector2.Dot(b - a, c - b) / (l1 * l2), -1, 1));
        return th >= SwingTurn * MathF.PI / 180 && MathF.Max(l1, l2) * MathF.Sin(th / 2) * 4 / 27 > SwingMost;       // Ausschlag der Hermite-Kurve
    }

    /// <summary>
    /// Scharfe Ecken zwischen langen Geraden an allen übrigen Straßen (Service-Weg um ein Gebäude, Feldweg um ein Feld): Ohne Punkte daneben
    /// schwingt die Straße im Spiel vor und hinter der Ecke bis zu 13 m neben ihre Linie. Ein enger Bogen hält sie darauf. Punkte, an denen
    /// eine andere Straße hängt, bleiben.
    /// </summary>
    public static int Corners(List<RoadEntry> roads)
    {
        if (!UseCorners) return 0;
        static (int, int) Key(double[] p) => ((int)Math.Round(p[0] * 2), (int)Math.Round(p[2] * 2));
        var used = new Dictionary<(int, int), int>();
        foreach (var r in roads) foreach (var k in r.Points.Select(Key).Distinct()) used[k] = used.GetValueOrDefault(k) + 1;
        int corners = 0;
        foreach (var r in roads)
        {
            if (r.Points.Count < 3 || r.Runs.Count == 0 || MapWriter.IsRail(r) || r.Runs.Any(x => x.Highway is "motorway" or "trunk" or "motorway_link" or "trunk_link")) continue;
            var pts = r.Points;
            bool Sharp(int i)
            {
                Vector2 a = P(pts[i - 1]), b = P(pts[i]), c = P(pts[i + 1]), ac = c - a; float l = ac.Length();
                return used[Key(pts[i])] == 1 && l > 0.1f && (MathF.Abs((b.X - a.X) * ac.Y - (b.Y - a.Y) * ac.X) / l > CornerHeight || Swings(a, b, c));
            }
            corners += Round(r, r.Runs.Any(x => x.Lanes is >= 3) ? RadiusWide : r.Role == MappingConfig.VisibleRole ? RadiusSight : RadiusDriven, 4, Sharp, 150, r.Runs.Any(x => x.Service == "parking_entry"));
        }
        return corners;
    }

    /// <summary>Gerade ab dieser Länge (m) neben einem Bogen bekommt so weit (m) hinter ihm einen eigenen Punkt.</summary>
    public const float HoldLong = 25f, HoldAt = 6f;

    /// <summary>Ecken einer Linie runden: gewünschter Radius <paramref name="R"/>, höchstens knapp die halbe Nachbarstrecke
    /// als Tangente, Punkte etwa alle <paramref name="step"/> m.</summary>
    /// <param name="which">Nur diese Punkte, auch wo ein neuer Abschnitt beginnt (nicht an Brücken und Tunneln).</param>
    /// <param name="maxTurn">Schärfere Ecken (Grad) bleiben.</param>
    /// <param name="hold">Lange Geraden neben den Bögen festhalten (<see cref="HoldLong"/>); nur an Straßen mit Parkplatzeinfahrt, wo daneben
    /// Stellplätze und Nachbarwege liegen – anderswo verschöbe es Kreuzungen, die schon passen.</param>
    public static int Round(RoadEntry r, float R, float step, Func<int, bool>? which = null, float maxTurn = 90, bool hold = false)
    {
        int corners = 0;
        var pts = r.Points;
        var outPts = new List<double[]> { pts[0] };
        var map = new int[pts.Count];            // alter Index -> neuer Index
        map[0] = 0;
        var fixedIdx = new HashSet<int>(r.Runs.SelectMany(x => new[] { x.From, x.To }));
        for (int i = 1; i < pts.Count - 1; i++)
        {
            // Laufgrenzen (Brücken, Spurwechsel, Kreuzungspunkte) und Brücken/Tunnel unverändert
            var run = r.Runs.FirstOrDefault(x => x.From <= i && i < x.To) ?? r.Runs[^1];
            if (fixedIdx.Contains(i) && (which is null || r.Runs.Any(x => x.To == i && (x.Bridge || x.Tunnel))) || run.Bridge || run.Tunnel)
            { map[i] = outPts.Count; outPts.Add(pts[i]); continue; }
            var a = P(pts[i - 1]); var b = P(pts[i]); var c = P(pts[i + 1]);
            float l1 = Vector2.Distance(a, b), l2 = Vector2.Distance(b, c);
            if (l1 < 1e-3f || l2 < 1e-3f) { map[i] = outPts.Count; outPts.Add(pts[i]); continue; }
            var u1 = (b - a) / l1; var u2 = (c - b) / l2;
            float th = MathF.Acos(Math.Clamp(Vector2.Dot(u1, u2), -1, 1));
            if (th * 180 / MathF.PI < MinTurnDeg || th > maxTurn * MathF.PI / 180 || which?.Invoke(i) == false)
            { map[i] = outPts.Count; outPts.Add(pts[i]); continue; }
            // Tangentenlänge: Wunschradius, höchstens knapp die halbe Nachbarstrecke
            float t = MathF.Min(R * MathF.Min(MathF.Tan(th / 2), 1.5f), 0.45f * MathF.Min(l1, l2));
            if (t < 2f) { map[i] = outPts.Count; outPts.Add(pts[i]); continue; }
            var p0 = b - u1 * t; var p2 = b + u2 * t;
            double y0 = pts[i][1] + (pts[i - 1][1] - pts[i][1]) * t / l1;
            double y2 = pts[i][1] + (pts[i + 1][1] - pts[i][1]) * t / l2;
            int m = Math.Max(2, (int)MathF.Ceiling(2 * t / step));
            // lange Gerade neben dem Bogen: ein Punkt auf ihr, sonst wölbt der Rest der Drehung am letzten Bogenpunkt sie auf ganzer Länge
            void Hold(Vector2 u, float l, int o)
            {
                if (!hold || l - t < HoldLong) return;
                var q = b + u * (t + HoldAt); outPts.Add([q.X, pts[i][1] + (pts[o][1] - pts[i][1]) * (t + HoldAt) / l, q.Y]);
            }
            Hold(-u1, l1, i - 1);
            int mid = -1;
            for (int j = 0; j <= m; j++)
            {
                float s = (float)j / m;
                // quadratische Bézierkurve p0–b–p2 (berührt beide Geraden tangential)
                var q = (1 - s) * (1 - s) * p0 + 2 * (1 - s) * s * b + s * s * p2;
                double y = (1 - s) * (1 - s) * y0 + 2 * (1 - s) * s * pts[i][1] + s * s * y2;
                if (j == m / 2) mid = outPts.Count;
                outPts.Add([q.X, y, q.Y]);
            }
            Hold(u2, l2, i + 1);
            map[i] = mid;
            corners++;
        }
        map[^1] = outPts.Count;
        outPts.Add(pts[^1]);
        if (outPts.Count == pts.Count) return corners;
        foreach (var x in r.Runs) { x.From = map[x.From]; x.To = map[x.To]; }
        r.Points = outPts;
        return corners;
    }

    private static Vector2 P(double[] p) => new((float)p[0], (float)p[2]);
}
