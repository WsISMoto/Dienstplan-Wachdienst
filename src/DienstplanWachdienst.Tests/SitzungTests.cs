using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Tests;

public class SitzungTests : IDisposable
{
    private const string O = "Dienstplan-Wachdienst";
    private readonly string _ordner = Path.Combine(Path.GetTempPath(), $"dienstplan-sitzung-{Guid.NewGuid():N}");
    private readonly FakeNextcloud _nc = new();

    public void Dispose()
    {
        if (Directory.Exists(_ordner)) Directory.Delete(_ordner, true);
    }

    private sealed class Fragen : IAbgleichFragen
    {
        public void Status(string text) { }
        public Task<bool> VeralteteSperreUebernehmenAsync(string wer, int minuten) => Task.FromResult(true);
        public Task<SperrWahl> GesperrtAsync(string wer) => Task.FromResult(SperrWahl.NurAnsehen);
        public Task<bool?> ErsterAbgleichAsync() => Task.FromResult<bool?>(true);
    }

    private PlanSitzung Sitzung(bool an = true, bool betrachter = false, bool portal = false)
    {
        _nc.Ordner.Add(O);
        var ablage = new Ablage(_ordner);
        var g = ablage.Laden();
        g.Lokal.NcUrl = "https://cloud.test";
        g.Lokal.NcBenutzer = "test";
        g.Lokal.NcPasswort = "pw";
        g.Lokal.Bearbeiter = "Büro";
        g.Lokal.AbgleichAn = an;
        g.Lokal.NurAnsehen = betrachter;
        g.Lokal.PortalAn = portal;
        g.Plan.Wurzel.Liste("employees").Add(new JsonObject { ["id"] = "e1", ["name"] = "Ben" });
        return new PlanSitzung(ablage, g, (l, als) => new PlanAbgleich(new WebDav(FakeNextcloud.Zugang, _nc), l) { PortalWarten = TimeSpan.Zero, SperreAls = als });
    }

    [Fact]
    public void Rueckgaengig_nimmt_Schritt_fuer_Schritt_zurueck()
    {
        var s = Sitzung(an: false);
        s.Gespeichert();
        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        s.Gespeichert();
        s.Plan.Setzen("2026-12", "e1", 3, "V1");
        s.Gespeichert();
        Assert.True(s.Rueckgaengig());
        s.Gespeichert();
        Assert.Equal("T1", s.Plan.Eintrag("2026-12", "e1", 3));
        Assert.True(s.Rueckgaengig());
        s.Gespeichert();
        Assert.Equal("", s.Plan.Eintrag("2026-12", "e1", 3));
        Assert.False(s.KannRueckgaengig);
        Assert.Single(s.Plan.Wurzel.Liste("employees").Objekte()); // Stammdaten bleiben
    }

    [Fact]
    public async Task Ohne_Abgleich_nur_dieser_PC()
    {
        var s = Sitzung(an: false);
        Assert.True(await s.VerbindenAsync(new Fragen()));
        Assert.Equal(PlanAnzeige.NurDieserPc, s.Anzeige);
        Assert.False(s.Gespeichert());
        Assert.Empty(_nc.Protokoll);
    }

    [Fact]
    public async Task Bearbeiten_speichern_hochladen_und_schliessen()
    {
        var s = Sitzung();
        await s.VerbindenAsync(new Fragen());
        Assert.Equal(PlanAnzeige.DuBearbeitest, s.Anzeige);
        Assert.Contains("Ben", _nc.Text($"{O}/daten.json")); // kein Plan auf der Nextcloud → lokaler hochgeladen

        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        Assert.True(s.Gespeichert());
        Assert.True(s.Ungespeichert);
        Assert.True(await s.HochladenAsync());
        Assert.False(s.Ungespeichert);
        Assert.Contains("\"T1\"", _nc.Text($"{O}/daten.json"));

        s.Plan.Setzen("2026-12", "e1", 4, "V1");
        s.Gespeichert();
        Assert.True(await s.SchliessenAsync(() => Task.FromResult(false)));
        Assert.Contains("\"V1\"", _nc.Text($"{O}/daten.json"));
        Assert.False(_nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Hochladen_fehlgeschlagen_fragt_vor_dem_Schliessen()
    {
        var s = Sitzung();
        await s.VerbindenAsync(new Fragen());
        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        s.Gespeichert();
        _nc.Immer = System.Net.HttpStatusCode.InternalServerError;
        Assert.False(await s.HochladenAsync());
        Assert.Contains("fehlgeschlagen", s.StatusText);
        var gefragt = false;
        Assert.False(await s.SchliessenAsync(() => { gefragt = true; return Task.FromResult(false); }));
        Assert.True(gefragt);
        Assert.True(s.SperreGehalten);
    }

    [Fact]
    public async Task Gesperrt_ist_schreibgeschuetzt_und_laedt_nichts_hoch()
    {
        var s = Sitzung();
        _nc.Setzen($"{O}/sperre.json", $$"""{"editor":"Chef","host":"PC-X","since":"x","beat":"{{PlanAbgleich.UtcJetzt()}}"}""");
        await s.VerbindenAsync(new Fragen());
        Assert.Equal(PlanAnzeige.Gesperrt, s.Anzeige);
        Assert.True(s.NurLesen);
        Assert.False(s.Gespeichert());
        Assert.True(await s.SchliessenAsync(() => Task.FromResult(false)));
        Assert.Contains("Chef", _nc.Text($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Offline_wird_gemeldet()
    {
        var s = Sitzung();
        _nc.Immer = System.Net.HttpStatusCode.Unauthorized;
        string? meldung = null;
        await s.VerbindenAsync(new Fragen(), m => meldung = m);
        Assert.Equal(PlanAnzeige.NichtErreichbar, s.Anzeige);
        Assert.Contains("Anmeldung abgelehnt", meldung);
    }

    [Fact]
    public async Task Betrachter_wechselt_nach_Einstellungen_zum_Bearbeiten()
    {
        var s = Sitzung(betrachter: true);
        _nc.Setzen($"{O}/daten.json", """{"employees":[{"id":"r","name":"Cloud"}]}""");
        await s.VerbindenAsync(new Fragen());
        Assert.Equal(PlanAnzeige.NurAnsehen, s.Anzeige);
        Assert.Equal("Cloud", s.Plan.MitarbeiterMitId("r")!.Name);
        Assert.StartsWith("Ansicht – Stand von der Nextcloud", s.StatusText);

        s.Lokal.NurAnsehen = false;
        await s.EinstellungenUebernehmenAsync(warAn: true, warBetrachter: true, new Fragen());
        Assert.Equal(PlanAnzeige.DuBearbeitest, s.Anzeige);

        s.Lokal.AbgleichAn = false;
        await s.EinstellungenUebernehmenAsync(warAn: true, warBetrachter: false, new Fragen());
        Assert.Equal(PlanAnzeige.NurDieserPc, s.Anzeige);
        Assert.False(_nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Bearbeitender_PC_legt_Einstellungen_ab_und_gibt_Aenderungen_weiter()
    {
        var s = Sitzung();
        s.Lokal.Bundesland = "Schleswig-Holstein";
        s.Lokal.SmtpHost = "mail.test";
        s.Lokal.SmtpPasswort = "geheim";
        await s.VerbindenAsync(new Fragen());
        var oben = _nc.Text($"{O}/{PlanAbgleich.EinstellungenName}");
        Assert.Contains("Schleswig-Holstein", oben);
        Assert.Contains("mail.test", oben);
        Assert.DoesNotContain("geheim", oben);
        Assert.DoesNotContain("smtp_pass", oben);
        Assert.DoesNotContain("nc_", oben);

        var vorher = s.Lokal.GemeinsameEinstellungen();
        s.Lokal.Ruhezeit = "10";
        Assert.True(s.Lokal.GemeinsameGeaendert(vorher));
        await s.EinstellungenUebernehmenAsync(warAn: true, warBetrachter: false, new Fragen(), gemeinsameGeaendert: true);
        Assert.Equal("10", DienstplanWachdienst.Core.Daten.Json.Objekt(_nc.Text($"{O}/{PlanAbgleich.EinstellungenName}"))!["settings"]!["rest_hours"]!.GetValue<string>());
        Assert.False(s.Lokal.EinstellungenOffen);
    }

    [Fact]
    public async Task Betrachter_uebernimmt_Einstellungen_beim_Verbinden()
    {
        var s = Sitzung(betrachter: true);
        _nc.Setzen($"{O}/daten.json", """{"employees":[{"id":"r","name":"Cloud"}]}""");
        _nc.Setzen($"{O}/{PlanAbgleich.EinstellungenName}",
            """{"settings":{"holiday_state":"Bayern","holiday_extra":"24.12.","smtp_host":"mail.test","mail_body":"Hallo"}}""");
        var geaendert = 0;
        s.EinstellungenGeaendert += () => geaendert++;
        await s.VerbindenAsync(new Fragen());
        Assert.Equal("Bayern", s.Lokal.Bundesland);
        Assert.Equal("24.12.", s.Lokal.ExtraFeiertage);
        Assert.Equal("mail.test", s.Lokal.SmtpHost);
        Assert.Equal("Hallo", s.Lokal.MailText);
        Assert.Equal(1, geaendert);
        Assert.Contains("Bayern", File.ReadAllText(Path.Combine(_ordner, "lokal.json")));
        // Betrachter schreiben nie Einstellungen
        await s.EinstellungenUebernehmenAsync(warAn: true, warBetrachter: true, new Fragen(), gemeinsameGeaendert: true);
        Assert.Contains("Bayern", _nc.Text($"{O}/{PlanAbgleich.EinstellungenName}"));
        Assert.False(s.Lokal.EinstellungenOffen);
    }

    [Fact]
    public async Task Offene_Einstellungen_gehen_beim_naechsten_Verbinden_hoch()
    {
        var s = Sitzung();
        _nc.Setzen($"{O}/{PlanAbgleich.EinstellungenName}", """{"settings":{"rest_hours":"11"}}""");
        s.Lokal.Ruhezeit = "9";
        s.Lokal.EinstellungenOffen = true;   // offline geändert
        await s.VerbindenAsync(new Fragen());
        Assert.Equal("9", s.Lokal.Ruhezeit);
        Assert.Contains("\"9\"", _nc.Text($"{O}/{PlanAbgleich.EinstellungenName}"));
        Assert.False(s.Lokal.EinstellungenOffen);
    }

    [Fact]
    public async Task Verbindungstest_sucht_den_Plan_Ordner()
    {
        _nc.Ordner.Add("Shared");
        _nc.Ordner.Add("Shared/Dienstplan-Wachdienst");
        Assert.StartsWith("Verbindung OK, aber", await PlanSitzung.VerbindungTestenAsync(FakeNextcloud.Zugang, _nc, "Dienstplan-Wachdienst"));
        _nc.Setzen("Shared/Dienstplan-Wachdienst/daten.json", "{}");
        Assert.Equal("Verbindung OK – Plan gefunden in „Shared/Dienstplan-Wachdienst“.",
            await PlanSitzung.VerbindungTestenAsync(FakeNextcloud.Zugang, _nc, "Dienstplan-Wachdienst"));
    }

    [Fact]
    public async Task Verbindungstest()
    {
        Assert.Equal("Verbindung OK.", await PlanSitzung.VerbindungTestenAsync(FakeNextcloud.Zugang, _nc));
        _nc.Immer = System.Net.HttpStatusCode.Unauthorized;
        Assert.StartsWith("Anmeldung abgelehnt", await PlanSitzung.VerbindungTestenAsync(FakeNextcloud.Zugang, _nc));
        Assert.StartsWith("Bitte", await PlanSitzung.VerbindungTestenAsync(new NextcloudZugang("", "", ""), _nc));
    }

    [Fact]
    public async Task Portal_Aenderung_wird_uebernommen_hochgeladen_und_bestaetigt()
    {
        var s = Sitzung(portal: true);
        await s.VerbindenAsync(new Fragen());
        _nc.Ordner.Add($"{O}/aenderungen");
        _nc.Setzen($"{O}/aenderungen/x1.json",
            """{"id":"x1","zeit":"2026-12-01T09:00:00Z","von":"Portal","monat":"2026-12","emp":"e1","tag":"5","alt":"","neu":"N1","absenz":{"id":"q1","von":"2026-12-05","bis":"2026-12-05"}}""");
        var neuGezeichnet = 0;
        s.PlanGeaendert += () => neuGezeichnet++;
        await s.PortalAbrufAsync();
        Assert.Equal("N1", s.Plan.Eintrag("2026-12", "e1", 5));
        Assert.Equal(1, neuGezeichnet);
        Assert.Equal(("e1", "2026-12-05"), (Assert.Single(s.Plan.Abwesenheiten).MitarbeiterId, s.Plan.Abwesenheiten.Single().Von));
        Assert.Contains("\"N1\"", _nc.Text($"{O}/daten.json"));
        Assert.False(_nc.Dateien.ContainsKey($"{O}/aenderungen/x1.json"));
        Assert.True(_nc.Dateien.ContainsKey($"{O}/aenderungen/ergebnis/x1.json"));
        Assert.StartsWith("Aus dem Portal: ✓", s.StatusText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // Chef hat schon wieder geschlossen
    public async Task Uebernommene_Sperre_schuetzt_den_Plan_des_anderen(bool nochGesperrt)
    {
        var s = Sitzung();
        await s.VerbindenAsync(new Fragen());
        const string chefPlan = """{"employees":[{"id":"e1","name":"Ben"}],"plans":{"2026-12":{"e1":{"9":"CHEF"}}}}""";
        if (nochGesperrt) _nc.Setzen($"{O}/sperre.json", $$"""{"editor":"Chef","host":"PC-X","since":"x","beat":"{{PlanAbgleich.UtcJetzt()}}"}""");
        else _nc.Dateien.Remove($"{O}/sperre.json");
        _nc.Setzen($"{O}/daten.json", chefPlan);
        string? meldung = null;
        s.SperreVerloren += t => meldung = t;

        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        s.Gespeichert();
        Assert.False(await s.HochladenAsync());
        await s.HerzschlagAsync();
        await s.SperreFreigebenAsync();
        Assert.Equal(chefPlan, _nc.Text($"{O}/daten.json"));
        Assert.Equal(nochGesperrt, _nc.Dateien.ContainsKey($"{O}/sperre.json"));
        Assert.Equal(PlanAnzeige.Gesperrt, s.Anzeige);
        Assert.Contains("nicht in den gemeinsamen Plan", meldung);
        Assert.Contains("\"T1\"", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_ordner, "Sicherungen"), "nicht-hochgeladen_*"))));
    }

    [Fact]
    public async Task Neuer_Bearbeiter_Name_verliert_die_Sperre_nicht()
    {
        var s = Sitzung();
        await s.VerbindenAsync(new Fragen());
        s.Lokal.Bearbeiter = "Neuer Name";
        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        s.Gespeichert();
        Assert.True(await s.HochladenAsync());
        await s.HerzschlagAsync();
        Assert.Contains("Neuer Name", _nc.Text($"{O}/sperre.json"));
        Assert.True(s.AbgleichAktiv);
        await s.SperreFreigebenAsync();
        Assert.False(_nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Theory]
    [InlineData("{ kaputt")]
    [InlineData("")]
    public async Task Beschaedigter_Plan_wird_nicht_ueberschrieben(string inhalt)
    {
        var s = Sitzung();
        _nc.Setzen($"{O}/daten.json", inhalt);
        string? fehler = null;
        await s.VerbindenAsync(new Fragen(), m => fehler = m);
        Assert.True(s.NurLesen);
        Assert.Contains("beschädigt", fehler);
        Assert.Equal(inhalt, _nc.Text($"{O}/daten.json"));
        Assert.False(_nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Bearbeitender_PC_laedt_Antworten_aus_dem_Portal_nach()
    {
        var s = Sitzung(portal: true);
        _nc.Setzen($"{O}/portal.json", """{"antraege":"/Z/Antraege"}""");
        await s.VerbindenAsync(new Fragen());
        Assert.Empty(s.Zustimmungen);
        var pfad = PortalAustausch.Aufloesen(O, "/Z/Antraege");
        _nc.Setzen($"{pfad}/zustimmung.json",
            """{"anfragen":[{"id":"a","dienstplan_id":"e1","von":"2026-12-21","bis":"2026-12-22","antwort":"ja"}]}""");
        await s.AktualisierenAsync(new Fragen());
        Assert.Equal("ja", Assert.Single(s.Zustimmungen).Antwort);
        Assert.True(s.SperreGehalten);
    }

    [Fact]
    public async Task Ohne_Portal_Verbindung_bleiben_Portal_Dateien_unberuehrt()
    {
        var s = Sitzung();
        _nc.Setzen($"{O}/portal.json", """{"antraege":"/Z/Antraege"}""");
        _nc.Ordner.Add($"{O}/aenderungen");
        _nc.Setzen($"{O}/aenderungen/x1.json", """{"id":"x1","von":"Portal","monat":"2026-12","emp":"e1","tag":"5","alt":"","neu":"N1"}""");
        await s.VerbindenAsync(new Fragen());
        await s.PortalAbrufAsync();
        s.Plan.Setzen("2026-12", "e1", 3, "T1");
        s.Gespeichert();
        Assert.True(await s.HochladenAsync());
        Assert.False(s.PortalAn);
        Assert.Equal("", s.Plan.Eintrag("2026-12", "e1", 5));
        Assert.True(_nc.Dateien.ContainsKey($"{O}/aenderungen/x1.json"));
        Assert.DoesNotContain(_nc.Protokoll, z => z.Contains("portal.json") || z.Contains("aenderungen") || z.Contains("Antraege"));
    }

    [Fact]
    public async Task Portal_ausschalten_leert_die_Anzeige_und_gilt_fuer_alle_PCs()
    {
        var s = Sitzung(portal: true);
        _nc.Setzen($"{O}/portal.json", """{"antraege":"/Z/Antraege"}""");
        _nc.Setzen($"{PortalAustausch.Aufloesen(O, "/Z/Antraege")}/offen.json",
            """{"antraege":[{"dienstplan_id":"e1","art":"urlaub","von":"2026-12-28","bis":"2026-12-30"}]}""");
        await s.VerbindenAsync(new Fragen());
        Assert.Single(s.OffeneAntraege);
        s.Lokal.PortalAn = false;
        await s.EinstellungenUebernehmenAsync(true, false, new Fragen(), gemeinsameGeaendert: true);
        Assert.Empty(s.OffeneAntraege);
        Assert.Equal("", (string)JsonNode.Parse(_nc.Text($"{O}/einstellungen.json"))!["settings"]!["portal"]!);
    }
}
