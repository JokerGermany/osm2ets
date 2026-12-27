using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Lkw-Parkplätze: über ausreichend große, per Straße erreichbare OSM-Parkplätze (amenity=parking, Fläche; die
/// Pipeline filtert private/unterirdische/Parkhäuser und hgv=no) ein Auslöser mit der Spielaktion
/// <c>hud_parking</c> („Parking - Large vehicles“, def/world/trigger_action.sii) – dort erscheint das
/// Parkplatz-Symbol (Rastmöglichkeit). Das frühere MapOverlay „Parking“ ist seit ETS2 1.62 veraltet und entfällt.
/// </summary>
public static class ParkingTriggers
{
    /// <summary>Mindestmaße (m) in Haupt- und Querrichtung: ein Sattelzug (rund 17 × 2,6 m) mit Rangierraum.</summary>
    public const double MinLength = 25, MinWidth = 15;
    /// <summary>Mindestfläche (m²) = Rechteck aus den Mindestmaßen (schließt schmale, schräge Formen aus).</summary>
    public const double MinArea = MinLength * MinWidth;
    /// <summary>Höchstabstand (m) einer Straße der Karte vom Parkplatzrand.</summary>
    public const double MaxRoadDist = 15;
    /// <summary>Auslöser so weit (m) nach innen versetzt.</summary>
    public const float Inset = 1f;

    public static List<string> Placed = [];
    public static List<string> Skipped = [];
    /// <summary>Straßen am Parkplatz (innen oder bis MaxRoadDist): Ziel für die Sackgassen-Netze (DeadEnds).</summary>
    public static HashSet<RoadEntry> Roads = [];
    /// <summary>Umrisse der gesetzten Parkplätze (x, z).</summary>
    public static List<List<Vector2>> Polys = [];

    /// <summary>
    /// Bogenlänge (m) ab dem Ende <paramref name="atStart"/> von <paramref name="r"/>, ab der die Straße an keinem
    /// Parkplatz mehr liegt (weiter als <paramref name="dist"/> vom Rand); 0, wenn sie dort nicht an einem liegt.
    /// </summary>
    public static bool Near(Vector2 p, float dist) => Polys.Any(pl => Inside(pl, p) || DistToPoly(pl, p) <= dist);

    public static float LeaveArc(RoadEntry r, bool atStart, float dist, float lookAhead = 150f)
    {
        // letzte Stelle (bis lookAhead m ab dem Ende), an der die Straße an einem Parkplatz liegt
        var pts = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(q => new Vector2((float)q[0], (float)q[2])).ToList();
        if (pts.Count == 0 || Polys.Count == 0) return 0;
        float acc = 0, last = 0;
        for (int i = 0; i + 1 < pts.Count && acc <= lookAhead; i++)
        {
            float len = Vector2.Distance(pts[i], pts[i + 1]);
            for (float t = 0; t <= len && acc + t <= lookAhead; t += 1f)
                if (Near(Vector2.Lerp(pts[i], pts[i + 1], len > 0 ? t / len : 0), dist)) last = acc + t;
            acc += len;
        }
        return last;
    }

    public static int Apply(Map map, List<AreaEntry> areas, List<RoadEntry> roads, Func<double, double, double>? heightAt, List<LandcoverEntry>? landcover = null)
    {
        Placed = []; Skipped = []; Roads = []; Polys = [];
        int n = 0;
        foreach (var a in areas.Where(a => a.Kind is "parking" or "parking_hgv"))
        {
            var poly = a.Points.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
            if (poly.Count > 1 && Vector2.Distance(poly[0], poly[^1]) < 0.01f) poly.RemoveAt(poly.Count - 1);
            if (poly.Count < 3) continue;
            double area = 0;
            for (int i = 0; i < poly.Count; i++) { var p = poly[i]; var q = poly[(i + 1) % poly.Count]; area += (double)p.X * q.Y - (double)q.X * p.Y; }
            bool ccw = area > 0; area = Math.Abs(area) / 2;
            // Hauptrichtung (Hauptachse der Punktwolke) und Länge darin
            var c = new Vector2(poly.Average(p => p.X), poly.Average(p => p.Y));
            double sxx = 0, szz = 0, sxz = 0;
            foreach (var p in poly) { var d = p - c; sxx += d.X * d.X; szz += d.Y * d.Y; sxz += d.X * d.Y; }
            double ang = 0.5 * Math.Atan2(2 * sxz, sxx - szz);
            var ax = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
            double len = poly.Max(p => Vector2.Dot(p - c, ax)) - poly.Min(p => Vector2.Dot(p - c, ax));
            var ay = new Vector2(-ax.Y, ax.X);
            double wid = poly.Max(p => Vector2.Dot(p - c, ay)) - poly.Min(p => Vector2.Dot(p - c, ay));
            string id = $"w{a.OsmWay}";
            if (area < MinArea || len < MinLength || wid < MinWidth) continue;
            bool rest = RestParking.Lots.Contains(a.OsmWay);      // auf einem Rastplatz schon gebaut
            if (!rest && Junctions.InDepot(c)) { Skipped.Add($"{id} (im Firmen-Depot)"); continue; }
            // erreichbar: eine Straße der Karte (keine Autobahn) innen oder höchstens MaxRoadDist vom Rand
            var at = roads.Where(r => !r.Runs.All(x => x.Highway is "motorway" or "motorway_link" or "trunk" or "trunk_link")
                && r.Points.Any(q => { var p = new Vector2((float)q[0], (float)q[2]); return Inside(poly, p) || DistToPoly(poly, p) <= MaxRoadDist; })).ToList();
            bool reach = at.Count > 0;
            if (!reach) { Skipped.Add($"{id} ({len:0} × {wid:0} m, keine Straße in {MaxRoadDist:0} m)"); continue; }
            // nach innen versetzt (Ecken entlang der Winkelhalbierenden, gekappt)
            var ins = new List<Vector3>();
            for (int i = 0; i < poly.Count; i++)
            {
                var prev = poly[(i - 1 + poly.Count) % poly.Count]; var cur = poly[i]; var next = poly[(i + 1) % poly.Count];
                var d1 = Vector2.Normalize(cur - prev); var d2 = Vector2.Normalize(next - cur);
                // nach innen: bei CCW (x rechts, z unten → im Bild Uhrzeigersinn) links der Richtung
                Vector2 In(Vector2 d) => ccw ? new Vector2(-d.Y, d.X) : new Vector2(d.Y, -d.X);
                var bis = In(d1) + In(d2);
                float bl = bis.Length();
                var off = bl > 1e-3f ? bis / bl * MathF.Min(Inset / MathF.Max(bl / 2, 0.35f), 3 * Inset) : Vector2.Zero;
                var p2 = cur + off;
                if (!Inside(poly, p2)) p2 = cur;
                float y = heightAt is null ? 0 : (float)heightAt(p2.X, p2.Y);
                ins.Add(new Vector3(p2.X, y, p2.Y));
            }
            // Ziel für die Sperrbaken nur über Netzstraßen – eine Sichtstraße (role visible), die am Platz vorbei
            // ins Nichts führt, ist kein Weg zum Parkplatz
            Roads.UnionWith(at.Where(r => r.Role != "visible"));
            Polys.Add(poly);
            var tr = Trigger.Add(map, ins);
            tr.Actions.Add(new TriggerAction { Name = new Token("hud_parking") });
            // Kein MapOverlay „Parking“ mehr: ETS2 1.62 meldet es als veraltet („use appropriate parking trigger
            // instead“) – das Symbol kommt vom Auslöser hud_parking
            // Platz sichtbar machen: Geländematerial Schotter (Landcover-Art „parking“)
            // – nur wo kein Pkw-Parkplatz (CarParks) schon den Belag aus surface=* gelegt hat
            if (!rest && landcover?.Any(e => e.Osm == $"carpark{a.OsmWay}") != true) landcover?.Add(new LandcoverEntry { Osm = id, Kind = "parking", Outer = a.Points.Select(p => new[] { p[0], p[1] }).ToList() });
            Placed.Add($"{id} ({area:0} m², {len:0} × {wid:0} m)");
            n++;
        }
        return n;
    }

    static bool Inside(List<Vector2> poly, Vector2 p)
    {
        bool c = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
        return c;
    }

    static double DistToPoly(List<Vector2> poly, Vector2 p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            var ab = b - a; float l2 = ab.LengthSquared();
            float t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
            best = Math.Min(best, Vector2.Distance(p, a + ab * t));
        }
        return best;
    }
}
