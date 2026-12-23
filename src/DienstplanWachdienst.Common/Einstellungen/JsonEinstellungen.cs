using System.Text.Json;
using System.Text.Json.Serialization;

namespace DienstplanWachdienst.Common.Einstellungen;

/// <summary>
/// Lädt und speichert Einstellungen als JSON-Datei (gut lesbar, von Hand änderbar).
/// Fehlt die Datei oder ist sie beschädigt, werden Standardwerte verwendet.
/// </summary>
public static class JsonEinstellungen
{
    private static readonly JsonSerializerOptions Optionen = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Laden<T>(string datei) where T : new()
    {
        try
        {
            if (File.Exists(datei))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(datei), Optionen) ?? new T();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // beschädigte Datei: Standardwerte verwenden, Datei bleibt zur Analyse liegen
        }
        return new T();
    }

    /// <summary>Speichert atomar (erst temporäre Datei, dann ersetzen).</summary>
    public static void Speichern<T>(string datei, T einstellungen)
    {
        var ordner = Path.GetDirectoryName(Path.GetFullPath(datei));
        if (!string.IsNullOrEmpty(ordner))
            Directory.CreateDirectory(ordner);
        var tmp = datei + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(einstellungen, Optionen));
        File.Move(tmp, datei, overwrite: true);
    }
}
