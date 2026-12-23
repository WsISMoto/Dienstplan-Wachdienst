using System.IO;
using System.Windows;
using DienstplanWachdienst.Common.Einstellungen;
using DienstplanWachdienst.Common.Protokoll;
using DienstplanWachdienst.Common.Wpf;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.App;

public partial class App : Application
{
    public static OberflaechenEinstellungen Einstellungen { get; private set; } = new();
    public static DateiProtokoll Protokoll { get; private set; } = null!;
    public static Ablage Ablage { get; private set; } = null!;
    public static PlanSitzung Sitzung { get; private set; } = null!;
    /// <summary>Hinweis für den ersten Start (z. B. Datei defekt) – zeigt das Hauptfenster einmal an.</summary>
    public static string? StartHinweis { get; private set; }

    private static string EinstellungsDatei => Path.Combine(Ablage.Ordner, "oberflaeche.json");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // „--datenordner <pfad>“: eigener Datenordner zum Ausprobieren/Testen
        var i = Array.IndexOf(e.Args, "--datenordner");
        Ablage = i >= 0 && i + 1 < e.Args.Length ? new Ablage(Path.GetFullPath(e.Args[i + 1])) : Ablage.Standard();
        Protokoll = new DateiProtokoll(Path.Combine(Ablage.Ordner, "Protokolle"), "dienstplan");
        DispatcherUnhandledException += (_, a) =>
        {
            if (e.Args.Contains("--startprobe")) return;   // unbehandelt lassen: der Bau soll scheitern
            Protokoll.Schreiben("FEHLER", "App", "Unbehandelter Fehler", a.Exception);
            MessageBox.Show(a.Exception.Message, Programm.Name + " – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };
        Einstellungen = JsonEinstellungen.Laden<OberflaechenEinstellungen>(EinstellungsDatei);
        Design.Anwenden(this, Einstellungen.Farbschema);
        Protokoll.Schreiben("INFO", "App", $"Start {Programm.Name} {Programm.Version}");

        if (i >= 0) Protokoll.Schreiben("INFO", "Daten", $"Eigener Datenordner: {Ablage.Ordner}");
        var geladen = Ablage.Laden();
        Sitzung = new PlanSitzung(Ablage, geladen);
        StartHinweis = geladen.Hinweis;
        var haupt = new HauptFenster();
        MainWindow = haupt;
        haupt.Show();
        // „--startprobe“ (bauen.ps1): Fenster und alle Seiten einmal aufbauen und beenden, Fehler = Rückgabewert 1
        if (e.Args.Contains("--startprobe")) Dispatcher.BeginInvoke(new Action(() => haupt.Startprobe()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    public static void EinstellungenSpeichern()
    {
        Einstellungen.Farbschema = Design.Aktuell;
        JsonEinstellungen.Speichern(EinstellungsDatei, Einstellungen);
    }

    /// <summary>Einstellungen dieses PCs (lokal.json: Zugang, Mail, Abgleich) speichern.</summary>
    public static void LokalSpeichern() => Ablage.LokalSpeichern(Sitzung.Lokal);
}

/// <summary>Einstellungen der Oberfläche (pro Windows-Benutzer). Zugang und Mail stehen in lokal.json.</summary>
public sealed class OberflaechenEinstellungen
{
    public Farbschema Farbschema { get; set; } = Farbschema.Hell;
    public double? Breite { get; set; }
    public double? Hoehe { get; set; }
    public bool Maximiert { get; set; }
}
