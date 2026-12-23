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

    private readonly Ablage _ablage;
    private readonly Func<LokaleDaten, PlanAbgleich> _abgleichFabrik;

    public PlanSitzung(Ablage ablage, GeladeneDaten geladen, Func<LokaleDaten, PlanAbgleich>? abgleichFabrik = null)
    {
        _ablage = ablage;
        Plan = geladen.Plan;
        Lokal = geladen.Lokal;
        RueckgaengigVergessen();
        _abgleichFabrik = abgleichFabrik ?? (l => new PlanAbgleich(new WebDav(l.Zugang), l,
            Path.Combine(ablage.Ordner, "Sicherungen")));
    }

    public Plandaten Plan { get; private set; }
    public LokaleDaten Lokal { get; }

    /// <summary>Planlogik für den aktuellen Plan mit Feiertagen und Ruhezeit aus den Einstellungen dieses PCs.</summary>
    public Core.Plan.Planlogik Logik => new(Plan, new Core.Plan.Feiertage(Lokal.Bundesland, Lokal.ExtraFeiertage),
        Core.Plan.Regeln.Ruhezeit(Lokal.Ruhezeit));

    /// <summary>Arbeitszeitprüfung für den aktuellen Plan – nach jeder Planänderung neu holen.</summary>
    public Core.Plan.Arbeitszeit Arbeitszeit => new(Logik, Lokal.ArbeitszeitTarif);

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
    /// <summary>Der Plan wurde ersetzt – Anzeige neu aufbauen.</summary>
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

    private PlanAbgleich Abgleich() => _abgleichFabrik(Lokal);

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
            BearbeitenErlauben();
            Status("Nextcloud: verbunden – du bearbeitest den Plan ✓");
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
        return true;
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
            return "Du bearbeitest den Plan gerade selbst – er ist aktuell.";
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
            await Abgleich().PlanHochladenAsync(Plan);
            Ungespeichert = false;
            Status($"Nextcloud: gespeichert ✓ {DateTime.Now:HH:mm:ss}");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AbgleichFehler)
        {
            Status($"Nextcloud: Speichern fehlgeschlagen ({ex.Message}) – neuer Versuch in 30 s");
            return false;
        }
    }

    public async Task HerzschlagAsync()
    {
        if (SperreGehalten) await Abgleich().HerzschlagAsync();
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

    // ----------------------------------------------------------------- Einstellungen
    /// <summary>
    /// Nach dem Speichern der Einstellungen: Abgleich ein-/ausschalten bzw. Betrachter-Modus wechseln.
    /// </summary>
    public async Task<bool> EinstellungenUebernehmenAsync(bool warAn, bool warBetrachter, IAbgleichFragen fragen,
        Action<string>? fehlerMelden = null, bool gemeinsameGeaendert = false)
    {
        await EinstellungenWeitergebenAsync(gemeinsameGeaendert);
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
