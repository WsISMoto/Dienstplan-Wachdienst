using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>Reiter „Mitarbeiter“ (build_emp_tab, emp_new/edit/del/move).</summary>
public sealed class MitarbeiterSeite : UserControl, IPlanAnzeige
{
    public sealed record Zeile(string Id, string Name, string Email, string Rhythmus, string Ab, string Erlaubt, string Wunsch, string Stunden);

    private readonly HauptFenster _f;
    private readonly DataGrid _tabelle = Ui.Tabelle(("Name", "Name", 230), ("E-Mail", "Email", 230), ("Rhythmus", "Rhythmus", 170),
        ("Rhythmus ab", "Ab", 100), ("Erlaubte Dienste", "Erlaubt", 0), ("Wunschdienste", "Wunsch", 130), ("Std. min–max", "Stunden", 110));

    private static PlanSitzung S => App.Sitzung;
    private static JsonArray Liste => S.Plan.Wurzel.Liste("employees");

    public MitarbeiterSeite(HauptFenster f)
    {
        _f = f;
        var leiste = new WrapPanel();
        leiste.Children.Add(Ui.Knopf("＋ Neuer Mitarbeiter", (_, _) => Neu(), primaer: true));
        leiste.Children.Add(Ui.Knopf("Bearbeiten …", (_, _) => Bearbeiten()));
        leiste.Children.Add(Ui.Knopf("Löschen", (_, _) => Loeschen()));
        leiste.Children.Add(Ui.Knopf("Nach oben", (_, _) => Verschieben(-1)));
        leiste.Children.Add(Ui.Knopf("Nach unten", (_, _) => Verschieben(1)));
        var hinweis = Ui.Karte(Ui.Text(Stammdaten.RhythmusHinweis + " Wechselnde Arbeitsbereiche: eigene Dienstarten anlegen und " +
                                       "im Rhythmus mischen.", 12, gedimmt: true), "So funktioniert der Rhythmus");
        hinweis.Margin = new Thickness(0, 10, 0, 0);
        _tabelle.MouseDoubleClick += (_, _) => Bearbeiten();

        var p = new DockPanel();
        var titel = Ui.Ueberschrift("Mitarbeiter");
        foreach (var (e, d) in new (UIElement, Dock)[] { (titel, Dock.Top), (leiste, Dock.Top), (hinweis, Dock.Bottom) })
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
        var gewaehlt = (_tabelle.SelectedItem as Zeile)?.Id;
        var zeilen = Liste.Objekte().Select(e => new Zeile(e.Text("id"),
            e.Text("name") + (e.Wahr("azubi") ? "  (Azubi)" : "") + (e.Wahr("no_license") ? "  (Beifahrer)" : "")
            + (e.Wahr("no_rest") ? "  (ohne Ruhezeit)" : ""),
            e.Text("email"), e.Text("rhythm"), e.Text("rhythm_start"), e.Text("allowed"), e.Text("prefer"),
            e.Wahr("min_std") || e.Wahr("max_std")
                ? $"{(e.Wahr("min_std") ? e.Text("min_std") : "–")} – {(e.Wahr("max_std") ? e.Text("max_std") : "–")}" : "")).ToList();
        _tabelle.ItemsSource = zeilen;
        _tabelle.SelectedItem = zeilen.FirstOrDefault(z => z.Id == gewaehlt);
    }

    private JsonObject? Gewaehlt() =>
        _tabelle.SelectedItem is Zeile z ? Liste.Objekte().FirstOrDefault(e => e.Text("id") == z.Id) : null;

    private string? Pruefen(Dictionary<string, string> r) => Stammdaten.MitarbeiterFehler(S.Plan, r);

    private void Gespeichert()
    {
        _f.PlanGespeichert();
        Neuzeichnen();
    }

    private void Neu()
    {
        if (Ui.Gesperrt(this)) return;
        var r = FormularDialog.Zeigen(this, "Neuer Mitarbeiter", Stammdaten.MitarbeiterFelder, new Dictionary<string, string>(),
            Stammdaten.RhythmusHinweis, Pruefen);
        if (r is null) return;
        var id = Stammdaten.MitarbeiterAnlegen(S.Plan, r);
        Gespeichert();
        _tabelle.SelectedItem = ((List<Zeile>)_tabelle.ItemsSource).FirstOrDefault(z => z.Id == id);
    }

    private void Bearbeiten()
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } emp) return;
        var r = FormularDialog.Zeigen(this, "Mitarbeiter bearbeiten", Stammdaten.MitarbeiterFelder,
            Stammdaten.Werte(emp, Stammdaten.MitarbeiterFelder), Stammdaten.RhythmusHinweis, Pruefen);
        if (r is null) return;
        Stammdaten.Uebernehmen(emp, r);
        Gespeichert();
    }

    private void Loeschen()
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } emp) return;
        if (!Ui.Frage(this, "Löschen", "Mitarbeiter und alle seine Planeinträge löschen?")) return;
        Stammdaten.MitarbeiterLoeschen(S.Plan, emp.Text("id"));
        Gespeichert();
    }

    private void Verschieben(int delta)
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } emp) return;
        if (Stammdaten.MitarbeiterVerschieben(S.Plan, emp.Text("id"), delta)) Gespeichert();
    }
}
