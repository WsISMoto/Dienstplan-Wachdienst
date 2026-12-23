using System.Text.Json.Nodes;
using DienstplanWachdienst.Core.Daten;
using DienstplanWachdienst.Core.Plan;
using Xunit.Abstractions;

namespace DienstplanWachdienst.Tests;

/// <summary>
/// Planlogik gegen feste Vergleichsdaten mit erfundenen Mitarbeitern (Testdaten/planlogik.json).
/// </summary>
public class PlanlogikTests(ITestOutputHelper ausgabe)
{
    public static IEnumerable<object[]> Dateien()
    {
        yield return [Path.Combine(AppContext.BaseDirectory, "Testdaten", "planlogik.json")];
    }

    private static JsonObject Lade(string datei) => JsonNode.Parse(File.ReadAllText(datei))!.AsObject();

    private static Planlogik Logik(JsonObject ref_, Plandaten? daten = null)
    {
        var e = ref_["einstellungen"]!;
        return new Planlogik(daten ?? Plandaten.AusJson(ref_["daten"]!.AsObject()),
            new Feiertage((string)e["land"]!, (string)e["frei"]!), Regeln.Ruhezeit((string)e["ruhe"]!));
    }

    private static (int, int) Ym(string key) => (int.Parse(key[..4]), int.Parse(key[5..]));

    // ----------------------------------------------------------------- Vergleich
    private sealed class Pruefung
    {
        public List<string> Fehler { get; } = [];

        public void Gleich(JsonNode? erwartet, JsonNode? ist, string pfad)
        {
            if (Fehler.Count > 40) return;
            switch (erwartet)
            {
                case null:
                    if (ist is not null && !(ist is JsonValue v0 && v0.ToJsonString() == "null")) Fehler.Add($"{pfad}: erwartet null, ist {ist.ToJsonString()}");
                    return;
                case JsonObject eo:
                    if (ist is not JsonObject io) { Fehler.Add($"{pfad}: erwartet Objekt, ist {ist?.ToJsonString()}"); return; }
                    foreach (var (k, v) in eo)
                        if (!io.ContainsKey(k)) Fehler.Add($"{pfad}.{k}: fehlt (erwartet {v?.ToJsonString()})");
                        else Gleich(v, io[k], $"{pfad}.{k}");
                    foreach (var (k, v) in io)
                        if (!eo.ContainsKey(k)) Fehler.Add($"{pfad}.{k}: zu viel ({v?.ToJsonString()})");
                    return;
                case JsonArray ea:
                    if (ist is not JsonArray ia) { Fehler.Add($"{pfad}: erwartet Liste, ist {ist?.ToJsonString()}"); return; }
                    if (ea.Count != ia.Count)
                    {
                        Fehler.Add($"{pfad}: {ea.Count} statt {ia.Count} Einträge\n  erwartet {ea.ToJsonString()}\n  ist      {ia.ToJsonString()}");
                        return;
                    }
                    for (var i = 0; i < ea.Count; i++) Gleich(ea[i], ia[i], $"{pfad}[{i}]");
                    return;
                case JsonValue ev:
                    if (ev.TryGetValue<double>(out var ed) && ist is JsonValue iv && iv.TryGetValue<double>(out var id))
                    {
                        if (Math.Abs(ed - id) > 1e-9) Fehler.Add($"{pfad}: erwartet {ed}, ist {id}");
                        return;
                    }
                    if (ev.ToJsonString() != ist?.ToJsonString())
                        Fehler.Add($"{pfad}: erwartet {ev.ToJsonString()}, ist {ist?.ToJsonString()}");
                    return;
            }
        }
    }

    private static JsonArray Liste<T>(IEnumerable<T> xs, Func<T, JsonNode?> f) => [.. xs.Select(f)];
    private static JsonArray Arr(params JsonNode?[] xs) => [.. xs];
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");
    private static JsonObject Zahlen<T>(Dictionary<string, T> d, Func<T, JsonNode?> f)
    {
        var o = new JsonObject();
        foreach (var (k, v) in d) o[k] = f(v);
        return o;
    }

    // ----------------------------------------------------------------- Monate
    [Theory]
    [MemberData(nameof(Dateien))]
    public void Monatsauswertung(string datei)
    {
        var r = Lade(datei);
        var p = new Pruefung();
        foreach (var (key, erw) in r["monate"]!.AsObject())
        {
            var l = Logik(r);
            var (y, m) = Ym(key);
            var nd = DateTime.DaysInMonth(y, m);
            p.Gleich(erw!["coverage"], Zahlen(l.Besetzung(y, m), v => Liste(v, x => x)), $"{key}.coverage");
            p.Gleich(erw["group_counts"], Zahlen(l.GruppenBesetzung(y, m), v => Liste(v, x => x)), $"{key}.group_counts");
            p.Gleich(erw["prev"], Zahlen(l.VortagesBesetzung(y, m), v => v), $"{key}.prev");
            p.Gleich(erw["gaps"], Liste(l.Luecken(y, m), g => Arr(Iso(g.Datum), g.Text)), $"{key}.gaps");
            p.Gleich(erw["rest"], Liste(l.Ruheverstoesse(y, m), v => Arr(Planlogik.RuheZeile(v), v.H)), $"{key}.rest");
            var std = new JsonObject();
            foreach (var e in l.Daten.Mitarbeiter) std[e.Id] = l.MonatsStunden(e.Id, y, m);
            p.Gleich(erw["hours"], std, $"{key}.hours");
            p.Gleich(erw["hour_issues"], Liste(l.Stundenprobleme(y, m), x => Planlogik.StundenZeile(x)), $"{key}.hour_issues");
            p.Gleich(erw["violations"], Liste(l.NichtErlaubt(y, m), v => Arr(v.Name, v.Tag, v.Code)), $"{key}.violations");
            p.Gleich(erw["understaffed"], Liste(l.Unterbesetzungen(new DateOnly(y, m, 1), new DateOnly(y, m, nd)),
                u => Arr(Iso(u.Datum), u.Code, u.Ist, u.Soll)), $"{key}.understaffed");
            var dienst = new JsonObject();
            foreach (var t in new SortedSet<int> { 1, 15, nd })
            {
                var u = l.ImDienst(new DateOnly(y, m, t));
                dienst[t.ToString()] = Arr(Liste(u.Heute, x => Arr(x.Start, x.Name, x.Code)),
                    Liste(u.VomVortag, x => Arr(x.Name, x.Code)), Liste(u.Abwesend, x => Arr(x.Name, x.Code, x.Bezeichnung)));
            }
            p.Gleich(erw["on_duty"], dienst, $"{key}.on_duty");

            // Einspringer: auf einer Kopie (legt leere Einträge an)
            var kopie = new Planlogik(l.Daten.Kopie(), l.Feiertage, l.Ruhezeit);
            var sb = new JsonObject();
            foreach (var t in new[] { 3, 17 })
                foreach (var (code, s) in kopie.Dienstarten(key).Where(kv => kv.Value.Wahr("start")))
                    sb[$"{t}|{code}"] = Liste(kopie.Einspringer(new DateOnly(y, m, t), code), x => Arr(
                        x.Mitarbeiter.Text("id"), x.Aktuell, x.Belegt, Liste(x.Hinweise, h => h), x.Stunden, x.Danach,
                        Liste(x.Ruhe, v => Planlogik.RuheZeile(v))));
            p.Gleich(erw["standby"], sb, $"{key}.standby");

            var wahl = new JsonObject();
            var plan = Planlogik.Ansicht(l.MonatJson(key));
            foreach (var e in l.Daten.Wurzel.Liste("employees").Objekte())
            {
                var kand = l.Arbeitsschichten(e);
                if (kand.Count == 0) continue;
                for (var t = 1; t <= nd; t += 4)
                {
                    var (c, warum) = l.SchichtWaehlen(plan, new DateOnly(y, m, t), e, kand);
                    wahl[$"{e.Text("id")}|{t}"] = Arr(c, warum);
                }
            }
            p.Gleich(erw["choose"], wahl, $"{key}.choose");
        }
        foreach (var f in p.Fehler) ausgabe.WriteLine(f);
        Assert.Empty(p.Fehler);
    }

    [Theory]
    [MemberData(nameof(Dateien))]
    public void Automatik_Vorlage_und_Abwesenheit(string datei)
    {
        var r = Lade(datei);
        var p = new Pruefung();
        foreach (var a in r["automatik"]!.AsArray())
        {
            var l = Logik(r);
            var key = (string)a!["monat"]!;
            var (y, m) = Ym(key);
            var ids = a["ids"]!.AsArray().Select(x => (string)x!).ToHashSet();
            var pfad = $"automatik {key} {a["ueberschreiben"]}";
            if (a["fehler"] is not null)
            {
                Assert.Throws<PlanFehler>(() => l.RhythmenAnwenden(y, m, ids, (bool)a["ueberschreiben"]!));
                continue;
            }
            var e = l.RhythmenAnwenden(y, m, ids, (bool)a["ueberschreiben"]!);
            p.Gleich(a["n"], e.Gesetzt, pfad + ".n");
            p.Gleich(a["warn"], Liste(e.Warnungen, x => x), pfad + ".warn");
            p.Gleich(a["report"], Liste(e.Bericht, x => x), pfad + ".report");
            p.Gleich(a["frei"], l.FreieTageEintragen(y, m, ids), pfad + ".frei");
            p.Gleich(a["plaene"], l.Daten.Plaene, pfad + ".plaene");
            p.Gleich(a["gaps"], Liste(l.Luecken(y, m), g => Arr(Iso(g.Datum), g.Text)), pfad + ".gaps");
        }

        var v = r["vorlage"]!;
        var lv = Logik(r);
        var (vy, vm) = Ym((string)v["monat"]!);
        var (n, warn) = lv.VorlageUebernehmen(vy, vm, false);
        p.Gleich(v["n"], n, "vorlage.n");
        p.Gleich(v["warn"], Liste(warn, x => x), "vorlage.warn");
        p.Gleich(v["plaene"], lv.Daten.Plaene, "vorlage.plaene");

        var ab = r["abwesenheit"]!;
        var la = Logik(r);
        var (von, bis) = (DateOnly.Parse((string)ab["von"]!), DateOnly.Parse((string)ab["bis"]!));
        var id = la.AbwesenheitEintragen((string)ab["emp"]!, "U", von, bis, (string)ab["id"]!);
        p.Gleich(ab["plaene_nach_eintragen"], la.Daten.Plaene, "abwesenheit.eintragen");
        p.Gleich(ab["unterbesetzt"], Liste(la.Unterbesetzungen(von, bis), u => Arr(Iso(u.Datum), u.Code, u.Ist, u.Soll)), "abwesenheit.unterbesetzt");
        la.AbwesenheitEntfernen(id);
        p.Gleich(ab["plaene_nach_entfernen"], la.Daten.Plaene, "abwesenheit.entfernen");
        p.Gleich(ab["abwesenheiten"], la.Daten.Wurzel["absences"], "abwesenheit.liste");

        foreach (var f in p.Fehler) ausgabe.WriteLine(f);
        Assert.Empty(p.Fehler);
    }

    /// <summary>
    /// Planungsassistent: gleiches Modell (Anzahl Variablen/Bedingungen) und gleicher optimaler Zielwert wie in den
    /// Vergleichsdaten. Bei gleich guten Lösungen dürfen die Einträge abweichen – geprüft wird, dass die eigene Lösung
    /// alle Regeln einhält (keine neuen Ruhezeitverstöße, keine nicht erlaubten Dienste, nur leere Tage belegt).
    /// </summary>
    [Theory]
    [MemberData(nameof(Dateien))]
    public void Planungsassistent(string datei)
    {
        var r = Lade(datei);
        if (r["assistent"] is not JsonArray liste) return;
        var p = new Pruefung();
        foreach (var a in liste)
        {
            var l = Logik(r);
            var key = (string)a!["monat"]!;
            var (y, m) = Ym(key);
            if ((bool)a["rhythmus_vorher"]!)
            {
                var mitRhythmus = l.Daten.Mitarbeiter.Where(e => e.Rhythmus.Length > 0 && e.RhythmusStart.Length > 0).Select(e => e.Id).ToHashSet();
                try
                {
                    l.RhythmenAnwenden(y, m, mitRhythmus, false);
                }
                catch (PlanFehler)
                {
                    // wie im Vergleichsskript: Automatik bricht ab, Assistent läuft trotzdem
                }
            }
            var ids = a["ids"]!.AsArray().Select(x => (string)x!).ToHashSet();
            var vorher = l.Daten.Kopie();
            var e = l.Assistent(y, m, ids, sekunden: 60);
            var pfad = $"assistent {key} {a["rhythmus_vorher"]}";
            ausgabe.WriteLine($"{pfad}: Löser {e.Loeser}, Ziel {e.Zielwert} (Vergleich {a["ziel"]}), {e.Vorschlaege.Count} Vorschläge " +
                              $"(Vergleich {a["aenderungen"]!.AsArray().Count}), Lücken {e.LueckenVorher.Count} → {e.LueckenNachher.Count} " +
                              $"(Vergleich {a["luecken_vorher"]} → {a["luecken_nachher"]})");
            p.Gleich(a["ok"], e.Ok, pfad + ".ok");
            p.Gleich(a["vars"], e.Variablen, pfad + ".vars");
            p.Gleich(a["zeilen"], e.Zeilen, pfad + ".zeilen");
            p.Gleich(a["luecken_vorher"], e.LueckenVorher.Count, pfad + ".luecken_vorher");
            if (Math.Abs((double)a["ziel"]! - e.Zielwert) > 1e-4)
                p.Fehler.Add($"{pfad}.ziel: erwartet {a["ziel"]}, ist {e.Zielwert}");

            // Regeln der eigenen Lösung
            var lv = new Planlogik(vorher, l.Feiertage, l.Ruhezeit);
            var ln = new Planlogik(e.Danach, l.Feiertage, l.Ruhezeit);
            if (ln.Ruheverstoesse(y, m).Count > lv.Ruheverstoesse(y, m).Count) p.Fehler.Add($"{pfad}: neue Ruhezeitverstöße");
            if (ln.NichtErlaubt(y, m).Count > lv.NichtErlaubt(y, m).Count) p.Fehler.Add($"{pfad}: nicht erlaubte Dienste");
            foreach (var v in e.Vorschlaege)
                if (v.Vorher.Length > 0) p.Fehler.Add($"{pfad}: belegter Tag {v.Eid}/{v.Tag} überschrieben");
        }
        foreach (var f in p.Fehler) ausgabe.WriteLine(f);
        Assert.Empty(p.Fehler);
    }

    [Fact]
    public void Kaputter_Rhythmus_bricht_die_Automatik_ab()
    {
        var r = Lade(Path.Combine(AppContext.BaseDirectory, "Testdaten", "planlogik.json"));
        var l = Logik(r);
        Assert.Throws<PlanFehler>(() => l.RhythmenAnwenden(2026, 12, new HashSet<string> { "e09" }, false));
    }

    // ----------------------------------------------------------------- Einzelteile
    [Fact]
    public void Rhythmen_Tage_Stunden_Feiertage()
    {
        var r = Lade(Path.Combine(AppContext.BaseDirectory, "Testdaten", "planlogik.json"))["einzelteile"]!;
        var p = new Pruefung();
        JsonNode? Versuch(Func<JsonNode?> f)
        {
            try
            {
                return f();
            }
            catch (PlanFehler ex)
            {
                return new JsonObject { ["fehler"] = ex.Message };
            }
        }
        foreach (var (t, erw) in r["rhythmen"]!.AsObject())
            p.Gleich(erw, Versuch(() =>
            {
                var x = Regeln.RhythmusLesen(t);
                return new JsonObject
                {
                    ["art"] = x.IstZyklus ? "cycle" : "week",
                    ["muster"] = x.IstZyklus ? Liste(x.Folge, c => c) : Liste(x.Wochen, w => Liste(w, c => c)),
                };
            }), $"rhythmus „{t}“");
        foreach (var (t, erw) in r["tage"]!.AsObject())
            p.Gleich(erw, Versuch(() => Liste(Regeln.TageLesen(t).Order(), x => x)), $"tage „{t}“");
        foreach (var (t, erw) in r["stunden"]!.AsObject())
            p.Gleich(erw, Versuch(() => Regeln.StundenLesen(t) is { } h ? h : null), $"stunden „{t}“");
        foreach (var (t, erw) in r["frei"]!.AsObject())
            p.Gleich(erw, Versuch(() => Liste(Feiertage.ExtraTageLesen(t), x => Arr(x.Tag, x.Monat, x.Jahr))), $"frei „{t}“");
        foreach (var d in r["dauer"]!.AsArray())
            p.Gleich(d![1], Regeln.Stunden(d[0]!.AsObject()), $"dauer {d[0]!.ToJsonString()}");
        foreach (var (land, jahre) in r["feiertage"]!.AsObject())
        {
            var f = new Feiertage(land, "24.12., 31.12.2027");
            foreach (var (jahr, erw) in jahre!.AsObject())
                p.Gleich(erw, Liste(f.ImJahr(int.Parse(jahr)), kv => Arr(Iso(kv.Key), kv.Value)), $"feiertage {land} {jahr}");
        }
        foreach (var f in p.Fehler) ausgabe.WriteLine(f);
        Assert.Empty(p.Fehler);
    }
}
