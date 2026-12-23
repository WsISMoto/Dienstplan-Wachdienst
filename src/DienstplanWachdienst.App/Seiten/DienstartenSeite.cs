using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>Reiter „Dienstarten“ mit Gruppenregeln (build_shift_tab, shift_*, rule_*).</summary>
public sealed class DienstartenSeite : UserControl, IPlanAnzeige
{
    public sealed record Zeile(string Code, string Name, string Start, string Ende, string Farbe, string Soll, string Tage,
        string Gruppe, string Abdeckung, string Entlastet, string Fs);

    public sealed record RegelZeile(int Index, string Gruppe, string Soll, string Tage);

    private const string Hinweise =
        "Zeiten im Format HH:MM (leer lassen bei Frei/Urlaub). Nachtdienste über Mitternacht werden automatisch richtig " +
        "gerechnet. Kürzel ohne Komma und Leerzeichen. Das hier ist die Vorlage – abweichende Zeiten für einen einzelnen " +
        "Monat stellst du im Dienstplan unter „Zeiten dieses Monats“ ein; dort bleiben sie für alte Monate erhalten. " +
        "Soll-Kontrolle: Soll = Mindestanzahl, „Besetzen an“ = Wochentage, an denen die Dienstart gebraucht wird (z. B. " +
        "Sa-So für reine Wochenend-Dienste). Ein Feiertag zählt wie Samstag/Sonntag („Ft“ = nur Feiertag, „!Ft“ = nie an " +
        "Feiertagen, z. B. „Sa, !Ft“). Die Automatik trägt die Schicht nur an diesen Tagen ein und nie mehr Personen " +
        "als das Soll. Gruppe: Dienste mit gleichem Gruppennamen (z. B. S für S1 und S2) gehören zusammen – ist S1 " +
        "besetzt, trägt die Automatik kein S2 ein (und umgekehrt). Von Hand sind beide möglich. Abgedeckt durch: Steht bei " +
        "T2 „S1“, muss T2 nur besetzt sein, wenn S1 fehlt. Läuft die abdeckende Schicht über Nacht in die andere hinein, " +
        "zählt sie vom Vortag: Ein Dienst von 05:00 bis 06:00 mit „N1“ ist abgedeckt, wenn am Vortag N1 (22:00–06:00) " +
        "eingetragen ist. Entlastet: Steht bei T2 „T1, S1“, darf einer dieser beiden Dienste fehlen, wenn T2 besetzt ist.";

    private readonly HauptFenster _f;
    private readonly DataGrid _tabelle = Ui.Tabelle(("Kürzel", "Code", 70), ("Bezeichnung", "Name", 0), ("Beginn", "Start", 70),
        ("Ende", "Ende", 70), ("Farbe", "Farbe", 90), ("Soll", "Soll", 50), ("Besetzen an", "Tage", 120), ("Gruppe", "Gruppe", 70),
        ("Abgedeckt durch", "Abdeckung", 130), ("Entlastet", "Entlastet", 90), ("Führerschein", "Fs", 100));
    private readonly DataGrid _regeln = Ui.Tabelle(("Gruppe", "Gruppe", 90), ("Mindestens", "Soll", 100), ("An Tagen", "Tage", 0));

    private static PlanSitzung S => App.Sitzung;
    private static IEnumerable<JsonObject> Schichten => S.Plan.Wurzel.Liste("shifts").Objekte();

    public DienstartenSeite(HauptFenster f)
    {
        _f = f;
        var leiste = new WrapPanel();
        leiste.Children.Add(Ui.Knopf("＋ Neue Dienstart", (_, _) => Neu(), primaer: true));
        leiste.Children.Add(Ui.Knopf("Bearbeiten …", (_, _) => Bearbeiten()));
        leiste.Children.Add(Ui.Knopf("Löschen", (_, _) => Loeschen()));
        leiste.Children.Add(Ui.Knopf("▲ Nach oben", (_, _) => Verschieben(-1)));
        leiste.Children.Add(Ui.Knopf("▼ Nach unten", (_, _) => Verschieben(1)));
        _tabelle.MouseDoubleClick += (_, _) => Bearbeiten();
        _tabelle.LoadingRow += (_, e) =>
        {
            var z = (Zeile)e.Row.Item;
            if (Rasterfarben.Dienstfarbe(z.Farbe) is { } b && !z.Farbe.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase))
            {
                e.Row.Background = b;
                e.Row.Foreground = Rasterfarben.DienstText;
            }
            else
            {
                e.Row.ClearValue(BackgroundProperty);
                e.Row.ClearValue(ForegroundProperty);
            }
        };

        // unten: Gruppenregeln und Hinweise
        var regelBox = new DockPanel();
        var rh = Ui.Text("Mindestens so viele Personen aus der Gruppe pro Tag\n(z. B. drei Fahrer unterwegs: V, S und N, Mo-Fr, je 1)",
            12, gedimmt: true);
        rh.Margin = new Thickness(0, 0, 0, 6);
        var rleiste = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        rleiste.Children.Add(Ui.Knopf("＋ Regel", (_, _) => RegelNeu()));
        rleiste.Children.Add(Ui.Knopf("Bearbeiten …", (_, _) => RegelBearbeiten()));
        rleiste.Children.Add(Ui.Knopf("Löschen", (_, _) => RegelLoeschen()));
        DockPanel.SetDock(rh, Dock.Top);
        DockPanel.SetDock(rleiste, Dock.Bottom);
        regelBox.Children.Add(rh);
        regelBox.Children.Add(rleiste);
        _regeln.Height = 130;
        _regeln.Width = 360;
        _regeln.MouseDoubleClick += (_, _) => RegelBearbeiten();
        regelBox.Children.Add(_regeln);
        var unten = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        unten.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        unten.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var k1 = Ui.Karte(regelBox, "Gruppenregeln");
        var k2 = Ui.Karte(new ScrollViewer
        {
            Content = Ui.Text(Hinweise, 12, gedimmt: true), MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, "Hinweise");
        k2.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetColumn(k2, 1);
        unten.Children.Add(k1);
        unten.Children.Add(k2);

        var p = new DockPanel();
        foreach (var (e, d) in new (UIElement, Dock)[] { (Ui.Ueberschrift("Dienstarten"), Dock.Top), (leiste, Dock.Top), (unten, Dock.Bottom) })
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
        var gewaehlt = (_tabelle.SelectedItem as Zeile)?.Code;
        var zeilen = Schichten.Select(s => new Zeile(s.Text("code"), s.Text("name"), s.Text("start"), s.Text("end"), s.Text("color"),
            s.Text("soll"), s.Text("tage"), s.Text("gruppe"), s.Text("abdeckung"), s.Text("entlastet"), s.Wahr("fs") ? "nötig" : "")).ToList();
        _tabelle.ItemsSource = zeilen;
        _tabelle.SelectedItem = zeilen.FirstOrDefault(z => z.Code == gewaehlt);
        var rg = (_regeln.SelectedItem as RegelZeile)?.Index;
        var regeln = ((S.Plan.Wurzel["group_rules"] as JsonArray) ?? []).Select((r, i) => (r as JsonObject) is { } o
            ? new RegelZeile(i, o.Text("gruppe"), o.Text("soll"), o.Text("tage")) : null).OfType<RegelZeile>().ToList();
        _regeln.ItemsSource = regeln;
        _regeln.SelectedItem = regeln.FirstOrDefault(r => r.Index == rg);
    }

    private void Gespeichert()
    {
        _f.PlanGespeichert();
        Neuzeichnen();
    }

    private JsonObject? Gewaehlt() =>
        _tabelle.SelectedItem is Zeile z ? Schichten.FirstOrDefault(s => s.Text("code") == z.Code) : null;

    private void Neu()
    {
        if (Ui.Gesperrt(this)) return;
        var r = FormularDialog.Zeigen(this, "Neue Dienstart", Stammdaten.DienstartFelder,
            new Dictionary<string, string> { ["color"] = "#FFFFFF" }, pruefen: x => Stammdaten.DienstartFehler(S.Plan, x));
        if (r is null) return;
        Stammdaten.DienstartAnlegen(S.Plan, r);
        Gespeichert();
    }

    private void Bearbeiten()
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } s) return;
        var alt = s.Text("code");
        var r = FormularDialog.Zeigen(this, "Dienstart bearbeiten", Stammdaten.DienstartFelder,
            Stammdaten.Werte(s, Stammdaten.DienstartFelder), pruefen: x => Stammdaten.DienstartFehler(S.Plan, x, alt));
        if (r is null) return;
        Stammdaten.DienstartAendern(S.Plan, s, r);
        Gespeichert();
    }

    private void Loeschen()
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } s) return;
        var code = s.Text("code");
        if (Stammdaten.DienstartVerwendet(S.Plan, code)
            && !Ui.Frage(this, "Löschen", "Diese Dienstart wird noch in Plänen/Rhythmen verwendet. Trotzdem löschen?"))
            return;
        Stammdaten.DienstartLoeschen(S.Plan, code);
        Gespeichert();
    }

    private void Verschieben(int richtung)
    {
        if (Ui.Gesperrt(this) || Gewaehlt() is not { } s) return;
        if (Stammdaten.DienstartVerschieben(S.Plan, s.Text("code"), richtung)) Gespeichert();
    }

    // ----------------------------------------------------------------- Gruppenregeln
    private string? RegelPruefen(Dictionary<string, string> r) => Stammdaten.RegelFehler(S.Plan, r);

    private void RegelNeu()
    {
        if (Ui.Gesperrt(this)) return;
        var r = FormularDialog.Zeigen(this, "Neue Gruppenregel", Stammdaten.RegelFelder,
            new Dictionary<string, string> { ["soll"] = "1", ["tage"] = "Mo-Fr" }, pruefen: RegelPruefen);
        if (r is null) return;
        var o = new JsonObject();
        Stammdaten.Uebernehmen(o, r);
        Stammdaten.RegelListe(S.Plan).Add(o);
        Gespeichert();
    }

    private void RegelBearbeiten()
    {
        if (Ui.Gesperrt(this) || _regeln.SelectedItem is not RegelZeile z) return;
        if (Stammdaten.RegelListe(S.Plan)[z.Index] is not JsonObject regel) return;
        var r = FormularDialog.Zeigen(this, "Gruppenregel bearbeiten", Stammdaten.RegelFelder,
            Stammdaten.Werte(regel, Stammdaten.RegelFelder), pruefen: RegelPruefen);
        if (r is null) return;
        Stammdaten.Uebernehmen(regel, r);
        Gespeichert();
    }

    private void RegelLoeschen()
    {
        if (Ui.Gesperrt(this) || _regeln.SelectedItem is not RegelZeile z) return;
        if (!Ui.Frage(this, "Löschen", "Gruppenregel löschen?")) return;
        Stammdaten.RegelListe(S.Plan).RemoveAt(z.Index);
        Gespeichert();
    }
}
