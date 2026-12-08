using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Reports;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Agent;

/// <summary>
/// Agent w pracy ciągłej (<c>run</c>): pętla na każde włączone konto, raport dzienny, sprzątanie dziennika. Konfigurację
/// sprawdza co <see cref="TickInterval"/>; po zmianie zatrzymuje pętle kont i uruchamia je z nową konfiguracją.
/// </summary>
public sealed class AgentHost(
    IConfigSource configSource,
    IMailboxConnector connector,
    IAgentStore store,
    IReportSender? reportSender,
    TimeProvider time,
    ILogger logger,
    bool dryRun = false,
    AgentStatus? status = null)
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    /// <summary>Jak długo trzymać dziennik akcji.</summary>
    public static readonly TimeSpan ActionRetention = TimeSpan.FromDays(90);

    private readonly List<(AccountWorker Worker, Task Task)> _workers = [];
    private CancellationTokenSource? _workersCancellation;
    private DateOnly? _lastPrune;

    /// <summary>Stan kont – wspólny z <see cref="Cloud.CloudConfigSource"/>, który odsyła go do chmury.</summary>
    public AgentStatus Status { get; } = status ?? new(time.GetUtcNow());

    public AgentConfig? Config { get; private set; }

    public RuleSet? Rules { get; private set; }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var agent = new AgentInfo(AppInfo.Version, Environment.MachineName, Status.StartedAt, dryRun);
        var reports = new ReportService(store, reportSender, Status, agent, time, logger);
        logger.LogInformation("SimpleSpamKiller {Version} – start, konfiguracja: {Source}{DryRun}.",
            AppInfo.Version, configSource.Description, dryRun ? ", TRYB PRÓBNY (nic nie jest przenoszone)" : "");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await TickAsync(reports, cancellationToken).ConfigureAwait(false);
                await Task.Delay(TickInterval, time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Zatrzymanie.
        }
        finally
        {
            await StopWorkersAsync().ConfigureAwait(false);
            logger.LogInformation("SimpleSpamKiller – koniec pracy.");
        }
    }

    private async Task TickAsync(ReportService reports, CancellationToken cancellationToken)
    {
        try
        {
            var changed = await configSource.LoadIfChangedAsync(cancellationToken).ConfigureAwait(false);
            if (changed is not null)
                await ApplyAsync(changed).ConfigureAwait(false);

            if (Config is not null && Rules is not null)
                await reports.TickAsync(Config, Rules, cancellationToken, configSource.StatusText).ConfigureAwait(false);

            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            if (_lastPrune != today)
            {
                await store.PruneActionsAsync(time.GetUtcNow() - ActionRetention, cancellationToken).ConfigureAwait(false);
                _lastPrune = today;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError("Błąd pętli agenta: {Error}", e.Message);
        }
    }

    private async Task ApplyAsync(AgentConfig config)
    {
        await StopWorkersAsync().ConfigureAwait(false);
        Config = config;
        Rules = RuleSet.Compile(config.Rules);
        foreach (var problem in Rules.Problems)
            logger.LogWarning("Pominięta reguła: {Problem}", problem.Message);
        foreach (var problem in config.ProblemList)
            logger.LogWarning("Problem konfiguracji: {Problem}", problem);

        var accounts = config.Accounts.Where(a => a.Enabled).ToList();
        Status.Retain(accounts.Select(a => a.Address));
        logger.LogInformation("Konfiguracja: konta {Accounts}, reguły aktywne {Active}, próbne {Test}, okno wsteczne {Days} dni, raport {Report}.",
            accounts.Count, Rules.ActiveMessageRules.Count, Rules.TestMessageRules.Count, config.LookBackDays,
            config.Report is null ? "wyłączony" : $"o {config.Report.Time:HH\\:mm} ({config.Report.TimeZoneId})");

        _workersCancellation = new CancellationTokenSource();
        foreach (var account in accounts)
        {
            var worker = new AccountWorker(account, Rules, config.LookBackDays, connector, store, Status, time, logger, dryRun);
            _workers.Add((worker, Task.Run(() => worker.RunAsync(_workersCancellation.Token))));
        }
    }

    private async Task StopWorkersAsync()
    {
        if (_workersCancellation is null)
            return;
        await _workersCancellation.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_workers.Select(w => w.Task)).WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning("Pętle kont nie zakończyły się czysto: {Error}", e.Message);
        }

        _workers.Clear();
        _workersCancellation.Dispose();
        _workersCancellation = null;
    }
}
