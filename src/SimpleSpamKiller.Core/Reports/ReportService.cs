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

    private DateTimeOffset? _retryAt;
    private bool _warnedNotConfigured;

    /// <summary>Wysyła raport, jeśli jest należny. Zwraca true, gdy raport wyszedł.</summary>
    public async Task<bool> TickAsync(AgentConfig config, RuleSet rules, CancellationToken cancellationToken)
    {
        if (config.Report is null)
            return false;
        var now = time.GetUtcNow();
        if (_retryAt > now)
            return false;

        var day = ReportSchedule.LatestDueDay(now, config.Report.Time, config.Report.TimeZone);
        var last = await store.GetLastReportAsync(cancellationToken).ConfigureAwait(false);
        if (last is not null && last.Day >= day)
            return false;

        if (sender is null || config.Gmail is null)
        {
            if (!_warnedNotConfigured)
                logger.LogWarning("Raport za {Day} należny, ale brak sekcji gmail w konfiguracji – raporty nie będą wysyłane.", Format(day));
            _warnedNotConfigured = true;
            return false;
        }

        var message = await BuildAsync(config, rules, day, last?.PeriodEnd ?? status.StartedAt, now, cancellationToken).ConfigureAwait(false);
        try
        {
            await sender.SendAsync(config.Gmail, config.Report.Recipients, message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _retryAt = now + RetryAfterFailure;
            logger.LogError("Raport za {Day} nie wyszedł ({Error}) – ponowienie za {Minutes} min.", Format(day), e.Message, RetryAfterFailure.TotalMinutes);
            return false;
        }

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
        CancellationToken cancellationToken)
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
            agent));
    }

    private static string Format(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
}
