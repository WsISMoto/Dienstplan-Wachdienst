using System.Globalization;
using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Core.Abgleich;

/// <summary>
/// portal.json im Plan-Ordner (vom Portal geschrieben, app/soll_ist.py): Pfade relativ zum Plan-Ordner.
/// Leere Angabe = beim Portal ausgeschaltet.
/// </summary>
public sealed record PortalZeiger(string SollIst, string LohnEingang, string UnterlagenEingang, string Antraege = "");

/// <summary>Noch nicht entschiedener Antrag aus dem Portal (nur Urlaub), Zeitraum einschließlich.</summary>
public sealed record OffenerAntrag(string DienstplanId, string Art, DateOnly Von, DateOnly Bis);

/// <summary>Eine gestempelte Schicht (Zeiten lokal).</summary>
public sealed record Stempelschicht(DateTime? Start, DateTime? Ende, int Arbeit, int Pause, IReadOnlyList<string> Hinweise);

/// <summary>Monatswerte eines Mitarbeiters aus dem Portal – alle Werte in Minuten.</summary>
public sealed record SollIstZeile(string DienstplanId, string Personalnr, string Name, int Soll, string SollQuelle, int Ist,
    int? Saldo, int Nacht, int Nacht04, int Sonntag, int Feiertag, int Pause, IReadOnlyList<string> Hinweise,
    IReadOnlyList<Stempelschicht> Schichten, string Email = "");

public sealed record SollIstMonat(string Monat, bool Abgeschlossen, string Erstellt, IReadOnlyList<SollIstZeile> Mitarbeiter);

/// <summary>Antwort eines Mitarbeiters auf den Wunsch, seinen genehmigten Urlaub zu ändern (antwort = offen | ja | nein).</summary>
public sealed record UrlaubZustimmung(string Id, string DienstplanId, DateOnly Von, DateOnly Bis, string Antwort);

/// <summary>Antwort eines Mitarbeiters auf einen Dienst über dem Arbeitszeit-Schnitt (antwort = offen | ja | nein).</summary>
public sealed record ArbeitszeitZustimmung(string Id, string DienstplanId, DateOnly Datum, string Code, string Antwort);

/// <summary>Austausch mit dem Portal über die Nextcloud: Soll/Ist lesen, Unterlagen in die Eingangsordner legen.</summary>
public static class PortalAustausch
{
    public const string ZeigerDatei = "portal.json";

    /// <summary>Dokumentarten wie im Portal (unterlagen.HOCHLADBAR) – der Schlüssel ist zugleich der Ordnername.</summary>
    public static readonly IReadOnlyList<(string Schluessel, string Text)> Arten =
    [
        ("lohnabrechnung", "Lohnabrechnung"), ("stundennachweis", "Stundennachweis"),
        ("lohnsteuerbescheinigung", "Lohnsteuerbescheinigung"), ("sv_meldung", "SV-Meldung"),
        ("arbeitsvertrag", "Arbeitsvertrag"), ("bescheinigung", "Bescheinigung"), ("sonstiges", "Sonstiges"),
    ];

    public static readonly IReadOnlyList<string> Endungen = [".pdf", ".jpg", ".jpeg", ".png"];

    public static PortalZeiger? ZeigerLesen(JsonObject? o) =>
        o is null ? null : new PortalZeiger(o.Text("soll_ist"), o.Text("lohn_eingang"), o.Text("unterlagen_eingang"), o.Text("antraege"));

    /// <summary>Datei offen.json des Portals → Anträge; Einträge mit unlesbarem Datum werden übersprungen.</summary>
    public static List<OffenerAntrag> AntraegeLesen(JsonObject o)
    {
        var aus = new List<OffenerAntrag>();
        foreach (var a in o.Liste("antraege").Objekte())
            if (DateOnly.TryParseExact(a.Text("von"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var von)
                && DateOnly.TryParseExact(a.Text("bis"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bis)
                && a.Text("dienstplan_id").Length > 0)
                aus.Add(new OffenerAntrag(a.Text("dienstplan_id"), a.Text("art"), von, bis));
        return aus;
    }

    /// <summary>Datei zustimmung.json des Portals → Anfragen; unlesbare Einträge werden übersprungen.</summary>
    public static List<UrlaubZustimmung> ZustimmungenLesen(JsonObject o)
    {
        var aus = new List<UrlaubZustimmung>();
        foreach (var a in o.Liste("anfragen").Objekte())
            if (DateOnly.TryParseExact(a.Text("von"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var von)
                && DateOnly.TryParseExact(a.Text("bis"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bis)
                && a.Text("id").Length > 0 && a.Text("dienstplan_id").Length > 0)
                aus.Add(new UrlaubZustimmung(a.Text("id"), a.Text("dienstplan_id"), von, bis, a.Text("antwort")));
        return aus;
    }

    /// <summary>Datei arbeitszeit-zustimmung.json des Portals; unlesbare Einträge werden übersprungen.</summary>
    public static List<ArbeitszeitZustimmung> ArbeitszeitLesen(JsonObject o)
    {
        var aus = new List<ArbeitszeitZustimmung>();
        foreach (var a in o.Liste("anfragen").Objekte())
            if (DateOnly.TryParseExact(a.Text("datum"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var datum)
                && a.Text("id").Length > 0 && a.Text("dienstplan_id").Length > 0 && a.Text("code").Length > 0)
                aus.Add(new ArbeitszeitZustimmung(a.Text("id"), a.Text("dienstplan_id"), datum, a.Text("code"), a.Text("antwort")));
        return aus;
    }

    /// <summary>„../Zeiterfassung/Soll-Ist“ relativ zum Plan-Ordner → Pfad in der eigenen Nextcloud.</summary>
    public static string Aufloesen(string planOrdner, string relativ)
    {
        var teile = planOrdner.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var t in relativ.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (t == ".") continue;
            if (t == "..")
            {
                if (teile.Count == 0) throw new AbgleichFehler($"Pfad „{relativ}“ führt aus der Nextcloud heraus.");
                teile.RemoveAt(teile.Count - 1);
            }
            else teile.Add(t);
        }
        return string.Join("/", teile);
    }

    public static SollIstMonat SollIstLesen(JsonObject o)
    {
        static int Z(JsonObject x, string k) => x[k] is JsonValue v && v.TryGetValue<double>(out var d) ? (int)Math.Round(d) : 0;
        static int? ZN(JsonObject x, string k) => x[k] is JsonValue v && v.TryGetValue<double>(out var d) ? (int)Math.Round(d) : null;
        static List<string> L(JsonObject x, string k) =>
            (x[k] as JsonArray)?.Select(n => n?.ToString() ?? "").ToList() ?? [];
        static DateTime? T(string s) => DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var t) ? t : null;

        var leute = new List<SollIstZeile>();
        foreach (var m in o.Liste("mitarbeiter").Objekte())
        {
            var schichten = m.Liste("schichten").Objekte()
                .Select(s => new Stempelschicht(T(s.Text("start")), T(s.Text("ende")), Z(s, "arbeit"), Z(s, "pause"), L(s, "hinweise")))
                .ToList();
            leute.Add(new SollIstZeile(m.Text("dienstplan_id"), m.Text("personalnr"), m.Text("name"), Z(m, "soll"),
                m.Text("soll_quelle"), Z(m, "ist"), ZN(m, "saldo"), Z(m, "nacht"), Z(m, "nacht_0_4"), Z(m, "sonntag"),
                Z(m, "feiertag"), Z(m, "pause"), L(m, "hinweise"), schichten, m.Text("email").Trim()));
        }
        return new SollIstMonat(o.Text("monat"), o.Wahr("abgeschlossen"), o.Text("erstellt"), leute);
    }

    /// <summary>Minuten als „7:30“ (mit Vorzeichen „+0:15“/„−1:00“).</summary>
    public static string Stunden(int minuten, bool vorzeichen = false)
    {
        var s = minuten < 0 ? "−" : vorzeichen && minuten > 0 ? "+" : "";
        var a = Math.Abs(minuten);
        return $"{s}{a / 60}:{a % 60:00}";
    }

    /// <summary>Wie unterlagen.pruefen im Portal: nur PDF/JPG/PNG, PDF muss mit %PDF beginnen. → Fehlertext oder null.</summary>
    public static string? DateiFehler(string name, byte[] inhalt, int maxMb = 20)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!Endungen.Contains(ext)) return $"{name}: nur PDF, JPG oder PNG";
        if (inhalt.Length > maxMb * 1024 * 1024) return $"{name}: größer als {maxMb} MB";
        if (ext == ".pdf" && (inhalt.Length < 4 || inhalt[0] != '%' || inhalt[1] != 'P' || inhalt[2] != 'D' || inhalt[3] != 'F'))
            return $"{name}: ist kein PDF";
        return null;
    }

    /// <summary>Personalnummer → Ordnername (nur Ziffern, wie das Portal sie erkennt).</summary>
    public static bool PersonalnrOk(string nr) => nr.Length > 0 && nr.All(char.IsAsciiDigit);
}

public sealed partial class PlanAbgleich
{
    /// <summary>Wegweiser des Portals oder null – auch bei ausgeschalteter Portal-Verbindung; alle Portal-Funktionen gehen von hier aus.</summary>
    public async Task<PortalZeiger?> PortalZeigerAsync()
    {
        if (!lokal.PortalAn || !lokal.AbgleichAn) return null;
        var (st, o, _) = await JsonLesenAsync(Pfad(PortalAustausch.ZeigerDatei)).ConfigureAwait(false);
        if (st == 404) return null;
        if (st != 200) throw new AbgleichFehler($"{PortalAustausch.ZeigerDatei}: HTTP {st}");
        return PortalAustausch.ZeigerLesen(o) ?? throw new AbgleichFehler($"{PortalAustausch.ZeigerDatei} ist beschädigt.");
    }

    /// <summary>Soll/Ist eines Monats (JJJJ-MM) oder null, wenn das Portal ihn (noch) nicht abgelegt hat.</summary>
    public async Task<SollIstMonat?> SollIstAsync(PortalZeiger z, string monat)
    {
        if (z.SollIst.Length == 0) return null;
        var (st, o, _) = await JsonLesenAsync($"{PortalAustausch.Aufloesen(Ordner, z.SollIst)}/{monat}.json").ConfigureAwait(false);
        if (st == 404) return null;
        if (st != 200 || o is null) throw new AbgleichFehler($"Soll/Ist {monat}: HTTP {st}");
        return PortalAustausch.SollIstLesen(o);
    }

    /// <summary>Offene Urlaubsanträge aus dem Portal; leer, wenn das Portal sie nicht ablegt.</summary>
    public async Task<List<OffenerAntrag>> AntraegeAsync(PortalZeiger z)
    {
        if (z.Antraege.Length == 0) return [];
        var (st, o, _) = await JsonLesenAsync($"{PortalAustausch.Aufloesen(Ordner, z.Antraege)}/offen.json").ConfigureAwait(false);
        if (st == 404) return [];
        if (st != 200 || o is null) throw new AbgleichFehler($"Offene Anträge: HTTP {st}");
        return PortalAustausch.AntraegeLesen(o);
    }

    /// <summary>Antworten auf Änderungswünsche an genehmigtem Urlaub; leer, wenn das Portal sie nicht ablegt.</summary>
    public async Task<List<UrlaubZustimmung>> ZustimmungenAsync(PortalZeiger z)
    {
        if (z.Antraege.Length == 0) return [];
        var (st, o, _) = await JsonLesenAsync($"{PortalAustausch.Aufloesen(Ordner, z.Antraege)}/zustimmung.json").ConfigureAwait(false);
        if (st == 404) return [];
        if (st != 200 || o is null) throw new AbgleichFehler($"Zustimmungen: HTTP {st}");
        return PortalAustausch.ZustimmungenLesen(o);
    }

    /// <summary>Antworten auf Dienste über dem Arbeitszeit-Schnitt; leer, wenn das Portal sie nicht ablegt.</summary>
    public async Task<List<ArbeitszeitZustimmung>> ArbeitszeitZustimmungenAsync(PortalZeiger z)
    {
        if (z.Antraege.Length == 0) return [];
        var (st, o, _) = await JsonLesenAsync($"{PortalAustausch.Aufloesen(Ordner, z.Antraege)}/arbeitszeit-zustimmung.json").ConfigureAwait(false);
        if (st == 404) return [];
        if (st != 200 || o is null) throw new AbgleichFehler($"Arbeitszeit-Zustimmungen: HTTP {st}");
        return PortalAustausch.ArbeitszeitLesen(o);
    }

    /// <summary>Unterbesetzte Dienste der nächsten Wochen für das Portal (<c>Antraege/offene-dienste.json</c>); der Mitarbeiter
    /// kann sich dort freiwillig melden, die Leitung bestätigt. Gibt den abgelegten Stand zurück; gleicht er <paramref name="vorher"/>, wird nichts geschrieben.</summary>
    public async Task<string> OffeneDiensteAblegenAsync(PortalZeiger z, IEnumerable<Planlogik.OffenerDienst> dienste,
        Func<Planlogik.OffenerDienst, IEnumerable<string>> nicht, string vorher = "")
    {
        if (z.Antraege.Length == 0) return vorher;
        var liste = new JsonArray();
        foreach (var d in dienste)
            liste.Add(new JsonObject
            {
                ["datum"] = d.Datum.ToString("yyyy-MM-dd"), ["code"] = d.Code, ["name"] = d.Name, ["start"] = d.Start, ["ende"] = d.Ende,
                ["nicht"] = new JsonArray([.. nicht(d).Select(id => (JsonNode?)id)]),   // dürfen ihn wegen der Arbeitszeit nicht übernehmen
            });
        var json = new JsonObject { ["format"] = 1, ["dienste"] = liste }.ToJsonString();
        if (json == vorher) return vorher;
        var ordner = PortalAustausch.Aufloesen(Ordner, z.Antraege);
        await Dav.OrdnerAnlegenAsync(ordner).ConfigureAwait(false);
        var st = await Dav.SchreibenAsync($"{ordner}/offene-dienste.json", System.Text.Encoding.UTF8.GetBytes(json), "application/json")
            .ConfigureAwait(false);
        if (!Ok(st)) throw new AbgleichFehler($"Offene Dienste: HTTP {st}");
        return json;
    }

    /// <summary>Wunsch an das Portal: der Mitarbeiter soll einer Änderung seines genehmigten Urlaubs zustimmen.</summary>
    public async Task UrlaubAenderungAnfragenAsync(PortalZeiger z, string dienstplanId, DateOnly von, DateOnly bis, string grund)
    {
        await AnfrageAblegenAsync(z, "aenderung", new JsonObject
        {
            ["dienstplan_id"] = dienstplanId, ["von"] = von.ToString("yyyy-MM-dd"), ["bis"] = bis.ToString("yyyy-MM-dd"), ["grund"] = grund,
        }).ConfigureAwait(false);
    }

    /// <summary>Wunsch an das Portal: der Mitarbeiter soll einem Dienst über dem Arbeitszeit-Schnitt zustimmen.</summary>
    public Task ArbeitszeitAnfragenAsync(PortalZeiger z, string dienstplanId, DateOnly datum, string code, string text) =>
        AnfrageAblegenAsync(z, "arbeitszeit", new JsonObject
        {
            ["dienstplan_id"] = dienstplanId, ["datum"] = datum.ToString("yyyy-MM-dd"), ["code"] = code, ["text"] = text,
        });

    private async Task AnfrageAblegenAsync(PortalZeiger z, string art, JsonObject inhalt)
    {
        if (z.Antraege.Length == 0) throw new AbgleichFehler("Das Portal nimmt keine Anfragen entgegen (Zeiterfassungs-Ordner nicht eingerichtet).");
        var id = Guid.NewGuid().ToString("N")[..12];
        inhalt["id"] = id;
        var ordner = $"{PortalAustausch.Aufloesen(Ordner, z.Antraege)}/{art}";
        await Dav.OrdnerAnlegenAsync(ordner).ConfigureAwait(false);
        var st = await Dav.SchreibenAsync($"{ordner}/{id}.json", System.Text.Encoding.UTF8.GetBytes(inhalt.ToJsonString()),
            "application/json").ConfigureAwait(false);
        if (!Ok(st)) throw new AbgleichFehler($"Anfrage: HTTP {st}");
    }

    /// <summary>Unterlage eines Mitarbeiters: &lt;Unterlagen-Eingang&gt;/&lt;Personalnummer&gt;/&lt;Art&gt;/&lt;Datei&gt;.</summary>
    public async Task<string> UnterlageAblegenAsync(PortalZeiger z, string personalnr, string art, string datei, byte[] inhalt)
    {
        if (z.UnterlagenEingang.Length == 0) throw new AbgleichFehler("Der Unterlagen-Eingang ist im Portal ausgeschaltet.");
        if (!PortalAustausch.PersonalnrOk(personalnr)) throw new AbgleichFehler($"Ungültige Personalnummer „{personalnr}“.");
        var ordner = $"{PortalAustausch.Aufloesen(Ordner, z.UnterlagenEingang)}/{personalnr}/{art}";
        return await HochladenAsync(ordner, datei, inhalt).ConfigureAwait(false);
    }

    /// <summary>Lohnabrechnungen als (Sammel-)PDF lose in den Unterlagen-Eingang: das Portal erkennt Art und
    /// Mitarbeiter am Namen/Text und teilt nach Personalnummer auf.</summary>
    public async Task<string> LohnabrechnungenAblegenAsync(PortalZeiger z, string datei, byte[] inhalt)
    {
        if (z.UnterlagenEingang.Length == 0) throw new AbgleichFehler("Der Unterlagen-Eingang ist im Portal ausgeschaltet.");
        return await HochladenAsync(PortalAustausch.Aufloesen(Ordner, z.UnterlagenEingang), datei, inhalt).ConfigureAwait(false);
    }

    private async Task<string> HochladenAsync(string ordner, string datei, byte[] inhalt)
    {
        var name = Path.GetFileName(datei);
        await Dav.OrdnerAnlegenAsync(ordner).ConfigureAwait(false);
        var typ = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", _ => "image/jpeg",
        };
        var st = await Dav.SchreibenAsync($"{ordner}/{name}", inhalt, typ).ConfigureAwait(false);
        if (!Ok(st)) throw new AbgleichFehler($"{name}: HTTP {st}");
        return $"{ordner}/{name}";
    }
}
