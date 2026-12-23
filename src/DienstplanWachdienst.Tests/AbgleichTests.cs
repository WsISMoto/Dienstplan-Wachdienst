using System.Text.Json.Nodes;
using DienstplanWachdienst.Common.Nextcloud;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Tests;

public class AbgleichTests
{
    private const string O = "Shared/Dienstplan-Wachdienst";

    private sealed class Fragen(SperrWahl wahl = SperrWahl.NurAnsehen, bool veraltetNehmen = true, bool? erster = true) : IAbgleichFragen
    {
        public List<string> Gefragt { get; } = [];
        public void Status(string text) { }
        public Task<bool> VeralteteSperreUebernehmenAsync(string wer, int minuten) { Gefragt.Add("veraltet"); return Task.FromResult(veraltetNehmen); }
        public Task<SperrWahl> GesperrtAsync(string wer) { Gefragt.Add("gesperrt:" + wer); return Task.FromResult(wahl); }
        public Task<bool?> ErsterAbgleichAsync() { Gefragt.Add("erster"); return Task.FromResult(erster); }
    }

    private static (FakeNextcloud nc, PlanAbgleich ab, LokaleDaten lokal) Aufbau(bool nurAnsehen = false, string ordner = O)
    {
        var nc = new FakeNextcloud();
        nc.Ordner.UnionWith(["Shared", O]);
        var lokal = new LokaleDaten
        {
            NcUrl = "https://cloud.test", NcBenutzer = "test", NcPasswort = "pw", Ordner = ordner, Bearbeiter = "Büro",
            AbgleichAn = true, NurAnsehen = nurAnsehen, PortalAn = true,
        };
        return (nc, new PlanAbgleich(new WebDav(FakeNextcloud.Zugang, nc), lokal) { PortalWarten = TimeSpan.Zero }, lokal);
    }

    private static string Sperre(string editor, string host, DateTime beat) =>
        new JsonObject { ["editor"] = editor, ["host"] = host, ["since"] = "2026-12-01T08:00:00Z",
            ["beat"] = beat.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") }.ToJsonString();

    private const string Remote = """{"employees":[{"id":"r1","name":"Von der Cloud"}],"shifts":[],"plans":{},"month_shifts":{},"absences":[],"group_rules":[]}""";

    [Fact]
    public async Task Freier_Plan_wird_gesperrt_und_geladen()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/daten.json", Remote);
        var e = await ab.StartenAsync(Plandaten.Neu(), false, new Fragen());
        Assert.Equal(AbgleichZustand.Bearbeiten, e.Zustand);
        Assert.Equal("Von der Cloud", e.Plan!.MitarbeiterMitId("r1")!.Name);
        var sperre = JsonNode.Parse(nc.Text($"{O}/sperre.json"))!;
        Assert.Equal(("Büro", PlanAbgleich.Host), ((string)sperre["editor"]!, (string)sperre["host"]!));

        await ab.SperreFreigebenAsync();
        Assert.False(nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Fremde_Sperre_fragt_und_zeigt_nur_an()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/daten.json", Remote);
        nc.Setzen($"{O}/sperre.json", Sperre("Chef", "PC-CHEF", DateTime.UtcNow.AddMinutes(-2)));
        var f = new Fragen(SperrWahl.NurAnsehen);
        var e = await ab.StartenAsync(Plandaten.Neu(), false, f);
        Assert.Equal(AbgleichZustand.NurLesen, e.Zustand);
        Assert.Equal("gesperrt von Chef", e.Grund);
        Assert.NotNull(e.Plan);
        Assert.Single(f.Gefragt);
        Assert.Contains("Chef", nc.Text($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Veraltete_Sperre_kann_uebernommen_werden()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/sperre.json", Sperre("Chef", "PC-CHEF", DateTime.UtcNow.AddMinutes(-45)));
        var f = new Fragen();
        var e = await ab.StartenAsync(Plandaten.Neu(), false, f);
        Assert.Equal(AbgleichZustand.Bearbeiten, e.Zustand);
        Assert.Equal(["veraltet"], f.Gefragt);
        Assert.Contains(PlanAbgleich.Host, nc.Text($"{O}/sperre.json"));
        Assert.True(nc.Dateien.ContainsKey($"{O}/daten.json")); // lokaler Plan hochgeladen, weil keiner da war
    }

    [Fact]
    public async Task Eigene_Sperre_nach_Absturz_wird_ohne_Frage_weiterbenutzt()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/sperre.json", Sperre("Büro", PlanAbgleich.Host, DateTime.UtcNow.AddMinutes(-5)));
        var f = new Fragen();
        Assert.Equal(AbgleichZustand.Bearbeiten, (await ab.StartenAsync(Plandaten.Neu(), false, f)).Zustand);
        Assert.Empty(f.Gefragt);
    }

    [Fact]
    public async Task Betrachter_sperrt_nichts()
    {
        var (nc, ab, _) = Aufbau(nurAnsehen: true);
        nc.Setzen($"{O}/daten.json", Remote);
        var e = await ab.StartenAsync(Plandaten.Neu(), false, new Fragen());
        Assert.Equal(AbgleichZustand.NurLesen, e.Zustand);
        Assert.NotNull(e.Plan);
        Assert.DoesNotContain(nc.Protokoll, p => p.StartsWith("PUT") || p.StartsWith("MKCOL"));
    }

    [Fact]
    public async Task Erster_Abgleich_kann_lokalen_Plan_hochladen_oder_abbrechen()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/daten.json", Remote);
        var lokal = Plandaten.Neu();
        lokal.Wurzel.Liste("employees").Add(new JsonObject { ["id"] = "l1", ["name"] = "Lokal" });
        var e = await ab.StartenAsync(lokal, true, new Fragen(erster: false));
        Assert.Null(e.Plan);
        Assert.Contains("Lokal", nc.Text($"{O}/daten.json"));

        await ab.SperreFreigebenAsync();
        var e2 = await ab.StartenAsync(lokal, true, new Fragen(erster: null));
        Assert.Equal(AbgleichZustand.Aus, e2.Zustand);
        Assert.False(nc.Dateien.ContainsKey($"{O}/sperre.json"));
    }

    [Fact]
    public async Task Neuer_PC_mit_leerem_Plan_laedt_ohne_Rueckfrage()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/daten.json", Remote);
        var e = await ab.StartenAsync(Plandaten.Neu(), true, new Fragen(erster: false));   // „hochladen“ würde fragen
        Assert.NotNull(e.Plan);
        Assert.Equal(Remote, nc.Text($"{O}/daten.json"));   // nichts überschrieben
    }

    [Fact]
    public async Task Verschobener_Ordner_wird_gefunden()
    {
        var (nc, ab, lokal) = Aufbau(ordner: "Dienstplan-Wachdienst");
        nc.Setzen($"{O}/daten.json", Remote);
        var e = await ab.StartenAsync(Plandaten.Neu(), false, new Fragen());
        Assert.Equal(O, e.GefundenerOrdner);
        Assert.Equal(O, lokal.Ordner);
        Assert.Equal(AbgleichZustand.Bearbeiten, e.Zustand);
        Assert.DoesNotContain("Dienstplan-Wachdienst", nc.Ordner);
    }

    [Fact]
    public async Task Falsches_Passwort_und_offline_werden_gemeldet()
    {
        var (nc, ab, _) = Aufbau();
        nc.Immer = System.Net.HttpStatusCode.Unauthorized;
        var e = await ab.StartenAsync(Plandaten.Neu(), false, new Fragen());
        Assert.Equal(AbgleichZustand.NurLesen, e.Zustand);
        Assert.Contains("Anmeldung abgelehnt", e.Fehler);
    }

    [Fact]
    public void Minuten_seit()
    {
        Assert.Equal(30, PlanAbgleich.MinutenSeit("2026-12-01T10:00:00Z", new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Utc)), 3);
        Assert.Equal(1_000_000, PlanAbgleich.MinutenSeit("kaputt"));
    }

    [Fact]
    public async Task Portal_Sperre_wird_kurz_abgewartet()
    {
        var (nc, ab, _) = Aufbau();
        nc.Setzen($"{O}/sperre.json", Sperre("Portal", PlanAbgleich.PortalHost, DateTime.UtcNow));
        var gets = 0;
        nc.VorAnfrage = (m, p) =>
        {
            if (m == "GET" && p.EndsWith("sperre.json") && ++gets == 3) nc.Dateien.Remove($"{O}/sperre.json");
        };
        var f = new Fragen();
        var e = await ab.StartenAsync(Plandaten.Neu(), false, f);
        Assert.Equal(AbgleichZustand.Bearbeiten, e.Zustand);
        Assert.Empty(f.Gefragt);
    }

    [Fact]
    public async Task Portal_Aenderungen_holen_anwenden_und_Ergebnis_ablegen()
    {
        var (nc, ab, _) = Aufbau();
        nc.Ordner.UnionWith([$"{O}/aenderungen"]);
        nc.Setzen($"{O}/aenderungen/b.json", """{"id":"b","zeit":"2026-12-01T10:00:00Z","monat":"2026-12","emp":"e1","tag":"2","alt":"","neu":"T1"}""");
        nc.Setzen($"{O}/aenderungen/a.json", """{"id":"a","zeit":"2026-12-01T09:00:00Z","monat":"2026-12","emp":"e1","tag":"1","alt":"","neu":"T1"}""");
        var liste = await ab.PortalAenderungenHolenAsync();
        Assert.Equal(["a.json", "b.json"], liste.Select(a => a.Datei));

        var plan = Plandaten.Neu();
        plan.Wurzel.Liste("employees").Add(new JsonObject { ["id"] = "e1", ["name"] = "E" });
        var erg = liste.Select(a =>
        {
            var (ok, text) = PlanAbgleich.PortalAenderungAnwenden(plan, a.Inhalt);
            return new PortalErgebnis(a.Datei, PlanAbgleich.ErgebnisId(a), ok, text);
        }).ToList();
        await ab.PortalErgebnisseAblegenAsync(erg);
        Assert.Equal("T1", plan.Eintrag("2026-12", "e1", 2));
        Assert.False(nc.Dateien.ContainsKey($"{O}/aenderungen/a.json"));
        Assert.True((bool)JsonNode.Parse(nc.Text($"{O}/aenderungen/ergebnis/a.json"))!["ok"]!);
    }
}
