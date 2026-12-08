using System.Globalization;
using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Reports;

/// <summary>
/// Raport dzienny: o porze z konfiguracji (i po starcie, gdy pora minęła bez raportu) wysyła jeden raport na dzień,
/// obejmujący okres od końca poprzedniego raportu do teraz – bez luk i bez powtórzeń.
/// </summary>
public sealed class ReportService(IAgentStore store, IReportSender? sender, AgentStatus status, AgentInfo agent, TimeProvider time, ILogger logger)
{
    /// <summary>Po nieudanej wysyłce następna próba najwcześniej po tym czasie.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(15);

    /// <summary>Po odrzuconym logowaniu do Gmaila – rzadziej (chyba że w konfiguracji zmieni się konto albo hasło).</summary>
    public static readonly TimeSpan RetryAfterAuthenticationFailure = TimeSpan.FromHours(2);

    private DateTimeOffset? _retryAt;
    private GmailConfig? _failedWith;
    private bool _warnedNotConfigured;

    /// <summary>Wysyła raport, jeśli jest należny. Zwraca true, gdy raport wyszedł.</summary>
    public async Task<bool> TickAsync(AgentConfig config, RuleSet rules, CancellationToken cancellationToken, string? configStatus = null)
    {
        if (config.Report is null)
            return false;
        var now = time.GetUtcNow();
        if (_retryAt > now && config.Gmail == _failedWith)
            return false;

        var day = ReportSchedule.LatestDueDay(now, config.Report.Time, config.Report.TimeZone);
        var last = await store.GetLastReportAsync(cancellationToken).ConfigureAwait(false);
        if (last is not null && last.Day >= day)
            return false;

        // Pierwszy raport w historii agenta: tylko za porę, która przypadła po starcie – nie „zaległy” za dzień,
        // w którym agent jeszcze nie pracował.
        if (last is null && ReportSchedule.ReportInstant(day, config.Report.Time, config.Report.TimeZone) < status.StartedAt)
            return false;

        if (sender is null || config.Gmail is null)
        {
            if (!_warnedNotConfigured)
                logger.LogWarning("Raport za {Day} należny, ale nie ma nadawcy (sekcja gmail albo jego hasło) – raport nie wyjdzie.", Format(day));
            _warnedNotConfigured = true;
            status.ReportProblem = $"Raport za {Format(day)} nie wyszedł: brak nadawcy (adres Gmail albo hasło aplikacji).";
            return false;
        }

        var message = await BuildAsync(config, rules, day, last?.PeriodEnd ?? status.StartedAt, now, cancellationToken, configStatus).ConfigureAwait(false);
        try
        {
            await sender.SendAsync(config.Gmail, config.Report.Recipients, message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var retry = e is ReportSenderAuthenticationException ? RetryAfterAuthenticationFailure : RetryAfterFailure;
            _retryAt = now + retry;
            _failedWith = config.Gmail;
            logger.LogError("Raport za {Day} nie wyszedł ({Error}) – ponowienie za {Minutes} min albo po zmianie sekcji gmail.",
                Format(day), e.Message, retry.TotalMinutes);
            status.ReportProblem = $"Raport za {Format(day)} nie wyszedł: {e.Message}";
            return false;
        }

        _retryAt = null;
        _failedWith = null;
        _warnedNotConfigured = false;
        status.ReportProblem = null;

        await store.SaveReportAsync(new SentReport(day, last?.PeriodEnd ?? status.StartedAt, now, now), cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Raport za {Day} wysłany: {Subject}", Format(day), message.Subject);
        return true;
    }

    /// <summary>Raport z dziennika okresu [od, do) – także do podglądu bez wysyłania.</summary>
    public async Task<ReportMessage> BuildAsync(
        AgentConfig config,
        RuleSet rules,
        DateOnly day,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken,
        string? configStatus = null)
    {
        var actions = await store.GetActionsAsync(from, to, cancellationToken).ConfigureAwait(false);
        var timeZone = config.Report?.TimeZone ?? TimeZoneInfo.FindSystemTimeZoneById(ReportConfig.DefaultTimeZoneId);
        return DailyReportBuilder.Build(new ReportData(
            day,
            from,
            to,
            timeZone,
            config.Accounts.Where(a => a.Enabled).Select(a => a.Address).ToList(),
            actions,
            status.Accounts,
            rules.Problems,
            rules.ActiveMessageRules.Count + rules.MarkOldReadRules.Count(r => r.Mode == RuleMode.Active),
            rules.TestMessageRules.Count + rules.MarkOldReadRules.Count(r => r.Mode == RuleMode.Test),
            agent,
            config.ProblemList,
            configStatus));
    }

    private static string Format(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
}
