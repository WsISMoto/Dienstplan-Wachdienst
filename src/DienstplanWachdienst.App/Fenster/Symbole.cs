using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>
/// Linien-Icons (24er-Raster, Strich 1,5, runde Enden) statt Emoji,
/// nach Lucide (ISC, teilweise MIT/Feather), Lizenztext in docs/lizenzen/Lucide.txt.
/// Farbe kommt aus einem Theme-Schlüssel, damit hell/dunkel wirkt.
/// </summary>
public static class Symbole
{
    private static readonly Dictionary<string, string> Pfade = new()
    {
        ["mond"] = "M12 3A6 6 0 0 0 21 12A9 9 0 1 1 12 3Z",
        ["sonne"] = "M8 12A4 4 0 1 0 16 12A4 4 0 1 0 8 12Z M12 2V4 M12 20V22 M4.93 4.93L6.34 6.34 " +
                    "M17.66 17.66L19.07 19.07 M2 12H4 M20 12H22 M6.34 17.66L4.93 19.07 M19.07 4.93L17.66 6.34",
        ["links"] = "M15 18L9 12L15 6",
        ["rechts"] = "M9 18L15 12L9 6",
        ["neu"] = "M3 12A9 9 0 0 1 18 5.3L21 8 M21 3V8H16 M21 12A9 9 0 0 1 6 18.7L3 16 M8 16H3V21",
    };

    /// <summary>Icon in <paramref name="groesse"/> px; <paramref name="farbe"/> ist ein Theme-Schlüssel (z. B. "Dw.Text").</summary>
    public static FrameworkElement Icon(string name, double groesse = 18, string farbe = "Dw.TextGedimmt")
    {
        var p = new Path
        {
            Data = Geometry.Parse(Pfade[name]),
            StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        p.SetResourceReference(Shape.StrokeProperty, farbe);
        // festes 24er-Raster, damit alle Icons gleich groß wirken
        var raster = new Grid { Width = 24, Height = 24 };
        raster.Children.Add(p);
        return new Viewbox { Width = groesse, Height = groesse, Child = raster, VerticalAlignment = VerticalAlignment.Center };
    }
}
