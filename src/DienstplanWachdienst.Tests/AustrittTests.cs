using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

/// <summary>Gekündigte Mitarbeiter (Feld „austritt“ = letzter Arbeitstag) werden danach nicht mehr eingeplant.</summary>
public class AustrittTests
{
    private static (Planlogik L, Plandaten D) Logik(params (string Eid, string Austritt)[] austritte)
    {
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Testdaten", "planlogik.json")))!;
        var d = Plandaten.AusJson(r["daten"]!.DeepClone().AsObject());
        foreach (var (eid, a) in austritte)
            d.Wurzel.Liste("employees").Objekte().First(e => e.Text("id") == eid)["austritt"] = a;
        var e = r["einstellungen"]!;
        return (new Planlogik(d, new Feiertage((string)e["land"]!, (string)e["frei"]!), Regeln.Ruhezeit((string)e["ruhe"]!)), d);
    }

    private static List<int> Tage(Planlogik L, string key, string eid) =>
        (L.MonatJson(key)?[eid] as JsonObject)?.Select(kv => int.Parse(kv.Key)).Order().ToList() ?? [];

    [Fact]
    public void Austritt_lesen()
    {
        var e = new JsonObject { ["name"] = "Max", ["austritt"] = "10.12.2026" };
        Assert.Equal(new DateOnly(2026, 12, 10), Planlogik.Austritt(e));
        Assert.False(Planlogik.Ausgeschieden(e, new DateOnly(2026, 12, 10)));
        Assert.True(Planlogik.Ausgeschieden(e, new DateOnly(2026, 12, 11)));
        Assert.True(Planlogik.ImMonat(e, 2026, 12));
        Assert.False(Planlogik.ImMonat(e, 2027, 1));
        Assert.Null(Planlogik.Austritt(new JsonObject { ["austritt"] = "" }));
        Assert.True(Planlogik.ImMonat(new JsonObject(), 2030, 1));
        Assert.Contains("10.12.2026", Planlogik.AustrittText(e));
    }

    [Fact]
    public void Formular_prueft_das_Datum()
    {
        var (_, d) = Logik();
        var werte = Stammdaten.Werte(null, Stammdaten.MitarbeiterFelder);
        werte["name"] = "Neu";
        werte["austritt"] = "31.12.";
        Assert.Contains("TT.MM.JJJJ", Stammdaten.MitarbeiterFehler(d, werte));
        werte["austritt"] = "31.12.2026";
        Assert.Null(Stammdaten.MitarbeiterFehler(d, werte));
    }

    [Fact]
    public void Automatik_Vorlage_und_freie_Tage_enden_mit_dem_Austritt()
    {
        var (L, _) = Logik(("e02", "10.12.2026"));
        var e = L.RhythmenAnwenden(2026, 12, new HashSet<string> { "e02" }, ueberschreiben: true);
        Assert.Contains(e.Bericht, z => z.Contains("nach dem Austritt (10.12.2026)"));
        // nur noch alte Einträge nach dem 10. (Überschreiben setzt nichts Neues)
        var vorher = Logik().L;
        var neuNach10 = Tage(L, "2026-12", "e02").Where(t => t > 10)
            .Where(t => L.CodeAm("e02", new DateOnly(2026, 12, t)) != vorher.CodeAm("e02", new DateOnly(2026, 12, t))).ToList();
        Assert.Empty(neuNach10);

        var (L2, _) = Logik(("e02", "10.01.2027"));
        L2.VorlageUebernehmen(2027, 1, ueberschreiben: true);
        Assert.DoesNotContain(Tage(L2, "2027-01", "e02"), t => t > 10);
        L2.FreieTageEintragen(2027, 1, new HashSet<string> { "e02" });
        Assert.DoesNotContain(Tage(L2, "2027-01", "e02"), t => t > 10);
    }

    [Fact]
    public void Assistent_und_Einspringer_planen_Ausgeschiedene_nicht_ein()
    {
        var (L, _) = Logik(("e10", "05.12.2026"));
        var r = L.Assistent(2026, 12, new HashSet<string> { "e10" }, sekunden: 60);
        Assert.True(r.Ok);
        Assert.DoesNotContain(r.Vorschlaege, v => v.Eid == "e10" && v.Tag > 5);
        Assert.DoesNotContain(L.Einspringer(new DateOnly(2026, 12, 20), "T1"), x => x.Mitarbeiter.Text("id") == "e10");
        Assert.Contains(L.Einspringer(new DateOnly(2026, 12, 3), "T1"), x => x.Mitarbeiter.Text("id") == "e10");
    }
}
