using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

/// <summary>Mehrere Dienste an einem Tag: „XA+XB“ = erst XA, danach XB.</summary>
public class MehrereDiensteTests
{
    private static Planlogik Logik(params (int Tag, string Eintrag)[] tage)
    {
        var d = Plandaten.Neu();
        foreach (var (c, a, b) in new[] { ("XA", "06:00", "14:00"), ("XB", "15:00", "19:00"), ("XN", "22:00", "06:00") })
            d.Wurzel.Liste("shifts").Add(new JsonObject { ["code"] = c, ["name"] = c, ["start"] = a, ["end"] = b });
        d.Wurzel.Liste("employees").Add(new JsonObject { ["id"] = "e1", ["name"] = "Eins" });
        foreach (var (t, e) in tage) d.Setzen("2026-12", "e1", t, e);
        return new Planlogik(d);
    }

    [Fact]
    public void Teile_und_Verbinden()
    {
        Assert.Equal(["XA", "XB"], Planlogik.Teile("XA+XB"));
        Assert.Empty(Planlogik.Teile(""));
        Assert.Equal("XA+XB", Planlogik.Verbinden(["XA", "", "XB"]));
        Assert.True(Planlogik.Enthaelt("XA+XB", "XB"));
        Assert.False(Planlogik.Enthaelt("XA+XB", "X"));
    }

    [Fact]
    public void Stunden_und_Besetzung_zaehlen_beide_Dienste()
    {
        var L = Logik((7, "XA+XB"));
        Assert.Equal(12, L.MonatsStunden("e1", 2026, 12));   // 8 + 4
        var cov = L.Besetzung(2026, 12);
        Assert.Equal(1, cov["XA"][6]);
        Assert.Equal(1, cov["XB"][6]);
        Assert.Equal(["XA", "XB"], L.ImDienst(new DateOnly(2026, 12, 7)).Heute.Select(h => h.Code));
    }

    [Fact]
    public void Ruhezeit_nimmt_den_letzten_Dienst_des_Vortags()
    {
        Assert.Empty(Logik((7, "XA+XB"), (8, "XA")).Ruheverstoesse(2026, 12));   // 19:00 → 06:00 = 11 Std.
        var v = Assert.Single(Logik((7, "XA+XN"), (8, "XB")).Ruheverstoesse(2026, 12));   // XN bis 06:00 → XB 15:00 = 9 Std.
        Assert.Equal(("XN", "XB"), (v.C1, v.C2));
    }

    [Fact]
    public void Umbenennen_und_Verwendung_sehen_beide_Dienste()
    {
        var d = Logik((7, "XA+XB")).Daten;
        Assert.True(Stammdaten.DienstartVerwendet(d, "XB"));
        var s = d.Wurzel.Liste("shifts").Objekte().First(x => x.Text("code") == "XB");
        Stammdaten.DienstartAendern(d, s, new Dictionary<string, string> { ["code"] = "XC", ["name"] = "XC" });
        Assert.Equal("XA+XC", d.Eintrag("2026-12", "e1", 7));
    }

    [Fact]
    public void Kuerzel_darf_kein_Plus_enthalten()
    {
        var r = new Dictionary<string, string> { ["code"] = "A+B", ["name"] = "x" };
        Assert.Contains("+", Stammdaten.DienstartFehler(Plandaten.Neu(), r));
    }
}
