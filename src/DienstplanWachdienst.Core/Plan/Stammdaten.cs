using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Eingabefeld eines Formulars: Art "" = Text, "check" = Häkchen ("1"/""), "color" = Farbe #RRGGBB.</summary>
public sealed record Feld(string Schluessel, string Beschriftung, string Art = "");

/// <summary>
/// Mitarbeiter, Dienstarten, Gruppenregeln und Monatszeiten anlegen, prüfen, ändern, löschen. Prüfungen geben den Fehlertext zurück oder null.
/// </summary>
public static partial class Stammdaten
{
    public const string RhythmusHinweis =
        "Rhythmus (empfohlen): einfach  4 Tage Arbeit, 2 Tage frei  (auch kurz: 4A,2f). Die Schicht wählt das " +
        "Programm aus „Erlaubte Dienstarten“ (bei mehreren nach Soll-Besetzung). Alternativ feste Kürzel, z. B. " +
        "N1,N1,N1,N1,f,f, oder Wochenmuster Mo-Fr=A,Sa-So=f (mehrere Wochen mit | trennen: Sa=A | Fr=A). " +
        "„Rhythmus ab“ = Datum, ab dem das Muster gilt. Ein _ lässt den Tag unberührt. " +
        "Erlaubte Dienstarten: Kürzel mit Komma, z. B. N1,N2 – dann bekommt der Mitarbeiter nur diese " +
        "(Urlaub, krank, frei usw. gehen immer).";

    public static readonly Feld[] MitarbeiterFelder =
    [
        new("name", "Name"), new("email", "E-Mail"), new("rhythm", "Rhythmus"),
        new("rhythm_start", "Rhythmus ab (TT.MM.JJJJ)"), new("allowed", "Erlaubte Dienstarten (leer = alle)"),
        new("prefer", "Wunschdienste (z. B. N1,N2 – bekommt er bevorzugt, wenn sie offen sind)"),
        new("min_std", "Mindeststunden pro Monat (leer = keine Prüfung)"),
        new("max_std", "Höchststunden pro Monat (leer = keine Prüfung)"),
        new("no_rest", "Keine Ruhezeit- und Arbeitszeitprüfung für diesen Mitarbeiter (z. B. Inhaber)", "check"),
        new("azubi", "Auszubildender: Lücken zuletzt; der Assistent füllt bis zu den Mindeststunden (leer = 160) auf, " +
                     "abzüglich Schule/Urlaub", "check"),
        new("no_license", "Kein Führerschein: Fahrdienste nur als Beifahrer (zählt nicht zur Besetzung)", "check"),
        new("stundenlohn", "Stundenlohn: Arbeitstage pro Woche (5 = Mo–Fr, 6 = Mo–Sa; leer = kein Stundenlohn). Urlaub/Krank " +
                           "zählt dann je Arbeitstag die Stunden der letzten 3 Monate ÷ 78"),
        new("austritt", "Gekündigt – letzter Arbeitstag (TT.MM.JJJJ, leer = ungekündigt): danach wird er nicht mehr " +
                        "eingeplant und ab dem Folgemonat im Plan ausgeblendet"),
    ];

    public static readonly Feld[] DienstartFelder =
    [
        new("code", "Kürzel"), new("name", "Bezeichnung"), new("start", "Beginn (HH:MM)"), new("end", "Ende (HH:MM)"),
        new("color", "Farbe (#RRGGBB)", "color"), new("soll", "Soll-Besetzung (Anzahl, leer = keine Prüfung)"),
        new("tage", "Besetzen an (leer = täglich), z. B. Sa-So, Fr-Sa, Ft; „Sa, !Ft“ = Sa, nicht an Feiertagen"),
        new("gruppe", "Gruppe (zusammenhängende Dienste, z. B. S für S1+S2)"),
        new("abdeckung", "Abgedeckt durch (z. B. S1: fehlt nur, wenn S1 nicht besetzt ist)"),
        new("entlastet", "Entlastet (z. B. T1, S1: ist dieser Dienst besetzt, darf einer davon fehlen)"),
        new("std", "Stundenansatz ohne Uhrzeit (z. B. Urlaub 8, für Min-/Max-Stunden)"),
        new("fs", "Führerschein nötig (Fahrdienst – ohne Führerschein nur als Beifahrer)", "check"),
    ];

    public static readonly Feld[] RegelFelder =
    [
        new("gruppe", "Gruppe (z. B. V)"), new("soll", "Mindestens (Personen)"),
        new("tage", "An Tagen (z. B. Mo-Fr, leer = täglich)"),
    ];

    private static IEnumerable<JsonObject> Schichten(Plandaten d) => d.Wurzel.Liste("shifts").Objekte();
    private static IEnumerable<JsonObject> Leute(Plandaten d) => d.Wurzel.Liste("employees").Objekte();
    private static string W(IReadOnlyDictionary<string, string> r, string k) => r.TryGetValue(k, out var v) ? v : "";

    /// <summary>Formularwerte in ein Objekt übernehmen (dict.update).</summary>
    public static void Uebernehmen(JsonObject ziel, IReadOnlyDictionary<string, string> r)
    {
        foreach (var (k, v) in r) ziel[k] = v;
    }

    /// <summary>Formularwerte als Text (Häkchen: "1" wenn wahr).</summary>
    public static Dictionary<string, string> Werte(JsonObject? quelle, IEnumerable<Feld> felder) =>
        felder.ToDictionary(f => f.Schluessel, f => quelle is null ? "" : f.Art == "check"
            ? quelle.Wahr(f.Schluessel) ? "1" : "" : quelle.Text(f.Schluessel));

    // ----------------------------------------------------------------- Mitarbeiter
    public static string? MitarbeiterFehler(Plandaten d, IReadOnlyDictionary<string, string> r)
    {
        if (W(r, "name").Length == 0) return "Name fehlt.";
        double? mn, mx;
        try
        {
            (mn, mx) = (Regeln.StundenLesen(W(r, "min_std")), Regeln.StundenLesen(W(r, "max_std")));
        }
        catch (PlanFehler ex)
        {
            return $"Min-/Max-Stunden: {ex.Message}";
        }
        if (mn is not null && mx is not null && mn > mx) return "Die Mindeststunden dürfen nicht über den Höchststunden liegen.";
        var bekannt = Schichten(d).Select(x => x.Text("code")).ToHashSet();
        var schlecht = Regeln.Kuerzel(W(r, "allowed")).Where(c => !bekannt.Contains(c)).ToList();
        if (schlecht.Count > 0) return "Unbekannte Kürzel bei „Erlaubte Dienstarten“: " + string.Join(", ", schlecht);
        var tmp = new JsonObject();
        Uebernehmen(tmp, r);
        var logik = new Planlogik(d);
        var wunsch = Planlogik.Wunschdienste(tmp);
        var erlaubt = logik.Arbeitsschichten(tmp);
        var mitZeit = Schichten(d).Where(x => x.Wahr("start")).Select(x => x.Text("code")).ToHashSet();
        schlecht = [.. wunsch.Where(c => !mitZeit.Contains(c)).Order(StringComparer.Ordinal)];
        if (schlecht.Count > 0) return "Unbekannte Kürzel bei „Wunschdienste“ (nur Dienste mit Uhrzeit): " + string.Join(", ", schlecht);
        schlecht = [.. wunsch.Where(c => W(r, "allowed").Trim().Length > 0 && !erlaubt.Contains(c)).Order(StringComparer.Ordinal)];
        if (schlecht.Count > 0) return "Wunschdienste müssen auch bei „Erlaubte Dienstarten“ stehen: " + string.Join(", ", schlecht);
        if (W(r, "stundenlohn").Trim() is not ("" or "5" or "6"))
            return "Stundenlohn: bitte 5 oder 6 Arbeitstage pro Woche eingeben (oder leer lassen).";
        if (W(r, "austritt").Trim().Length > 0)
        {
            try
            {
                Regeln.DatumLesen(W(r, "austritt"));
            }
            catch (PlanFehler)
            {
                return "Letzter Arbeitstag bitte als TT.MM.JJJJ eingeben (oder leer lassen).";
            }
        }
        if (W(r, "rhythm").Length > 0 || W(r, "rhythm_start").Length > 0)
        {
            try
            {
                Regeln.DatumLesen(W(r, "rhythm_start"));
            }
            catch (PlanFehler)
            {
                return "„Rhythmus ab“ bitte als TT.MM.JJJJ eingeben.";
            }
            HashSet<string> benutzt;
            try
            {
                benutzt = Regeln.RhythmusCodes(W(r, "rhythm"));
            }
            catch (PlanFehler ex)
            {
                return ex.Message;
            }
            var codes = bekannt.Concat(["_", "?", ".", Regeln.Arbeit]).ToHashSet();
            schlecht = [.. benutzt.Where(c => !codes.Contains(c)).Order(StringComparer.Ordinal)];
            if (schlecht.Count > 0) return "Unbekannte Kürzel im Rhythmus: " + string.Join(", ", schlecht);
            if (benutzt.Contains(Regeln.Arbeit) && erlaubt.Count == 0)
                return "Der Rhythmus enthält Arbeitstage ohne feste Schicht. Bitte bei „Erlaubte Dienstarten“ mindestens " +
                       "eine Arbeitsschicht eintragen (z. B. N1,N2).";
        }
        return null;
    }

    public static string MitarbeiterAnlegen(Plandaten d, IReadOnlyDictionary<string, string> r)
    {
        var e = new JsonObject();
        Uebernehmen(e, r);
        var id = Guid.NewGuid().ToString("N")[..8];
        e["id"] = id;
        d.Wurzel.Liste("employees").Add(e);
        return id;
    }

    /// <summary>Mitarbeiter mit allen Planeinträgen und Abwesenheiten löschen.</summary>
    public static void MitarbeiterLoeschen(Plandaten d, string id)
    {
        var liste = d.Wurzel.Liste("employees");
        foreach (var e in liste.Objekte().Where(e => e.Text("id") == id).ToList()) liste.Remove(e);
        foreach (var (_, p) in d.Plaene)
            (p as JsonObject)?.Remove(id);
        var ab = d.Wurzel.Liste("absences");
        foreach (var a in ab.Objekte().Where(a => a.Text("emp") == id).ToList()) ab.Remove(a);
    }

    /// <summary>In der Liste nach oben (-1) / unten (+1) schieben.</summary>
    public static bool MitarbeiterVerschieben(Plandaten d, string id, int delta)
    {
        var liste = d.Wurzel.Liste("employees");
        var i = -1;
        for (var k = 0; k < liste.Count; k++)
            if ((liste[k] as JsonObject)?.Text("id") == id) { i = k; break; }
        var j = i + delta;
        if (i < 0 || j < 0 || j >= liste.Count) return false;
        var e = liste[i];
        liste.RemoveAt(i);   // Knoten erst lösen, dann neu einhängen (JsonNode hat nur einen Elternknoten)
        liste.Insert(j, e);
        return true;
    }

    // ----------------------------------------------------------------- Dienstarten
    public static string? DienstartFehler(Plandaten d, IReadOnlyDictionary<string, string> r, string? alterCode = null)
    {
        var code = W(r, "code");
        if (code.Length == 0 || Trenner().IsMatch(code)) return "Kürzel fehlt oder enthält Komma/Leerzeichen.";
        if (code.Contains(Planlogik.Plus)) return "Kürzel ohne „+“ – das verbindet zwei Dienste an einem Tag (W1+L2).";
        if (code != alterCode && Schichten(d).Any(x => x.Text("code") == code)) return "Dieses Kürzel gibt es schon.";
        foreach (var k in new[] { "start", "end" })
            if (W(r, k).Length > 0 && Regeln.Uhrzeit(W(r, k)) is null) return "Zeit bitte als HH:MM eingeben.";
        try
        {
            Regeln.StundenLesen(W(r, "std"));
        }
        catch (PlanFehler ex)
        {
            return $"Stundenansatz: {ex.Message}";
        }
        if (W(r, "soll").Length > 0 && !Regeln.IstZahl(W(r, "soll"))) return "Soll bitte als ganze Zahl eingeben (oder leer lassen).";
        var bekannt = Schichten(d).Select(x => x.Text("code")).Append(code).ToHashSet();
        foreach (var (f, lbl) in new[] { ("abdeckung", "Abgedeckt durch"), ("entlastet", "Entlastet") })
        {
            var schlecht = Regeln.Kuerzel(W(r, f)).Where(c => !bekannt.Contains(c)).ToList();
            if (schlecht.Count > 0) return $"„{lbl}“: unbekannte Dienstart " + string.Join(", ", schlecht);
        }
        if (Trenner().IsMatch(W(r, "gruppe"))) return "Gruppe: ein Name ohne Komma und Leerzeichen (z. B. V).";
        try
        {
            Regeln.TageLesen(W(r, "tage"));
        }
        catch (PlanFehler ex)
        {
            return ex.Message;
        }
        if (W(r, "color").Length > 0 && !Regeln.FarbeOk(W(r, "color"))) return "Farbe bitte als #RRGGBB eingeben.";
        return null;
    }

    [GeneratedRegex(@"[,\s;]")]
    private static partial Regex Trenner();

    public static void DienstartAnlegen(Plandaten d, IReadOnlyDictionary<string, string> r)
    {
        var s = new JsonObject();
        Uebernehmen(s, r);
        d.Wurzel.Liste("shifts").Add(s);
    }

    /// <summary>
    /// Dienstart ändern. Beim Umbenennen des Kürzels werden Pläne, Rhythmen, erlaubte/Wunschdienste,
    /// Abwesenheiten, Monatszeiten und Abdeckung/Entlastung nachgezogen – nur das genaue Kürzel, die Schreibweise
    /// des Rhythmus („4 Tage Arbeit …“, Wochenmuster) bleibt erhalten.
    /// </summary>
    public static void DienstartAendern(Plandaten d, JsonObject s, IReadOnlyDictionary<string, string> r)
    {
        var alt = s.Text("code");
        var neu = W(r, "code");
        if (neu != alt && alt.Length > 0)
        {
            foreach (var (_, p) in d.Plaene)
                foreach (var (_, tage) in (p as JsonObject) ?? [])
                    if (tage is JsonObject t)
                        foreach (var k in t.Select(kv => kv.Key).ToList())
                            if (t[k] is not null && Planlogik.Enthaelt(t.Text(k), alt))   // auch in „W1+L2“
                                t[k] = Planlogik.Verbinden(Planlogik.Teile(t.Text(k)).Select(c => c == alt ? neu : c));
            var muster = new Regex($@"(?<=^|[,\s;=|]){Regex.Escape(alt)}(?=$|[,\s;|])");
            foreach (var e in Leute(d))
                foreach (var f in new[] { "rhythm", "allowed", "prefer" })
                    if (e.Wahr(f)) e[f] = muster.Replace(e.Text(f), neu.Replace("$", "$$"));
            foreach (var a in d.Wurzel.Liste("absences").Objekte())
                if (a.Text("code") == alt) a["code"] = neu;
            foreach (var v in d.Vermerke)
                v.Roh["code"] = Planlogik.Verbinden(Planlogik.Teile(v.Eintrag).Select(c => c == alt ? neu : c));
            if (d.Wurzel["month_shifts"] is JsonObject ms)
                foreach (var (_, ov) in ms)
                    if (ov is JsonObject o && o[alt] is { } wert && !o.ContainsKey(neu))
                    {
                        o.Remove(alt);
                        o[neu] = wert;
                    }
            foreach (var x in Schichten(d))
                foreach (var f in new[] { "abdeckung", "entlastet" })
                    if (!ReferenceEquals(x, s) && x.Wahr(f))
                        x[f] = string.Join(", ", Regeln.Kuerzel(x.Text(f)).Select(c => c == alt ? neu : c));
        }
        Uebernehmen(s, r);
    }

    /// <summary>Wird die Dienstart noch in Plänen oder Rhythmen verwendet?</summary>
    public static bool DienstartVerwendet(Plandaten d, string code) =>
        d.Plaene.Select(p => p.Value).OfType<JsonObject>()
            .SelectMany(p => p.Select(e => e.Value).OfType<JsonObject>())
            .Any(tage => tage.Any(t => t.Value is not null && Planlogik.Enthaelt(tage.Text(t.Key), code)))
        || Leute(d).Any(e => Regeln.Kuerzel(e.Text("rhythm")).Contains(code));

    public static void DienstartLoeschen(Plandaten d, string code)
    {
        var liste = d.Wurzel.Liste("shifts");
        foreach (var s in liste.Objekte().Where(s => s.Text("code") == code).ToList()) liste.Remove(s);
    }

    /// <summary>Dienstart in der Reihenfolge um eine Stelle nach oben (-1) oder unten (+1) schieben; false am Rand.</summary>
    public static bool DienstartVerschieben(Plandaten d, string code, int richtung)
    {
        var liste = d.Wurzel.Liste("shifts");
        var i = liste.ToList().FindIndex(s => s is JsonObject o && o.Text("code") == code);
        var j = i + richtung;
        if (i < 0 || j < 0 || j >= liste.Count) return false;
        var s = liste[i];
        liste.RemoveAt(i);
        liste.Insert(j, s);
        return true;
    }

    // ----------------------------------------------------------------- Gruppenregeln
    public static string? RegelFehler(Plandaten d, IReadOnlyDictionary<string, string> r)
    {
        var gruppen = Schichten(d).Select(x => x.Text("gruppe")).ToHashSet();
        if (W(r, "gruppe").Length == 0 || !gruppen.Contains(W(r, "gruppe")))
            return "Diese Gruppe gibt es nicht. Gruppen vergibst du bei den Dienstarten im Feld „Gruppe“ (z. B. S bei S1 und S2).";
        if (!Regeln.IstZahl(W(r, "soll")) || !int.TryParse(W(r, "soll"), out var n) || n < 1)
            return "„Mindestens“ bitte als ganze Zahl ab 1 eingeben.";
        try
        {
            Regeln.TageLesen(W(r, "tage"));
        }
        catch (PlanFehler ex)
        {
            return ex.Message;
        }
        return null;
    }

    /// <summary>group_rules (data.setdefault("group_rules", [])).</summary>
    public static JsonArray RegelListe(Plandaten d)
    {
        if (d.Wurzel["group_rules"] is JsonArray a) return a;
        a = [];
        d.Wurzel["group_rules"] = a;
        return a;
    }

    // ----------------------------------------------------------------- Monatszeiten
    /// <summary>Abweichende Zeiten eines Monats speichern; leer = alle wie Vorlage.</summary>
    public static string? MonatszeitenSetzen(Plandaten d, string key, IReadOnlyDictionary<string, (string Start, string Ende)> zeiten)
    {
        var ov = new JsonObject();
        foreach (var s in Schichten(d))
        {
            var code = s.Text("code");
            if (!zeiten.TryGetValue(code, out var z)) continue;
            var (st, en) = (z.Start.Trim(), z.Ende.Trim());
            if (Regeln.Uhrzeit(st) is null || Regeln.Uhrzeit(en) is null) return $"{code}: Zeit bitte als HH:MM eingeben.";
            if ((st, en) != (s.Text("start"), s.Text("end"))) ov[code] = new JsonObject { ["start"] = st, ["end"] = en };
        }
        var ms = d.Wurzel.Unterobjekt("month_shifts");
        if (ov.Count > 0) ms[key] = ov;
        else ms.Remove(key);
        return null;
    }
}
