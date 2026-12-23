using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DienstplanWachdienst.Common.Tests;

/// <summary>
/// Prüft die WPF-Ressourcen ohne Windows: Schlüssel eindeutig, Farben hell/dunkel vollständig,
/// jede Referenz vorhanden und vom richtigen Typ (Style= nur auf Stile, Background= usw. nie auf Stile).
/// Hintergrund: Ein Stil und eine Farbe mit demselben Schlüssel führten unter Windows zum Absturz.
/// Programme mit eigenem XAML rufen <see cref="Pruefen"/> mit ihrem Quellordner auf.
/// </summary>
public static partial class XamlPruefung
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [GeneratedRegex(@"\{(?:Static|Dynamic)Resource\s+([^}\s]+)\}")]
    private static partial Regex Referenz();

    /// <summary>src-Ordner (über den Pfad dieser Quelldatei, unabhängig vom Bauordner).</summary>
    public static string CommonSrc([CallerFilePath] string datei = "") => Path.GetDirectoryName(Path.GetDirectoryName(datei))!;

    public static string Thema(string datei) => Path.Combine(CommonSrc(), "DienstplanWachdienst.Common.Wpf", "Themes", datei);

    /// <summary>Schlüssel → Elementname (z. B. "SolidColorBrush", "Style").</summary>
    public static Dictionary<string, string> Schluessel(string datei)
    {
        var dict = new Dictionary<string, string>();
        foreach (var e in XDocument.Load(datei).Root!.Elements())
        {
            var key = (string?)e.Attribute(X + "Key");
            if (key is null) continue;
            Assert.True(dict.TryAdd(key, e.Name.LocalName), $"Schlüssel {key} doppelt in {Path.GetFileName(datei)}");
        }
        return dict;
    }

    /// <summary>Alle Dw.*-Referenzen in den XAML-Dateien unter <paramref name="ordner"/> prüfen.</summary>
    public static List<string> Pruefen(string ordner)
    {
        var alle = Schluessel(Thema("Farben.Hell.xaml"))
            .Concat(Schluessel(Thema("Steuerelemente.xaml")))
            .ToDictionary(k => k.Key, k => k.Value);
        var fehler = new List<string>();
        var dateien = Directory.EnumerateFiles(ordner, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        foreach (var datei in dateien)
        foreach (var attr in XDocument.Load(datei).Descendants().Attributes())
        foreach (Match m in Referenz().Matches(attr.Value))
        {
            var key = m.Groups[1].Value;
            if (!key.StartsWith("Dw.")) continue;
            var ort = $"{Path.GetFileName(datei)}: {attr.Parent!.Name.LocalName}.{attr.Name.LocalName}={key}";
            if (!alle.TryGetValue(key, out var typ))
            {
                fehler.Add("fehlt – " + ort);
                continue;
            }
            var willStil = attr.Name.LocalName is "Style" or "BasedOn";
            if (willStil != (typ == "Style"))
                fehler.Add($"falscher Typ ({typ}) – " + ort);
        }
        return fehler;
    }
}

public class XamlRessourcenTests
{
    [Fact]
    public void Farben_und_Stile_haben_keine_gemeinsamen_Schluessel() =>
        Assert.Empty(XamlPruefung.Schluessel(XamlPruefung.Thema("Farben.Hell.xaml")).Keys
            .Intersect(XamlPruefung.Schluessel(XamlPruefung.Thema("Steuerelemente.xaml")).Keys));

    [Fact]
    public void Hell_und_Dunkel_haben_dieselben_Schluessel() =>
        Assert.Equal(XamlPruefung.Schluessel(XamlPruefung.Thema("Farben.Hell.xaml")).Keys.Order(),
            XamlPruefung.Schluessel(XamlPruefung.Thema("Farben.Dunkel.xaml")).Keys.Order());

    [Fact]
    public void Alle_Referenzen_existieren_und_passen_zum_Typ()
    {
        var fehler = XamlPruefung.Pruefen(XamlPruefung.CommonSrc());
        Assert.True(fehler.Count == 0, string.Join(Environment.NewLine, fehler));
    }
}
