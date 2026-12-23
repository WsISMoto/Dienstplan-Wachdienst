using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Grundgerüst eines Dialogs im einheitlichen Design: Titel oben, Inhalt, Knopfleiste unten.</summary>
public class DialogFenster : Window
{
    protected readonly DockPanel Leiste = new() { LastChildFill = false, Margin = new Thickness(18, 8, 18, 14) };
    protected readonly DockPanel Koerper = new() { Margin = new Thickness(18, 14, 18, 0) };

    public DialogFenster(DependencyObject? besitzer, string titel, double breite = 640)
    {
        Title = titel;
        Width = breite;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Owner = Ui.Fenster(besitzer);
        SetResourceReference(StyleProperty, "Dw.Stil.Fenster");
        var wurzel = new DockPanel();
        DockPanel.SetDock(Leiste, Dock.Bottom);
        wurzel.Children.Add(Leiste);
        wurzel.Children.Add(Koerper);
        Content = wurzel;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    protected void Titelzeile(string text, string? unter = null)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        p.Children.Add(Ui.Text(text, 15, true));
        if (unter is not null)
        {
            var u = Ui.Text(unter, 12, gedimmt: true);
            u.Margin = new Thickness(0, 2, 0, 0);
            p.Children.Add(u);
        }
        DockPanel.SetDock(p, Dock.Top);
        Koerper.Children.Insert(0, p);
    }

    /// <summary>Knopf rechts in der Leiste (in Lesereihenfolge von links nach rechts hinzufügen).</summary>
    protected Button RechtsKnopf(string text, RoutedEventHandler klick, bool primaer = false)
    {
        var b = Ui.Knopf(text, klick, primaer);
        b.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(b, Dock.Right);
        Leiste.Children.Insert(0, b);
        return b;
    }

    protected Button LinksKnopf(string text, RoutedEventHandler klick)
    {
        var b = Ui.Knopf(text, klick);
        b.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(b, Dock.Left);
        Leiste.Children.Add(b);
        return b;
    }
}

/// <summary>Formular mit Eingabefeldern. Prüft beim OK und bleibt bei Fehlern offen.</summary>
public sealed class FormularDialog : DialogFenster
{
    private readonly Dictionary<string, Func<string>> _werte = [];
    private readonly Func<Dictionary<string, string>, string?>? _pruefen;
    public Dictionary<string, string>? Ergebnis { get; private set; }

    private static readonly string[] Palette =
    [
        "#FFE699", "#C9E4A8", "#F8CBAD", "#9DC3E6", "#D9C3E8", "#A9D9D0", "#E7E6E6", "#F4B183", "#FF9999", "#D9D2E9",
        "#FFF2CC", "#E2EFDA", "#FCE4D6", "#DDEBF7", "#BDD7EE", "#C6E0B4", "#FFD966", "#F4B084", "#A9D08E", "#8EA9DB",
        "#B4A7D6", "#D5A6BD", "#FFFFFF", "#BFBFBF",
    ];

    private FormularDialog(DependencyObject? besitzer, string titel, IReadOnlyList<Feld> felder,
        IReadOnlyDictionary<string, string> start, string? hinweis, Func<Dictionary<string, string>, string?>? pruefen)
        : base(besitzer, titel, 680)
    {
        _pruefen = pruefen;
        Titelzeile(titel);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBox? erstes = null;
        foreach (var f in felder)
        {
            var wert = start.TryGetValue(f.Schluessel, out var w) ? w : "";
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var zeile = g.RowDefinitions.Count - 1;
            if (f.Art == "check")
            {
                var c = Ui.Haken("", wert.Length > 0);
                c.Content = Ui.Text(f.Beschriftung);
                c.Margin = new Thickness(0, 6, 0, 3);
                Grid.SetRow(c, zeile);
                Grid.SetColumnSpan(c, 2);
                g.Children.Add(c);
                _werte[f.Schluessel] = () => c.IsChecked == true ? "1" : "";
                continue;
            }
            var l = Ui.Text(f.Beschriftung);
            l.MaxWidth = 300;
            l.Margin = new Thickness(0, 6, 12, 0);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, zeile);
            g.Children.Add(l);
            var t = new TextBox { Text = wert, Margin = new Thickness(0, 3, 0, 3) };
            if (f.Art == "mehrzeilig")
            {
                t.AcceptsReturn = true;
                t.TextWrapping = TextWrapping.Wrap;
                t.Height = 90;
                t.MinWidth = 320;
                t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                l.VerticalAlignment = VerticalAlignment.Top;
            }
            erstes ??= t;
            _werte[f.Schluessel] = () => t.Text.Trim();
            UIElement feld = t;
            if (f.Art == "color") feld = Farbfeld(t);
            Grid.SetRow(feld, zeile);
            Grid.SetColumn(feld, 1);
            g.Children.Add(feld);
        }
        if (hinweis is not null)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var h = Ui.Text(hinweis, 12, gedimmt: true);
            h.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(h, g.RowDefinitions.Count - 1);
            Grid.SetColumnSpan(h, 2);
            g.Children.Add(h);
        }
        Koerper.Children.Add(new ScrollViewer { Content = g, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        RechtsKnopf("OK", (_, _) => Ok(), primaer: true).IsDefault = true;
        RechtsKnopf("Abbrechen", (_, _) => Close()).IsCancel = true;
        Loaded += (_, _) => erstes?.Focus();
    }

    private UIElement Farbfeld(TextBox t)
    {
        var p = new DockPanel();
        var muster = new Border { Width = 28, Margin = new Thickness(8, 4, 4, 4), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) };
        muster.SetResourceReference(Border.BorderBrushProperty, "Dw.Rand");
        void Zeigen()
        {
            if (Rasterfarben.Dienstfarbe(t.Text.Trim()) is { } b) muster.Background = b;
            else muster.SetResourceReference(Border.BackgroundProperty, "Dw.Flaeche");
        }
        t.TextChanged += (_, _) => Zeigen();
        Zeigen();
        var menue = new ContextMenu();
        var raster = new WrapPanel { Width = 6 * 30 };
        foreach (var hex in Palette)
        {
            var feld = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(2), Background = Rasterfarben.B(hex), ToolTip = hex,
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Cursor = Cursors.Hand,
            };
            feld.Click += (_, _) =>
            {
                t.Text = hex;
                menue.IsOpen = false;
            };
            raster.Children.Add(feld);
        }
        menue.Items.Add(new MenuItem { Header = raster, StaysOpenOnClick = true });
        var knopf = Ui.Knopf("Farbe …", (s, _) =>
        {
            menue.PlacementTarget = (UIElement)s;
            menue.IsOpen = true;
        });
        knopf.Margin = new Thickness(4, 3, 0, 3);
        DockPanel.SetDock(knopf, Dock.Right);
        DockPanel.SetDock(muster, Dock.Right);
        p.Children.Add(knopf);
        p.Children.Add(muster);
        t.Margin = new Thickness(0, 3, 0, 3);
        p.Children.Add(t);
        return p;
    }

    private void Ok()
    {
        var r = _werte.ToDictionary(kv => kv.Key, kv => kv.Value());
        if (_pruefen?.Invoke(r) is { } fehler)
        {
            Ui.Fehler(this, Title, fehler);
            return;
        }
        Ergebnis = r;
        Close();
    }

    /// <summary>Formular zeigen; null = abgebrochen.</summary>
    public static Dictionary<string, string>? Zeigen(DependencyObject? besitzer, string titel, IReadOnlyList<Feld> felder,
        IReadOnlyDictionary<string, string> start, string? hinweis = null, Func<Dictionary<string, string>, string?>? pruefen = null)
    {
        var d = new FormularDialog(besitzer, titel, felder, start, hinweis, pruefen);
        d.ShowDialog();
        return d.Ergebnis;
    }
}

/// <summary>Text zum Lesen (z. B. Besetzungslücken).</summary>
public sealed class TextDialog : DialogFenster
{
    public TextDialog(DependencyObject? besitzer, string titel, string ueberschrift, string? unter, string text)
        : base(besitzer, titel, 720)
    {
        Titelzeile(ueberschrift, unter);
        var t = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 420, Margin = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas, Segoe UI"),
        };
        Koerper.Children.Add(t);
        RechtsKnopf("Schließen", (_, _) => Close(), primaer: true).IsCancel = true;
    }
}
