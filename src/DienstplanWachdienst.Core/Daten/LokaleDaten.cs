using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Common.Sicherheit;

namespace DienstplanWachdienst.Core.Daten;

/// <summary>
/// Nur für diesen PC (lokal.json): Zugangsdaten, Mail-Einstellungen, Abgleich
/// (<c>{settings, sync, window}</c>). Kennwörter verschlüsselt (Windows-DPAPI, „dpapi:…“).
/// </summary>
public sealed class LokaleDaten
{
    public const string StandardMailText =
        "Hallo {name},\n\nanbei dein Dienstplan für {monat}.\n\n" +
        "Bei Fragen oder Änderungswünschen melde dich bitte rechtzeitig.\n\nViele Grüße";

    private static readonly string[] Kennwoerter = ["nc_pass", "smtp_pass"];

    public JsonObject Wurzel { get; }

    public LokaleDaten(JsonObject? wurzel = null)
    {
        Wurzel = wurzel ?? new JsonObject();
        StandardsErgaenzen();
    }

    public JsonObject Einstellungen => Wurzel.Unterobjekt("settings");
    public JsonObject Abgleich => Wurzel.Unterobjekt("sync");

    private void StandardsErgaenzen()
    {
        var s = Einstellungen;
        foreach (var (k, v) in new (string, string)[]
                 {
                     ("smtp_host", ""), ("smtp_port", "465"), ("smtp_security", "SSL"), ("smtp_user", ""),
                     ("smtp_pass", ""), ("mail_from", ""), ("mail_subject", "Dienstplan {monat}"),
                     ("mail_body", StandardMailText), ("nc_url", ""), ("nc_user", ""), ("nc_pass", ""), ("firma", ""),
                     ("holiday_state", "Nur bundesweite Feiertage"), ("holiday_extra", ""), ("rest_hours", "11"), ("work_period", "gesetz"), ("portal", ""),
                     ("chief_mail", ""),
                 })
            s.Vorgabe(k, v);
        var y = Abgleich;
        y.Vorgabe("enabled", false);
        y.Vorgabe("viewer", false);
        y.Vorgabe("folder", Programm.PlanOrdner);
        y.Vorgabe("editor", Environment.UserName);
        Wurzel.Vorgabe("window", new JsonObject { ["geometry"] = "", ["state"] = "normal" });
    }

    // ----------------------------------------------------------------- Nextcloud und Abgleich
    public string NcUrl { get => Einstellungen.Text("nc_url"); set => Einstellungen["nc_url"] = value.Trim(); }
    public string NcBenutzer { get => Einstellungen.Text("nc_user"); set => Einstellungen["nc_user"] = value.Trim(); }
    public string NcPasswort
    {
        get => Geheimnis.Lesen(Einstellungen.Text("nc_pass"));
        set => Einstellungen["nc_pass"] = Geheimnis.Schuetzen(value);
    }

    public NextcloudZugang Zugang => new(NcUrl, NcBenutzer, NcPasswort);

    /// <summary>„Plan auf Nextcloud speichern“ eingeschaltet.</summary>
    public bool AbgleichAn { get => Abgleich.Wahr("enabled"); set => Abgleich["enabled"] = value; }
    /// <summary>Nur ansehen: lädt den Plan, sperrt nichts.</summary>
    public bool NurAnsehen { get => Abgleich.Wahr("viewer"); set => Abgleich["viewer"] = value; }
    public string Ordner { get => Abgleich.Text("folder"); set => Abgleich["folder"] = value.Trim().Trim('/'); }
    /// <summary>Name in der Sperre („wird gerade von … bearbeitet“).</summary>
    public string Bearbeiter { get => Abgleich.Text("editor"); set => Abgleich["editor"] = value.Trim(); }

    // ----------------------------------------------------------------- Mail und Planung
    public string SmtpHost { get => Einstellungen.Text("smtp_host"); set => Einstellungen["smtp_host"] = value.Trim(); }
    public string SmtpPort { get => Einstellungen.Text("smtp_port"); set => Einstellungen["smtp_port"] = value.Trim(); }
    /// <summary>SSL | STARTTLS | Keine</summary>
    public string SmtpSicherheit { get => Einstellungen.Text("smtp_security"); set => Einstellungen["smtp_security"] = value; }
    public string SmtpBenutzer { get => Einstellungen.Text("smtp_user"); set => Einstellungen["smtp_user"] = value.Trim(); }
    public string SmtpPasswort
    {
        get => Geheimnis.Lesen(Einstellungen.Text("smtp_pass"));
        set => Einstellungen["smtp_pass"] = Geheimnis.Schuetzen(value);
    }
    public string Absender { get => Einstellungen.Text("mail_from"); set => Einstellungen["mail_from"] = value.Trim(); }
    public string Betreff { get => Einstellungen.Text("mail_subject"); set => Einstellungen["mail_subject"] = value; }
    public string MailText { get => Einstellungen.Text("mail_body"); set => Einstellungen["mail_body"] = value; }
    public string ChefMail { get => Einstellungen.Text("chief_mail"); set => Einstellungen["chief_mail"] = value.Trim(); }
    public string Firma { get => Einstellungen.Text("firma"); set => Einstellungen["firma"] = value; }
    /// <summary>Auswahl (gespeichert wird der Name).</summary>
    public static readonly string[] Bundeslaender =
    [
        "Nur bundesweite Feiertage", "Baden-Württemberg", "Bayern", "Berlin", "Brandenburg", "Bremen", "Hamburg", "Hessen",
        "Mecklenburg-Vorpommern", "Niedersachsen", "Nordrhein-Westfalen", "Rheinland-Pfalz", "Saarland", "Sachsen",
        "Sachsen-Anhalt", "Schleswig-Holstein", "Thüringen",
    ];

    public string Bundesland { get =>Einstellungen.Text("holiday_state"); set => Einstellungen["holiday_state"] = value; }
    public string ExtraFeiertage { get => Einstellungen.Text("holiday_extra"); set => Einstellungen["holiday_extra"] = value; }
    public string Ruhezeit { get => Einstellungen.Text("rest_hours"); set => Einstellungen["rest_hours"] = value; }
    /// <summary>Arbeitszeit-Schnitt über 12 Monate laut Tarifvertrag statt der Zeiträume des ArbZG.</summary>
    public bool ArbeitszeitTarif { get => Einstellungen.Text("work_period") == "tarif"; set => Einstellungen["work_period"] = value ? "tarif" : "gesetz"; }

    /// <summary>Verbindung zum Portal (Web-App der Mitarbeiter) – aus, solange sie niemand einschaltet.</summary>
    public bool PortalAn { get => Einstellungen.Text("portal") == "1"; set => Einstellungen["portal"] = value ? "1" : ""; }

    // ----------------------------------------------------------------- Für alle PCs gleiche Einstellungen
    /// <summary>
    /// Einstellungen, die für alle PCs gelten und über die Nextcloud verteilt werden (einstellungen.json im Plan-Ordner).
    /// Nicht dabei: Kennwörter (DPAPI gilt nur für diesen Windows-Benutzer), Nextcloud-Zugang, Fenster.
    /// </summary>
    public static readonly string[] GemeinsameSchluessel =
    [
        "firma", "holiday_state", "holiday_extra", "rest_hours", "work_period", "portal", "chief_mail",
        "smtp_host", "smtp_port", "smtp_security", "smtp_user", "mail_from", "mail_subject", "mail_body",
    ];

    /// <summary>Gemeinsame Einstellungen wurden hier geändert, aber noch nicht auf die Nextcloud gebracht.</summary>
    public bool EinstellungenOffen
    {
        get => Abgleich.Wahr("settings_pending");
        set
        {
            if (value) Abgleich["settings_pending"] = true;
            else Abgleich.Remove("settings_pending");
        }
    }

    /// <summary>Die gemeinsamen Einstellungen als Objekt (für einstellungen.json).</summary>
    public JsonObject GemeinsameEinstellungen()
    {
        var o = new JsonObject();
        foreach (var k in GemeinsameSchluessel) o[k] = Einstellungen.Text(k);
        return o;
    }

    /// <summary>Übernimmt die gemeinsamen Einstellungen von der Nextcloud; true = es hat sich etwas geändert.</summary>
    public bool GemeinsameUebernehmen(JsonObject? von)
    {
        if (von is null) return false;
        var geaendert = false;
        foreach (var k in GemeinsameSchluessel)
        {
            if (!von.ContainsKey(k)) continue;
            var neu = von.Text(k);
            if (Einstellungen.Text(k) == neu) continue;
            Einstellungen[k] = neu;
            geaendert = true;
        }
        return geaendert;
    }

    /// <summary>Unterscheiden sich die gemeinsamen Einstellungen von <paramref name="vorher"/>?</summary>
    public bool GemeinsameGeaendert(JsonObject vorher) => !JsonNode.DeepEquals(vorher, GemeinsameEinstellungen());

    /// <summary>Alle Kennwörter verschlüsseln.</summary>
    public void KennwoerterSchuetzen()
    {
        foreach (var k in Kennwoerter)
            Einstellungen[k] = Geheimnis.Schuetzen(Einstellungen.Text(k));
    }
}
