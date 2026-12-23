using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Core.Abgleich;

/// <summary>Anzeige „Wer bearbeitet den Plan?“.</summary>
public enum PlanAnzeige { NurDieserPc, Verbinde, DuBearbeitest, NurAnsehen, Gesperrt, NichtErreichbar }

/// <summary>
/// Der geöffnete Plan mit lokaler Ablage und (wenn eingeschaltet) dem gemeinsamen Plan auf der Nextcloud.
/// Zeitgeber und Dialoge liefert die Oberfläche; alle Methoden laufen im Oberflächen-Thread.
/// </summary>
public sealed class PlanSitzung
{
    /// <summary>Gesammelte Änderungen erst nach dieser Pause hochladen.</summary>
    public static readonly TimeSpan HochladenNach = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HochladenNeuVersuch = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BetrachterAktualisieren = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan ErsterPortalAbruf = TimeSpan.FromSeconds(3);

    private readonly Ablage _ablage;
    private readonly Func<LokaleDaten, string?, PlanAbgleich> _abgleichFabrik;
    private string? _sperreAls;   // Bearbeiter-Name in unserer Sperre
    private bool _portalLaeuft;

    public PlanSitzung(Ablage ablage, GeladeneDaten geladen, Func<LokaleDaten, string?, PlanAbgleich>? abgleichFabrik = null)
    {
        _ablage = ablage;
        Plan = geladen.Plan;
        Lokal = geladen.Lokal;
        RueckgaengigVergessen();
        _abgleichFabrik = abgleichFabrik ?? ((l, als) => new PlanAbgleich(new WebDav(l.Zugang), l,
            Path.Combine(ablage.Ordner, "Sicherungen")) { SperreAls = als });
    }

    public Plandaten Plan { get; private set; }
    public LokaleDaten Lokal { get; }

    /// <summary>Planlogik für den aktuellen Plan mit Feiertagen und Ruhezeit aus den Einstellungen dieses PCs.</summary>
    public Core.Plan.Planlogik Logik => new(Plan, new Core.Plan.Feiertage(Lokal.Bundesland, Lokal.ExtraFeiertage),
        Core.Plan.Regeln.Ruhezeit(Lokal.Ruhezeit));

    /// <summary>Arbeitszeitprüfung für den aktuellen Plan – nach jeder Planänderung neu holen.</summary>
    public Core.Plan.Arbeitszeit Arbeitszeit => new(Logik, Lokal.ArbeitszeitTarif, ArbeitszeitZustimmungen);

    public bool NurLesen { get; private set; }
    public string NurLesenGrund { get; private set; } = "";
    public bool SperreGehalten { get; private set; }
    /// <summary>Lokal gespeichert, aber noch nicht auf der Nextcloud.</summary>
    public bool Ungespeichert { get; private set; }
    public string StatusText { get; private set; } = "";

    /// <summary>Änderungen gehen auf die Nextcloud.</summary>
    public bool AbgleichAktiv => Lokal.AbgleichAn && SperreGehalten && !NurLesen;

    public PlanAnzeige Anzeige =>
        !Lokal.AbgleichAn ? PlanAnzeige.NurDieserPc
        : NurLesen && NurLesenGrund.Contains("nicht erreichbar") ? PlanAnzeige.NichtErreichbar
        : NurLesen ? (Lokal.NurAnsehen ? PlanAnzeige.NurAnsehen : PlanAnzeige.Gesperrt)
        : SperreGehalten ? PlanAnzeige.DuBearbeitest
        : PlanAnzeige.Verbinde;

    /// <summary>Status, Nur-Lesen oder Sperre haben sich geändert.</summary>
    public event Action? ZustandGeaendert;
    /// <summary>Der Plan wurde ersetzt oder über das Portal geändert – Anzeige neu aufbauen.</summary>
    public event Action? PlanGeaendert;

    public void Status(string text)
    {
        StatusText = text;
        ZustandGeaendert?.Invoke();
    }

    private void NurLesenSetzen(string grund)
    {
        NurLesen = true;
        NurLesenGrund = grund;
        Status("Schreibgeschützt: " + grund);
    }

    private void BearbeitenErlauben()
    {
        NurLesen = false;
        NurLesenGrund = "";
        ZustandGeaendert?.Invoke();
    }

    private PlanAbgleich Abgleich() => _abgleichFabrik(Lokal, _sperreAls);

    /// <summary>Ein anderer hat den Plan übernommen – dieser PC ist jetzt schreibgeschützt (Text für eine Meldung).</summary>
    public event Action<string>? SperreVerloren;

    /// <summary>Nicht mehr hochladen, das würde die Änderungen des anderen überschreiben. Eigene ungespeicherte Änderungen
    /// bleiben als Datei erhalten, denn „Aktualisieren“ ersetzt den Plan auf diesem PC.</summary>
    private void SperreVerlorenBehandeln(string wer)
    {
        if (!SperreGehalten) return;
        SperreGehalten = false;
        _sperreAls = null;
        var text = (wer.Length > 0 ? $"{wer} hat den Plan übernommen." : "Der Plan wurde inzwischen an einem anderen Gerät bearbeitet.") +
                   " Dieser PC zeigt ihn nur noch an. Mit „Aktualisieren“ lädst du den neuen Stand.";
        if (Ungespeichert)
        {
            try
            {
                var ordner = Path.Combine(_ablage.Ordner, "Sicherungen");
                Directory.CreateDirectory(ordner);
                var datei = Path.Combine(ordner, $"nicht-hochgeladen_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json");
                File.WriteAllBytes(datei, Json.Bytes(Plan.GemeinsamerTeil()));
                text += $"\n\nDeine letzten Änderungen wurden nicht in den gemeinsamen Plan übernommen. Bitte trage sie danach neu ein. " +
                        $"Eine Kopie deines Stands liegt hier:\n{datei}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                text += $"\n\nDeine letzten Änderungen wurden nicht in den gemeinsamen Plan übernommen, und die Kopie ließ sich nicht " +
                        $"speichern ({ex.Message}). Bitte notiere sie, bevor du aktualisierst.";
            }
        }
        NurLesenSetzen(wer.Length > 0 ? $"gesperrt von {wer}" : "Plan wurde anderswo bearbeitet");
        SperreVerloren?.Invoke(text);
    }

    /// <summary>Zugriff auf Portal-Dateien (Soll/Ist, Eingangsordner) – braucht den Nextcloud-Zugang, nicht die Sperre.</summary>
    public PlanAbgleich Portal() => Abgleich();

    /// <summary>Portal-Verbindung eingeschaltet und möglich (läuft über den gemeinsamen Plan auf der Nextcloud).</summary>
    public bool PortalAn => Lokal.PortalAn && Lokal.AbgleichAn;

    // ----------------------------------------------------------------- Verbinden
    /// <summary>
    /// Mit dem gemeinsamen Plan verbinden. Gibt false zurück, wenn der Benutzer das Programm beenden möchte.
    /// <paramref name="fehlerMelden"/> zeigt eine fehlgeschlagene Verbindung an.
    /// </summary>
    public async Task<bool> VerbindenAsync(IAbgleichFragen fragen, Action<string>? fehlerMelden = null, bool ersterAbgleich = false)
    {
        if (!Lokal.AbgleichAn) return true;
        var ordnerVorher = Lokal.Ordner;
        var e = await Abgleich().StartenAsync(Plan, ersterAbgleich, fragen);
        if (Lokal.Ordner != ordnerVorher) _ablage.LokalSpeichern(Lokal);
        switch (e.Zustand)
        {
            case AbgleichZustand.Beenden:
                return false;
            case AbgleichZustand.Aus:
                // erster Abgleich abgebrochen: Synchronisierung nicht einschalten
                Lokal.AbgleichAn = false;
                SperreGehalten = false;
                _ablage.LokalSpeichern(Lokal);
                BearbeitenErlauben();
                Status("");
                return true;
        }
        var einstellungenNeu = e.Fehler is null && await EinstellungenAbgleichenAsync(e.Zustand == AbgleichZustand.Bearbeiten);
        if (e.Plan is not null) PlanUebernehmen(e.Plan);
        else if (einstellungenNeu) PlanGeaendert?.Invoke();   // Feiertage/Ruhezeit können sich geändert haben
        Ungespeichert = false;
        if (e.Zustand == AbgleichZustand.Bearbeiten)
        {
            SperreGehalten = true;
            _sperreAls = Lokal.Bearbeiter;
            BearbeitenErlauben();
            Status("Nextcloud: verbunden – du bearbeitest den Plan ✓");
            MailGeaendert = await MailAdressenAbgleichenAsync();
            await OffeneDiensteAblegenAsync();
        }
        else
        {
            SperreGehalten = false;
            NurLesenSetzen(e.Grund);
            if (Lokal.NurAnsehen && e.Fehler is null)
                Status($"Ansicht – Stand von der Nextcloud: {DateTime.Now:HH:mm:ss} (aktualisiert sich alle 5 Minuten)");
            if (e.Fehler is not null)
                fehlerMelden?.Invoke($"Verbindung fehlgeschlagen: {e.Fehler}\n\nDer Plan wird schreibgeschützt angezeigt " +
                                     "(letzter bekannter Stand).");
        }
        if (e.Fehler is null) await AntraegeLadenAsync();
        return true;
    }

    /// <summary>Beantragter, noch nicht entschiedener Urlaub aus dem Portal (nur Anzeige im Plan, ändert nichts).</summary>
    public IReadOnlyList<OffenerAntrag> OffeneAntraege { get; private set; } = [];

    /// <summary>Offene Dienste der nächsten 4 Wochen ins Portal legen (nur der bearbeitende PC); Fehler bleiben still.</summary>
    private async Task OffeneDiensteAblegenAsync()
    {
        try
        {
            var ab = Abgleich();
            var z = await ab.PortalZeigerAsync();
            if (z is null) return;
            var az = Arbeitszeit;
            var ids = Plan.Mitarbeiter.Select(m => m.Id).ToList();
            _offeneDienste = await ab.OffeneDiensteAblegenAsync(z, Logik.OffeneDienste(DateOnly.FromDateTime(DateTime.Today), 28),
                d => ids.Where(id => az.Pruefen(id, d.Datum, d.Code) is not null), _offeneDienste);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            // beim nächsten Speichern wieder
        }
    }

    /// <summary>Antworten der Mitarbeiter auf Änderungswünsche an genehmigtem Urlaub (aus dem Portal).</summary>
    public IReadOnlyList<UrlaubZustimmung> Zustimmungen { get; private set; } = [];

    /// <summary>Antworten der Mitarbeiter auf Dienste über dem Arbeitszeit-Schnitt (aus dem Portal).</summary>
    public IReadOnlyList<ArbeitszeitZustimmung> ArbeitszeitZustimmungen { get; private set; } = [];

    private readonly HashSet<(string, DateOnly, string)> _arbeitszeitAngefragt = [];

    /// <summary>„offen“, „ja“, „nein“ oder "" = für diesen Dienst noch nicht angefragt.</summary>
    public string ArbeitszeitAntwort(string eid, DateOnly datum, string code) =>
        ArbeitszeitZustimmungen.LastOrDefault(z => z.DienstplanId == eid && z.Datum == datum && z.Code == code)?.Antwort
        ?? (_arbeitszeitAngefragt.Contains((eid, datum, code)) ? "offen" : "");

    public async Task ArbeitszeitAnfragenAsync(string eid, DateOnly datum, string code, string text)
    {
        var ab = Abgleich();
        var z = await ab.PortalZeigerAsync() ?? throw new AbgleichFehler("Kein Portal verbunden (in den Einstellungen ausgeschaltet oder portal.json fehlt im Plan-Ordner).");
        await ab.ArbeitszeitAnfragenAsync(z, eid, datum, code, text);
        _arbeitszeitAngefragt.Add((eid, datum, code));
    }

    private DateTime _antraegeStand;
    private string _offeneDienste = "";

    private readonly HashSet<(string, DateOnly, DateOnly)> _angefragt = [];

    /// <summary>Hat die Planung diese Änderung schon angefragt (in dieser Sitzung oder laut Portal ohne Antwort)?</summary>
    public bool UrlaubAngefragt(string eid, DateOnly von, DateOnly bis) =>
        _angefragt.Contains((eid, von, bis)) || Zustimmungen.Any(z => z.DienstplanId == eid && z.Antwort == "offen" && z.Von <= von && bis <= z.Bis);

    /// <summary>Hat der Mitarbeiter eine Änderung abgelehnt, die diesen Tag betrifft?</summary>
    public bool UrlaubAbgelehnt(string eid, DateOnly tag) =>
        Zustimmungen.Any(z => z.DienstplanId == eid && z.Antwort == "nein" && z.Von <= tag && tag <= z.Bis);

    public async Task UrlaubAenderungAnfragenAsync(string eid, DateOnly von, DateOnly bis, string grund)
    {
        var ab = Abgleich();
        var z = await ab.PortalZeigerAsync() ?? throw new AbgleichFehler("Kein Portal verbunden (in den Einstellungen ausgeschaltet oder portal.json fehlt im Plan-Ordner).");
        await ab.UrlaubAenderungAnfragenAsync(z, eid, von, bis, grund);
        _angefragt.Add((eid, von, bis));
    }

    /// <summary>Offene Urlaubsanträge laden; zeichnet den Plan neu, wenn sich etwas geändert hat. Fehler bleiben still.</summary>
    private async Task AntraegeLadenAsync()
    {
        _antraegeStand = DateTime.UtcNow;
        try
        {
            var ab = Abgleich();
            var z = await ab.PortalZeigerAsync();
            var neu = z is null ? [] : await ab.AntraegeAsync(z);
            var zust = z is null ? [] : await ab.ZustimmungenAsync(z);
            var zeit = z is null ? [] : await ab.ArbeitszeitZustimmungenAsync(z);
            if (neu.SequenceEqual(OffeneAntraege) && zust.SequenceEqual(Zustimmungen) && zeit.SequenceEqual(ArbeitszeitZustimmungen)) return;
            OffeneAntraege = neu;
            Zustimmungen = zust;
            ArbeitszeitZustimmungen = zeit;
            PlanGeaendert?.Invoke();   // nur Neuzeichnen (HauptFenster), der Plan selbst bleibt unverändert
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            // Anzeige bleibt beim letzten Stand
        }
    }

    /// <summary>
    /// Gemeinsame Einstellungen (einstellungen.json) abgleichen. Der bearbeitende PC lädt hoch, wenn es noch keine
    /// gibt oder er hier etwas geändert hat, das noch nicht oben ist; sonst gilt der Stand von der Nextcloud.
    /// Gibt true zurück, wenn sich die Einstellungen dieses PCs geändert haben. Fehler bleiben still.
    /// </summary>
    private async Task<bool> EinstellungenAbgleichenAsync(bool bearbeiten)
    {
        try
        {
            var ab = Abgleich();
            var (gefunden, oben) = await ab.EinstellungenLesenAsync();
            if (bearbeiten && (!gefunden || Lokal.EinstellungenOffen))
            {
                await ab.EinstellungenHochladenAsync();
                if (Lokal.EinstellungenOffen)
                {
                    Lokal.EinstellungenOffen = false;
                    _ablage.LokalSpeichern(Lokal);
                }
                return false;
            }
            if (!Lokal.GemeinsameUebernehmen(oben)) return false;
            _ablage.LokalSpeichern(Lokal);
            EinstellungenGeaendert?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            return false;
        }
    }

    /// <summary>Beim Verbinden wurden E-Mail-Adressen aus dem Portal übernommen – die Oberfläche soll den Plan speichern.</summary>
    public bool MailGeaendert { get; set; }

    /// <summary>
    /// E-Mail-Adressen mit dem Portal abgleichen: Das Portal gilt (der Mitarbeiter ändert seine Adresse dort selbst).
    /// Zuordnung über die Dienstplan-ID aus dem Soll/Ist des laufenden Monats; leere Portal-Adressen ändern nichts.
    /// true = mindestens eine Adresse geändert. Fehler bleiben still.
    /// </summary>
    private async Task<bool> MailAdressenAbgleichenAsync()
    {
        try
        {
            var ab = Abgleich();
            var z = await ab.PortalZeigerAsync();
            if (z is null) return false;
            var jetzt = DateTime.Now;
            var si = await ab.SollIstAsync(z, Plandaten.MonatsSchluessel(jetzt.Year, jetzt.Month));
            return si is not null && MailAdressenUebernehmen(Plan, si);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            return false;
        }
    }

    public static bool MailAdressenUebernehmen(Plandaten plan, SollIstMonat si)
    {
        var geaendert = false;
        foreach (var z in si.Mitarbeiter)
        {
            if (z.Email.Length == 0 || z.DienstplanId.Length == 0) continue;
            var m = plan.MitarbeiterMitId(z.DienstplanId);
            if (m is null || string.Equals(m.Email.Trim(), z.Email, StringComparison.OrdinalIgnoreCase)) continue;
            m.Email = z.Email;
            geaendert = true;
        }
        return geaendert;
    }

    /// <summary>Einstellungen kamen von der Nextcloud – eine offene Einstellungsseite neu füllen.</summary>
    public event Action? EinstellungenGeaendert;

    private void PlanUebernehmen(Plandaten neu)
    {
        Plan = neu;
        RueckgaengigVergessen();
        _ablage.Speichern(Plan, Lokal);
        PlanGeaendert?.Invoke();
    }

    /// <summary>Plan neu laden – Text für eine Meldung oder null, wenn neu verbunden wurde.</summary>
    public async Task<string?> AktualisierenAsync(IAbgleichFragen fragen, Action<string>? fehlerMelden = null)
    {
        if (!Lokal.AbgleichAn) return "„Plan auf Nextcloud speichern“ ist nicht eingeschaltet.";
        if (SperreGehalten && !NurLesen)
        {
            await AntraegeLadenAsync();
            return "Du bearbeitest den Plan gerade selbst – er ist aktuell." +
                   (PortalAn ? " Anträge und Antworten aus dem Portal sind neu geladen." : "");
        }
        await VerbindenAsync(fragen, fehlerMelden);
        return null;
    }

    // ----------------------------------------------------------------- Rückgängig
    /// <summary>Was zum Dienstplan gehört; Stammdaten werden nicht zurückgenommen.</summary>
    private static readonly string[] PlanTeile = ["plans", "month_shifts", "absences", Plandaten.VermerkSchluessel];
    private const int RueckgaengigSchritte = 30;
    private readonly List<string> _verlauf = [];
    private string _stand = "";

    public bool KannRueckgaengig => _verlauf.Count > 0;

    private string PlanStand() =>
        new JsonObject(PlanTeile.Select(k => KeyValuePair.Create(k, Plan.Wurzel[k]?.DeepClone()))).ToJsonString();

    private void Merken()
    {
        var neu = PlanStand();
        if (neu == _stand) return;
        _verlauf.Add(_stand);
        if (_verlauf.Count > RueckgaengigSchritte) _verlauf.RemoveAt(0);
        _stand = neu;
    }

    /// <summary>Nach Änderungen von außen (Nextcloud): ältere Stände dürfen diese nicht überschreiben.</summary>
    private void RueckgaengigVergessen()
    {
        _verlauf.Clear();
        _stand = PlanStand();
    }

    /// <summary>Letzten Schritt am Plan zurücknehmen; danach wie nach jeder Änderung <see cref="Gespeichert"/> aufrufen.</summary>
    public bool Rueckgaengig()
    {
        if (NurLesen || _verlauf.Count == 0) return false;
        _stand = _verlauf[^1];
        _verlauf.RemoveAt(_verlauf.Count - 1);
        var alt = JsonNode.Parse(_stand)!.AsObject();
        foreach (var k in PlanTeile)
        {
            var wert = alt[k];
            alt.Remove(k);
            if (wert is null) Plan.Wurzel.Remove(k);
            else Plan.Wurzel[k] = wert;
        }
        return true;
    }

    // ----------------------------------------------------------------- Speichern
    /// <summary>
    /// Nach einer Änderung: sofort lokal speichern. Gibt true zurück, wenn die Oberfläche das Hochladen in
    /// <see cref="HochladenNach"/> einplanen soll.
    /// </summary>
    public bool Gespeichert()
    {
        Plan.VermerkeAufraeumen();
        Merken();
        _ablage.Speichern(Plan, Lokal);
        if (!AbgleichAktiv) return false;
        Ungespeichert = true;
        Status("Nextcloud: Änderungen werden gespeichert …");
        return true;
    }

    /// <summary>Gesammelte Änderungen hochladen. false = fehlgeschlagen, neuer Versuch nach 30 s.</summary>
    public async Task<bool> HochladenAsync()
    {
        if (!AbgleichAktiv || !Ungespeichert) return true;
        try
        {
            await Abgleich().PlanHochladenMitSperreAsync(Plan);
            await OffeneDiensteAblegenAsync();
            Ungespeichert = false;
            Status($"Nextcloud: gespeichert ✓ {DateTime.Now:HH:mm:ss}");
            return true;
        }
        catch (SperreVerlorenFehler ex)
        {
            SperreVerlorenBehandeln(ex.Wer);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            Status($"Nextcloud: Speichern fehlgeschlagen ({ex.Message}) – neuer Versuch in 30 s");
            return false;
        }
    }

    public async Task HerzschlagAsync()
    {
        if (!SperreGehalten) return;
        var name = Lokal.Bearbeiter;
        var (lage, wer) = await Abgleich().HerzschlagAsync();
        if (lage == SperrLage.Verloren) SperreVerlorenBehandeln(wer);
        else if (lage == SperrLage.Meine && SperreGehalten) _sperreAls = name;
    }

    public async Task SperreFreigebenAsync()
    {
        if (SperreGehalten) await Abgleich().SperreFreigebenAsync();
        SperreGehalten = false;
    }

    /// <summary>
    /// Vor dem Beenden oder einem Update: Änderungen hochladen und Sperre freigeben.
    /// <paramref name="trotzdem"/> fragt, ob ohne Hochladen weitergemacht werden soll; false = abbrechen.
    /// </summary>
    public async Task<bool> SchliessenAsync(Func<Task<bool>> trotzdem)
    {
        if (!AbgleichAktiv) return true;
        if (Ungespeichert && !await HochladenAsync() && !await trotzdem()) return false;
        await SperreFreigebenAsync();
        return true;
    }

    // ----------------------------------------------------------------- Änderungen aus dem Portal
    /// <summary>
    /// Wartende Portal-Änderungen holen und übernehmen. Fehler bleiben still –
    /// der nächste Abruf versucht es erneut.
    /// </summary>
    public async Task PortalAbrufAsync()
    {
        if (!AbgleichAktiv || !PortalAn || _portalLaeuft) return;
        _portalLaeuft = true;
        try
        {
            var ab = Abgleich();
            List<PortalAenderung> liste;
            try
            {
                liste = await ab.PortalAenderungenHolenAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return;
            }
            // Antworten auf Urlaubsänderungen kommen auch beim bearbeitenden PC an: alle 5 Minuten und vor jeder Portal-Änderung
            if (liste.Count > 0 || DateTime.UtcNow - _antraegeStand > BetrachterAktualisieren)
            {
                await AntraegeLadenAsync();
                await OffeneDiensteAblegenAsync();
            }
            if (liste.Count == 0 || !AbgleichAktiv) return;

            var erledigt = new List<PortalErgebnis>();
            var texte = new List<string>();
            var vorher = Plan.Wurzel.ToJsonString();
            foreach (var a in liste)
            {
                var (ok, text) = PlanAbgleich.PortalAenderungAnwenden(Plan, a.Inhalt, Zustimmungen, Arbeitszeit);
                erledigt.Add(new PortalErgebnis(a.Datei, PlanAbgleich.ErgebnisId(a), ok, text));
                texte.Add((ok ? "✓ " : "✗ ") + text);
            }
            if (Plan.Wurzel.ToJsonString() != vorher)
            {
                RueckgaengigVergessen();
                _ablage.Speichern(Plan, Lokal);
                Ungespeichert = true;
                // Plan nicht gespeichert – Änderungsdateien bleiben liegen, nächster Versuch beim nächsten Abruf
                if (!await HochladenAsync()) return;
                PlanGeaendert?.Invoke();
            }
            try
            {
                await ab.PortalErgebnisseAblegenAsync(erledigt);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Ergebnisdatei fehlt dann; die Änderung wird beim nächsten Abruf erneut (unverändert) bestätigt
            }
            Status("Aus dem Portal: " + string.Join(" · ", texte));
        }
        finally
        {
            _portalLaeuft = false;
        }
    }

    // ----------------------------------------------------------------- Einstellungen
    /// <summary>
    /// Nach dem Speichern der Einstellungen: Abgleich ein-/ausschalten bzw. Betrachter-Modus wechseln.
    /// </summary>
    public async Task<bool> EinstellungenUebernehmenAsync(bool warAn, bool warBetrachter, IAbgleichFragen fragen,
        Action<string>? fehlerMelden = null, bool gemeinsameGeaendert = false)
    {
        await EinstellungenWeitergebenAsync(gemeinsameGeaendert);
        if (gemeinsameGeaendert) await AntraegeLadenAsync();   // Portal ein- oder ausgeschaltet
        if (Lokal.AbgleichAn && !warAn)
            return await VerbindenAsync(fragen, fehlerMelden, ersterAbgleich: !Lokal.NurAnsehen);
        if (Lokal.AbgleichAn && warBetrachter != Lokal.NurAnsehen)
        {
            await SperreFreigebenAsync();
            return await VerbindenAsync(fragen, fehlerMelden);
        }
        if (warAn && !Lokal.AbgleichAn)
        {
            await SperreFreigebenAsync();
            BearbeitenErlauben();
            Status("");
        }
        return true;
    }

    /// <summary>
    /// Einstellungen lokal speichern und – wenn dieser PC den Plan bearbeitet – die gemeinsamen sofort auf die
    /// Nextcloud bringen. Sonst bleiben sie als offen markiert und gehen beim nächsten Verbinden mit Sperre hoch.
    /// Betrachter geben nichts weiter (sie bekommen die Einstellungen beim Verbinden).
    /// </summary>
    public async Task EinstellungenWeitergebenAsync(bool gemeinsameGeaendert)
    {
        if (gemeinsameGeaendert && Lokal.AbgleichAn && !Lokal.NurAnsehen) Lokal.EinstellungenOffen = true;
        _ablage.Speichern(Plan, Lokal);
        if (Lokal.EinstellungenOffen && AbgleichAktiv)
        {
            try
            {
                await Abgleich().EinstellungenHochladenAsync();
                Lokal.EinstellungenOffen = false;
                _ablage.LokalSpeichern(Lokal);
                Status("Nextcloud: Einstellungen für alle PCs gespeichert ✓");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
            {
                // bleibt offen – nächster Versuch beim nächsten Verbinden
            }
        }
    }

    /// <summary>
    /// „Nextcloud testen“: PROPFIND auf das Benutzerverzeichnis und – mit <paramref name="ordner"/> – ob der
    /// Plan-Ordner (daten.json) für diesen Benutzer zu finden ist.
    /// </summary>
    public static async Task<string> VerbindungTestenAsync(NextcloudZugang zugang, HttpMessageHandler? handler = null,
        string? ordner = null)
    {
        if (!zugang.Vollstaendig) return "Bitte URL, Benutzer und App-Passwort eintragen.";
        try
        {
            using var dav = new WebDav(zugang, handler);
            var da = await dav.GibtEsAsync("");
            if (da == true && ordner is not null)
            {
                var l = new LokaleDaten { Ordner = ordner };
                var gefunden = await new PlanAbgleich(dav, l).OrdnerFindenAsync();
                return gefunden is not null
                    ? $"Verbindung OK – Plan gefunden in „{gefunden}“."
                    : $"Verbindung OK, aber für den Benutzer „{zugang.Benutzer}“ liegt kein Plan (daten.json) in " +
                      $"„{ordner}“ oder den üblichen Ordnern.\n\nBitte prüfen: Ist der Ordner diesem Benutzer freigegeben? " +
                      "Stimmt der Ordnername?";
            }
            return da switch
            {
                true => "Verbindung OK.",
                null => "Anmeldung abgelehnt – Benutzer/App-Passwort prüfen.",
                false => "Keine Antwort vom WebDAV – URL prüfen.",
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            return "Keine Verbindung: " + ex.Message;
        }
    }
}
