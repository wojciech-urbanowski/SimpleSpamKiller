using Microsoft.Extensions.Logging;
using SimpleSpamKiller.Core.Checking;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Agent;

/// <summary>Wynik jednego sprawdzenia w pętli konta.</summary>
/// <param name="RetryAfter">Po błędzie: kiedy spróbować ponownie; po sukcesie – null (zwykłe czekanie).</param>
public sealed record CheckOutcome(bool Success, TimeSpan? RetryAfter, AccountCheckResult? Result = null);

/// <summary>
/// Pętla jednego konta (ARCHITEKTURA.md, „Agent”): stałe połączenie, sprawdzenie nowych UID (pierwsze i po zmianie reguł –
/// okno wsteczne), potem czekanie – IDLE do nowej poczty albo zwykły odstęp; po błędzie ponowienia z rosnącym odstępem,
/// po odrzuconym logowaniu – rzadko.
/// </summary>
public sealed class AccountWorker(
    AccountConfig account,
    RuleSet rules,
    int lookBackDays,
    IMailboxConnector connector,
    IAgentStore store,
    AgentStatus status,
    TimeProvider time,
    ILogger logger,
    bool dryRun = false)
{
    /// <summary>Odstępy kolejnych ponowień po błędzie (połączenie, serwer); dalej co ostatni.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];

    /// <summary>Ponowienie po odrzuconym logowaniu – rzadkie, żeby serwer nie zablokował konta.</summary>
    public static readonly TimeSpan AuthenticationRetryDelay = TimeSpan.FromMinutes(60);

    /// <summary>Jak często wykonywać reguły „oznacz stare jako przeczytane” (oprócz przeglądu okna).</summary>
    public static readonly TimeSpan MarkOldReadInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// Zerwanie połączenia naprawione w tym czasie zostaje tylko w dzienniku programu: nie ma go w raporcie ani w liczniku
    /// błędów w panelu (o2 zrywa połączenia po kilkanaście razy dziennie, a ponowne połączenie to naprawia).
    /// </summary>
    public static readonly TimeSpan BriefOutage = TimeSpan.FromMinutes(15);

    private readonly AccountChecker _checker = new(time, connector.IsConnectionLoss);

    /// <summary>Zerwania z trwającej przerwy, o których jeszcze nie wiadomo, czy potrwa dłużej niż <see cref="BriefOutage"/>.</summary>
    private readonly List<ActionRecord> _heldErrors = [];
    private IMailboxSession? _session;
    private DateTimeOffset? _lastMarkOldRead;
    private int _failures;

    public AccountConfig Account => account;

    public TimeSpan Interval => TimeSpan.FromMinutes(account.IntervalMinutes);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("{Account}: start ({Mode}{DryRun}).", account.Address, DescribeMode(null), dryRun ? ", tryb próbny" : "");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var outcome = await CheckOnceAsync(cancellationToken).ConfigureAwait(false);
                await WaitAsync(outcome, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Zatrzymanie agenta.
        }
        finally
        {
            await CloseSessionAsync().ConfigureAwait(false);
            logger.LogInformation("{Account}: koniec.", account.Address);
        }
    }

    /// <summary>Jedno sprawdzenie: połączenie (gdy go nie ma), reguły, zapis dziennika i stanu konta.</summary>
    public async Task<CheckOutcome> CheckOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (account.PasswordProblem is { } passwordProblem)
        {
            // Bez użytecznego hasła nie ma po co się logować; konfiguracja z poprawionym hasłem uruchomi pętlę od nowa.
            if (status.Get(account.Address)?.LastError != passwordProblem)
            {
                logger.LogWarning("{Account}: {Problem}", account.Address, passwordProblem);
                await store.AddActionsAsync([new ActionRecord(now, account.Address, ActionKind.Error, Message: passwordProblem)], cancellationToken).ConfigureAwait(false);
            }

            status.SetMode(account.Address, DescribeMode(null));
            status.ReportFailure(account.Address, now, passwordProblem);
            return new CheckOutcome(false, AuthenticationRetryDelay);
        }

        try
        {
            _session ??= await connector.ConnectAsync(account, cancellationToken).ConfigureAwait(false);
            status.SetMode(account.Address, DescribeMode(_session));

            var state = await store.GetAccountStateAsync(account.Address, cancellationToken).ConfigureAwait(false);
            ScanScope scope = state is null || state.RulesFingerprint != rules.Fingerprint
                ? new ScanScope.Window(lookBackDays)
                : new ScanScope.AfterUid(state.UidValidity, state.LastUid, lookBackDays);
            var markOldRead = rules.MarkOldReadRules.Count > 0
                && (scope is ScanScope.Window || _lastMarkOldRead is null || now - _lastMarkOldRead >= MarkOldReadInterval);

            var result = await _checker.CheckAsync(_session, rules, new CheckOptions(scope, dryRun, markOldRead), cancellationToken).ConfigureAwait(false);
            if (markOldRead)
                _lastMarkOldRead = now;

            var actions = ToActions(result, now);
            if (OutageLength(now) > BriefOutage)
                actions.InsertRange(0, _heldErrors);
            await store.AddActionsAsync(actions, cancellationToken).ConfigureAwait(false);
            _heldErrors.Clear();
            await store.SaveAccountStateAsync(
                new AccountState(account.Address, result.UidValidity, result.LastUid, rules.Fingerprint, now), cancellationToken).ConfigureAwait(false);
            status.ReportSuccess(account.Address, now);
            if (_failures > 0)
                logger.LogInformation("{Account}: połączenie przywrócone (po {Failures} nieudanych próbach).", account.Address, _failures);
            _failures = 0;
            Log(result, scope);
            return new CheckOutcome(true, null, result);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _failures++;
            var authentication = e is MailboxAuthenticationException;
            var message = authentication ? $"Logowanie odrzucone: {e.Message}" : $"{e.GetType().Name}: {e.Message}";
            var retry = authentication ? AuthenticationRetryDelay : RetryDelays[Math.Min(_failures, RetryDelays.Count) - 1];
            logger.LogWarning("{Account}: {Message} – ponowienie za {Minutes} min.", account.Address, message, retry.TotalMinutes);
            status.ReportFailure(account.Address, now, message);
            await CloseSessionAsync().ConfigureAwait(false);
            _heldErrors.Add(new ActionRecord(now, account.Address, ActionKind.Error, Message: message));
            if (connector.IsConnectionLoss(e) && OutageLength(now) <= BriefOutage)
                return new CheckOutcome(false, retry);

            try
            {
                await store.AddActionsAsync([.. _heldErrors], cancellationToken).ConfigureAwait(false);
                _heldErrors.Clear();
            }
            catch (Exception storeError) when (storeError is not OperationCanceledException)
            {
                logger.LogError("{Account}: nie zapisano błędu w bazie: {Error}", account.Address, storeError.Message);
            }

            return new CheckOutcome(false, retry);
        }
    }

    /// <summary>Ile trwa obecna przerwa (od pierwszego nieudanego sprawdzenia, także sprzed zmiany konfiguracji).</summary>
    private TimeSpan OutageLength(DateTimeOffset now) =>
        status.Get(account.Address)?.FailingSince is { } since ? now - since : TimeSpan.Zero;

    private async Task WaitAsync(CheckOutcome outcome, CancellationToken cancellationToken)
    {
        if (!outcome.Success)
        {
            await Task.Delay(outcome.RetryAfter!.Value, time, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!account.UseIdle || _session is not { SupportsIdle: true } session)
        {
            await Task.Delay(Interval, time, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            // Odstęp konta to tu siatka bezpieczeństwa: pełne sprawdzenie najpóźniej po nim, nawet bez powiadomienia.
            if (await session.WaitForNewMailAsync(Interval, cancellationToken).ConfigureAwait(false))
                logger.LogDebug("{Account}: IDLE – nowa poczta.", account.Address);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // Zerwane połączenie w trakcie IDLE: następne sprawdzenie połączy się od nowa (a jego błąd liczy ponowienia).
            logger.LogInformation("{Account}: IDLE przerwane ({Error}) – nowe połączenie.", account.Address, e.Message);
            await CloseSessionAsync().ConfigureAwait(false);
        }
    }

    private string DescribeMode(IMailboxSession? session)
    {
        var interval = $"co {account.IntervalMinutes} min";
        if (!account.UseIdle)
            return interval;
        return session is { SupportsIdle: false } ? $"{interval} (serwer bez IDLE)" : $"IDLE, pełne sprawdzenie {interval}";
    }

    private void Log(AccountCheckResult result, ScanScope scope)
    {
        var marked = result.MarkedRead.Sum(m => m.Count);
        if (result.Moved.Count == 0 && result.TestMatches.Count == 0 && marked == 0 && result.Errors.Count == 0)
        {
            logger.LogDebug("{Account}: sprawdzono {Scanned}, bez zmian.", account.Address, result.Scanned);
            return;
        }

        logger.LogInformation(
            "{Account}: sprawdzono {Scanned}{Window}, do spamu {Moved}, próbne {Test}, stare nieprzeczytane {Marked}, błędy {Errors}.",
            account.Address, result.Scanned, scope is ScanScope.Window || result.WindowScan ? " (okno wsteczne)" : "",
            result.Moved.Count, result.TestMatches.Count, marked, result.Errors.Count);
        foreach (var hit in result.Moved)
            logger.LogInformation("{Account}: SPAM [{Rule}] {Message}", account.Address, hit.RuleName, hit.Message);
        foreach (var hit in result.TestMatches)
            logger.LogInformation("{Account}: PRÓBA [{Rule}] {Message}", account.Address, hit.RuleName, hit.Message);
        foreach (var error in result.Errors)
            logger.LogWarning("{Account}: {Error}", account.Address, error);
    }

    private List<ActionRecord> ToActions(AccountCheckResult result, DateTimeOffset now)
    {
        var address = account.Address;
        var actions = new List<ActionRecord>();
        actions.AddRange(result.Moved.Select(h => Hit(ActionKind.Moved, h)));
        actions.AddRange(result.TestMatches.Select(h => Hit(ActionKind.TestMatch, h)));
        actions.AddRange(result.MarkedRead.Where(m => m.Count > 0).Select(m =>
            new ActionRecord(now, address, ActionKind.MarkedRead, m.RuleId, m.RuleName, Count: m.Count, DryRun: !m.Applied)));
        actions.AddRange(result.Errors.Select(e => new ActionRecord(now, address, ActionKind.Error, Message: e)));
        return actions;

        ActionRecord Hit(ActionKind kind, RuleHit hit) => new(
            now, address, kind, hit.RuleId, hit.RuleName, hit.Message.From, hit.Message.Subject, hit.Message.Delivered, DryRun: result.DryRun);
    }

    private async Task CloseSessionAsync()
    {
        var session = _session;
        _session = null;
        if (session is not null)
            await session.DisposeAsync().ConfigureAwait(false);
    }
}
