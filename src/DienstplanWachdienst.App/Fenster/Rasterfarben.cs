using System.Windows.Media;
using DienstplanWachdienst.Common.Wpf;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>Farben des Planrasters für helles und dunkles Design.</summary>
public sealed record Rasterfarben(
    Brush Kopf, Brush KopfText, Brush Wochenende, Brush Feiertag, Brush Name, Brush Leer, Brush LeerWochenende,
    Brush Linie, Brush ZellLinie, Brush Auswahl, Brush Text, Brush Schlecht, Brush Unter, Brush Ueber, Brush Gut,
    Brush NichtNoetig, Brush LeerFeiertag)
{
    // Design „ruhig“: Flächen wie das Theme, Linien als Haarlinie, Ampelfarben für Bedeutung.
    public static readonly Rasterfarben Hell = new(
        B("#ECEFF4"), B("#111827"), B("#F2B66D"), B("#EE8F8F"), B("#FFFFFF"), B("#FFFFFF"), B("#FBE0BC"),
        B("#DDE1E7"), B("#E7EAEF"), B("#2E75B6"), B("#111827"), B("#C00000"), B("#F6C4C4"), B("#FBE3C2"),
        B("#D9EDDA"), B("#F4F6F9"), B("#F7C1C1"));

    public static readonly Rasterfarben Dunkel = new(
        B("#1A1E28"), B("#EEF0F5"), B("#8A5A24"), B("#8E3434"), B("#11141C"), B("#11141C"), B("#3F3020"),
        B("#2A303C"), B("#232833"), B("#5B9BD5"), B("#EEF0F5"), B("#F06A6A"), B("#5A2626"), B("#4E3B1E"),
        B("#1E3D24"), B("#161A23"), B("#432222"));

    public static Rasterfarben Aktuell => Design.Aktuell == Farbschema.Dunkel ? Dunkel : Hell;

    /// <summary>Schrift auf farbigen Dienst-Zellen (immer dunkel).</summary>
    public static readonly Brush DienstText = B("#1c1c1c");

    /// <summary>Schrift auf den blau gestreiften „U?“-Zellen (Streifen sind in beiden Designs hell).</summary>
    public static readonly Brush UrlaubText = B("#0C447C");

    // Kennzahl-Karten: Ampelfarben
    public static readonly Brush Rot = B("#C00000");
    public static readonly Brush Orange = B("#D9822B");
    public static readonly Brush Lila = B("#2E75B6");   // hellblau (früher lila)
    public static readonly Brush Gruen = B("#2E7D32");

    public static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Pinsel für eine Dienstart-Farbe (#RRGGBB) oder null.</summary>
    public static Brush? Dienstfarbe(string? hex)
    {
        if (!Core.Plan.Regeln.FarbeOk(hex)) return null;
        if (!Farben.TryGetValue(hex!, out var b)) Farben[hex!] = b = B(hex!);
        return b;
    }

    private static readonly Dictionary<string, Brush> Farben = new(StringComparer.OrdinalIgnoreCase);
}
