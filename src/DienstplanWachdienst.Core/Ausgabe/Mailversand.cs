using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using DienstplanWachdienst.Core.Daten;

namespace DienstplanWachdienst.Core.Ausgabe;

/// <summary>Plan per Mail: eine Verbindung je Mail, SSL (465) / STARTTLS (587) / keine.</summary>
public static class Mailversand
{
    public const string ChefBetreff = "Gesamtdienstplan {monat}";
    public const string ChefText = "Hallo,\n\nanbei der Gesamtdienstplan für {monat}.\n\nViele Grüße";
    public static readonly TimeSpan Zeitlimit = TimeSpan.FromSeconds(30);

    public static string Ersetzen(string text, string name, int y, int m) =>
        text.Replace("{monat}", PlanPdf.MonatText(y, m)).Replace("{name}", name);

    /// <summary>Mail zusammenbauen; Betreff/Text ohne Angabe aus den Einstellungen.</summary>
    public static MimeMessage Nachricht(LokaleDaten l, string an, string name, int y, int m, byte[] pdf, string datei,
        string? betreff = null, string? text = null)
    {
        var msg = new MimeMessage();
        msg.From.Add(MailboxAddress.Parse(l.Absender.Length > 0 ? l.Absender : l.SmtpBenutzer));
        msg.To.AddRange(InternetAddressList.Parse(an));
        msg.Subject = Ersetzen(betreff ?? l.Betreff, name, y, m);
        var teile = new BodyBuilder { TextBody = Ersetzen(text ?? l.MailText, name, y, m) };
        teile.Attachments.Add(datei, pdf, new ContentType("application", "pdf"));
        msg.Body = teile.ToMessageBody();
        return msg;
    }

    public static SecureSocketOptions Sicherheit(string art) => art.Trim().ToUpperInvariant() switch
    {
        "SSL" => SecureSocketOptions.SslOnConnect,
        "STARTTLS" => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.None,
    };

    public static int Port(LokaleDaten l) =>
        int.TryParse(l.SmtpPort, out var p) && p > 0 ? p : Sicherheit(l.SmtpSicherheit) == SecureSocketOptions.SslOnConnect ? 465 : 587;

    public static async Task SendenAsync(LokaleDaten l, MimeMessage msg, CancellationToken ct = default)
    {
        using var smtp = new SmtpClient { Timeout = (int)Zeitlimit.TotalMilliseconds };
        await smtp.ConnectAsync(l.SmtpHost, Port(l), Sicherheit(l.SmtpSicherheit), ct).ConfigureAwait(false);
        if (l.SmtpBenutzer.Length > 0)
            await smtp.AuthenticateAsync(l.SmtpBenutzer, l.SmtpPasswort, ct).ConfigureAwait(false);
        await smtp.SendAsync(msg, ct).ConfigureAwait(false);
        await smtp.DisconnectAsync(true, ct).ConfigureAwait(false);
    }
}
