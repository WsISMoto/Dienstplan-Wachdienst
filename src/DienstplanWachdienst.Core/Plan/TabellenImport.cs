using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExcelDataReader;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Ein Monatsblock „Arbeitsplan &lt;Monat&gt; &lt;Jahr&gt;“: Startzeile, Endzeile (exklusiv), Monat, Jahr.</summary>
public sealed record Monatsblock(int Start, int Ende, int Monat, int Jahr)
{
    public string Text => $"{CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetMonthName(Monat)} {Jahr}";
}

public sealed record LegendenEintrag(string Name, string Start, string Ende);

public sealed record ImportBlock(int Jahr, int Monat, List<(string Name, Dictionary<int, string> Tage)> Mitarbeiter,
    Dictionary<string, LegendenEintrag> Legende);

public sealed record ImportStatistik(int NeueMitarbeiter, int Eintraege, List<string> NeueDienstarten, List<string> Monatszeiten);

/// <summary>
/// Plan aus einer Tabelle (.ods/.xlsx) übernehmen. Erwartet je Monat eine Zeile „Arbeitsplan Dezember 2026“ in Spalte A, darunter die Tageszeile.
/// </summary>
public static partial class TabellenImport
{
    private static readonly string[] Monate =
        ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];

    /// <summary>Farben neuer Dienstarten nach dem ersten Buchstaben (PALETTE).</summary>
    public static readonly IReadOnlyDictionary<string, string> Palette = new Dictionary<string, string>
    {
        ["T"] = "#FFE699", ["V"] = "#C9E4A8", ["S"] = "#F8CBAD", ["N"] = "#9DC3E6", ["W"] = "#D9C3E8", ["L"] = "#A9D9D0",
    };

    // ----------------------------------------------------------------- Lesen
    public static List<List<string>> Lesen(string pfad)
    {
        var ext = Path.GetExtension(pfad).TrimStart('.').ToLowerInvariant();
        if (ext == "ods") return OdsLesen(pfad);
        if (ext is "xlsx" or "xlsm") return XlsxLesen(pfad);
        throw new PlanFehler("Bitte eine .ods- oder .xlsx-Datei wählen.");
    }

    private static readonly XNamespace T = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace O = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace X = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    /// <summary>read_ods: erste Tabelle, wiederholte Zeilen/Spalten ausgeschrieben, Uhrzeiten als „HH:MM“.</summary>
    public static List<List<string>> OdsLesen(string pfad, int maxSpalten = 80)
    {
        XDocument xml;
        using (var zip = ZipFile.OpenRead(pfad))
        {
            var e = zip.GetEntry("content.xml") ?? throw new PlanFehler("content.xml fehlt – keine ODS-Datei?");
            using var s = e.Open();
            xml = XDocument.Load(s);
        }
        var tabelle = xml.Descendants(T + "table").FirstOrDefault() ?? throw new PlanFehler("Keine Tabelle in der Datei.");
        var zeilen = new List<List<string>>();
        foreach (var r in tabelle.Descendants(T + "table-row"))
        {
            var wdh = Zahl(r.Attribute(T + "number-rows-repeated"));
            var zeile = new List<string>();
            foreach (var c in r.Elements())
            {
                if (c.Name != T + "table-cell" && c.Name != T + "covered-table-cell") continue;
                string txt;
                if ((string?)c.Attribute(O + "value-type") == "time")
                {
                    var m = Regex.Match((string?)c.Attribute(O + "time-value") ?? "", @"PT(\d+)H(\d+)M");
                    txt = m.Success ? $"{int.Parse(m.Groups[1].Value):00}:{int.Parse(m.Groups[2].Value):00}" : "";
                }
                else
                    txt = string.Join("\n", c.Elements(X + "p").Select(p => string.Concat(p.DescendantNodes().OfType<XText>().Select(t => t.Value)))).Trim();
                var sp = Zahl(c.Attribute(T + "number-columns-repeated"));
                if (sp > 50 && txt.Length == 0) continue;
                for (var i = 0; i < sp; i++) zeile.Add(txt);
            }
            if (zeile.Count > maxSpalten) zeile.RemoveRange(maxSpalten, zeile.Count - maxSpalten);
            var n = zeile.Any(t => t.Length > 0) ? wdh : Math.Min(wdh, 1);
            for (var i = 0; i < n; i++) zeilen.Add(zeile);
        }
        return zeilen;
    }

    private static int Zahl(XAttribute? a) => a is not null && int.TryParse(a.Value, out var n) ? n : 1;

    /// <summary>Erste Tabelle einer .xlsx: Uhrzeit/Datum → „HH:MM“, ganze Zahlen ohne Nachkommastellen.</summary>
    public static List<List<string>> XlsxLesen(string pfad)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var s = File.Open(pfad, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = ExcelReaderFactory.CreateOpenXmlReader(s);
        var zeilen = new List<List<string>>();
        while (r.Read())
        {
            var z = new List<string>(r.FieldCount);
            for (var i = 0; i < r.FieldCount; i++) z.Add(XlsxWert(r.GetValue(i)));
            zeilen.Add(z);
        }
        return zeilen;
    }

    internal static string XlsxWert(object? v) => v switch
    {
        null => "",
        DateTime d => d.ToString("HH:mm", CultureInfo.InvariantCulture),
        TimeSpan t => $"{(int)t.TotalHours % 24:00}:{t.Minutes:00}",
        double f when f == Math.Floor(f) && Math.Abs(f) < 1e15 => ((long)f).ToString(CultureInfo.InvariantCulture),
        double f => f.ToString("R", CultureInfo.InvariantCulture),
        bool b => b ? "True" : "False",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "",
    };

    // ----------------------------------------------------------------- Auswerten
    [GeneratedRegex(@"^\d{1,2}:\d{2}$")] private static partial Regex Zeit();
    [GeneratedRegex(@"^[A-Za-z]\d$")] private static partial Regex Kuerzel();
    [GeneratedRegex(@"[A-Za-z]\d")] private static partial Regex KuerzelIrgendwo();
    [GeneratedRegex(@"(Januar|Februar|März|April|Mai|Juni|Juli|August|September|Oktober|November|Dezember)\s+(\d{2,4})")]
    private static partial Regex MonatJahr();

    private static string Zelle(List<List<string>> zeilen, int r, int c) =>
        r >= 0 && r < zeilen.Count && c >= 0 && c < zeilen[r].Count ? zeilen[r][c] : "";

    /// <summary>Monatsblöcke: Zeile mit „Arbeitsplan &lt;Monat&gt; &lt;Jahr&gt;“ in Spalte A.</summary>
    public static List<Monatsblock> BloeckeFinden(List<List<string>> zeilen)
    {
        var starts = new List<(int Zeile, int Monat, int Jahr)>();
        for (var i = 0; i < zeilen.Count; i++)
        {
            var a = zeilen[i].Count > 0 ? zeilen[i][0] : "";
            if (!a.StartsWith("arbeitsplan", StringComparison.OrdinalIgnoreCase)) continue;
            var m = MonatJahr().Match(a);
            if (!m.Success) continue;
            var y = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            starts.Add((i, Array.IndexOf(Monate, m.Groups[1].Value) + 1, y < 100 ? y + 2000 : y));
        }
        return starts.Select((s, k) => new Monatsblock(s.Zeile, k + 1 < starts.Count ? starts[k + 1].Zeile : zeilen.Count, s.Monat, s.Jahr))
            .ToList();
    }

    /// <summary>Mitarbeiterzeilen und Legende eines Blocks.</summary>
    public static ImportBlock BlockLesen(List<List<string>> zeilen, Monatsblock b)
    {
        var nd = DateTime.DaysInMonth(b.Jahr, b.Monat);
        Dictionary<int, int>? tagSpalten = null;
        var kopf = -1;
        for (var r = b.Start + 1; r < Math.Min(b.Start + 5, b.Ende); r++)
        {
            var cols = new Dictionary<int, int>();
            for (var c = 0; c < zeilen[r].Count; c++)
                if (Regeln.IstZahl(zeilen[r][c]) && int.TryParse(zeilen[r][c], out var d) && d >= 1 && d <= nd) cols[c] = d;
            if (cols.Count >= 10)
            {
                (tagSpalten, kopf) = (cols, r);
                break;
            }
        }
        if (tagSpalten is null) throw new PlanFehler("Kopfzeile mit den Tagen (1, 2, 3 …) nicht gefunden.");

        var leute = new List<(string, Dictionary<int, string>)>();
        for (var r = kopf + 1; r < b.Ende; r++)
        {
            var label = Zelle(zeilen, r, 0).Trim();
            if (label.Length == 0) continue;
            if (KuerzelIrgendwo().IsMatch(label) || label.Contains('/') || label.Length == 1 || char.IsDigit(label[0]))
                break;   // ab hier Besetzungs-/Hilfszeilen
            var tage = new Dictionary<int, string>();
            foreach (var (c, d) in tagSpalten)
                if (Zelle(zeilen, r, c).Trim() is { Length: > 0 } v) tage[d] = v;
            leute.Add((label, tage));
        }

        var legende = new Dictionary<string, LegendenEintrag>();
        var ersteSpalte = tagSpalten.Keys.Max() + 2;
        for (var r = b.Start; r < b.Ende; r++)
            for (var c = ersteSpalte; c < 55; c++)
            {
                var code = Zelle(zeilen, r, c).Trim();
                if (!Kuerzel().IsMatch(code)) continue;
                var name = Zelle(zeilen, r, c + 1).Trim();
                var a = Zelle(zeilen, r + 1, c + 1).Trim();
                var e = Zelle(zeilen, r + 2, c + 1).Trim();
                legende[code] = new LegendenEintrag(name is "#" or "" || Zeit().IsMatch(name) ? "" : name,
                    Zeit().IsMatch(a) ? a : "", Zeit().IsMatch(e) ? e : "");
            }
        return new ImportBlock(b.Jahr, b.Monat, leute, legende);
    }

    // ----------------------------------------------------------------- Übernehmen
    /// <summary>Mitarbeiter, Pläne und Dienstarten (inkl. Monatsabweichungen) übernehmen.</summary>
    public static ImportStatistik Uebernehmen(Plandaten daten, ImportBlock block, ISet<string> gewaehlt)
    {
        var w = daten.Wurzel;
        var key = Plandaten.MonatsSchluessel(block.Jahr, block.Monat);
        var vorlage = new Dictionary<string, JsonObject>();
        foreach (var s in w.Liste("shifts").Objekte()) vorlage[s.Text("code")] = s;
        int neu = 0, zellen = 0;
        var neueDienste = new List<string>();
        var monatszeiten = new List<string>();
        var benutzt = new HashSet<string>();
        var plan = daten.Plaene.Unterobjekt(key);
        var liste = w.Liste("employees");
        foreach (var (label, tage) in block.Mitarbeiter)
        {
            if (!gewaehlt.Contains(label)) continue;
            var emp = liste.Objekte().FirstOrDefault(e => string.Equals(e.Text("name").ToLowerInvariant(), label.ToLowerInvariant(), StringComparison.Ordinal));
            if (emp is null)
            {
                emp = new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString("N")[..8], ["name"] = label, ["email"] = "", ["rhythm"] = "", ["rhythm_start"] = "",
                };
                liste.Add(emp);
                neu++;
            }
            var t = new JsonObject();
            foreach (var (d, c) in tage) t[d.ToString(CultureInfo.InvariantCulture)] = c;
            plan[emp.Text("id")] = t;
            zellen += tage.Count;
            benutzt.UnionWith(tage.Values);
        }
        var alle = benutzt.Union(block.Legende.Keys).Distinct().ToList();
        alle.Sort(string.CompareOrdinal);
        foreach (var code in alle)
        {
            var info = block.Legende.GetValueOrDefault(code);
            if (!vorlage.ContainsKey(code) && benutzt.Contains(code))
            {
                var s = new JsonObject
                {
                    ["code"] = code, ["name"] = info?.Name is { Length: > 0 } n ? n : code, ["start"] = info?.Start ?? "",
                    ["end"] = info?.Ende ?? "", ["color"] = Palette.GetValueOrDefault(code[..1].ToUpperInvariant(), "#FFFFFF"), ["soll"] = "",
                };
                w.Liste("shifts").Add(s);
                vorlage[code] = s;
                neueDienste.Add(code);
            }
            else if (vorlage.TryGetValue(code, out var tv) && info is { Start.Length: > 0 })
            {
                var diff = new List<(string, string)>();
                if (info.Start != tv.Text("start")) diff.Add(("start", info.Start));
                if (info.Ende.Length > 0 && info.Ende != tv.Text("end")) diff.Add(("end", info.Ende));
                if (diff.Count == 0) continue;
                var ziel = w.Unterobjekt("month_shifts").Unterobjekt(key).Unterobjekt(code);
                foreach (var (k, v) in diff) ziel[k] = v;
                monatszeiten.Add(code);
            }
        }
        daten.StandardsErgaenzen();
        return new ImportStatistik(neu, zellen, neueDienste, monatszeiten);
    }
}
