using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Reports;

/// <summary>Gotowy mail: temat, HTML i wersja tekstowa.</summary>
public sealed record ReportMessage(string Subject, string Html, string Text);

/// <summary>
/// Serwer poczty odrzucił logowanie nadawcy (złe hasło aplikacji) – ponawiane rzadko, żeby Google nie uznał prób za atak.
/// </summary>
public sealed class ReportSenderAuthenticationException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Wysyłka raportu (implementacja: Gmail w <c>SimpleSpamKiller.Mail</c>).</summary>
public interface IReportSender
{
    Task SendAsync(GmailConfig gmail, IReadOnlyList<string> recipients, ReportMessage message, CancellationToken cancellationToken);
}
