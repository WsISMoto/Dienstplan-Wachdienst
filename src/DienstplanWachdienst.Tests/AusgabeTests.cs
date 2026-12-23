using System.Text.Json.Nodes;
using PdfSharp.Pdf.IO;
using DienstplanWachdienst.Core.Ausgabe;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Tests;

/// <summary>PDFs, Mailtext und Import. Mit PDF_AUSGABE=&lt;ordner&gt; werden die Test-PDFs zum Ansehen abgelegt.</summary>
public class AusgabeTests
{
    private static Planlogik Logik()
    {
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Testdaten", "planlogik.json")))!.AsObject();
        var e = r["einstellungen"]!;
        return new Planlogik(Plandaten.AusJson(r["daten"]!.AsObject()), new Feiertage((string)e["land"]!, (string)e["frei"]!),
            Regeln.Ruhezeit((string)e["ruhe"]!));
    }

    private static int Seiten(byte[] pdf)
    {
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        using var ms = new MemoryStream(pdf);
        return PdfReader.Open(ms, PdfDocumentOpenMode.Import).PageCount;
    }

    private static void Ablegen(string name, byte[] pdf)
    {
        if (Environment.GetEnvironmentVariable("PDF_AUSGABE") is { Length: > 0 } ordner)
        {
            Directory.CreateDirectory(ordner);
            File.WriteAllBytes(Path.Combine(ordner, name), pdf);
        }
    }

    [Fact]
    public void Plan_PDFs_werden_erzeugt()
    {
        var L = Logik();
        var leute = L.Daten.Wurzel.Liste("employees").Objekte().ToList();
        foreach (var emp in leute.Take(3))
        {
            var pdf = PlanPdf.Mitarbeiter(L, emp, 2026, 12, "Muster Sicherheit GmbH", new DateOnly(2026, 12, 2));
            Assert.Equal(1, Seiten(pdf));
            Ablegen(PlanPdf.MitarbeiterDatei(2026, 12, emp), pdf);
        }
        var gesamt = PlanPdf.Gesamt(L, 2026, 12);
        Assert.InRange(Seiten(gesamt), 1, 2);   // Legende kann auf Seite 2 rutschen
        Ablegen(PlanPdf.GesamtDatei(2026, 12), gesamt);
        // leerer Monat geht auch
        Assert.InRange(Seiten(PlanPdf.Gesamt(L, 2030, 2)), 1, 2);
        Assert.Equal("Dienstplan_2026-12_Gina_Spaet.pdf", PlanPdf.MitarbeiterDatei(2026, 12, leute.First(e => e.Text("name") == "Gina Spät")));
    }

    // ----------------------------------------------------------------- Mail
    [Fact]
    public void Mail_wird_zusammengebaut()
    {
        var l = new LokaleDaten();
        l.SmtpBenutzer = "versand@example.org";
        var msg = Mailversand.Nachricht(l, "anna@example.org", "Anna", 2026, 12, "%PDF-1"u8.ToArray(), "Dienstplan_2026-12_Anna.pdf");
        Assert.Equal("versand@example.org", msg.From.Mailboxes.Single().Address);
        Assert.Equal("Dienstplan Dezember 2026", msg.Subject);
        Assert.StartsWith("Hallo Anna,\n\nanbei dein Dienstplan für Dezember 2026.", msg.TextBody!.Replace("\r\n", "\n"));
        Assert.Equal("Dienstplan_2026-12_Anna.pdf", msg.Attachments.Single().ContentDisposition!.FileName);
        l.Absender = "Plan <plan@example.org>";
        var chef = Mailversand.Nachricht(l, "chef@example.org", "Leitung", 2027, 3, [1], "G.pdf", Mailversand.ChefBetreff, Mailversand.ChefText);
        Assert.Equal("plan@example.org", chef.From.Mailboxes.Single().Address);
        Assert.Equal("Gesamtdienstplan März 2027", chef.Subject);
        Assert.Equal(465, Mailversand.Port(l));
        l.SmtpSicherheit = "STARTTLS";
        l.SmtpPort = "";
        Assert.Equal(587, Mailversand.Port(l));
        Assert.Equal(MailKit.Security.SecureSocketOptions.None, Mailversand.Sicherheit("keine"));
    }

    // ----------------------------------------------------------------- Import
    private static JsonArray Liste(IEnumerable<string> werte) => new(werte.Select(x => (JsonNode)x!).ToArray());

    [Theory]
    [InlineData("ods")]
    [InlineData("xlsx")]
    public void Import(string art)
    {
        var ordner = Path.Combine(AppContext.BaseDirectory, "Testdaten");
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(ordner, "import.json")))!.AsObject();
        var erw = r["dateien"]![art]!;
        var zeilen = TabellenImport.Lesen(Path.Combine(ordner, $"import_beispiel.{art}"));
        Assert.Equal(erw["zeilen"]!.ToJsonString(), new JsonArray(zeilen.Select(z => (JsonNode)Liste(z)).ToArray()).ToJsonString());

        var bloecke = TabellenImport.BloeckeFinden(zeilen);
        var eb = erw["bloecke"]!.AsArray();
        Assert.Equal(eb.Count, bloecke.Count);
        for (var i = 0; i < eb.Count; i++)
        {
            var e = eb[i]!;
            var b = bloecke[i];
            Assert.Equal(e["block"]!.ToJsonString(), $"[{b.Start},{b.Ende},{b.Monat},{b.Jahr}]");
            var blk = TabellenImport.BlockLesen(zeilen, b);
            var p = e["parsed"]!;
            var leute = new JsonArray(blk.Mitarbeiter.Select(m => (JsonNode)new JsonArray(m.Name,
                new JsonObject(m.Tage.Select(t => KeyValuePair.Create(t.Key.ToString(), (JsonNode?)t.Value))))).ToArray());
            Assert.Equal(p["employees"]!.ToJsonString(), leute.ToJsonString());
            var leg = new JsonObject(blk.Legende.Select(l => KeyValuePair.Create(l.Key,
                (JsonNode?)new JsonObject { ["name"] = l.Value.Name, ["start"] = l.Value.Start, ["end"] = l.Value.Ende })));
            Assert.Equal(p["legend"]!.ToJsonString(), leg.ToJsonString());

            var daten = Plandaten.AusJson(r["daten"]!.DeepClone().AsObject());
            var gewaehlt = e["gewaehlt"]!.AsArray().Select(x => (string)x!).ToHashSet();
            var st = TabellenImport.Uebernehmen(daten, blk, gewaehlt);
            var es = e["stats"]!;
            Assert.Equal((int)es["emp_new"]!, st.NeueMitarbeiter);
            Assert.Equal((int)es["cells"]!, st.Eintraege);
            Assert.Equal(es["shift_new"]!.ToJsonString(), Liste(st.NeueDienstarten).ToJsonString());
            Assert.Equal(es["month_override"]!.ToJsonString(), Liste(st.Monatszeiten).ToJsonString());

            // Ergebnis vergleichen – neue Mitarbeiter haben zufällige IDs, daher Pläne nach Namen
            var danach = e["danach"]!.AsObject();
            static JsonObject NachNamen(JsonObject d)
            {
                var namen = d["employees"]!.AsArray().ToDictionary(x => (string)x!["id"]!, x => (string)x!["name"]!);
                var aus = new JsonObject();
                foreach (var (k, monat) in d["plans"]!.AsObject())
                    aus[k] = new JsonObject(monat!.AsObject().Select(kv => KeyValuePair.Create(namen[kv.Key], kv.Value?.DeepClone())));
                return aus;
            }
            Assert.Equal(NachNamen(danach).ToJsonString(), NachNamen(daten.Wurzel).ToJsonString());
            Assert.Equal(danach["shifts"]!.ToJsonString(), daten.Wurzel["shifts"]!.ToJsonString());
            Assert.Equal(danach["month_shifts"]?.ToJsonString(), daten.Wurzel["month_shifts"]?.ToJsonString());
            Assert.Equal(danach["employees"]!.AsArray().Select(x => (string)x!["name"]!), daten.Wurzel.Liste("employees").Objekte().Select(x => x.Text("name")));
        }
    }
}
