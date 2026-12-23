using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

/// <summary>Stundenlohn: Urlaub/Krank zählt je Arbeitstag der 5-/6-Tage-Woche die Stunden der 3 Vormonate ÷ 78.</summary>
public class StundenlohnTests
{
    private static Planlogik Logik(string woche)
    {
        var d = Plandaten.Neu();
        d.Wurzel.Liste("shifts").Add(new JsonObject { ["code"] = "T", ["name"] = "Tag", ["start"] = "07:00", ["end"] = "15:00" });
        foreach (var s in d.Wurzel.Liste("shifts").Objekte().Where(s => s.Text("code") is "U" or "k")) s["std"] = "8";
        foreach (var id in new[] { "e1", "e2" })
            d.Wurzel.Liste("employees").Add(new JsonObject { ["id"] = id, ["name"] = id, ["stundenlohn"] = id == "e1" ? woche : "" });
        void Setzen(string monat, string code, params int[] tage)
        {
            foreach (var id in new[] { "e1", "e2" })
            {
                var m = d.Plaene.Unterobjekt(monat).Unterobjekt(id);
                foreach (var t in tage) m[t.ToString()] = code;
            }
        }
        Setzen("2026-09", "T", [.. Enumerable.Range(1, 20)]);   // 160 Std.
        Setzen("2026-10", "T", [.. Enumerable.Range(1, 20)]);   // 160 Std.
        Setzen("2026-11", "T", [.. Enumerable.Range(1, 10)]);   // 80 Std.
        Setzen("2026-11", "U", 15, 16);                         // So 15.11. zählt nicht, Mo 16.11. = Tagessatz November
        Setzen("2026-12", "k", 5, 7, 25);                       // Sa 05.12., Mo 07.12., Fr 25.12. (Feiertag)
        return new Planlogik(d, new Feiertage("Nordrhein-Westfalen"));
    }

    private static JsonObject Emp(Planlogik L, string id) => L.Daten.Wurzel.Liste("employees").Objekte().First(e => e.Text("id") == id);

    [Fact]
    public void Tagessatz_aus_den_drei_Vormonaten_durch_78()
    {
        var L = Logik("6");
        var e1 = Emp(L, "e1");
        Assert.Equal(4.10, L.Tagessatz(e1, 2026, 11));   // (0 + 160 + 160) / 78 = 4,1026
        Assert.Equal(84.10, L.LohnStunden(e1, 2026, 11), 6);   // 80 + Mo 16.11.; So 15.11. zählt nicht
        Assert.Equal(5.18, L.Tagessatz(e1, 2026, 12));   // (160 + 160 + 84,10) / 78 = 5,1808
        Assert.Equal(2 * 5.18, L.LohnStunden(e1, 2026, 12), 6);   // Sa + Mo bei 6-Tage-Woche, Feiertag 25.12. nicht
    }

    [Fact]
    public void Fuenf_Tage_Woche_zaehlt_keinen_Samstag()
    {
        var L = Logik("5");
        Assert.Equal(5.18, L.LohnStunden(Emp(L, "e1"), 2026, 12), 6);   // nur Mo 07.12.
    }

    [Fact]
    public void Ohne_Stundenlohn_bleibt_der_Stundenansatz()
    {
        var L = Logik("6");
        var e2 = Emp(L, "e2");
        Assert.Equal(L.MonatsStunden("e2", 2026, 12), L.LohnStunden(e2, 2026, 12));
        Assert.Equal(24, L.LohnStunden(e2, 2026, 12));
    }

    [Fact]
    public void Anzeige_in_Stunden_und_Minuten()
    {
        Assert.Equal("7:15", Planlogik.HMin(7.25));
        Assert.Equal("5:11", Planlogik.HMin(5.18));
        Assert.Equal("7,25 Std. (7:15)", Planlogik.TagessatzText(7.25));
    }

    [Fact]
    public void Formular_nimmt_nur_5_oder_6()
    {
        var L = Logik("6");
        var werte = Stammdaten.Werte(null, Stammdaten.MitarbeiterFelder);
        werte["name"] = "Neu";
        werte["stundenlohn"] = "4";
        Assert.Contains("5 oder 6", Stammdaten.MitarbeiterFehler(L.Daten, werte));
        werte["stundenlohn"] = "6";
        Assert.Null(Stammdaten.MitarbeiterFehler(L.Daten, werte));
    }
}
