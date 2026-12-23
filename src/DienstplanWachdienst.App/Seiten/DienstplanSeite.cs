using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DienstplanWachdienst.Common.Wpf.Steuerelemente;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>
/// Monatsplan:
/// Kennzahlen, Monatsraster mit Auswahl/Kontextmenü, Besetzung je Dienst und Gruppenregeln.
/// </summary>
public sealed class DienstplanSeite : UserControl, IPlanAnzeige
{
    private const double NameBreite = 190, TagBreite = 34, StdBreite = 58, ZeilenHoehe = 24;

    private readonly HauptFenster _f;
    private readonly Chip _kLuecken, _kRuhe, _kArbeitszeit, _kStunden, _kDienste;
    private readonly WrapPanel _palette = new();
    private string? _pinsel;                 // gewählter Dienst („“ = leeren, null = keiner → Menü wie bisher)
    private bool _nurZellen, _zeigeBesetzung;
    private readonly TextBlock _monatText = Ui.Text("", 15, true);
    private readonly WrapPanel _legende = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Grid _raster = new() { SnapsToDevicePixels = true };
    private readonly Dictionary<(string Eid, int Tag), Border> _zellen = [];
    private List<string> _reihenfolge = [];
    private HashSet<(string Eid, int Tag)> _auswahl = [];
    private (string Eid, int Tag)? _anker;
    private bool _strg, _ziehen, _menueBeimLoslassen;
    private Rasterfarben G = Rasterfarben.Aktuell;

    private static PlanSitzung S => App.Sitzung;
    private int Jahr => _f.PlanMonat.Jahr;
    private int Monat => _f.PlanMonat.Monat;
    private string Schluessel => Plandaten.MonatsSchluessel(Jahr, Monat);

    public DienstplanSeite(HauptFenster f)
    {
        _f = f;
        Focusable = true;
        FocusVisualStyle = null;

        var kopf = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        kopf.Children.Add(Ui.Knopf("", (_, _) => MonatWechseln(-1), tipp: "Vormonat", symbol: "links"));
        _monatText.Width = 150;
        _monatText.TextAlignment = TextAlignment.Center;
        _monatText.Margin = new Thickness(0, 6, 8, 8);
        kopf.Children.Add(_monatText);
        kopf.Children.Add(Ui.Knopf("", (_, _) => MonatWechseln(1), tipp: "Nächster Monat", symbol: "rechts"));
        var heute = Ui.Knopf("Heute", (_, _) =>
        {
            var t = DateTime.Today;
            _f.PlanMonat = (t.Year, t.Month);
            Neuzeichnen();
        });
        heute.Margin = new Thickness(0, 0, 20, 8);
        kopf.Children.Add(heute);
        _kLuecken = Kennzahl(kopf, "Lücken", Rasterfarben.Rot, LueckenZeigen);
        _kRuhe = Kennzahl(kopf, "Ruhezeit", Rasterfarben.Orange, RuhezeitenZeigen);
        _kArbeitszeit = Kennzahl(kopf, "Arbeitszeit", Rasterfarben.Rot, ArbeitszeitZeigen);
        _kStunden = Kennzahl(kopf, "Stundenabweichungen", Rasterfarben.Lila, LueckenZeigen);
        _kDienste = Kennzahl(kopf, "Dienste im Monat", Rasterfarben.Gruen, () => new TagesDialog(this).ShowDialog());

        var oben = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        oben.Children.Add(Ui.Knopf("Rückgängig", (_, _) => Rueckgaengig(), tipp: "Letzte Änderung am Plan zurücknehmen (Strg+Z)"));
        oben.Children.Add(Ui.Knopf("Automatik anwenden …", (_, _) => Automatik()));
        oben.Children.Add(Ui.Knopf("Planungsassistent …", (_, _) => Assistent(), primaer: true));
        oben.Children.Add(Ui.Knopf("Mehr ▾", (s, _) => MehrMenue((Button)s), tipp: "Seltener gebrauchte Funktionen"));

        var palette = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 2), Margin = new Thickness(0, 0, 0, 6), Child = _palette };
        palette.SetResourceReference(Border.BorderBrushProperty, "Dw.Rand");
        palette.SetResourceReference(Border.BackgroundProperty, "Dw.Flaeche");

        var unten = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        unten.Children.Add(Ui.Knopf("Plan versenden …", (_, _) => VersandDialog.Zeigen(this, Jahr, Monat), primaer: true));
        unten.Children.Add(Ui.Knopf("Gesamtplan als PDF …", (_, _) => GesamtExport.Speichern(this, Jahr, Monat)));

        var scroll = new ScrollViewer
        {
            Content = _raster, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var box = new Border { BorderThickness = new Thickness(1), Child = scroll };
        box.SetResourceReference(Border.BorderBrushProperty, "Dw.Rand");
        box.SetResourceReference(Border.BackgroundProperty, "Dw.Flaeche");

        var p = new DockPanel();
        foreach (var (e, dock) in new (UIElement, Dock)[]
                 { (kopf, Dock.Top), (oben, Dock.Top), (palette, Dock.Top), (unten, Dock.Bottom), (_legende, Dock.Bottom) })
        {
            DockPanel.SetDock(e, dock);
            p.Children.Add(e);
        }
        p.Children.Add(box);
        Content = p;

        _raster.MouseLeftButtonUp += (_, _) => Loslassen();
        PreviewKeyDown += Taste;
        Neuzeichnen();
    }

    /// <summary>Kleine Kennzahl neben dem Monat (statt großer Karte); Klick öffnet die Liste dazu.</summary>
    private sealed class Chip : Border
    {
        private readonly TextBlock _wert = new() { FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 5, 0) };

        public Chip(string titel, SolidColorBrush akzent)
        {
            var t = new TextBlock { Text = titel, FontSize = 12 };
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(_wert);
            p.Children.Add(t);
            foreach (var x in new[] { _wert, t }) x.SetResourceReference(TextBlock.ForegroundProperty, "Dw.Text");
            Child = p;
            CornerRadius = new CornerRadius(14);
            Padding = new Thickness(11, 4, 11, 4);
            Margin = new Thickness(0, 0, 8, 8);
            VerticalAlignment = VerticalAlignment.Top;
            Cursor = Cursors.Hand;
            BorderThickness = new Thickness(1);
            BorderBrush = akzent;
            Background = new SolidColorBrush(akzent.Color) { Opacity = 0.16 };
        }

        public string Wert { set => _wert.Text = value; }
    }

    private static Chip Kennzahl(Panel ziel, string titel, Brush farbe, Action klick)
    {
        var k = new Chip(titel, (SolidColorBrush)farbe) { Wert = "0" };
        k.MouseLeftButtonUp += (_, _) => klick();
        ziel.Children.Add(k);
        return k;
    }

    private void MehrMenue(Button knopf)
    {
        var menue = new ContextMenu { PlacementTarget = knopf, Placement = PlacementMode.Bottom };
        menue.Items.Add(Eintrag("Vormonat fortschreiben", Vormonat));
        menue.Items.Add(Eintrag("Abwesenheit …", () => _f.SeiteZeigen(HauptFenster.Seite.Abwesenheiten)));
        menue.Items.Add(Eintrag("Zeiten dieses Monats …", Monatszeiten));
        menue.Items.Add(new Separator());
        menue.Items.Add(Eintrag("Besetzung / Stunden prüfen", LueckenZeigen));
        menue.Items.Add(Eintrag("Ruhezeiten prüfen", RuhezeitenZeigen));
        menue.Items.Add(Eintrag("Arbeitszeit prüfen", ArbeitszeitZeigen));
        menue.Items.Add(Eintrag("Wer ist unterwegs?", () => new TagesDialog(this).ShowDialog()));
        var zeigen = new MenuItem { Header = "Besetzung je Dienst unten anzeigen", IsCheckable = true, IsChecked = _zeigeBesetzung };
        zeigen.Click += (_, _) => { _zeigeBesetzung = zeigen.IsChecked; Neuzeichnen(); };
        menue.Items.Add(zeigen);
        menue.Items.Add(new Separator());
        menue.Items.Add(Eintrag("Aus Tabelle importieren …", () => ImportDialog.Zeigen(this, Jahr, Monat)));
        Action neu = async () => await _f.AktualisierenAsync();
        menue.Items.Add(Eintrag("Aktualisieren", neu));
        menue.Items.Add(new Separator());
        var leeren = Eintrag("Monat leeren", MonatLeeren);
        leeren.Foreground = G.Schlecht;
        menue.Items.Add(leeren);
        menue.IsOpen = true;
    }

    /// <summary>Dienst-Palette: gewählter Dienst gilt für alle folgenden Klicks/Ziehen im Raster.</summary>
    private void PaletteZeichnen(Dictionary<string, JsonObject> dienste)
    {
        if (_pinsel is { Length: > 0 } p && !dienste.ContainsKey(p)) _pinsel = null;
        _palette.Children.Clear();
        var t = Ui.Text("Dienst wählen, dann Felder anklicken oder ziehen:", 12, gedimmt: true);
        t.Margin = new Thickness(0, 4, 8, 0);
        _palette.Children.Add(t);
        void Knopf(string code, string text, Brush bg)
        {
            var an = _pinsel == code;
            var b = new Border
            {
                Background = bg, BorderBrush = an ? G.Auswahl : G.Linie, BorderThickness = new Thickness(an ? 3 : 1),
                Padding = new Thickness(an ? 7 : 9, an ? 2 : 4, an ? 7 : 9, an ? 2 : 4), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 12, Foreground = bg == G.Leer ? G.Text : Rasterfarben.DienstText },
                ToolTip = an ? "Nochmal klicken = Auswahl aufheben (Menü beim Klick aufs Raster)" : "Diesen Dienst auswählen",
            };
            b.MouseLeftButtonUp += (_, _) => { _pinsel = an ? null : code; PaletteZeichnen(dienste); };
            _palette.Children.Add(b);
        }
        foreach (var sh in dienste.Values)
            Knopf(sh.Text("code"), $"{sh.Text("code")}  {sh.Text("name")}", Rasterfarben.Dienstfarbe(sh.Text("color")) ?? G.Leer);
        Knopf("", "Leeren", G.Leer);
    }

    private void MonatWechseln(int delta)
    {
        var m = Monat + delta;
        _f.PlanMonat = (Jahr + (int)Math.Floor((m - 1) / 12.0), ((m - 1) % 12 + 12) % 12 + 1);
        Neuzeichnen();
    }

    // ----------------------------------------------------------------- Raster aufbauen
    public void Neuzeichnen()
    {
        G = Rasterfarben.Aktuell;
        var L = S.Logik;
        var (y, m) = (Jahr, Monat);
        var nd = DateTime.DaysInMonth(y, m);
        _monatText.Text = Ui.MonatText(y, m);
        LegendeZeichnen();

        _raster.Children.Clear();
        _raster.RowDefinitions.Clear();
        _raster.ColumnDefinitions.Clear();
        _zellen.Clear();
        _auswahl = [];
        _anker = null;
        _raster.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NameBreite) });
        for (var d = 1; d <= nd; d++) _raster.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TagBreite) });
        _raster.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(StdBreite) });

        var dienste = L.Dienstarten(Schluessel);
        PaletteZeichnen(dienste);
        var plan = L.MonatAnlegen(Schluessel);  // wie plans.setdefault(key, {})
        // Ausgeschiedene ab dem Folgemonat ausblenden (außer sie haben noch Einträge im Monat)
        var leute = S.Plan.Wurzel.Liste("employees").Objekte()
            .Where(e => Planlogik.ImMonat(e, y, m) || plan[e.Text("id")] is JsonObject { Count: > 0 }).ToList();
        _reihenfolge = [.. leute.Select(e => e.Text("id"))];

        // Kopf: Wochentag und Tag
        var r0 = Zeile();
        Zeile();
        Setzen(Kopf("Mitarbeiter", fett: true, links: true), r0, 0, zeilen: 2);
        for (var d = 1; d <= nd; d++)
        {
            var datum = new DateOnly(y, m, d);
            var bg = L.Feiertage.Ist(datum) ? G.Feiertag : Ui.Wochentag(datum) >= 5 ? G.Wochenende : G.Kopf;
            Setzen(Kopf(Ui.Wt[Ui.Wochentag(datum)], bg), r0, d);
            var tag = Kopf(d.ToString(), bg, fett: true);
            tag.Cursor = Cursors.Hand;
            var dd = d;
            tag.MouseLeftButtonDown += (_, e) => SpalteWaehlen(dd, e);
            Setzen(tag, r0 + 1, d);
        }
        Setzen(Kopf("Std.", fett: true), r0, nd + 1, zeilen: 2);

        if (_reihenfolge.Count > 0) OffenZeichnen(L, dienste, nd);

        // Mitarbeiter-Zeilen
        var az = S.Arbeitszeit;
        var zuLang = new HashSet<(string, int)>();
        foreach (var p in az.Probleme(y, m).Where(p => p.Tag)) zuLang.Add((p.Eid, p.Von.Day));
        var ruhe = new HashSet<(string, int)>();
        foreach (var v in L.Ruheverstoesse(y, m))
            foreach (var d in new[] { v.D1, v.D2 })
                if ((d.Year, d.Month) == (y, m)) ruhe.Add((v.Eid, d.Day));
        foreach (var emp in leute)
        {
            var eid = emp.Text("id");
            var r = Zeile();
            var austritt = Planlogik.Austritt(emp);
            var name = NameFeld(emp.Text("name") + (austritt is { } a && a < new DateOnly(y, m, nd) ? $" (bis {a:dd.MM.})" : ""));
            if (austritt is not null) name.ToolTip = Planlogik.AustrittText(emp);
            name.Cursor = Cursors.Hand;
            name.MouseLeftButtonDown += (_, e) => ZeileWaehlen(eid, e);
            Setzen(name, r, 0);
            var tage = plan[eid] as JsonObject;
            var erlaubt = L.ErlaubteCodes(emp);
            var antraege = S.OffeneAntraege.Where(a => a.DienstplanId == eid).ToList();
            for (var d = 1; d <= nd; d++)
            {
                var code = tage?.Text(d.ToString()) ?? "";
                var schlecht = code.Length > 0 && ((erlaubt is not null && !Planlogik.Teile(code).All(erlaubt.Contains)) || ruhe.Contains((eid, d)) || zuLang.Contains((eid, d)));
                var weg = Planlogik.Ausgeschieden(emp, new DateOnly(y, m, d));
                var zelle = Zelle(eid, d, code, schlecht || (weg && code.Length > 0), dienste, L, weg,
                    antraege.Any(a => a.Von <= new DateOnly(y, m, d) && new DateOnly(y, m, d) <= a.Bis));
                if (code.Length > 0 && S.Plan.Vermerk(eid, new DateOnly(y, m, d), code) is { } vermerk)
                {
                    ((TextBlock)zelle.Child).TextDecorations = TextDecorations.Underline;
                    zelle.ToolTip = (zelle.ToolTip is string tipp ? tipp + Environment.NewLine : "") + $"Über der Arbeitszeitgrenze eingetragen von {vermerk.Von} am {vermerk.Zeit}";
                }
                else if (code.Length > 0 && az.Zugestimmt(eid, new DateOnly(y, m, d), code))
                {
                    ((TextBlock)zelle.Child).TextDecorations = TextDecorations.Underline;
                    zelle.ToolTip = (zelle.ToolTip is string tipp ? tipp + Environment.NewLine : "") + "Über dem Arbeitszeit-Schnitt, der Mitarbeiter hat zugestimmt (Portal)";
                }
                Setzen(zelle, r, d);
                _zellen[(eid, d)] = zelle;
            }
            var std = L.LohnStunden(emp, y, m);
            var (mn, mx) = Planlogik.Stundengrenzen(emp);
            var hbg = mx is not null && std > mx + 1e-9 ? G.Unter : mn is not null && std < mn - 1e-9 ? G.Ueber : G.Leer;
            Setzen(Wert(std != 0 ? Regeln.StdText(std) : "", hbg, rechts: true), r, nd + 1);
        }

        if (leute.Count > 0 && _zeigeBesetzung)
            BesetzungZeichnen(L, dienste, nd);
        else if (leute.Count == 0)
        {
            var r = Zeile();
            var t = Ui.Text("Noch keine Mitarbeiter – bitte links unter „Mitarbeiter“ anlegen.", 14, gedimmt: true);
            t.Margin = new Thickness(16);
            Setzen(t, r, 0, spalten: Math.Min(12, nd + 2));
            _raster.RowDefinitions[r].Height = GridLength.Auto;
        }
        Kennzahlen(L);
    }

    /// <summary>
    /// Zeile „Offen (fehlt)“ direkt unter dem Datum: je Tag in Rot die Dienste, die noch fehlen – ohne Klick lesbar.
    /// Gruppenregeln erscheinen nur, wenn keiner ihrer Dienste schon einzeln fehlt (sonst doppelt).
    /// </summary>
    private void OffenZeichnen(Planlogik L, Dictionary<string, JsonObject> dienste, int nd)
    {
        var (y, m) = (Jahr, Monat);
        var cov = L.Besetzung(y, m);
        var vortag = L.VortagesBesetzung(y, m);
        var zaehl = L.GruppenBesetzung(y, m);
        var regeln = ((S.Plan.Wurzel["group_rules"] as JsonArray)?.Objekte() ?? []).Where(x => Regeln.IstZahl(x.Text("soll"))).ToList();
        var r = Zeile();
        _raster.RowDefinitions[r].Height = GridLength.Auto;
        var name = Feld("Offen (fehlt)", G.Unter, G.Schlecht, fett: true, links: true);
        name.ToolTip = "Dienste, die an diesem Tag noch nicht (ausreichend) besetzt sind";
        Setzen(name, r, 0);
        for (var d = 1; d <= nd; d++)
        {
            var datum = new DateOnly(y, m, d);
            var fehlt = new List<(string Text, string Tipp)>();
            var benoetigt = false;
            foreach (var (code, sh) in dienste)
            {
                if (!cov.ContainsKey(code) || !L.Benoetigt(sh, datum)) continue;
                benoetigt = true;
                if (L.Unterbesetzt(dienste, cov, code, d - 1, datum, vortag))
                    fehlt.Add((code, $"{code} – {sh.Text("name")} ({sh.Text("start")}–{sh.Text("end")}) fehlt"));
            }
            foreach (var regel in regeln.Where(x => L.Vorgesehen(x.Text("tage"), datum)))
            {
                benoetigt = true;
                var g = regel.Text("gruppe");
                var n = zaehl.TryGetValue(g, out var v) ? v[d - 1] : 0;
                if (n < int.Parse(regel.Text("soll")) && !fehlt.Any(f => dienste.TryGetValue(f.Text, out var sh) && sh.Text("gruppe") == g))
                {
                    // konkrete Dienste nennen, die an dem Tag in der Gruppe noch nicht besetzt sind (z. B. „V1/V2“)
                    var offen = dienste.Where(kv => kv.Value.Text("gruppe") == g && cov.TryGetValue(kv.Key, out var c) && c[d - 1] == 0)
                        .Select(kv => kv.Key).ToList();
                    if (offen.Count == 0) offen = [.. dienste.Where(kv => kv.Value.Text("gruppe") == g).Select(kv => kv.Key)];
                    fehlt.Add((string.Join("/", offen), $"Gruppe {g}: nur {n} von {regel.Text("soll")} eingeteilt – offen: {string.Join(" oder ", offen)}"));
                }
            }
            var bg = L.Feiertage.Ist(datum) ? G.Feiertag : Ui.Wochentag(datum) >= 5 ? G.Wochenende
                : fehlt.Count > 0 ? G.Unter : benoetigt ? G.Gut : G.Leer;
            var stapel = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 2, 1, 2) };
            foreach (var (text, _) in fehlt)
                stapel.Children.Add(new Border
                {
                    Background = Rasterfarben.Rot, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 1, 0, 1),
                    Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                });
            var zelle = new Border { Background = bg, BorderBrush = G.Linie, BorderThickness = new Thickness(0.5), Child = stapel };
            if (fehlt.Count > 0) zelle.ToolTip = "Fehlt:\n" + string.Join("\n", fehlt.Select(f => f.Tipp));
            Setzen(zelle, r, d);
        }
        Setzen(Wert("", G.Leer), r, nd + 1);
    }

    /// <summary>„Besetzung je Dienst“ und Gruppenregeln.</summary>
    private void BesetzungZeichnen(Planlogik L, Dictionary<string, JsonObject> dienste, int nd)
    {
        var (y, m) = (Jahr, Monat);
        var abstand = Zeile();
        _raster.RowDefinitions[abstand].Height = new GridLength(10);
        var rk = Zeile();
        Setzen(Kopf("Besetzung je Dienst", fett: true, links: true), rk, 0);
        for (var d = 1; d <= nd; d++) Setzen(Kopf(d.ToString()), rk, d);

        var cov = L.Besetzung(y, m);
        var vortag = L.VortagesBesetzung(y, m);
        foreach (var code in dienste.Keys.Where(cov.ContainsKey))
        {
            var sh = dienste[code];
            var soll = sh.Text("soll");
            var sollText = Regeln.IstZahl(soll) ? $"  Soll {soll}" + (sh.Wahr("tage") ? $" ({sh.Text("tage")})" : "") : "";
            var r = Zeile();
            Setzen(NameFeld($"{code}  {sh.Text("start")}–{sh.Text("end")}{sollText}"), r, 0);
            var zahlen = cov[code];
            var g = sh.Text("gruppe");
            for (var d = 1; d <= nd; d++)
            {
                var datum = new DateOnly(y, m, d);
                var n = zahlen[d - 1];
                var beide = g.Length > 0 && n > 0 && cov.Any(kv => kv.Key != code && dienste[kv.Key].Text("gruppe") == g && kv.Value[d - 1] > 0);
                Brush bg;
                if (beide) bg = G.Ueber;  // zwei Schichten derselben Gruppe = manuelle Ausnahme
                else if (Regeln.IstZahl(soll) && L.Benoetigt(sh, datum))
                {
                    var s = int.Parse(soll);
                    bg = L.Unterbesetzt(dienste, cov, code, d - 1, datum, vortag) ? G.Unter
                        : n > s ? G.Ueber : n >= s ? G.Gut : G.NichtNoetig;
                }
                else bg = G.NichtNoetig;
                Setzen(Wert(n != 0 ? n.ToString() : "", bg), r, d);
            }
        }

        var zaehl = L.GruppenBesetzung(y, m);
        var regeln = ((S.Plan.Wurzel["group_rules"] as JsonArray)?.Objekte() ?? []).Where(x => Regeln.IstZahl(x.Text("soll")));
        foreach (var regel in regeln)
        {
            var (g, soll) = (regel.Text("gruppe"), int.Parse(regel.Text("soll")));
            var tg = regel.Wahr("tage") ? $" ({regel.Text("tage")})" : "";
            var r = Zeile();
            Setzen(NameFeld($"Gruppe {g}: mind. {soll}{tg}", fett: true), r, 0);
            var c = zaehl.TryGetValue(g, out var v) ? v : new int[nd];
            for (var d = 1; d <= nd; d++)
            {
                var n = c[d - 1];
                var bg = L.Vorgesehen(regel.Text("tage"), new DateOnly(y, m, d))
                    ? n < soll ? G.Unter : n > soll ? G.Ueber : G.Gut
                    : G.NichtNoetig;
                Setzen(Wert(n != 0 ? n.ToString() : "", bg), r, d);
            }
        }
    }

    private void Kennzahlen(Planlogik L)
    {
        var (y, m) = (Jahr, Monat);
        var dienste = L.Dienstarten(Schluessel);
        var geplant = Planlogik.Ansicht(L.MonatJson(Schluessel)).Values.SelectMany(t => t.Values)
            .SelectMany(Planlogik.Teile).Count(c => dienste.TryGetValue(c, out var s) && s.Wahr("start"));
        _kLuecken.Wert = L.Luecken(y, m).Count.ToString();
        _kRuhe.Wert = L.Ruheverstoesse(y, m).Count.ToString();
        _kArbeitszeit.Wert = S.Arbeitszeit.Probleme(y, m).Count.ToString();
        _kStunden.Wert = L.Stundenprobleme(y, m).Count.ToString();
        _kDienste.Wert = geplant.ToString();
    }

    private void LegendeZeichnen()
    {
        _legende.Children.Clear();
        var t = Ui.Text("Farben:");
        t.Margin = new Thickness(0, 2, 6, 0);
        _legende.Children.Add(t);
        var schrift = IstDunkel() ? Brushes.White : Rasterfarben.DienstText;
        foreach (var (bg, text) in new[] { (G.Unter, "unter Soll"), (G.Gut, "Soll erfüllt"), (G.Ueber, "über Soll / doppelt"),
                                           (G.Wochenende, "Wochenende"), (G.Feiertag, "Feiertag") })
            _legende.Children.Add(Marke(text, bg, schrift));
        _legende.Children.Add(Marke("rote Schrift = nicht erlaubt / Ruhezeit / über 10 Std.", G.Leer, G.Schlecht));
        _legende.Children.Add(Marke("unterstrichen = Überschreitung der Arbeitszeit vermerkt", G.Leer, G.Text));
        if (S.PortalAn) _legende.Children.Add(Marke("U? = Urlaub beantragt, nicht genehmigt", UrlaubStreifen, Rasterfarben.UrlaubText));
        var h = Ui.Text("Ohne Dienst-Auswahl: Klicken/Ziehen öffnet das Menü · Strg-Klick = mehrere · Tag/Name = ganze Spalte/Zeile · Entf = leeren",
            12, gedimmt: true);
        h.Margin = new Thickness(6, 2, 0, 0);
        _legende.Children.Add(h);
    }

    private static bool IstDunkel() => DienstplanWachdienst.Common.Wpf.Design.Aktuell == DienstplanWachdienst.Common.Wpf.Farbschema.Dunkel;

    private static readonly Brush UrlaubStreifen = new VisualBrush(new Border
    {
        Width = 8, Height = 8, Background = Rasterfarben.B("#FFFFFF"),
        Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,8 L8,0 M-2,2 L2,-2 M6,10 L10,6"), Stroke = Rasterfarben.B("#7FB2E5"), StrokeThickness = 2.4,
        },
    })
    { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };

    private static Border Marke(string text, Brush bg, Brush fg) => new()
    {
        Background = bg, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 4),
        Child = new TextBlock { Text = text, Foreground = fg, FontSize = 12 },
    };

    // ----------------------------------------------------------------- Bausteine
    private int Zeile()
    {
        _raster.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ZeilenHoehe) });
        return _raster.RowDefinitions.Count - 1;
    }

    private void Setzen(UIElement e, int zeile, int spalte, int zeilen = 1, int spalten = 1)
    {
        Grid.SetRow(e, zeile);
        Grid.SetColumn(e, spalte);
        if (zeilen > 1) Grid.SetRowSpan(e, zeilen);
        if (spalten > 1) Grid.SetColumnSpan(e, spalten);
        _raster.Children.Add(e);
    }

    private Border Feld(string text, Brush bg, Brush fg, bool fett = false, bool links = false, bool rechts = false) => new()
    {
        Background = bg, BorderBrush = G.Linie, BorderThickness = new Thickness(0.5),
        Child = new TextBlock
        {
            Text = text, Foreground = fg, FontSize = 12, FontWeight = fett ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = links ? HorizontalAlignment.Left : rechts ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            Margin = new Thickness(links || rechts ? 8 : 0, 0, links || rechts ? 8 : 0, 0),
        },
    };

    private Border Kopf(string text, Brush? bg = null, bool fett = false, bool links = false) =>
        Feld(text, bg ?? G.Kopf, G.KopfText, fett, links);

    private Border NameFeld(string text, bool fett = false)
    {
        var b = Feld(text, G.Name, G.Text, fett, links: true);
        b.ToolTip = text;
        return b;
    }

    private Border Wert(string text, Brush bg, bool rechts = false) => Feld(text, bg, G.Text, rechts: rechts);

    private Border Zelle(string eid, int d, string code, bool schlecht, Dictionary<string, JsonObject> dienste, Planlogik L,
        bool ausgeschieden = false, bool urlaubBeantragt = false)
    {
        var datum = new DateOnly(Jahr, Monat, d);
        var teile = Planlogik.Teile(code);
        var farbe = teile.Length > 0 && dienste.TryGetValue(teile[0], out var s) ? Rasterfarben.Dienstfarbe(s.Text("color")) : null;
        var bg = farbe ?? (ausgeschieden ? G.Kopf : L.Feiertage.Ist(datum) ? G.LeerFeiertag : Ui.Wochentag(datum) >= 5 ? G.LeerWochenende : G.Leer);
        var fg = schlecht ? G.Schlecht : farbe is not null ? Rasterfarben.DienstText : G.Text;
        var b = new Border
        {
            Background = bg, BorderBrush = G.ZellLinie, BorderThickness = new Thickness(2), Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = code, Foreground = fg, FontSize = teile.Length > 1 ? 9 : 12, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        if (teile.Length > 1)   // mehrere Dienste: Zeiten im Tooltip
            b.ToolTip = string.Join(Environment.NewLine, teile.Select(c => dienste.TryGetValue(c, out var x)
                ? $"{c} – {x.Text("name")}" + (x.Wahr("start") ? $" ({x.Text("start")}–{x.Text("end")})" : "") : c));
        if (urlaubBeantragt)
        {
            // Urlaub beantragt, noch nicht genehmigt: blau gestreift, „U?“ vor einem eingetragenen Dienst; Eintragen bleibt möglich
            b.Background = UrlaubStreifen;
            if (code.Length == 0) ((TextBlock)b.Child).Text = "U?";
            else ((TextBlock)b.Child).Text = "U? " + code;
            ((TextBlock)b.Child).Foreground = Rasterfarben.UrlaubText;
            ((TextBlock)b.Child).FontWeight = FontWeights.SemiBold;
            if (code.Length > 0) ((TextBlock)b.Child).FontSize = 9;
            b.ToolTip = (b.ToolTip is string t ? t + Environment.NewLine : "") + "Urlaub beantragt, noch nicht genehmigt (Portal)";
        }
        b.MouseLeftButtonDown += (_, e) => ZelleDruecken(eid, d, e);
        b.MouseEnter += (_, _) => ZelleZiehen(eid, d);
        b.MouseRightButtonUp += (_, e) => ZelleKontext(eid, d, e);
        return b;
    }

    // ----------------------------------------------------------------- Auswahl
    private void AuswahlSetzen(HashSet<(string, int)> neu)
    {
        foreach (var c in _auswahl.Except(neu))
            if (_zellen.TryGetValue(c, out var z)) z.BorderBrush = G.ZellLinie;
        foreach (var c in neu.Except(_auswahl))
            if (_zellen.TryGetValue(c, out var z)) z.BorderBrush = G.Auswahl;
        _auswahl = neu;
    }

    private void AuswahlAufheben()
    {
        AuswahlSetzen([]);
        _anker = null;
    }

    private void Rechteck((string Eid, int Tag) a, (string Eid, int Tag) b)
    {
        var i1 = _reihenfolge.IndexOf(a.Eid);
        var i2 = _reihenfolge.IndexOf(b.Eid);
        if (i1 < 0 || i2 < 0) return;
        if (i1 > i2) (i1, i2) = (i2, i1);
        var (d1, d2) = a.Tag <= b.Tag ? (a.Tag, b.Tag) : (b.Tag, a.Tag);
        var neu = new HashSet<(string, int)>();
        for (var i = i1; i <= i2; i++)
            for (var d = d1; d <= d2; d++) neu.Add((_reihenfolge[i], d));
        AuswahlSetzen(neu);
    }

    private void ZelleDruecken(string eid, int d, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus();
        _ziehen = _menueBeimLoslassen = false;
        _nurZellen = true;
        if (Ui.Gesperrt(this)) return;
        var c = (eid, d);
        _strg = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (_strg)  // Strg-Klick: einzelne Zelle hinzufügen/entfernen (Menü über Rechtsklick)
        {
            var neu = new HashSet<(string, int)>(_auswahl);
            if (!neu.Remove(c)) neu.Add(c);
            AuswahlSetzen(neu);
            _anker = c;
            return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _anker is { } a)
            Rechteck(a, c);
        else
        {
            AuswahlAufheben();
            _anker = c;
            Rechteck(c, c);
        }
        _ziehen = _menueBeimLoslassen = true;
    }

    private void ZelleZiehen(string eid, int d)
    {
        if (!_ziehen || _strg || _anker is not { } a || Mouse.LeftButton != MouseButtonState.Pressed) return;
        Rechteck(a, (eid, d));
    }

    private void Loslassen()
    {
        var menue = _menueBeimLoslassen && _auswahl.Count > 0 && !_strg;
        _ziehen = _menueBeimLoslassen = false;
        if (!menue) return;
        // Dienst in der Palette gewählt: gleich eintragen (nur bei Zellen, nicht bei ganzer Zeile/Spalte – das wäre ein ganzer Monat)
        if (_pinsel is not null && _nurZellen) Eintragen(_pinsel);
        else MenueZeigen();
    }

    private void ZelleKontext(string eid, int d, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Ui.Gesperrt(this)) return;
        if (!_auswahl.Contains((eid, d)))
        {
            AuswahlAufheben();
            _anker = (eid, d);
            Rechteck((eid, d), (eid, d));
        }
        MenueZeigen();
    }

    private void ZeileWaehlen(string eid, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus();
        _ziehen = _menueBeimLoslassen = _strg = _nurZellen = false;
        if (Ui.Gesperrt(this)) return;
        AuswahlAufheben();
        _anker = (eid, 1);
        Rechteck((eid, 1), (eid, DateTime.DaysInMonth(Jahr, Monat)));
        _menueBeimLoslassen = true;
    }

    private void SpalteWaehlen(int d, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus();
        _ziehen = _menueBeimLoslassen = _strg = _nurZellen = false;
        if (Ui.Gesperrt(this) || _reihenfolge.Count == 0) return;
        AuswahlAufheben();
        _anker = (_reihenfolge[0], d);
        Rechteck((_reihenfolge[0], d), (_reihenfolge[^1], d));
        _menueBeimLoslassen = true;
    }

    private void Taste(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.Key == Key.Delete && _auswahl.Count > 0)
        {
            e.Handled = true;
            Eintragen("");
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Rueckgaengig();
        }
        else if (e.Key == Key.Escape)
        {
            AuswahlAufheben();
        }
    }

    private JsonObject Mitarbeiter(string eid) => S.Plan.Wurzel.Liste("employees").Objekte().First(e => e.Text("id") == eid);

    private void MenueZeigen()
    {
        var L = S.Logik;
        var menue = new ContextMenu { PlacementTarget = _raster, Placement = PlacementMode.MousePoint };
        HashSet<string>? erlaubt = null;
        if (_auswahl.Count == 1)
        {
            var (eid, d) = _auswahl.First();
            erlaubt = L.ErlaubteCodes(Mitarbeiter(eid));
            menue.Items.Add(Eintrag("Wer kann einspringen? …", () => Einspringen(d, eid)));
        }
        else
        {
            menue.Items.Add(new MenuItem { Header = $"{_auswahl.Count} Zellen ausgewählt", IsEnabled = false });
        }
        menue.Items.Add(new Separator());
        foreach (var s in L.Dienstarten(Schluessel).Values)
        {
            var code = s.Text("code");
            if (erlaubt is not null && !erlaubt.Contains(code)) continue;
            var t = $"{code} – {s.Text("name")}" + (s.Wahr("start") ? $" ({s.Text("start")}-{s.Text("end")})" : "");
            var mi = Eintrag(t, () => Eintragen(code));
            if (Rasterfarben.Dienstfarbe(s.Text("color")) is { } farbe)
                mi.Icon = new Border { Width = 14, Height = 14, Background = farbe, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
            menue.Items.Add(mi);
        }
        // Mehrere Dienste an einem Tag: an belegte Zellen einen weiteren Dienst anhängen („W1+L2“)
        var mitZeit = L.Dienstarten(Schluessel);   // nur an Zellen mit einem Dienst mit Uhrzeit (nicht an Urlaub/frei)
        var belegt = _auswahl.All(c => Planlogik.Teile(S.Plan.Eintrag(Schluessel, c.Eid, c.Tag))
            .Any(t => mitZeit.TryGetValue(t, out var x) && x.Wahr("start")));
        if (belegt)
        {
            var dazu = new MenuItem { Header = "Danach zusätzlich …" };
            foreach (var s in L.Dienstarten(Schluessel).Values.Where(x => x.Wahr("start")))
            {
                var code = s.Text("code");
                if (erlaubt is not null && !erlaubt.Contains(code)) continue;
                dazu.Items.Add(Eintrag($"{code} – {s.Text("name")} ({s.Text("start")}-{s.Text("end")})", () => Eintragen(code, anhaengen: true)));
            }
            menue.Items.Add(new Separator());
            menue.Items.Add(dazu);
        }
        if (_auswahl.Any(c => Planlogik.Teile(S.Plan.Eintrag(Schluessel, c.Eid, c.Tag)).Length > 1))
            menue.Items.Add(Eintrag("Letzten Dienst entfernen", LetztenEntfernen));
        menue.Items.Add(new Separator());
        menue.Items.Add(Eintrag("Leeren", () => Eintragen("")));
        menue.Items.Add(Eintrag("Auswahl aufheben", AuswahlAufheben));
        menue.IsOpen = true;
    }

    private static MenuItem Eintrag(string text, Action klick)
    {
        var mi = new MenuItem { Header = text.Replace("_", "__") };
        mi.Click += (_, _) => klick();
        return mi;
    }

    // ----------------------------------------------------------------- Eintragen
    /// <summary>
    /// Dienstart in alle markierten Zellen eintragen (oder leeren). Nicht erlaubte Dienstarten werden übersprungen;
    /// bei unterschrittener Ruhezeit oder neu überschrittenen Höchststunden wird nachgefragt.
    /// </summary>
    private void LetztenEntfernen()
    {
        if (Ui.Gesperrt(this)) return;
        foreach (var (eid, d) in _auswahl)
        {
            var teile = Planlogik.Teile(S.Plan.Eintrag(Schluessel, eid, d));
            if (teile.Length > 1) S.Plan.Setzen(Schluessel, eid, d, Planlogik.Verbinden(teile[..^1]));
        }
        AuswahlAufheben();
        Gespeichert();
    }

    /// <param name="anhaengen">true = als weiteren Dienst danach eintragen („W1“ → „W1+L2“).</param>
    private void Eintragen(string code, bool anhaengen = false)
    {
        if (Ui.Gesperrt(this) || _auswahl.Count == 0) return;
        var L = S.Logik;
        var (y, m) = (Jahr, Monat);
        var zellen = _auswahl.OrderBy(c => Math.Max(0, _reihenfolge.IndexOf(c.Eid))).ThenBy(c => c.Tag).ToList();
        var uebersprungen = new Dictionary<string, int>();
        var ausgeschieden = new Dictionary<string, string>();
        var urlaub = zellen.Where(c => IstUrlaub(c.Eid, c.Tag) && S.Plan.Eintrag(Schluessel, c.Eid, c.Tag) != code).ToHashSet();
        var urlaubAendern = urlaub.Count > 0 && Ui.Frage(this, "Genehmigter Urlaub",
            "An diesen Tagen ist Urlaub eingetragen:\n\n" + string.Join("\n", urlaub.GroupBy(c => c.Eid).Select(g =>
                $"{Mitarbeiter(g.Key).Text("name")}: " + string.Join(", ", g.Select(c => Ui.TagMonat(new DateOnly(y, m, c.Tag)))) + UrlaubAntwort(g.Key, g.Select(c => c.Tag)))) +
            "\n\nGenehmigter Urlaub lässt sich in der Regel nur im Einvernehmen mit dem Mitarbeiter ändern.\n\nTrotzdem ändern? (Nein = der Urlaub bleibt stehen)", warnung: true);
        var alt = new Dictionary<(string Eid, int Tag), string>();
        var vorher = new Dictionary<string, double>();
        var monatVorher = S.Plan.Plaene[Schluessel]?.DeepClone().AsObject();
        foreach (var (eid, _) in zellen) vorher.TryAdd(eid, L.MonatsStunden(eid, y, m));
        foreach (var (eid, d) in zellen)
        {
            var emp = Mitarbeiter(eid);
            var erlaubt = L.ErlaubteCodes(emp);
            if (code.Length > 0 && Planlogik.Ausgeschieden(emp, new DateOnly(y, m, d)))
            {
                ausgeschieden[emp.Text("name")] = Planlogik.AustrittText(emp);
                continue;
            }
            if (code.Length > 0 && erlaubt is not null && !erlaubt.Contains(code))
            {
                uebersprungen[emp.Text("name")] = uebersprungen.GetValueOrDefault(emp.Text("name")) + 1;
                continue;
            }
            var bisher = S.Plan.Eintrag(Schluessel, eid, d);
            if (!urlaubAendern && urlaub.Contains((eid, d))) continue;
            alt[(eid, d)] = bisher;
            if (anhaengen && Planlogik.Enthaelt(alt[(eid, d)], code)) continue;   // steht schon drin
            S.Plan.Setzen(Schluessel, eid, d, anhaengen ? Planlogik.Verbinden([.. Planlogik.Teile(alt[(eid, d)]), code]) : code);
        }
        var zuViel = code.Length > 0 ? ArbeitszeitMeldung.Pruefen(this, monatVorher, y, m) : [];
        foreach (var w in zuViel) alt.Remove((w.Problem.Eid, w.Datum.Day));
        if (code.Length > 0 && alt.Count > 0)
        {
            var cache = new Dictionary<(int, int), Dictionary<string, JsonObject>>();
            var gefunden = new List<Ruheverstoss>();
            var gesehen = new HashSet<(string, DateOnly)>();
            foreach (var (eid, d) in alt.Keys)
            {
                var datum = new DateOnly(y, m, d);
                foreach (var dd in new[] { datum.AddDays(-1), datum })
                {
                    if (!gesehen.Add((eid, dd))) continue;
                    if (L.RuhePaar(eid, dd, cache) is { } v)
                    {
                        v.Name = Mitarbeiter(eid).Text("name");
                        gefunden.Add(v);
                    }
                }
            }
            var probleme = new List<string>();
            if (gefunden.Count > 0)
            {
                probleme.Add($"Mindestruhezeit ({Ui.RuheH} Std.) nicht eingehalten:");
                probleme.AddRange(gefunden.Take(6).Select(v => "  " + Planlogik.RuheZeile(v)));
                if (gefunden.Count > 6) probleme.Add($"  … und {gefunden.Count - 6} weitere");
            }
            var leute = S.Plan.Wurzel.Liste("employees").Objekte().ToList();
            var ueber = L.Stundenprobleme(y, m, vorher.Keys.ToHashSet())
                .Where(p => p.Ueber && p.Stunden > vorher.GetValueOrDefault(
                    leute.FirstOrDefault(e => e.Text("name") == p.Name)?.Text("id") ?? "", 0) + 1e-9).ToList();
            if (ueber.Count > 0)
            {
                probleme.Add("Höchststunden überschritten:");
                probleme.AddRange(ueber.Select(p => "  " + Planlogik.StundenZeile(p)));
            }
            if (probleme.Count > 0 && !Ui.Frage(this, "Hinweis zur Planung", string.Join("\n", probleme) + "\n\nTrotzdem eintragen?", warnung: true))
            {
                foreach (var ((eid, d), c) in alt) S.Plan.Setzen(Schluessel, eid, d, c);
                S.Plan.VermerkeAufraeumen();
                uebersprungen.Clear();
            }
        }
        AuswahlAufheben();
        Gespeichert();
        if (ausgeschieden.Count > 0)
            Ui.Info(this, "Ausgeschieden", "Nach dem letzten Arbeitstag wird nichts mehr eingetragen:\n" +
                                           string.Join("\n", ausgeschieden.Values));
        if (uebersprungen.Count > 0)
            Ui.Info(this, "Nicht erlaubt", $"{code} wurde bei {uebersprungen.Values.Sum()} Zellen nicht eingetragen, " +
                                           "weil es bei „Erlaubte Dienstarten“ des Mitarbeiters fehlt: " + string.Join(", ", uebersprungen.Keys));
        if (S.PortalAn && !urlaubAendern && urlaub.Count > 0) UrlaubAnfragen(urlaub, y, m);
    }

    /// <summary>Mit Portal-Verbindung: Mitarbeiter fragen, ob sie der Änderung ihres genehmigten Urlaubs zustimmen.</summary>
    private async void UrlaubAnfragen(IEnumerable<(string Eid, int Tag)> urlaub, int y, int m)
    {
        var neu = urlaub.GroupBy(c => c.Eid).Select(g => (Eid: g.Key, Von: new DateOnly(y, m, g.Min(c => c.Tag)), Bis: new DateOnly(y, m, g.Max(c => c.Tag))))
            .Where(a => UrlaubAntwort(a.Eid, [a.Von.Day, a.Bis.Day]).Length == 0).ToList();
        if (neu.Count == 0 || !Ui.Frage(this, "Genehmigter Urlaub", "Die Zustimmung über das Portal anfragen?\n\n" +
                string.Join("\n", neu.Select(a => $"{Mitarbeiter(a.Eid).Text("name")}: {a.Von:dd.MM.} – {a.Bis:dd.MM.}")))) return;
        await Ui.PortalAnfrageAsync(this, "Nach einem Ja lassen sich die Tage ohne Rückfrage ändern.", async () =>
        {
            foreach (var (eid, von, bis) in neu) await S.UrlaubAenderungAnfragenAsync(eid, von, bis, "");
        });
    }

    private string UrlaubAntwort(string eid, IEnumerable<int> tage)
    {
        var d = tage.Select(t => new DateOnly(Jahr, Monat, t)).ToList();
        return d.Any(t => S.UrlaubAbgelehnt(eid, t)) ? " (Mitarbeiter hat die Änderung abgelehnt)"
            : S.UrlaubAngefragt(eid, d.Min(), d.Max()) ? " (Zustimmung angefragt)" : "";
    }

    private bool IstUrlaub(string eid, int tag) =>
        Planlogik.UrlaubGesperrt(S.Plan, eid, new DateOnly(Jahr, Monat, tag), S.Plan.Eintrag(Schluessel, eid, tag), S.Zustimmungen);

    private void Rueckgaengig()
    {
        if (Ui.Gesperrt(this)) return;
        if (!S.Rueckgaengig())
        {
            Ui.Info(this, "Rückgängig", "Es gibt nichts zurückzunehmen.");
            return;
        }
        AuswahlAufheben();
        Gespeichert();
    }

    /// <summary>Speichern (lokal sofort, Nextcloud gebündelt) und neu zeichnen.</summary>
    public void Gespeichert()
    {
        _f.PlanGespeichert();
        Neuzeichnen();
    }

    // ----------------------------------------------------------------- Prüfen und Dialoge
    private void LueckenZeigen()
    {
        var L = S.Logik;
        var (y, m) = (Jahr, Monat);
        var luecken = L.Luecken(y, m);
        var std = L.Stundenprobleme(y, m);
        if (luecken.Count == 0 && std.Count == 0)
        {
            Ui.Info(this, "Besetzung", $"Keine Besetzungslücken und keine Stundenabweichungen in {Ui.MonatText(y, m)}.");
            return;
        }
        var zeilen = new List<string>();
        if (luecken.Count > 0) zeilen.Add("BESETZUNGSLÜCKEN");
        zeilen.AddRange(luecken.Select(l => $"{Ui.Wt[Ui.Wochentag(l.Datum)]} {Ui.TagMonat(l.Datum)}  {l.Text}"));
        if (std.Count > 0)
        {
            if (luecken.Count > 0) zeilen.Add("");
            zeilen.Add("STUNDEN (MIN./MAX. PRO MONAT)");
            zeilen.AddRange(std.Select(Planlogik.StundenZeile));
        }
        new TextDialog(this, $"Besetzung {Ui.MonatText(y, m)}", $"Besetzung und Stunden – {Ui.MonatText(y, m)}",
            $"{luecken.Count} Besetzungslücke(n), {std.Count} Stundenabweichung(en)", string.Join("\n", zeilen)).ShowDialog();
    }

    private void RuhezeitenZeigen()
    {
        var (y, m) = (Jahr, Monat);
        var v = S.Logik.Ruheverstoesse(y, m);
        if (v.Count == 0)
        {
            Ui.Info(this, "Ruhezeiten", $"Keine Unterschreitung der Mindestruhezeit von {Ui.RuheH} Stunden in {Ui.MonatText(y, m)}.");
            return;
        }
        var mehr = v.Count > 15 ? $"\n… und {v.Count - 15} weitere" : "";
        Ui.Warnung(this, "Ruhezeiten", $"{v.Count}× Mindestruhezeit ({Ui.RuheH} Std.) unterschritten:\n\n" +
                                       string.Join("\n", v.Take(15).Select(Planlogik.RuheZeile)) + mehr);
    }

    private void ArbeitszeitZeigen()
    {
        var (y, m) = (Jahr, Monat);
        var regel = S.Lokal.ArbeitszeitTarif
            ? "Grenze (Tarifvertrag): im Schnitt von 12 Monaten 8 Stunden je Werktag, höchstens 10 am Tag."
            : "Grenze (ArbZG): im Schnitt von 6 Monaten 8 Stunden je Werktag, höchstens 10 am Tag. " +
              $"Ab {Core.Plan.Arbeitszeit.NachtdiensteImMonat} Nachtdiensten im Monat gilt der Schnitt für den Kalendermonat.";
        var p = S.Arbeitszeit.Probleme(y, m);
        var vermerkt = S.Plan.Vermerke.Where(v => v.Datum.StartsWith(Schluessel, StringComparison.Ordinal))
            .Select(v => $"{v.Datum[8..]}.{v.Datum[5..7]}. {v.Eintrag} – {v.Grund} (von {v.Von} am {v.Zeit})").ToList();
        var text = (p.Count == 0 ? $"Alles im Rahmen in {Ui.MonatText(y, m)}." : string.Join("\n", p.Take(15).Select(x => x.Text)))
                   + (p.Count > 15 ? $"\n… und {p.Count - 15} weitere" : "")
                   + (vermerkt.Count > 0 ? "\n\nTrotz Überschreitung eingetragen (Vermerke):\n" + string.Join("\n", vermerkt.Take(15))
                       + (vermerkt.Count > 15 ? $"\n… und {vermerkt.Count - 15} weitere" : "") : "") + "\n\n" + regel;
        if (p.Count == 0) Ui.Info(this, "Arbeitszeit", text);
        else Ui.Warnung(this, "Arbeitszeit", text);
    }

    private void Vormonat()
    {
        if (Ui.Gesperrt(this)) return;
        var a = MessageBox.Show(Ui.Fenster(this)!,
            "Den Monat mit dem Plan von vor genau 4 Wochen füllen (gleiche Wochentage)?\n\n" +
            "Ja = nur leere Tage füllen\nNein = bestehende Einträge überschreiben\nAbbrechen = nichts tun",
            "Vormonat fortschreiben", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (a == MessageBoxResult.Cancel || a == MessageBoxResult.None) return;
        var vorher = S.Plan.Plaene[Schluessel]?.DeepClone().AsObject();
        var (n, warn) = S.Logik.VorlageUebernehmen(Jahr, Monat, ueberschreiben: a == MessageBoxResult.No);
        var weg = ArbeitszeitMeldung.Pruefen(this, vorher, Jahr, Monat);
        Gespeichert();
        Ui.Info(this, "Vormonat fortschreiben", $"{n - weg.Count} Einträge übernommen." + Ui.WarnText(warn) + ArbeitszeitMeldung.Text(weg));
    }

    private void MonatLeeren()
    {
        if (Ui.Gesperrt(this)) return;
        if (!Ui.Frage(this, "Monat leeren", $"Alle Einträge für {Ui.MonatText(Jahr, Monat)} löschen?")) return;
        // Genehmigter Urlaub bleibt stehen (einzeln nach Rückfrage änderbar)
        var behalten = new List<(string Eid, int Tag, string Zelle)>();
        if (S.Plan.Plaene[Schluessel] is JsonObject alt)
            foreach (var (eid, tage) in alt)
                if (tage is JsonObject t)
                    foreach (var (tag, wert) in t)
                        if (int.TryParse(tag, out var d) && d >= 1 && d <= DateTime.DaysInMonth(Jahr, Monat) && IstUrlaub(eid, d))
                            behalten.Add((eid, d, wert!.ToString()));
        S.Plan.Plaene[Schluessel] = new JsonObject();
        foreach (var (eid, d, zelle) in behalten) S.Plan.Setzen(Schluessel, eid, d, zelle);
        Gespeichert();
        if (behalten.Count > 0)
            Ui.Info(this, "Monat geleert", $"{behalten.Count} Urlaubstage bleiben stehen – sie lassen sich einzeln ändern oder unter „Abwesenheiten“ löschen.");
    }

    private void Automatik()
    {
        if (Ui.Gesperrt(this)) return;
        if (!S.Plan.Wurzel.Liste("employees").Objekte().Any())
        {
            Ui.Info(this, "Automatik", "Bitte zuerst Mitarbeiter anlegen.");
            return;
        }
        new AutomatikDialog(this, Jahr, Monat).ShowDialog();
    }

    private void Assistent()
    {
        if (Ui.Gesperrt(this)) return;
        new AssistentDialog(this, Jahr, Monat).ShowDialog();
    }

    private void Monatszeiten()
    {
        if (Ui.Gesperrt(this)) return;
        new MonatszeitenDialog(this, Jahr, Monat).ShowDialog();
    }

    private void Einspringen(int d, string? eid)
    {
        if (Ui.Gesperrt(this)) return;
        var dlg = EinspringerDialog.Erstellen(this, new DateOnly(Jahr, Monat, d), eid);
        dlg?.ShowDialog();
    }
}
