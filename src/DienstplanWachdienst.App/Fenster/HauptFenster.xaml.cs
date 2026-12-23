using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DienstplanWachdienst.Common.Wpf;
using DienstplanWachdienst.App.Seiten;
using DienstplanWachdienst.Core;
using DienstplanWachdienst.Core.Abgleich;

namespace DienstplanWachdienst.App.Fenster;

public partial class HauptFenster : Window
{
    private readonly AbgleichDialoge _dialoge;
    private bool _schliessenErlaubt;

    // Zeitgeber: Hochladen gebündelt, Sperre erneuern, Portal-Änderungen, Betrachter-Ansicht
    private readonly DispatcherTimer _hochladen = new();
    private readonly DispatcherTimer _herzschlag = new() { Interval = PlanAbgleich.Herzschlag };
    private readonly DispatcherTimer _portal = new();
    private readonly DispatcherTimer _betrachter = new() { Interval = PlanSitzung.BetrachterAktualisieren };

    private static PlanSitzung S => App.Sitzung;

    /// <summary>Seiten der Seitenleiste.</summary>
    public enum Seite { Plan, Mitarbeiter, Dienstarten, Abwesenheiten, Zeiten, Dokumente, Einstellungen }

    /// <summary>Angezeigter Planmonat (bleibt beim Seitenwechsel erhalten).</summary>
    public (int Jahr, int Monat) PlanMonat { get; set; } = (DateTime.Today.Year, DateTime.Today.Month);

    public HauptFenster()
    {
        InitializeComponent();
        _dialoge = new AbgleichDialoge(this, S);
        VersionText.Text = "Version " + Programm.Version;
        GroesseWiederherstellen();
        DesignKnopfBeschriften();
        NavPlan.IsChecked = true;

        _hochladen.Tick += async (_, _) => { _hochladen.Stop(); await HochladenAsync(); };
        _herzschlag.Tick += async (_, _) => await S.HerzschlagAsync();
        _portal.Tick += async (_, _) => { _portal.Interval = PlanAbgleich.PortalAbfrage; await S.PortalAbrufAsync(); };
        _betrachter.Tick += async (_, _) =>
        {
            if (S.Lokal.AbgleichAn && S.Lokal.NurAnsehen) await VerbindenAsync();
        };
        S.ZustandGeaendert += AbgleichAnzeigen;
        S.SperreVerloren += text => Dispatcher.BeginInvoke(() => { ZeitgeberAnhalten(); _dialoge.FehlerMelden(text); });
        S.PlanGeaendert += () => Dispatcher.BeginInvoke(new Action(Neuzeichnen));
        AbgleichAnzeigen();

        Closing += Fenster_Closing;
        ContentRendered += async (_, _) =>
        {
            if (App.StartHinweis is { } h)
                MessageBox.Show(this, h, Programm.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            if (S.Lokal.AbgleichAn) await VerbindenAsync();
        };
    }

    private void Navigation_Checked(object sender, RoutedEventArgs e)
    {
        if (Inhalt is null) return; // während InitializeComponent
        if (Inhalt.Content is IDisposable alt) alt.Dispose();
        UserControl seite = sender switch
        {
            _ when sender == NavPlan => new DienstplanSeite(this),
            _ when sender == NavMitarbeiter => new MitarbeiterSeite(this),
            _ when sender == NavSchichten => new DienstartenSeite(this),
            _ when sender == NavAbwesenheiten => new AbwesenheitenSeite(this),
            _ when sender == NavZeiten => new SollIstSeite(this),
            _ when sender == NavDokumente => new DokumenteSeite(),
            _ => new EinstellungenSeite(this),
        };
        Inhalt.Content = seite;
    }

    /// <summary>Zu einer Seite der Seitenleiste wechseln.</summary>
    public void SeiteZeigen(Seite seite) =>
        (seite switch
        {
            Seite.Mitarbeiter => NavMitarbeiter,
            Seite.Dienstarten => NavSchichten,
            Seite.Abwesenheiten => NavAbwesenheiten,
            Seite.Zeiten => NavZeiten,
            Seite.Dokumente => NavDokumente,
            Seite.Einstellungen => NavEinstellungen,
            _ => NavPlan,
        }).IsChecked = true;

    /// <summary>Aktuelle Seite nach einer Planänderung neu aufbauen.</summary>
    private void Neuzeichnen() => (Inhalt.Content as IPlanAnzeige)?.Neuzeichnen();

    // ----------------------------------------------------------------- Gemeinsamer Plan
    private void AbgleichAnzeigen()
    {
        var (farbe, titel, wert) = S.Anzeige switch
        {
            PlanAnzeige.NurDieserPc => ("Dw.TextGedimmt", "Speicherort:", "Nur dieser PC"),
            PlanAnzeige.DuBearbeitest => ("Dw.Ok", "Gemeinsamer Plan (Nextcloud):", "Du bearbeitest"),
            PlanAnzeige.NurAnsehen => ("Dw.Warnung", "Gemeinsamer Plan (Nextcloud):", "Nur ansehen"),
            PlanAnzeige.Gesperrt => ("Dw.Warnung", "Gemeinsamer Plan (Nextcloud):", "Nur lesen – gesperrt"),
            PlanAnzeige.NichtErreichbar => ("Dw.Alarm", "Gemeinsamer Plan (Nextcloud):", "Nextcloud nicht erreichbar"),
            _ => ("Dw.TextGedimmt", "Gemeinsamer Plan (Nextcloud):", "verbinde …"),
        };
        AbgleichMarke.SetResourceReference(Border.BackgroundProperty, farbe);
        AbgleichTitel.Text = titel;
        AbgleichWert.Text = wert;
        var fehler = new[] { "FEHLER", "fehlgeschlagen", "nicht erreichbar" }.Any(S.StatusText.Contains);
        StatusZeile.Text = S.StatusText.Length > 0 ? S.StatusText : "Bereit";
        StatusZeile.SetResourceReference(TextBlock.ForegroundProperty, fehler ? "Dw.Alarm" : "Dw.TextGedimmt");
        Title = S.NurLesen ? $"{Programm.Name} {Programm.Version} – NUR LESEN ({S.NurLesenGrund})" : $"{Programm.Name} {Programm.Version}";
        NavZeiten.Visibility = NavDokumente.Visibility = S.PortalAn ? Visibility.Visible : Visibility.Collapsed;
        if (!S.PortalAn && (NavZeiten.IsChecked == true || NavDokumente.IsChecked == true)) NavPlan.IsChecked = true;
        AktualisierenKnopf.Visibility = S.Lokal.AbgleichAn && !S.AbgleichAktiv ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Mit dem gemeinsamen Plan verbinden und die Zeitgeber passend starten.</summary>
    public async Task VerbindenAsync(bool ersterAbgleich = false)
    {
        ZeitgeberAnhalten();
        if (!await S.VerbindenAsync(_dialoge, _dialoge.FehlerMelden, ersterAbgleich))
        {
            _schliessenErlaubt = true; // „Abbrechen = Programm beenden“ bei fremder Sperre
            Close();
            return;
        }
        if (S.MailGeaendert) { S.MailGeaendert = false; PlanGespeichert(); }   // Adressen aus dem Portal übernommen
        ZeitgeberStarten();
    }

    private void ZeitgeberAnhalten()
    {
        _hochladen.Stop();
        _herzschlag.Stop();
        _portal.Stop();
        _betrachter.Stop();
    }

    private void ZeitgeberStarten()
    {
        if (S.AbgleichAktiv)
        {
            _herzschlag.Start();
            _portal.Interval = PlanSitzung.ErsterPortalAbruf;
            _portal.Start();   // tut nichts, solange die Portal-Verbindung aus ist
        }
        else if (S.Lokal.AbgleichAn && S.Lokal.NurAnsehen)
        {
            _betrachter.Start();
        }
    }

    /// <summary>Nach jeder Änderung am Plan aufrufen: lokal speichern, Hochladen gebündelt einplanen.</summary>
    public void PlanGespeichert()
    {
        if (!S.Gespeichert()) return;
        _hochladen.Stop();
        _hochladen.Interval = PlanSitzung.HochladenNach;
        _hochladen.Start();
    }

    private async Task<bool> HochladenAsync()
    {
        var ok = await S.HochladenAsync();
        if (!ok)
        {
            _hochladen.Interval = PlanSitzung.HochladenNeuVersuch;
            _hochladen.Start();
        }
        return ok;
    }

    /// <summary>Einstellungen speichern und Abgleich ein-/ausschalten.</summary>
    public async Task EinstellungenAnwendenAsync(bool warAn, bool warBetrachter, bool nurSpeichern = false,
        bool gemeinsameGeaendert = false)
    {
        if (nurSpeichern)
        {
            await S.EinstellungenWeitergebenAsync(gemeinsameGeaendert);
            AbgleichAnzeigen();
            return;
        }
        ZeitgeberAnhalten();
        if (!await S.EinstellungenUebernehmenAsync(warAn, warBetrachter, _dialoge, _dialoge.FehlerMelden, gemeinsameGeaendert))
        {
            _schliessenErlaubt = true;
            Close();
            return;
        }
        ZeitgeberStarten();
        AbgleichAnzeigen();
    }

    private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await AktualisierenAsync();

    /// <summary>Plan von der Nextcloud neu laden.</summary>
    public async Task AktualisierenAsync()
    {
        ZeitgeberAnhalten();
        var text = await S.AktualisierenAsync(_dialoge, _dialoge.FehlerMelden);
        ZeitgeberStarten();
        if (text is not null) MessageBox.Show(this, text, "Aktualisieren", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Wie on_close: Änderungen hochladen, Sperre freigeben, dann erst schließen.</summary>
    private async void Fenster_Closing(object? sender, CancelEventArgs e)
    {
        GroesseMerken();
        if (_schliessenErlaubt || !S.AbgleichAktiv) return;
        e.Cancel = true;
        IsEnabled = false;
        ZeitgeberAnhalten();
        var weiter = await S.SchliessenAsync(() => _dialoge.TrotzdemAsync(
            "Die letzten Änderungen konnten nicht auf Nextcloud gespeichert werden (sie liegen nur lokal).\n\nTrotzdem beenden?"));
        IsEnabled = true;
        if (!weiter)
        {
            ZeitgeberStarten();
            return;
        }
        _schliessenErlaubt = true;
        Close();
    }

    /// <summary>Alle Seiten einmal aufbauen und beenden (Prüfung nach dem Bauen).</summary>
    public void Startprobe()
    {
        S.Lokal.PortalAn = S.Lokal.AbgleichAn = true;   // auch die Portal-Seiten aufbauen; wird nicht gespeichert
        foreach (var s in Enum.GetValues<Seite>()) SeiteZeigen(s);
        UpdateLayout();
        Close();
    }

    // ----------------------------------------------------------------- Design und Fenstergröße
    private void Design_Click(object sender, RoutedEventArgs e)
    {
        Design.Umschalten(Application.Current);
        App.EinstellungenSpeichern();
        DesignKnopfBeschriften();
        Neuzeichnen();
    }

    private void DesignKnopfBeschriften()
    {
        var hell = Design.Aktuell == Farbschema.Hell;
        var inhalt = new StackPanel { Orientation = Orientation.Horizontal };
        inhalt.Children.Add(Symbole.Icon(hell ? "mond" : "sonne", 16, "Dw.KopfzeileText"));
        inhalt.Children.Add(new TextBlock { Text = hell ? "Dunkel" : "Hell", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DesignKnopf.Content = inhalt;
    }

    private void GroesseWiederherstellen()
    {
        var e = App.Einstellungen;
        if (e.Breite is > 0 && e.Hoehe is > 0)
        {
            Width = Math.Min(e.Breite.Value, SystemParameters.WorkArea.Width);
            Height = Math.Min(e.Hoehe.Value, SystemParameters.WorkArea.Height);
        }
        if (e.Maximiert) WindowState = WindowState.Maximized;
    }

    private void GroesseMerken()
    {
        var e = App.Einstellungen;
        e.Maximiert = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            e.Breite = ActualWidth;
            e.Hoehe = ActualHeight;
        }
        App.EinstellungenSpeichern();
    }
}
