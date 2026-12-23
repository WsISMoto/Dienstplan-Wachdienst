using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;
using Xunit;

namespace DienstplanWachdienst.Tests;

/// <summary>Anlegen/Prüfen/Ändern von Mitarbeitern, Dienstarten, Gruppenregeln und Monatszeiten (Seiten der Oberfläche).</summary>
public class StammdatenTests
{
    /// <summary>Standard-Dienstarten und dazu N2 sowie W1 in der Gruppe V.</summary>
    private static Plandaten Neu()
    {
        var d = Plandaten.Neu();
        foreach (var (code, start, ende, gruppe) in new[] { ("N2", "23:00", "07:00", ""), ("W1", "07:00", "15:00", "V") })
            Stammdaten.DienstartAnlegen(d, Stammdaten.DienstartFelder.ToDictionary(f => f.Schluessel,
                f => f.Schluessel switch { "code" => code, "name" => code, "start" => start, "end" => ende, "gruppe" => gruppe, "color" => "#FFFFFF", _ => "" }));
        return d;
    }

    private static Dictionary<string, string> R(params (string K, string V)[] w) => w.ToDictionary(x => x.K, x => x.V);

    private static Dictionary<string, string> Mitarbeiter(params (string K, string V)[] w)
    {
        var r = Stammdaten.MitarbeiterFelder.ToDictionary(f => f.Schluessel, _ => "");
        foreach (var (k, v) in w) r[k] = v;
        return r;
    }

    [Fact]
    public void Mitarbeiter_pruefen()
    {
        var d = Neu();
        Assert.Equal("Name fehlt.", Stammdaten.MitarbeiterFehler(d, Mitarbeiter()));
        Assert.StartsWith("Min-/Max-Stunden:", Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("min_std", "x"))));
        Assert.Equal("Die Mindeststunden dürfen nicht über den Höchststunden liegen.",
            Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("min_std", "100"), ("max_std", "50"))));
        Assert.Equal("Unbekannte Kürzel bei „Erlaubte Dienstarten“: ZZ",
            Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("allowed", "N1, ZZ"))));
        Assert.Equal("Wunschdienste müssen auch bei „Erlaubte Dienstarten“ stehen: N2",
            Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("allowed", "N1"), ("prefer", "N2"))));
        Assert.Equal("„Rhythmus ab“ bitte als TT.MM.JJJJ eingeben.",
            Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("rhythm", "4A,2f"))));
        Assert.StartsWith("Der Rhythmus enthält Arbeitstage ohne feste Schicht",
            Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("rhythm", "4 Tage Arbeit, 2 Tage frei"), ("rhythm_start", "01.01.2026"))));
        Assert.Null(Stammdaten.MitarbeiterFehler(d, Mitarbeiter(("name", "A"), ("allowed", "N1,N2"), ("prefer", "N1"),
            ("rhythm", "4 Tage Arbeit, 2 Tage frei"), ("rhythm_start", "01.01.2026"))));
    }

    [Fact]
    public void Mitarbeiter_anlegen_verschieben_loeschen()
    {
        var d = Neu();
        var a = Stammdaten.MitarbeiterAnlegen(d, Mitarbeiter(("name", "A")));
        var b = Stammdaten.MitarbeiterAnlegen(d, Mitarbeiter(("name", "B")));
        Assert.Equal(8, a.Length);
        Assert.True(Stammdaten.MitarbeiterVerschieben(d, b, -1));
        Assert.Equal(["B", "A"], d.Mitarbeiter.Select(m => m.Name));
        Assert.False(Stammdaten.MitarbeiterVerschieben(d, b, -1));
        d.Setzen("2026-12", a, 3, "N1");
        new Planlogik(d).AbwesenheitEintragen(a, "U", new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11));
        Stammdaten.MitarbeiterLoeschen(d, a);
        Assert.Equal(["B"], d.Mitarbeiter.Select(m => m.Name));
        Assert.False(((JsonObject)d.Plaene["2026-12"]!).ContainsKey(a));
        Assert.Empty(d.Abwesenheiten);
    }

    [Fact]
    public void Dienstart_pruefen_und_umbenennen()
    {
        var d = Neu();
        var felder = Stammdaten.DienstartFelder.ToDictionary(f => f.Schluessel, _ => "");
        Assert.Equal("Kürzel fehlt oder enthält Komma/Leerzeichen.", Stammdaten.DienstartFehler(d, felder));
        felder["code"] = "N1";
        Assert.Equal("Dieses Kürzel gibt es schon.", Stammdaten.DienstartFehler(d, felder));
        Assert.Null(Stammdaten.DienstartFehler(d, felder, alterCode: "N1"));
        felder["code"] = "X";
        felder["start"] = "25:00";
        Assert.Equal("Zeit bitte als HH:MM eingeben.", Stammdaten.DienstartFehler(d, felder));
        felder["start"] = "08:00";
        felder["abdeckung"] = "QQ";
        Assert.Equal("„Abgedeckt durch“: unbekannte Dienstart QQ", Stammdaten.DienstartFehler(d, felder));
        felder["abdeckung"] = "";
        felder["color"] = "rot";
        Assert.Equal("Farbe bitte als #RRGGBB eingeben.", Stammdaten.DienstartFehler(d, felder));

        // Umbenennen: Plan, Rhythmus (Schreibweise bleibt), erlaubte Dienste, Abdeckung, Monatszeiten
        var id = Stammdaten.MitarbeiterAnlegen(d, Mitarbeiter(("name", "A"), ("rhythm", "N2,N2,f, 4 Tage Arbeit"), ("allowed", "N1,N2")));
        d.Setzen("2026-12", id, 1, "N2");
        Stammdaten.MonatszeitenSetzen(d, "2026-12", new Dictionary<string, (string, string)> { ["N2"] = ("22:00", "07:00") });
        var n2 = d.Wurzel.Liste("shifts").Objekte().First(s => s.Text("code") == "N2");
        d.Wurzel.Liste("shifts").Objekte().First(s => s.Text("code") == "W1")["abdeckung"] = "N2";
        Assert.True(Stammdaten.DienstartVerwendet(d, "N2"));
        var r = Stammdaten.Werte(n2, Stammdaten.DienstartFelder);
        r["code"] = "NX";
        Stammdaten.DienstartAendern(d, n2, r);
        Assert.Equal("NX", d.Eintrag("2026-12", id, 1));
        var emp = d.MitarbeiterMitId(id)!;
        Assert.Equal("NX,NX,f, 4 Tage Arbeit", emp.Rhythmus);
        Assert.Equal("N1,NX", emp.Erlaubt);
        Assert.Equal("NX", d.DienstartMitCode("W1")!.Abdeckung);
        Assert.True(((JsonObject)((JsonObject)d.Wurzel["month_shifts"]!)["2026-12"]!).ContainsKey("NX"));
        Assert.False(Stammdaten.DienstartVerwendet(d, "N2"));
    }

    [Fact]
    public void Gruppenregel_und_Monatszeiten()
    {
        var d = Neu();
        Assert.StartsWith("Diese Gruppe gibt es nicht.", Stammdaten.RegelFehler(d, R(("gruppe", "Q"), ("soll", "1"), ("tage", ""))));
        Assert.Equal("„Mindestens“ bitte als ganze Zahl ab 1 eingeben.", Stammdaten.RegelFehler(d, R(("gruppe", "V"), ("soll", "0"), ("tage", ""))));
        Assert.Null(Stammdaten.RegelFehler(d, R(("gruppe", "V"), ("soll", "2"), ("tage", "Mo-Fr"))));

        Assert.Equal("N1: Zeit bitte als HH:MM eingeben.",
            Stammdaten.MonatszeitenSetzen(d, "2026-12", new Dictionary<string, (string, string)> { ["N1"] = ("x", "06:00") }));
        // alles wie Vorlage → Eintrag des Monats entfällt
        Assert.Null(Stammdaten.MonatszeitenSetzen(d, "2026-12", new Dictionary<string, (string, string)> { ["N1"] = ("21:00", "06:00") }));
        Assert.NotNull(((JsonObject)d.Wurzel["month_shifts"]!)["2026-12"]);
        Assert.Null(Stammdaten.MonatszeitenSetzen(d, "2026-12", new Dictionary<string, (string, string)> { ["N1"] = ("22:00", "06:00") }));
        Assert.False(((JsonObject)d.Wurzel["month_shifts"]!).ContainsKey("2026-12"));
    }
}
