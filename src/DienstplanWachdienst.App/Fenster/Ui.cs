using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using DienstplanWachdienst.Core.Abgleich;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Kleine Bausteine für die im Code gebauten Seiten und Dialoge.</summary>
public static class Ui
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public static readonly string[] Wt = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];
    public static readonly string[] WtLang = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];

    public static string MonatName(int m) => De.DateTimeFormat.GetMonthName(m);
    public static string MonatText(int y, int m) => $"{MonatName(m)} {y}";
    public static int Wochentag(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;
    public static string Datum(DateOnly d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    public static string TagMonat(DateOnly d) => d.ToString("dd.MM.", CultureInfo.InvariantCulture);

    private static PlanSitzung S => App.Sitzung;

    // ----------------------------------------------------------------- Bausteine
    public static Button Knopf(string text, RoutedEventHandler klick, bool primaer = false, string? tipp = null, string? symbol = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        b.SetResourceReference(FrameworkElement.StyleProperty, primaer ? "Dw.Stil.Knopf" : "Dw.Stil.KnopfZweit");
        if (symbol is not null)
        {
            var inhalt = new StackPanel { Orientation = Orientation.Horizontal };
            inhalt.Children.Add(Symbole.Icon(symbol, 16, primaer ? "Dw.AkzentText" : "Dw.TextGedimmt"));
            if (text.Length > 0) inhalt.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            b.Content = inhalt;
            if (text.Length == 0) b.Padding = new Thickness(9, 7, 9, 7);
        }
        b.Click += klick;
        if (tipp is not null)
        {
            b.ToolTip = tipp;
            ToolTipService.SetShowOnDisabled(b, true);
        }
        return b;
    }

    /// <summary>Knopf für eine Funktion, die in einem späteren Schritt kommt (ausgegraut mit Hinweis).</summary>
    public static Button Folgt(string text, string schritt, bool primaer = false)
    {
        var b = Knopf(text, (_, _) => { }, primaer, $"Folgt mit {schritt} der Umstellung.");
        b.IsEnabled = false;
        return b;
    }

    public static TextBlock Text(string text, double groesse = 13, bool fett = false, bool gedimmt = false)
    {
        var t = new TextBlock { Text = text, FontSize = groesse, TextWrapping = TextWrapping.Wrap };
        if (fett) t.FontWeight = FontWeights.SemiBold;
        t.SetResourceReference(TextBlock.ForegroundProperty, gedimmt ? "Dw.TextGedimmt" : "Dw.Text");
        return t;
    }

    public static TextBlock Ueberschrift(string text)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, "Dw.Stil.Ueberschrift");
        return t;
    }

    public static Border Karte(UIElement inhalt, string? titel = null)
    {
        var b = new Border();
        b.SetResourceReference(FrameworkElement.StyleProperty, "Dw.Stil.Karte");
        if (titel is null)
        {
            b.Child = inhalt;
            return b;
        }
        var p = new DockPanel();
        var t = Text(titel, 14, true);
        t.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(t, Dock.Top);
        p.Children.Add(t);
        p.Children.Add(inhalt);
        b.Child = p;
        return b;
    }

    public static TextBox Eingabe(string wert = "", double breite = double.NaN)
    {
        var t = new TextBox { Text = wert, Width = breite };
        return t;
    }

    public static ComboBox Auswahl(IEnumerable<string> werte, double breite = 260)
    {
        var c = new ComboBox { ItemsSource = werte.ToList(), Width = breite, Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(8, 6, 8, 6) };
        if (c.Items.Count > 0) c.SelectedIndex = 0;
        return c;
    }

    public static CheckBox Haken(string text, bool an = false)
    {
        var c = new CheckBox { Content = text, IsChecked = an, Margin = new Thickness(0, 4, 0, 4) };
        c.SetResourceReference(Control.ForegroundProperty, "Dw.Text");
        return c;
    }

    /// <summary>Schreibgeschützte Tabelle im einheitlichen Design.</summary>
    public static DataGrid Tabelle(params (string Kopf, string Feld, double Breite)[] spalten)
    {
        var g = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Single,
            HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false, CanUserDeleteRows = false,
            CanUserReorderColumns = false, CanUserSortColumns = false, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeight = 32, BorderThickness = new Thickness(1),
        };
        g.SetResourceReference(Control.BackgroundProperty, "Dw.Flaeche");
        g.SetResourceReference(DataGrid.RowBackgroundProperty, "Dw.Flaeche");
        g.SetResourceReference(Control.ForegroundProperty, "Dw.Text");
        g.SetResourceReference(Control.BorderBrushProperty, "Dw.Haarlinie");
        g.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "Dw.Haarlinie");
        var kopf = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        kopf.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Dw.Flaeche")));
        kopf.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Dw.TextGedimmt")));
        kopf.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 8, 8, 8)));
        kopf.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Medium));
        kopf.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
        kopf.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Dw.Haarlinie")));
        kopf.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        g.ColumnHeaderStyle = kopf;
        var zelle = new Style(typeof(DataGridCell));
        zelle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        zelle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 8, 0)));
        zelle.Setters.Add(new Setter(Control.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) }));
        var vorlage = new ControlTemplate(typeof(DataGridCell));
        var rahmen = new FrameworkElementFactory(typeof(Border));
        rahmen.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        rahmen.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var inhalt = new FrameworkElementFactory(typeof(ContentPresenter));
        inhalt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        rahmen.AppendChild(inhalt);
        vorlage.VisualTree = rahmen;
        zelle.Setters.Add(new Setter(Control.TemplateProperty, vorlage));
        var gewaehlt = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        gewaehlt.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Dw.FlaecheHover")));
        gewaehlt.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Dw.Text")));
        zelle.Triggers.Add(gewaehlt);
        g.CellStyle = zelle;
        foreach (var (k, f, b) in spalten)
            g.Columns.Add(new DataGridTextColumn
            {
                Header = k, Binding = new Binding(f),
                Width = b > 0 ? new DataGridLength(b) : new DataGridLength(1, DataGridLengthUnitType.Star),
            });
        return g;
    }

    // ----------------------------------------------------------------- Meldungen
    public static Window? Fenster(DependencyObject? d) => d is null ? Application.Current.MainWindow : Window.GetWindow(d) ?? Application.Current.MainWindow;

    public static void Info(DependencyObject? von, string titel, string text) =>
        MessageBox.Show(Fenster(von)!, text, titel, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Warnung(DependencyObject? von, string titel, string text) =>
        MessageBox.Show(Fenster(von)!, text, titel, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void Fehler(DependencyObject? von, string titel, string text) =>
        MessageBox.Show(Fenster(von)!, text, titel, MessageBoxButton.OK, MessageBoxImage.Error);

    public static bool Frage(DependencyObject? von, string titel, string text, bool warnung = false) =>
        MessageBox.Show(Fenster(von)!, text, titel, MessageBoxButton.YesNo,
            warnung ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>Anfrage an Mitarbeiter über das Portal ablegen und das Ergebnis melden.</summary>
    public static async Task PortalAnfrageAsync(DependencyObject von, string danach, Func<Task> arbeit)
    {
        try
        {
            await arbeit();
            Info(von, "Portal", $"Die Anfrage ist raus, der Mitarbeiter antwortet im Portal. {danach}\n\n" +
                                "Antworten kommen nach spätestens 10 Minuten an, sofort über „Aktualisieren“ unter „Mehr“.");
        }
        catch (Exception ex) when (ex is AbgleichFehler or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Fehler(von, "Anfrage fehlgeschlagen", ex.Message);
        }
    }

    /// <summary>Schreibschutz prüfen (guard): true = nicht bearbeiten.</summary>
    public static bool Gesperrt(DependencyObject? von)
    {
        if (!S.NurLesen) return false;
        Info(von, "Nur lesen", "Der Plan ist schreibgeschützt: " + S.NurLesenGrund +
                               "\n\nSpäter unter „Einstellungen → Verbindung / Sperre neu versuchen“ erneut probieren.");
        return true;
    }

    /// <summary>Hinweis auf nicht gesetzte Einträge.</summary>
    public static string WarnText(IReadOnlyList<string> warn)
    {
        if (warn.Count == 0) return "";
        var mehr = warn.Count > 8 ? $" … und {warn.Count - 8} weitere" : "";
        return "\n\nNicht gesetzt, weil für den Mitarbeiter nicht erlaubt:\n" + string.Join("\n", warn.Take(8)) + mehr;
    }

    /// <summary>Mindestruhezeit als Text.</summary>
    public static string RuheH => Core.Plan.Regeln.RuhezeitText(Core.Plan.Regeln.Ruhezeit(S.Lokal.Ruhezeit));
}

/// <summary>Seiten, die nach einer Planänderung von außen (Abgleich) neu gezeichnet werden.</summary>
public interface IPlanAnzeige
{
    void Neuzeichnen();
}
