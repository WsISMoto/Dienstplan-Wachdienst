using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using DienstplanWachdienst.App.Seiten;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Ausgabe;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Plan versenden: PDFs per Mail an Mitarbeiter, Gesamtplan an die Leitung, Freigabe im Portal.</summary>
public sealed class VersandDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;
    private readonly int _y, _m;
    private readonly Dictionary<string, CheckBox> _haken = [];
    private readonly CheckBox _chef, _portal;
    private readonly TextBox _protokoll = new()
    {
        IsReadOnly = true, Height = 160, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(0, 4, 0, 0),
    };
    private readonly Button _senden;

    /// <summary>Öffnet den Dialog, wenn Versand möglich ist (nicht im Betrachter-Modus, Mitarbeiter vorhanden).</summary>
    public static void Zeigen(DependencyObject seite, int y, int m)
    {
        if (S.Lokal.AbgleichAn && S.Lokal.NurAnsehen)
        {
            Ui.Info(seite, "Versand", "Im Betrachter-Modus (nur Ansehen) kann nichts versendet werden.");
            return;
        }
        if (!S.Plan.Wurzel.Liste("employees").Objekte().Any())
        {
            Ui.Info(seite, "Versand", "Keine Mitarbeiter vorhanden.");
            return;
        }
        new VersandDialog(seite, y, m).ShowDialog();
    }

    private VersandDialog(DependencyObject seite, int y, int m) : base(seite, $"Plan versenden – {Ui.MonatText(y, m)}", 760)
    {
        (_y, _m) = (y, m);
        Titelzeile($"Plan versenden – {Ui.MonatText(y, m)}", "Jeder Mitarbeiter bekommt seinen Plan als PDF per E-Mail.");
        var plan = S.Logik.MonatJson(Plandaten.MonatsSchluessel(y, m));
        var liste = new WrapPanel { Orientation = Orientation.Vertical, MaxHeight = 12 * 26 };
        foreach (var e in S.Plan.Wurzel.Liste("employees").Objekte())
        {
            var gefuellt = plan?[e.Text("id")] is JsonObject t && t.Count > 0;
            var c = Ui.Haken(e.Text("name") + (gefuellt ? "" : "   (keine Einträge)"), gefuellt);
            c.Margin = new Thickness(0, 2, 24, 2);
            liste.Children.Add(c);
            _haken[e.Text("id")] = c;
        }
        var oben = new StackPanel();
        oben.Children.Add(Ui.Karte(liste, "Empfänger"));
        _chef = Ui.Haken("Zusätzlich Gesamtplan per E-Mail an die Leitung senden (Adresse: Einstellungen)", S.Lokal.ChefMail.Length > 0);
        _chef.Margin = new Thickness(0, 8, 0, 8);
        oben.Children.Add(_chef);
        var frei = S.Plan.Wurzel[Plandaten.VeroeffentlichtSchluessel]?[Plandaten.MonatsSchluessel(y, m)] is not null;
        _portal = Ui.Haken("Monat im Portal veröffentlichen – alle Mitarbeiter sehen ihn dort und bekommen vom Portal eine kurze Mail"
                           + (frei ? " (ist schon veröffentlicht, erneut bei Änderungen)" : ""), S.PortalAn && !frei);
        _portal.Content = new TextBlock { Text = (string)_portal.Content, TextWrapping = TextWrapping.Wrap };
        _portal.Margin = new Thickness(0, 0, 0, 8);
        _portal.Visibility = S.PortalAn ? Visibility.Visible : Visibility.Collapsed;
        oben.Children.Add(_portal);
        oben.Children.Add(Ui.Text("Protokoll", 12, gedimmt: true));
        DockPanel.SetDock(oben, Dock.Top);
        Koerper.Children.Add(oben);
        Koerper.Children.Add(_protokoll);

        RechtsKnopf("Schließen", (_, _) => Close()).IsCancel = true;
        _senden = RechtsKnopf("Jetzt senden", async (_, _) => await SendenAsync(), primaer: true);
    }

    private void Sag(string t)
    {
        _protokoll.AppendText(t + "\n");
        _protokoll.ScrollToEnd();
    }

    private async Task SendenAsync()
    {
        var L = S.Logik;
        var l = S.Lokal;
        var leute = S.Plan.Wurzel.Liste("employees").Objekte().Where(e => _haken[e.Text("id")].IsChecked == true).ToList();
        var chef = _chef.IsChecked == true;
        var portal = S.PortalAn && _portal.IsChecked == true;
        if (leute.Count == 0 && !chef && !portal) return;
        if (portal && Ui.Gesperrt(this)) return;
        var frage = leute.Count > 0 || chef ? $"Plan an {leute.Count} Mitarbeiter" + (chef ? " und die Leitung" : "") + " senden?" : "";
        if (!Ui.Frage(this, "Versand", (frage + (portal ? "\n\nDer Monat wird im Portal für alle Mitarbeiter veröffentlicht." : "")).Trim()))
            return;
        _senden.IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            if (chef)
            {
                var gesamt = PlanPdf.Gesamt(L, _y, _m);
                if (l.ChefMail.Length > 0)
                {
                    try
                    {
                        var msg = Mailversand.Nachricht(l, l.ChefMail, "Leitung", _y, _m, gesamt, PlanPdf.GesamtDatei(_y, _m),
                            Mailversand.ChefBetreff, Mailversand.ChefText);
                        await Mailversand.SendenAsync(l, msg);
                        Sag($"Leitung: Gesamtplan gemailt an {l.ChefMail}");
                    }
                    catch (Exception ex)
                    {
                        Sag($"Leitung: Mail FEHLER – {ex.Message}");
                    }
                }
                else Sag("Leitung: keine E-Mail-Adresse in den Einstellungen");
            }
            foreach (var e in leute)
            {
                var pdf = PlanPdf.Mitarbeiter(L, e, _y, _m, l.Firma);
                var an = e.Text("email");
                if (an.Length == 0)
                {
                    Sag($"{e.Text("name")}: keine E-Mail-Adresse hinterlegt");
                    continue;
                }
                try
                {
                    await Mailversand.SendenAsync(l, Mailversand.Nachricht(l, an, e.Text("name"), _y, _m, pdf, PlanPdf.MitarbeiterDatei(_y, _m, e)));
                    Sag($"{e.Text("name")}: Mail gesendet an {an}");
                }
                catch (Exception ex)
                {
                    Sag($"{e.Text("name")}: Mail FEHLER – {ex.Message}");
                }
            }
            if (portal)
            {
                S.Plan.Veroeffentlichen(Plandaten.MonatsSchluessel(_y, _m), l.Bearbeiter);
                ((HauptFenster)Application.Current.MainWindow).PlanGespeichert();
                Sag("Portal: Monat veröffentlicht – PDFs und Benachrichtigung erledigt das Portal in den nächsten Minuten.");
            }
            Sag("Fertig.");
            App.Protokoll.Schreiben("INFO", "Versand", $"Plan {Plandaten.MonatsSchluessel(_y, _m)} versendet: {leute.Count} Mitarbeiter, " +
                                                      $"Leitung {(chef ? "ja" : "nein")}, Portal {(portal ? "ja" : "nein")}");
        }
        catch (Exception ex)
        {
            Sag($"FEHLER: {ex.Message}");
        }
        finally
        {
            Cursor = null;
            _senden.IsEnabled = true;
        }
    }
}

/// <summary>Gesamtplan als PDF speichern und öffnen.</summary>
public static class GesamtExport
{
    public static void Speichern(DependencyObject seite, int y, int m)
    {
        var d = new SaveFileDialog
        {
            Filter = "PDF|*.pdf", DefaultExt = ".pdf", FileName = PlanPdf.GesamtDatei(y, m), Title = "Gesamtplan als PDF speichern",
        };
        if (d.ShowDialog(Ui.Fenster(seite)) != true) return;
        try
        {
            File.WriteAllBytes(d.FileName, PlanPdf.Gesamt(App.Sitzung.Logik, y, m));
            Process.Start(new ProcessStartInfo(d.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Ui.Fehler(seite, "PDF", ex.Message);
        }
    }
}

/// <summary>Plan aus einer Tabelle (.ods/.xlsx) importieren.</summary>
public sealed class ImportDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;
    private readonly DienstplanSeite _seite;
    private readonly List<List<string>> _zeilen;
    private readonly List<Monatsblock> _bloecke;
    private readonly ComboBox _monat;
    private readonly WrapPanel _liste = new() { Orientation = Orientation.Vertical, MaxHeight = 8 * 26 };
    private readonly Dictionary<string, CheckBox> _haken = [];
    private ImportBlock? _block;

    public static void Zeigen(DienstplanSeite seite, int y, int m)
    {
        if (Ui.Gesperrt(seite)) return;
        var d = new OpenFileDialog { Filter = "Tabellen|*.ods;*.xlsx|Alle Dateien|*.*", Title = "Plan aus Tabelle importieren" };
        if (d.ShowDialog(Ui.Fenster(seite)) != true) return;
        List<List<string>> zeilen;
        List<Monatsblock> bloecke;
        try
        {
            zeilen = TabellenImport.Lesen(d.FileName);
            bloecke = TabellenImport.BloeckeFinden(zeilen);
        }
        catch (Exception ex)
        {
            Ui.Fehler(seite, "Import", $"Datei konnte nicht gelesen werden: {ex.Message}");
            return;
        }
        if (bloecke.Count == 0)
        {
            Ui.Fehler(seite, "Import", "Keine Monatsblöcke gefunden. Erwartet wird eine Zeile „Arbeitsplan <Monat> <Jahr>“ in Spalte A.");
            return;
        }
        new ImportDialog(seite, zeilen, bloecke, y, m).ShowDialog();
    }

    private ImportDialog(DienstplanSeite seite, List<List<string>> zeilen, List<Monatsblock> bloecke, int y, int m)
        : base(seite, "Plan aus Tabelle importieren", 640)
    {
        (_seite, _zeilen, _bloecke) = (seite, zeilen, bloecke);
        Titelzeile("Plan aus Tabelle importieren");
        var texte = bloecke.Select(b => b.Text).ToList();
        _monat = Ui.Auswahl(texte);
        var jetzt = Ui.MonatText(y, m);
        _monat.SelectedIndex = texte.Contains(jetzt) ? texte.IndexOf(jetzt) : texte.Count - 1;
        _monat.SelectionChanged += (_, _) => Aufbauen();
        var zeile = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var lbl = Ui.Text("Monat:");
        lbl.VerticalAlignment = VerticalAlignment.Center;
        lbl.Margin = new Thickness(0, 0, 12, 0);
        zeile.Children.Add(lbl);
        zeile.Children.Add(_monat);
        var p = new StackPanel();
        p.Children.Add(zeile);
        p.Children.Add(Ui.Karte(_liste, "Mitarbeiter übernehmen"));
        Koerper.Children.Add(p);
        RechtsKnopf("Abbrechen", (_, _) => Close()).IsCancel = true;
        RechtsKnopf("Importieren", (_, _) => Importieren(), primaer: true);
        Aufbauen();
    }

    private void Aufbauen()
    {
        _liste.Children.Clear();
        _haken.Clear();
        try
        {
            _block = TabellenImport.BlockLesen(_zeilen, _bloecke[Math.Max(0, _monat.SelectedIndex)]);
        }
        catch (PlanFehler ex)
        {
            _block = null;
            _liste.Children.Add(Ui.Text(ex.Message));
            return;
        }
        foreach (var (name, tage) in _block.Mitarbeiter)
        {
            var c = Ui.Haken($"{name}  ({tage.Count} Einträge)", true);
            c.Margin = new Thickness(0, 2, 24, 2);
            _liste.Children.Add(c);
            _haken[name] = c;
        }
    }

    private void Importieren()
    {
        if (_block is not { } blk) return;
        if (Ui.Gesperrt(this)) return;
        var gewaehlt = _haken.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToHashSet();
        var key = Plandaten.MonatsSchluessel(blk.Jahr, blk.Monat);
        if (S.Plan.Plaene[key] is JsonObject alt && alt.Count > 0 &&
            !Ui.Frage(this, "Import", "Für diesen Monat gibt es schon einen Plan. Die Einträge der gewählten Mitarbeiter werden ersetzt. Fortfahren?"))
            return;
        var vorher = S.Plan.Plaene[key]?.DeepClone().AsObject();
        var st = TabellenImport.Uebernehmen(S.Plan, blk, gewaehlt);
        var weg = ArbeitszeitMeldung.Pruefen(this, vorher, blk.Jahr, blk.Monat);
        App.Protokoll.Schreiben("INFO", "Import", $"Plan {key} importiert: {st.Eintraege} Einträge, {st.NeueMitarbeiter} neue Mitarbeiter");
        Close();
        var f = (HauptFenster)Ui.Fenster(_seite)!;
        f.PlanMonat = (blk.Jahr, blk.Monat);
        _seite.Gespeichert();
        var extra = "";
        if (st.NeueDienstarten.Count > 0) extra += "\nNeue Dienstarten angelegt: " + string.Join(", ", st.NeueDienstarten);
        if (st.Monatszeiten.Count > 0) extra += "\nAbweichende Zeiten nur für diesen Monat: " + string.Join(", ", st.Monatszeiten);
        var v = S.Logik.NichtErlaubt(blk.Jahr, blk.Monat);
        if (v.Count > 0)
            extra += $"\n{v.Count} Einträge liegen außerhalb der erlaubten Dienstarten (rot markiert), z. B. "
                     + string.Join(", ", v.Take(4).Select(x => $"{x.Name} {x.Tag}.: {x.Code}"));
        Ui.Info(_seite, "Import", $"{st.Eintraege - weg.Count} Einträge übernommen, {st.NeueMitarbeiter} neue Mitarbeiter.{extra}{ArbeitszeitMeldung.Text(weg)}\n\n" +
                                  "Bitte Mailadressen unter „Mitarbeiter“ ergänzen.");
    }
}
