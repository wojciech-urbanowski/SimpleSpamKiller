using Microsoft.Extensions.Logging.Abstractions;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Reports;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

public class AccountWorkerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedTime _time = new(Start);
    private readonly FakeMailboxSession _session = new();
    private readonly InMemoryAgentStore _store = new();
    private readonly AgentStatus _status = new(Start);
    private readonly FakeConnector _connector;
    private readonly AccountConfig _account = new("konto@o2.example", null, "haslo", "o2");

    public AccountWorkerTests() => _connector = new FakeConnector(_session);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RuleSet O2Rules(RuleMode mode = RuleMode.Active) =>
        RuleSet.Compile([Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" }, mode)]);

    private AccountWorker Worker(RuleSet rules, bool dryRun = false, AccountConfig? account = null) =>
        new(account ?? _account, rules, 7, _connector, _store, _status, _time, NullLogger.Instance, dryRun);

    [Fact]
    public async Task FirstCheckScansWindowAndSavesState()
    {
        _session.Inbox.Add(FakeMessage.FromSender(5, "Play /o2", "o2@o2.pl"));
        _session.Inbox.Add(FakeMessage.FromSender(6, "Jan", "jan@example.com"));
        var rules = O2Rules();

        var outcome = await Worker(rules).CheckOnceAsync(Token);

        Assert.True(outcome.Success);
        Assert.True(outcome.Result!.WindowScan);
        Assert.Equal([5u], _session.Moved);
        var state = _store.States[_account.Address];
        Assert.Equal(6u, state.LastUid);
        Assert.Equal(rules.Fingerprint, state.RulesFingerprint);
        var action = Assert.Single(_store.Actions);
        Assert.Equal(ActionKind.Moved, action.Kind);
        Assert.Equal("Play /o2 <o2@o2.pl>", action.Sender);
        Assert.True(_status.Get(_account.Address)!.IsHealthy);
    }

    [Fact]
    public async Task NextCheckLooksOnlyAtNewMessagesAndReusesConnection()
    {
        var worker = Worker(O2Rules());
        _session.Inbox.Add(FakeMessage.FromSender(5, "Jan", "jan@example.com"));
        await worker.CheckOnceAsync(Token);

        _session.Inbox.Add(FakeMessage.FromSender(6, "Play /o2", "o2@o2.pl"));
        _time.Advance(TimeSpan.FromMinutes(2));
        var outcome = await worker.CheckOnceAsync(Token);

        Assert.False(outcome.Result!.WindowScan);
        Assert.Equal(1, outcome.Result.Scanned);
        Assert.Equal([6u], _session.Moved);
        Assert.Equal(1, _connector.Connects);
    }

    [Fact]
    public async Task ChangedRulesTriggerOneWindowRescan()
    {
        _session.Inbox.Add(new FakeMessage { Uid = 5, Subject = "Promocja na dziś" });
        await Worker(O2Rules()).CheckOnceAsync(Token);
        Assert.Empty(_session.Moved);

        var newRules = RuleSet.Compile([Rule.Instance("subject-contains", new { text = "promocja" })]);
        var outcome = await Worker(newRules).CheckOnceAsync(Token);

        Assert.True(outcome.Result!.WindowScan);
        Assert.Equal([5u], _session.Moved);
        Assert.Equal(newRules.Fingerprint, _store.States[_account.Address].RulesFingerprint);
    }

    [Fact]
    public void RulesFingerprintChangesWithParametersAndMode()
    {
        Assert.Equal(O2Rules().Fingerprint, O2Rules().Fingerprint);
        Assert.NotEqual(O2Rules().Fingerprint, O2Rules(RuleMode.Test).Fingerprint);
        Assert.NotEqual(
            O2Rules().Fingerprint,
            RuleSet.Compile([Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /O2!" })]).Fingerprint);
    }

    [Fact]
    public async Task RejectedLoginIsRetriedRarelyAndReported()
    {
        _connector.Failures.Enqueue(new MailboxAuthenticationException("Logowanie nie powiodło się."));

        var outcome = await Worker(O2Rules()).CheckOnceAsync(Token);

        Assert.False(outcome.Success);
        Assert.Equal(AccountWorker.AuthenticationRetryDelay, outcome.RetryAfter);
        var status = _status.Get(_account.Address)!;
        Assert.False(status.IsHealthy);
        Assert.StartsWith("Logowanie odrzucone", status.LastError);
        var error = Assert.Single(_store.Actions);
        Assert.Equal(ActionKind.Error, error.Kind);
    }

    [Fact]
    public async Task ConnectionFailuresBackOffAndSuccessResets()
    {
        var worker = Worker(O2Rules());
        for (var i = 0; i < 3; i++)
            _connector.Failures.Enqueue(new IOException("brak sieci"));

        var delays = new List<TimeSpan?>();
        for (var i = 0; i < 3; i++)
            delays.Add((await worker.CheckOnceAsync(Token)).RetryAfter);
        var success = await worker.CheckOnceAsync(Token);

        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)], delays);
        Assert.True(success.Success);
        Assert.True(_status.Get(_account.Address)!.IsHealthy);
        Assert.Equal(0, _status.Get(_account.Address)!.ConsecutiveFailures);
    }

    [Fact]
    public async Task FailureClosesSessionAndNextCheckReconnects()
    {
        var worker = Worker(O2Rules());
        await worker.CheckOnceAsync(Token);
        _session.FailNextOpen = new IOException("połączenie zerwane");

        var failed = await worker.CheckOnceAsync(Token);
        Assert.False(failed.Success);
        Assert.True(_session.Disposed);

        var next = await worker.CheckOnceAsync(Token);
        Assert.True(next.Success);
        Assert.Equal(2, _connector.Connects);
    }

    /// <summary>Sprawdzenia w podanych minutach od początku: nieudane (zerwane połączenie), a na końcu jedno udane.</summary>
    private async Task RunOutageAsync(AccountWorker worker, int[] failedAt, int? recoveredAt)
    {
        var start = _time.Now;
        foreach (var minute in failedAt)
        {
            _time.Now = start.AddMinutes(minute);
            _connector.Failures.Enqueue(new IOException("serwer się rozłączył"));
            Assert.False((await worker.CheckOnceAsync(Token)).Success);
        }

        if (recoveredAt is { } success)
        {
            _time.Now = start.AddMinutes(success);
            Assert.True((await worker.CheckOnceAsync(Token)).Success);
        }
    }

    [Theory]
    [InlineData(new[] { 0 }, 1)]
    [InlineData(new[] { 0, 1, 3 }, 8)]
    [InlineData(new[] { 0, 1, 3, 8 }, 15)]
    public async Task BriefConnectionLossStaysOutOfReport(int[] failedAt, int recoveredAt)
    {
        await RunOutageAsync(Worker(O2Rules()), failedAt, recoveredAt);

        Assert.Empty(_store.Actions);
        var report = DailyReportBuilder.Build(ReportSamples.Create(_time.Now, TimeZoneInfo.Utc) with
        {
            Accounts = [_account.Address],
            Actions = _store.Actions,
            Statuses = _status.Accounts,
            RuleProblems = [],
        });
        Assert.DoesNotContain("problemy", report.Subject);
        Assert.DoesNotContain("rozłączył", report.Html);
    }

    [Fact]
    public async Task RepeatedBriefLossesAreCountedSeparately()
    {
        var worker = Worker(O2Rules());
        await worker.CheckOnceAsync(Token);
        for (var i = 0; i < 5; i++)
        {
            // Serwer zamknął połączenie milczące między sprawdzeniami; ponowienie po minucie łączy się od nowa.
            _time.Advance(TimeSpan.FromMinutes(10));
            _session.FailNextOpen = new IOException("serwer się rozłączył");
            Assert.False((await worker.CheckOnceAsync(Token)).Success);
            _time.Advance(TimeSpan.FromMinutes(1));
            Assert.True((await worker.CheckOnceAsync(Token)).Success);
        }

        Assert.Equal(6, _connector.Connects);
        Assert.Empty(_store.Actions);
    }

    [Fact]
    public async Task OutageLongerThanLimitIsRecordedWithAllAttempts()
    {
        await RunOutageAsync(Worker(O2Rules()), [0, 1, 3, 8], 18);

        Assert.All(_store.Actions, a => Assert.Equal(ActionKind.Error, a.Kind));
        Assert.Equal([0, 1, 3, 8], _store.Actions.Select(a => (int)(a.At - Start).TotalMinutes));
    }

    [Fact]
    public async Task OngoingOutageIsRecordedOnceItExceedsLimit()
    {
        var worker = Worker(O2Rules());
        await RunOutageAsync(worker, [0, 1, 3, 8], null);
        Assert.Empty(_store.Actions);

        _time.Now = Start;
        await RunOutageAsync(worker, [18, 33], 63);

        Assert.Equal([0, 1, 3, 8, 18, 33], _store.Actions.Select(a => (int)(a.At - Start).TotalMinutes));
    }

    [Fact]
    public async Task OutageLengthSurvivesConfigurationChange()
    {
        await RunOutageAsync(Worker(O2Rules()), [0, 1, 3, 8], null);

        // Zmiana konfiguracji: nowa pętla konta, wspólny stan agenta.
        _time.Now = Start;
        await RunOutageAsync(Worker(O2Rules()), [16], null);

        Assert.Equal(16, (int)(Assert.Single(_store.Actions).At - Start).TotalMinutes);
    }

    [Fact]
    public async Task OtherErrorsAreRecordedImmediately()
    {
        var worker = Worker(O2Rules());
        _connector.Failures.Enqueue(new InvalidOperationException("błąd programu"));

        await worker.CheckOnceAsync(Token);
        _time.Advance(TimeSpan.FromMinutes(1));
        await worker.CheckOnceAsync(Token);

        Assert.Contains("błąd programu", Assert.Single(_store.Actions).Message);
    }

    [Fact]
    public async Task RejectedLoginDuringOutageIsRecordedImmediately()
    {
        var worker = Worker(O2Rules());
        await RunOutageAsync(worker, [0], null);
        _connector.Failures.Enqueue(new MailboxAuthenticationException("Logowanie nie powiodło się."));
        _time.Advance(TimeSpan.FromMinutes(1));

        await worker.CheckOnceAsync(Token);

        Assert.Equal(2, _store.Actions.Count);
        Assert.StartsWith("Logowanie odrzucone", _store.Actions[^1].Message);
    }

    private static RuleSet BodyRules() => RuleSet.Compile(
    [
        Rule.Instance("sender-and-body-contains-any", new { sender = "olx.pl", fragments = new[] { "://rb.gy/" } }),
        Rule.Instance("subject-ends-with", new { text = " /o2" }),
    ]);

    private static FakeMessage OlxSpam(uint uid) => new()
    {
        Uid = uid,
        From = [new MessageSender("OLX", "noreply@olx.pl")],
        Body = "Odbierz płatność: https://rb.gy/abc",
        BodyError = new IOException("serwer się rozłączył"),
    };

    [Fact]
    public async Task ConnectionLossWhileReadingBodyDoesNotSkipMessage()
    {
        var worker = Worker(BodyRules());
        _session.Inbox.Add(FakeMessage.FromSender(4, "Jan", "jan@example.com"));
        await worker.CheckOnceAsync(Token);
        var spam = OlxSpam(6);
        _session.Inbox.Add(new FakeMessage { Uid = 5, Subject = "Promocja /o2" });
        _session.Inbox.Add(spam);

        var lost = await worker.CheckOnceAsync(Token);

        Assert.False(lost.Success);
        Assert.Equal(4u, _store.States[_account.Address].LastUid);
        Assert.Empty(_session.Moved);

        spam.BodyError = null;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await worker.CheckOnceAsync(Token)).Success);

        Assert.Equal([5u, 6u], _session.Moved);
        Assert.Equal(6u, _store.States[_account.Address].LastUid);
        Assert.Equal([ActionKind.Moved, ActionKind.Moved], _store.Actions.Select(a => a.Kind));
    }

    [Fact]
    public async Task MessageThatAlwaysBreaksConnectionIsSkippedAndReported()
    {
        var worker = Worker(BodyRules());
        var first = OlxSpam(5);
        var second = OlxSpam(6);
        _session.Inbox.Add(first);
        _session.Inbox.Add(second);
        _session.Inbox.Add(new FakeMessage { Uid = 7, Subject = "Promocja /o2" });

        for (var i = 0; i < 6; i++)
        {
            Assert.False((await worker.CheckOnceAsync(Token)).Success);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.True((await worker.CheckOnceAsync(Token)).Success);

        Assert.Equal([3, 3], new[] { first.BodyFetches, second.BodyFetches });
        Assert.Equal([7u], _session.Moved);
        Assert.Equal(7u, _store.States[_account.Address].LastUid);
        Assert.Equal(2, _store.Actions.Count(a => a.Kind == ActionKind.Error && a.Message!.Contains("pominięta")));
        Assert.Single(_store.Actions, a => a.Kind == ActionKind.Moved);
    }

    [Fact]
    public async Task MarkOldReadRunsHourlyNotOnEveryCheck()
    {
        var rules = RuleSet.Compile([Rule.Instance("mark-old-read", new { days = 7 })]);
        var worker = Worker(rules);
        _session.Inbox.Add(new FakeMessage { Uid = 1, Delivered = Start.AddDays(-10) });

        await worker.CheckOnceAsync(Token);
        Assert.Equal([1u], _session.MarkedSeen);

        _session.Inbox.Add(new FakeMessage { Uid = 2, Delivered = Start.AddDays(-10) });
        _time.Advance(TimeSpan.FromMinutes(30));
        await worker.CheckOnceAsync(Token);
        Assert.Equal([1u], _session.MarkedSeen);

        _time.Advance(TimeSpan.FromMinutes(31));
        await worker.CheckOnceAsync(Token);
        Assert.Equal([1u, 2u], _session.MarkedSeen);
    }

    [Fact]
    public async Task UnusablePasswordSkipsLoginAndIsReportedOnce()
    {
        var account = _account with { Password = "", PasswordProblem = "Konto konto@o2.example: hasło zaszyfrowano dla innego klucza agenta" };
        var worker = Worker(O2Rules(), account: account);

        var first = await worker.CheckOnceAsync(Token);
        var second = await worker.CheckOnceAsync(Token);

        Assert.False(first.Success);
        Assert.Equal(AccountWorker.AuthenticationRetryDelay, first.RetryAfter);
        Assert.Equal(0, _connector.Connects);
        Assert.Single(_store.Actions);
        Assert.Contains("innego klucza", _status.Get(account.Address)!.LastError);
        Assert.False(second.Success);
    }

    [Fact]
    public async Task DryRunRecordsWhatWouldHappen()
    {
        _session.Inbox.Add(FakeMessage.FromSender(5, "Play /o2", "o2@o2.pl"));

        await Worker(O2Rules(), dryRun: true).CheckOnceAsync(Token);

        Assert.Empty(_session.Moved);
        Assert.True(Assert.Single(_store.Actions).DryRun);
    }

    [Fact]
    public async Task RunWithIdleWaitsForNewMailUpToInterval()
    {
        var account = _account with { UseIdle = true, IntervalMinutes = 5 };
        var worker = Worker(O2Rules(), account: account);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _session.IdleResults.Enqueue(true);

        // Atrapa odpowiada od razu, więc pętla nie oddaje wątku – osobne zadanie.
        var run = Task.Run(() => worker.RunAsync(cancellation.Token), Token);
        while (Volatile.Read(ref _session.IdleWaitCount) < 2)
            await Task.Delay(10, Token);
        await cancellation.CancelAsync();
        await run;

        Assert.Equal(TimeSpan.FromMinutes(5), _session.LastIdleWait);
        Assert.True(_session.Disposed);
        Assert.Equal("IDLE, pełne sprawdzenie co 5 min", _status.Get(account.Address)!.Mode);
    }
}
