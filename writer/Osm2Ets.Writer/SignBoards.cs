// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>Breite von Text auf Schildtafeln und passende Schriftgröße.</summary>
internal static class SignText
{
    public const string Normal = "/font/sign/de_n.font", Narrow = "/font/sign/de_s.font";
    // Zeichenbreiten ' '…'~ in 1/1000 der Schriftgröße, gemessen an der freien D-DIN (Bold bzw. Condensed Bold). Die
    // Schriften des Spiels liegen nicht vor; Maßstab aus der SCS-Karte: Auf 3189 deutschen Tafeln reicht kein Text mit
    // diesem Faktor über den Tafelrand (de_n: „Lüttich (Liège)“ mit 0,65 auf 3,4 m, de_s: „Stettin (Szczecin)“).
    static readonly int[] WN = [229,249,381,539,502,904,598,193,310,310,377,529,193,365,215,405,512,348,493,504,521,497,516,457,525,516,215,215,529,529,529,451,873,606,598,600,600,532,527,600,609,261,331,610,516,732,634,600,567,600,600,548,496,614,554,833,593,541,505,315,405,316,529,500,500,501,515,505,514,517,334,514,520,241,241,520,287,808,520,510,515,514,358,474,352,520,481,736,459,482,455,360,295,360,529];
    static readonly int[] WS = [175,208,351,462,428,762,514,171,272,272,336,419,171,351,175,298,409,293,397,399,427,406,400,381,410,400,175,175,419,419,419,376,714,485,456,468,463,375,371,468,460,214,266,460,367,571,474,468,434,468,460,426,369,460,449,674,415,415,359,283,298,283,419,425,500,405,410,407,410,411,287,410,410,206,206,419,240,622,410,411,410,410,306,392,302,410,409,609,380,409,384,319,264,319,419];
    const float ScaleN = 0.80f, ScaleS = 0.77f;
    /// <summary>Zeichenabstand als Anteil der Schriftgröße (SCS: 0,02 bei 0,6).</summary>
    public const float Spacing = 0.03f;

    /// <summary>Breite (m) bei Schriftgröße <paramref name="size"/> samt Zeichenabstand.</summary>
    public static float Width(string text, float size, bool narrow)
    {
        var w = narrow ? WS : WN; float s = 0;
        foreach (var c0 in text)
        {
            char c = c0 switch { 'ä' or 'á' or 'à' or 'â' => 'a', 'ö' or 'ó' or 'ò' or 'ô' => 'o', 'ü' or 'ú' or 'ù' => 'u', 'é' or 'è' or 'ê' => 'e',
                                 'Ä' => 'A', 'Ö' => 'O', 'Ü' => 'U', 'ß' => 'o', 'í' or 'ì' => 'i', '–' => '-', _ => c0 };
            s += c is >= ' ' and <= '~' ? w[c - ' '] : 600;
        }
        return size * (s / 1000f * (narrow ? ScaleS : ScaleN) + Spacing * Math.Max(text.Length - 1, 0));
    }

    /// <summary>Größte Schrift bis <paramref name="size"/>, mit der der Text in die Breite passt: normal bis 85 % der Größe,
    /// dann schmal; reicht auch das nicht bis <paramref name="min"/>, null.</summary>
    public static (float Size, bool Narrow)? Fit(string text, float width, float size, float min)
    {
        float n = MathF.Min(size, size * width / MathF.Max(Width(text, size, false), 1e-3f));
        if (n >= 0.85f * size) return (Round(n), false);
        float s = MathF.Min(size, size * width / MathF.Max(Width(text, size, true), 1e-3f));
        return s >= min ? (Round(s), true) : null;
        static float Round(float v) => MathF.Floor(v * 200f + 1e-3f) / 200f;
    }

    /// <summary>Text in zwei möglichst gleich breiten Zeilen: Trennung an Leerzeichen, nach „/“ oder „-“; null, wenn unteilbar.</summary>
    public static (string A, string B)? Split(string text)
    {
        (string, string)? best = null; float bw = float.MaxValue;
        for (int i = 1; i < text.Length; i++)
        {
            string a, b;
            if (text[i] == ' ') { a = text[..i]; b = text[(i + 1)..]; }
            else if (text[i - 1] is '/' or '-') { a = text[..i]; b = text[i..]; }
            else continue;
            float w = MathF.Max(Width(a, 1, false), Width(b, 1, false));
            if (w < bw) { bw = w; best = (a, b); }
        }
        return best;
    }
}

/// <summary>
/// Schildtafeln mit Text: Modell, Vorlage (/def/sign/templates.sii) und Belegung der Felder. Welche Vorlage wofür steht und
/// welche Felder sie hat, ist aus den Vorlagen und der SCS-Karte abgelesen (dort 3189 deutsche Tafeln); TruckLib schreibt
/// sie byte-gleich. Sichtbare Felder einer Vorlage, die hier leer bleiben, werden ausgeblendet.
/// Aus: OSM2ETS_NO_SIGN_BOARDS=1.
/// </summary>
internal sealed class SignBoard
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SIGN_BOARDS") != "1";

    public string Model { get; }
    public string Template { get; }
    /// <summary>Halbe Breite der Tafel (m).</summary>
    public float Half { get; }
    readonly List<SignOverride> ov = [];
    readonly HashSet<(string, uint)> used = [];
    readonly Dictionary<string, (uint Id, char Type)[]> shown = [];

    /// <summary>In den Vorlagen von sich aus sichtbare Felder: T Text, I Bild, F Rahmen.</summary>
    SignBoard(string model, string template, float half, params (string Area, string Shown)[] areas)
    {
        Model = model; Template = template.StartsWith("sign_templ.") ? template : "sign_templ." + template; Half = half;
        foreach (var (a, s) in areas)
            shown[a] = s.Split(' ').Select(x => (uint.Parse(x[1..]), x[0])).ToArray();
    }

    SignOverride At(string area, uint id)
    {
        used.Add((area, id));
        var o = ov.FirstOrDefault(q => q.Id == id && q.AreaName.ToString() == area);
        if (o is null) ov.Add(o = new SignOverride { Id = id, AreaName = area });
        return o;
    }

    void Text(string area, uint id, string text, float size, bool narrow = false, uint? color = null, bool show = false)
    {
        var a = At(area, id).Attributes;
        a.Add(new SignOverrideAttribute<string> { Index = 0, Value = text });
        if (narrow) a.Add(new SignOverrideAttribute<string> { Index = 1, Value = SignText.Narrow });
        a.Add(new SignOverrideAttribute<float> { Index = 2, Value = size });
        if (color is { } c) a.Add(new SignOverrideAttribute<uint> { Index = 3, Value = c });
        if (show) a.Add(new SignOverrideAttribute<float> { Index = 4, Value = 1 });
        a.Add(new SignOverrideAttribute<float> { Index = 8, Value = MathF.Round(size * SignText.Spacing, 3) });
    }

    /// <summary>Text in ein Feld der Breite <paramref name="width"/>; false, wenn er selbst mit min nicht passt.</summary>
    bool Fit(string area, uint id, string text, float width, float size, float min, bool show = false, uint? color = null)
    {
        if (SignText.Fit(text, width, size, min) is not { } f) return false;
        Text(area, id, text, f.Size, f.Narrow, color, show);
        return true;
    }

    void Image(string area, uint id, bool show, string? atlas = null)
    {
        var a = At(area, id).Attributes;
        if (atlas is not null) a.Add(new SignOverrideAttribute<string> { Index = 0, Value = $"/def/sign/atlas/{atlas}.sii" });
        if (show) a.Add(new SignOverrideAttribute<float> { Index = 3, Value = 1 });
    }

    void Frame(string area, uint id) => At(area, id).Attributes.Add(new SignOverrideAttribute<float> { Index = 1, Value = 1 });

    /// <summary>Feld belassen, wie es die Vorlage zeigt.</summary>
    void Keep(string area, params uint[] ids) { foreach (var i in ids) used.Add((area, i)); }

    public Sign Place(Map map, Vector3 pos, Vector2 dir, ushort viewDistance)
    {
        foreach (var (area, list) in shown)
            foreach (var (id, type) in list)
                if (used.Add((area, id)))
                    ov.Add(new SignOverride { Id = id, AreaName = area,
                        Attributes = [new SignOverrideAttribute<float> { Index = type switch { 'T' => 4, 'I' => 3, _ => 1 }, Value = 0 }] });
        var s = Sign.Add(map, pos, Model, Template);
        s.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
        s.ItemFile = ItemFile.Aux;
        s.ViewDistance = viewDistance;
        s.BoardOverrides = [];
        s.SignOverrides = ov;
        return s;
    }

    /// <summary>Straßennummer fürs Schild: „A 9“ → (true, "9"), „B 85“ → (false, "85"); andere (St, BT …) stehen nicht auf Wegweisern.</summary>
    internal static (bool Autobahn, string Nr)? Number(string? r)
    {
        if (r is null || r.Length < 2 || r[0] is not ('A' or 'B')) return null;
        var nr = r[1..].Trim();
        return nr.Length is > 0 and <= 3 && char.IsDigit(nr[0]) ? (r[0] == 'A', nr) : null;
    }

    static List<(bool A, string Nr)> Numbers(IEnumerable<string> refs) => refs.Select(Number).Where(n => n is not null).Select(n => n!.Value).Distinct().ToList();

    /// <summary>Ortstafel (Zeichen 310/311; Tafel sign_board.148 mit 0,8 × 0,5 m) mit dem Ortsnamen, lange Namen in zwei Zeilen.
    /// null: Name passt nicht.</summary>
    public static SignBoard? Town(string model, string template, string name)
    {
        const string A = "ml1"; const float W = 0.72f;
        var b = new SignBoard(model, template, 0.45f, (A, "T211812352 T1351614464 T727449600"));
        if (SignText.Fit(name, W, 0.2f, 0.15f) is { } one) b.Text(A, 1351614464, name, one.Size, one.Narrow);
        else
        {
            if (SignText.Split(name) is not { } two) return SignText.Fit(name, W, 0.2f, 0.09f) is { } s ? Small(s) : null;
            float size = MathF.Min(0.18f, 0.18f * W / MathF.Max(SignText.Width(two.A, 0.18f, true), SignText.Width(two.B, 0.18f, true)));
            if (size < 0.09f) return null;
            b.Text(A, 2099118079, two.A + "<br>" + two.B, MathF.Floor(size * 200) / 200, true, show: true);
        }
        return b;

        SignBoard Small((float Size, bool Narrow) f) { b.Text(A, 1351614464, name, f.Size, f.Narrow); return b; }
    }

    // ---- Autobahn ----------------------------------------------------------------------------------------------------

    /// <summary>Ankündigungstafel (Zeichen 448): Zeichen für Anschlussstelle oder Kreuz/Dreieck, Nummer, Name, Entfernung.
    /// Lange Namen in zwei Zeilen, dann mit der kleineren Kopfzeile der Vorlage. null: Name passt nicht.</summary>
    public static SignBoard? Announce(string? number, string name, bool interchange, string distance)
    {
        const string A = "ml2"; const float W = 3.6f;
        var b = new SignBoard("de_44", "germany_17", 1.9f, (A, "I671350784 I1771175935 T4032954366 T2120089599 T3733192702"));
        var atlas = interchange ? "junction_de" : null;
        if (SignText.Fit(name, W, 0.6f, 0.52f) is { } one)
        {
            b.Text(A, 2120089599, name, one.Size, one.Narrow);
            b.Image(A, 1771175935, false, atlas);
            if (atlas is null) b.Keep(A, 1771175935);
            if (number is not null) { b.Keep(A, 671350784); b.Text(A, 4032954366, number, number.Length > 2 ? 0.58f : 0.75f); }
        }
        else
        {
            if (SignText.Split(name) is not { } two) return null;
            float w1 = 0.55f; bool narrow = false;
            foreach (var line in new[] { two.A, two.B })
            {
                if (SignText.Fit(line, W, 0.55f, 0.4f) is not { } f) return null;
                narrow |= f.Narrow; w1 = MathF.Min(w1, f.Size);
            }
            if (narrow) w1 = MathF.Min(0.55f, 0.55f * W / MathF.Max(SignText.Width(two.A, 0.55f, true), SignText.Width(two.B, 0.55f, true)));
            b.Text(A, 2057830399, two.A + "<br>" + two.B, w1, narrow, show: true);
            b.Image(A, 1155792896, true, atlas);
            if (number is not null) { b.Image(A, 2648178687, true); b.Text(A, 3627941886, number, number.Length > 2 ? 0.4f : 0.5f, show: true); }
        }
        b.Text(A, 3733192702, distance, 0.55f);
        return b;
    }

    /// <summary>Vorwegweiser (Zeichen 449): geradeaus Nummer und Ziele (bis 2), rechts die Ziele der Ausfahrt (bis 3) mit Nummer,
    /// unten die Entfernung.</summary>
    public static SignBoard? Advance(string? through, IReadOnlyList<string> ahead, IReadOnlyList<string> exit, IReadOnlyList<string> refs, string distance)
    {
        const string A = "ml2"; const float W = 2.5f;
        var b = new SignBoard("de_46", "germany_14", 1.9f, (A, "T1472200703 I999161856 T2517630975 I3161325566 T3811966974 T1252524032 T792461312 T3357933566 I1772617727"));
        b.Keep(A, 999161856);
        if (Number(through) is { Autobahn: true } t) { b.Keep(A, 3161325566); b.Text(A, 2517630975, t.Nr, 0.42f); }
        // Ziele geradeaus: ein Feld mit bis zu zwei Zeilen, ein langer Name darauf verteilt
        var up = ahead.Take(2).Where(x => SignText.Fit(x, W, 0.55f, 0.36f) is not null).ToList();
        if (up.Count == 0 && ahead.Count > 0 && SignText.Split(ahead[0]) is { } two && SignText.Fit(two.A, W, 0.5f, 0.32f) is not null && SignText.Fit(two.B, W, 0.5f, 0.32f) is not null)
            up = [two.A, two.B];
        if (up.Count > 0)
        {
            bool narrow = up.Any(x => SignText.Fit(x, W, 0.55f, 0.32f) is not { Narrow: false });
            float size = MathF.Min(up.Count > 1 ? 0.5f : 0.55f, up.Min(x => 0.55f * W / SignText.Width(x, 0.55f, narrow)));
            b.Text(A, 1472200703, string.Join("<br>", up), size, narrow);
        }
        var slots = exit.Count switch { 1 => new uint[] { 3811966974 }, 2 => [3811966974, 1252524032], _ => [1727922175, 3811966974, 1252524032] };
        for (int i = 0; i < slots.Length && i < exit.Count; i++)
            if (!b.Fit(A, slots[i], exit[i], W, 0.55f, 0.36f, show: slots[i] == 1727922175)) return null;
        var nr = Numbers(refs);
        if (nr.Count > 0)
        {
            if (nr[0].A) b.Keep(A, 1772617727);
            else { b.Frame(A, 1476526079); b.Frame(A, 1262223360); }
            b.Text(A, 3357933566, nr[0].Nr, 0.42f, color: nr[0].A ? null : 0u);
        }
        b.Text(A, 792461312, distance, 0.52f);
        return b;
    }

    /// <summary>Wegweiser an der Ausfahrt (Zeichen 332): Pfeil nach rechts oben, bis zu vier Ziele, bis zwei Nummern. Kragarm über
    /// dem Seitenstreifen wie an deutschen Ausfahrten der SCS-Karte.</summary>
    public static SignBoard? Exit(IReadOnlyList<string> exit, IReadOnlyList<string> refs)
    {
        const string A = "ml2"; const float W = 3.25f;
        var b = new SignBoard("de_93", "german_20", 0.5f, (A, "T682360832 I1040842752 I2678980607 T3702521854 T1728446463 T3032350718"));
        var nr = Numbers(refs).Take(2).ToList();
        var to = exit.Take(4).ToList();
        if (to.Count == 0) return null;
        if (to.Count == 4 && nr.Count > 0)
        {
            // vier enge Zeilen über der Nummer
            b.Image(A, 1498939391, true);
            uint[] s4 = [2968387582, 3713007614, 2109341695, 3752198142];
            for (int i = 0; i < 4; i++) if (!b.Fit(A, s4[i], to[i], W + 0.1f, 0.48f, 0.36f, show: true)) return null;
        }
        else
        {
            b.Keep(A, 2678980607);
            var s3 = to.Count switch { 1 => new uint[] { 1728446463 }, 2 => [1860435967, 1740636159], 3 => [3702521854, 1728446463, 3032350718], _ => [3702521854, 1728446463, 3032350718, 2543190015] };
            for (int i = 0; i < to.Count; i++) if (!b.Fit(A, s3[i], to[i], W, 0.6f, 0.4f, show: s3[i] is 1860435967 or 1740636159 or 2543190015)) return null;
            if (to.Count == 4) return b;
        }
        for (int i = 0; i < nr.Count; i++)
        {
            bool first = i == 0;
            if (nr[i].A) { if (first) b.Keep(A, 1040842752); else b.Image(A, 45088768, true); }
            else { b.Frame(A, first ? 4089577470 : 577372160u); b.Frame(A, first ? 2825650175 : 3659005950); }
            b.Text(A, first ? 682360832u : 1451622399u, nr[i].Nr, 0.52f, color: nr[i].A ? null : 0u, show: !first);
        }
        return b;
    }

    /// <summary>Tafelpaar auf der Trenninsel einer Gabelung: links geradeaus, rechts der abzweigende Ast.</summary>
    public static SignBoard? Fork(IReadOnlyList<string> left, IReadOnlyList<string> leftRefs, IReadOnlyList<string> right, IReadOnlyList<string> rightRefs)
    {
        const float W = 2.15f;
        var b = new SignBoard("de_40", "germany_13", 2.35f,
            ("ml1", "I2423652351 T1713766399 I1650327551 T1042153472 T1563164671 T3798073342"),
            ("ml2", "I1294204928 T1944190975 I3510370302 T1172570112 T317587456 T3519545342"));
        if (left.Count == 0 || right.Count == 0) return null;
        bool Side(string a, IReadOnlyList<string> to, IReadOnlyList<string> refs, uint arrow, uint[] three, uint[] two, uint shield, uint number, uint yellow, uint outline)
        {
            b.Keep(a, arrow);
            var use = to.Count >= 3 ? three : two;
            for (int i = 0; i < Math.Min(to.Count, use.Length); i++)
                if (!b.Fit(a, use[i], to[i], W, 0.45f, 0.3f, show: use == two)) return false;
            if (Numbers(refs) is { Count: > 0 } n)
            {
                if (n[0].A) b.Keep(a, shield); else { b.Frame(a, yellow); b.Frame(a, outline); }
                b.Text(a, number, n[0].Nr, 0.4f, color: n[0].A ? null : 0u);
            }
            return true;
        }
        return Side("ml1", left, leftRefs, 2423652351, [1713766399, 1042153472, 1563164671], [17825792, 1624113151], 1650327551, 3798073342, 3644850174, 1097859072)
            && Side("ml2", right, rightRefs, 1294204928, [1944190975, 1172570112, 317587456], [732954624, 3158048766], 3510370302, 3519545342, 290062336, 2402418687) ? b : null;
    }

    /// <summary>Rastplatz: P, bei Toiletten auch WC, Name und Entfernung bzw. (ohne) Pfeil in die Zufahrt.</summary>
    public static SignBoard? Rest(string? name, bool toilets, string? distance)
    {
        const string A = "ml2";
        var b = new SignBoard("de_44", "german_117", 1.9f, (A, "T2854223871 I2575040511 I4041867262 F1993474047 F2667315199 T3786670078"));
        if (name is not null && !b.Fit(A, 2854223871, name, 3.6f, 0.6f, 0.36f)) return null;
        if (toilets) b.Keep(A, 4041867262, 1993474047, 2667315199, 3786670078);
        else { b.Image(A, 783548416, true); b.Frame(A, 1864761343); }
        if (distance is null) b.Keep(A, 2575040511);
        else b.Text(A, 3407347710, distance, 0.6f, show: true);
        return b;
    }

    /// <summary>Entfernungstafel (Zeichen 453): Autobahn- und Europastraßennummer, bis zu drei Ziele mit Kilometern (weit → nah).</summary>
    public static SignBoard? Distances(string? autobahn, string? europe, IReadOnlyList<(string Name, double Km)> targets)
    {
        const string A = "ml2";
        var b = new SignBoard("de_44", "0d005", 1.9f, (A, "I2903769086 T3206676478 T3650355198 T3618242558 T407633920 T2262171647 T2676228095 T2628780031 T523108352 T1947992063 T77070336"));
        var t = targets.OrderByDescending(x => x.Km).ToList();
        if (t.Count == 0) return null;
        // mehr als drei: das weiteste und die beiden nächsten
        if (t.Count > 3) t = [t[0], t[^2], t[^1]];
        var a = Number(autobahn);
        if (europe is { Length: > 1 and <= 5 } && europe[0] == 'E')
        {
            if (a is { Autobahn: true } n) { b.Image(A, 1579548671, true); b.Text(A, 333447168, n.Nr, 0.43f, show: true); }
            b.Frame(A, 417071104); b.Frame(A, 3293052926); b.Text(A, 3978559486, europe, 0.42f, show: true);
        }
        else if (a is { Autobahn: true } n) { b.Keep(A, 2903769086); b.Text(A, 3206676478, n.Nr, 0.43f); }
        (uint Name, uint Km, uint Unit)[] rows = [(77070336, 1947992063, 407633920), (523108352, 2628780031, 3618242558), (2676228095, 2262171647, 3650355198)];
        for (int i = 0; i < t.Count; i++)
        {
            var km = Math.Round(t[i].Km).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!b.Fit(A, rows[i].Name, t[i].Name, 2.95f - SignText.Width(km, 0.5f, false), 0.5f, 0.32f)) return null;
            b.Text(A, rows[i].Km, km, 0.5f);
            b.Keep(A, rows[i].Unit);
        }
        return b;
    }

    // ---- Landstraße --------------------------------------------------------------------------------------------------

    internal enum Colour { Yellow, White, Blue }

    /// <summary>Pfeilwegweiser (Zeichen 415 gelb, 418 weiß, 430 blau zur Autobahn): bis zu zwei Ziele, blau dazu die Autobahnnummer.</summary>
    public static SignBoard? Arrow(bool right, Colour colour, IReadOnlyList<string> to, IReadOnlyList<string> refs)
    {
        const string A = "ml2";
        if (to.Count == 0) return null;
        if (colour == Colour.Blue)
        {
            var b = new SignBoard(right ? "de_85" : "de_83", right ? "german_49" : "german_50", 0.95f, (A, "I1956249599 I1063256064 T1122631680 T570294272"));
            const float W = 0.92f;
            b.Keep(A, 1956249599);
            var nr = Numbers(refs).FirstOrDefault(n => n.A).Nr;
            if (nr is not null) { b.Keep(A, 1063256064); b.Text(A, 1122631680, nr, 0.19f); }
            if (to.Count >= 2 && SignText.Fit(to[0], W, 0.25f, 0.16f) is not null && SignText.Fit(to[1], W, 0.25f, 0.16f) is not null)
            {
                b.Fit(A, 802422784, to[0], W, 0.25f, 0.16f, show: true);
                b.Fit(A, 3737911294, to[1], W, 0.25f, 0.16f, show: true);
                return b;
            }
            return b.Fit(A, 570294272, to[0], W, 0.28f, 0.14f) ? b : null;
        }
        bool y = colour == Colour.Yellow;
        var s = new SignBoard(y ? right ? "de_86" : "de_84" : right ? "2y07q" : "2y07r", y ? right ? "german_51" : "german_52" : right ? "07084" : "07085", 0.95f,
                              (A, y ? "T1202716672 T2113404927" : right ? "T3265921022 T3014393854" : "T2292318207 T1132331008"));
        var (top, bottom, single) = y ? (1202716672u, 2113404927u, 2292711423u) : right ? (3265921022u, 3014393854u, 3215851518u) : (2292318207u, 1132331008u, 1352925184u);
        const float Ws = 1.4f;
        if (to.Count >= 2 && SignText.Fit(to[0], Ws, 0.28f, 0.17f) is not null && SignText.Fit(to[1], Ws, 0.28f, 0.17f) is not null)
        {
            s.Fit(A, top, to[0], Ws, 0.28f, 0.17f);
            s.Fit(A, bottom, to[1], Ws, 0.28f, 0.17f);
            return s;
        }
        return s.Fit(A, single, to[0], Ws, 0.33f, 0.16f, show: true) ? s : null;
    }

    internal enum Turn { Ahead, Left, Right }
    /// <summary>Ein Wegweiserfeld: Richtung, Ziele, Autobahnnummern (Motorway: blaues Feld mit Autobahnzeichen).</summary>
    internal sealed record Way(Turn Turn, IReadOnlyList<string> To, bool Motorway, IReadOnlyList<string> Refs);

    // Vorlagen je Kombination (u/l/r: geradeaus, links, rechts; groß: mit blauem Autobahnfeld) – alle, die SCS dafür hat
    static readonly Dictionary<string, (string Model, string Template)> Crosses = new()
    {
        ["u"] = ("de_79", "german_26"), ["l"] = ("de_79", "german_27"), ["r"] = ("de_79", "german_28"),
        ["U"] = ("de_79", "german_69"), ["L"] = ("de_79", "german_55"), ["R"] = ("de_79", "german_68"),
        ["lr"] = ("de_80", "german_25"), ["Lr"] = ("de_80", "german_83"), ["lR"] = ("de_80", "german_85"),
        ["ul"] = ("de_80", "german_23"), ["ur"] = ("de_80", "german_24"), ["Ul"] = ("de_80", "german_84"), ["uR"] = ("de_80", "german_115"),
        ["ulr"] = ("de_81", "germany_19"),
    };

    /// <summary>Wegweiser mit einem Feld je Richtung (Zeichen 434): geradeaus oben, dann links, dann rechts. Kombinationen, die SCS
    /// nicht mit blauem Feld hat, bekommen es auf der einfachen Vorlage.</summary>
    public static SignBoard? Cross(IEnumerable<Way> ways)
    {
        var w = ways.Where(x => x.To.Count > 0).GroupBy(x => x.Turn).Select(g => g.First()).OrderBy(x => x.Turn).ToList();
        if (w.Count == 0) return null;
        static char C(Way x) => (x.Turn, x.Motorway) switch { (Turn.Ahead, false) => 'u', (Turn.Left, false) => 'l', (Turn.Right, false) => 'r', (Turn.Ahead, true) => 'U', (Turn.Left, true) => 'L', _ => 'R' };
        string key = new(w.Select(C).ToArray());
        bool native = Crosses.TryGetValue(key, out var m);
        if (!native) m = Crosses[key.ToLowerInvariant()];
        // Tafelflächen von oben nach unten: ml4, ml3, ml2 (die unterste ist immer ml2; Left+Right: links oben)
        var areas = w.Count switch { 1 => new[] { "ml2" }, 2 => ["ml3", "ml2"], _ => ["ml4", "ml3", "ml2"] };
        const string Plain = "I1412169728 T1202716672 T2113404927", Blue = "F2130968575 I1412169728 T2113404927 I145489920 T3389652990 I1032978432";
        var b = new SignBoard(m.Model, m.Template, 0.95f, w.Select((x, i) => (areas[i], native && x.Motorway ? Blue : Plain)).ToArray());
        for (int i = 0; i < w.Count; i++)
        {
            var x = w[i]; string a = areas[i];
            float width = x.Turn == Turn.Right ? 1.38f : 1.35f;
            b.Keep(a, 1412169728);
            if (!x.Motorway)
            {
                if (x.To.Count >= 2 && SignText.Fit(x.To[0], width, 0.28f, 0.17f) is not null && SignText.Fit(x.To[1], width, 0.28f, 0.17f) is not null)
                {
                    b.Fit(a, 1202716672, x.To[0], width, 0.28f, 0.17f);
                    b.Fit(a, 2113404927, x.To[1], width, 0.28f, 0.17f);
                }
                else if (!b.Fit(a, 2292711423, x.To[0], width, 0.33f, 0.16f, show: true)) return null;
                continue;
            }
            var nr = Numbers(x.Refs).FirstOrDefault(n => n.A).Nr;
            // zwei Ziele in einer Zeile, wenn sie schmal passen
            var line = x.To.Count >= 2 && SignText.Fit(x.To[0] + "  " + x.To[1], width, 0.27f, 0.18f) is not null ? x.To[0] + "  " + x.To[1] : x.To[0];
            if (!b.Fit(a, 2113404927, line, width, 0.27f, 0.15f)) return null;
            if (native)
            {
                b.Keep(a, 2130968575, 1032978432);
                if (nr is not null) { b.Keep(a, 145489920); b.Text(a, 3389652990, nr, 0.19f); }
                continue;
            }
            var (strip, symbol, shield, number) = x.Turn switch
            {
                Turn.Ahead => (2271215615u, 653131776u, 3774087166u, 28311552u),
                Turn.Right => (1384382464u, 137363456u, 2093875199u, 1249378304u),
                _ => (804651008u, 1147666432u, 0u, 0u),
            };
            b.Frame(a, strip); b.Image(a, symbol, true);
            if (nr is not null && shield != 0) { b.Image(a, shield, true); b.Text(a, number, nr, 0.19f, show: true); }
        }
        return b;
    }
}
