using System.Text;
using Microsoft.Extensions.Logging;

namespace DienstplanWachdienst.Common.Protokoll;

/// <summary>
/// Einfaches Tages-Protokoll als Textdatei (eine Datei pro Tag, alte Dateien werden nach
/// <see cref="AufbewahrungTage"/> gelöscht). Thread-sicher. Als <see cref="ILoggerProvider"/> nutzbar.
/// </summary>
public sealed class DateiProtokoll : ILoggerProvider
{
    private readonly object _sperre = new();
    private readonly string _ordner;
    private readonly string _praefix;
    private DateOnly _aufgeraeumtAm;

    public DateiProtokoll(string ordner, string praefix = "protokoll", int aufbewahrungTage = 90)
    {
        _ordner = ordner;
        _praefix = praefix;
        AufbewahrungTage = aufbewahrungTage;
        Directory.CreateDirectory(ordner);
    }

    public int AufbewahrungTage { get; }
    public LogLevel MindestStufe { get; set; } = LogLevel.Information;

    public string AktuelleDatei => Path.Combine(_ordner, $"{_praefix}-{DateTime.Now:yyyy-MM-dd}.txt");

    public void Schreiben(string stufe, string kategorie, string text, Exception? fehler = null)
    {
        var zeile = new StringBuilder()
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
            .Append(stufe.PadRight(5)).Append(' ')
            .Append(kategorie).Append(": ").Append(text);
        if (fehler is not null)
            zeile.AppendLine().Append(fehler);
        lock (_sperre)
        {
            try
            {
                File.AppendAllText(AktuelleDatei, zeile.AppendLine().ToString(), Encoding.UTF8);
                Aufraeumen();
            }
            catch (IOException)
            {
                // Protokollieren darf das Programm nie stören
            }
        }
    }

    private void Aufraeumen()
    {
        var heute = DateOnly.FromDateTime(DateTime.Now);
        if (_aufgeraeumtAm == heute) return;
        _aufgeraeumtAm = heute;
        var grenze = DateTime.Now.AddDays(-AufbewahrungTage);
        foreach (var datei in Directory.EnumerateFiles(_ordner, _praefix + "-*.txt"))
        {
            if (File.GetLastWriteTime(datei) < grenze)
                try { File.Delete(datei); } catch (IOException) { }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(DateiProtokoll protokoll, string kategorie) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= protokoll.MindestStufe && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var stufe = logLevel switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "FEHLER",
                _ => "KRIT",
            };
            // Kategorie kürzen: "A.B.TcpEmpfaenger" -> "TcpEmpfaenger"
            var kurz = kategorie[(kategorie.LastIndexOf('.') + 1)..];
            protokoll.Schreiben(stufe, kurz, formatter(state, exception), exception);
        }
    }
}
