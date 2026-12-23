using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Daten;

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

/// <summary>
/// Gemeinsamer Plan auf der Nextcloud: Wer bearbeitet, legt sperre.json an (If-None-Match: *) und erneuert sie alle 10 Minuten.
/// Ohne Lebenszeichen seit 30 Minuten gilt sie als veraltet.
/// </summary>
public sealed class PlanAbgleich(WebDav dav, LokaleDaten lokal, string? sicherungsOrdner = null)
{
    public const string SperrName = "sperre.json";
    public const string DatenName = "daten.json";
    public const int VeraltetNachMinuten = 30;
    public static readonly TimeSpan Herzschlag = TimeSpan.FromMinutes(10);

    /// <summary>Kennung dieses PCs in der Sperre.</summary>
    public static string Host => $"{Environment.MachineName} ({Programm.Name})";

    private string Ordner => lokal.Ordner.Trim('/');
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

    private bool IstMeine(JsonObject? s) => s is not null && s.Text("editor") == lokal.Bearbeiter && s.Text("host") == Host;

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

            var meine = false;
            if (info is null)
            {
                meine = Ok(await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt(), nurWennNeu: true).ConfigureAwait(false));
                if (!meine) (_, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false); // jemand war schneller
            }
            if (!meine && info is not null)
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
                    if (meine) await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt()).ConfigureAwait(false);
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
                else await JsonSchreibenAsync(Pfad(DatenName), lokalerPlan.GemeinsamerTeil()).ConfigureAwait(false);
            }
            else if (stD == 404 && meine)
            {
                await JsonSchreibenAsync(Pfad(DatenName), lokalerPlan.GemeinsamerTeil()).ConfigureAwait(false);
            }
            return meine
                ? new(AbgleichZustand.Bearbeiten, "", neu, gefunden)
                : new(AbgleichZustand.NurLesen, $"gesperrt von {info?.Text("editor", "?") ?? "?"}", neu, gefunden);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            var text = e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                ? "Anmeldung abgelehnt – Benutzer/App-Passwort prüfen" : e.Message;
            return new(AbgleichZustand.NurLesen, "Nextcloud nicht erreichbar", null) { Fehler = text };
        }
    }

    /// <summary>Sperre erneuern (alle 10 Minuten, behält „since“).</summary>
    public async Task HerzschlagAsync()
    {
        try
        {
            var (_, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
            var seit = info is not null && info.Text("editor") == lokal.Bearbeiter ? info.Text("since") : null;
            await JsonSchreibenAsync(Pfad(SperrName), SperrInhalt(string.IsNullOrEmpty(seit) ? null : seit)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }
    }

    /// <summary>Eigene Sperre löschen (beim Beenden).</summary>
    public async Task SperreFreigebenAsync()
    {
        try
        {
            var (_, info, _) = await JsonLesenAsync(Pfad(SperrName)).ConfigureAwait(false);
            if (info is not null && info.Text("editor") == lokal.Bearbeiter)
                await dav.LoeschenAsync(Pfad(SperrName)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }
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
}

public sealed class AbgleichFehler(string text) : Exception(text);
