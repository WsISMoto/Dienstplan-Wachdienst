using System.IO;
using System.Windows;
using System.Windows.Controls;
using DienstplanWachdienst.App.Fenster;
using DienstplanWachdienst.Core;
using DienstplanWachdienst.Core.Abgleich;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.App.Seiten;

/// <summary>Einstellungen: für alle PCs (Allgemein, Mail) und nur für diesen PC (Zugang, Abgleich).</summary>
public partial class EinstellungenSeite : UserControl
{
    private readonly HauptFenster _fenster;
    private LokaleDaten L => App.Sitzung.Lokal;

    public EinstellungenSeite(HauptFenster fenster)
    {
        _fenster = fenster;
        InitializeComponent();
        Bundesland.ItemsSource = LokaleDaten.Bundeslaender;
        SmtpSicherheit.ItemsSource = new[] { "SSL", "STARTTLS", "keine" };
        ArbeitszeitRegel.ItemsSource = new[] { "Gesetz: 6 Monate, bei Nachtdienst 1 Monat", "Tarifvertrag: 12 Monate" };
        Fuellen();
        // Kommen beim Verbinden neue Einstellungen von der Nextcloud, die Felder nachziehen
        Action neu = () => Dispatcher.BeginInvoke(new Action(Fuellen));
        Loaded += (_, _) => App.Sitzung.EinstellungenGeaendert += neu;
        Unloaded += (_, _) => App.Sitzung.EinstellungenGeaendert -= neu;
    }

    /// <summary>Felder, die für alle PCs gelten (kommen über die Nextcloud vom bearbeitenden PC).</summary>
    private Control[] GemeinsameFelder =>
        [Firma, Bundesland, ExtraTage, Ruhezeit, ArbeitszeitRegel, ChefMail, SmtpHost, SmtpPort, SmtpSicherheit, SmtpBenutzer, Absender, Betreff, MailText, PortalAn];

    private void Fuellen()
    {
        var betrachter = L.AbgleichAn && L.NurAnsehen;
        foreach (var f in GemeinsameFelder) f.IsEnabled = !betrachter;
        GemeinsamHinweis.Text = !L.AbgleichAn
            ? "Mit „Plan auf Nextcloud speichern“ gelten Allgemein und Mail für alle PCs (außer den Kennwörtern)."
            : betrachter
                ? "Allgemein und Mail kommen beim Verbinden automatisch vom bearbeitenden PC (Nextcloud) – hier nur Ansicht."
                : "Allgemein und Mail gelten für alle PCs: Beim Speichern gehen sie auf die Nextcloud, die anderen PCs übernehmen sie beim Verbinden. Kennwörter bleiben auf diesem PC.";
        Firma.Text = L.Firma;
        Bundesland.SelectedItem = L.Bundesland;
        ExtraTage.Text = L.ExtraFeiertage;
        Ruhezeit.Text = L.Ruhezeit;
        ArbeitszeitRegel.SelectedIndex = L.ArbeitszeitTarif ? 1 : 0;
        ChefMail.Text = L.ChefMail;
        SmtpHost.Text = L.SmtpHost;
        SmtpPort.Text = L.SmtpPort;
        SmtpSicherheit.SelectedItem = L.SmtpSicherheit;
        SmtpBenutzer.Text = L.SmtpBenutzer;
        SmtpPasswort.Password = L.SmtpPasswort;
        Absender.Text = L.Absender;
        Betreff.Text = L.Betreff;
        MailText.Text = L.MailText;
        NcUrl.Text = L.NcUrl;
        NcBenutzer.Text = L.NcBenutzer;
        NcPasswort.Password = L.NcPasswort;
        AbgleichAn.IsChecked = L.AbgleichAn;
        NurAnsehen.IsChecked = L.NurAnsehen;
        Ordner.Text = L.Ordner;
        Bearbeiter.Text = L.Bearbeiter;
        PortalAn.IsChecked = L.PortalAn;
    }

    /// <summary>Felder übernehmen; gibt (Abgleich war an, war Betrachter, gemeinsame Einstellungen geändert) zurück.</summary>
    private (bool WarAn, bool WarBetrachter, bool GemeinsameGeaendert) Uebernehmen()
    {
        var (warAn, warBetrachter) = (L.AbgleichAn, L.NurAnsehen);
        var gemeinsamVorher = L.GemeinsameEinstellungen();
        var zugangVorher = L.Zugang.Vollstaendig;
        L.Firma = Firma.Text.Trim();
        L.Bundesland = Bundesland.SelectedItem as string ?? LokaleDaten.Bundeslaender[0];
        L.ExtraFeiertage = ExtraTage.Text.Trim();
        try
        {
            Core.Plan.Feiertage.ExtraTageLesen(L.ExtraFeiertage);
        }
        catch (Core.Plan.PlanFehler ex)
        {
            MessageBox.Show(Window.GetWindow(this), $"Zusätzliche freie Tage: {ex.Message}", "Einstellungen",
                MessageBoxButton.OK, MessageBoxImage.Error);
            L.ExtraFeiertage = "";
            ExtraTage.Text = "";
        }
        L.Ruhezeit = Ruhezeit.Text.Trim();
        L.ArbeitszeitTarif = ArbeitszeitRegel.SelectedIndex == 1;
        L.ChefMail = ChefMail.Text;
        L.SmtpHost = SmtpHost.Text;
        L.SmtpPort = SmtpPort.Text;
        L.SmtpSicherheit = SmtpSicherheit.SelectedItem as string ?? "SSL";
        L.SmtpBenutzer = SmtpBenutzer.Text;
        L.SmtpPasswort = SmtpPasswort.Password;
        L.Absender = Absender.Text;
        L.Betreff = Betreff.Text.Trim();
        L.MailText = MailText.Text.Trim();
        L.NcUrl = NcUrl.Text;
        L.NcBenutzer = NcBenutzer.Text;
        L.NcPasswort = NcPasswort.Password;
        L.AbgleichAn = AbgleichAn.IsChecked == true;
        L.NurAnsehen = NurAnsehen.IsChecked == true;
        L.Ordner = Ordner.Text;
        L.Bearbeiter = Bearbeiter.Text;
        L.PortalAn = PortalAn.IsChecked == true;
        // Neuer PC: Nextcloud-Zugang gerade eingetragen, noch kein eigener Plan → gemeinsamen Plan gleich laden
        if (!zugangVorher && L.Zugang.Vollstaendig && !L.AbgleichAn && !App.Sitzung.Plan.HatInhalt)
        {
            L.AbgleichAn = true;
            AbgleichAn.IsChecked = true;
        }
        return (warAn, warBetrachter, L.GemeinsameGeaendert(gemeinsamVorher));
    }

    private async void Speichern_Click(object sender, RoutedEventArgs e)
    {
        var (warAn, warBetrachter, gemeinsam) = Uebernehmen();
        MessageBox.Show(Window.GetWindow(this), "Gespeichert.", "Einstellungen", MessageBoxButton.OK, MessageBoxImage.Information);
        await _fenster.EinstellungenAnwendenAsync(warAn, warBetrachter, gemeinsameGeaendert: gemeinsam);
        Fuellen();
    }

    private async void Testen_Click(object sender, RoutedEventArgs e)
    {
        var (warAn, warBetrachter, gemeinsam) = Uebernehmen();
        await _fenster.EinstellungenAnwendenAsync(warAn, warBetrachter, nurSpeichern: true, gemeinsameGeaendert: gemeinsam);
        var knopf = (Button)sender;
        knopf.IsEnabled = false;
        try
        {
            var text = await PlanSitzung.VerbindungTestenAsync(L.Zugang, ordner: L.Ordner);
            MessageBox.Show(Window.GetWindow(this), text, "Nextcloud", MessageBoxButton.OK,
                text.StartsWith("Verbindung OK") && !text.Contains("aber") ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            knopf.IsEnabled = true;
        }
    }

    private async void NeuVersuchen_Click(object sender, RoutedEventArgs e)
    {
        var (warAn, warBetrachter, gemeinsam) = Uebernehmen();
        if (L.AbgleichAn && (!warAn || warBetrachter != L.NurAnsehen))
        {
            // gerade eingeschaltet bzw. Modus gewechselt: verbinden wie beim Speichern (inkl. erstem Abgleich)
            await _fenster.EinstellungenAnwendenAsync(warAn, warBetrachter, gemeinsameGeaendert: gemeinsam);
        }
        else
        {
            await _fenster.EinstellungenAnwendenAsync(warAn, warBetrachter, nurSpeichern: true, gemeinsameGeaendert: gemeinsam);
            if (L.AbgleichAn) await _fenster.VerbindenAsync();
        }
        Fuellen();
    }
}
