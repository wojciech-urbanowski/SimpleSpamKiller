using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Reports;

namespace SimpleSpamKiller.Mail;

/// <summary>Wysyłka raportu przez Gmail (SMTP z TLS, hasło aplikacji – jak w LibrusNotifier). Połączenie na jeden mail.</summary>
public sealed class GmailReportSender : IReportSender
{
    public const string Host = "smtp.gmail.com";
    public const int Port = 465;
    public const string SenderName = "SimpleSpamKiller";

    public async Task SendAsync(GmailConfig gmail, IReadOnlyList<string> recipients, ReportMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gmail);
        var mime = BuildMessage(gmail.Address, recipients, message);
        using var client = new SmtpClient { Timeout = 60_000 };
        await client.ConnectAsync(Host, Port, SecureSocketOptions.SslOnConnect, cancellationToken).ConfigureAwait(false);

        // Tylko AUTH PLAIN: po odrzuconym PLAIN MailKit próbuje LOGIN, a Gmail wtedy zrywa połączenie – zamiast „535 Username
        // and Password not accepted” zostaje mylące „unexpectedly disconnected” (HISTORIA.md, 2026-12-08).
        client.AuthenticationMechanisms.Remove("LOGIN");
        try
        {
            await client.AuthenticateAsync(gmail.Address, gmail.AppPassword, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationException e)
        {
            throw new ReportSenderAuthenticationException($"Gmail odrzucił logowanie {gmail.Address} – sprawdź hasło aplikacji ({e.Message})", e);
        }

        await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>multipart/alternative: tekst i HTML.</summary>
    public static MimeMessage BuildMessage(string senderAddress, IReadOnlyList<string> recipients, ReportMessage message)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(message);
        var mime = new MimeMessage { Subject = message.Subject };
        mime.From.Add(new MailboxAddress(SenderName, senderAddress));
        foreach (var recipient in recipients)
            mime.To.Add(MailboxAddress.Parse(recipient));
        mime.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();
        return mime;
    }
}
