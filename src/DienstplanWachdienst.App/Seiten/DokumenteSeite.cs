using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>
/// Unterlagen ins Portal: Lohn-Sammel-PDFs lose in den Unterlagen-Eingang, sonstige Dokumente je Mitarbeiter
/// nach &lt;Unterlagen-Eingang&gt;/&lt;Personalnummer&gt;/&lt;Art&gt;/. „Für alle“ = Kopie für jeden markierten Mitarbeiter.
/// Das Portal legt daraus Entwürfe an; sichtbar werden sie erst nach Freigabe durch die Leitung.
/// </summary>
public sealed class DokumenteSeite : UserControl
{
    private sealed record Empfaenger(string Personalnr, string Name);

    private static PlanSitzung S => App.Sitzung;
    private readonly TextBlock _hinweis = Ui.Text("", 13);
    private readonly ComboBox _art = Ui.Auswahl(PortalAustausch.Arten.Select(a => a.Text), 260);
    private readonly TextBlock _dateienText = Ui.Text("Keine Dateien gewählt.", 12, gedimmt: true);
    private readonly WrapPanel _liste = new() { Orientation = Orientation.Vertical, MaxHeight = 10 * 28 };
    private readonly Dictionary<Empfaenger, CheckBox> _haken = [];
    private readonly TextBox _protokoll = new()
    {
        IsReadOnly = true, Height = 150, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly Button _lohn, _ablegen;
    private List<string> _dateien = [];
    private PortalZeiger? _zeiger;

    public DokumenteSeite()
    {
        _art.SelectedIndex = PortalAustausch.Arten.Count - 1;   // Sonstiges
        _hinweis.TextWrapping = TextWrapping.Wrap;
        _hinweis.Margin = new Thickness(0, 0, 0, 8);
        var erklaerung = Ui.Text("Die Dateien gehen in die Eingangsordner des Portals. Das Portal legt daraus Entwürfe an – " +
                                 "die Mitarbeiter sehen sie erst, wenn die Leitung sie im Portal freigibt.", 12, gedimmt: true);
        erklaerung.TextWrapping = TextWrapping.Wrap;
        erklaerung.Margin = new Thickness(0, 0, 0, 10);

        // Lohnabrechnungen
        var lohn = new StackPanel();
        var lt = Ui.Text("Sammel-PDF aus dem Lohnprogramm (mehrere Abrechnungen in einer Datei). Das Portal teilt es nach der " +
                         "Personalnummer („Pers.-Nr.“) auf und ordnet jede Abrechnung dem Mitarbeiter zu. " +
                         "Wichtig: Der Dateiname muss „Abrechnung“ enthalten (z. B. „Abrechnungen_12.pdf“), sonst wird sie als „Sonstiges“ eingeordnet.", 13);
        lt.TextWrapping = TextWrapping.Wrap;
        lohn.Children.Add(lt);
        _lohn = Ui.Knopf("PDF wählen und ablegen …", async (_, _) => await LohnAsync(), primaer: true);
        _lohn.HorizontalAlignment = HorizontalAlignment.Left;
        _lohn.Margin = new Thickness(0, 10, 0, 0);
        lohn.Children.Add(_lohn);

        // Unterlagen je Mitarbeiter
        var u = new StackPanel();
        var zeile = new WrapPanel();
        var al = Ui.Text("Art:");
        al.VerticalAlignment = VerticalAlignment.Center;
        al.Margin = new Thickness(0, 0, 10, 8);
        zeile.Children.Add(al);
        _art.Margin = new Thickness(0, 0, 16, 8);
        zeile.Children.Add(_art);
        zeile.Children.Add(Ui.Knopf("Dateien wählen …", (_, _) => Waehlen()));
        u.Children.Add(zeile);
        _dateienText.TextWrapping = TextWrapping.Wrap;
        u.Children.Add(_dateienText);
        var kopf = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        var el = Ui.Text("Empfänger:", 13, true);
        el.VerticalAlignment = VerticalAlignment.Center;
        el.Margin = new Thickness(0, 0, 12, 8);
        kopf.Children.Add(el);
        kopf.Children.Add(Ui.Knopf("Alle", (_, _) => Alle(true)));
        kopf.Children.Add(Ui.Knopf("Keine", (_, _) => Alle(false)));
        u.Children.Add(kopf);
        u.Children.Add(_liste);
        _ablegen = Ui.Knopf("An markierte Mitarbeiter ablegen", async (_, _) => await AblegenAsync(), primaer: true);
        _ablegen.HorizontalAlignment = HorizontalAlignment.Left;
        _ablegen.Margin = new Thickness(0, 10, 0, 0);
        u.Children.Add(_ablegen);
        var tipp = Ui.Text("Tipp: Steht der Monat im Dateinamen (z. B. „Bescheinigung_2026-12.pdf“), übernimmt das Portal ihn als Zeitraum.",
            12, gedimmt: true);
        tipp.TextWrapping = TextWrapping.Wrap;
        tipp.Margin = new Thickness(0, 6, 0, 0);
        u.Children.Add(tipp);

        var inhalt = new StackPanel();
        inhalt.Children.Add(Ui.Ueberschrift("Dokumente"));
        inhalt.Children.Add(_hinweis);
        inhalt.Children.Add(erklaerung);
        inhalt.Children.Add(Ui.Karte(lohn, "Lohnabrechnungen"));
        var k2 = Ui.Karte(u, "Unterlagen für Mitarbeiter (auch „für alle“)");
        k2.Margin = new Thickness(0, 12, 0, 0);
        inhalt.Children.Add(k2);
        var pt = Ui.Text("Protokoll", 12, gedimmt: true);
        pt.Margin = new Thickness(0, 12, 0, 2);
        inhalt.Children.Add(pt);
        inhalt.Children.Add(_protokoll);
        Content = new ScrollViewer { Content = inhalt, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += async (_, _) => await LadenAsync();
    }

    private async Task LadenAsync()
    {
        _lohn.IsEnabled = _ablegen.IsEnabled = false;
        _hinweis.Text = "Lade Personalnummern aus dem Portal …";
        var (y, m) = (DateTime.Today.Year, DateTime.Today.Month);
        var (z, d, hinweis) = await SollIstSeite.PortalLadenAsync(y, m);
        if (z is not null && d is null)
        {
            var vor = new DateTime(y, m, 1).AddMonths(-1);   // Anfang des Monats: Vormonat hat die Liste sicher
            (_, d, _) = await SollIstSeite.PortalLadenAsync(vor.Year, vor.Month);
        }
        _zeiger = z;
        _liste.Children.Clear();
        _haken.Clear();
        if (z is null)
        {
            _hinweis.Text = hinweis ?? "";
            return;
        }
        var namen = S.Plan.Wurzel.Liste("employees").Objekte().ToDictionary(e => e.Text("id"), e => e.Text("name"));
        var leute = (d?.Mitarbeiter ?? [])
            .Where(r => PortalAustausch.PersonalnrOk(r.Personalnr))
            .Select(r => new Empfaenger(r.Personalnr, namen.GetValueOrDefault(r.DienstplanId, r.Name)))
            .DistinctBy(r => r.Personalnr).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var e in leute)
        {
            var c = Ui.Haken($"{e.Name}  ({e.Personalnr})");
            c.Margin = new Thickness(0, 3, 24, 3);
            _liste.Children.Add(c);
            _haken[e] = c;
        }
        var ohne = (d?.Mitarbeiter ?? []).Count(r => !PortalAustausch.PersonalnrOk(r.Personalnr));
        _hinweis.Text = leute.Count == 0
            ? "Im Portal ist bei keinem Mitarbeiter eine Personalnummer eingetragen – ohne sie kann das Portal Unterlagen nicht zuordnen."
            : ohne > 0 ? $"{ohne} Mitarbeiter ohne Personalnummer im Portal fehlen in der Liste." : "";
        _hinweis.Visibility = _hinweis.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _lohn.IsEnabled = z.UnterlagenEingang.Length > 0;
        _ablegen.IsEnabled = z.UnterlagenEingang.Length > 0 && leute.Count > 0;
    }

    private void Alle(bool an)
    {
        foreach (var c in _haken.Values) c.IsChecked = an;
    }

    private void Sag(string t)
    {
        _protokoll.AppendText(t + "\n");
        _protokoll.ScrollToEnd();
    }

    private void Waehlen()
    {
        var d = new OpenFileDialog { Filter = "PDF, JPG, PNG|*.pdf;*.jpg;*.jpeg;*.png", Multiselect = true, Title = "Unterlagen wählen" };
        if (d.ShowDialog(Ui.Fenster(this)) != true) return;
        _dateien = [.. d.FileNames];
        _dateienText.Text = string.Join(", ", _dateien.Select(Path.GetFileName));
    }

    /// <summary>Dateien lesen und wie das Portal prüfen; null = Fehler (schon gemeldet).</summary>
    private List<(string Name, byte[] Inhalt)>? Lesen(IEnumerable<string> pfade)
    {
        var aus = new List<(string, byte[])>();
        foreach (var p in pfade)
        {
            var b = File.ReadAllBytes(p);
            if (PortalAustausch.DateiFehler(Path.GetFileName(p), b) is { } f)
            {
                Ui.Fehler(this, "Dokumente", f);
                return null;
            }
            aus.Add((Path.GetFileName(p), b));
        }
        return aus;
    }

    private async Task LohnAsync()
    {
        if (_zeiger is not { } z) return;
        var d = new OpenFileDialog { Filter = "PDF|*.pdf", Multiselect = true, Title = "Lohnabrechnungen (PDF)" };
        if (d.ShowDialog(Ui.Fenster(this)) != true) return;
        if (Lesen(d.FileNames) is not { } dateien) return;
        if (!Ui.Frage(this, "Lohnabrechnungen", $"{dateien.Count} Datei(en) in den Unterlagen-Eingang des Portals legen?\n\n" +
                                                 string.Join("\n", dateien.Select(x => x.Name))))
            return;
        await Hochladen(_lohn, async () =>
        {
            foreach (var (name, inhalt) in dateien)
            {
                try
                {
                    await S.Portal().LohnabrechnungenAblegenAsync(z, name, inhalt);
                    Sag($"Lohnabrechnungen: {name} abgelegt");
                }
                catch (Exception ex)
                {
                    Sag($"Lohnabrechnungen: {name} FEHLER – {ex.Message}");
                }
            }
        });
    }

    private async Task AblegenAsync()
    {
        if (_zeiger is not { } z) return;
        var an = _haken.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
        if (_dateien.Count == 0)
        {
            Ui.Info(this, "Dokumente", "Bitte zuerst Dateien wählen.");
            return;
        }
        if (an.Count == 0)
        {
            Ui.Info(this, "Dokumente", "Bitte mindestens einen Empfänger markieren.");
            return;
        }
        if (Lesen(_dateien) is not { } dateien) return;
        var (art, artText) = PortalAustausch.Arten[Math.Max(0, _art.SelectedIndex)];
        if (!Ui.Frage(this, "Dokumente", $"{dateien.Count} Datei(en) als „{artText}“ für {an.Count} Mitarbeiter ablegen?\n\n" +
                                         string.Join("\n", dateien.Select(x => x.Name))))
            return;
        await Hochladen(_ablegen, async () =>
        {
            foreach (var e in an)
            foreach (var (name, inhalt) in dateien)
            {
                try
                {
                    await S.Portal().UnterlageAblegenAsync(z, e.Personalnr, art, name, inhalt);
                    Sag($"{e.Name}: {name} abgelegt ({artText})");
                }
                catch (Exception ex)
                {
                    Sag($"{e.Name}: {name} FEHLER – {ex.Message}");
                }
            }
        });
        App.Protokoll.Schreiben("INFO", "Dokumente", $"{dateien.Count} Datei(en) ({art}) für {an.Count} Mitarbeiter abgelegt");
    }

    private async Task Hochladen(Button knopf, Func<Task> arbeit)
    {
        knopf.IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            await arbeit();
            Sag("Fertig. Das Portal liest den Eingang alle 5 Minuten (oder sofort über „Eingang prüfen“ in der Leitung).");
        }
        finally
        {
            Cursor = null;
            knopf.IsEnabled = true;
        }
    }
}
