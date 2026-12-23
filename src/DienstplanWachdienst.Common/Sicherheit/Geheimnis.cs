using System.Security.Cryptography;
using System.Text;

namespace DienstplanWachdienst.Common.Sicherheit;

/// <summary>
/// Speichert Kennwörter (z. B. Nextcloud-App-Passwort, SMTP) verschlüsselt mit Windows-DPAPI:
/// nur derselbe Windows-Benutzer auf demselben PC kann sie wieder lesen. Gespeichert wird „dpapi:&lt;base64&gt;“.
/// Alte Einstellungen mit Klartext werden beim Lesen unverändert zurückgegeben (und beim nächsten Speichern geschützt).
/// </summary>
public static class Geheimnis
{
    private const string Praefix = "dpapi:";
    private static readonly byte[] Zusatz = "Dienstplan-Wachdienst"u8.ToArray();

    public static bool IstGeschuetzt(string? wert) => wert?.StartsWith(Praefix, StringComparison.Ordinal) == true;

    public static string Schuetzen(string? klartext)
    {
        if (string.IsNullOrEmpty(klartext) || IstGeschuetzt(klartext)) return klartext ?? "";
        if (!OperatingSystem.IsWindows()) return klartext;
        var roh = ProtectedData.Protect(Encoding.UTF8.GetBytes(klartext), Zusatz, DataProtectionScope.CurrentUser);
        return Praefix + Convert.ToBase64String(roh);
    }

    /// <summary>Klartext zurück; bei fremdem Benutzer/PC (nicht entschlüsselbar) eine leere Zeichenkette.</summary>
    public static string Lesen(string? gespeichert)
    {
        if (string.IsNullOrEmpty(gespeichert)) return "";
        if (!IstGeschuetzt(gespeichert)) return gespeichert;
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            var roh = Convert.FromBase64String(gespeichert[Praefix.Length..]);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(roh, Zusatz, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return "";
        }
    }
}
