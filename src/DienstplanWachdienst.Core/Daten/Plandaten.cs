using System.Globalization;
using System.Text.Json.Nodes;

namespace DienstplanWachdienst.Core.Daten;

/// <summary>
/// Der gemeinsame Plan (daten.json):
/// <c>{employees, shifts, plans, month_shifts, absences, group_rules, work_notes, published}</c>.
/// Hält das JSON selbst; die Klassen unten sind nur bequeme Zugriffe darauf.
/// </summary>
public sealed class Plandaten
{
    /// <summary>Vermerke „trotz Überschreitung der Arbeitszeit eingetragen“.</summary>
    public const string VermerkSchluessel = "work_notes";
    /// <summary>Freigegebene Monate – das Portal zeigt künftige Monate erst damit an.</summary>
    public const string VeroeffentlichtSchluessel = "published";

    public static readonly string[] GemeinsameSchluessel =
        ["employees", "shifts", "plans", "month_shifts", "absences", "group_rules", VermerkSchluessel, VeroeffentlichtSchluessel];

    public JsonObject Wurzel { get; }

    public Plandaten(JsonObject wurzel)
    {
        Wurzel = wurzel;
        StandardsErgaenzen();
    }

    /// <summary>Neuer, leerer Plan mit den Standard-Dienstarten.</summary>
    public static Plandaten Neu() => new(new JsonObject
    {
        ["employees"] = new JsonArray(),
        ["shifts"] = StandardDienstarten(),
        ["plans"] = new JsonObject(),
        ["group_rules"] = null,
        ["absences"] = new JsonArray(),
        ["month_shifts"] = new JsonObject(),
    });

    /// <summary>Aus einem geladenen JSON nur die gemeinsamen Teile übernehmen.</summary>
    public static Plandaten AusJson(JsonObject gespeichert)
    {
        var neu = Neu().Wurzel;
        foreach (var k in GemeinsameSchluessel)
            if (gespeichert.ContainsKey(k))
                neu[k] = gespeichert[k]?.DeepClone();
        return new Plandaten(neu);
    }

    public Plandaten Kopie() => new(Json.Kopie(Wurzel));

    /// <summary>Inhalt für daten.json (nur die gemeinsamen Schlüssel).</summary>
    public JsonObject GemeinsamerTeil()
    {
        var o = new JsonObject();
        foreach (var k in GemeinsameSchluessel)
            if (Wurzel.ContainsKey(k) || k is not (VermerkSchluessel or VeroeffentlichtSchluessel)) o[k] = Wurzel[k]?.DeepClone();
        return o;
    }

    /// <summary>Gibt es Mitarbeiter oder Planeinträge? (false = neuer, leerer Plan, z. B. auf einem neuen PC)</summary>
    public bool HatInhalt => Mitarbeiter.Any() || Plaene.Count > 0;

    // ----------------------------------------------------------------- Zugriffe
    public IEnumerable<Mitarbeiter> Mitarbeiter => Wurzel.Liste("employees").Objekte().Select(o => new Mitarbeiter(o));
    public IEnumerable<Dienstart> Dienstarten => Wurzel.Liste("shifts").Objekte().Select(o => new Dienstart(o));
    public IEnumerable<Abwesenheit> Abwesenheiten => Wurzel.Liste("absences").Objekte().Select(o => new Abwesenheit(o));

    public IEnumerable<Gruppenregel> Gruppenregeln =>
        (Wurzel["group_rules"] as JsonArray)?.Objekte().Select(o => new Gruppenregel(o)) ?? [];

    public Mitarbeiter? MitarbeiterMitId(string id) => Mitarbeiter.FirstOrDefault(m => m.Id == id);
    public Dienstart? DienstartMitCode(string code) => Dienstarten.FirstOrDefault(d => d.Code == code);

    /// <summary>plans["JJJJ-MM"] – Mitarbeiter-ID → Tag ("1".."31") → Kürzel.</summary>
    public JsonObject Plaene => Wurzel.Unterobjekt("plans");

    public static string MonatsSchluessel(int jahr, int monat) => $"{jahr:D4}-{monat:D2}";

    /// <summary>Eintrag eines Tages oder "".</summary>
    public string Eintrag(string monat, string mitarbeiterId, int tag) =>
        (Plaene[monat] as JsonObject)?[mitarbeiterId] is JsonObject tage ? tage.Text(tag.ToString()) : "";

    /// <summary>Eintrag setzen; leerer Code löscht den Tag.</summary>
    public void Setzen(string monat, string mitarbeiterId, int tag, string code)
    {
        var tage = Plaene.Unterobjekt(monat).Unterobjekt(mitarbeiterId);
        if (string.IsNullOrEmpty(code)) tage.Remove(tag.ToString());
        else tage[tag.ToString()] = code;
    }

    /// <summary>
    /// Monat für die Mitarbeiter freigeben: published[JJJJ-MM] = {zeit, von, versendet: false}. Das Portal legt daraufhin
    /// die Pläne als PDF ab und benachrichtigt die Mitarbeiter (plan_veroeffentlichen.py).
    /// </summary>
    public void Veroeffentlichen(string monat, string von, string? zeitUtc = null) =>
        Wurzel.Unterobjekt(VeroeffentlichtSchluessel)[monat] = new JsonObject
        {
            ["zeit"] = zeitUtc ?? DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["von"] = von,
            ["versendet"] = false,
        };

    // ----------------------------------------------------------------- Vermerke zur Arbeitszeit
    public IEnumerable<Arbeitszeitvermerk> Vermerke =>
        (Wurzel[VermerkSchluessel] as JsonArray)?.Objekte().Select(o => new Arbeitszeitvermerk(o)) ?? [];

    public Arbeitszeitvermerk? Vermerk(string mitarbeiterId, DateOnly tag, string eintrag)
    {
        var datum = tag.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Vermerke.FirstOrDefault(v => v.MitarbeiterId == mitarbeiterId && v.Datum == datum && v.Eintrag == eintrag);
    }

    /// <summary>Festhalten, dass die Planung den Eintrag trotz überschrittener Arbeitszeit gesetzt hat.</summary>
    public void Vermerken(string mitarbeiterId, DateOnly tag, string eintrag, string grund, string von)
    {
        if (Vermerk(mitarbeiterId, tag, eintrag) is { } alt) Wurzel.Liste(VermerkSchluessel).Remove(alt.Roh);
        Wurzel.Liste(VermerkSchluessel).Add(new JsonObject
        {
            ["emp"] = mitarbeiterId, ["datum"] = tag.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["code"] = eintrag,
            ["grund"] = grund, ["von"] = von, ["zeit"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        });
    }

    /// <summary>Vermerke entfernen, deren Eintrag nicht mehr so im Plan steht.</summary>
    public void VermerkeAufraeumen()
    {
        foreach (var v in Vermerke.ToList())
            if (v.Datum.Length != 10 || !int.TryParse(v.Datum[8..], out var tag) || Eintrag(v.Datum[..7], v.MitarbeiterId, tag) != v.Eintrag)
                Wurzel.Liste(VermerkSchluessel).Remove(v.Roh);
    }

    // ----------------------------------------------------------------- Standardwerte
    /// <summary>Neue Felder nachtragen.</summary>
    public void StandardsErgaenzen()
    {
        foreach (var k in new[] { "employees", "shifts", "absences" })
            if (Wurzel[k] is not JsonArray) Wurzel[k] = new JsonArray();
        foreach (var k in new[] { "plans", "month_shifts" })
            if (Wurzel[k] is not JsonObject) Wurzel[k] = new JsonObject();
        if (!Wurzel.ContainsKey("group_rules")) Wurzel["group_rules"] = null;

        foreach (var sh in Wurzel.Liste("shifts").Objekte())
            foreach (var k in new[] { "gruppe", "soll", "tage", "abdeckung", "std", "entlastet", "fs" })
                sh.Vorgabe(k, "");
        if (Wurzel["group_rules"] is null) Wurzel["group_rules"] = new JsonArray();
    }

    public static JsonArray StandardDienstarten()
    {
        (string code, string name, string start, string ende, string farbe)[] liste =
        [
            ("T1", "Frühdienst", "06:00", "14:00", "#FFE699"), ("T2", "Tagdienst", "08:00", "16:00", "#C9E4A8"),
            ("S1", "Spätdienst", "14:00", "22:00", "#F8CBAD"), ("N1", "Nachtdienst", "22:00", "06:00", "#9DC3E6"),
            ("f", "Frei", "", "", "#E7E6E6"), ("U", "Urlaub", "", "", "#F4B183"),
            ("k", "Krank", "", "", "#FF9999"), ("S", "Schule", "", "", "#D9D2E9"),
        ];
        var a = new JsonArray();
        foreach (var s in liste)
            a.Add(new JsonObject
            {
                ["code"] = s.code, ["name"] = s.name, ["start"] = s.start, ["end"] = s.ende, ["color"] = s.farbe,
                ["soll"] = "",
            });
        return a;
    }
}

/// <summary>Gemeinsame Basis: Zugriff auf ein JSON-Objekt mit Text-Feldern.</summary>
public abstract class JsonEintrag(JsonObject roh)
{
    public JsonObject Roh { get; } = roh;
    protected string Hole(string k) => Roh.Text(k);
    protected void Setze(string k, string? v) => Roh[k] = v ?? "";
    /// <summary>Ja/Nein-Felder werden gespeichert als "1" bzw. "".</summary>
    protected void SetzeJaNein(string k, bool v) => Roh[k] = v ? "1" : "";
}

/// <summary>Eintrag in employees.</summary>
public sealed class Mitarbeiter(JsonObject roh) : JsonEintrag(roh)
{
    public string Id { get => Hole("id"); set => Setze("id", value); }
    public string Name { get => Hole("name"); set => Setze("name", value); }
    public string Email { get => Hole("email"); set => Setze("email", value); }
    /// <summary>Rhythmus-Text, z. B. „T1 T1 f f“.</summary>
    public string Rhythmus { get => Hole("rhythm"); set => Setze("rhythm", value); }
    public string RhythmusStart { get => Hole("rhythm_start"); set => Setze("rhythm_start", value); }
    /// <summary>Erlaubte Dienstarten (leer = alle).</summary>
    public string Erlaubt { get => Hole("allowed"); set => Setze("allowed", value); }
    /// <summary>Wunschdienste (Komma/Leerzeichen getrennt).</summary>
    public string Wunsch { get => Hole("prefer"); set => Setze("prefer", value); }
    public string MinStd { get => Hole("min_std"); set => Setze("min_std", value); }
    public string MaxStd { get => Hole("max_std"); set => Setze("max_std", value); }
    public bool OhneRuhezeitPruefung { get => Roh.Wahr("no_rest"); set => SetzeJaNein("no_rest", value); }
    public bool Azubi { get => Roh.Wahr("azubi"); set => SetzeJaNein("azubi", value); }
    public bool OhneFuehrerschein { get => Roh.Wahr("no_license"); set => SetzeJaNein("no_license", value); }
}

/// <summary>Eintrag in shifts (Dienstart).</summary>
public sealed class Dienstart(JsonObject roh) : JsonEintrag(roh)
{
    public string Code { get => Hole("code"); set => Setze("code", value); }
    public string Name { get => Hole("name"); set => Setze("name", value); }
    public string Start { get => Hole("start"); set => Setze("start", value); }
    public string Ende { get => Hole("end"); set => Setze("end", value); }
    public string Farbe { get => Hole("color"); set => Setze("color", value); }
    /// <summary>Mindestbesetzung pro Tag ("" = keine Prüfung).</summary>
    public string Soll { get => Hole("soll"); set => Setze("soll", value); }
    public string Gruppe { get => Hole("gruppe"); set => Setze("gruppe", value); }
    /// <summary>Gültige Tage, z. B. „Mo-Fr“, „Sa,So“, „!ft“.</summary>
    public string Tage { get => Hole("tage"); set => Setze("tage", value); }
    public string Abdeckung { get => Hole("abdeckung"); set => Setze("abdeckung", value); }
    /// <summary>Feste Stundenzahl statt Start/Ende (z. B. Urlaub).</summary>
    public string Stunden { get => Hole("std"); set => Setze("std", value); }
    public bool Fuehrerschein { get => Roh.Wahr("fs"); set => SetzeJaNein("fs", value); }
    public string Entlastet { get => Hole("entlastet"); set => Setze("entlastet", value); }
    public bool HatZeiten => Start.Length > 0;
}

/// <summary>Eintrag in absences: Urlaub, krank, Schule … (ISO-Datum).</summary>
public sealed class Abwesenheit(JsonObject roh) : JsonEintrag(roh)
{
    public string Id { get => Hole("id"); set => Setze("id", value); }
    public string MitarbeiterId { get => Hole("emp"); set => Setze("emp", value); }
    public string Code { get => Hole("code"); set => Setze("code", value); }
    public string Von { get => Hole("von"); set => Setze("von", value); }
    public string Bis { get => Hole("bis"); set => Setze("bis", value); }
}

/// <summary>Eintrag in group_rules: mindestens so viele Personen aus der Gruppe.</summary>
public sealed class Gruppenregel(JsonObject roh) : JsonEintrag(roh)
{
    public string Gruppe { get => Hole("gruppe"); set => Setze("gruppe", value); }
    public string Soll { get => Hole("soll"); set => Setze("soll", value); }
    public string Tage { get => Hole("tage"); set => Setze("tage", value); }
}

/// <summary>Eintrag in work_notes: Dienst, den die Planung trotz überschrittener Arbeitszeitgrenze eingetragen hat.</summary>
public sealed class Arbeitszeitvermerk(JsonObject roh) : JsonEintrag(roh)
{
    public string MitarbeiterId => Hole("emp");
    /// <summary>JJJJ-MM-TT</summary>
    public string Datum => Hole("datum");
    public string Eintrag => Hole("code");
    public string Grund => Hole("grund");
    public string Von => Hole("von");
    /// <summary>JJJJ-MM-TT hh:mm</summary>
    public string Zeit => Hole("zeit");
}
