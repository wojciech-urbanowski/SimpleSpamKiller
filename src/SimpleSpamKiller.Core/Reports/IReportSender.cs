using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Reports;

/// <summary>Gotowy mail: temat, HTML i wersja tekstowa.</summary>
public sealed record ReportMessage(string Subject, string Html, string Text);

/// <summary>Wysyłka raportu (implementacja: Gmail w <c>SimpleSpamKiller.Mail</c>).</summary>
public interface IReportSender
{
    Task SendAsync(GmailConfig gmail, IReadOnlyList<string> recipients, ReportMessage message, CancellationToken cancellationToken);
}
