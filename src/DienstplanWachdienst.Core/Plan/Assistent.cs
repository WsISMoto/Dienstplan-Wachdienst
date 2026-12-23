using System.Text.Json.Nodes;
using Google.OrTools.LinearSolver;
using DienstplanWachdienst.Core.Daten;
using Dienste = System.Collections.Generic.Dictionary<string, System.Text.Json.Nodes.JsonObject>;

namespace DienstplanWachdienst.Core.Plan;

/// <summary>Ein Vorschlag des Planungsassistenten: Mitarbeiter, Tag, bisheriger und neuer Eintrag.</summary>
public sealed record Vorschlag(string Eid, int Tag, string Vorher, string Neu, bool Beifahrer);

/// <summary>Ergebnis des Planungsassistenten.</summary>
public sealed record AssistentErgebnis(List<Vorschlag> Vorschlaege, List<Luecke> LueckenVorher, List<Luecke> LueckenNachher,
    bool Ok, Plandaten Danach, double Zielwert, string Loeser, int Variablen = 0, int Zeilen = 0);

/// <summary>
/// Kleines gemischt-ganzzahliges Modell. Gelöst wird mit Google OR-Tools (offline, im Programm
/// enthalten); bevorzugt HiGHS, sonst SCIP oder CBC.
/// </summary>
public sealed class Mip
{
    public const double Unendlich = 1e30;

    private readonly List<(double Lb, double Ub, double Kosten, bool Ganz)> _vars = [];
    private readonly List<(double Lo, double Hi, Dictionary<int, double> Koef)> _zeilen = [];

    public int Variablen => _vars.Count;
    public int Zeilen => _zeilen.Count;

    public int Var(double kosten = 0, double lb = 0, double ub = 1, bool ganzzahlig = true)
    {
        _vars.Add((lb, ub, kosten, ganzzahlig));
        return _vars.Count - 1;
    }

    /// <summary>Nebenbedingung lo ≤ Σ koef·x ≤ hi; Koeffizienten 0 fallen weg, leere Zeilen auch.</summary>
    public void Zeile(Dictionary<int, double> koef, double lo = -Unendlich, double hi = Unendlich)
    {
        var k = koef.Where(kv => kv.Value != 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (k.Count > 0) _zeilen.Add((lo, hi, k));
    }

    private static double Grenze(double v) => v >= Unendlich ? double.PositiveInfinity : v <= -Unendlich ? double.NegativeInfinity : v;

    /// <summary>Lösen: Werte der Variablen (null = keine Lösung), Zielwert und verwendeter Löser.</summary>
    public (double[]? Werte, double Ziel, string Loeser) Loesen(int sekunden = 30)
    {
        if (_vars.Count == 0) return ([], 0, "");
        string name = "";
        Solver? s = null;
        foreach (var n in new[] { "HIGHS", "SCIP", "CBC" })
        {
            s = Solver.CreateSolver(n);
            if (s is not null)
            {
                name = n;
                break;
            }
        }
        if (s is null) throw new InvalidOperationException("Kein Optimierer (OR-Tools) verfügbar.");
        using (s)
        {
            var x = new Variable[_vars.Count];
            for (var i = 0; i < _vars.Count; i++)
            {
                var (lb, ub, _, ganz) = _vars[i];
                x[i] = ganz ? s.MakeIntVar(Grenze(lb), Grenze(ub), "") : s.MakeNumVar(Grenze(lb), Grenze(ub), "");
            }
            foreach (var (lo, hi, koef) in _zeilen)
            {
                var c = s.MakeConstraint(Grenze(lo), Grenze(hi));
                foreach (var (i, v) in koef) c.SetCoefficient(x[i], v);
            }
            var ziel = s.Objective();
            for (var i = 0; i < _vars.Count; i++) ziel.SetCoefficient(x[i], _vars[i].Kosten);
            ziel.SetMinimization();
            s.SetTimeLimit(sekunden * 1000L);
            using var p = new MPSolverParameters();
            p.SetDoubleParam(MPSolverParameters.DoubleParam.RELATIVE_MIP_GAP, 0.0);
            var status = s.Solve(p);
            if (status is not (Solver.ResultStatus.OPTIMAL or Solver.ResultStatus.FEASIBLE)) return (null, 0, name);
            return (x.Select(v => v.SolutionValue()).ToArray(), ziel.Value(), name);
        }
    }
}

public sealed partial class Planlogik
{
    public const double WunschBonus = 8;   // PREFER_BONUS: so viel günstiger ist ein Wunschdienst (normaler Dienst kostet 20)

    /// <summary>Stundenziel eines Azubis: Mindeststunden (sonst 160) anteilig für die Tage ohne Schule/Urlaub/krank.</summary>
    public double AzubiZiel(JsonObject emp, int y, int m)
    {
        var basis = Stundengrenzen(emp).Min ?? AzubiStunden;
        var nd = DateTime.DaysInMonth(y, m);
        var frei = Enumerable.Range(1, nd).Count(d => AbwesenheitCode(Id(emp), new DateOnly(y, m, d)) is not { Length: > 0 }
                                                      && !Ausgeschieden(emp, new DateOnly(y, m, d)));
        return basis * frei / nd;
    }

    /// <summary>Stunden Ruhe zwischen Schicht a (Tag da) und b (Tag db); null ohne Uhrzeit.</summary>
    private static double? RuheLuecke(JsonObject? a, DateOnly da, JsonObject? b, DateOnly db)
    {
        var ta = a is null ? null : Zeiten(a, da);
        var tb = b is null ? null : Zeiten(b, db);
        if (ta is null || tb is null) return null;
        return (tb.Value.Beginn - ta.Value.Ende).Ticks / 10 / 1e6 / 3600;
    }

    /// <summary>
    /// Planungsassistent: schließt Besetzungslücken, ohne vorhandene Einträge zu ändern, und füllt Azubis
    /// auf ihr Stundenziel auf. Belegt nur leere Tage der gewählten Mitarbeiter mit ihren erlaubten Dienstarten.
    /// Harte Regeln: Rhythmus (ohne Rhythmus 4 Tage Arbeit / 2 frei), Ruhezeit, nie mehr Fahrer als das Soll, ohne
    /// Führerschein nur als Beifahrer neben einem Fahrer, Höchststunden bei Azubis. Weiche Regeln (Kosten): Lücken,
    /// Höchststunden, Azubis bei Lücken zuletzt, Mindeststunden und Azubi-Stundenziel.
    /// Ändert die Daten nicht – <see cref="AssistentErgebnis.Danach"/> ist eine Kopie mit den Vorschlägen.
    /// </summary>
    public AssistentErgebnis Assistent(int y, int m, IReadOnlySet<string> ids, int sekunden = 30)
    {
        var key = Key(y, m);
        var nd = DateTime.DaysInMonth(y, m);
        var shifts = Dienstarten(key);
        var plan = Ansicht(MonatJson(key));
        var rules = Gruppenregeln.Where(r => Regeln.IstZahl(r.Text("soll"))).ToList();
        var ruleGroups = rules.Select(r => r.Text("gruppe")).ToHashSet();
        var useful = shifts.Where(kv => kv.Value.Wahr("start") && (Regeln.IstZahl(kv.Value.Text("soll"))
                                                                   || ruleGroups.Contains(kv.Value.Text("gruppe"))))
            .Select(kv => kv.Key).ToHashSet();
        var dates = Enumerable.Range(1, nd).ToDictionary(d => d, d => new DateOnly(y, m, d));
        var shCache = new Dictionary<string, Dienste>();

        JsonObject? ShiftOn(DateOnly date, string code)
        {
            var k = Key(date);
            if (!shCache.TryGetValue(k, out var ds)) shCache[k] = ds = Dienstarten(k);
            var s = Hole(ds, code);
            return s is not null && s.Wahr("start") ? s : null;
        }

        var cnt = new Dictionary<(string, int), int>();   // vorhandene Fahrer je (Kürzel, Tag) – Beifahrer zählen nicht
        foreach (var tage in FahrerPlan(plan, shifts).Values)
            foreach (var (k, e) in tage)
                foreach (var c in Teile(e))
                    if (Regeln.IstZahl(k) && int.TryParse(k, out var t))
                        cnt[(c, t)] = cnt.GetValueOrDefault((c, t)) + 1;
        int Cnt(string c, int d) => cnt.GetValueOrDefault((c, d));
        var prev = VortagesBesetzung(y, m);
        var gcount = new Dictionary<(string, int), int>();
        foreach (var ((c, d), n) in cnt)
        {
            var g = Hole(shifts, c)?.Text("gruppe") ?? "";
            if (g.Length > 0) gcount[(g, d)] = gcount.GetValueOrDefault((g, d)) + n;
        }

        var mip = new Mip();
        var x = new List<((string Eid, int D, string C) K, int V)>();
        var role = new Dictionary<(string, int, string), bool>();       // true = Beifahrer
        var emps = Mitarbeiter.Where(e => ids.Contains(Id(e))).ToList();
        foreach (var e in emps)
        {
            var cand = Arbeitsschichten(e);
            if (cand.Count == 0) continue;
            var (azubi, noLic) = (e.Wahr("azubi"), e.Wahr("no_license"));
            var own = plan.GetValueOrDefault(Id(e));
            var prefer = Wunschdienste(e);
            foreach (var (d, date) in dates)
            {
                if (AbwesenheitCode(Id(e), date) is { Length: > 0 } || Get(own, d.ToString()).Length > 0) continue;
                if (Ausgeschieden(e, date)) continue;   // nach dem letzten Arbeitstag nie einplanen
                var rd = RhythmusTag(e, date);
                List<string> codes;
                if (rd is null || rd == Regeln.Arbeit) codes = cand;
                else if (cand.Contains(rd)) codes = [rd];
                else continue;   // laut Rhythmus frei -> nie belegen
                foreach (var c in codes)
                {
                    var s = shifts[c];
                    if (!Vorgesehen(s, date)) continue;
                    var bf = noLic && BrauchtFuehrerschein(s);
                    if (bf)
                    {
                        if (!azubi && (Stundengrenzen(e).Min ?? 0) == 0) continue;   // Beifahrer nur, wo es Stunden bringen soll
                    }
                    else
                    {
                        if (!useful.Contains(c)) continue;
                        if (Regeln.IstZahl(s.Text("soll")) && Cnt(c, d) >= ZahlAus(s.Text("soll"))) continue;
                    }
                    // Ruhezeit zu festen Nachbartagen (auch über den Monatswechsel)
                    var bad = false;
                    if (!e.Wahr("no_rest"))
                        foreach (var (nb, before) in new[] { (date.AddDays(-1), true), (date.AddDays(1), false) })
                        {
                            var other = ShiftOn(nb, RandCode(Id(e), nb, before));
                            if (other is null) continue;
                            var gap = before ? RuheLuecke(other, nb, s, date) : RuheLuecke(s, date, other, nb);
                            if (gap is not null && gap < Ruhezeit) bad = true;
                        }
                    if (bad) continue;
                    var v = mip.Var(20 + (azubi && !bf ? 45 : 0) - (prefer.Contains(c) ? WunschBonus : 0));
                    x.Add(((Id(e), d, c), v));
                    role[(Id(e), d, c)] = bf;
                }
            }
        }

        var by = new Dictionary<(int, string), List<int>>();
        var bfBy = new Dictionary<(int, string), List<int>>();
        foreach (var ((eid, d, c), v) in x)
        {
            var ziel = role[(eid, d, c)] ? bfBy : by;
            if (!ziel.TryGetValue((d, c), out var l)) ziel[(d, c)] = l = [];
            l.Add(v);
        }

        Dictionary<int, double> New(int d, IEnumerable<string> codes)
        {
            var aus = new Dictionary<int, double>();
            foreach (var c in codes)
                foreach (var v in by.GetValueOrDefault((d, c)) ?? []) aus[v] = 1;
            return aus;
        }

        // Beifahrer nur neben einem Fahrer derselben Schicht (vorhanden oder neu)
        foreach (var ((d, c), vs) in bfBy)
        {
            var coefs = vs.ToDictionary(v => v, _ => 1.0);
            foreach (var v in by.GetValueOrDefault((d, c)) ?? []) coefs[v] = -1;
            mip.Zeile(coefs, hi: Cnt(c, d));
        }

        foreach (var e in emps)
        {
            var eid = Id(e);
            var mine = x.Where(t => t.K.Eid == eid).ToList();
            if (mine.Count == 0) continue;

            (int Fest, Dictionary<int, double> Var) WorkOn(DateOnly date)
            {
                if (date.Year == y && date.Month == m && mine.Any(k => k.K.D == date.Day))
                    return (0, mine.Where(k => k.K.D == date.Day).ToDictionary(k => k.V, _ => 1.0));
                return (RandCode(eid, date, false).Length > 0 ? 1 : 0, []);
            }

            foreach (var d in dates.Keys)
                mip.Zeile(mine.Where(k => k.K.D == d).ToDictionary(k => k.V, _ => 1.0), hi: 1);
            if (!e.Wahr("no_rest"))
                foreach (var ((_, d, c), v) in mine)
                    foreach (var ((_, d2, c2), v2) in mine)
                        if (d2 == d + 1)
                        {
                            var gap = RuheLuecke(shifts[c], dates[d], shifts[c2], dates[d2]);
                            if (gap is not null && gap < Ruhezeit) mip.Zeile(new() { [v] = 1, [v2] = 1 }, hi: 1);
                        }
            if (RhythmusTag(e, dates[1]) is null && !e.Wahr("rhythm"))
            {
                // ohne Rhythmus: 4 Tage Arbeit / 2 Tage frei – höchstens 4 am Stück, kein einzelner freier Tag dazwischen
                var first = dates[1];
                var span = Enumerable.Range(-MaxAmStueck - 1, nd + 2 * MaxAmStueck + 2).Select(i => first.AddDays(i)).ToList();
                var w = span.ToDictionary(day => day, WorkOn);
                for (var i = 0; i < span.Count - MaxAmStueck; i++)
                {
                    var coefs = new Dictionary<int, double>();
                    var fixedN = 0;
                    foreach (var day in span.Skip(i).Take(MaxAmStueck + 1))
                    {
                        var (f, cf) = w[day];
                        fixedN += f;
                        foreach (var (k, v) in cf) coefs[k] = v;
                    }
                    if (coefs.Count > 0) mip.Zeile(coefs, hi: Math.Max(0, MaxAmStueck - fixedN));
                }
                for (var i = 1; i < span.Count - 1; i++)
                {
                    var (a, mid, b) = (span[i - 1], span[i], span[i + 1]);
                    if (AbwesenheitCode(eid, mid) is { Length: > 0 }) continue;   // Schule/Urlaub dazwischen ist kein „freier Tag“
                    var (fa, ca) = w[a];
                    var (fm, cm) = w[mid];
                    var (fb, cb) = w[b];
                    if (ca.Count == 0 && cm.Count == 0 && cb.Count == 0) continue;
                    var coefs = new Dictionary<int, double>(ca);
                    foreach (var v in cb.Keys) coefs[v] = coefs.GetValueOrDefault(v) + 1;
                    foreach (var v in cm.Keys) coefs[v] = coefs.GetValueOrDefault(v) - 1;
                    mip.Zeile(coefs, hi: 1 - fa - fb + fm);
                    // möglichst keine einzelnen Arbeitstage: lieber ganze Blöcke
                    if (cm.Count > 0 && mid.Month == m)
                    {
                        var iso = mip.Var(25, ub: 1, ganzzahlig: false);
                        var c2 = cm.Keys.ToDictionary(v => v, _ => 1.0);
                        foreach (var v in ca.Keys) c2[v] = c2.GetValueOrDefault(v) - 1;
                        foreach (var v in cb.Keys) c2[v] = c2.GetValueOrDefault(v) - 1;
                        c2[iso] = -1;
                        mip.Zeile(c2, hi: fa + fb);
                    }
                }
            }
            // Stunden
            var hours = MonatsStunden(eid, y, m);
            var (mn, mx) = Stundengrenzen(e);
            var hrs = mine.ToDictionary(k => k.V, k => Regeln.Stunden(shifts[k.K.C]));
            if (mx is not null)
            {
                if (e.Wahr("azubi")) mip.Zeile(hrs, hi: Math.Max(0.0, mx.Value - hours));
                else
                {
                    var over = mip.Var(50, ub: Mip.Unendlich, ganzzahlig: false);
                    mip.Zeile(new Dictionary<int, double>(hrs) { [over] = -1 }, hi: mx.Value - hours);
                }
            }
            var (goal, perH) = e.Wahr("azubi") ? (AzubiZiel(e, y, m), 5.0) : (mn, 2.0);
            if (!e.Wahr("azubi") && goal is not null && Austritt(e) is { } aus && aus < dates[nd])   // scheidet im Monat aus
                goal = aus < dates[1] ? 0 : goal * aus.Day / nd;
            if (goal is not null && hours < goal)
            {
                var lo = mip.Var(perH, ub: Mip.Unendlich, ganzzahlig: false);
                mip.Zeile(new Dictionary<int, double>(hrs) { [lo] = 1 }, lo: goal.Value - hours);
            }
        }

        // Besetzung: Soll je Dienstart (mit Gruppe und „Abgedeckt durch“) und Gruppenregeln; nie mehr Fahrer als nötig
        var gruppen = shifts.Values.Select(s => s.Text("gruppe")).Where(g => g.Length > 0).Distinct().ToList();
        foreach (var (d, date) in dates)
        {
            var zc = new Dictionary<string, Dictionary<int, double>>();   // Entlastung: je besetzter entlastender Schicht darf eine fehlen
            foreach (var (r, s) in shifts)
            {
                var k = Cnt(r, d);
                if (k == 0) continue;
                var rl = EntlastungsCodes(s).Where(c => useful.Contains(c) && Regeln.IstZahl(shifts[c].Text("soll"))
                                                        && Benoetigt(shifts[c], date)).ToList();
                if (rl.Count == 0) continue;
                var zs = rl.Distinct().ToDictionary(c => c, _ => mip.Var(0, ub: 1, ganzzahlig: false));
                mip.Zeile(zs.Values.ToDictionary(v => v, _ => 1.0), hi: k);
                foreach (var (c, v) in zs)
                {
                    if (!zc.TryGetValue(c, out var z)) zc[c] = z = [];
                    z[v] = 1;
                }
            }
            foreach (var (c, s) in shifts)
            {
                if (!useful.Contains(c)) continue;
                var newC = New(d, [c]);
                int? soll = Regeln.IstZahl(s.Text("soll")) ? ZahlAus(s.Text("soll")) : null;
                if (soll is not null && newC.Count > 0) mip.Zeile(newC, hi: Math.Max(0, soll.Value - Cnt(c, d)));
                if (soll is null || !Benoetigt(s, date)) continue;
                var sl = soll.Value;
                double konst = Cnt(c, d);
                var coefs = new Dictionary<int, double>(newC);
                var g = s.Text("gruppe");
                if (g.Length > 0)
                    foreach (var (c2, s2) in shifts)
                        if (c2 != c && s2.Text("gruppe") == g)
                        {
                            konst += sl * Cnt(c2, d);
                            foreach (var v in New(d, [c2]).Keys) coefs[v] = coefs.GetValueOrDefault(v) + sl;
                        }
                foreach (var cc in AbdeckungsCodes(s))
                {
                    var j = d - AbdeckungVersatz(shifts, c, cc);
                    if (j >= 1)
                    {
                        konst += sl * Cnt(cc, j);
                        foreach (var v in New(j, [cc]).Keys) coefs[v] = coefs.GetValueOrDefault(v) + sl;
                    }
                    else konst += sl * prev.GetValueOrDefault(cc);
                }
                foreach (var v in (zc.GetValueOrDefault(c) ?? []).Keys) coefs[v] = coefs.GetValueOrDefault(v) + sl;
                if (konst >= sl) continue;
                var u = mip.Var(1000, ub: sl, ganzzahlig: false);
                coefs[u] = 1;
                mip.Zeile(coefs, lo: sl - konst);
            }
            foreach (var g in gruppen)
            {
                var members = shifts.Where(kv => kv.Value.Text("gruppe") == g && useful.Contains(kv.Key)).Select(kv => kv.Key).ToList();
                var newG = New(d, members);
                if (newG.Count == 0) continue;
                var passend = rules.Where(r => r.Text("gruppe") == g && Vorgesehen(r.Text("tage"), date)).ToList();
                var need = passend.Count > 0 ? passend.Max(r => ZahlAus(r.Text("soll"))) : 1;
                var have = gcount.GetValueOrDefault((g, d));
                mip.Zeile(newG, hi: Math.Max(0, need - have));
                foreach (var r in passend)
                {
                    var soll = ZahlAus(r.Text("soll"));
                    if (have >= soll) continue;
                    var u = mip.Var(1000, ub: soll, ganzzahlig: false);
                    var coefs = new Dictionary<int, double>(newG);
                    foreach (var c in members)
                        foreach (var v in (zc.GetValueOrDefault(c) ?? []).Keys) coefs[v] = 1;
                    coefs[u] = 1;
                    mip.Zeile(coefs, lo: soll - have);
                }
            }
        }

        var vorher = Luecken(y, m);
        var (sol, zielwert, loeser) = x.Count > 0 ? mip.Loesen(sekunden) : ([], 0, "");
        if (sol is null) return new AssistentErgebnis([], vorher, vorher, false, Daten, 0, loeser, mip.Variablen, mip.Zeilen);
        var aenderungen = x.Where(t => sol[t.V] > 0.5)
            .Select(t => new Vorschlag(t.K.Eid, t.K.D, Get(plan.GetValueOrDefault(t.K.Eid), t.K.D.ToString()), t.K.C, role[t.K]))
            .OrderBy(v => v.Tag).ThenBy(v => v.Eid, StringComparer.Ordinal).ToList();
        var test = Daten.Kopie();
        foreach (var v in aenderungen) test.Setzen(key, v.Eid, v.Tag, v.Neu);
        var nachher = new Planlogik(test, Feiertage, Ruhezeit).Luecken(y, m);
        return new AssistentErgebnis(aenderungen, vorher, nachher, true, test, zielwert, loeser, mip.Variablen, mip.Zeilen);
    }
}
