using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using Dienste = System.Collections.Generic.Dictionary<string, System.Text.Json.Nodes.JsonObject>;
using Monat = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, string>>;
using Tage = System.Collections.Generic.Dictionary<string, string>;

namespace DienstplanWachdienst.Core.Plan;

public sealed record Ruheverstoss(string Eid, DateOnly D1, string C1, DateOnly D2, string C2, double H, DateTime Ende, DateTime Beginn)
{
    public string Name { get; set; } = "";
}

public sealed record Stundenproblem(string Name, double Stunden, bool Ueber, double Grenze);

public sealed record Luecke(DateOnly Datum, string Text);

public sealed record Unterbesetzung(DateOnly Datum, string Code, int Ist, int Soll);

/// <summary>Ergebnis der Rhythmus-Automatik: gesetzte Tage, nicht erlaubte Dienste, Bericht je Mitarbeiter.</summary>
public sealed record RhythmusErgebnis(int Gesetzt, List<string> Warnungen, List<string> Bericht);

/// <summary>Wer kann einspringen? – beste zuerst.</summary>
public sealed record Einspringer(JsonObject Mitarbeiter, string Aktuell, bool Belegt, List<Ruheverstoss> Ruhe, double Stunden,
    double Danach, double? Min, double? Max, List<string> Hinweise, bool Beifahrer, bool AusserRhythmus);

/// <summary>Wer ist an dem Tag unterwegs?</summary>
public sealed record TagesUebersicht(
    List<(string Start, string Name, string Code, JsonObject Dienst)> Heute,
    List<(string Name, string Code, JsonObject Dienst)> VomVortag,
    List<(string Name, string Code, string Bezeichnung)> Abwesend);

/// <summary>
/// Planlogik: Dienstarten je Monat, Rhythmen, Abwesenheiten, Besetzung,
/// Lücken, Ruhezeiten, Stunden, Einspringer. Arbeitet direkt auf den JSON-Daten, damit das Format gleich bleibt.
/// Feiertage und Mindestruhezeit kommen aus den Einstellungen dieses PCs.
/// </summary>
public sealed partial class Planlogik(Plandaten daten, Feiertage? feiertage = null, double ruhezeit = 11)
{
    public const int MaxAmStueck = 4;   // ASSIST_MAX_ROW
    public const double AzubiStunden = 160;
    private static readonly string[] Leer = ["_", "?", "."];

    public Plandaten Daten { get; } = daten;
    public Feiertage Feiertage { get; } = feiertage ?? new Feiertage();
    public double Ruhezeit { get; } = ruhezeit;

    private JsonObject W => Daten.Wurzel;
    private IEnumerable<JsonObject> Mitarbeiter => W.Liste("employees").Objekte();
    private IEnumerable<JsonObject> Schichten => W.Liste("shifts").Objekte();
    private JsonObject Plaene => W.Unterobjekt("plans");

    private static string Key(int y, int m) => Plandaten.MonatsSchluessel(y, m);
    private static string Key(DateOnly d) => Key(d.Year, d.Month);
    private static string DM(DateOnly d) => d.ToString("dd.MM.", CultureInfo.InvariantCulture);
    private static string Id(JsonObject e) => e.Text("id");
    private static string Name(JsonObject e) => e.Text("name");

    // ----------------------------------------------------------------- Zugriff auf den Plan
    public JsonObject? MonatJson(string key) => Plaene[key] as JsonObject;

    /// <summary>plans.setdefault(key, {})</summary>
    public JsonObject MonatAnlegen(string key) => Plaene.Unterobjekt(key);

    private static JsonObject TageAnlegen(JsonObject monat, string eid) => monat.Unterobjekt(eid);

    private static string CodeIn(JsonObject? monat, string eid, string tag) =>
        (monat?[eid] as JsonObject)?.Text(tag) ?? "";

    /// <summary>Lesesicht eines Monats: Mitarbeiter-ID → Tag → Kürzel (Reihenfolge wie in der Datei).</summary>
    public static Monat Ansicht(JsonObject? monat)
    {
        var aus = new Monat();
        if (monat is null) return aus;
        foreach (var (eid, n) in monat)
        {
            var t = new Tage();
            if (n is JsonObject tage)
                foreach (var (k, _) in tage) t[k] = tage.Text(k);
            aus[eid] = t;
        }
        return aus;
    }

    private static string Get(Tage? t, string k) => t is not null && t.TryGetValue(k, out var v) ? v : "";

    // ----------------------------------------------------------------- Mehrere Dienste an einem Tag
    /// <summary>Trenner für mehrere Dienste an einem Tag: „W1+L2“ = erst W1, danach L2 (Reihenfolge = zeitliche Folge).</summary>
    public const char Plus = '+';

    /// <summary>Kürzel eines Tageseintrags: "" → [], „W1“ → [W1], „W1+L2“ → [W1, L2].</summary>
    public static string[] Teile(string? eintrag) => string.IsNullOrEmpty(eintrag)
        ? [] : eintrag.Split(Plus, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool Enthaelt(string? eintrag, string code) => Teile(eintrag).Contains(code);

    /// <summary>
    /// Steht an dem Tag genehmigter Urlaub (Abwesenheit mit einer Dienstart „…Urlaub…“, Zelle trägt dieses Kürzel)?
    /// Solche Tage ändert das Programm nur nach Rückfrage.
    /// </summary>
    public static bool UrlaubGesperrt(Plandaten plan, string mitarbeiterId, DateOnly tag, string zelle,
        IEnumerable<Abgleich.UrlaubZustimmung>? zustimmungen = null)
    {
        var codes = plan.Dienstarten.Where(d => d.Name.Contains("urlaub", StringComparison.OrdinalIgnoreCase)).Select(d => d.Code).ToHashSet();
        if (codes.Count == 0 || !Teile(zelle).Any(codes.Contains)) return false;
        var iso = tag.ToString("yyyy-MM-dd");
        bool Deckt(string von, string bis) => string.CompareOrdinal(von, iso) <= 0 && string.CompareOrdinal(iso, bis) <= 0;
        return plan.Abwesenheiten.Any(a => a.MitarbeiterId == mitarbeiterId && codes.Contains(a.Code) && Deckt(a.Von, a.Bis))
            && zustimmungen?.Any(z => z.DienstplanId == mitarbeiterId && z.Antwort == "ja" && z.Von <= tag && tag <= z.Bis) != true;
    }

    public static string Verbinden(IEnumerable<string> codes) => string.Join(Plus, codes.Where(c => c.Length > 0));

    /// <summary>Erstes (bzw. mit <paramref name="letzter"/> letztes) Kürzel mit Uhrzeit des Tages oder "" – für die Ruhezeit
    /// zählt bei „W1+L2“ vorher W1 und danach L2.</summary>
    public string RandCode(string eid, DateOnly datum, bool letzter, Dienste? dienste = null)
    {
        dienste ??= Dienstarten(Key(datum));
        var t = Teile(CodeAm(eid, datum)).Where(c => Hole(dienste, c)?.Wahr("start") == true);
        return (letzter ? t.LastOrDefault() : t.FirstOrDefault()) ?? "";
    }

    // ----------------------------------------------------------------- Dienstarten
    /// <summary>Dienstarten für einen Monat: Vorlage + monatliche Abweichungen von Zeiten/Bezeichnung.</summary>
    public Dienste Dienstarten(string key)
    {
        var ov = (W["month_shifts"] as JsonObject)?[key] as JsonObject;
        var aus = new Dienste();
        foreach (var s in Schichten)
        {
            var t = s.DeepClone().AsObject();
            if (ov?[s.Text("code")] is JsonObject o)
                foreach (var (k, v) in o)
                    if (k is "start" or "end" or "name") t[k] = v?.DeepClone();
            aus[s.Text("code")] = t;
        }
        return aus;
    }

    private static JsonObject? Hole(Dienste d, string? code) => code is not null && d.TryGetValue(code, out var s) ? s : null;

    private static string Gruppe(Dienste d, string code) => Hole(d, code)?.Text("gruppe") ?? "";

    /// <summary>Ist die Dienstart an dem Datum vorgesehen („Besetzen an“)? Feiertag zählt wie Sa/So.</summary>
    public bool Vorgesehen(string tage, DateOnly datum)
    {
        HashSet<int> tg;
        try
        {
            tg = Regeln.TageLesen(tage);
        }
        catch (PlanFehler)
        {
            return true;
        }
        if (Feiertage.Ist(datum))
            return !tg.Contains(8) && tg.Overlaps([5, 6, 7]);
        var wt = tg.Where(x => x < 7).ToHashSet();
        if (wt.Count == 0 && tg.Contains(8)) wt = [0, 1, 2, 3, 4, 5, 6];
        return wt.Contains(Regeln.Wt(datum));
    }

    public bool Vorgesehen(JsonObject dienst, DateOnly datum) => Vorgesehen(dienst.Text("tage"), datum);

    /// <summary>Soll gesetzt und Tag vorgesehen.</summary>
    public bool Benoetigt(JsonObject dienst, DateOnly datum) => Regeln.IstZahl(dienst.Text("soll")) && Vorgesehen(dienst, datum);

    public static bool BrauchtFuehrerschein(JsonObject? dienst) => dienst is not null && dienst.Wahr("fs");

    public static List<string> AbdeckungsCodes(JsonObject dienst) => Regeln.Kuerzel(dienst.Text("abdeckung"));

    public static List<string> EntlastungsCodes(JsonObject? dienst) => Regeln.Kuerzel(dienst?.Text("entlastet"));

    // ----------------------------------------------------------------- Mitarbeiter
    /// <summary>Rhythmus-Kürzel für das Datum ("_" vor dem Start). Wirft <see cref="PlanFehler"/>.</summary>
    public static string RhythmusCode(JsonObject emp, DateOnly datum)
    {
        var r = Regeln.RhythmusLesen(emp.Text("rhythm"));
        var start = Regeln.DatumLesen(emp.Text("rhythm_start"));
        if (datum < start) return "_";
        if (r.IstZyklus)
        {
            if (r.Folge.Count == 0) throw new PlanFehler("Rhythmus ist leer.");
            return r.Folge[(datum.DayNumber - start.DayNumber) % r.Folge.Count];
        }
        var montag = start.AddDays(-Regeln.Wt(start));
        return r.Wochen[(datum.DayNumber - montag.DayNumber) / 7 % r.Wochen.Count][Regeln.Wt(datum)];
    }

    /// <summary>Was sagt der Rhythmus für den Tag? null = kein (gültiger) Rhythmus.</summary>
    public static string? RhythmusTag(JsonObject emp, DateOnly datum)
    {
        if (!(emp.Wahr("rhythm") && emp.Wahr("rhythm_start"))) return null;
        try
        {
            return RhythmusCode(emp, datum);
        }
        catch (PlanFehler)
        {
            return null;
        }
    }

    /// <summary>null = alle erlaubt, sonst erlaubte Kürzel + alle Dienstarten ohne Uhrzeit.</summary>
    public HashSet<string>? ErlaubteCodes(JsonObject emp)
    {
        var roh = Regeln.Kuerzel(emp.Text("allowed"));
        if (roh.Count == 0) return null;
        return [.. roh, .. Schichten.Where(x => !x.Wahr("start")).Select(x => x.Text("code"))];
    }

    public HashSet<string> OhneFuehrerschein() => [.. Mitarbeiter.Where(e => e.Wahr("no_license")).Select(Id)];

    /// <summary>Plan ohne Beifahrer-Einträge in Fahrdiensten.</summary>
    public Monat FahrerPlan(Monat plan, Dienste dienste)
    {
        var bf = OhneFuehrerschein();
        if (bf.Count == 0) return plan;
        var aus = new Monat();
        foreach (var (eid, tage) in plan)
            aus[eid] = bf.Contains(eid)
                ? tage.Select(kv => (kv.Key, V: Verbinden(Teile(kv.Value).Where(c => !BrauchtFuehrerschein(Hole(dienste, c))))))
                    .Where(kv => kv.V.Length > 0).ToDictionary(kv => kv.Key, kv => kv.V)
                : tage;
        return aus;
    }

    /// <summary>Abwesenheits-Kürzel des Mitarbeiters an dem Tag oder null.</summary>
    public string? AbwesenheitCode(string eid, DateOnly datum)
    {
        var iso = datum.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var a in (W["absences"] as JsonArray)?.Objekte() ?? [])
            if (a.Text("emp") == eid && string.CompareOrdinal(a.Text("von"), iso) <= 0 && string.CompareOrdinal(iso, a.Text("bis")) <= 0)
                return a.Text("code");
        return null;
    }

    /// <summary>Erlaubte Arbeitsschichten (mit Uhrzeit) in der Reihenfolge der Eingabe.</summary>
    public List<string> Arbeitsschichten(JsonObject emp)
    {
        var mitZeit = Schichten.Where(x => x.Wahr("start")).Select(x => x.Text("code")).ToHashSet();
        var aus = new List<string>();
        foreach (var c in Regeln.Kuerzel(emp.Text("allowed")))
            if (mitZeit.Contains(c) && !aus.Contains(c)) aus.Add(c);
        return aus;
    }

    public static HashSet<string> Wunschdienste(JsonObject emp) => [.. Regeln.Kuerzel(emp.Text("prefer"))];

    public string VortagCode(string eid, DateOnly datum)
    {
        var v = datum.AddDays(-1);
        return CodeIn(MonatJson(Key(v)), eid, v.Day.ToString());
    }

    public string CodeAm(string eid, DateOnly datum) => CodeIn(MonatJson(Key(datum)), eid, datum.Day.ToString());

    /// <summary>(Min, Max) Stunden; unlesbar = (null, null).</summary>
    public static (double? Min, double? Max) Stundengrenzen(JsonObject emp)
    {
        try
        {
            return (Regeln.StundenLesen(emp.Text("min_std")), Regeln.StundenLesen(emp.Text("max_std")));
        }
        catch (PlanFehler)
        {
            return (null, null);
        }
    }

    private static double? Ziel(double? mn, double? mx) => mn is { } a && a != 0 ? a : mx;

    // ----------------------------------------------------------------- Austritt (Kündigung)
    /// <summary>Letzter Arbeitstag (Feld „austritt“, TT.MM.JJJJ) oder null (leer/unlesbar).</summary>
    public static DateOnly? Austritt(JsonObject emp)
    {
        var t = emp.Text("austritt").Trim();
        if (t.Length == 0) return null;
        try
        {
            return Regeln.DatumLesen(t);
        }
        catch (PlanFehler)
        {
            return null;
        }
    }

    /// <summary>Ist der Mitarbeiter am Datum schon ausgeschieden (nach dem letzten Arbeitstag)? Dann wird er nicht
    /// mehr eingeplant (Automatik, Assistent, Vorlage, Einspringer, freie Tage, Eintragen von Hand).</summary>
    public static bool Ausgeschieden(JsonObject emp, DateOnly datum) => Austritt(emp) is { } a && datum > a;

    public bool Ausgeschieden(string eid, DateOnly datum) => Mitarbeiter.Any(e => Id(e) == eid && Ausgeschieden(e, datum));

    /// <summary>Gehört der Mitarbeiter noch in den Monat (Austritt leer oder nicht vor dem Monatsersten)?</summary>
    public static bool ImMonat(JsonObject emp, int y, int m) => Austritt(emp) is not { } a || a >= new DateOnly(y, m, 1);

    /// <summary>Hinweistext „ausgeschieden zum …“ für Meldungen.</summary>
    public static string AustrittText(JsonObject emp) =>
        Austritt(emp) is { } a ? $"{Name(emp)} ist zum {a:dd.MM.yyyy} ausgeschieden (letzter Arbeitstag)" : "";

    // ----------------------------------------------------------------- Besetzung
    public static int Anzahl(Monat plan, string code, int tag, string? ohne = null)
    {
        var k = tag.ToString();
        return plan.Count(p => p.Key != ohne && p.Value.TryGetValue(k, out var c) && Enthaelt(c, code));
    }

    /// <summary>Ist schon eine ANDERE Schicht derselben Gruppe besetzt? → deren Kürzel.</summary>
    public static string? GruppenKonflikt(Dienste dienste, Monat plan, string code, int tag, string? ohne = null)
    {
        var g = Gruppe(dienste, code);
        if (g.Length == 0) return null;
        var k = tag.ToString();
        foreach (var (eid, tage) in plan)
        {
            if (eid == ohne) continue;
            foreach (var c in Teile(Get(tage, k)))
                if (c != code && Hole(dienste, c)?.Text("gruppe") == g) return c;
        }
        return null;
    }

    /// <summary>0 = abdeckende Schicht am gleichen Tag, 1 = vom Vortag (über Nacht).</summary>
    public static int AbdeckungVersatz(Dienste dienste, string code, string cc)
    {
        var a = Hole(dienste, code);
        var b = Hole(dienste, cc);
        if (a is null || b is null) return 0;
        if (Regeln.Minuten(a.Text("start")) is not { } s1 || Regeln.Minuten(a.Text("end")) is not { } e1
            || Regeln.Minuten(b.Text("start")) is not { } s2 || Regeln.Minuten(b.Text("end")) is not { } e2
            || !a.Hat("start") || !a.Hat("end") || !b.Hat("start") || !b.Hat("end"))
            return 0;
        e1 += e1 <= s1 ? 1440 : 0;
        e2 += e2 <= s2 ? 1440 : 0;
        for (var off = 0; off <= 1; off++)
            if (s2 - off * 1440 < e1 && s1 < e2 - off * 1440) return off;
        return 0;
    }

    /// <summary>{Kürzel: Anzahl} am letzten Tag des Vormonats.</summary>
    public Dictionary<string, int> VortagesBesetzung(int y, int m)
    {
        var (py, pm) = m > 1 ? (y, m - 1) : (y - 1, 12);
        var letzter = DateTime.DaysInMonth(py, pm).ToString();
        var pk = Key(py, pm);
        var aus = new Dictionary<string, int>();
        foreach (var tage in FahrerPlan(Ansicht(MonatJson(pk)), Dienstarten(pk)).Values)
        {
            foreach (var c in Teile(Get(tage, letzter))) aus[c] = aus.GetValueOrDefault(c) + 1;
        }
        return aus;
    }

    private static int Wert(Dictionary<string, int[]> cov, string c, int i) =>
        cov.TryGetValue(c, out var v) && v.Length > 0 ? v[i] : 0;

    /// <summary>Durch eine andere Schicht abgedeckt (W3 durch S1, W1 durch N2 vom Vortag)?</summary>
    public static bool Abgedeckt(Dienste dienste, Dictionary<string, int[]> cov, string code, int idx, Dictionary<string, int>? vortag = null)
    {
        foreach (var c in AbdeckungsCodes(dienste[code]))
        {
            var j = idx - AbdeckungVersatz(dienste, code, c);
            var n = j >= 0 ? Wert(cov, c, j) : vortag?.GetValueOrDefault(c) ?? 0;
            if (n > 0) return true;
        }
        return false;
    }

    /// <summary>„N2 am Vortag“ / „S1“.</summary>
    public static string AbdeckungsText(Dienste dienste, string code) =>
        string.Join(", ", AbdeckungsCodes(dienste[code]).Select(c => c + (AbdeckungVersatz(dienste, code, c) != 0 ? " am Vortag" : "")));

    /// <summary>Durch entlastende Schichten ersetzte Dienstarten an dem Tag.</summary>
    public HashSet<string> Entlastet(Dienste dienste, Dictionary<string, int[]> cov, int idx, DateOnly datum, Dictionary<string, int>? vortag = null)
    {
        var aus = new HashSet<string>();
        foreach (var (r, s) in dienste)
        {
            var k = Wert(cov, r, idx);
            if (k == 0) continue;
            foreach (var c in EntlastungsCodes(s))
            {
                if (k <= 0) break;
                if (!aus.Contains(c) && cov.ContainsKey(c) && dienste.ContainsKey(c) && Regeln.IstZahl(dienste[c].Text("soll"))
                    && Unterbesetzt(dienste, cov, c, idx, datum, vortag, false))
                {
                    aus.Add(c);
                    k--;
                }
            }
        }
        return aus;
    }

    /// <summary>Unter Soll – nach Gruppe, Abdeckung und Entlastung.</summary>
    public bool Unterbesetzt(Dienste dienste, Dictionary<string, int[]> cov, string code, int idx, DateOnly datum,
        Dictionary<string, int>? vortag = null, bool entlastung = true)
    {
        if (entlastung && Entlastet(dienste, cov, idx, datum, vortag).Contains(code)) return false;
        var sh = dienste[code];
        if (!Benoetigt(sh, datum)) return false;
        if (cov[code][idx] >= ZahlAus(sh.Text("soll"))) return false;
        var g = sh.Text("gruppe");
        if (g.Length > 0 && cov.Any(kv => kv.Key != code && dienste[kv.Key].Text("gruppe") == g && kv.Value[idx] > 0)) return false;
        return !Abgedeckt(dienste, cov, code, idx, vortag);
    }

    /// <summary>Dienste, die an einem Tag noch nicht ausreichend besetzt sind – für „Offene Dienste“ im Portal.</summary>
    public sealed record OffenerDienst(DateOnly Datum, string Code, string Name, string Start, string Ende);

    /// <summary>Unterbesetzte Dienste von <paramref name="ab"/> an für <paramref name="tage"/> Tage (nur Dienste mit Soll; Gruppenregeln nicht).</summary>
    public List<OffenerDienst> OffeneDienste(DateOnly ab, int tage)
    {
        var aus = new List<OffenerDienst>();
        var bis = ab.AddDays(tage - 1);
        for (var mo = new DateOnly(ab.Year, ab.Month, 1); mo <= bis; mo = mo.AddMonths(1))
        {
            var key = Plandaten.MonatsSchluessel(mo.Year, mo.Month);
            var dienste = Dienstarten(key);
            var cov = Besetzung(mo.Year, mo.Month);
            var vortag = VortagesBesetzung(mo.Year, mo.Month);
            for (var d = 1; d <= DateTime.DaysInMonth(mo.Year, mo.Month); d++)
            {
                var datum = new DateOnly(mo.Year, mo.Month, d);
                if (datum < ab || datum > bis) continue;
                foreach (var (code, sh) in dienste)
                    if (cov.ContainsKey(code) && Benoetigt(sh, datum) && Unterbesetzt(dienste, cov, code, d - 1, datum, vortag)
                        && sh.Text("start").Length > 0 && sh.Text("end").Length > 0)
                        aus.Add(new OffenerDienst(datum, code, sh.Text("name"), sh.Text("start"), sh.Text("end")));
            }
        }
        return aus;
    }

    private static int ZahlAus(string s) => int.TryParse(s, out var v) ? v : int.MaxValue;

    public static int GruppenAnzahl(Monat plan, Dienste dienste, string g, int tag, string? ohne = null)
    {
        var k = tag.ToString();
        return plan.Count(p => p.Key != ohne && Teile(Get(p.Value, k)).Any(c => Hole(dienste, c)?.Text("gruppe") == g));
    }

    private IEnumerable<JsonObject> Gruppenregeln => (W["group_rules"] as JsonArray)?.Objekte() ?? [];

    /// <summary>Fehlt in der Gruppe laut Gruppenregel noch jemand?</summary>
    public bool GruppeFehlt(Monat plan, Dienste dienste, string g, DateOnly datum, string? ohne = null)
    {
        if (g.Length == 0) return false;
        foreach (var r in Gruppenregeln)
            if (r.Text("gruppe") == g && Regeln.IstZahl(r.Text("soll")) && Vorgesehen(r.Text("tage"), datum)
                && GruppenAnzahl(plan, dienste, g, datum.Day, ohne) < ZahlAus(r.Text("soll")))
                return true;
        return false;
    }

    /// <summary>{Gruppe: [Anzahl je Tag]}.</summary>
    public Dictionary<string, int[]> GruppenBesetzung(int y, int m)
    {
        var key = Key(y, m);
        var dienste = Dienstarten(key);
        var nd = DateTime.DaysInMonth(y, m);
        var aus = new Dictionary<string, int[]>();
        foreach (var tage in FahrerPlan(Ansicht(MonatJson(key)), dienste).Values)
            foreach (var (d, eintrag) in tage)
            foreach (var code in Teile(eintrag))
            {
                var g = Gruppe(dienste, code);
                if (g.Length > 0 && Regeln.IstZahl(d) && int.TryParse(d, out var t) && t >= 1 && t <= nd)
                {
                    if (!aus.TryGetValue(g, out var v)) aus[g] = v = new int[nd];
                    v[t - 1]++;
                }
            }
        return aus;
    }

    /// <summary>{Dienstart: [Anzahl je Tag]} für Dienstarten mit Uhrzeit, die vorkommen oder ein Soll haben (coverage).</summary>
    public Dictionary<string, int[]> Besetzung(int y, int m)
    {
        var key = Key(y, m);
        var nd = DateTime.DaysInMonth(y, m);
        var dienste = Dienstarten(key);
        var zahl = dienste.Where(kv => kv.Value.Wahr("start")).ToDictionary(kv => kv.Key, _ => new int[nd]);
        foreach (var tage in FahrerPlan(Ansicht(MonatJson(key)), dienste).Values)
            foreach (var (d, eintrag) in tage)
            foreach (var code in Teile(eintrag))
                if (zahl.TryGetValue(code, out var v) && Regeln.IstZahl(d) && int.TryParse(d, out var t) && t >= 1 && t <= nd)
                    v[t - 1]++;
        return zahl.Where(kv => kv.Value.Any(x => x != 0) || Regeln.IstZahl(dienste[kv.Key].Text("soll")))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Besetzungslücken des Monats, sortiert.</summary>
    public List<Luecke> Luecken(int y, int m)
    {
        var key = Key(y, m);
        var dienste = Dienstarten(key);
        var cov = Besetzung(y, m);
        var gc = GruppenBesetzung(y, m);
        var vortag = VortagesBesetzung(y, m);
        var nd = DateTime.DaysInMonth(y, m);
        var aus = new List<Luecke>();
        var gapset = new HashSet<(DateOnly, string)>();
        var rel = new Dictionary<int, HashSet<string>>();
        if (dienste.Values.Any(s => EntlastungsCodes(s).Count > 0))
            for (var d = 1; d <= nd; d++)
                rel[d] = [.. Entlastet(dienste, cov, d - 1, new DateOnly(y, m, d), vortag).Select(c => dienste[c].Text("gruppe"))];
        foreach (var r in Gruppenregeln)
        {
            if (!Regeln.IstZahl(r.Text("soll"))) continue;
            var (g, soll) = (r.Text("gruppe"), ZahlAus(r.Text("soll")));
            var mitglieder = string.Join(", ", dienste.Where(kv => kv.Value.Text("gruppe") == g).Select(kv => kv.Key));
            for (var d = 1; d <= nd; d++)
            {
                var datum = new DateOnly(y, m, d);
                var n = (gc.TryGetValue(g, out var v) ? v[d - 1] : 0) + (rel.TryGetValue(d, out var rs) && rs.Contains(g) ? 1 : 0);
                if (Vorgesehen(r.Text("tage"), datum) && n < soll)
                {
                    gapset.Add((datum, g));
                    aus.Add(new Luecke(datum, $"Gruppe {g} ({mitglieder}): nur {n} von {soll} eingeteilt"));
                }
            }
        }
        foreach (var (code, zahl) in cov)
        {
            var sh = dienste[code];
            if (!Regeln.IstZahl(sh.Text("soll"))) continue;
            for (var d = 1; d <= nd; d++)
            {
                var datum = new DateOnly(y, m, d);
                if (gapset.Contains((datum, sh.Text("gruppe"))) || !Unterbesetzt(dienste, cov, code, d - 1, datum, vortag)) continue;
                aus.Add(AbdeckungsCodes(sh).Count > 0
                    ? new Luecke(datum, $"{code} fehlt ({AbdeckungsText(dienste, code)} nicht besetzt)")
                    : new Luecke(datum, $"{code}: {zahl[d - 1]} von {sh.Text("soll")} eingeteilt"));
            }
        }
        // Beifahrer (ohne Führerschein) brauchen einen Fahrer in derselben Schicht
        var bf = OhneFuehrerschein();
        var namen = new Dictionary<string, string>();
        foreach (var e in Mitarbeiter) namen[Id(e)] = Name(e);
        foreach (var (eid, tage) in Ansicht(MonatJson(key)))
        {
            if (!bf.Contains(eid)) continue;
            foreach (var (k, eintrag) in tage)
            foreach (var code in Teile(eintrag))
                if (Regeln.IstZahl(k) && int.TryParse(k, out var t) && t >= 1 && t <= nd && BrauchtFuehrerschein(Hole(dienste, code))
                    && (cov.TryGetValue(code, out var v) ? v[t - 1] : 0) == 0)
                    aus.Add(new Luecke(new DateOnly(y, m, t),
                        $"{code}: {namen.GetValueOrDefault(eid, "?")} fährt nur mit – kein Fahrer eingeteilt"));
        }
        return [.. aus.OrderBy(l => l.Datum).ThenBy(l => l.Text, StringComparer.Ordinal)];
    }

    /// <summary>Wie oft läuft die abdeckende Schicht cc für code an dem Datum (gleicher Tag oder Vortag).</summary>
    public int AbdeckungsAnzahl(Monat plan, Dienste dienste, string code, string cc, DateOnly datum, string? ohne = null)
    {
        if (AbdeckungVersatz(dienste, code, cc) == 0) return Anzahl(plan, cc, datum.Day, ohne);
        var v = datum.AddDays(-1);
        var p = (v.Year, v.Month) == (datum.Year, datum.Month)
            ? plan
            : FahrerPlan(Ansicht(MonatJson(Key(v))), Dienstarten(Key(v)));
        return Anzahl(p, cc, v.Day);
    }

    /// <summary>
    /// Wählt aus den erlaubten Schichten eine für den Tag. Rückgabe: (Kürzel oder null,
    /// Grund „voll“/„alternative“/„abgedeckt“/„nicht vorgesehen“).
    /// </summary>
    public (string? Code, string Grund) SchichtWaehlen(Monat plan, DateOnly datum, JsonObject emp, IList<string> kand, Dienste? dienste = null)
    {
        dienste ??= Dienstarten(Key(datum));
        var eid = Id(emp);
        var vor = VortagCode(eid, datum);
        var gruende = new HashSet<string>();
        var wunsch = Wunschdienste(emp);
        plan = FahrerPlan(plan, dienste);
        if (emp.Wahr("no_license")) kand = [.. kand.Where(c => !BrauchtFuehrerschein(Hole(dienste, c)))];
        (bool, bool, bool, int, bool, int)? best = null;
        string? bestCode = null;
        for (var i = 0; i < kand.Count; i++)
        {
            var c = kand[i];
            var sh = dienste[c];
            if (!Vorgesehen(sh, datum)) { gruende.Add("nicht vorgesehen"); continue; }
            if (GruppenKonflikt(dienste, plan, c, datum.Day, eid) is not null) { gruende.Add("alternative"); continue; }
            var anzahl = Anzahl(plan, c, datum.Day, eid);
            int? soll = Regeln.IstZahl(sh.Text("soll")) ? ZahlAus(sh.Text("soll")) : null;
            if (soll is not null && anzahl >= soll) { gruende.Add("voll"); continue; }
            if (soll is not null && AbdeckungsCodes(sh).Any(cc => AbdeckungsAnzahl(plan, dienste, c, cc, datum, eid) > 0))
            {
                gruende.Add("abgedeckt");
                continue;
            }
            var defizit = soll is { } s ? s - anzahl : 0;
            var gkurz = GruppeFehlt(plan, dienste, sh.Text("gruppe"), datum, eid);
            var t = (gkurz, defizit > 0, wunsch.Contains(c), defizit, c == vor, -i);
            if (best is null || Vergleich(t, best.Value) > 0) (best, bestCode) = (t, c);
        }
        if (bestCode is not null) return (bestCode, "");
        foreach (var w in new[] { "voll", "alternative", "abgedeckt" })
            if (gruende.Contains(w)) return (null, w);
        return (null, "nicht vorgesehen");
    }

    private static int Vergleich((bool, bool, bool, int, bool, int) a, (bool, bool, bool, int, bool, int) b)
    {
        int r;
        if ((r = a.Item1.CompareTo(b.Item1)) != 0) return r;
        if ((r = a.Item2.CompareTo(b.Item2)) != 0) return r;
        if ((r = a.Item3.CompareTo(b.Item3)) != 0) return r;
        if ((r = a.Item4.CompareTo(b.Item4)) != 0) return r;
        if ((r = a.Item5.CompareTo(b.Item5)) != 0) return r;
        return a.Item6.CompareTo(b.Item6);
    }

    // ----------------------------------------------------------------- Automatik
    private sealed class Stand
    {
        public int Work, Free, Blocked, Filled, Empty, Absent, NoAllow, Gone;
        public HashSet<string> Codes = [];
        public Dictionary<string, int> Chosen = [];
        public List<string> Skipped = [];
    }

    private static readonly Dictionary<string, string> WarumText = new()
    {
        ["voll"] = "schon besetzt (Soll erreicht)", ["nicht vorgesehen"] = "an dem Tag nicht vorgesehen",
        ["alternative"] = "andere Schicht der Gruppe schon besetzt",
        ["abgedeckt"] = "wird schon durch eine andere Schicht abgedeckt",
    };

    /// <summary>
    /// Rhythmen anwenden. Abwesenheiten werden immer gesetzt; Arbeitstage („A“) bekommen eine passende
    /// Schicht aus den erlaubten Dienstarten. Wirft <see cref="PlanFehler"/>, wenn ein Rhythmus nicht lesbar ist.
    /// </summary>
    public RhythmusErgebnis RhythmenAnwenden(int y, int m, IReadOnlySet<string> ids, bool ueberschreiben)
    {
        var key = Key(y, m);
        var plan = MonatAnlegen(key);
        var nd = DateTime.DaysInMonth(y, m);
        var dienste = Dienstarten(key);
        var ohneZeit = Schichten.Where(x => !x.Wahr("start")).Select(x => x.Text("code")).ToHashSet();
        int n = 0;
        var warn = new List<string>();
        var bericht = new List<string>();
        var st = new Dictionary<string, Stand>();
        var offen = new List<(int Tag, JsonObject Emp)>();
        foreach (var emp in Mitarbeiter)
        {
            var eid = Id(emp);
            if (!ids.Contains(eid)) continue;
            var r = st[eid] = new Stand();
            var erlaubt = ErlaubteCodes(emp);
            for (var d = 1; d <= nd; d++)
            {
                var datum = new DateOnly(y, m, d);
                if (Ausgeschieden(emp, datum)) { r.Gone++; continue; }
                var ab = AbwesenheitCode(eid, datum);
                if (ab is not null)
                {
                    TageAnlegen(plan, eid)[d.ToString()] = ab;
                    r.Absent++;
                    continue;
                }
                var code = RhythmusCode(emp, datum);
                if (Leer.Contains(code)) { r.Empty++; continue; }
                if (!ueberschreiben && CodeIn(plan, eid, d.ToString()).Length > 0) { r.Filled++; continue; }
                if (code == Regeln.Arbeit) { offen.Add((d, emp)); continue; }
                if (erlaubt is not null && !erlaubt.Contains(code))
                {
                    warn.Add($"{Name(emp)}: {code} am {DM(datum)}");
                    r.Blocked++;
                    r.Codes.Add(code);
                    continue;
                }
                var sh = Hole(dienste, code);
                if (sh is not null && sh.Count > 0 && sh.Wahr("start"))
                {
                    string? warum = null;
                    var dplan = FahrerPlan(Ansicht(plan), dienste);
                    if (!Vorgesehen(sh, datum)) warum = "nicht vorgesehen";
                    else if (GruppenKonflikt(dienste, dplan, code, d, eid) is not null) warum = "alternative";
                    else if (Regeln.IstZahl(sh.Text("soll")) && Anzahl(dplan, code, d, eid) >= ZahlAus(sh.Text("soll"))) warum = "voll";
                    if (warum is not null)
                    {
                        r.Skipped.Add($"{code} {DM(datum)} ({WarumText[warum]})");
                        continue;
                    }
                }
                TageAnlegen(plan, eid)[d.ToString()] = code;
                n++;
                if (ohneZeit.Contains(code)) r.Free++; else r.Work++;
            }
        }
        // Arbeitstage: Tag für Tag über alle Mitarbeiter; zuerst, wer im Verhältnis zu Min.- (sonst Max.-)Stunden am
        // wenigsten hat, bei Gleichstand wer die wenigsten erlaubten Schichten hat. Azubis zuletzt.
        var offeneTage = new Dictionary<string, HashSet<int>>();
        foreach (var (d, emp) in offen)
        {
            if (!offeneTage.TryGetValue(Id(emp), out var s)) offeneTage[Id(emp)] = s = [];
            s.Add(d);
        }
        var stunden = new Dictionary<string, double>();
        foreach (var (eid, ds) in offeneTage)
        {
            double sum = 0;
            foreach (var (k, e) in Ansicht(plan).GetValueOrDefault(eid) ?? [])
                foreach (var c in Teile(e))
                    if (dienste.ContainsKey(c) && !(Regeln.IstZahl(k) && int.TryParse(k, out var t) && ds.Contains(t)))
                        sum += Regeln.Stunden(dienste[c]);
            stunden[eid] = sum;
        }
        foreach (var d in offen.Select(t => t.Tag).Distinct().Order())
        {
            var heute = offen.Where(t => t.Tag == d)
                .Select(t =>
                {
                    var (mn, mx) = Stundengrenzen(t.Emp);
                    var ziel = Ziel(mn, mx);
                    var fill = ziel is { } z && z != 0 ? stunden[Id(t.Emp)] / z : 1.0;
                    return (t.Emp, Azubi: t.Emp.Wahr("azubi"), Fill: fill, Anz: Arbeitsschichten(t.Emp).Count);
                })
                .OrderBy(x => x.Azubi).ThenBy(x => x.Fill).ThenBy(x => x.Anz).ToList();
            foreach (var x in heute) n += ArbeitstagBelegen(plan, dienste, st, stunden, d, x.Emp, y, m);
        }
        foreach (var emp in Mitarbeiter)
        {
            if (!st.TryGetValue(Id(emp), out var r)) continue;
            var zeile = $"{Name(emp)}: {r.Work} Dienste";
            if (r.Chosen.Count > 0)
                zeile += " (" + string.Join(", ", r.Chosen.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ×{kv.Value}")) + ")";
            zeile += $", {r.Free} frei/ohne Zeit gesetzt";
            if (r.Absent > 0) zeile += $", {r.Absent} Tage Abwesenheit";
            if (r.Filled > 0) zeile += $", {r.Filled} schon belegt (Überschreiben nicht angehakt)";
            if (r.Empty > 0) zeile += $", {r.Empty} Tage ohne Vorgabe im Rhythmus";
            if (r.Gone > 0) zeile += $", {r.Gone} Tage nach dem Austritt ({Austritt(emp):dd.MM.yyyy}) nicht eingeplant";
            if (r.NoAllow > 0) zeile += $", {r.NoAllow} Arbeitstage NICHT gesetzt: bei „Erlaubte Dienstarten“ fehlt eine Arbeitsschicht";
            if (r.Skipped.Count > 0)
            {
                var mehr = r.Skipped.Count > 4 ? $" … +{r.Skipped.Count - 4}" : "";
                zeile += $", {r.Skipped.Count} Tage NICHT gesetzt: " + string.Join("; ", r.Skipped.Take(4)) + mehr;
            }
            if (r.Blocked > 0)
            {
                var erlaubt = ErlaubteCodes(emp) ?? [];
                var liste = string.Join(", ", erlaubt.Except(ohneZeit).Order(StringComparer.Ordinal));
                if (liste.Length == 0) liste = "nur Frei/Urlaub usw.";
                zeile += $", {r.Blocked} NICHT gesetzt: {string.Join(", ", r.Codes.Order(StringComparer.Ordinal))} steht nicht bei " +
                         $"„Erlaubte Dienstarten“ (dort: {liste})";
            }
            bericht.Add(zeile);
        }
        return new RhythmusErgebnis(n, warn, bericht);
    }

    private int ArbeitstagBelegen(JsonObject plan, Dienste dienste, Dictionary<string, Stand> st, Dictionary<string, double> stunden,
        int d, JsonObject emp, int y, int m)
    {
        var eid = Id(emp);
        var r = st[eid];
        var kand = Arbeitsschichten(emp);
        if (kand.Count == 0)
        {
            r.NoAllow++;
            return 0;
        }
        var datum = new DateOnly(y, m, d);
        var (code, warum) = SchichtWaehlen(Ansicht(plan), datum, emp, kand, dienste);
        if (code is null)
        {
            r.Skipped.Add($"{DM(datum)} ({WarumText[warum]})");
            return 0;
        }
        var mx = Stundengrenzen(emp).Max;
        if (emp.Wahr("azubi") && mx is not null && stunden[eid] + Regeln.Stunden(dienste[code]) > mx + 1e-9)
        {
            r.Skipped.Add($"{DM(datum)} (Azubi: Höchststunden erreicht)");
            return 0;
        }
        TageAnlegen(plan, eid)[d.ToString()] = code;
        stunden[eid] += Regeln.Stunden(dienste[code]);
        r.Work++;
        r.Chosen[code] = r.Chosen.GetValueOrDefault(code) + 1;
        return 1;
    }

    /// <summary>Wer kann am Datum die Dienstart übernehmen? Beste zuerst.</summary>
    public List<Einspringer> Einspringer(DateOnly datum, string code)
    {
        var key = Key(datum);
        var dienste = Dienstarten(key);
        var s = Hole(dienste, code);
        var liste = new List<(Einspringer E, (bool, bool, bool, bool, bool, bool, bool, bool, bool, bool, double) Score)>();
        foreach (var e in Mitarbeiter)
        {
            var eid = Id(e);
            var erlaubt = ErlaubteCodes(e);
            if (erlaubt is not null && !erlaubt.Contains(code)) continue;
            if (AbwesenheitCode(eid, datum) is not null || Ausgeschieden(e, datum)) continue;
            var tage = TageAnlegen(MonatAnlegen(key), eid);
            var tag = datum.Day.ToString();
            var cur = tage.Hat(tag) ? tage.Text(tag) : "";
            var belegt = cur.Length > 0 && cur != "f";
            var std = MonatsStunden(eid, datum.Year, datum.Month);
            var (mn, mx) = Stundengrenzen(e);
            // Ruhezeit: Eintrag kurz probeweise setzen und prüfen
            var ruhe = new List<Ruheverstoss>();
            if (!belegt)
            {
                tage[tag] = code;
                var cache = new Dictionary<(int, int), Dienste>();
                foreach (var d1 in new[] { datum.AddDays(-1), datum })
                    if (RuhePaar(eid, d1, cache) is { } v)
                    {
                        v.Name = Name(e);
                        ruhe.Add(v);
                    }
                if (cur.Length > 0) tage[tag] = cur;
                else tage.Remove(tag);
            }
            var danach = std + (s is not null && !belegt ? Regeln.Stunden(s) : 0);
            var reihe = 0;
            foreach (var zurueck in new[] { -1, 1 })
            {
                var k = 1;
                while (k < 15 && SchichtAmTag(eid, datum.AddDays(zurueck * k))) k++;
                reihe += k - 1;
            }
            var rd = RhythmusTag(e, datum);
            var ausserRhythmus = rd is not null && rd != Regeln.Arbeit && rd != code && !Leer.Contains(rd);
            var beifahrer = e.Wahr("no_license") && BrauchtFuehrerschein(s);
            var hinweise = new List<string>();
            if (belegt) hinweise.Add($"hat schon {cur}");
            if (beifahrer) hinweise.Add("nur Beifahrer (kein Führerschein)");
            if (ausserRhythmus) hinweise.Add("laut Rhythmus frei");
            else if (cur == "f") hinweise.Add("hat frei (f)");
            if (e.Wahr("azubi")) hinweise.Add("Azubi");
            var wunsch = Wunschdienste(e).Contains(code);
            if (wunsch) hinweise.Add("Wunschdienst");
            var ueberMax = mx is not null && danach > mx + 1e-9;
            if (ueberMax) hinweise.Add("über Höchststunden");
            if (!belegt && reihe + 1 > MaxAmStueck) hinweise.Add($"{reihe + 1} Tage am Stück");
            if (erlaubt is null) hinweise.Add("keine erlaubten Dienste hinterlegt");
            var ziel = Ziel(mn, mx);
            var score = (belegt, beifahrer, ruhe.Count > 0, ausserRhythmus, ueberMax, erlaubt is null, e.Wahr("azubi"),
                cur == "f", reihe + 1 > MaxAmStueck, !wunsch, ziel is { } z && z != 0 ? std / z : 1.0);
            liste.Add((new Einspringer(e, cur, belegt, ruhe, std, danach, mn, mx, hinweise, beifahrer, ausserRhythmus), score));
        }
        return [.. liste.OrderBy(x => x.Score).Select(x => x.E)];
    }

    /// <summary>Leere Tage als frei eintragen; „_“ im Rhythmus bleibt leer.</summary>
    public int FreieTageEintragen(int y, int m, IReadOnlySet<string> ids, string code = "f")
    {
        if (!Schichten.Any(s => s.Text("code") == code)) return 0;
        var key = Key(y, m);
        var nd = DateTime.DaysInMonth(y, m);
        var plan = MonatAnlegen(key);
        var n = 0;
        foreach (var e in Mitarbeiter)
        {
            var eid = Id(e);
            if (!ids.Contains(eid)) continue;
            var tage = TageAnlegen(plan, eid);
            for (var d = 1; d <= nd; d++)
            {
                var datum = new DateOnly(y, m, d);
                if (tage.Text(d.ToString()).Length > 0 || AbwesenheitCode(eid, datum) is not null || Ausgeschieden(e, datum)) continue;
                if (RhythmusTag(e, datum) is { } rt && Leer.Contains(rt))
                {
                    bool vorStart;
                    try
                    {
                        vorStart = datum < Regeln.DatumLesen(e.Text("rhythm_start"));
                    }
                    catch (PlanFehler)
                    {
                        vorStart = false;
                    }
                    if (vorStart || LeerMuster().IsMatch(e.Text("rhythm"))) continue;
                }
                tage[d.ToString()] = code;
                n++;
            }
        }
        return n;
    }

    [GeneratedRegex(@"(^|[,\s=|])[_?.]($|[,\s|])")]
    private static partial Regex LeerMuster();

    /// <summary>Hat der Mitarbeiter an dem Tag eine Schicht mit Uhrzeit?</summary>
    public bool SchichtAmTag(string eid, DateOnly datum)
    {
        return RandCode(eid, datum, false).Length > 0;
    }

    /// <summary>Monat mit dem Plan von vor genau 4 Wochen füllen.</summary>
    public (int Anzahl, List<string> Warnungen) VorlageUebernehmen(int y, int m, bool ueberschreiben)
    {
        var ziel = MonatAnlegen(Key(y, m));
        var n = 0;
        var warn = new List<string>();
        foreach (var emp in Mitarbeiter)
        {
            var eid = Id(emp);
            var erlaubt = ErlaubteCodes(emp);
            for (var d = 1; d <= DateTime.DaysInMonth(y, m); d++)
            {
                var datum = new DateOnly(y, m, d);
                if (Ausgeschieden(emp, datum)) continue;
                var ab = AbwesenheitCode(eid, datum);
                if (ab is not null)
                {
                    TageAnlegen(ziel, eid)[d.ToString()] = ab;
                    continue;
                }
                var q = datum.AddDays(-28);
                var code = CodeIn(MonatJson(Key(q)), eid, q.Day.ToString());
                if (code.Length == 0 || (CodeIn(ziel, eid, d.ToString()).Length > 0 && !ueberschreiben)) continue;
                if (erlaubt is not null && !Teile(code).All(erlaubt.Contains))
                {
                    warn.Add($"{Name(emp)}: {code} am {DM(datum)}");
                    continue;
                }
                TageAnlegen(ziel, eid)[d.ToString()] = code;
                n++;
            }
        }
        return (n, warn);
    }

    // ----------------------------------------------------------------- Abwesenheiten
    /// <summary>Abwesenheit eintragen und merken. Rückgabe: ID des Eintrags.</summary>
    public string AbwesenheitEintragen(string eid, string code, DateOnly von, DateOnly bis, string? id = null)
    {
        id ??= Guid.NewGuid().ToString("N")[..8];
        W.Liste("absences").Add(new JsonObject
        {
            ["id"] = id, ["emp"] = eid, ["code"] = code,
            ["von"] = von.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["bis"] = bis.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });
        for (var d = von; d <= bis; d = d.AddDays(1))
            TageAnlegen(MonatAnlegen(Key(d)), eid)[d.Day.ToString()] = code;
        return id;
    }

    /// <summary>Abwesenheit löschen und ihre Einträge im Plan entfernen.</summary>
    public void AbwesenheitEntfernen(string id)
    {
        var liste = W.Liste("absences");
        var rec = liste.Objekte().FirstOrDefault(a => a.Text("id") == id);
        if (rec is null) return;
        if (DateOnly.TryParseExact(rec.Text("von"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            && DateOnly.TryParseExact(rec.Text("bis"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
            for (; d <= d2; d = d.AddDays(1))
                if (MonatJson(Key(d))?[rec.Text("emp")] is JsonObject tage && tage.Hat(d.Day.ToString())
                    && tage.Text(d.Day.ToString()) == rec.Text("code"))
                    tage.Remove(d.Day.ToString());
        foreach (var a in liste.Objekte().Where(a => a.Text("id") == id).ToList()) liste.Remove(a);
    }

    /// <summary>Unterbesetzte Tage im Zeitraum (understaffed).</summary>
    public List<Unterbesetzung> Unterbesetzungen(DateOnly von, DateOnly bis)
    {
        var aus = new List<Unterbesetzung>();
        var monate = new SortedSet<(int, int)> { (von.Year, von.Month) };
        for (var d = von; d <= bis; d = d.AddDays(1)) monate.Add((d.Year, d.Month));
        foreach (var (y, m) in monate)
        {
            var dienste = Dienstarten(Key(y, m));
            var cov = Besetzung(y, m);
            var vortag = VortagesBesetzung(y, m);
            foreach (var (code, zahl) in cov)
            {
                var soll = dienste[code].Text("soll");
                if (!Regeln.IstZahl(soll)) continue;
                for (var t = 1; t <= zahl.Length; t++)
                {
                    var datum = new DateOnly(y, m, t);
                    if (von <= datum && datum <= bis && Unterbesetzt(dienste, cov, code, t - 1, datum, vortag))
                        aus.Add(new Unterbesetzung(datum, code, zahl[t - 1], ZahlAus(soll)));
                }
            }
        }
        return aus;
    }

    // ----------------------------------------------------------------- Ruhezeiten
    private static (DateTime Beginn, DateTime Ende)? Zeiten(JsonObject dienst, DateOnly datum)
    {
        if (!dienst.Hat("start") || Regeln.Uhrzeit(dienst.Text("start")) is not { } a) return null;
        var beginn = datum.ToDateTime(new TimeOnly(a / 60, a % 60));
        // wie timedelta(hours=…): auf Mikrosekunden gerundet
        var us = Math.Round(Regeln.Stunden(dienst) * 3_600_000_000d, MidpointRounding.ToEven);
        return (beginn, beginn.AddTicks((long)us * 10));
    }

    public bool OhneRuhepruefung(string eid) => Mitarbeiter.Any(e => Id(e) == eid && e.Wahr("no_rest"));

    /// <summary>Ruhezeit zwischen der Schicht am Tag d1 und der am Folgetag; null = kein Verstoß.</summary>
    public Ruheverstoss? RuhePaar(string eid, DateOnly d1, Dictionary<(int, int), Dienste> cache)
    {
        if (OhneRuhepruefung(eid)) return null;
        var d2 = d1.AddDays(1);
        var got = new List<(string Code, (DateTime Beginn, DateTime Ende)? Zeit)>();
        foreach (var d in new[] { d1, d2 })
        {
            if (!cache.TryGetValue((d.Year, d.Month), out var ds)) cache[(d.Year, d.Month)] = ds = Dienstarten(Key(d));
            var code = Teile(CodeAm(eid, d)).Length > 1 ? RandCode(eid, d, d == d1, ds) : CodeAm(eid, d);   // W1+L2: letzter bzw. erster
            var sh = Hole(ds, code);
            if (sh is null || !sh.Wahr("start")) return null;
            got.Add((code, Zeiten(sh, d)));
        }
        if (got[0].Zeit is not { } t1 || got[1].Zeit is not { } t2) return null;
        var us = (t2.Beginn - t1.Ende).Ticks / 10;
        var h = us / 1e6 / 3600;
        if (h >= Ruhezeit) return null;
        return new Ruheverstoss(eid, d1, got[0].Code, d2, got[1].Code, h, t1.Ende, t2.Beginn);
    }

    /// <summary>Alle Unterschreitungen der Mindestruhezeit mit einem Tag im Monat.</summary>
    public List<Ruheverstoss> Ruheverstoesse(int y, int m, IReadOnlySet<string>? ids = null)
    {
        var cache = new Dictionary<(int, int), Dienste>();
        var aus = new List<Ruheverstoss>();
        var nd = DateTime.DaysInMonth(y, m);
        var erster = new DateOnly(y, m, 1).AddDays(-1);
        foreach (var emp in Mitarbeiter)
        {
            if (ids is not null && !ids.Contains(Id(emp))) continue;
            for (var i = 0; i <= nd; i++)
                if (RuhePaar(Id(emp), erster.AddDays(i), cache) is { } v)
                {
                    v.Name = Name(emp);
                    aus.Add(v);
                }
        }
        return aus;
    }

    public static string RuheZeile(Ruheverstoss v)
    {
        var luecke = v.H <= 0 ? "Schichten überschneiden sich" : $"nur {Regeln.StdText(v.H)} Std. Ruhe";
        return $"{v.Name}: {v.C1} am {DM(v.D1)} (bis {v.Ende:HH:mm}), danach {v.C2} am {DM(v.D2)} (ab {v.Beginn:HH:mm}) – {luecke}";
    }

    // ----------------------------------------------------------------- Stunden
    public double MonatsStunden(string eid, int y, int m)
    {
        var key = Key(y, m);
        var dienste = Dienstarten(key);
        double sum = 0;
        if (MonatJson(key)?[eid] is JsonObject tage)
            foreach (var (k, _) in tage)
                foreach (var c in Teile(tage.Text(k)))
                    if (dienste.ContainsKey(c))
                        sum += Regeln.Stunden(Hole(dienste, c)!);
        return sum;
    }

    // ----------------------------------------------------------------- Stundenlohn
    /// <summary>Teiler für den Tagessatz: 13 Wochen × 6 Tage – gilt laut Leitung auch bei der 5-Tage-Woche.</summary>
    public const double TagessatzTeiler = 78;

    /// <summary>Feld „stundenlohn“ = Arbeitstage pro Woche (5 = Mo–Fr, 6 = Mo–Sa); sonst null = kein Stundenlohn.</summary>
    public static int? StundenlohnWoche(JsonObject emp) => emp.Text("stundenlohn").Trim() switch { "5" => 5, "6" => 6, _ => null };

    /// <summary>Urlaub oder Krank: Dienstart ohne Uhrzeit, deren Bezeichnung „Urlaub“ oder „Krank“ enthält.</summary>
    public static bool UrlaubOderKrank(JsonObject? dienst)
    {
        if (dienst is null || dienst.Text("start").Length > 0) return false;
        var n = dienst.Text("name").ToLowerInvariant();
        return n.Contains("urlaub") || n.Contains("krank");
    }

    /// <summary>
    /// Stunden eines Plantages. Bei Stundenlohn zählt Urlaub/Krank den Tagessatz – aber nur an Arbeitstagen der
    /// 5-/6-Tage-Woche ohne Feiertag, sonst 0. Alles andere wie <see cref="MonatsStunden"/>.
    /// </summary>
    public double TagesStunden(JsonObject emp, DateOnly datum, string code, Dienste? dienste = null) =>
        TagesStunden(emp, datum, code, dienste ?? Dienstarten(Key(datum)), []);

    private double TagesStunden(JsonObject emp, DateOnly datum, string code, Dienste dienste, Dictionary<(int, int), double> cache)
    {
        var key = Key(datum);
        if (Teile(code) is { Length: > 1 } teile) return teile.Sum(c => TagesStunden(emp, datum, c, dienste, cache));
        if (code.Length == 0 || !dienste.ContainsKey(code)) return 0;
        var s = Hole(dienste, code)!;
        if (StundenlohnWoche(emp) is not { } woche || !UrlaubOderKrank(s)) return Regeln.Stunden(s);
        if (Regeln.Wt(datum) >= woche || Feiertage.Ist(datum)) return 0;
        return Tagessatz(emp, datum.Year, datum.Month, cache);
    }

    /// <summary>
    /// Stunden je Urlaubs-/Krankheitstag bei Stundenlohn: Summe der Stunden der 3 Vormonate (Arbeit, Urlaub, Krank – ohne
    /// Zuschläge) ÷ 78, auf 2 Nachkommastellen gerundet. Grundlage ist der Plan.
    /// </summary>
    public double Tagessatz(JsonObject emp, int y, int m) => Tagessatz(emp, y, m, []);

    private double Tagessatz(JsonObject emp, int y, int m, Dictionary<(int, int), double> cache)
    {
        var erster = new DateOnly(y, m, 1);
        var summe = Enumerable.Range(1, 3).Sum(i => { var v = erster.AddMonths(-i); return LohnStunden(emp, v.Year, v.Month, cache); });
        return Math.Round(summe / TagessatzTeiler, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Monatsstunden mit der Stundenlohn-Regel für Urlaub/Krank (ohne Stundenlohn = <see cref="MonatsStunden"/>).</summary>
    public double LohnStunden(JsonObject emp, int y, int m) => LohnStunden(emp, y, m, []);

    // Vormonate rufen sich über den Tagessatz gegenseitig auf – der Zwischenspeicher hält das linear.
    private double LohnStunden(JsonObject emp, int y, int m, Dictionary<(int, int), double> cache)
    {
        if (StundenlohnWoche(emp) is null) return MonatsStunden(Id(emp), y, m);
        if (cache.TryGetValue((y, m), out var h)) return h;
        var dienste = Dienstarten(Key(y, m));
        double sum = 0;
        if (MonatJson(Key(y, m))?[Id(emp)] is JsonObject tage)
            foreach (var (k, _) in tage)
                if (int.TryParse(k, out var d) && d >= 1 && d <= DateTime.DaysInMonth(y, m))
                    sum += TagesStunden(emp, new DateOnly(y, m, d), tage.Text(k), dienste, cache);
        return cache[(y, m)] = sum;
    }

    /// <summary>Dezimalstunden als Stunden:Minuten, z. B. 7,25 → „7:15“.</summary>
    public static string HMin(double stunden)
    {
        var min = (int)Math.Round(stunden * 60, MidpointRounding.AwayFromZero);
        return $"{min / 60}:{Math.Abs(min % 60):00}";
    }

    /// <summary>„7,25 Std. (7:15)“</summary>
    public static string TagessatzText(double h) =>
        $"{h.ToString("0.00", CultureInfo.GetCultureInfo("de-DE"))} Std. ({HMin(h)})";

    /// <summary>Mitarbeiter außerhalb ihrer Min-/Max-Stunden.</summary>
    public List<Stundenproblem> Stundenprobleme(int y, int m, IReadOnlySet<string>? ids = null)
    {
        var aus = new List<Stundenproblem>();
        foreach (var emp in Mitarbeiter)
        {
            if (ids is not null && !ids.Contains(Id(emp))) continue;
            var (mn, mx) = Stundengrenzen(emp);
            if (mn is null && mx is null) continue;
            var h = MonatsStunden(Id(emp), y, m);
            if (Austritt(emp) is { } a && a < new DateOnly(y, m, DateTime.DaysInMonth(y, m))) mn = null;   // scheidet aus
            if (mx is not null && h > mx + 1e-9) aus.Add(new Stundenproblem(Name(emp), h, true, mx.Value));
            else if (mn is not null && h < mn - 1e-9) aus.Add(new Stundenproblem(Name(emp), h, false, mn.Value));
        }
        return aus;
    }

    public static string StundenZeile(Stundenproblem p) => p.Ueber
        ? $"{p.Name}: {Regeln.StdText(p.Stunden)} Std. – Höchststunden ({Regeln.StdText(p.Grenze)}) überschritten"
        : $"{p.Name}: {Regeln.StdText(p.Stunden)} Std. – Mindeststunden ({Regeln.StdText(p.Grenze)}) noch nicht erreicht";

    /// <summary>Einträge außerhalb der erlaubten Dienstarten: (Name, Tag, Kürzel), sortiert (violations).</summary>
    public List<(string Name, int Tag, string Code)> NichtErlaubt(int y, int m)
    {
        var aus = new List<(string, int, string)>();
        foreach (var emp in Mitarbeiter)
        {
            var erlaubt = ErlaubteCodes(emp);
            if (erlaubt is null) continue;
            if (MonatJson(Key(y, m))?[Id(emp)] is not JsonObject tage) continue;
            foreach (var (d, _) in tage)
                if (!Teile(tage.Text(d)).All(erlaubt.Contains) && int.TryParse(d, out var t)) aus.Add((Name(emp), t, tage.Text(d)));
        }
        return [.. aus.OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item2)];
    }

    /// <summary>Wer ist an dem Tag unterwegs?</summary>
    public TagesUebersicht ImDienst(DateOnly datum)
    {
        var sh = Dienstarten(Key(datum));
        var vor = datum.AddDays(-1);
        var shp = Dienstarten(Key(vor));
        var heute = new List<(string, string, string, JsonObject)>();
        var vortag = new List<(string, string, JsonObject)>();
        var weg = new List<(string, string, string)>();
        foreach (var emp in Mitarbeiter)
        {
            foreach (var c in Teile(CodeAm(Id(emp), datum)))
            {
                var s = Hole(sh, c);
                if (s is not null && s.Wahr("start")) heute.Add((s.Text("start"), Name(emp), c, s));
                else if (s is not null && s.Count > 0 && c != "f" && !s.Text("name").ToLowerInvariant().Contains("frei"))
                    weg.Add((Name(emp), c, s.Text("name")));
            }
            var cp = RandCode(Id(emp), vor, true, shp);
            var sp = Hole(shp, cp);
            if (sp is not null && sp.Wahr("start") && sp.Wahr("end") && string.CompareOrdinal(sp.Text("end"), sp.Text("start")) <= 0)
                vortag.Add((Name(emp), cp, sp));
        }
        return new TagesUebersicht(
            [.. heute.OrderBy(t => t.Item1, StringComparer.Ordinal).ThenBy(t => t.Item2, StringComparer.Ordinal)], vortag, weg);
    }
}
