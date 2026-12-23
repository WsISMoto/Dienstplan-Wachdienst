namespace DienstplanWachdienst.Core;

/// <summary>Name, Version und feste Ordner des Programms.</summary>
public static class Programm
{
    public const string Name = "Dienstplan Wachdienst";

    /// <summary>Vorgabe für den Nextcloud-Ordner des gemeinsamen Plans und Name des lokalen Datenordners.</summary>
    public const string PlanOrdner = "Dienstplan-Wachdienst";

    /// <summary>Version aus der Programmdatei (Directory.Build.props), z. B. „1.0“ oder „1.0.1“.</summary>
    public static string Version { get; } = VersionText(typeof(Programm).Assembly.GetName().Version);

    internal static string VersionText(Version? v) =>
        v is null ? "0" : v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}
