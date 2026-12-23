using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

/// <summary>Austausch mit dem Portal. Testdaten/portal/* hat „Portal Wachdienst“ selbst geschrieben (app/soll_ist.py).</summary>
public class PortalTests
{
    private const string O = "Dienstplan-Wachdienst";

    private static (FakeNextcloud nc, PlanAbgleich ab) Aufbau(bool mitPortal = true, bool an = true)
    {
        var nc = new FakeNextcloud();
        nc.Ordner.UnionWith([O]);
        if (mitPortal)
        {
            var ordner = Path.Combine(AppContext.BaseDirectory, "Testdaten", "portal");
            nc.Dateien[$"{O}/portal.json"] = File.ReadAllBytes(Path.Combine(ordner, "portal.json"));
            nc.Dateien["Portal-Wachdienst/Zeiterfassung/Soll-Ist/2026-12.json"] = File.ReadAllBytes(Path.Combine(ordner, "2026-12.json"));
        }
        var lokal = new LokaleDaten { NcUrl = "https://cloud.test", NcBenutzer = "test", NcPasswort = "pw", Ordner = O, AbgleichAn = true, PortalAn = an };
        return (nc, new PlanAbgleich(new WebDav(FakeNextcloud.Zugang, nc), lokal));
    }

    [Fact]
    public void Relative_Pfade_werden_aufgeloest()
    {
        Assert.Equal("Portal-Wachdienst/Zeiterfassung/Soll-Ist", PortalAustausch.Aufloesen(O, "../Portal-Wachdienst/Zeiterfassung/Soll-Ist"));
        Assert.Equal("Dienstplan-Wachdienst/x", PortalAustausch.Aufloesen("/Dienstplan-Wachdienst/", "./x"));
        Assert.Throws<AbgleichFehler>(() => PortalAustausch.Aufloesen(O, "../../../x"));
    }

    [Fact]
    public async Task Soll_Ist_aus_dem_Portal_lesen()
    {
        var (_, ab) = Aufbau();
        var z = await ab.PortalZeigerAsync();
        Assert.NotNull(z);
        Assert.Null(await ab.SollIstAsync(z, "2026-10"));
        var d = await ab.SollIstAsync(z, "2026-12");
        Assert.NotNull(d);
        Assert.Equal("2026-12", d.Monat);
        Assert.False(d.Abgeschlossen);
        var anna = d.Mitarbeiter.Single(m => m.DienstplanId == "e01");
        Assert.Equal(("17", 960, 460, -500, 30), (anna.Personalnr, anna.Soll, anna.Ist, anna.Saldo, anna.Pause));
        var s = anna.Schichten.Single();
        Assert.Equal((new DateTime(2026, 12, 1, 6, 0, 0), new DateTime(2026, 12, 1, 14, 10, 0), 460), (s.Start, s.Ende, s.Arbeit));
        var ben = d.Mitarbeiter.Single(m => m.DienstplanId == "e02");
        Assert.Equal(480, ben.Nacht);
        Assert.Equal(360, ben.Feiertag);
        var paul = d.Mitarbeiter.Single(m => m.Name == "Paul Ohne");
        Assert.Null(paul.Saldo);
        Assert.Equal("unbekannt", paul.SollQuelle);
    }

    [Fact]
    public async Task Ohne_portal_json_gibt_es_keinen_Zeiger()
    {
        var (_, ab) = Aufbau(mitPortal: false);
        Assert.Null(await ab.PortalZeigerAsync());
    }

    [Fact]
    public async Task Ausgeschaltet_wird_nichts_vom_Portal_gelesen()
    {
        var (nc, ab) = Aufbau(an: false);
        nc.Ordner.Add($"{O}/aenderungen");
        nc.Setzen($"{O}/aenderungen/a.json", "{}");
        Assert.Null(await ab.PortalZeigerAsync());
        Assert.Empty(await ab.PortalAenderungenHolenAsync());
        Assert.Empty(nc.Protokoll);
    }

    [Fact]
    public async Task Unterlagen_landen_im_Eingang_des_Portals()
    {
        var (nc, ab) = Aufbau();
        var z = (await ab.PortalZeigerAsync())!;
        var pfad = await ab.UnterlageAblegenAsync(z, "17", "sv_meldung", @"C:\x\SV_2026-12.pdf", "%PDF-1"u8.ToArray());
        Assert.Equal("Portal-Wachdienst/Unterlagen-Eingang/17/sv_meldung/SV_2026-12.pdf", pfad);
        Assert.Equal("%PDF-1", nc.Text(pfad));
        await ab.LohnabrechnungenAblegenAsync(z, "Abrechnungen_12.pdf", "%PDF-L"u8.ToArray());
        Assert.Equal("%PDF-L", nc.Text("Portal-Wachdienst/Unterlagen-Eingang/Abrechnungen_12.pdf"));
        await Assert.ThrowsAsync<AbgleichFehler>(() => ab.UnterlageAblegenAsync(z, "../17", "sonstiges", "a.pdf", "%PDF"u8.ToArray()));
        var aus = z with { UnterlagenEingang = "" };
        await Assert.ThrowsAsync<AbgleichFehler>(() => ab.UnterlageAblegenAsync(aus, "17", "sonstiges", "a.pdf", "%PDF"u8.ToArray()));
    }

    [Fact]
    public void Dateien_werden_wie_im_Portal_geprueft()
    {
        Assert.Null(PortalAustausch.DateiFehler("a.PDF", "%PDF-1.7"u8.ToArray()));
        Assert.Null(PortalAustausch.DateiFehler("b.jpg", [1, 2, 3]));
        Assert.Contains("kein PDF", PortalAustausch.DateiFehler("c.pdf", "hallo"u8.ToArray()));
        Assert.Contains("nur PDF", PortalAustausch.DateiFehler("d.docx", [1]));
        Assert.Equal("7:30", PortalAustausch.Stunden(450));
        Assert.Equal("+0:30", PortalAustausch.Stunden(30, vorzeichen: true));
        Assert.Equal("−7:20", PortalAustausch.Stunden(-440, vorzeichen: true));
    }

    [Fact]
    public void Veroeffentlichen_gibt_den_Monat_frei_und_kommt_in_den_gemeinsamen_Plan()
    {
        var p = Plandaten.Neu();
        Assert.False(p.GemeinsamerTeil().ContainsKey("published"));   // nicht ungefragt anlegen
        p.Veroeffentlichen("2027-01", "Büro", "2026-12-02T10:00:00Z");
        var m = p.GemeinsamerTeil()["published"]!["2027-01"]!;
        Assert.Equal(("2026-12-02T10:00:00Z", "Büro", false), ((string)m["zeit"]!, (string)m["von"]!, (bool)m["versendet"]!));
        Assert.Equal(m.ToJsonString(), Plandaten.AusJson(p.GemeinsamerTeil()).GemeinsamerTeil()["published"]!["2027-01"]!.ToJsonString());
    }

    [Fact]
    public void Mail_aus_dem_Portal_ueberschreibt_Plan_Adresse()
    {
        var plan = Plandaten.Neu();
        var ma = new JsonObject { ["id"] = "e1", ["name"] = "A", ["email"] = "alt@x.de" };
        var ohne = new JsonObject { ["id"] = "e2", ["name"] = "B", ["email"] = "b@x.de" };
        plan.Wurzel.Liste("employees").Add(ma);
        plan.Wurzel.Liste("employees").Add(ohne);
        SollIstZeile Z(string id, string mail) => new(id, "1", "n", 0, "", 0, 0, 0, 0, 0, 0, 0, [], [], mail);
        var si = new SollIstMonat("2026-12", false, "", [Z("e1", "Neu@x.de"), Z("e2", ""), Z("e9", "fremd@x.de")]);
        Assert.True(PlanSitzung.MailAdressenUebernehmen(plan, si));
        Assert.Equal("Neu@x.de", plan.MitarbeiterMitId("e1")!.Email);
        Assert.Equal("b@x.de", plan.MitarbeiterMitId("e2")!.Email);   // leere Portal-Adresse ändert nichts
        Assert.False(PlanSitzung.MailAdressenUebernehmen(plan, si));  // gleich (ohne Groß/Klein) = keine Änderung
    }

    private static Plandaten UrlaubPlan() => Plandaten.AusJson(JsonNode.Parse("""
        {"employees":[{"id":"e1","name":"A"}],"shifts":[{"code":"U","name":"Urlaub"},{"code":"T1","name":"TD früh"}],
         "plans":{"2026-12":{"e1":{"21":"U","22":"U","23":"T1"}}},"month_shifts":{},
         "absences":[{"id":"x","emp":"e1","code":"U","von":"2026-12-21","bis":"2026-12-22"}],"group_rules":[]}
        """)!.AsObject());

    [Fact]
    public void GenehmigterUrlaub_IstGesperrt_BisDerMitarbeiterZustimmt()
    {
        var plan = UrlaubPlan();
        var keine = new List<UrlaubZustimmung>();
        Assert.True(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 21), "U", keine));
        Assert.False(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 23), "T1", keine), "kein Urlaub");
        Assert.False(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 21), "", keine), "Zelle schon geleert");
        Assert.False(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 25), "U", keine), "keine Abwesenheit an dem Tag");
        var ja = new UrlaubZustimmung("a", "e1", new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 21), "ja");
        Assert.False(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 21), "U", [ja]));
        Assert.True(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 22), "U", [ja]), "nur der zugestimmte Tag");
        Assert.True(Planlogik.UrlaubGesperrt(plan, "e1", new DateOnly(2026, 12, 21), "U", [ja with { Antwort = "nein" }]));
    }

    [Fact]
    public void PortalAenderung_BeachtetGenehmigtenUrlaub()
    {
        JsonObject Ch(string von) => JsonNode.Parse($$"""
            {"von":"{{von}}","monat":"2026-12","emp":"e1","tag":"21","alt":"U","neu":"T1"}
            """)!.AsObject();
        var plan = UrlaubPlan();
        Assert.False(PlanAbgleich.PortalAenderungAnwenden(plan, Ch("Anna")).Ok);
        Assert.Equal("U", plan.Eintrag("2026-12", "e1", 21));
        var ja = new UrlaubZustimmung("a", "e1", new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 21), "ja");
        Assert.True(PlanAbgleich.PortalAenderungAnwenden(plan, Ch("Anna"), [ja]).Ok);
        Assert.True(PlanAbgleich.PortalAenderungAnwenden(UrlaubPlan(), Ch("Portal")).Ok);   // Leitung hat im Portal entschieden
    }

    [Fact]
    public void Zustimmungen_WerdenGelesen()
    {
        var o = JsonNode.Parse("""
            {"anfragen":[{"id":"a","dienstplan_id":"e1","von":"2026-12-21","bis":"2026-12-22","antwort":"ja"},
                         {"id":"b","dienstplan_id":"e1","von":"x","bis":"2026-12-22","antwort":"ja"}]}
            """)!.AsObject();
        Assert.Equal([new UrlaubZustimmung("a", "e1", new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 22), "ja")],
            PortalAustausch.ZustimmungenLesen(o));
    }

    [Fact]
    public void OffeneAntraege_WerdenGelesen_UnlesbareUebersprungen()
    {
        var o = JsonNode.Parse("""
            {"antraege":[{"dienstplan_id":"e1","art":"urlaub","von":"2026-12-28","bis":"2026-12-30"},
                         {"dienstplan_id":"e2","art":"urlaub","von":"kaputt","bis":"2026-12-30"},
                         {"dienstplan_id":"","art":"urlaub","von":"2026-12-01","bis":"2026-12-02"}]}
            """)!.AsObject();
        var a = PortalAustausch.AntraegeLesen(o);
        Assert.Single(a);
        Assert.Equal(new OffenerAntrag("e1", "urlaub", new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 30)), a[0]);
    }

    [Fact]
    public void OffeneDienste_NurUnterbesetzte_MitUhrzeit()
    {
        var plan = Plandaten.AusJson(JsonNode.Parse("""
            {"employees":[{"id":"e1","name":"A"}],
             "shifts":[{"code":"S1","name":"SD spät","start":"14:00","end":"22:00","soll":"1"},
                       {"code":"T1","name":"TD","start":"06:00","end":"14:00","soll":"1"},
                       {"code":"X","name":"ohne Soll","start":"06:00","end":"14:00"}],
             "plans":{"2026-12":{"e1":{"21":"S1"}}},"month_shifts":{},"absences":[],"group_rules":[]}
            """)!.AsObject());
        var offen = new Planlogik(plan).OffeneDienste(new DateOnly(2026, 12, 21), 2);
        Assert.DoesNotContain(offen, o => o.Datum == new DateOnly(2026, 12, 21) && o.Code == "S1");   // besetzt
        Assert.Contains(offen, o => o.Datum == new DateOnly(2026, 12, 21) && o.Code == "T1" && o.Start == "06:00" && o.Ende == "14:00");
        Assert.Contains(offen, o => o.Datum == new DateOnly(2026, 12, 22) && o.Code == "S1");
        Assert.DoesNotContain(offen, o => o.Code == "X");
        Assert.DoesNotContain(offen, o => o.Datum > new DateOnly(2026, 12, 22));
    }
}
