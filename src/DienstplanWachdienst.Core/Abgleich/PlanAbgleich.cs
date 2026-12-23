using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Core.Abgleich;

/// <summary>Was die Oberfläche bei einer fremden Sperre gewählt hat.</summary>
public enum SperrWahl { NurAnsehen, Uebernehmen, Beenden }

/// <summary>Rückfragen an den Benutzer während des Verbindens (die Oberfläche zeigt dafür Dialoge).</summary>
public interface IAbgleichFragen
{
    void Status(string text);
    /// <summary>Sperre ohne Lebenszeichen seit <paramref name="minuten"/> Minuten übernehmen?</summary>
    Task<bool> VeralteteSperreUebernehmenAsync(string wer, int minuten);
    Task<SperrWahl> GesperrtAsync(string wer);
    /// <summary>Erster Abgleich, auf der Nextcloud liegt schon ein Plan: true = laden, false = lokalen hochladen, null = abbrechen.</summary>
    Task<bool?> ErsterAbgleichAsync();
}

/// <summary>Wem gehört die Sperre gerade? Unklar = nicht feststellbar (Netz, Serverfehler, beschädigte Datei).</summary>
public enum SperrLage { Meine, Verloren, Unklar }

public enum AbgleichZustand
{
    /// <summary>Dieser PC hält die Sperre und darf bearbeiten.</summary>
    Bearbeiten,
    /// <summary>Plan wird angezeigt, aber nicht gespeichert (gesperrt, Betrachter, offline).</summary>
    NurLesen,
    /// <summary>Abgleich nicht eingeschaltet bzw. beim ersten Abgleich abgebrochen.</summary>
    Aus,
    /// <summary>Benutzer möchte das Programm beenden.</summary>
    Beenden,
}

/// <param name="Plan">Neuer Stand von der Nextcloud (null = lokalen Stand behalten).</param>
public sealed record AbgleichErgebnis(AbgleichZustand Zustand, string Grund, Plandaten? Plan, string? GefundenerOrdner = null)
{
    /// <summary>Technische Fehlermeldung (Verbindung fehlgeschlagen).</summary>
    public string? Fehler { get; init; }
}

/// <summary>Eine wartende Änderung aus dem Portal (aenderungen/&lt;id&gt;.json), z. B. ein genehmigter Urlaubstag.</summary>
public sealed record PortalAenderung(string Datei, JsonObject Inhalt);

/// <summary>Ergebnis einer übernommenen Portal-Änderung (für aenderungen/ergebnis/&lt;id&gt;.json).</summary>
public sealed record PortalErgebnis(string Datei, string Id, bool Ok, string Text);

/// <summary>
/// Gemeinsamer Plan auf der Nextcloud: Wer bearbeitet, legt sperre.json an (If-None-Match: *) und erneuert sie alle 10 Minuten.
/// Ohne Lebenszeichen seit 30 Minuten gilt sie als veraltet. Das Portal sperrt nur kurz (host „Portal“) oder legt
/// Änderungen in aenderungen/ ab, die der PC mit der Sperre übernimmt.
/// </summary>
public sealed partial class PlanAbgleich(WebDav dav, LokaleDaten lokal, string? sicherungsOrdner = null)
{
    public const string SperrName = "sperre.json";
    public const string DatenName = "daten.json";
    public const int VeraltetNachMinuten = 30;
    public static readonly TimeSpan Herzschlag = TimeSpan.FromMinutes(10);
    public const string AenderungsOrdner = "aenderungen";
    /// <summary>Kennung des Portals in sperre.json (host) und aenderungen/ (von).</summary>
    public const string PortalHost = "Portal";
    public static readonly TimeSpan PortalAbfrage = TimeSpan.FromMinutes(1);

    /// <summary>Wartezeit, während das Portal speichert (Tests setzen sie auf 0).</summary>
    public TimeSpan PortalWarten { get; init; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>Kennung dieses PCs in der Sperre.</summary>
    public static string Host => $"{Environment.MachineName} ({Programm.Name})";

    private string Ordner => lokal.Ordner.Trim('/');
    private WebDav Dav => dav;   // für PortalAustausch.cs
    private string Pfad(string name) => $"{Ordner}/{name}";

    public static string UtcJetzt() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static double MinutenSeit(string? iso, DateTime? jetzt = null)
    {
        if (!DateTime.TryParseExact(iso, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
            return 1_000_000;
        return ((jetzt ?? DateTime.UtcNow) - t).TotalMinutes;
    }

    public JsonObject SperrInhalt(string? seit = null)
    {
        var jetzt = UtcJetzt();
        return new JsonObject { ["editor"] = lokal.Bearbeiter, ["host"] = Host, ["since"] = seit ?? jetzt, ["beat"] = jetzt };
    }

    /// <summary>Bearbeiter-Name, unter dem die Sperre angelegt wurde (er kann in den Einstellungen inzwischen geändert sein).</summary>
    public string? SperreAls { get; init; }

    private bool IstMeine(JsonObject? s) =>
        s is not null && (s.Text("editor") == lokal.Bearbeiter || s.Text("editor") == SperreAls) && s.Text("host") == Host;

    private static string Wer(JsonObject s) =>
        $"{s.Text("editor", "?")} (seit {s.Text("since", "?").Replace('T', ' ')[..Math.Min(16, s.Text("since", "?").Length)]} UTC)";

    // ----------------------------------------------------------------- JSON lesen/schreiben
    private async Task<(int Status, JsonObject? Inhalt, byte[]? Roh)> JsonLesenAsync(string pfad)
    {
        var d = await dav.LesenAsync(pfad).ConfigureAwait(false);
        if (!d.Gefunden) return (d.Status, null, null);
        try
        {
            return (200, Json.Objekt(d.Inhalt!), d.Inhalt);
        }
        catch (JsonException)
        {
            return (200, null, d.Inhalt);
        }
    }

    private Task<int> JsonSchreibenAsync(string pfad, JsonNode inhalt, bool nurWennNeu = false) =>
        dav.SchreibenAsync(pfad, Json.Bytes(inhalt), "application/json", nurWennNeu);

    private static bool Ok(int status) => status is 200 or 201 or 204;

    // ----------------------------------------------------------------- Plan-Ordner suchen
    /// <summary>Wo der Plan-Ordner liegen kann: wie eingestellt, sonst als Freigabe oben oder im Ordner „Shared“.</summary>
    public static List<string> OrdnerKandidaten(string? ordner)
    {
        var f = string.IsNullOrWhiteSpace(ordner) ? Programm.PlanOrdner : ordner.Trim('/');
        var name = f.Split('/').Last();
        return new[] { f, name, $"Shared/{name}" }.Where(k => k.Length > 0).Distinct().ToList();
    }

    /// <summary>Ordner mit daten.json suchen (z. B. nach dem Verschieben/Umbenennen einer Freigabe) oder null.</summary>
    public async Task<string?> OrdnerFindenAsync()
    {
        try
        {
            foreach (var k in OrdnerKandidaten(lokal.Ordner))
            {
                var da = await dav.GibtEsAsync($"{k}/{DatenName}").ConfigureAwait(false);
                if (da is null) return null;      // Anmeldung abgelehnt
                if (da == true) return k;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }
        return null;
    }

    // ----------------------------------------------------------------- Verbinden
    /// <summary>Verbindet mit dem gemeinsamen Plan. Wirft bei Netzwerkfehlern nicht, sondern meldet NurLesen.</summary>
    public async Task<AbgleichErgebnis> StartenAsync(Plandaten lokalerPlan, bool ersterAbgleich, IAbgleichFragen fragen)
    {
        if (string.IsNullOrWhiteSpace(lokal.NcUrl) || string.IsNullOrWhiteSpace(lokal.NcBenutzer)
            || string.IsNullOrEmpty(lokal.NcPasswort) || string.IsNullOrWhiteSpace(lokal.Ordner)
            || string.IsNullOrWhiteSpace(lokal.Bearbeiter))
            return new(AbgleichZustand.NurLesen, "Nextcloud-Zugang, Ordner oder Bearbeiter-Name fehlt", null);
        fragen.Status("Nextcloud: verbinde …");
        var meine = false;
        try
        {
            string? gefunden = null;
            var neuerOrdner = await OrdnerFindenAsync().ConfigureAwait(false);
            if (neuerOrdner is not null && neuerOrdner != Ordner)
            {
                lokal.Ordner = gefunden = neuerOrdner;
                fragen.Status($"Nextcloud: Plan-Ordner gefunden in „{neuerOrdner}“");
            }

            if (lokal.NurAnsehen)
            {
                var (st0, remote0, roh0) = await JsonLesenAsync(Pfad(DatenName)).ConfigureAwait(false);
                if (st0 is 401 or 403) throw new AbgleichFehler("Anmeldung abgelehnt – Benutzer/App-Passwort prüfen");
                if (remote0 is null) throw new AbgleichFehler("Auf der Nextcloud wurde kein Plan gefunden – Freigabe des Ordners prüfen");
                Sichern(roh0);
                return new(AbgleichZustand.NurLesen, "Betrachter-Modus – nur Ansicht", Plandaten.AusJson(remote0), gefunden);
            }

            await dav.OrdnerAnlegenAsync(Ordner).ConfigureAwait(false);
            var (st, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
            if (st is 401 or 403) throw new AbgleichFehler("Anmeldung abgelehnt – Benutzer/App-Passwort prüfen");
            if (st is not (200 or 404)) throw new AbgleichFehler($"Antwort HTTP {st} – URL und Ordner prüfen");

            if (info is null)
            {
                meine = Ok(await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt(), nurWennNeu: true).ConfigureAwait(false));
                if (!meine) (_, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false); // jemand war schneller
            }
            if (!meine && info is not null)
            {
                if (!IstMeine(info) && info.Text("host") == PortalHost && MinutenSeit(info.Text("beat")) <= VeraltetNachMinuten)
                {
                    // Das Portal sperrt nur für ein paar Sekunden, während es speichert – kurz warten
                    for (var i = 0; i < 8; i++)
                    {
                        fragen.Status("Nextcloud: Portal speichert gerade – warte kurz …");
                        await Task.Delay(PortalWarten).ConfigureAwait(false);
                        var (_, info2, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
                        if (info2 is null)
                        {
                            meine = Ok(await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt(), nurWennNeu: true).ConfigureAwait(false));
                            if (!meine) (_, info2, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
                        }
                        if (meine || info2 is null || info2.Text("host") != PortalHost)
                        {
                            info = info2 ?? info;
                            break;
                        }
                    }
                }
                if (!meine)
                {
                    if (!meine)
                    {
                        var alter = MinutenSeit(info.Text("beat"));
                        if (IstMeine(info))
                            meine = true;
                        else if (alter > VeraltetNachMinuten)
                            meine = await fragen.VeralteteSperreUebernehmenAsync(Wer(info), (int)alter).ConfigureAwait(false);
                        else
                        {
                            var wahl = await fragen.GesperrtAsync(Wer(info)).ConfigureAwait(false);
                            if (wahl == SperrWahl.Beenden) return new(AbgleichZustand.Beenden, "", null, gefunden);
                            meine = wahl == SperrWahl.Uebernehmen;
                        }
                        if (meine && await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt()).ConfigureAwait(false) is var stS && !Ok(stS))
                            throw new AbgleichFehler($"Sperre nicht gespeichert (HTTP {stS})");
                    }
                }
            }

            var (stD, remote, roh) = await JsonLesenAsync(Pfad(DatenName)).ConfigureAwait(false);
            Plandaten? neu = null;
            if (remote is not null)
            {
                Sichern(roh);
                var nehmen = true;
                // Neuer PC ohne eigenen Plan: einfach laden – nie einen leeren Plan über den gemeinsamen schreiben
                if (meine && ersterAbgleich && lokalerPlan.HatInhalt)
                {
                    var a = await fragen.ErsterAbgleichAsync().ConfigureAwait(false);
                    if (a is null)
                    {
                        await SperreFreigebenAsync().ConfigureAwait(false);
                        return new(AbgleichZustand.Aus, "", null, gefunden);
                    }
                    nehmen = a.Value;
                }
                if (nehmen) neu = Plandaten.AusJson(remote);
                else await PlanHochladenAsync(lokalerPlan).ConfigureAwait(false);
            }
            else if (stD != 404)   // nur 404 heißt „noch kein Plan“ – sonst würde der gemeinsame Plan überschrieben
            {
                Sichern(roh);
                throw new AbgleichFehler(stD == 200 ? $"{DatenName} auf der Nextcloud ist leer oder beschädigt – bitte eine ältere " +
                                                      "Version der Datei in der Nextcloud wiederherstellen" : $"{DatenName}: HTTP {stD}");
            }
            else if (meine)
            {
                await PlanHochladenAsync(lokalerPlan).ConfigureAwait(false);
            }
            return meine
                ? new(AbgleichZustand.Bearbeiten, "", neu, gefunden)
                : new(AbgleichZustand.NurLesen, $"gesperrt von {info?.Text("editor", "?") ?? "?"}", neu, gefunden);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            if (meine) await SperreFreigebenAsync().ConfigureAwait(false);   // schreibgeschützt: andere nicht aussperren
            var text = e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                ? "Anmeldung abgelehnt – Benutzer/App-Passwort prüfen" : e.Message;
            return new(AbgleichZustand.NurLesen, "Nextcloud nicht erreichbar", null) { Fehler = text };
        }
    }

    /// <summary>
    /// Hält dieser PC die Sperre noch? Fehlt sie, hat sie inzwischen jemand übernommen und wieder freigegeben – der Plan hier
    /// kann dann veraltet sein.
    /// </summary>
    private async Task<(SperrLage Lage, string Wer, JsonObject? Info)> SperreLesenAsync()
    {
        var (st, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
        if (info is not null) return (IstMeine(info) ? SperrLage.Meine : SperrLage.Verloren, info.Text("editor", "?"), info);
        return (st == 404 ? SperrLage.Verloren : SperrLage.Unklar, "", null);
    }

    /// <summary>Sperre erneuern (alle 10 Minuten, behält „since“) – nur die eigene, nie eine inzwischen übernommene.</summary>
    public async Task<(SperrLage Lage, string Wer)> HerzschlagAsync()
    {
        try
        {
            var (lage, wer, info) = await SperreLesenAsync().ConfigureAwait(false);
            if (lage == SperrLage.Meine)
                await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt(info!.Text("since") is { Length: > 0 } seit ? seit : null)).ConfigureAwait(false);
            return (lage, wer);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (SperrLage.Unklar, "");   // nächster Versuch in 10 Minuten
        }
    }

    /// <summary>Eigene Sperre löschen (beim Beenden).</summary>
    public async Task SperreFreigebenAsync()
    {
        try
        {
            var (_, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
            if (IstMeine(info))
                await dav.LoeschenAsync(Pfad(SperrName)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }
    }

    /// <summary>
    /// Plan hochladen, aber nur solange dieser PC die Sperre hält. Wirft <see cref="SperreVerlorenFehler"/>, wenn sie weg ist.
    /// shortcut: zwischen Prüfen und Schreiben bleiben Sekundenbruchteile; bei Bedarf ETag (If-Match) mitführen.
    /// </summary>
    public async Task PlanHochladenMitSperreAsync(Plandaten plan)
    {
        var (lage, wer, _) = await SperreLesenAsync().ConfigureAwait(false);
        if (lage == SperrLage.Verloren) throw new SperreVerlorenFehler(wer);
        if (lage == SperrLage.Unklar) throw new AbgleichFehler($"{SperrName} nicht lesbar");
        await PlanHochladenAsync(plan).ConfigureAwait(false);
    }

    /// <summary>Plan hochladen. Wirft <see cref="AbgleichFehler"/> bzw. Netzwerkfehler.</summary>
    public async Task PlanHochladenAsync(Plandaten plan)
    {
        var st = await JsonSchreibenAsync(Pfad(DatenName), plan.GemeinsamerTeil()).ConfigureAwait(false);
        if (!Ok(st)) throw new AbgleichFehler($"HTTP {st}");
    }

    // ----------------------------------------------------------------- Gemeinsame Einstellungen
    /// <summary>Einstellungen für alle PCs (Feiertage, Ruhezeit, Mail …).</summary>
    public const string EinstellungenName = "einstellungen.json";

    /// <summary>einstellungen.json lesen: (gefunden, Inhalt von „settings“). Wirft bei Netzwerkfehlern.</summary>
    public async Task<(bool Gefunden, JsonObject? Einstellungen)> EinstellungenLesenAsync()
    {
        var (st, obj, _) = await JsonLesenAsync(Pfad(EinstellungenName)).ConfigureAwait(false);
        if (st == 404) return (false, null);
        if (st != 200) throw new AbgleichFehler($"{EinstellungenName}: HTTP {st}");
        return (true, obj?["settings"] as JsonObject);
    }

    /// <summary>Gemeinsame Einstellungen dieses PCs als einstellungen.json ablegen (nur der bearbeitende PC).</summary>
    public async Task EinstellungenHochladenAsync()
    {
        var st = await JsonSchreibenAsync(Pfad(EinstellungenName), new JsonObject
        {
            ["geaendert"] = UtcJetzt(),
            ["von"] = lokal.Bearbeiter,
            ["settings"] = lokal.GemeinsameEinstellungen(),
        }).ConfigureAwait(false);
        if (!Ok(st)) throw new AbgleichFehler($"{EinstellungenName}: HTTP {st}");
    }

    /// <summary>Stand von der Nextcloud vor dem Bearbeiten lokal sichern (die letzten 30 Stände).</summary>
    private void Sichern(byte[]? roh)
    {
        if (sicherungsOrdner is null || roh is null || roh.Length == 0) return;
        try
        {
            Directory.CreateDirectory(sicherungsOrdner);
            File.WriteAllBytes(Path.Combine(sicherungsOrdner, $"daten_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json"), roh);
            foreach (var alt in Directory.GetFiles(sicherungsOrdner, "daten_*.json").OrderDescending().Skip(30))
                File.Delete(alt);
        }
        catch (IOException)
        {
        }
    }

    // ----------------------------------------------------------------- Änderungen aus dem Portal
    /// <summary>Wartende Änderungen aus dem Portal, älteste zuerst.</summary>
    public async Task<List<PortalAenderung>> PortalAenderungenHolenAsync()
    {
        var liste = new List<PortalAenderung>();
        if (!lokal.PortalAn) return liste;
        foreach (var e in await dav.ListeAsync(Pfad(AenderungsOrdner)).ConfigureAwait(false))
        {
            if (e.IstOrdner || !e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var (st, obj, _) = await JsonLesenAsync($"{Pfad(AenderungsOrdner)}/{e.Name}").ConfigureAwait(false);
            if (st == 200 && obj is not null) liste.Add(new PortalAenderung(e.Name, obj));
        }
        return [.. liste.OrderBy(a => a.Inhalt.Text("zeit"), StringComparer.Ordinal).ThenBy(a => a.Datei, StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"[^\w-]")] private static partial Regex UnerlaubteZeichen();

    /// <summary>Kennung für die Ergebnisdatei.</summary>
    public static string ErgebnisId(PortalAenderung a)
    {
        var roh = a.Inhalt.Text("id");
        if (roh.Length == 0) roh = a.Datei.Contains('.') ? a.Datei[..a.Datei.LastIndexOf('.')] : a.Datei;
        var id = UnerlaubteZeichen().Replace(roh, "");
        return id.Length > 0 ? id : Guid.NewGuid().ToString("N");
    }

    /// <summary>
    /// Übernimmt eine Portal-Änderung in den Plan – nur wenn der Tag noch den alten Eintrag hat.
    /// Genehmigter Urlaub bleibt gesperrt, bis der Mitarbeiter zustimmt; Entscheidungen der Leitung im Portal (z. B. krank) gelten.
    /// </summary>
    public static (bool Ok, string Text) PortalAenderungAnwenden(Plandaten plan, JsonObject ch,
        IEnumerable<UrlaubZustimmung>? zustimmungen = null, Arbeitszeit? arbeitszeit = null)
    {
        string monat = ch.Text("monat"), tagText = ch.Text("tag");
        int jahr, mon, tag;
        try
        {
            var teile = monat.Split('-');
            if (teile.Length != 2) throw new FormatException();
            (jahr, mon, tag) = (int.Parse(teile[0], CultureInfo.InvariantCulture), int.Parse(teile[1], CultureInfo.InvariantCulture),
                int.Parse(tagText, CultureInfo.InvariantCulture));
            if (mon is < 1 or > 12 || tag < 1 || tag > DateTime.DaysInMonth(jahr, mon)) throw new FormatException();
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return (false, "ungültige Änderung");
        }
        var ma = plan.MitarbeiterMitId(ch.Text("emp"));
        var name = ma?.Name ?? (ch.Text("emp_name") is { Length: > 0 } n ? n : "?");
        string alt = ch.Text("alt"), neu = ch.Text("neu");
        var was = $"{name} {tag}.{mon}.: {(alt.Length > 0 ? alt : "leer")} → {(neu.Length > 0 ? neu : "leer")}";
        if (ma is null) return (false, $"{was} – Mitarbeiter gibt es nicht mehr");
        if (Planlogik.Teile(neu).FirstOrDefault(c => plan.DienstartMitCode(c) is null) is { } fehlt)
            return (false, $"{was} – Dienstart {fehlt} gibt es nicht");
        var jetzt = plan.Eintrag(monat, ma.Id, tag);
        if (jetzt == neu) return (true, $"{was} (stand schon so im Plan)");
        if (jetzt != alt) return (false, $"{was} – nicht übernommen, im Plan steht inzwischen {(jetzt.Length > 0 ? jetzt : "nichts")}");
        if (ch.Text("von") != PortalHost && Planlogik.UrlaubGesperrt(plan, ma.Id, new DateOnly(jahr, mon, tag), jetzt, zustimmungen ?? []))
            return (false, $"{was} – nicht übernommen, genehmigter Urlaub (erst nach Zustimmung des Mitarbeiters)");
        if (arbeitszeit?.Pruefen(ma.Id, new DateOnly(jahr, mon, tag), neu) is { } zuViel)
            return (false, $"{was} – nicht übernommen, Arbeitszeit: {zuViel.Text}");
        plan.Setzen(monat, ma.Id, tag, neu);
        // Genehmigter Antrag: auch den Zeitraum unter „Abwesenheiten“ eintragen, einmal für alle Tage des Antrags
        if (ch["absenz"] is JsonObject ab && ab.Text("id").Length > 0 && plan.Abwesenheiten.All(a => a.Id != ab.Text("id")))
            plan.Wurzel.Liste("absences").Add(new JsonObject
            {
                ["id"] = ab.Text("id"), ["emp"] = ma.Id, ["code"] = neu, ["von"] = ab.Text("von"), ["bis"] = ab.Text("bis"),
            });
        return (true, was);
    }

    /// <summary>Ergebnisse ablegen und die übernommenen Änderungen löschen.</summary>
    public async Task PortalErgebnisseAblegenAsync(IReadOnlyList<PortalErgebnis> erledigt)
    {
        if (erledigt.Count == 0) return;
        await dav.OrdnerAnlegenAsync($"{Pfad(AenderungsOrdner)}/ergebnis").ConfigureAwait(false);
        foreach (var e in erledigt)
        {
            await JsonSchreibenAsync($"{Pfad(AenderungsOrdner)}/ergebnis/{e.Id}.json",
                new JsonObject { ["id"] = e.Id, ["ok"] = e.Ok, ["text"] = e.Text, ["zeit"] = UtcJetzt() }).ConfigureAwait(false);
            await dav.LoeschenAsync($"{Pfad(AenderungsOrdner)}/{e.Datei}").ConfigureAwait(false);
        }
    }
}

public class AbgleichFehler(string text) : Exception(text);

/// <summary>Ein anderer Bearbeiter hat die Sperre übernommen (<paramref name="wer"/> = "": und schon wieder freigegeben).</summary>
public sealed class SperreVerlorenFehler(string wer) : AbgleichFehler("Sperre übernommen")
{
    public string Wer { get; } = wer;
}
