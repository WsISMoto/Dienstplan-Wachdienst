using System.Windows;

namespace DienstplanWachdienst.Common.Wpf;

public enum Farbschema
{
    Hell,
    Dunkel,
}

/// <summary>Schaltet das Farbschema zur Laufzeit um (tauscht das Farb-Wörterbuch aus).</summary>
public static class Design
{
    private const string Basis = "pack://application:,,,/DienstplanWachdienst.Common.Wpf;component/Themes/";

    public static Farbschema Aktuell { get; private set; } = Farbschema.Hell;

    public static event EventHandler? Geaendert;

    public static void Anwenden(Application app, Farbschema schema)
    {
        var neu = new ResourceDictionary
        {
            Source = new Uri(Basis + (schema == Farbschema.Dunkel ? "Farben.Dunkel.xaml" : "Farben.Hell.xaml"), UriKind.Absolute),
        };

        // Vorhandenes Farb-Wörterbuch suchen (direkt oder in Dw.xaml verschachtelt) und ersetzen
        if (!Ersetzen(app.Resources, neu))
            app.Resources.MergedDictionaries.Insert(0, neu);

        Aktuell = schema;
        Geaendert?.Invoke(null, EventArgs.Empty);
    }

    public static void Umschalten(Application app) =>
        Anwenden(app, Aktuell == Farbschema.Hell ? Farbschema.Dunkel : Farbschema.Hell);

    private static bool Ersetzen(ResourceDictionary wurzel, ResourceDictionary neu)
    {
        var liste = wurzel.MergedDictionaries;
        for (var i = 0; i < liste.Count; i++)
        {
            var quelle = liste[i].Source?.OriginalString ?? "";
            if (quelle.Contains("/Themes/Farben.", StringComparison.OrdinalIgnoreCase))
            {
                liste[i] = neu;
                return true;
            }
            if (Ersetzen(liste[i], neu))
                return true;
        }
        return false;
    }
}
