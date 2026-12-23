using System.Text.Json;
using System.Text.Json.Nodes;

namespace DienstplanWachdienst.Core.Daten;

/// <summary>Ergebnis des Ladens (mit Hinweis, falls eine Datei beschädigt war).</summary>
public sealed record GeladeneDaten(Plandaten Plan, LokaleDaten Lokal, string? Hinweis);

/// <summary>Lokale Ablage dieses PCs: daten.json (Plan bzw. Kopie des gemeinsamen Plans) und lokal.json (Einstellungen).</summary>
public sealed class Ablage(string ordner)
{
    public const string DatenName = "daten.json";
    public const string LokalName = "lokal.json";

    public string Ordner { get; } = ordner;
    public string DatenDatei => Path.Combine(Ordner, DatenName);
    public string LokalDatei => Path.Combine(Ordner, LokalName);

    /// <summary>Standardort: AppData\Roaming\Dienstplan-Wachdienst.</summary>
    public static Ablage Standard() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Programm.PlanOrdner));

    public GeladeneDaten Laden()
    {
        Directory.CreateDirectory(Ordner);
        string? hinweis = null;
        JsonObject? daten = null, lokal = null;
        try
        {
            if (File.Exists(DatenDatei)) daten = Json.Objekt(File.ReadAllBytes(DatenDatei));
            if (File.Exists(LokalDatei)) lokal = Json.Objekt(File.ReadAllBytes(LokalDatei));
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // kaputte Datei sichern, nicht überschreiben
            foreach (var f in new[] { DatenDatei, LokalDatei })
                if (File.Exists(f)) File.Move(f, f + ".defekt", overwrite: true);
            hinweis = $"Datendatei konnte nicht gelesen werden ({e.Message}). Sie wurde mit der Endung .defekt gesichert.";
            daten = lokal = null;
        }
        var plan = daten is null ? Plandaten.Neu() : Plandaten.AusJson(daten);
        var l = new LokaleDaten(lokal);
        l.KennwoerterSchuetzen();
        return new GeladeneDaten(plan, l, hinweis);
    }

    public void Speichern(Plandaten plan, LokaleDaten lokal)
    {
        Schreiben(DatenDatei, plan.GemeinsamerTeil());
        LokalSpeichern(lokal);
    }

    public void LokalSpeichern(LokaleDaten lokal)
    {
        lokal.KennwoerterSchuetzen();
        Schreiben(LokalDatei, lokal.Wurzel);
    }

    /// <summary>Atomar schreiben (erst .tmp, dann ersetzen).</summary>
    private void Schreiben(string datei, JsonNode inhalt)
    {
        Directory.CreateDirectory(Ordner);
        File.WriteAllBytes(datei + ".tmp", Json.Bytes(inhalt, eingerueckt: true));
        File.Move(datei + ".tmp", datei, overwrite: true);
    }
}
