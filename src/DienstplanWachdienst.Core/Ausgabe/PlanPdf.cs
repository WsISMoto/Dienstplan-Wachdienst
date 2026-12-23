using System.Globalization;
using System.Text.Json.Nodes;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;

namespace DienstplanWachdienst.Core.Ausgabe;

/// <summary>
/// Plan-PDFs:
/// Mitarbeiterplan A4 hoch, Gesamtplan A4 quer. Schrift Arial statt Helvetica (gleiche Maße).
/// </summary>
public static class PlanPdf
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private static readonly string[] Wt = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];
    private const string Schrift = "Arial";

    static PlanPdf()
    {
        // PDFsharp (Core-Ausgabe) nimmt unter Windows die installierten Schriften
        if (OperatingSystem.IsWindows() && GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
    }

    public static string MonatText(int y, int m) => $"{De.DateTimeFormat.GetMonthName(m)} {y}";

    /// <summary>Dateiname beim Versand: Dienstplan_JJJJ-MM_Name.pdf</summary>
    public static string MitarbeiterDatei(int y, int m, JsonObject emp) =>
        $"Dienstplan_{Plandaten.MonatsSchluessel(y, m)}_{Regeln.SichererName(emp.Text("name"))}.pdf";

    public static string GesamtDatei(int y, int m) => $"Gesamtplan_{Plandaten.MonatsSchluessel(y, m)}.pdf";

    // ----------------------------------------------------------------- Mitarbeiterplan
    public static byte[] Mitarbeiter(Planlogik L, JsonObject emp, int y, int m, string firma, DateOnly? heute = null)
    {
        var key = Plandaten.MonatsSchluessel(y, m);
        var dienste = L.Dienstarten(key);
        var alle = L.MonatJson(key);
        var eid = emp.Text("id");
        var plan = alle?[eid] as JsonObject;
        var leute = L.Daten.Wurzel.Liste("employees").Objekte().ToList();

        var doc = Dokument($"Dienstplan {MonatText(y, m)} {emp.Text("name")}");
        var sec = doc.AddSection();
        Seite(sec, Orientation.Portrait, 18, 18, 15, 15);
        if (firma.Length > 0) sec.AddParagraph(firma);
        Titel(sec, $"Dienstplan {MonatText(y, m)}");
        var name = sec.AddParagraph(emp.Text("name"));
        name.Format.Font.Size = 14;
        name.Format.Font.Bold = true;
        name.Format.SpaceBefore = Unit.FromPoint(12);
        name.Format.SpaceAfter = Unit.FromPoint(6 + 6);
        Zeilen(name.Format, 18);

        var t = sec.AddTable();
        Raster(t, 0.4, 9, 2, 6);
        foreach (var b in new[] { 24, 16, 42, 30, 40, 18 }) t.AddColumn(Unit.FromMillimeter(b));
        t.Columns[5].Format.Alignment = ParagraphAlignment.Right;
        var kopf = t.AddRow();
        kopf.HeadingFormat = true;
        kopf.Shading.Color = Farbe("#404040");
        kopf.Format.Font.Color = Colors.White;
        string[] spalten = ["Datum", "Tag", "Dienst", "Zeit", "Mit", "Std."];
        for (var i = 0; i < spalten.Length; i++) kopf.Cells[i].AddParagraph(spalten[i]);

        var summe = 0.0;
        for (var d = 1; d <= DateTime.DaysInMonth(y, m); d++)
        {
            var datum = new DateOnly(y, m, d);
            var eintrag = plan?.Text(d.ToString(CultureInfo.InvariantCulture)) ?? "";
            foreach (var code in Planlogik.Teile(eintrag) is { Length: > 0 } teile ? teile : [""])   // „W1+L2“ = eine Zeile je Dienst
            {
            var s = code.Length > 0 ? dienste.GetValueOrDefault(code) : null;
            var h = s is null ? 0 : L.TagesStunden(emp, datum, code, dienste);   // Stundenlohn: Urlaub/Krank = Tagessatz
            summe += h;
            var zeitlich = s is not null && s.Text("start").Length > 0;
            var ft = L.Feiertage.Name(datum);
            var partner = zeitlich
                ? leute.Where(e => e.Text("id") != eid &&
                                   Planlogik.Enthaelt((alle?[e.Text("id")] as JsonObject)?.Text(d.ToString(CultureInfo.InvariantCulture)), code))
                    .Select(e => e.Text("name")).ToList()
                : [];
            var wt = Regeln.Wt(datum);
            var r = t.AddRow();
            r.Cells[0].AddParagraph(datum.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
            r.Cells[1].AddParagraph(Wt[wt] + (ft is not null ? " Ft" : ""));
            r.Cells[2].AddParagraph(s is not null ? s.Text("name") : code.Length > 0 ? code : ft ?? "");
            r.Cells[3].AddParagraph(zeitlich && s is not null
                ? $"{s.Text("start")} - {s.Text("end")}" : "");
            if (partner.Count > 0)
            {
                var p = r.Cells[4].AddParagraph(string.Join(", ", partner));
                p.Format.Font.Size = 8.5;
                Zeilen(p.Format, 10);
            }
            r.Cells[5].AddParagraph(h != 0 ? Regeln.StdText(h) : "");
            var wochenende = wt >= 5 || ft is not null;
            if (s is not null && Regeln.FarbeOk(s.Text("color"))) r.Shading.Color = Farbe(s.Text("color"));
            else if (wochenende) r.Shading.Color = Farbe("#EEEEEE");
            if (wochenende)
            {
                r.Cells[0].Format.Font.Bold = true;
                r.Cells[1].Format.Font.Bold = true;
            }
            }
        }
        var z = t.AddRow();
        z.Format.Font.Bold = true;
        z.Cells[2].AddParagraph("Summe");
        z.Cells[5].AddParagraph(Regeln.StdText(summe));
        if (Planlogik.StundenlohnWoche(emp) is { } woche)
            sec.AddParagraph($"Stundenlohn ({woche}-Tage-Woche): Urlaub und Krank zählen je Arbeitstag " +
                             $"{Planlogik.TagessatzText(L.Tagessatz(emp, y, m))} – Stunden der letzten 3 Monate ÷ 78.")
                .Format.SpaceBefore = Unit.FromPoint(8);

        var erstellt = sec.AddParagraph($"Erstellt am {(heute ?? DateOnly.FromDateTime(DateTime.Today)).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}");
        erstellt.Format.SpaceBefore = Unit.FromPoint(8);
        erstellt.Format.Font.Italic = true;
        return Rendern(doc);
    }

    // ----------------------------------------------------------------- Gesamtplan
    public static byte[] Gesamt(Planlogik L, int y, int m)
    {
        var key = Plandaten.MonatsSchluessel(y, m);
        var dienste = L.Dienstarten(key);
        var plan = L.MonatJson(key);
        var nd = DateTime.DaysInMonth(y, m);

        var doc = Dokument($"Dienstplan {MonatText(y, m)}");
        var sec = doc.AddSection();
        Seite(sec, Orientation.Landscape, 10, 10, 10, 10);
        Titel(sec, $"Dienstplan {MonatText(y, m)}");

        var t = sec.AddTable();
        Raster(t, 0.3, 7, 2, 1.5);
        const double nameB = 38, stdB = 11, verfuegbar = 297 - 20;
        var tagB = (verfuegbar - nameB - stdB) / nd;
        t.AddColumn(Unit.FromMillimeter(nameB));
        for (var d = 1; d <= nd; d++) t.AddColumn(Unit.FromMillimeter(tagB)).Format.Alignment = ParagraphAlignment.Center;
        t.AddColumn(Unit.FromMillimeter(stdB)).Format.Alignment = ParagraphAlignment.Center;

        var k1 = t.AddRow();
        var k2 = t.AddRow();
        foreach (var k in new[] { k1, k2 })
        {
            k.HeadingFormat = true;
            k.Shading.Color = Farbe("#D9D9D9");
        }
        k1.Cells[0].AddParagraph("Mitarbeiter");
        k1.Cells[nd + 1].AddParagraph("Std.");
        for (var d = 1; d <= nd; d++)
        {
            var datum = new DateOnly(y, m, d);
            k1.Cells[d].AddParagraph(Wt[Regeln.Wt(datum)]);
            k2.Cells[d].AddParagraph(d.ToString(CultureInfo.InvariantCulture));
            string? f = L.Feiertage.Ist(datum) ? "#E57373" : Regeln.Wt(datum) >= 5 ? "#F4B183" : null;
            if (f is null) continue;
            k1.Cells[d].Shading.Color = Farbe(f);
            k2.Cells[d].Shading.Color = Farbe(f);
        }

        foreach (var emp in L.Daten.Wurzel.Liste("employees").Objekte())
        {
            var p = plan?[emp.Text("id")] as JsonObject;
            if (!Planlogik.ImMonat(emp, y, m) && p is not { Count: > 0 }) continue;   // ausgeschieden
            var r = t.AddRow();
            r.Cells[0].Format.Alignment = ParagraphAlignment.Left;
            r.Cells[0].AddParagraph(emp.Text("name"));
            var summe = L.LohnStunden(emp, y, m);
            for (var d = 1; d <= nd; d++)
            {
                var code = p?.Text(d.ToString(CultureInfo.InvariantCulture)) ?? "";
                var teile = Planlogik.Teile(code);
                var s = teile.Length > 0 ? dienste.GetValueOrDefault(teile[0]) : null;   // Farbe vom ersten Dienst
                foreach (var c in teile)   // „W1+L2“ untereinander
                    r.Cells[d].AddParagraph(c);
                if (s is null) continue;
                if (Regeln.FarbeOk(s.Text("color"))) r.Cells[d].Shading.Color = Farbe(s.Text("color"));
            }
            if (summe != 0) r.Cells[nd + 1].AddParagraph(Regeln.StdText(summe));
        }

        if (dienste.Count > 0)
        {
            Zeilen(sec.AddParagraph().Format, 10);
            var lt = sec.AddTable();
            Raster(lt, 0.3, 8, 3, 6);
            lt.Rows.Alignment = RowAlignment.Left;
            lt.Rows.LeftIndent = Unit.Zero;   // Rahmen bündig mit dem Text (hAlign LEFT; ohne Angabe rückt MigraDoc um den Innenabstand nach links)
            foreach (var b in new[] { 15, 50, 35 }) lt.AddColumn(Unit.FromMillimeter(b));
            foreach (var s in dienste.Values)
            {
                var r = lt.AddRow();
                r.Cells[0].AddParagraph(s.Text("code"));
                r.Cells[1].AddParagraph(s.Text("name"));
                r.Cells[2].AddParagraph(s.Text("start").Length > 0 ? $"{s.Text("start")} - {s.Text("end")}" : "");
                if (Regeln.FarbeOk(s.Text("color"))) r.Cells[0].Shading.Color = Farbe(s.Text("color"));
            }
        }
        return Rendern(doc);
    }

    // ----------------------------------------------------------------- Bausteine
    private static Document Dokument(string titel)
    {
        var doc = new Document();
        doc.Info.Title = titel;
        doc.Info.Author = Programm.Name;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = Schrift;
        normal.Font.Size = 10;
        Zeilen(normal.ParagraphFormat, 12);
        return doc;
    }

    private static void Seite(Section sec, Orientation o, double links, double rechts, double oben, double unten)
    {
        var ps = sec.PageSetup;
        // reportlab: Rahmen mit 6 pt Innenabstand auf jeder Seite
        static Unit R(double mm) => Unit.FromPoint(mm * 72 / 25.4 + 6);
        ps.PageFormat = PageFormat.A4;
        ps.Orientation = o;
        ps.LeftMargin = R(links);
        ps.RightMargin = R(rechts);
        ps.TopMargin = R(oben);
        ps.BottomMargin = R(unten);
    }

    private static void Titel(Section sec, string text)
    {
        var p = sec.AddParagraph(text);
        p.Format.Font.Size = 18;
        p.Format.Font.Bold = true;
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.SpaceAfter = Unit.FromPoint(6);
        Zeilen(p.Format, 22);
    }

    /// <summary>Feste Zeilenhöhe wie reportlab „leading“.</summary>
    private static void Zeilen(ParagraphFormat f, double pt)
    {
        f.LineSpacingRule = LineSpacingRule.Exactly;
        f.LineSpacing = Unit.FromPoint(pt);
    }

    private static void Raster(Table t, double linie, double groesse, double oben, double seite)
    {
        t.Borders.Width = Unit.FromPoint(linie);
        t.Borders.Color = Farbe("#808080");
        t.Format.Font.Size = groesse;
        t.TopPadding = t.BottomPadding = Unit.FromPoint(oben);
        t.LeftPadding = t.RightPadding = Unit.FromPoint(seite);
        Zeilen(t.Format, 12);   // reportlab behält in Tabellen die Zeilenhöhe 12 pt, auch bei kleiner Schrift
        t.Rows.Alignment = RowAlignment.Center;
    }

    internal static Color Farbe(string hex) => new(0xFF,
        byte.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber),
        byte.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber),
        byte.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber));

    private static byte[] Rendern(Document doc)
    {
        var r = new PdfDocumentRenderer { Document = doc };
        r.RenderDocument();
        using var ms = new MemoryStream();
        r.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }
}
