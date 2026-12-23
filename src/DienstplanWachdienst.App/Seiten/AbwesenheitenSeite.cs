using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>Abwesenheiten – Urlaub, krank, Schule … (eigene Seite).</summary>
public sealed class AbwesenheitenSeite : UserControl, IPlanAnzeige
{
    public sealed record Zeile(string Id, string Mitarbeiter, string Art, string Von, string Bis);

    private readonly HauptFenster _f;
    private readonly ComboBox _mitarbeiter = Ui.Auswahl([], 280);
    private readonly ComboBox _art = Ui.Auswahl([], 280);
    private readonly TextBox _von = new() { Width = 120 };
    private readonly TextBox _bis = new() { Width = 120 };
    private readonly DataGrid _tabelle = Ui.Tabelle(("Mitarbeiter", "Mitarbeiter", 200), ("Art", "Art", 0), ("von", "Von", 110), ("bis", "Bis", 110));
    private readonly TextBlock _fehlt = Ui.Text("Es werden Mitarbeiter und Dienstarten ohne Uhrzeit (z. B. Urlaub, krank) benötigt.", gedimmt: true);
    private readonly Border _formular;
    private List<JsonObject> _leute = [];
    private List<JsonObject> _arten = [];

    private static PlanSitzung S => App.Sitzung;

    public AbwesenheitenSeite(HauptFenster f)
    {
        _f = f;
        var erster = Ui.Datum(new DateOnly(f.PlanMonat.Jahr, f.PlanMonat.Monat, 1));
        _von.Text = erster;
        _bis.Text = erster;

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var felder = new (string, FrameworkElement)[]
            { ("Mitarbeiter", _mitarbeiter), ("Art", _art), ("von (TT.MM.JJJJ)", _von), ("bis (TT.MM.JJJJ)", _bis) };
        for (var i = 0; i < felder.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Ui.Text(felder[i].Item1);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, i);
            Grid.SetRow(felder[i].Item2, i);
            Grid.SetColumn(felder[i].Item2, 1);
            felder[i].Item2.HorizontalAlignment = HorizontalAlignment.Left;
            felder[i].Item2.Margin = new Thickness(0, 3, 0, 3);
            g.Children.Add(l);
            g.Children.Add(felder[i].Item2);
        }
        var plus = Ui.Knopf("＋ Eintragen", (_, _) => Eintragen(), primaer: true);
        plus.Margin = new Thickness(16, 0, 0, 0);
        plus.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(plus, 2);
        Grid.SetRow(plus, 2);
        Grid.SetRowSpan(plus, 2);
        g.Children.Add(plus);
        _formular = Ui.Karte(g, "Neu eintragen");
        _formular.HorizontalAlignment = HorizontalAlignment.Left;

        var unten = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var loeschen = Ui.Knopf("Markierte löschen", (_, _) => Loeschen());
        DockPanel.SetDock(loeschen, Dock.Left);
        unten.Children.Add(loeschen);
        var hinweis = Ui.Text("Abwesenheiten werden bei „Automatik anwenden“ und „Vormonat fortschreiben“ immer berücksichtigt – " +
                              "auch wenn überschrieben wird.", 12, gedimmt: true);
        hinweis.VerticalAlignment = VerticalAlignment.Center;
        unten.Children.Add(hinweis);

        var p = new DockPanel();
        foreach (var (e, d) in new (UIElement, Dock)[]
                 { (Ui.Ueberschrift("Abwesenheiten"), Dock.Top), (_fehlt, Dock.Top), (_formular, Dock.Top), (unten, Dock.Bottom) })
        {
            DockPanel.SetDock(e, d);
            p.Children.Add(e);
        }
        p.Children.Add(_tabelle);
        Content = p;
        Neuzeichnen();
    }

    public void Neuzeichnen()
    {
        _leute = S.Plan.Wurzel.Liste("employees").Objekte().ToList();
        _arten = S.Plan.Wurzel.Liste("shifts").Objekte().Where(x => !x.Wahr("start")).ToList();
        var m = _mitarbeiter.SelectedIndex;
        var a = _art.SelectedIndex;
        _mitarbeiter.ItemsSource = _leute.Select(e => e.Text("name")).ToList();
        _art.ItemsSource = _arten.Select(x => $"{x.Text("code")} – {x.Text("name")}").ToList();
        _mitarbeiter.SelectedIndex = m >= 0 && m < _leute.Count ? m : _leute.Count > 0 ? 0 : -1;
        _art.SelectedIndex = a >= 0 && a < _arten.Count ? a : _arten.Count > 0 ? 0 : -1;
        var ok = _leute.Count > 0 && _arten.Count > 0;
        _formular.IsEnabled = ok;
        _fehlt.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;

        var namen = _leute.GroupBy(e => e.Text("id")).ToDictionary(x => x.Key, x => x.First().Text("name"));
        var arten = new Dictionary<string, string>();
        foreach (var x in S.Plan.Wurzel.Liste("shifts").Objekte()) arten[x.Text("code")] = x.Text("name");
        _tabelle.ItemsSource = S.Plan.Wurzel.Liste("absences").Objekte()
            .OrderBy(x => x.Text("von"), StringComparer.Ordinal).ThenBy(x => x.Text("emp"), StringComparer.Ordinal)
            .Where(x => namen.ContainsKey(x.Text("emp")))
            .Select(x => new Zeile(x.Text("id"), namen[x.Text("emp")], $"{x.Text("code")} – {arten.GetValueOrDefault(x.Text("code"), "")}",
                IsoText(x.Text("von")), IsoText(x.Text("bis"))))
            .ToList();
    }

    private static string IsoText(string iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Ui.Datum(d) : iso;

    private void Eintragen()
    {
        if (Ui.Gesperrt(this) || _mitarbeiter.SelectedIndex < 0 || _art.SelectedIndex < 0) return;
        DateOnly d1, d2;
        try
        {
            (d1, d2) = (Regeln.DatumLesen(_von.Text), Regeln.DatumLesen(_bis.Text));
        }
        catch (PlanFehler)
        {
            Ui.Fehler(this, "Abwesenheit", "Datum bitte als TT.MM.JJJJ eingeben.");
            return;
        }
        if (d2 < d1 || d2.DayNumber - d1.DayNumber > 366)
        {
            Ui.Fehler(this, "Abwesenheit", "„bis“ muss nach „von“ liegen (max. 1 Jahr).");
            return;
        }
        var L = S.Logik;
        L.AbwesenheitEintragen(_leute[_mitarbeiter.SelectedIndex].Text("id"), _arten[_art.SelectedIndex].Text("code"), d1, d2);
        _f.PlanGespeichert();
        Neuzeichnen();
        var wenig = L.Unterbesetzungen(d1, d2);
        if (wenig.Count > 0)
            Ui.Warnung(this, "Besetzung unter Soll", "Durch diese Abwesenheit sind Dienste unterbesetzt:\n" +
                string.Join("\n", wenig.Take(8).Select(u => $"{Ui.TagMonat(u.Datum)} {u.Code}: {u.Ist} von {u.Soll}")) +
                (wenig.Count > 8 ? $"\n… und {wenig.Count - 8} weitere" : ""));
    }

    private void Loeschen()
    {
        if (_tabelle.SelectedItem is not Zeile z || Ui.Gesperrt(this)) return;
        if (!Ui.Frage(this, "Löschen", "Abwesenheit löschen? Die Tage im Plan werden leer.\n\n" +
                                       "Genehmigter Urlaub lässt sich in der Regel nur im Einvernehmen mit dem Mitarbeiter ändern.")) return;
        S.Logik.AbwesenheitEntfernen(z.Id);
        _f.PlanGespeichert();
        Neuzeichnen();
    }
}
