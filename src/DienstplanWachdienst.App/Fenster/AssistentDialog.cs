using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DienstplanWachdienst.App.Seiten;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Planungsassistent – Lücken füllen. Rechnet auf einer Kopie; erst „Übernehmen“ ändert den Plan.</summary>
public sealed class AssistentDialog : DialogFenster
{
    public sealed record Zeile(Vorschlag V, string Datum, string Mitarbeiter, string Dienst, string Als, string Stunden);

    private static PlanSitzung S => App.Sitzung;
    private readonly DienstplanSeite _seite;
    private readonly int _y, _m;
    private readonly Dictionary<string, CheckBox> _haken = [];
    private readonly CheckBox _frei = Ui.Haken("Beim Übernehmen übrige leere Tage der angehakten Mitarbeiter als frei (f) eintragen", true);
    private readonly TextBlock _ergebnis = Ui.Text("", 14, true);
    private readonly DataGrid _tabelle = Ui.Tabelle(("Datum", "Datum", 90), ("Mitarbeiter", "Mitarbeiter", 170), ("Dienst", "Dienst", 70),
        ("als", "Als", 130), ("Stunden danach", "Stunden", 0));
    private readonly TextBox _rest = new()
    {
        IsReadOnly = true, Height = 110, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(0, 6, 0, 0),
    };
    private readonly Button _rechnen, _uebernehmen;
    private readonly ObservableCollection<Zeile> _zeilen = [];
    private HashSet<string> _ids = [];

    public AssistentDialog(DienstplanSeite seite, int y, int m) : base(seite, $"Planungsassistent – {Ui.MonatText(y, m)}", 860)
    {
        _seite = seite;
        (_y, _m) = (y, m);
        var klein = SystemParameters.WorkArea.Height < 950;
        Titelzeile($"Planungsassistent – Lücken füllen ({Ui.MonatText(y, m)})",
            "Der Assistent schließt Besetzungslücken, ohne vorhandene Einträge zu ändern. Er belegt nur leere Tage, die laut " +
            "Rhythmus Arbeitstage sind (ohne Rhythmus: 4 Tage Arbeit, 2 Tage frei), mit den erlaubten Dienstarten. Ruhezeit, " +
            "Soll und Gruppen werden eingehalten. Ohne Führerschein gibt es Fahrdienste nur als Beifahrer neben einem Fahrer. " +
            "Azubis kommen bei Lücken zuletzt dran und werden auf ihr Stundenziel aufgefüllt (Mindeststunden, sonst " +
            $"{Planlogik.AzubiStunden:0} – anteilig ohne Schule/Urlaub). Erst nach „Übernehmen“ wird etwas eingetragen.");

        var L = S.Logik;
        var liste = new WrapPanel { Orientation = Orientation.Vertical, MaxHeight = (klein ? 4 : 8) * 30 };
        foreach (var e in S.Plan.Wurzel.Liste("employees").Objekte())
        {
            var weg = !Planlogik.ImMonat(e, y, m);
            var ok = L.Arbeitsschichten(e).Count > 0 && !weg;
            var t = e.Text("name") + (e.Wahr("azubi") ? "  (Azubi)" : "") + (e.Wahr("no_license") ? "  (Beifahrer)" : "")
                    + (weg ? "   [ausgeschieden]" : ok ? "" : "   [„Erlaubte Dienstarten“ eintragen]");
            var c = Ui.Haken(t, ok);
            c.IsEnabled = ok;
            c.Margin = new Thickness(0, 3, 24, 3);
            liste.Children.Add(c);
            _haken[e.Text("id")] = c;
        }
        var oben = new StackPanel();
        oben.Children.Add(Ui.Karte(liste, "Diese Mitarbeiter dürfen eingeteilt werden"));
        var opt = new DockPanel();
        _rechnen = Ui.Knopf("Vorschlag berechnen", async (_, _) => await RechnenAsync(), primaer: true);
        _rechnen.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(_rechnen, Dock.Right);
        opt.Children.Add(_rechnen);
        _frei.VerticalAlignment = VerticalAlignment.Center;
        opt.Children.Add(_frei);
        oben.Children.Add(opt);
        _ergebnis.Margin = new Thickness(0, 10, 0, 4);
        oben.Children.Add(_ergebnis);
        DockPanel.SetDock(oben, Dock.Top);
        Koerper.Children.Add(oben);
        DockPanel.SetDock(_rest, Dock.Bottom);
        Koerper.Children.Add(_rest);
        _tabelle.SelectionMode = DataGridSelectionMode.Extended;
        _tabelle.Height = klein ? 170 : 280;
        _tabelle.ItemsSource = _zeilen;
        Koerper.Children.Add(_tabelle);

        LinksKnopf("Markierte entfernen", (_, _) =>
        {
            foreach (var z in _tabelle.SelectedItems.Cast<Zeile>().ToList()) _zeilen.Remove(z);
        });
        _uebernehmen = RechtsKnopf("Übernehmen", (_, _) => Uebernehmen(), primaer: true);
        _uebernehmen.IsEnabled = false;
        RechtsKnopf("Schließen", (_, _) => Close()).IsCancel = true;
    }

    private async Task RechnenAsync()
    {
        var ids = _haken.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToHashSet();
        if (ids.Count == 0) return;
        _ergebnis.Text = "Rechne …";
        _rechnen.IsEnabled = _uebernehmen.IsEnabled = false;
        Cursor = Cursors.Wait;
        // auf einer Kopie rechnen: Der Abgleich darf den Plan währenddessen ersetzen
        var L = S.Logik;
        var kopie = new Planlogik(S.Plan.Kopie(), L.Feiertage, L.Ruhezeit);
        AssistentErgebnis r;
        try
        {
            r = await Task.Run(() => kopie.Assistent(_y, _m, ids));
        }
        catch (Exception ex)
        {
            // die Rechenbibliothek (OR-Tools) braucht die Visual-C++-Laufzeit, die nicht auf jedem PC installiert ist
            var laufzeitFehlt = ex is DllNotFoundException || ex.GetBaseException() is DllNotFoundException;
            Ui.Fehler(this, "Planungsassistent", laufzeitFehlt
                ? "Auf diesem PC fehlt die kostenlose „Microsoft Visual C++ Redistributable (x64)“.\n\nBitte von Microsoft laden und " +
                  "installieren, danach das Programm neu starten:\nhttps://aka.ms/vs/17/release/vc_redist.x64.exe"
                : $"Berechnung fehlgeschlagen: {ex.Message}");
            _ergebnis.Text = "";
            return;
        }
        finally
        {
            Cursor = null;
            _rechnen.IsEnabled = true;
        }
        _ids = ids;
        _zeilen.Clear();
        var nachher = new Planlogik(r.Danach, L.Feiertage, L.Ruhezeit);
        var leute = S.Plan.Wurzel.Liste("employees").Objekte().ToDictionary(e => e.Text("id"));
        foreach (var v in r.Vorschlaege)
        {
            var e = leute[v.Eid];
            var h = nachher.MonatsStunden(v.Eid, _y, _m);
            var (mn, mx) = Planlogik.Stundengrenzen(e);
            if (e.Wahr("azubi")) mn = kopie.AzubiZiel(e, _y, _m);
            var teile = new List<string>();
            if (mn is { } a) teile.Add(e.Wahr("azubi") ? $"Ziel {Regeln.StdText(a)}" : $"min {Regeln.StdText(a)}");
            if (mx is { } b) teile.Add($"max {Regeln.StdText(b)}");
            var lim = string.Join(" / ", teile);
            var datum = new DateOnly(_y, _m, v.Tag);
            _zeilen.Add(new Zeile(v, $"{Ui.Wt[Ui.Wochentag(datum)]} {Ui.TagMonat(datum)}", e.Text("name"), v.Neu,
                v.Beifahrer ? "Beifahrer" : "Fahrer/Dienst", $"{Regeln.StdText(h)} h" + (lim.Length > 0 ? $" ({lim})" : "")));
        }
        var (vor, nach) = (r.LueckenVorher.Count, r.LueckenNachher.Count);
        var n = r.Vorschlaege.Count;
        _ergebnis.Text = !r.Ok ? "Keine Lösung gefunden."
            : n == 0 ? (vor > 0 ? $"Keine Änderung möglich – {vor} Lücke(n)." : "Keine Lücken – nichts zu tun.")
            : $"{n} {(n == 1 ? "Dienst" : "Dienste")} vorgeschlagen · Lücken: {vor} → {nach}";
        _rest.Text = r.LueckenNachher.Count > 0
            ? "Bleiben offen (bitte von Hand lösen, z. B. Rechtsklick → „Wer kann einspringen?“):\n" +
              string.Join("\n", r.LueckenNachher.Select(g => $"  {Ui.Wt[Ui.Wochentag(g.Datum)]} {Ui.TagMonat(g.Datum)}  {g.Text}"))
            : n > 0 ? "Danach sind alle Lücken geschlossen." : "";
        _uebernehmen.IsEnabled = r.Ok;
    }

    private void Uebernehmen()
    {
        if (Ui.Gesperrt(this)) return;
        var key = Plandaten.MonatsSchluessel(_y, _m);
        var behalten = _zeilen.ToList();
        var vorher = S.Plan.Plaene[key]?.DeepClone().AsObject();
        foreach (var z in behalten) S.Plan.Setzen(key, z.V.Eid, z.V.Tag, z.V.Neu);
        var weg = ArbeitszeitMeldung.Pruefen(this, vorher, _y, _m);
        var L = S.Logik;
        var nFrei = _frei.IsChecked == true ? L.FreieTageEintragen(_y, _m, _ids) : 0;
        Close();
        _seite.Gespeichert();
        var luecken = S.Logik.Luecken(_y, _m);
        Ui.Info(_seite, "Planungsassistent", $"{behalten.Count - weg.Count} Dienste eingetragen."
                                             + (nFrei > 0 ? $"\n{nFrei} leere Tage als frei (f) markiert." : "")
                                             + $"\n\nVerbleibende Besetzungslücken: {luecken.Count}" + ArbeitszeitMeldung.Text(weg));
    }
}
