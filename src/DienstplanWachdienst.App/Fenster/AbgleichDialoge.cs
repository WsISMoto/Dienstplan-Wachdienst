using System.Windows;
using DienstplanWachdienst.Core;
using DienstplanWachdienst.Core.Abgleich;

namespace DienstplanWachdienst.App.Fenster;

/// <summary>
/// Rückfragen beim Verbinden mit dem gemeinsamen Plan. Der Abgleich ruft sie
/// aus einem Hintergrund-Thread auf, deshalb läuft alles über den Dispatcher.
/// </summary>
public sealed class AbgleichDialoge(Window besitzer, PlanSitzung sitzung) : IAbgleichFragen
{
    private Task<T> ImFenster<T>(Func<T> f) => besitzer.Dispatcher.InvokeAsync(f).Task;

    public void Status(string text) => besitzer.Dispatcher.InvokeAsync(() => sitzung.Status(text));

    public Task<bool> VeralteteSperreUebernehmenAsync(string wer, int minuten) => ImFenster(() =>
        MessageBox.Show(besitzer, $"Der Plan war von {wer} gesperrt, aber seit {minuten} Minuten gab es kein Lebenszeichen " +
                                  "mehr (Programm vermutlich abgestürzt).\n\nSperre übernehmen?",
            "Veraltete Sperre", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);

    public Task<SperrWahl> GesperrtAsync(string wer) => ImFenster(() =>
        MessageBox.Show(besitzer, $"Der Plan wird gerade von {wer} bearbeitet.\n\n" +
                                  "Ja = nur ansehen (schreibgeschützt)\n" +
                                  "Nein = Sperre übernehmen (nur wenn dort sicher niemand arbeitet!)\n" +
                                  "Abbrechen = Programm beenden",
            "Plan gesperrt", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning) switch
        {
            MessageBoxResult.Yes => SperrWahl.NurAnsehen,
            MessageBoxResult.No => SperrWahl.Uebernehmen,
            _ => SperrWahl.Beenden,
        });

    public Task<bool?> ErsterAbgleichAsync() => ImFenster<bool?>(() =>
        MessageBox.Show(besitzer, "Auf Nextcloud liegt schon ein Plan.\n\n" +
                                  "Ja = diesen laden (lokale Daten werden ersetzt)\n" +
                                  "Nein = meinen lokalen Plan hochladen (Nextcloud-Plan wird ersetzt)\n" +
                                  "Abbrechen = Synchronisierung nicht einschalten",
            "Gemeinsamer Plan", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        });

    public void FehlerMelden(string text) =>
        MessageBox.Show(besitzer, text, "Nextcloud", MessageBoxButton.OK, MessageBoxImage.Warning);

    public Task<bool> TrotzdemAsync(string frage) => Task.FromResult(
        MessageBox.Show(besitzer, frage, Programm.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
}
