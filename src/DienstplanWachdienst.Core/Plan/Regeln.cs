using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Zyklus „T1,T1,f,f“ (Folge) oder Wochenmuster „Mo-Fr=L1,Sa-So=f | …“ (Wochen mit je 7 Einträgen).</summary>
public sealed record Rhythmus(bool IstZyklus, IReadOnlyList<string> Folge, IReadOnlyList<string[]> Wochen)
{
    public IEnumerable<string> AlleCodes => IstZyklus ? Folge : Wochen.SelectMany(w => w);
}

/// <summary>Kleine Hilfsfunktionen (Zeiten, Rhythmen, Wochentage, Stunden) – ohne Plandaten.</summary>
public static partial class Regeln
{
    /// <summary>Arbeitstag im Rhythmus: Schicht wird aus „Erlaubte Dienstarten“ gewählt.</summary>
    public const string Arbeit = "A";
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    private static readonly Dictionary<string, int> Wochentag = new()
        { ["mo"] = 0, ["di"] = 1, ["mi"] = 2, ["do"] = 3, ["fr"] = 4, ["sa"] = 5, ["so"] = 6 };

    /// <summary>Wochentag: Mo = 0 … So = 6.</summary>
    public static int Wt(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    public static string MonatsSchluessel(DateOnly d) => Plandaten.MonatsSchluessel(d.Year, d.Month);

    /// <summary>Wie str.isdigit(): nicht leer, nur Ziffern.</summary>
    public static bool IstZahl(string? s) => !string.IsNullOrEmpty(s) && s.All(char.IsDigit);

    /// <summary>Liste aus „V1, S1; N1“ (re.split(r"[,\s;]+")) ohne leere Teile.</summary>
    public static List<string> Kuerzel(string? text) =>
        [.. Regex.Split(text ?? "", @"[,\s;]+").Where(c => c.Length > 0)];

    /// <summary>TT.MM.JJJJ.</summary>
    public static DateOnly DatumLesen(string? text)
    {
        var m = DatumMuster().Match((text ?? "").Trim());
        if (m.Success && int.TryParse(m.Groups[1].Value, out var t) && int.TryParse(m.Groups[2].Value, out var mo)
            && int.TryParse(m.Groups[3].Value, out var j) && j >= 1 && mo is >= 1 and <= 12 && t >= 1
            && t <= DateTime.DaysInMonth(j, mo))
            return new DateOnly(j, mo, t);
        throw new PlanFehler($"„{text}“ ist kein Datum (TT.MM.JJJJ).");
    }

    /// <summary>Uhrzeit „HH:MM“ wie strptime("%H:%M") in Minuten, sonst null.</summary>
    public static int? Uhrzeit(string? t)
    {
        var m = UhrzeitMuster().Match(t ?? "");
        return m.Success ? int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value) : null;
    }

    /// <summary>Minuten aus „h:m“ wie _mins (int() je Teil, auch „24:00“), sonst null.</summary>
    public static int? Minuten(string? t)
    {
        var teile = (t ?? "").Split(':');
        const NumberStyles st = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign;
        return teile.Length == 2 && int.TryParse(teile[0], st, CultureInfo.InvariantCulture, out var h)
                                 && int.TryParse(teile[1], st, CultureInfo.InvariantCulture, out var mi)
            ? h * 60 + mi : null;
    }

    /// <summary>Zahl (Komma erlaubt), sonst null.</summary>
    public static double? Zahl(string? text)
    {
        var t = (text ?? "").Trim().Replace(",", ".");
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Dauer einer Dienstart in Stunden; ohne Uhrzeit der Stundenansatz „std“.</summary>
    public static double Stunden(JsonObject? dienst)
    {
        if (dienst is null) return 0;
        var a = Uhrzeit(dienst.Text("start"));
        var b = Uhrzeit(dienst.Text("end"));
        if (a is null || b is null || !dienst.Hat("start") || !dienst.Hat("end"))
        {
            var t = dienst.Text("std").Trim();
            return t.Length == 0 ? 0 : Math.Max(0, Zahl(t) ?? 0);
        }
        var h = (b.Value - a.Value) / 60.0;
        return h <= 0 ? h + 24 : h;
    }

    /// <summary>„7,5“.</summary>
    /// <remarks>Gerundet nach dem genauen Binärwert, bei genau ,x5 zur geraden Ziffer (5,25 → 5,2).</remarks>
    public static string StdText(double h)
    {
        if (double.IsNaN(h) || double.IsInfinity(h)) return h.ToString(CultureInfo.InvariantCulture);
        var genau = decimal.Parse(h.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        return Math.Round(genau, 1, MidpointRounding.ToEven).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');
    }

    /// <summary>Dateiname ohne Sonderzeichen.</summary>
    public static string SichererName(string text)
    {
        var t = text.Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("Ä", "Ae").Replace("Ö", "Oe")
            .Replace("Ü", "Ue").Replace("ß", "ss");
        t = Regex.Replace(t, "[^A-Za-z0-9_-]+", "_").Trim('_');
        return t.Length > 0 ? t : "Mitarbeiter";
    }

    public static bool FarbeOk(string? c) => c is not null && FarbMuster().IsMatch(c);

    /// <summary>Stunden pro Monat: leer = null, sonst 0–744.</summary>
    public static double? StundenLesen(string? text)
    {
        var t = (text ?? "").Trim().Replace(",", ".");
        if (t.Length == 0) return null;
        if (Zahl(t) is not { } v) throw new PlanFehler($"„{text}“ ist keine Zahl.");
        if (v < 0 || v > 744) throw new PlanFehler($"„{text}“: bitte Stunden pro Monat zwischen 0 und 744 angeben.");
        return v;
    }

    /// <summary>Mindestruhezeit aus den Einstellungen: 0–24, Standard 11.</summary>
    public static double Ruhezeit(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 11;
        return Zahl(text) is { } v && !double.IsNaN(v) ? Math.Max(0, Math.Min(24, v)) : 11;
    }

    /// <summary>„11“ bzw. „10,5“.</summary>
    public static string RuhezeitText(double h) => h.ToString("G", CultureInfo.InvariantCulture).Replace('.', ',');

    // ----------------------------------------------------------------- Rhythmen
    private static List<string>? ZaehlungAuswerten(string text)
    {
        var teile = Regex.Split(text.Trim(), @"\s*(?:,|;|\+|\bund\b)\s*", RegexOptions.IgnoreCase).Where(p => p.Trim().Length > 0);
        var aus = new List<string>();
        foreach (var p in teile)
        {
            var m = ZaehlMuster().Match(p);
            if (!m.Success) return null;
            if (!int.TryParse(m.Groups[1].Value, out var n) || n is < 1 or > 60)
                throw new PlanFehler($"„{p.Trim()}“ – Anzahl der Tage muss zwischen 1 und 60 liegen.");
            aus.AddRange(Enumerable.Repeat(m.Groups[2].Value.StartsWith('f') || m.Groups[2].Value.StartsWith('F') ? "f" : Arbeit, n));
        }
        return aus.Count > 0 ? aus : null;
    }

    /// <summary>parse_rhythm: „4 Tage Arbeit, 2 Tage frei“, „T1,T1,f,f“ oder „Mo-Fr=L1,Sa-So=f | …“.</summary>
    public static Rhythmus RhythmusLesen(string? text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new PlanFehler("Rhythmus fehlt.");
        if (ZaehlungAuswerten(text) is { } folge) return new Rhythmus(true, folge, []);
        if (text.Contains('='))
        {
            var wochen = new List<string[]>();
            foreach (var wk in text.Split('|'))
            {
                var tage = Enumerable.Repeat("_", 7).ToArray();
                foreach (var roh in Regex.Split(wk, "[,;]+"))
                {
                    var teil = roh.Trim();
                    if (teil.Length == 0) continue;
                    if (!teil.Contains('=')) throw new PlanFehler($"„{teil}“ – erwartet wird z. B. Mo-Fr=L1");
                    var p = teil.IndexOf('=');
                    var (bereich, code) = (teil[..p].Trim(), teil[(p + 1)..].Trim());
                    var (i, k) = Bereich(bereich, $"Unbekannter Wochentag in „{teil}“ (Mo, Di, Mi, Do, Fr, Sa, So).");
                    for (var off = 0; off < Mod(k - i, 7) + 1; off++) tage[(i + off) % 7] = code;
                }
                wochen.Add(tage);
            }
            return new Rhythmus(false, [], wochen);
        }
        return new Rhythmus(true, Regex.Split(text, @"[,\s;]+").Where(c => c.Length > 0).ToList(), []);
    }

    private static int Mod(int a, int b) => ((a % b) + b) % b;

    private static (int, int) Bereich(string bereich, string fehler)
    {
        var p = bereich.IndexOf('-');
        var a = p < 0 ? bereich : bereich[..p];
        var b = p < 0 ? "" : bereich[(p + 1)..];
        static string Kurz(string s) { s = s.Trim().ToLowerInvariant(); return s.Length > 2 ? s[..2] : s; }
        if (Wochentag.TryGetValue(Kurz(a), out var i) && Wochentag.TryGetValue(Kurz(b.Length > 0 ? b : a), out var k))
            return (i, k);
        throw new PlanFehler(fehler);
    }

    /// <summary>Alle Kürzel eines Rhythmus.</summary>
    public static HashSet<string> RhythmusCodes(string? text) => [.. RhythmusLesen(text).AlleCodes];

    /// <summary>
    /// Wochentage als Menge (0 = Mo … 6 = So, 7 = Feiertag, 8 = nie an Feiertagen). Leer = alle Tage.
    /// Beispiele: „Sa-So“, „Mo,Mi,Fr“, „Sa,So,Ft“, „Sa, !Ft“.
    /// </summary>
    public static HashSet<int> TageLesen(string? text)
    {
        text = Regex.Replace((text ?? "").Trim(), @"ohne\s+(ft|feiertage?)", "!ft", RegexOptions.IgnoreCase);
        if (text.Length == 0) return [0, 1, 2, 3, 4, 5, 6];
        var aus = new HashSet<int>();
        foreach (var teil in Regex.Split(text, @"[,;\s]+"))
        {
            if (teil.Length == 0) continue;
            var l = teil.ToLowerInvariant();
            if (l is "ft" or "feiertag" or "feiertage") { aus.Add(7); continue; }
            if (l is "!ft" or "!feiertag" or "!feiertage" or "ohneft") { aus.Add(8); continue; }
            var (i, k) = Bereich(teil, $"Unbekannter Wochentag „{teil}“ (Mo, Di, Mi, Do, Fr, Sa, So, Ft)");
            for (var off = 0; off < Mod(k - i, 7) + 1; off++) aus.Add((i + off) % 7);
        }
        return aus;
    }

    [GeneratedRegex(@"^([0-9]{1,2})\.([0-9]{1,2})\.([0-9]{4})\z")]
    private static partial Regex DatumMuster();

    [GeneratedRegex(@"^(2[0-3]|[01][0-9]|[0-9]):([0-5][0-9]|[0-9])\z")]
    private static partial Regex UhrzeitMuster();

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}\z")]
    private static partial Regex FarbMuster();

    [GeneratedRegex(@"^\s*(\d+)\s*(?:tage?\s+)?(arbeit(?:stage?)?|dienste?|a|frei|f)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ZaehlMuster();
}
