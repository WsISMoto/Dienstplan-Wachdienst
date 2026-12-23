using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Tests;

/// <summary>Datenmodell des Plans.</summary>
public class DatenTests
{
    [Fact]
    public void Unbekannte_Felder_bleiben_erhalten()
    {
        var o = JsonNode.Parse("""
            {"employees":[{"id":"a","name":"A","neues_feld":{"x":[1,2]}}],"shifts":[{"code":"T1","start":"05:00","x":true}],
             "plans":{"2026-12":{"a":{"1":"T1"}}},"month_shifts":{},"absences":[],"group_rules":[]}
            """)!.AsObject();
        var plan = Plandaten.AusJson(o);
        var zurueck = JsonNode.Parse(Json.Bytes(plan.GemeinsamerTeil()))!;
        Assert.Equal(2, zurueck["employees"]![0]!["neues_feld"]!["x"]!.AsArray().Count);
        Assert.True((bool)zurueck["shifts"]![0]!["x"]!);
        Assert.Equal("T1", plan.Eintrag("2026-12", "a", 1));
        Assert.Empty(plan.Gruppenregeln); // leere Liste bleibt leer (nicht neu erzeugt)
    }

    [Fact]
    public void Umlaute_werden_lesbar_gespeichert()
    {
        var plan = Plandaten.Neu();
        var text = System.Text.Encoding.UTF8.GetString(Json.Bytes(plan.GemeinsamerTeil()));
        Assert.Contains("Frühdienst", text);
    }

    [Fact]
    public void Mitarbeiter_Felder_als_Text()
    {
        var plan = Plandaten.Neu();
        var o = new JsonObject { ["id"] = "x", ["name"] = "X", ["azubi"] = "1", ["no_license"] = "" };
        plan.Wurzel.Liste("employees").Add(o);
        var m = plan.MitarbeiterMitId("x")!;
        Assert.True(m.Azubi);
        Assert.False(m.OhneFuehrerschein);
        m.OhneFuehrerschein = true;
        m.Azubi = false;
        Assert.Equal(("1", ""), ((string)o["no_license"]!, (string)o["azubi"]!));
    }
}

public class AblageTests : IDisposable
{
    private readonly string _wurzel = Path.Combine(Path.GetTempPath(), $"dienstplan-ablage-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_wurzel)) Directory.Delete(_wurzel, true);
    }

    [Fact]
    public void Kaputte_Datei_wird_gesichert_und_nicht_ueberschrieben()
    {
        var ordner = Path.Combine(_wurzel, "Personal");
        Directory.CreateDirectory(ordner);
        File.WriteAllText(Path.Combine(ordner, "daten.json"), "{ kaputt");
        var g = new Ablage(ordner).Laden();
        Assert.NotNull(g.Hinweis);
        Assert.True(File.Exists(Path.Combine(ordner, "daten.json.defekt")));
        Assert.NotEmpty(g.Plan.Dienstarten);
    }

    [Fact]
    public void Erster_Start_hat_Standardwerte_und_Kennwoerter_bleiben_verschluesselt()
    {
        var ablage = new Ablage(Path.Combine(_wurzel, "Plan"));
        var g = ablage.Laden();
        Assert.False(g.Lokal.AbgleichAn);
        Assert.False(g.Lokal.ArbeitszeitTarif);
        Assert.Equal("Dienstplan-Wachdienst", g.Lokal.Ordner);
        Assert.Equal(8, g.Plan.Dienstarten.Count());
        Assert.Empty(g.Plan.Gruppenregeln);
        g.Lokal.NcPasswort = "geheim";
        ablage.Speichern(g.Plan, g.Lokal);
        Assert.Equal("geheim", new Ablage(Path.Combine(_wurzel, "Plan")).Laden().Lokal.NcPasswort);
        if (OperatingSystem.IsWindows()) Assert.DoesNotContain("geheim", File.ReadAllText(ablage.LokalDatei));
    }
}
