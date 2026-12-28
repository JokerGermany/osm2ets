// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TruckLib.HashFs;
using TruckLib.Sii;

namespace Osm2Ets.Writer;

/// <summary>
/// Echte Firmennamen aus OSM statt der SCS-Firmennamen (Stokes, EuroGoodies …): Hat die Firmenfläche ein
/// benanntes Objekt, das zur Art des Depots passt (Supermarkt für EuroGoodies, Baufirma auf der Baufläche …),
/// bekommt das Depot eine eigene Firma mit diesem Namen. Fracht (in/out) und Anhänger-Look übernimmt sie von
/// der SCS-Firma, die das Depot sonst hätte – aus den Firmen-Definitionen des Spiels (<see cref="CompanySource"/>,
/// nur Fracht des Grundspiels, keine DLC-Ladungen). Prefab und Schilder bleiben die der SCS-Firma; ein eigenes
/// Logo gibt es (noch) nicht. Originalfirmen (Krone, Scania …) heißen ohnehin echt und bleiben.
/// Aus: OSM2ETS_NO_REAL_NAMES=1.
/// </summary>
public static partial class Junctions
{
    public static bool RealNames = Environment.GetEnvironmentVariable("OSM2ETS_NO_REAL_NAMES") is null;
    /// <summary>Firmen-Definitionen des Spiels (Fracht, Anhänger-Look); ohne sie bleiben die SCS-Namen.</summary>
    public static CompanyDefSource? CompanySource;
    /// <summary>Firma mit echtem Namen: Token (o2_…), Anzeigename, Sortiername, SCS-Firma als Vorlage.</summary>
    public sealed record RealCompany(string Token, string Name, string SortName, string Source);
    public static readonly List<RealCompany> RealCompanies = [];

    /// <summary>Flächennamen, die einen Ort statt einer Firma nennen (Gewerbegebiet, Fachmarktzentrum …).</summary>
    private static readonly Regex PlaceRe = R(@"(gewerbe|industrie|fachmarkt|einkaufs|handels|dienstleistungs|technologie|logistik|business|industrial|retail|shopping)\s*-?\s*(gebiet|park|zentrum|center|centre|areal|estate|mall)\b");
    /// <summary>Punkte, die nicht die Firma der Fläche sind (Tankstelle, Ladesäulen, Imbiss …).</summary>
    private static readonly HashSet<string> NotCompanyAmenity = ["fuel", "charging_station", "fast_food", "restaurant", "cafe", "bar",
        "pub", "biergarten", "ice_cream", "parking", "parking_space", "parking_entrance", "bicycle_parking", "motorcycle_parking", "toilets",
        "car_wash", "atm", "bank", "pharmacy", "post_box", "vending_machine", "waste_basket", "waste_disposal", "recycling", "shelter",
        "bench", "telephone", "drinking_water", "compressed_air", "water_point", "charging_point"];
    private static readonly Regex FirmaRe = R(@"^(fa\.|firma)\s+");
    /// <summary>Zusatz hinter dem Firmennamen: „… Zweigniederlassung Bayreuth“, „… Filiale Süd“.</summary>
    private static readonly Regex BranchRe = R(@"(?<=\S)[\s,–-]+((zweig)?niederlassung|filiale|zweigstelle|betriebsst(ä|ae)tte)\b.*$");
    /// <summary>Gebäudebezeichnungen statt Firmennamen (Halle 3, Lager, Verwaltung …).</summary>
    private static readonly Regex DescriptiveRe = R(@"^(\w*halle|\w*gebäude|\w*lager|werk|werkstatt|büro|verwaltung|produktion|anbau|neubau|altbau|silo|tank|tor|pforte|wache|kantine|trafo\w*|umspannwerk|block|bau|haus|teil|hof)([\s\-]*[0-9a-z]{0,3})?$|^[\d\s\-.]*$");
    private static readonly Regex LegalRe = R(@"[\s,]+(gmbh\s*&\s*co\.?\s*kg(aa)?|gmbh|mbh|ag|se|kg|ohg|e\.\s?k\.?|ug(\s*\(haftungsbeschränkt\))?|ltd\.?|inc\.?|s\.\s?a\.?|b\.\s?v\.?|s\.\s?r\.\s?l\.?)$");
    /// <summary>Längere Namen sind auch ohne Rechtsform eher Beschreibungen (Franchise-Nehmer …) als Firmennamen.</summary>
    private const int MaxNameLength = 34;

    /// <summary>
    /// Echter Name für ein Depot dieser Art (<see cref="KindOf"/>): unter den benannten Objekten der Fläche
    /// (Fläche, Gebäude nach Größe, Punkte) das erste, das zur Art passt – Supermarkt für einen Lebensmittel-
    /// markt, Laden (sonst ein Gebäude mit building=retail) für übrigen Handel, Baufirma, Chemie, Logistik; sonst (nicht bei Handel) das erste
    /// benannte Firmengebäude oder -objekt. Angezeigt wird die Marke, sonst der Name, sonst der Betreiber,
    /// ohne „Fa.“/„Firma“ davor und „Niederlassung …“ dahinter. Mehrere Marken (brand=Volvo;Renault) sind die Waren eines Händlers,
    /// nicht sein Name: Dann gilt der Name, nur ohne ihn die erste Marke. Flächennamen, die einen Ort nennen (Gewerbegebiet …), und Tankstellen,
    /// Ladesäulen, Imbisse u. Ä. zählen nicht. null: kein passender Name.
    /// </summary>
    public static (string Name, string Why)? RealName(CompanyEntry site, string kind, string flavor)
    {
        (string Name, int Score, string Why)? best = null;
        foreach (var f in site.Named)
        {
            string?[] names = [f.Brand, f.Name, f.Operator];
            var shown = names.Where(s => s?.Contains(';') != true).Concat(names.Select(s => s?.Split(';')[0])).Select(Clean).FirstOrDefault(s => s is not null);
            if (shown is null) continue;
            var all = string.Join(" | ", new[] { f.Brand, f.Name, f.Operator }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            string[] Vals(string k) => f.Tags.TryGetValue(k, out var v) ? v.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
            if (Vals("amenity").Any(NotCompanyAmenity.Contains)) continue;
            if (f.Source == "area" && PlaceRe.IsMatch(all) || DescriptiveRe.IsMatch(shown)) continue;
            bool shop = Vals("shop").Length > 0;
            bool generic = !shop;
            int score = (kind, flavor) switch
            {
                ("retail", "grocery") => Vals("shop").Any(s => s is "supermarket" or "convenience" or "grocery") || MarketRe.IsMatch(all) ? 0 : -1,
                ("retail", _) => shop ? 0 : Vals("building").Contains("retail") ? 1 : -1,
                ("furniture", _) => Vals("shop").Contains("furniture") ? 0 : shop ? 1 : -1,
                ("steel", _) => SteelRe.IsMatch(all) || Vals("industrial").Any(SteelIndustry.Contains) ? 0 : generic ? 1 : -1,
                ("construction", _) => BauRe.IsMatch(all) || Vals("craft").Any(c => c is "builder" or "construction" or "roofer" or "carpenter")
                                       || Vals("industrial").Any(i => i is "construction" or "building_materials") ? 0 : generic ? 1 : -1,
                ("chemical", _) => ChemRe.IsMatch(all) || Vals("industrial").Any(i => i is "chemical" or "oil" or "refinery") ? 0 : generic ? 1 : -1,
                _ => LogRe.IsMatch(all) || Vals("company").Contains("transport") || Vals("office").Contains("logistics") ? 0 : generic ? 1 : -1,
            };
            if (score < 0 || best is { } b && b.Score <= score) continue;
            string which = f.Source switch { "area" => "Fläche", "building" => "Gebäude", _ => "Punkt" };
            string tag = string.Join(", ", f.Tags.Where(t => t.Key != "building" || t.Value != "yes").Select(t => $"{t.Key}={t.Value}"));
            best = (shown, score, $"{which} „{all}“" + (tag != "" ? $" ({tag})" : ""));
        }
        return best is { } r ? (r.Name, r.Why) : null;

        static string? Clean(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = Regex.Replace(BranchRe.Replace(FirmaRe.Replace(s.Trim(), ""), ""), @"\s+", " ");
            if (s.Length > MaxNameLength) s = LegalRe.Replace(s, "");
            return s.Length is > 0 and <= MaxNameLength ? s : null;
        }
    }

    /// <summary>Name ohne Rechtsform, in Kleinbuchstaben a–z, 0–9 und Leerzeichen (Umlaute als ae, oe, ue, ss).</summary>
    public static string Plain(string name)
    {
        var s = LegalRe.Replace(name.Trim(), "").ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    /// <summary>Token der Firma (höchstens 12 Zeichen): „o2_“ und der Name ohne Rechtsform; ist er schon für einen
    /// anderen Namen oder eine andere SCS-Vorlage vergeben, mit Ziffer am Ende. null: Name ohne Buchstaben/Ziffern.</summary>
    public static string? RealToken(string name, string source, IReadOnlyDictionary<string, (string Name, string Source)> taken)
    {
        var slug = Plain(name).Replace(' ', '_');
        if (slug.Length == 0) return null;
        var token = ("o2_" + slug)[..Math.Min(12, 3 + slug.Length)].TrimEnd('_');
        bool Free(string t) => !taken.TryGetValue(t, out var o) || o.Name == name && o.Source == source;
        if (Free(token)) return token;
        for (int i = 2; i <= 9; i++)
        {
            var t = token[..Math.Min(token.Length, 11)] + i.ToString(CultureInfo.InvariantCulture);
            if (Free(t)) return t;
        }
        return null;
    }

    /// <summary>def/company.&lt;karte&gt;.sii: company_permanent je Firma mit echtem Namen.</summary>
    public static string CompanyPermanentFile(IEnumerable<RealCompany> companies, CompanyDefSource src, string mapName)
    {
        var sb = new StringBuilder("SiiNunit\n{\n");
        sb.Append($"# Firmen mit echten Namen aus OSM (Karte {mapName}, erzeugt von osm2ets); Fracht und Anhänger wie die SCS-Firma\n");
        foreach (var c in companies)
        {
            sb.Append($"company_permanent : company.permanent.{c.Token}\n{{\n");
            sb.Append($"\tname: \"{Esc(c.Name)}\"\n\tsort_name: \"{Esc(c.SortName)}\"\n");
            if (src.TrailerLook(c.Source) is { } look) sb.Append($"\ttrailer_look: {look}\n");
            sb.Append($"}}\n# {c.Token}: wie {c.Source}\n");
        }
        return sb.Append("}\n").ToString();

        static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    /// <summary>def/company/&lt;firma&gt;/in|out/&lt;datei&gt;.sii: eine Ladung.</summary>
    public static string CargoDefFile(string unit, string cargo, string company, string source, string mapName) =>
        "SiiNunit\n{\n" +
        $"# Fracht von {company} wie {source} (Karte {mapName}, erzeugt von osm2ets)\n" +
        $"cargo_def : .{unit} {{\n\tcargo: \"cargo.{cargo}\"\n}}\n" +
        "}\n";
}

/// <summary>
/// Firmen-Definitionen des Spiels, nur gelesen: Fracht je Firma (def/company/&lt;firma&gt;/in und out, nur Dateien des
/// Grundspiels – ohne „.dlc_…“/„.mod_…“ im Namen) und Anhänger-Look (trailer_look in def/company/&lt;firma&gt;.sui).
/// Aus einem entpackten def/company-Ordner oder aus den .scs-Archiven des Spielordners.
/// </summary>
public sealed class CompanyDefSource : IDisposable
{
    private readonly string? dir;
    private readonly List<IHashFsReader> archives = [];
    private readonly Dictionary<string, (List<(string Unit, string Cargo)> In, List<(string Unit, string Cargo)> Out)> cargo = [];
    private readonly Dictionary<string, string?> looks = [];
    private static readonly Regex CargoRe = new(@"cargo_def\s*:\s*\.?([a-z0-9_.]+)\s*\{[^}]*?cargo\s*:\s*""?cargo\.([a-z0-9_]+)""?", RegexOptions.Singleline);
    private static readonly Regex LookRe = new(@"trailer_look\s*:\s*""?([a-z0-9_]+)""?");

    /// <param name="companyDir">entpackter Ordner def/company (mit &lt;firma&gt;/in, &lt;firma&gt;/out, &lt;firma&gt;.sui)</param>
    /// <param name="gameDir">ETS2-Spielordner (.scs-Archive)</param>
    public CompanyDefSource(string? companyDir, string? gameDir)
    {
        dir = companyDir;
        if (gameDir is not null)
            foreach (var a in Directory.EnumerateFiles(gameDir, "*.scs").OrderBy(x => x, StringComparer.Ordinal))
            {
                try { archives.Add(HashFsReader.Open(a)); } catch { /* nicht lesbar */ }
            }
    }

    /// <summary>Hat die Firma Fracht des Grundspiels (sonst taugt sie nicht als Vorlage)?</summary>
    public bool Has(string company) => Cargo(company) is { } c && (c.In.Count > 0 || c.Out.Count > 0);

    public (List<(string Unit, string Cargo)> In, List<(string Unit, string Cargo)> Out) Cargo(string company)
    {
        if (cargo.TryGetValue(company, out var c)) return c;
        return cargo[company] = (Read(company, "in"), Read(company, "out"));
    }

    public string? TrailerLook(string company)
    {
        if (looks.TryGetValue(company, out var l)) return l;
        string? look = null;
        foreach (var text in Texts($"{company}.sui", "", company + "."))
            if (LookRe.Match(text) is { Success: true } m) { look = m.Groups[1].Value; break; }
        return looks[company] = look;
    }

    private List<(string Unit, string Cargo)> Read(string company, string sub)
    {
        var list = new List<(string, string)>();
        var seen = new HashSet<string>();
        foreach (var text in Texts(null, $"{company}/{sub}", null))
            foreach (Match m in CargoRe.Matches(text))
                if (seen.Add(m.Groups[2].Value)) list.Add((m.Groups[1].Value, m.Groups[2].Value));
        return list.OrderBy(x => x.Item2, StringComparer.Ordinal).ToList();
    }

    /// <summary>Texte einer Datei (file) oder aller Grundspiel-.sii eines Unterordners (sub) bzw. aller Dateien
    /// &lt;prefix&gt;*.sui im Firmenordner.</summary>
    private IEnumerable<string> Texts(string? file, string sub, string? suiPrefix)
    {
        static bool Base(string name) => !Regex.IsMatch(Path.GetFileName(name), @"\.(dlc|mod)_[a-z0-9_]+\.si[iu]$");
        if (dir is not null)
        {
            if (file is not null && File.Exists(Path.Combine(dir, file))) yield return File.ReadAllText(Path.Combine(dir, file));
            if (suiPrefix is not null && Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, suiPrefix + "*.sui").OrderBy(x => x, StringComparer.Ordinal))
                    yield return File.ReadAllText(f);
            if (sub != "" && Directory.Exists(Path.Combine(dir, sub)))
                foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, sub), "*.sii").Where(Base).OrderBy(x => x, StringComparer.Ordinal))
                    yield return File.ReadAllText(f);
        }
        foreach (var a in archives)
        {
            if (file is not null && a.TryGetEntry($"/def/company/{file}", out var e) == EntryType.File)
                yield return Decode(a.Extract(e, $"/def/company/{file}")[0]);
            if (sub != "" && a.TryGetEntry($"/def/company/{sub}", out _) == EntryType.Directory)
            {
                DirectoryListing listing;
                try { listing = a.GetDirectoryListing($"/def/company/{sub}", filesOnly: true); } catch { continue; }
                foreach (var f in listing.Files.Where(f => f.EndsWith(".sii", StringComparison.Ordinal) && Base(f)).OrderBy(x => x, StringComparer.Ordinal))
                    if (a.TryGetEntry(f, out var fe) == EntryType.File) yield return Decode(a.Extract(fe, f)[0]);
            }
        }
    }

    /// <summary>Klartext; verschlüsselte oder 3nK-kodierte SII entschlüsselt TruckLib.</summary>
    private static string Decode(byte[] data)
    {
        try { return Encoding.UTF8.GetString(SiiFile.Decode(data)); }
        catch { return Encoding.UTF8.GetString(data); }
    }

    public void Dispose() { foreach (var a in archives) a.Dispose(); }
}
