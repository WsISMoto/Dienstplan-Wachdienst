using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

public class ArbeitszeitTests
{
    private static Plandaten Plan() => Plandaten.AusJson(JsonNode.Parse("""
        {"employees":[{"id":"e1","name":"A"},{"id":"chef","name":"C","no_rest":true}],
         "shifts":[{"code":"N2","name":"Nacht","start":"23:00","end":"08:30"},{"code":"T9","name":"Tag","start":"08:00","end":"17:30"},
                   {"code":"T1","name":"kurz","start":"05:00","end":"13:00"},{"code":"L5","name":"lang","start":"15:00","end":"07:00"},
                   {"code":"W1","name":"früh","start":"06:00","end":"08:00"},
                   {"code":"f","name":"Frei"},{"code":"U","name":"Urlaub"},{"code":"k","name":"Krank"}],
         "plans":{},"month_shifts":{},"absences":[],"group_rules":[]}
        """)!.AsObject());

    private static Arbeitszeit Az(Plandaten p, bool tarif = false) =>
        new(new Planlogik(p, new Feiertage("Schleswig-Holstein", "24.12., 31.12.")), tarif);

    private static DateOnly T(int m, int d, int y = 2027) => new(y, m, d);

    private static void Fuellen(Plandaten p, int m, string code, IEnumerable<int> tage, int y = 2027, string eid = "e1")
    {
        foreach (var d in tage) p.Setzen(Plandaten.MonatsSchluessel(y, m), eid, d, code);
    }

    // Januar 2027: 31 Tage, 5 Sonntage, Neujahr → 25 Werktage = 200 Stunden; N2 = 9,5 Stunden
    [Fact]
    public void Nachtdienst_21_im_Januar_passen_der_22_nicht()
    {
        var p = Plan();
        Fuellen(p, 1, "N2", Enumerable.Range(1, 20));
        Assert.Null(Az(p).Pruefen("e1", T(1, 21), "N2"));
        Fuellen(p, 1, "N2", [21]);
        Assert.Empty(Az(p).Probleme(2027, 1));
        var x = Az(p).Pruefen("e1", T(1, 22), "N2")!;
        Assert.Equal((209.0, 200.0, false), (x.Stunden, x.Erlaubt, x.Tag));
        Assert.Equal((T(1, 1), T(1, 31)), (x.Von, x.Bis));
    }

    [Fact]
    public void Nur_mehr_Stunden_werden_gemeldet()
    {
        var p = Plan();
        Fuellen(p, 1, "N2", Enumerable.Range(1, 26));
        var az = Az(p);
        Assert.Single(az.Probleme(2027, 1));
        foreach (var c in new[] { "", "f", "k", "U", "T1", "N2" }) Assert.Null(az.Pruefen("e1", T(1, 5), c));
        Assert.NotNull(az.Pruefen("e1", T(1, 28), "W1"));
    }

    [Fact]
    public void Urlaub_und_Krank_sind_kein_Ausgleich()
    {
        var p = Plan();
        Fuellen(p, 1, "U", Enumerable.Range(18, 6));   // Mo–Sa: 6 Werktage weniger → 152 Stunden
        Fuellen(p, 1, "N2", Enumerable.Range(1, 15));
        Assert.Null(Az(p).Pruefen("e1", T(1, 16), "N2"));   // 16 × 9,5 = 152
        Fuellen(p, 1, "N2", [16]);
        Assert.Equal(152, Az(p).Pruefen("e1", T(1, 17), "N2")!.Erlaubt);
    }

    [Fact]
    public void Tagdienst_gleicht_ueber_6_Monate_aus_Tarif_ueber_12()
    {
        var p = Plan();
        // Februar–April wenig, dann ein voller Monat: im Mai allein zu viel, über den Zeitraum in Ordnung
        foreach (var m in new[] { 2, 3, 4 }) Fuellen(p, m, "T9", Enumerable.Range(1, 15));
        Fuellen(p, 5, "T9", Enumerable.Range(1, 26));
        Assert.Empty(Az(p).Probleme(2027, 5));
        // Januar sehr wenig, danach 7 Monate knapp darüber: 6 Monate reichen nicht mehr, 12 schon
        p = Plan();
        Fuellen(p, 1, "T1", [2]);
        foreach (var m in new[] { 2, 3, 4, 5, 6, 7 }) Fuellen(p, m, "T9", Enumerable.Range(1, 22));
        Assert.NotEmpty(Az(p).Probleme(2027, 7));
        Assert.Empty(Az(p, tarif: true).Probleme(2027, 7));
    }

    [Fact]
    public void Vor_dem_ersten_Dienst_zaehlt_nichts_als_Ausgleich()
    {
        var p = Plan();
        Fuellen(p, 11, "T9", [30], 2026);
        Fuellen(p, 12, "T9", Enumerable.Range(1, 22), 2026);   // 30.11.–31.12.: 26 Werktage = 208 Stunden, 23 × 9,5 = 218,5
        var x = Assert.Single(Az(p).Probleme(2026, 12));
        Assert.Equal((T(11, 30, 2026), 208.0), (x.Von, x.Erlaubt));
    }

    [Fact]
    public void Nachtrag_prueft_auch_schon_geplante_Folgemonate()
    {
        var p = Plan();
        Fuellen(p, 1, "T9", Enumerable.Range(1, 21));
        Fuellen(p, 2, "T9", Enumerable.Range(1, 21));   // Jan + Feb: 25 + 24 Werktage = 392 Stunden, 42 × 9,5 = 399
        p.Setzen("2027-01", "e1", 21, "");
        Assert.Equal(T(2, 28), Az(p).Pruefen("e1", T(1, 21), "T9")!.Bis);   // Januar allein (199,5) ginge
    }

    [Fact]
    public void Monatsgrenze_eines_spaeteren_Monats_betrifft_fruehere_Tage_nicht()
    {
        var p = Plan();
        Fuellen(p, 2, "N2", Enumerable.Range(1, 26));   // Februar allein zu viel (z. B. trotzdem eingetragen), Januar leer
        Assert.NotEmpty(Az(p).Probleme(2027, 2));
        Assert.Null(Az(p).Pruefen("e1", T(1, 5), "N2"));
    }

    [Fact]
    public void Durchsetzen_nimmt_nur_die_letzten_Dienste_zurueck()
    {
        var p = Plan();
        Fuellen(p, 1, "f", [31]);
        var vorher = p.Plaene["2027-01"]!.DeepClone().AsObject();
        Fuellen(p, 1, "N2", Enumerable.Range(1, 24));
        Fuellen(p, 1, "L5", Enumerable.Range(1, 5), eid: "chef");
        var weg = Az(p).Durchsetzen(vorher, 2027, 1);
        Assert.Equal([22, 23, 24], weg.Select(w => w.Datum.Day));
        Assert.Equal(("N2", "", "f", "L5"), (p.Eintrag("2027-01", "e1", 21), p.Eintrag("2027-01", "e1", 22), p.Eintrag("2027-01", "e1", 31), p.Eintrag("2027-01", "chef", 5)));
        Assert.Empty(Az(p).Probleme(2027, 1));
    }

    [Fact]
    public void Ueber_10_Stunden_am_Tag_wird_gemeldet()
    {
        var az = Az(Plan());
        Assert.True(az.Pruefen("e1", T(1, 4), "L5")!.Tag);
        Assert.True(az.Pruefen("e1", T(1, 4), "T9+W1")!.Tag);
        Assert.Null(az.Pruefen("e1", T(1, 4), "T1+W1"));   // genau 10
        Assert.Null(az.Pruefen("chef", T(1, 4), "L5"));    // ohne Prüfung
    }

    [Fact]
    public void Trotzdem_eintragen_vermerkt_und_fragt_nicht_noch_einmal()
    {
        var p = Plan();
        var vorher = new JsonObject();
        Fuellen(p, 1, "N2", Enumerable.Range(1, 22));
        Fuellen(p, 2, "L5", [1]);
        var ueber = Az(p).Durchsetzen(vorher, 2027, 1);
        Assert.Equal([22], ueber.Select(u => u.Datum.Day));
        Arbeitszeit.TrotzdemEintragen(p, ueber, "Büro");
        Arbeitszeit.TrotzdemEintragen(p, Az(p).Durchsetzen(new JsonObject(), 2027, 2), "Büro");   // über 10 Stunden geht ebenso
        Assert.Equal(("N2", "L5"), (p.Eintrag("2027-01", "e1", 22), p.Eintrag("2027-02", "e1", 1)));

        p = Plandaten.AusJson(JsonNode.Parse(p.GemeinsamerTeil().ToJsonString())!.AsObject());   // geht mit in den gemeinsamen Plan
        Assert.Equal(["2027-01-22", "2027-02-01"], p.Vermerke.Select(v => v.Datum));
        var v = p.Vermerk("e1", T(1, 22), "N2")!;
        Assert.Equal("Büro", v.Von);
        Assert.Contains("Std. je Werktag", v.Grund);
        Assert.Empty(Az(p).Durchsetzen(vorher, 2027, 1));
        Assert.NotEmpty(Az(p).Probleme(2027, 1));   // bleibt als Überschreitung sichtbar
        Assert.NotNull(Az(p).Pruefen("e1", T(1, 23), "N2"));   // gilt nur für diesen Tag

        p.Setzen("2027-01", "e1", 22, "T1");
        p.VermerkeAufraeumen();
        Assert.Equal(["2027-02-01"], p.Vermerke.Select(x => x.Datum));
    }

    [Fact]
    public void Urlaub_wird_erkannt()
    {
        var p = Plan();
        new Planlogik(p, new Feiertage("Bayern", "")).AbwesenheitEintragen("e1", "U", T(1, 11), T(1, 12));
        Assert.True(Planlogik.UrlaubGesperrt(p, "e1", T(1, 12), "U"));
        Assert.False(Planlogik.UrlaubGesperrt(p, "e1", T(1, 13), "U"));   // nur im Plan, keine Abwesenheit
        Assert.False(Planlogik.UrlaubGesperrt(p, "e1", T(1, 12), "N2"));
    }

    [Fact]
    public void Zustimmung_aus_dem_Portal_gilt_fuer_den_Schnitt_aber_nie_ueber_10_Stunden_am_Tag()
    {
        var p = Plan();
        Fuellen(p, 1, "N2", Enumerable.Range(1, 21));
        Arbeitszeit Mit(string code, string antwort) => new(new Planlogik(p, new Feiertage("Schleswig-Holstein", "24.12., 31.12.")), false,
            [new Core.Abgleich.ArbeitszeitZustimmung("a", "e1", T(1, 22), code, antwort)]);
        Assert.Null(Mit("N2", "ja").Pruefen("e1", T(1, 22), "N2"));
        Assert.NotNull(Mit("N2", "nein").Pruefen("e1", T(1, 22), "N2"));
        Assert.NotNull(Mit("N2", "ja").Pruefen("e1", T(1, 23), "N2"));
        Assert.True(Mit("L5", "ja").Pruefen("e1", T(1, 22), "L5")!.Tag);
    }
}
