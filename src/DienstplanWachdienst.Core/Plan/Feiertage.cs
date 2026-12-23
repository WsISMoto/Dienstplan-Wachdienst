using System.Text.RegularExpressions;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Gesetzliche Feiertage (bundesweit + Bundesland) und eigene freie Tage.</summary>
public sealed partial class Feiertage
{
    /// <summary>Anzeige-Name → Kürzel (STATES).</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> Laender =
    [
        new("Nur bundesweite Feiertage", ""), new("Baden-Württemberg", "BW"), new("Bayern", "BY"), new("Berlin", "BE"),
        new("Brandenburg", "BB"), new("Bremen", "HB"), new("Hamburg", "HH"), new("Hessen", "HE"),
        new("Mecklenburg-Vorpommern", "MV"), new("Niedersachsen", "NI"), new("Nordrhein-Westfalen", "NW"),
        new("Rheinland-Pfalz", "RP"), new("Saarland", "SL"), new("Sachsen", "SN"), new("Sachsen-Anhalt", "ST"),
        new("Schleswig-Holstein", "SH"), new("Thüringen", "TH"),
    ];

    private readonly Dictionary<int, Dictionary<DateOnly, string>> _cache = [];

    /// <summary>Kürzel des Bundeslands ("" = nur bundesweit).</summary>
    public string Land { get; }
    public IReadOnlyList<(int Tag, int Monat, int? Jahr)> Extra { get; }

    /// <param name="bundesland">Name wie in den Einstellungen (unbekannt = nur bundesweit).</param>
    /// <param name="extraText">„24.12., 31.12.2026“ – ungültiger Text wird ignoriert (wie set_holiday_config).</param>
    public Feiertage(string bundesland = "", string extraText = "")
    {
        Land = Laender.FirstOrDefault(l => l.Key == bundesland).Value ?? "";
        try
        {
            Extra = ExtraTageLesen(extraText);
        }
        catch (PlanFehler)
        {
            Extra = [];
        }
    }

    public static DateOnly Ostern(int y)
    {
        int a = y % 19, b = y / 100, c = y % 100;
        int d = b / 4, e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = Mod(19 * a + b - d - g + 15, 30);
        int i = c / 4, k = c % 4;
        var l = Mod(32 + 2 * e + 2 * i - h - k, 7);
        var m = (a + 11 * h + 22 * l) / 451;
        var monat = (h + l - 7 * m + 114) / 31;
        return new DateOnly(y, monat, (h + l - 7 * m + 114) % 31 + 1);
    }

    private static int Mod(int a, int b) => ((a % b) + b) % b;

    /// <summary>{Datum: Name} des Jahres.</summary>
    public IReadOnlyDictionary<DateOnly, string> ImJahr(int jahr)
    {
        if (_cache.TryGetValue(jahr, out var fertig)) return fertig;
        var e = Ostern(jahr);
        var h = new Dictionary<DateOnly, string>
        {
            [new DateOnly(jahr, 1, 1)] = "Neujahr", [e.AddDays(-2)] = "Karfreitag", [e.AddDays(1)] = "Ostermontag",
            [new DateOnly(jahr, 5, 1)] = "Tag der Arbeit", [e.AddDays(39)] = "Christi Himmelfahrt",
            [e.AddDays(50)] = "Pfingstmontag", [new DateOnly(jahr, 10, 3)] = "Tag der Deutschen Einheit",
            [new DateOnly(jahr, 12, 25)] = "1. Weihnachtstag", [new DateOnly(jahr, 12, 26)] = "2. Weihnachtstag",
        };
        bool In(params string[] l) => l.Contains(Land);
        if (In("BW", "BY", "ST")) h[new DateOnly(jahr, 1, 6)] = "Heilige Drei Könige";
        if (In("BE", "MV")) h[new DateOnly(jahr, 3, 8)] = "Internationaler Frauentag";
        if (In("BW", "BY", "HE", "NW", "RP", "SL")) h[e.AddDays(60)] = "Fronleichnam";
        if (Land == "SL") h[new DateOnly(jahr, 8, 15)] = "Mariä Himmelfahrt";
        if (Land == "TH") h[new DateOnly(jahr, 9, 20)] = "Weltkindertag";
        if (In("BB", "HB", "HH", "MV", "NI", "SN", "ST", "SH", "TH")) h[new DateOnly(jahr, 10, 31)] = "Reformationstag";
        if (In("BW", "BY", "NW", "RP", "SL")) h[new DateOnly(jahr, 11, 1)] = "Allerheiligen";
        if (Land == "SN")
        {
            var d = new DateOnly(jahr, 11, 22);
            while (d.DayOfWeek != DayOfWeek.Wednesday) d = d.AddDays(-1);
            h[d] = "Buß- und Bettag";
        }
        if (Land == "BB")
        {
            h[e] = "Ostersonntag";
            h[e.AddDays(49)] = "Pfingstsonntag";
        }
        foreach (var (tag, monat, j) in Extra)
            if (j is null || j == jahr)
                if (monat is >= 1 and <= 12 && tag >= 1 && tag <= DateTime.DaysInMonth(jahr, monat))
                    h[new DateOnly(jahr, monat, tag)] = "freier Tag";
        _cache[jahr] = h;
        return h;
    }

    public bool Ist(DateOnly datum) => ImJahr(datum.Year).ContainsKey(datum);

    public string? Name(DateOnly datum) => ImJahr(datum.Year).GetValueOrDefault(datum);

    /// <summary>'24.12., 31.12.2026' → [(24, 12, null), (31, 12, 2026)]; ohne Jahr = jedes Jahr.</summary>
    public static List<(int Tag, int Monat, int? Jahr)> ExtraTageLesen(string? text)
    {
        var aus = new List<(int, int, int?)>();
        foreach (var teil in Regex.Split((text ?? "").Trim(), @"[;,\s]+"))
        {
            if (teil.Length == 0) continue;
            var m = ExtraMuster().Match(teil);
            if (!m.Success)
                throw new PlanFehler($"„{teil}“ – bitte TT.MM. (jedes Jahr) oder TT.MM.JJJJ eingeben.");
            int tag = int.Parse(m.Groups[1].Value), monat = int.Parse(m.Groups[2].Value);
            int? jahr = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : null;
            var j = jahr ?? 2000;
            if (j < 1 || monat is < 1 or > 12 || tag < 1 || tag > DateTime.DaysInMonth(j, monat))
                throw new PlanFehler($"„{teil}“ ist kein gültiges Datum.");
            aus.Add((tag, monat, jahr));
        }
        return aus;
    }

    [GeneratedRegex(@"^([0-9]{1,2})\.([0-9]{1,2})\.([0-9]{4})?\z")]
    private static partial Regex ExtraMuster();
}

/// <summary>Eingabe nicht lesbar – Text ist für den Benutzer gedacht.</summary>
public sealed class PlanFehler(string text) : Exception(text);
