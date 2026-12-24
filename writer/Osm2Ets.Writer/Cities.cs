// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Städtenamen auf der Weltkarte. Das Spiel zeigt Städte, für die die Karte eine Stadtfläche (CityArea, „auf der
/// Karte anzeigen“) enthält und deren Stadt-Token in /def/city… definiert ist (laut ProMods-Forum beides nötig).
/// osm2ets setzt je Ort eine Fläche und schreibt die Definitionen in eine eigene Datei def/city.&lt;karte&gt;.sii
/// (SCS-Vorgabe für Mods: "&lt;Basisname&gt;.&lt;mod-id&gt;.sii"). Aufbau wie in den SCS-Daten (/def/city/*.sui,
/// kleinste Form z. B. almaraz.sui: city_name, city_name_localized, country, population, je 8 map_x/y_offsets);
/// city_name_localized ist hier der Name selbst (ohne @@…@@ gibt es keinen Übersetzungsschlüssel – ungeprüft,
/// ob das Spiel ihn so anzeigt). Stadt-Token mit Vorsilbe, damit keine SCS-Stadt überschrieben wird.
/// Orte: OSM place=city/town/village mit Namen, an denen es etwas gibt (<see cref="Need"/>) zu denen man fahren kann oder deren Ortstafel man passiert; dazu Orte, die nur über ihre
/// Ortstafeln bekannt sind (place-Knoten außerhalb des Ausschnitts): Mitte ihres Gebiets „innerorts“.
/// </summary>
public static class Cities
{
    public sealed record City(string Name, string Kind, int? Population, Vector2 At, string Source)
    {
        /// <summary>Größere Orte ziehen weiter: Entfernungen zu ihnen zählen durch diesen Wert geteilt.</summary>
        public float Pull { get; init; } = 1f;
        public float Rank(Vector2 p) => Vector2.Distance(At, p) / Pull;
    }

    /// <summary>Etwas, das eine Stadt braucht (Firma, Garage, Tankstelle): Lage und Prefab. Je Stadt gibt es jedes Firmen-Prefab nur einmal
    /// (Unit; null = egal).</summary>
    public readonly record struct Need(Vector2 At, string? Unit);

    public sealed class Result
    {
        public List<(string Token, City City)> Placed = [];
        public int Far, NoKind, Duplicate, ByNeed, BySign;
    }

    // Kartenversatz der Beschriftung je Zoomstufe – wie bei kleinen SCS-Städten (almaraz.sui)
    static readonly int[] MapX = [0, 0, 0, -10, -30, -30, -30, -30];
    static readonly int[] MapY = [0, 0, -50, -28, -30, -30, -25, -25];

    public static Result Apply(Map map, List<City> candidates, CitySpec spec, IEnumerable<Need>? needs = null, Func<Road, bool>? drivable = null, IEnumerable<City>? passed = null)
    {
        var res = new Result();
        // Straßen des Navi-Netzes (auf der Karte sichtbar, nicht geheim): Punkte für die Abstandsprüfung
        var pts = new List<Vector3>();
        foreach (var r in map.MapItems.Values.OfType<Road>())
            if (r.ShowInUiMap && !r.Secret && drivable?.Invoke(r) != false)
            {
                pts.Add(r.Node.Position); pts.Add(r.ForwardNode.Position);
                pts.Add((r.Node.Position + r.ForwardNode.Position) / 2);
            }
        const float Cell = 200f;
        var grid = new Dictionary<(int, int), List<Vector3>>();
        foreach (var p in pts)
        {
            var k = ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Z / Cell));
            if (!grid.TryGetValue(k, out var l)) grid[k] = l = [];
            l.Add(p);
        }
        (float D, float Y) Nearest(Vector2 at, float far)
        {
            int cx = (int)MathF.Floor(at.X / Cell), cz = (int)MathF.Floor(at.Y / Cell), reach = (int)MathF.Ceiling(far / Cell) + 1;
            float best = float.MaxValue, y = 0;
            for (int i = cx - reach; i <= cx + reach; i++)
                for (int j = cz - reach; j <= cz + reach; j++)
                    if (grid.TryGetValue((i, j), out var l))
                        foreach (var p in l)
                        {
                            float d = Vector2.Distance(new Vector2(p.X, p.Z), at);
                            if (d < best) { best = d; y = p.Y; }
                        }
            return (best, y);
        }
        // Orte, deren Ortstafel man passiert: der gleichnamige Ort, sonst einer aus der Tafel (Weiler und Ortsteile zählen als Dorf)
        candidates = [.. candidates]; var signs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in passed ?? [])
        {
            string name = candidates.FirstOrDefault(c => spec.Size.ContainsKey(c.Kind) && string.Equals(Bare(c.Name), Bare(p.Name), StringComparison.OrdinalIgnoreCase))?.Name ?? "";
            if (name == "") candidates.Add(p with { Name = name = Bare(p.Name), Kind = spec.Size.ContainsKey(p.Kind) ? p.Kind : "village" });
            signs.Add(name);
        }
        candidates = candidates.Select(c => c with { Pull = spec.Reach(c.Population) / MathF.Max(1, spec.NearRoad) }).ToList();
        // Orte, zu denen etwas gehört: je Firma, Garage und Tankstelle der nächste (dieselbe Wahl trifft Junctions.AssignCompanies)
        var wanted = new HashSet<City>(ReferenceEqualityComparer.Instance); var taken = new HashSet<(string, City)>();
        foreach (var n in needs ?? [])
            foreach (var c in candidates.Where(c => spec.Size.ContainsKey(c.Kind)).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).OrderBy(c => c.Rank(n.At)))
                if (n.Unit is null || taken.Add((n.Unit, c))) { wanted.Add(c); break; }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = new HashSet<string>();
        foreach (var c in candidates)
        {
            if (!spec.Size.TryGetValue(c.Kind, out float size)) { res.NoKind++; continue; }
            if (!names.Add(c.Name)) { res.Duplicate++; continue; }
            bool sign = signs.Contains(c.Name), need = sign || wanted.Contains(c); float far = spec.Reach(c.Population); var (d, y) = Nearest(c.At, need ? 5000 : far);
            if (d > far && need) { if (wanted.Contains(c)) res.ByNeed++; else res.BySign++; if (d == float.MaxValue) y = 0; }
            else if (d > far) { res.Far++; names.Remove(c.Name); continue; }
            string token = TokenFor(spec.Prefix, c.Name, tokens);
            var area = CityArea.Add(map, new Vector3(c.At.X, y, c.At.Y), token, size, size);
            area.ShowInUi = true;
            area.TriggerVisit = true;
            res.Placed.Add((token, c));
        }
        return res;
    }

    /// <summary>„Stadt Bayreuth“ auf der Tafel ist der Ort „Bayreuth“.</summary>
    static string Bare(string name)
    {
        name = name.Trim();
        foreach (string pre in new[] { "Stadt ", "Markt ", "Gemeinde " }) if (name.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && name.Length > pre.Length) return name[pre.Length..].Trim();
        return name;
    }

    /// <summary>Stadt-Token: Vorsilbe + Name (Umlaute umschrieben, nur a–z, 0–9), höchstens 12 Zeichen, eindeutig.</summary>
    internal static string TokenFor(string prefix, string name, HashSet<string> used)
    {
        var sb = new StringBuilder();
        foreach (char ch0 in name.ToLowerInvariant())
        {
            string? t = ch0 switch { 'ä' => "ae", 'ö' => "oe", 'ü' => "ue", 'ß' => "ss", _ => null };
            if (t is not null) { sb.Append(t); continue; }
            var norm = ch0.ToString().Normalize(NormalizationForm.FormD);
            foreach (char ch in norm)
                if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
        }
        int room = 12 - prefix.Length;
        string slug = sb.Length == 0 ? "ort" : sb.ToString();
        string tok = prefix + (slug.Length > room ? slug[..room] : slug);
        for (int i = 1; !used.Add(tok); i++)
        {
            string suf = i.ToString(CultureInfo.InvariantCulture);
            tok = prefix + (slug.Length > room - suf.Length ? slug[..(room - suf.Length)] : slug) + suf;
        }
        return tok;
    }

    /// <summary>Inhalt von def/city.&lt;karte&gt;.sii.</summary>
    public static string DefFile(Result res, CitySpec spec, string mapName)
    {
        var sb = new StringBuilder();
        sb.Append("SiiNunit\n{\n");
        sb.Append($"# Städte der Karte {mapName}, erzeugt von osm2ets (Namen: OpenStreetMap contributors, ODbL 1.0)\n\n");
        foreach (var (token, c) in res.Placed)
        {
            int pop = c.Population ?? spec.Population.GetValueOrDefault(c.Kind, 1000);
            string name = c.Name.Replace("\"", "'");
            sb.Append($"city_data : city.{token}\n{{\n");
            sb.Append($"\tcity_name: \"{name}\"\n");
            sb.Append($"\tcity_name_localized: \"{name}\"\n");
            sb.Append($"\tcountry: {spec.Country}\n");
            sb.Append($"\tpopulation: {pop}\n\n");
            foreach (int x in MapX) sb.Append($"\tmap_x_offsets[]: {x}\n");
            sb.Append('\n');
            foreach (int y in MapY) sb.Append($"\tmap_y_offsets[]: {y}\n");
            sb.Append("}\n\n");
        }
        sb.Append("}\n");
        return sb.ToString();
    }
}
