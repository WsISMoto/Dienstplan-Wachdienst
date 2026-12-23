using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>
/// Soll / Ist je Mitarbeiter und Monat. Ist-Zeiten stempeln die Mitarbeiter im Portal; das Portal legt sie als
/// &lt;Zeiterfassung&gt;/Soll-Ist/&lt;JJJJ-MM&gt;.json in die Nextcloud (Pfad steht in portal.json im Plan-Ordner).
/// </summary>
public sealed class SollIstSeite : UserControl, IPlanAnzeige
{
    public sealed record Zeile(string Schluessel, string Mitarbeiter, string Personalnr, string Plan, string Soll, string Ist,
        string Saldo, string Nacht, string Sonntag, string Feiertag, string Hinweise);

    public sealed record TagZeile(string Datum, string Plan, string Gestempelt, string Arbeit, string Pause, string Hinweise);

    private static PlanSitzung S => App.Sitzung;
    private readonly HauptFenster _f;
    private readonly TextBlock _monatText = Ui.Text("", 15, true);
    private readonly TextBlock _stand = Ui.Text("", 12, gedimmt: true);
    private readonly TextBlock _hinweis = Ui.Text("", 13);
    private readonly DataGrid _tabelle = Ui.Tabelle(("Mitarbeiter", "Mitarbeiter", 200), ("Pers.-Nr.", "Personalnr", 75),
        ("Plan", "Plan", 70), ("Soll", "Soll", 70), ("Ist", "Ist", 70), ("Saldo", "Saldo", 75), ("Nacht", "Nacht", 65),
        ("Sonntag", "Sonntag", 70), ("Feiertag", "Feiertag", 70), ("Hinweise", "Hinweise", 0));
    private readonly DataGrid _tage = Ui.Tabelle(("Tag", "Datum", 90), ("Plan", "Plan", 170), ("Gestempelt", "Gestempelt", 190),
        ("Arbeit", "Arbeit", 70), ("Pause", "Pause", 70), ("Hinweise", "Hinweise", 0));
    private readonly TextBlock _tageTitel = Ui.Text("", 13, true);
    private readonly ObservableCollection<Zeile> _zeilen = [];
    private SollIstMonat? _daten;
    private (int, int) _geladen;
    private int _ladeNr;

    public SollIstSeite(HauptFenster f)
    {
        _f = f;
        var oben = new WrapPanel();
        oben.Children.Add(Ui.Knopf("", (_, _) => Wechseln(-1), tipp: "Vormonat", symbol: "links"));
        _monatText.MinWidth = 170;
        _monatText.TextAlignment = TextAlignment.Center;
        _monatText.Margin = new Thickness(0, 6, 8, 8);
        oben.Children.Add(_monatText);
        oben.Children.Add(Ui.Knopf("", (_, _) => Wechseln(1), tipp: "Nächster Monat", symbol: "rechts"));
        oben.Children.Add(Ui.Knopf("Neu laden", async (_, _) => await LadenAsync(), symbol: "neu"));
        _stand.VerticalAlignment = VerticalAlignment.Center;
        _stand.Margin = new Thickness(8, 0, 0, 8);
        oben.Children.Add(_stand);
        _hinweis.TextWrapping = TextWrapping.Wrap;
        _hinweis.Margin = new Thickness(0, 0, 0, 8);

        _tabelle.ItemsSource = _zeilen;
        _tabelle.SelectionChanged += (_, _) => TageZeigen();
        _tageTitel.Margin = new Thickness(0, 12, 0, 6);
        _tage.Height = 250;
        var erklaerung = Ui.Text("Plan = Stunden laut Dienstplan · Soll = laut Portal (Planstunden mit Pausen bzw. fester " +
                                 "Monatswert) · Ist = gestempelt · Nacht/Sonntag/Feiertag = Anteil der Ist-Zeit · Angaben in Std.:Min. " +
                                 "Korrekturen und Monatsabschluss im Portal.", 12, gedimmt: true);
        erklaerung.TextWrapping = TextWrapping.Wrap;
        erklaerung.Margin = new Thickness(0, 8, 0, 0);

        var unten = new StackPanel();
        unten.Children.Add(_tageTitel);
        unten.Children.Add(_tage);
        unten.Children.Add(erklaerung);
        var p = new DockPanel();
        foreach (var (e, d) in new (UIElement, Dock)[]
                 { (Ui.Ueberschrift("Soll / Ist"), Dock.Top), (oben, Dock.Top), (_hinweis, Dock.Top), (unten, Dock.Bottom) })
        {
            DockPanel.SetDock(e, d);
            p.Children.Add(e);
        }
        p.Children.Add(_tabelle);
        Content = p;
        Loaded += async (_, _) => await LadenAsync();
    }

    private int Jahr => _f.PlanMonat.Jahr;
    private int Monat => _f.PlanMonat.Monat;

    private async void Wechseln(int d)
    {
        var m = Monat + d;
        _f.PlanMonat = (Jahr + (int)Math.Floor((m - 1) / 12.0), ((m - 1) % 12 + 12) % 12 + 1);
        await LadenAsync();
    }

    /// <summary>Zeiger und Soll/Ist eines Monats aus der Nextcloud – oder ein Hinweis, warum es nichts gibt.</summary>
    public static async Task<(PortalZeiger? Zeiger, SollIstMonat? Daten, string? Hinweis)> PortalLadenAsync(int y, int m)
    {
        if (!S.PortalAn || !S.Lokal.Zugang.Vollstaendig)
            return (null, null, "Soll/Ist und Dokumente laufen über die Nextcloud. Bitte unter „Einstellungen“ den Nextcloud-Zugang " +
                                "eintragen, „Plan auf Nextcloud speichern“ und die Portal-Verbindung einschalten.");
        try
        {
            var ab = S.Portal();
            var z = await ab.PortalZeigerAsync();
            if (z is null)
                return (null, null, "Das Portal hat noch nichts abgelegt (portal.json fehlt im Plan-Ordner). Es schreibt " +
                                    "Soll/Ist alle 5 Minuten, sobald es läuft und denselben Ordner benutzt.");
            var d = await ab.SollIstAsync(z, Plandaten.MonatsSchluessel(y, m));
            return (z, d, d is null
                ? z.SollIst.Length == 0
                    ? "Im Portal ist kein Zeiterfassungs-Ordner eingestellt."
                    : $"Für {Ui.MonatText(y, m)} liegen keine Portal-Daten vor (das Portal legt den laufenden Monat und den Vormonat ab)."
                : null);
        }
        catch (Exception ex)
        {
            return (null, null, $"Portal-Daten konnten nicht gelesen werden: {ex.Message}");
        }
    }

    private async Task LadenAsync()
    {
        var nr = ++_ladeNr;
        var (y, m) = (Jahr, Monat);
        _monatText.Text = Ui.MonatText(y, m);
        _stand.Text = "lade …";
        var (_, d, hinweis) = await PortalLadenAsync(y, m);
        if (nr != _ladeNr) return;   // inzwischen anderer Monat gewählt
        _daten = d;
        _geladen = (y, m);
        _hinweis.Text = hinweis ?? "";
        _hinweis.Visibility = hinweis is null ? Visibility.Collapsed : Visibility.Visible;
        _stand.Text = d is null ? "" : $"Stand Portal: {Stand(d.Erstellt)}" + (d.Abgeschlossen ? " · Monat abgeschlossen" : " · Monat offen");
        Neuzeichnen();
    }

    private static string Stand(string utc) =>
        DateTime.TryParseExact(utc, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
            : utc;

    public void Neuzeichnen()
    {
        if (_geladen != (Jahr, Monat))
        {
            _ = LadenAsync();
            return;
        }
        var (y, m) = _geladen;
        var auswahl = (_tabelle.SelectedItem as Zeile)?.Schluessel;
        var L = S.Logik;
        _zeilen.Clear();
        var portal = _daten?.Mitarbeiter ?? [];
        var gesehen = new HashSet<SollIstZeile>();
        string Std(int min) => PortalAustausch.Stunden(min);
        foreach (var e in S.Plan.Wurzel.Liste("employees").Objekte())
        {
            var id = e.Text("id");
            var plan = Std((int)Math.Round(L.LohnStunden(e, y, m) * 60));
            var lohn = Planlogik.StundenlohnWoche(e) is null ? null : "Urlaub/Krank je Arbeitstag " + Planlogik.TagessatzText(L.Tagessatz(e, y, m));
            var p = portal.FirstOrDefault(r => r.DienstplanId == id);
            if (p is null)
            {
                _zeilen.Add(new Zeile("p:" + id, e.Text("name"), "", plan, "", "", "", "", "", "",
                    string.Join(", ", new[] { lohn, _daten is null ? null : "kein Portal-Zugang zugeordnet" }.Where(x => x is not null))));
                continue;
            }
            gesehen.Add(p);
            _zeilen.Add(PortalZeile(p, e.Text("name"), plan, lohn));
        }
        foreach (var p in portal.Where(r => !gesehen.Contains(r)))
            _zeilen.Add(PortalZeile(p, p.Name, "–", p.DienstplanId.Length == 0 ? "nicht im Dienstplan zugeordnet" : null));
        _tabelle.SelectedItem = _zeilen.FirstOrDefault(z => z.Schluessel == auswahl);
        TageZeigen();
    }

    private static Zeile PortalZeile(SollIstZeile p, string name, string plan, string? zusatz = null)
    {
        var h = string.Join(", ", p.Hinweise.Prepend(zusatz).Where(x => !string.IsNullOrEmpty(x)));
        return new Zeile("i:" + p.Personalnr + ":" + p.Name, name, p.Personalnr, plan,
            p.SollQuelle == "unbekannt" ? "?" : PortalAustausch.Stunden(p.Soll), PortalAustausch.Stunden(p.Ist),
            p.Saldo is { } s ? PortalAustausch.Stunden(s, vorzeichen: true) : "", PortalAustausch.Stunden(p.Nacht),
            PortalAustausch.Stunden(p.Sonntag), PortalAustausch.Stunden(p.Feiertag), h);
    }

    /// <summary>Tagesansicht des markierten Mitarbeiters: Plan und gestempelte Schichten nebeneinander.</summary>
    private void TageZeigen()
    {
        var (y, m) = _geladen;
        var z = _tabelle.SelectedItem as Zeile;
        if (z is null || y == 0)
        {
            _tageTitel.Text = "Für die Tagesansicht oben einen Mitarbeiter markieren.";
            _tage.ItemsSource = null;
            return;
        }
        _tageTitel.Text = $"{z.Mitarbeiter} – {Ui.MonatText(y, m)}";
        var eid = z.Schluessel.StartsWith("p:") ? z.Schluessel[2..] : _daten?.Mitarbeiter.FirstOrDefault(r => Schl(r) == z.Schluessel)?.DienstplanId ?? "";
        var p = _daten?.Mitarbeiter.FirstOrDefault(r => Schl(r) == z.Schluessel || (eid.Length > 0 && r.DienstplanId == eid));
        var L = S.Logik;
        var dienste = L.Dienstarten(Plandaten.MonatsSchluessel(y, m));
        var tage = new List<TagZeile>();
        for (var d = 1; d <= DateTime.DaysInMonth(y, m); d++)
        {
            var datum = new DateOnly(y, m, d);
            var code = eid.Length > 0 ? S.Plan.Eintrag(Plandaten.MonatsSchluessel(y, m), eid, d) : "";
            var planText = string.Join(" + ", Planlogik.Teile(code).Select(c =>
                dienste.GetValueOrDefault(c) is { } s && s.Text("start").Length > 0 ? $"{c}  {s.Text("start")}–{s.Text("end")}" : c));
            var schichten = p?.Schichten.Where(x => x.Start is { } t && DateOnly.FromDateTime(t) == datum).ToList() ?? [];
            if (schichten.Count == 0)
            {
                if (code.Length > 0) tage.Add(new TagZeile(Tagtext(datum), planText, "", "", "", ""));
                continue;
            }
            foreach (var sch in schichten)
            {
                var bis = sch.Ende is { } e ? (DateOnly.FromDateTime(e) == datum ? e.ToString("HH:mm") : e.ToString("dd.MM. HH:mm")) : "offen";
                tage.Add(new TagZeile(Tagtext(datum), planText, $"{sch.Start:HH:mm} – {bis}", PortalAustausch.Stunden(sch.Arbeit),
                    sch.Pause > 0 ? PortalAustausch.Stunden(sch.Pause) : "", string.Join(", ", sch.Hinweise)));
                planText = "";
            }
        }
        _tage.ItemsSource = tage;
    }

    private static string Schl(SollIstZeile r) => "i:" + r.Personalnr + ":" + r.Name;

    private static string Tagtext(DateOnly d) => $"{Ui.Wt[Ui.Wochentag(d)]} {Ui.TagMonat(d)}";
}
