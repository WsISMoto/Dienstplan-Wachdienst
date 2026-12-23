using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DienstplanWachdienst.App.Seiten;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Automatik – Rhythmus auf Monat anwenden.</summary>
public sealed class AutomatikDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;

    public AutomatikDialog(DienstplanSeite seite, int y, int m) : base(seite, "Automatik – Rhythmus auf Monat anwenden", 620)
    {
        Titelzeile($"Automatik für {Ui.MonatText(y, m)}", "Bei diesen Mitarbeitern den hinterlegten Rhythmus eintragen:");
        var leute = S.Plan.Wurzel.Liste("employees").Objekte().ToList();
        var liste = new StackPanel();
        var haken = new Dictionary<string, CheckBox>();
        foreach (var e in leute)
        {
            var hat = e.Wahr("rhythm") && e.Wahr("rhythm_start");
            var weg = !Planlogik.ImMonat(e, y, m);
            hat = hat && !weg;
            var c = Ui.Haken($"{e.Text("name")}   [{(weg ? "ausgeschieden" : hat ? e.Text("rhythm") : "kein Rhythmus hinterlegt")}]", hat);
            c.IsEnabled = hat;
            liste.Children.Add(c);
            haken[e.Text("id")] = c;
        }
        var ueber = Ui.Haken("Bereits eingetragene Dienste überschreiben");
        var frei = Ui.Haken("Nicht besetzbare Tage als frei (f) eintragen (sonst kann der Assistent sie noch füllen)");
        var p = new StackPanel();
        p.Children.Add(Ui.Karte(new ScrollViewer { Content = liste, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "Mitarbeiter"));
        p.Children.Add(ueber);
        p.Children.Add(frei);
        Koerper.Children.Add(p);

        RechtsKnopf("Anwenden", (_, _) =>
        {
            var ids = leute.Where(e => haken[e.Text("id")].IsChecked == true).Select(e => e.Text("id")).ToHashSet();
            var L = S.Logik;
            var vorher = S.Plan.Plaene[Plandaten.MonatsSchluessel(y, m)]?.DeepClone().AsObject();
            RhythmusErgebnis r;
            try
            {
                r = L.RhythmenAnwenden(y, m, ids, ueber.IsChecked == true);
            }
            catch (Exception ex) when (ex is PlanFehler or FormatException or ArgumentException)
            {
                Ui.Fehler(this, "Automatik", $"Rhythmus nicht lesbar: {ex.Message}");
                return;
            }
            var bericht = new List<string>(r.Bericht);
            var weg = ArbeitszeitMeldung.Pruefen(this, vorher, y, m);
            if (frei.IsChecked == true)
            {
                var k = L.FreieTageEintragen(y, m, ids);
                if (k > 0) bericht.Add($"{k} nicht besetzbare Tage als frei (f) eingetragen.");
            }
            Close();
            seite.Gespeichert();
            var viol = L.Ruheverstoesse(y, m, ids);
            var rest = "";
            if (viol.Count > 0)
                rest = $"\n\nAchtung: {viol.Count}× Ruhezeit unter {Ui.RuheH} Std. (rot markiert), z. B.:\n" +
                       string.Join("\n", viol.Take(3).Select(Planlogik.RuheZeile));
            var hi = L.Stundenprobleme(y, m, ids);
            if (hi.Count > 0) rest += "\n\nStunden:\n" + string.Join("\n", hi.Take(6).Select(Planlogik.StundenZeile));
            var luecken = L.Luecken(y, m);
            var lt = luecken.Count > 0 ? $"\n\nBesetzungslücken im Monat: {luecken.Count} (Knopf „Besetzung prüfen“)" : "";
            Ui.Info(seite, "Automatik", $"{r.Gesetzt} Einträge gesetzt.\n\n" + string.Join("\n", bericht)
                                        + (bericht.Count > 8 ? Ui.WarnText(r.Warnungen) : "") + rest + lt + ArbeitszeitMeldung.Text(weg));
        }, primaer: true);
        RechtsKnopf("Abbrechen", (_, _) => Close()).IsCancel = true;
    }
}

/// <summary>Abweichende Dienstzeiten eines Monats.</summary>
public sealed class MonatszeitenDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;

    public MonatszeitenDialog(DienstplanSeite seite, int y, int m) : base(seite, $"Dienstzeiten {Ui.MonatText(y, m)}", 760)
    {
        Titelzeile($"Dienstzeiten {Ui.MonatText(y, m)}",
            "Abweichungen gelten nur für diesen Monat. Die Vorlage (Seite „Dienstarten“) und andere Monate bleiben " +
            "unverändert. Rot = weicht von der Vorlage ab.");
        var key = Plandaten.MonatsSchluessel(y, m);
        var aktuell = S.Logik.Dienstarten(key);
        var mitZeit = S.Plan.Wurzel.Liste("shifts").Objekte().Where(s => s.Wahr("start") || s.Wahr("end")).ToList();
        var felder = new Dictionary<string, (TextBox A, TextBox B, JsonObject S)>();
        var g = new Grid();
        var bloecke = (mitZeit.Count + 10) / 11;
        for (var b = 0; b < Math.Max(1, bloecke); b++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        }
        for (var i = 0; i < Math.Min(11, mitZeit.Count); i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < mitZeit.Count; i++)
        {
            var s = mitZeit[i];
            var (spalte, zeile) = (i / 11 * 3, i % 11);
            var c = aktuell[s.Text("code")];
            var anders = (c.Text("start"), c.Text("end")) != (s.Text("start"), s.Text("end"));
            var l = Ui.Text($"{s.Text("code")}  {c.Text("name")}");
            if (anders) l.SetResourceReference(TextBlock.ForegroundProperty, "Dw.Alarm");
            l.Margin = new Thickness(0, 0, 8, 0);
            l.VerticalAlignment = VerticalAlignment.Center;
            var a = new TextBox { Text = c.Text("start"), Margin = new Thickness(2) };
            var e = new TextBox { Text = c.Text("end"), Margin = new Thickness(2, 2, 16, 2) };
            foreach (var (el, k) in new (UIElement, int)[] { (l, 0), (a, 1), (e, 2) })
            {
                Grid.SetRow(el, zeile);
                Grid.SetColumn(el, spalte + k);
                g.Children.Add(el);
            }
            felder[s.Text("code")] = (a, e, s);
        }
        Koerper.Children.Add(g);
        LinksKnopf("Alle auf Vorlage", (_, _) =>
        {
            foreach (var (a, e, s) in felder.Values)
            {
                a.Text = s.Text("start");
                e.Text = s.Text("end");
            }
        });
        RechtsKnopf("Speichern", (_, _) =>
        {
            var fehler = Stammdaten.MonatszeitenSetzen(S.Plan, key,
                felder.ToDictionary(kv => kv.Key, kv => (kv.Value.A.Text, kv.Value.B.Text)));
            if (fehler is not null)
            {
                Ui.Fehler(this, "Zeiten", fehler);
                return;
            }
            Close();
            seite.Gespeichert();
        }, primaer: true);
        RechtsKnopf("Abbrechen", (_, _) => Close()).IsCancel = true;
    }
}

/// <summary>Wer kann einspringen?</summary>
public sealed class EinspringerDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;

    public sealed record Zeile(string Mitarbeiter, string AmTag, string Ruhezeit, string Stunden, string Hinweis, bool Schlecht, Einspringer E);

    private readonly DienstplanSeite _seite;
    private readonly DateOnly _datum;
    private readonly ComboBox _art;
    private readonly DataGrid _tabelle;
    private readonly Dictionary<string, string> _labels;

    public static EinspringerDialog? Erstellen(DienstplanSeite seite, DateOnly datum, string? eid)
    {
        var L = S.Logik;
        var key = Plandaten.MonatsSchluessel(datum.Year, datum.Month);
        var dienste = L.Dienstarten(key);
        var mitZeit = dienste.Where(kv => kv.Value.Wahr("start")).Select(kv => kv.Key).ToList();
        if (mitZeit.Count == 0) return null;
        var cov = L.Besetzung(datum.Year, datum.Month);
        var vortag = L.VortagesBesetzung(datum.Year, datum.Month);
        var offen = mitZeit.Where(c => cov.ContainsKey(c) && Regeln.IstZahl(dienste[c].Text("soll"))
                                       && L.Unterbesetzt(dienste, cov, c, datum.Day - 1, datum, vortag)).ToList();
        var cur = eid is null ? "" : S.Plan.Eintrag(key, eid, datum.Day);
        var noetig = mitZeit.Where(c => L.Benoetigt(dienste[c], datum)).ToList();
        var start = offen.Count > 0 ? offen[0] : mitZeit.Contains(cur) ? cur : (noetig.Count > 0 ? noetig : mitZeit)[0];
        return new EinspringerDialog(seite, datum, dienste, mitZeit, offen, start);
    }

    private EinspringerDialog(DienstplanSeite seite, DateOnly datum, Dictionary<string, JsonObject> dienste,
        List<string> mitZeit, List<string> offen, string start) : base(seite, $"Wer kann einspringen? – {Ui.Datum(datum)}", 860)
    {
        _seite = seite;
        _datum = datum;
        Titelzeile($"Wer kann einspringen? – {Ui.WtLang[Ui.Wochentag(datum)]}, {Ui.Datum(datum)}",
            offen.Count > 0 ? "Offen an diesem Tag: " + string.Join(", ", offen) : "An diesem Tag ist keine Dienstart unter Soll.");
        _labels = mitZeit.ToDictionary(c => $"{c} – {dienste[c].Text("name")} ({dienste[c].Text("start")}–{dienste[c].Text("end")})", c => c);
        var leiste = new StackPanel { Orientation = Orientation.Horizontal };
        var l = Ui.Text("Dienstart:");
        l.VerticalAlignment = VerticalAlignment.Center;
        l.Margin = new Thickness(0, 0, 8, 8);
        leiste.Children.Add(l);
        _art = Ui.Auswahl(_labels.Keys, 320);
        _art.SelectedItem = _labels.First(kv => kv.Value == start).Key;
        _art.SelectionChanged += (_, _) => Fuellen();
        leiste.Children.Add(_art);
        DockPanel.SetDock(leiste, Dock.Top);
        Koerper.Children.Add(leiste);
        _tabelle = Ui.Tabelle(("Mitarbeiter", "Mitarbeiter", 170), ("Am Tag", "AmTag", 70), ("Ruhezeit", "Ruhezeit", 120),
            ("Stunden danach", "Stunden", 150), ("Hinweis", "Hinweis", 0));
        _tabelle.Height = 340;
        _tabelle.LoadingRow += (_, e) =>
        {
            if (((Zeile)e.Row.Item).Schlecht) e.Row.SetResourceReference(Control.ForegroundProperty, "Dw.TextGedimmt");
            else e.Row.ClearValue(Control.ForegroundProperty);
        };
        _tabelle.MouseDoubleClick += (_, _) => Eintragen();
        Koerper.Children.Add(_tabelle);
        RechtsKnopf("Eintragen", (_, _) => Eintragen(), primaer: true);
        RechtsKnopf("Schließen", (_, _) => Close()).IsCancel = true;
        Fuellen();
    }

    private string Code => _labels[(string)_art.SelectedItem];

    private void Fuellen()
    {
        var zeilen = new List<Zeile>();
        var az = S.Arbeitszeit;
        foreach (var r in S.Logik.Einspringer(_datum, Code))
        {
            var zuLang = !r.Belegt && az.Pruefen(r.Mitarbeiter.Text("id"), _datum, Code) is not null;
            var ruhe = r.Belegt ? "–" : r.Ruhe.Count > 0 ? "nur " + Regeln.StdText(Math.Max(0, r.Ruhe.Min(x => x.H))) + " Std." : "ok";
            var std = $"{Regeln.StdText(r.Danach)} h" + (r.Max is { } mx ? $" / max {Regeln.StdText(mx)}" : "");
            var schlecht = r.Belegt || r.Ruhe.Count > 0 || r.Beifahrer || r.AusserRhythmus || zuLang || r.Hinweise.Any(n => n.StartsWith("über"));
            zeilen.Add(new Zeile(r.Mitarbeiter.Text("name"), r.Aktuell.Length > 0 ? r.Aktuell : "–", ruhe, std,
                string.Join(", ", zuLang ? r.Hinweise.Prepend("Arbeitszeit überschritten") : r.Hinweise), schlecht, r));
        }
        _tabelle.ItemsSource = zeilen;
        if (zeilen.Count > 0) _tabelle.SelectedIndex = 0;
    }

    private void Eintragen()
    {
        if (_tabelle.SelectedItem is not Zeile z || Ui.Gesperrt(this)) return;
        var r = z.E;
        if (r.Belegt)
        {
            Ui.Info(this, "Einspringen", $"{z.Mitarbeiter} hat an dem Tag schon {r.Aktuell}.");
            return;
        }
        var probleme = r.Ruhe.Select(Planlogik.RuheZeile)
            .Concat(r.Hinweise.Where(n => n.StartsWith("über") || n.Contains("am Stück") || n.Contains("Rhythmus") || n.Contains("Beifahrer")))
            .ToList();
        if (probleme.Count > 0 && !Ui.Frage(this, "Einspringen", string.Join("\n", probleme) + "\n\nTrotzdem eintragen?", warnung: true))
            return;
        var key = Plandaten.MonatsSchluessel(_datum.Year, _datum.Month);
        var vorher = S.Plan.Plaene[key]?.DeepClone().AsObject();
        S.Plan.Setzen(key, r.Mitarbeiter.Text("id"), _datum.Day, Code);
        if (ArbeitszeitMeldung.Pruefen(this, vorher, _datum.Year, _datum.Month).Count > 0) return;
        _seite.Gespeichert();
        Fuellen();
    }
}

/// <summary>Rückfrage zu Diensten über der Arbeitszeitgrenze (ArbZG/Tarif): Die Planung entscheidet, das Ergebnis wird vermerkt.</summary>
public static class ArbeitszeitMeldung
{
    private static PlanSitzung S => App.Sitzung;

    /// <summary>
    /// Nach dem Ändern eines Monats, vor dem Speichern aufrufen. Dienste über der Grenze kommen nur nach Rückfrage in den Plan
    /// und bekommen dann einen Vermerk. Zurück kommen die Dienste, die nicht eingetragen wurden.
    /// </summary>
    public static IReadOnlyList<Arbeitszeitsperre> Pruefen(DependencyObject besitzer, JsonObject? vorher, int jahr, int monat)
    {
        var ueber = S.Arbeitszeit.Durchsetzen(vorher, jahr, monat);
        if (ueber.Count == 0) return ueber;
        var was = ueber.Count == 1 ? "Dieser Dienst überschreitet" : $"{ueber.Count} Dienste überschreiten";
        if (!Ui.Frage(besitzer, "Arbeitszeit", $"{was} die Arbeitszeitgrenze:\n\n{Liste(ueber)}\n\n" +
                "Trotzdem eintragen? Die Verantwortung liegt bei der Planung, die Entscheidung wird im Plan vermerkt.\n" +
                "Nein = diese Dienste bleiben draußen.", warnung: true))
        {
            Anfragen(besitzer, ueber);
            return ueber;
        }
        Arbeitszeit.TrotzdemEintragen(S.Plan, ueber, S.Lokal.Bearbeiter);
        return [];
    }

    /// <summary>Mit Portal-Verbindung: Mitarbeiter fragen, ob sie dem Dienst über dem Schnitt zustimmen (nie bei über 10 Stunden am Tag).</summary>
    private static async void Anfragen(DependencyObject besitzer, IReadOnlyList<Arbeitszeitsperre> weg)
    {
        var neu = weg.Where(w => !w.Problem.Tag && S.ArbeitszeitAntwort(w.Problem.Eid, w.Datum, w.Code) == "").ToList();
        if (!S.PortalAn || neu.Count == 0 ||
            !Ui.Frage(besitzer, "Arbeitszeit", $"Stattdessen die Zustimmung über das Portal anfragen ({neu.Count} Dienst(e))?\n\n" +
                "Achtung: Auch mit Zustimmung kann der zu hohe Schnitt ein Verstoß bleiben.")) return;
        await Ui.PortalAnfrageAsync(besitzer, "Nach einem Ja den Dienst noch einmal eintragen.", async () =>
        {
            foreach (var w in neu) await S.ArbeitszeitAnfragenAsync(w.Problem.Eid, w.Datum, w.Code, w.Problem.OhneName);
        });
    }

    /// <summary>Kurzer Absatz für die Berichte von Automatik, Assistent, Vormonat und Import; "" = nichts ausgelassen.</summary>
    public static string Text(IReadOnlyList<Arbeitszeitsperre> weg) =>
        weg.Count == 0 ? "" : $"\n\nWegen der Arbeitszeit nicht eingetragen ({weg.Count}):\n" + Liste(weg);

    private static string Antwort(Arbeitszeitsperre w) => S.ArbeitszeitAntwort(w.Problem.Eid, w.Datum, w.Code) switch
    {
        "offen" => " (Zustimmung angefragt)", "nein" => " (Mitarbeiter hat abgelehnt)", _ => "",
    };

    private static string Liste(IReadOnlyList<Arbeitszeitsperre> l) =>
        string.Join("\n", l.Take(8).Select(w => $"  {Ui.TagMonat(w.Datum)} {w.Code} – {w.Problem.Text}{Antwort(w)}"))
        + (l.Count > 8 ? $"\n  … und {l.Count - 8} weitere" : "");
}

/// <summary>Wer ist unterwegs?</summary>
public sealed class TagesDialog : DialogFenster
{
    private static PlanSitzung S => App.Sitzung;
    private readonly TextBox _datum = new() { Width = 110, Margin = new Thickness(0, 0, 8, 8), Text = Ui.Datum(DateOnly.FromDateTime(DateTime.Today)) };
    private readonly TextBox _text = new()
    {
        IsReadOnly = true, Height = 440, FontFamily = new FontFamily("Consolas"), FontSize = 13,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0),
    };

    public TagesDialog(DependencyObject besitzer) : base(besitzer, "Wer ist unterwegs?", 640)
    {
        Titelzeile("Wer ist unterwegs?");
        var leiste = new WrapPanel();
        leiste.Children.Add(Ui.Knopf("", (_, _) => Schritt(-1), tipp: "Vortag", symbol: "links"));
        leiste.Children.Add(_datum);
        leiste.Children.Add(Ui.Knopf("", (_, _) => Schritt(1), tipp: "Folgetag", symbol: "rechts"));
        leiste.Children.Add(Ui.Knopf("Heute", (_, _) =>
        {
            _datum.Text = Ui.Datum(DateOnly.FromDateTime(DateTime.Today));
            Zeigen();
        }));
        leiste.Children.Add(Ui.Knopf("Anzeigen", (_, _) => Zeigen(), primaer: true));
        DockPanel.SetDock(leiste, Dock.Top);
        Koerper.Children.Add(leiste);
        Koerper.Children.Add(_text);
        _datum.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Return) Zeigen();
        };
        RechtsKnopf("Schließen", (_, _) => Close()).IsCancel = true;
        Zeigen();
    }

    private void Schritt(int n)
    {
        try
        {
            _datum.Text = Ui.Datum(Regeln.DatumLesen(_datum.Text).AddDays(n));
        }
        catch (PlanFehler)
        {
            _datum.Text = Ui.Datum(DateOnly.FromDateTime(DateTime.Today));
        }
        Zeigen();
    }

    private void Zeigen()
    {
        DateOnly d;
        try
        {
            d = Regeln.DatumLesen(_datum.Text);
        }
        catch (PlanFehler)
        {
            return;
        }
        var L = S.Logik;
        var t = L.ImDienst(d);
        var ft = L.Feiertage.Name(d);
        var z = new List<string> { $"{Ui.WtLang[Ui.Wochentag(d)]}, {Ui.Datum(d)}" + (ft is not null ? $"  –  Feiertag: {ft}" : ""), "" };
        var gc = L.GruppenBesetzung(d.Year, d.Month);
        var gruppen = ((S.Plan.Wurzel["group_rules"] as JsonArray)?.Objekte() ?? []).Select(r => r.Text("gruppe")).Distinct().ToList();
        if (gruppen.Count > 0)
        {
            z.Add("Fahrer je Gruppe: " + string.Join("   ", gruppen.Select(g => $"{g}: {(gc.TryGetValue(g, out var v) ? v[d.Day - 1] : 0)}")));
            z.Add("");
        }
        z.Add("Im Dienst (Beginn an diesem Tag):");
        z.AddRange(t.Heute.Count > 0
            ? t.Heute.Select(h => $"  {h.Dienst.Text("start")}–{h.Dienst.Text("end")}   {h.Code,-4} {h.Name}")
            : ["  –"]);
        z.AddRange(["", "Noch unterwegs vom Vortag (Nachtdienst):"]);
        z.AddRange(t.VomVortag.Count > 0 ? t.VomVortag.Select(v => $"  bis {v.Dienst.Text("end")}   {v.Code,-4} {v.Name}") : ["  –"]);
        if (t.Abwesend.Count > 0)
        {
            z.AddRange(["", "Abwesend:"]);
            z.AddRange(t.Abwesend.Select(a => $"  {a.Name}: {(a.Bezeichnung.Length > 0 ? a.Bezeichnung : a.Code)}"));
        }
        _text.Text = string.Join("\n", z);
    }
}
