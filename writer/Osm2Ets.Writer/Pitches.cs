// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Fußballplatz (leisure=pitch, sport=soccer) oder Hubschrauberlandeplatz (aeroway=helipad) als Rechteck wie bei
/// <see cref="BuildingEntry"/>.</summary>
public sealed class PitchEntry
{
    public string Osm { get; set; } = "";
    /// <summary>soccer oder helipad.</summary>
    public string Kind { get; set; } = "";
    public double[] Center { get; set; } = [0, 0];
    public double Length { get; set; }
    public double Width { get; set; }
    /// <summary>Richtung der Längsseite in Grad (x-z-Ebene, 0 = +x, 90 = +z).</summary>
    public double Angle { get; set; }
}

/// <summary>Laderampe (amenity=loading_dock) an einer Hauswand.</summary>
public sealed class LoadingDockEntry
{
    public string Osm { get; set; } = "";
    /// <summary>Gebäude (OSM-Kennung), an dessen Wand sie liegt.</summary>
    public string Building { get; set; } = "";
    public double[] Position { get; set; } = [0, 0];
    /// <summary>Einheitsvektor [x, z] von der Wand nach draußen.</summary>
    public double[] Out { get; set; } = [0, 1];
}

/// <summary>Modell eines Platzes (Zuordnung "pitches"): Länge (in Blickrichtung des Modells) und Breite in Originalgröße.</summary>
public sealed class PitchSpec
{
    public string Model { get; set; } = "";
    public string Look { get; set; } = "default";
    public string Variant { get; set; } = "default";
    public float Length { get; set; }
    public float Width { get; set; }
    /// <summary>So weit darf das Modell je Richtung verkleinert und vergrößert werden.</summary>
    public float MinScale { get; set; } = 1f;
    public float MaxScale { get; set; } = 1f;
    /// <summary>Höhe (m) über dem Boden.</summary>
    public float Lift { get; set; }
    public ushort ViewDistance { get; set; } = 400;

    internal void Validate(string name, List<string> errors)
    {
        StyleSpec.CheckToken(Model, $"{name}.model", errors); StyleSpec.CheckToken(Look, $"{name}.look", errors);
        StyleSpec.CheckToken(Variant, $"{name}.variant", errors);
        if (Length <= 0 || Width <= 0) errors.Add($"{name}: length und width (m) erwartet");
        if (MinScale <= 0 || MaxScale < MinScale) errors.Add($"{name}: 0 < min_scale ≤ max_scale erwartet");
    }
}

/// <summary>
/// Fußballplätze und Hubschrauberlandeplätze aus OSM: ein fertiges Modell, je Richtung so weit gestreckt, dass es das Rechteck aus OSM füllt
/// (Zuordnung "pitches", je Art mehrere Größen), auf eingeebnetem Boden. Nicht auf Straßen, Prefabs, Depots und Parkplätzen: dann etwas
/// kleiner, sonst gar nicht. Laderampen: ein abgestellter Auflieger mit dem Heck an der Wand des gesetzten Gebäudes, wo davor Platz ist.
/// Aus: OSM2ETS_NO_PITCHES=1.
/// </summary>
internal static class Pitches
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_PITCHES") != "1";
    /// <summary>Abstand (m) zum Fahrbahnrand und zur Spurmitte eines Prefabs; Höhenunterschied (m) unter dem Platz höchstens; kleinster Anteil,
    /// auf den ein Platz neben einer Straße schrumpft.</summary>
    public const float RoadClear = 1.5f, LaneClear = 5f, MaxRelief = 4f, MinShrink = 0.7f;
    /// <summary>Auflieger an der Rampe: Länge und Breite, Abstand des Hecks von der Wand, höchster Abstand der Rampe zur Wand des Modells (m).</summary>
    public const float TrailerL = 13.7f, TrailerW = 2.6f, DockGap = 0.3f, DockReach = 8f;

    public sealed record Result(int Placed, int Docks, List<string> Blocked);

    internal sealed record Around(List<(Vector2 A, Vector2 B, float Half)> Roads, List<Vector2> Lanes, List<Vector2[]> Zones)
    {
        /// <summary>Ist das Rechteck frei von Straßen, Prefab-Spuren und belegten Flächen?</summary>
        public bool Free(Yards.Box b) => !Roads.Any(s => b.Near(s.A, s.B, s.Half + RoadClear)) && !Lanes.Any(q => b.Contains(q, LaneClear))
            && !Zones.Any(z => z.Any(q => b.Contains(q)) || b.Corners().Any(q => InRing(z, q)) || Enumerable.Range(0, z.Length).Any(i => b.Hits(z[i], z[(i + 1) % z.Length], 0)));
    }

    internal static bool InRing(Vector2[] r, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
            if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
        return inside;
    }

    internal static Around Surroundings(Map map, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        var segs = new List<(Vector2, Vector2, float)>();
        foreach (var r in roads)
        {
            if (!styles.TryGetValue(r, out var st)) continue;
            for (int k = 0; k + 1 < r.Points.Count; k++)
            {
                if ((r.Runs.FirstOrDefault(x => x.From <= k && k < x.To) ?? r.Runs[^1]) is { Tunnel: true }) continue;
                var s = st[Math.Min(k, st.Length - 1)];
                segs.Add((new((float)r.Points[k][0], (float)r.Points[k][2]), new((float)r.Points[k + 1][0], (float)r.Points[k + 1][2]), s.Width / 2 + MathF.Abs(s.Offset)));
            }
        }
        return new(segs, [.. PrefabFootprint.All(map)], [.. Junctions.DepotZones.Where(z => z.Count >= 3).Select(z => z.ToArray())]);
    }

    /// <summary>Modell und Streckung (quer, längs), die ein Rechteck am besten füllen; null, wenn keins passt.</summary>
    internal static (PitchSpec Spec, float Cross, float Long)? Fit(IReadOnlyList<PitchSpec> specs, float length, float width)
    {
        (PitchSpec, float, float)? best = null; float cost = float.PositiveInfinity;
        foreach (var s in specs)
        {
            float l = length / s.Length, w = width / s.Width;
            float fl = Math.Clamp(l, s.MinScale, s.MaxScale), fw = Math.Clamp(w, s.MinScale, s.MaxScale);
            // ragt über das Rechteck hinaus: nur ein Stück
            if (fl > 1.1f * l || fw > 1.25f * w) continue;
            float c = MathF.Abs(MathF.Log(l / fl)) + MathF.Abs(MathF.Log(w / fw)) + 0.3f * MathF.Abs(MathF.Log(fl / fw)) + 0.2f * (MathF.Abs(MathF.Log(fl)) + MathF.Abs(MathF.Log(fw)));
            if (c < cost) (best, cost) = ((s, fw, fl), c);
        }
        return best;
    }

    /// <summary>Plätze setzen (nach Depots, Höfen und Parkplätzen, vor Gebäuden, Bäumen und Gelände: die halten Abstand, der Boden wird eben).</summary>
    public static Result Plan(Map map, IntermediateFile input, IReadOnlyDictionary<string, List<PitchSpec>> specs, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles)
    {
        var blocked = new List<string>(); int placed = 0;
        if (!Enabled || input.Pitches.Count == 0 || input.TerrainGrid is not { Nx: > 1, Nz: > 1 } grid) return new(0, 0, blocked);
        var around = Surroundings(map, roads, styles);
        foreach (var p in input.Pitches)
        {
            if (!specs.TryGetValue(p.Kind, out var sizes)) continue;
            float a = (float)(p.Angle * Math.PI / 180); var u = new Vector2(MathF.Cos(a), MathF.Sin(a)); var c = new Vector2((float)p.Center[0], (float)p.Center[1]);
            string? why = "kein Platz";
            for (float f = 1; f >= MinShrink && why is not null; f -= 0.05f)
            {
                if (Fit(sizes, (float)p.Length * f, (float)p.Width * f) is not { } fit) { why = "kein passendes Modell"; continue; }
                var box = new Yards.Box(c, u, fit.Spec.Length * fit.Long / 2, fit.Spec.Width * fit.Cross / 2);
                if (!around.Free(box)) { why = "kein Platz"; continue; }
                var hs = new List<float>();
                for (float x = -box.HL; x <= box.HL + 0.1f; x += MathF.Max(2, box.HL / 6))
                    for (float z = -box.HW; z <= box.HW + 0.1f; z += MathF.Max(2, box.HW / 4))
                        if (grid.HeightAt(box.C.X + u.X * x + box.V.X * z, box.C.Y + u.Y * x + box.V.Y * z) is var h && !float.IsNaN(h)) hs.Add(h);
                if (hs.Count == 0) { why = "kein Gelände"; break; }
                hs.Sort();
                // eine Böschung am Rand der Fläche zählt nur halb
                if (hs[(int)(0.9f * (hs.Count - 1))] - hs[(int)(0.1f * (hs.Count - 1))] > MaxRelief || hs[^1] - hs[0] > 2 * MaxRelief) { why = "zu steil"; break; }
                float level = hs[hs.Count / 2];
                var item = Model.Add(map, new Vector3(c.X, level - TerrainFill.FillDrop + fit.Spec.Lift, c.Y), fit.Spec.Model, fit.Spec.Variant, fit.Spec.Look);
                item.Node.Rotation = OsmBuildings.Facing(u);
                item.Scale = new Vector3(fit.Cross, 1, fit.Long);
                item.ViewDistance = fit.Spec.ViewDistance;
                Kdop.ModelBoxes[item] = (new Vector3(-fit.Spec.Width / 2, -0.5f, -fit.Spec.Length / 2), new Vector3(fit.Spec.Width / 2, 3, fit.Spec.Length / 2));
                Yards.Flats.Add(new(box, level));
                List<Vector2> zone = [.. box.Corners()];
                Junctions.DepotZones.Add(zone); around.Zones.Add([.. zone]);
                placed++; why = null;
            }
            if (why is not null) blocked.Add($"{p.Osm} {p.Kind} ({c.X:0}, {c.Y:0}): {why}");
        }
        return new(placed, 0, blocked);
    }

    /// <summary>Laderampe bis so weit (m) neben der Wand des Modells; der Auflieger steht dann so weit (m) von ihrer Ecke entfernt.</summary>
    const float DockSlip = 1.5f, DockEdge = 0.9f;
    /// <summary>Auflieger an Laderampen (nach den Gebäuden, vor dem Gelände). Das Modell eines Gebäudes ist oft etwas kleiner oder größer als sein
    /// Umriss in OSM: Die Rampe rückt an seine Wand.</summary>
    public static Result Docks(Map map, IntermediateFile input, List<RoadEntry> roads, IReadOnlyDictionary<RoadEntry, ResolvedStyle[]> styles, Func<float, float, float> terrain)
    {
        var blocked = new List<string>(); int docks = 0;
        if (!Enabled || !CarParks.HookupsEnabled || input.LoadingDocks.Count == 0) return new(0, 0, blocked);
        var around = Surroundings(map, roads, styles);
        foreach (var d in input.LoadingDocks)
        {
            var p = new Vector2((float)d.Position[0], (float)d.Position[1]); var o = Vector2.Normalize(new Vector2((float)d.Out[0], (float)d.Out[1]));
            string at = $"{d.Osm} ({p.X:0}, {p.Y:0})";
            // Wand des gesetzten Modells: das Rechteck, in das man von draußen zuerst stößt
            (Vector2 Wall, Vector2 Out, float D)? best = null;
            foreach (var (_, b) in OsmBuildings.Boxes.Where(kv => kv.Key.Split('/', 'd')[0] == d.Building))
                foreach (var (n, reach, half) in new[] { (b.Area.U, b.Area.HL, b.Area.HW), (-b.Area.U, b.Area.HL, b.Area.HW), (b.Area.V, b.Area.HW, b.Area.HL), (-b.Area.V, b.Area.HW, b.Area.HL) })
                {
                    if (Vector2.Dot(n, o) < 0.9f) continue;
                    var side = new Vector2(-n.Y, n.X); var rel = p - b.Area.C;
                    float along = Vector2.Dot(rel, side), off = Vector2.Dot(rel, n) - reach;
                    // die Wand des Modells ist oft etwas kürzer: bis DockSlip m daneben rückt der Auflieger vor das äußere Tor
                    float most = half - TrailerW / 2;
                    if (MathF.Abs(along) > most + DockSlip || MathF.Abs(off) > DockReach) continue;
                    if (MathF.Abs(along) > most) along = MathF.Sign(along) * MathF.Max(0, most - DockEdge);
                    if (best is null || MathF.Abs(off) < best.Value.D) best = (b.Area.C + n * reach + side * along, n, MathF.Abs(off));
                }
            if (best is not { } w) { blocked.Add($"{at}: kein Gebäude"); continue; }
            var box = new Yards.Box(w.Wall + w.Out * (DockGap + TrailerL / 2), w.Out, TrailerL / 2, TrailerW / 2);
            if (!around.Free(box) || OsmBuildings.Boxes.Any(kv => kv.Value.Area.Overlaps(box, 0))) { blocked.Add($"{at}: kein Platz"); continue; }
            float y = box.Corners().Append(box.C).Average(q => terrain(q.X, q.Y));
            if (float.IsNaN(y)) { blocked.Add($"{at}: kein Gelände"); continue; }
            var rear = w.Wall + w.Out * DockGap;
            var h = Hookup.Add(map, new Vector3(rear.X, y - TerrainFill.FillDrop, rear.Y), CarParks.TrailerPool);
            h.Node.Rotation = OsmBuildings.Facing(w.Out);
            h.NodeAlignment = HookupNodeAlignment.Rear;
            h.FixedSeed = true;
            Yards.Flats.Add(new(box, y));
            List<Vector2> zone = [.. box.Corners()];
            Junctions.DepotZones.Add(zone); around.Zones.Add([.. zone]);
            docks++;
        }
        return new(0, docks, blocked);
    }
}
