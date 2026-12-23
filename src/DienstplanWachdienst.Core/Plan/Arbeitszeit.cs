using System.Globalization;
using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using Dienste = System.Collections.Generic.Dictionary<string, System.Text.Json.Nodes.JsonObject>;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Verstoß gegen die Arbeitszeitgrenzen: über 10 Stunden am Tag oder im Schnitt über 8 Stunden je Werktag.</summary>
/// <param name="Stunden">Stunden am Tag bzw. im Zeitraum.</param>
/// <param name="Erlaubt">10 bzw. 8 × Werktage im Zeitraum.</param>
public sealed record Arbeitszeitproblem(string Eid, string Name, DateOnly Von, DateOnly Bis, double Stunden, double Erlaubt, bool Tag)
{
    public string Text => $"{Name}: {OhneName}";

    public string OhneName => Tag
        ? $"{Regeln.StdText(Stunden)} Std. am {Von:dd.MM.yyyy} – höchstens 10 Std. am Tag"
        : $"Ø {(Erlaubt > 0 ? (8 * Stunden / Erlaubt).ToString("0.00", CultureInfo.GetCultureInfo("de-DE")) : "über 8")} Std. je Werktag "
          + $"({Von:dd.MM.yyyy} – {Bis:dd.MM.yyyy}: {Regeln.StdText(Stunden)} von {Regeln.StdText(Erlaubt)} Std.)";
}

/// <summary>Ein Eintrag, der eine Arbeitszeitgrenze überschreitet und deshalb erst nach Rückfrage eingetragen wird.</summary>
public sealed record Arbeitszeitsperre(DateOnly Datum, string Code, Arbeitszeitproblem Problem);

/// <summary>
/// Arbeitszeitgrenzen nach ArbZG §§ 3, 6 Abs. 2 (6 Monate, bei Nachtarbeit der Kalendermonat) oder – mit <paramref name="tarif"/> –
/// der Schnitt über 12 Kalendermonate, wie ihn Tarifverträge nach § 7 ArbZG zulassen können.
/// Merkt sich Monatssummen – nach Planänderungen außerhalb von <see cref="Durchsetzen"/> neu anlegen.
/// </summary>
public sealed class Arbeitszeit(Planlogik L, bool tarif, IReadOnlyList<Abgleich.ArbeitszeitZustimmung>? zustimmungen = null)
{
    public const double MaxTag = 10;
    public const double Schnitt = 8;
    /// <summary>Ab so vielen Nachtdiensten im Monat gilt der Monatsschnitt (48 Nächte im Jahr, § 2 Abs. 5 ArbZG).</summary>
    public const int NachtdiensteImMonat = 4;
    private const double Eps = 1e-9;

    private sealed record Tageswert(double Stunden, bool Nacht, bool Neutral);

    private readonly Dictionary<string, Dienste> _dienste = [];
    private readonly Dictionary<(string Eid, int Jahr, int Monat), Tageswert[]> _monate = [];
    private readonly Dictionary<string, DateOnly?> _erster = [];

    private Plandaten Plan => L.Daten;

    private Dienste DiensteVon(string key) =>
        _dienste.TryGetValue(key, out var d) ? d : _dienste[key] = L.Dienstarten(key);

    private static Tageswert Wert(IReadOnlyList<JsonObject> dienste) => new(
        dienste.Sum(Regeln.Stunden),
        dienste.Any(IstNachtdienst),
        dienste.Count > 0 && dienste.All(IstNeutral));

    /// <summary>Tage ohne Arbeitspflicht zählen weder als Stunden noch als Ausgleich.</summary>
    private static bool IstNeutral(JsonObject d) => Planlogik.UrlaubOderKrank(d)
        || (d.Text("start").Length == 0 && d.Text("name").Contains("schule", StringComparison.OrdinalIgnoreCase));

    /// <summary>Mehr als 2 Stunden zwischen 23 und 6 Uhr (§ 2 Abs. 3 und 4 ArbZG).</summary>
    public static bool IstNachtdienst(JsonObject dienst)
    {
        if (Regeln.Uhrzeit(dienst.Text("start")) is not { } a) return false;
        var b = a + Regeln.Stunden(dienst) * 60;
        double Teil(int von, int bis) => Math.Max(0, Math.Min(b, bis) - Math.Max(a, von));
        return Teil(-60, 360) + Teil(1380, 1800) > 120;
    }

    private Tageswert Wert(string eid, DateOnly tag, string eintrag)
    {
        var key = Plandaten.MonatsSchluessel(tag.Year, tag.Month);
        return Wert([.. Planlogik.Teile(eintrag).Select(c => DiensteVon(key).GetValueOrDefault(c)).OfType<JsonObject>()]);
    }

    private Tageswert[] Monat(string eid, DateOnly monat)
    {
        if (_monate.TryGetValue((eid, monat.Year, monat.Month), out var w)) return w;
        var key = Plandaten.MonatsSchluessel(monat.Year, monat.Month);
        return _monate[(eid, monat.Year, monat.Month)] =
            [.. Enumerable.Range(1, DateTime.DaysInMonth(monat.Year, monat.Month))
                .Select(d => Wert(eid, new DateOnly(monat.Year, monat.Month, d), Plan.Eintrag(key, eid, d)))];
    }

    /// <summary>Erster geplanter Dienst – davor ist nichts bekannt, das darf nicht als freie Zeit zählen.</summary>
    private DateOnly? ErsterDienst(string eid)
    {
        if (_erster.TryGetValue(eid, out var e)) return e;
        foreach (var key in Plan.Plaene.Select(p => p.Key).Order(StringComparer.Ordinal))
        {
            if (!DateOnly.TryParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) continue;
            var i = Array.FindIndex(Monat(eid, m), t => t.Stunden > 0);
            if (i >= 0) return _erster[eid] = m.AddDays(i);
        }
        return _erster[eid] = null;
    }

    private bool IstWerktag(DateOnly d) =>
        d.DayOfWeek != DayOfWeek.Sunday && L.Feiertage.Name(d) is null or "freier Tag";   // eigene freie Tage sind keine gesetzlichen Feiertage

    /// <summary>Zeitraum bis zum Ende des Monats prüfen; <paramref name="neu"/> ersetzt probeweise den Eintrag eines Tages.</summary>
    private Arbeitszeitproblem? Zeitraum(string eid, DateOnly monat, int monate, (DateOnly Tag, Tageswert Wert)? neu)
    {
        var start = monat.AddMonths(1 - monate);
        if (monate > 1)
        {
            var erster = ErsterDienst(eid);
            if (neu is { } n && (erster is null || n.Tag < erster)) erster = n.Tag;
            if (erster > start) start = erster.Value;
            if (start > monat) start = monat;
        }
        double stunden = 0;
        var werktage = 0;
        for (var m = new DateOnly(start.Year, start.Month, 1); m <= monat; m = m.AddMonths(1))
        {
            var werte = Monat(eid, m);
            for (var i = 0; i < werte.Length; i++)
            {
                var d = m.AddDays(i);
                if (d < start) continue;
                var w = neu is { } x && x.Tag == d ? x.Wert : werte[i];
                stunden += w.Stunden;
                if (!w.Neutral && IstWerktag(d)) werktage++;
            }
        }
        return stunden > werktage * Schnitt + Eps
            ? new Arbeitszeitproblem(eid, Name(eid), start, monat.AddMonths(1).AddDays(-1), stunden, werktage * Schnitt, false) : null;
    }

    private Arbeitszeitproblem? Monatsende(string eid, DateOnly monat, (DateOnly Tag, Tageswert Wert)? neu)
    {
        if (tarif) return Zeitraum(eid, monat, 12, neu);
        var naechte = Monat(eid, monat).Select((w, i) => neu is { } x && x.Tag == monat.AddDays(i) ? x.Wert : w).Count(w => w.Nacht);
        return (naechte >= NachtdiensteImMonat ? Zeitraum(eid, monat, 1, neu) : null) ?? Zeitraum(eid, monat, 6, neu);
    }

    private string Name(string eid) => Plan.MitarbeiterMitId(eid)?.Name ?? "?";

    private Arbeitszeitproblem? Pruefen(string eid, DateOnly tag, Tageswert neu)
    {
        var monat = new DateOnly(tag.Year, tag.Month, 1);
        if (neu.Stunden <= Monat(eid, monat)[tag.Day - 1].Stunden + Eps || L.OhneRuhepruefung(eid)) return null;
        if (neu.Stunden > MaxTag + Eps) return new Arbeitszeitproblem(eid, Name(eid), tag, tag, neu.Stunden, MaxTag, true);
        for (var i = 0; i < (tarif ? 12 : 6); i++)   // auch spätere, schon geplante Monate, deren Zeitraum den Tag enthält
        {
            var m = monat.AddMonths(i);
            if (i > 0 && !Monat(eid, m).Any(w => w.Stunden > 0)) break;
            // Der Monatsschnitt für Nachtdienst betrifft nur den Monat des Eintrags selbst
            if ((i == 0 ? Monatsende(eid, m, (tag, neu)) : Zeitraum(eid, m, tarif ? 12 : 6, (tag, neu))) is { } p) return p;
        }
        return null;
    }

    /// <summary>Hat der Mitarbeiter diesem Dienst im Portal zugestimmt? Zählt nur für den Schnitt, nie über 10 Stunden am Tag.</summary>
    public bool Zugestimmt(string eid, DateOnly tag, string eintrag) =>
        zustimmungen?.Any(z => z.DienstplanId == eid && z.Datum == tag && z.Code == eintrag && z.Antwort == "ja") == true;

    /// <summary>Hält der Eintrag die Grenzen ein? null = ja, oder die Überschreitung ist schon vermerkt bzw. der Mitarbeiter hat zugestimmt. Es stört nur, was die Stunden des Tages erhöht.</summary>
    public Arbeitszeitproblem? Pruefen(string eid, DateOnly tag, string eintrag) =>
        Pruefen(eid, tag, Wert(eid, tag, eintrag)) is { } p && Plan.Vermerk(eid, tag, eintrag) is null
            && (p.Tag || !Zugestimmt(eid, tag, eintrag)) ? p : null;

    /// <summary>
    /// Nach dem Ändern eines Monats aufrufen: nimmt Einträge zurück, die Stunden erhöhen und die Grenzen verletzen.
    /// <paramref name="vorher"/> = Stand von plans[Monat] vor der Änderung. Die zurückgenommenen Einträge kommen zurück.
    /// </summary>
    public List<Arbeitszeitsperre> Durchsetzen(JsonObject? vorher, int jahr, int monat)
    {
        var key = Plandaten.MonatsSchluessel(jahr, monat);
        var erster = new DateOnly(jahr, monat, 1);
        var mehr = new List<(DateOnly Tag, string Eid, string Neu)>();
        foreach (var e in Plan.Mitarbeiter.ToList())
            for (var i = 0; i < DateTime.DaysInMonth(jahr, monat); i++)
            {
                var tag = erster.AddDays(i);
                var alt = (vorher?[e.Id] as JsonObject)?.Text(tag.Day.ToString(CultureInfo.InvariantCulture)) ?? "";
                var neu = Plan.Eintrag(key, e.Id, tag.Day);
                if (neu == alt || Wert(e.Id, tag, neu).Stunden <= Wert(e.Id, tag, alt).Stunden + Eps) continue;
                mehr.Add((tag, e.Id, neu));
                Plan.Setzen(key, e.Id, tag.Day, alt);
            }
        _monate.Clear();
        _erster.Clear();
        var aus = new List<Arbeitszeitsperre>();
        foreach (var (tag, eid, neu) in mehr.OrderBy(x => x.Tag))   // der Reihe nach, damit die letzten Dienste entfallen
        {
            if (Pruefen(eid, tag, neu) is { } p)
            {
                aus.Add(new Arbeitszeitsperre(tag, neu, p));
                continue;
            }
            Plan.Setzen(key, eid, tag.Day, neu);
            _monate.Remove((eid, jahr, monat));
            _erster.Remove(eid);
        }
        return aus;
    }

    /// <summary>Entscheidung der Planung: Dienste trotz Überschreitung eintragen und das im Plan vermerken.</summary>
    public static void TrotzdemEintragen(Plandaten plan, IEnumerable<Arbeitszeitsperre> dienste, string von)
    {
        foreach (var d in dienste)
        {
            plan.Setzen(Plandaten.MonatsSchluessel(d.Datum.Year, d.Datum.Month), d.Problem.Eid, d.Datum.Day, d.Code);
            plan.Vermerken(d.Problem.Eid, d.Datum, d.Code, d.Problem.Text, von);
        }
    }

    /// <summary>Alle Verstöße im Monat (auch vermerkte): Tage über 10 Stunden und Zeiträume, die an diesem Monatsende über dem Schnitt liegen.</summary>
    public List<Arbeitszeitproblem> Probleme(int jahr, int monat)
    {
        var erster = new DateOnly(jahr, monat, 1);
        var aus = new List<Arbeitszeitproblem>();
        foreach (var e in Plan.Mitarbeiter.Where(e => !e.OhneRuhezeitPruefung))
        {
            var werte = Monat(e.Id, erster);
            if (!werte.Any(w => w.Stunden > 0)) continue;
            for (var i = 0; i < werte.Length; i++)
                if (werte[i].Stunden > MaxTag + Eps)
                    aus.Add(new Arbeitszeitproblem(e.Id, e.Name, erster.AddDays(i), erster.AddDays(i), werte[i].Stunden, MaxTag, true));
            if (Monatsende(e.Id, erster, null) is { } p) aus.Add(p);
        }
        return aus;
    }
}
