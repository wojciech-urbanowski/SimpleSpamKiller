using Microsoft.Extensions.Logging.Abstractions;
using SimpleSpamKiller.Core.Agent;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Reports;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

public class ReportScheduleTests
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    [Theory]
    [InlineData("2026-12-08T22:54:59Z", "2026-12-07")] // 23:54:59 w Warszawie (zima, UTC+1)
    [InlineData("2026-12-08T22:55:00Z", "2026-12-08")]
    [InlineData("2026-12-09T05:00:00Z", "2026-12-08")]
    [InlineData("2026-07-08T21:55:00Z", "2026-07-08")] // lato, UTC+2
    [InlineData("2026-07-08T21:54:00Z", "2026-07-07")]
    public void LatestDueDayUsesReportTimeZone(string now, string expected)
    {
        var day = ReportSchedule.LatestDueDay(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture), new TimeOnly(23, 55), Warsaw);

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), day);
    }
}

public class ReportServiceTests
{
    // 2026-12-08 22:55 UTC = 23:55 w Warszawie.
    private static readonly DateTimeOffset ReportTime = new(2026, 12, 8, 22, 55, 0, TimeSpan.Zero);
    private static readonly AgentInfo Agent = new("0.0.1", "test", ReportTime.AddDays(-2), false);

    private readonly FixedTime _time = new(ReportTime.AddHours(-1));
    private readonly InMemoryAgentStore _store = new();
    private readonly RecordingReportSender _sender = new();
    private readonly AgentStatus _status = new(ReportTime.AddDays(-2));
    private readonly AgentConfig _config = new(
        [new AccountConfig("konto@o2.example", null, "haslo", "o2")],
        [],
        7,
        new ReportConfig(new TimeOnly(23, 55), "Europe/Warsaw", ["ja@example.com"]),
        new GmailConfig("nadawca@example.com", "haslo-aplikacji"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ReportService Service(IReportSender? sender = null) =>
        new(_store, sender ?? _sender, _status, Agent, _time, NullLogger.Instance);

    [Fact]
    public async Task SendsOncePerDayAfterReportTime()
    {
        _store.Reports.Add(new SentReport(new DateOnly(2026, 12, 7), ReportTime.AddDays(-1), ReportTime.AddDays(-1), ReportTime.AddDays(-1)));
        _store.Actions.Add(new ActionRecord(ReportTime.AddHours(-3), "konto@o2.example", ActionKind.Moved, "r", "Reklamy o2", "Play /o2 <o2@o2.pl>", "Abonament"));
        var service = Service();
        var rules = RuleSet.Compile([]);

        Assert.False(await service.TickAsync(_config, rules, Token)); // 22:55 – jeszcze nie pora
        _time.Now = ReportTime.AddSeconds(30);
        Assert.True(await service.TickAsync(_config, rules, Token));
        _time.Now = ReportTime.AddMinutes(5);
        Assert.False(await service.TickAsync(_config, rules, Token));

        var (recipients, message) = Assert.Single(_sender.Sent);
        Assert.Equal(["ja@example.com"], recipients);
        Assert.Contains("wycięto 1", message.Subject);
        var report = _store.Reports.Last();
        Assert.Equal(new DateOnly(2026, 12, 8), report.Day);
        Assert.Equal(ReportTime.AddDays(-1), report.PeriodStart);
    }

    [Fact]
    public async Task FirstEverReportIsOnlyForReportTimeAfterAgentStart()
    {
        // Pusta baza, start 8.12 o 10:00 w Warszawie: pora 7.12 23:55 była przed startem – bez „zaległego” raportu.
        var startedAt = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        var service = new ReportService(_store, _sender, new AgentStatus(startedAt), Agent, _time, NullLogger.Instance);
        var rules = RuleSet.Compile([]);

        _time.Now = startedAt.AddMinutes(1);
        Assert.False(await service.TickAsync(_config, rules, Token));
        _time.Now = ReportTime;
        Assert.True(await service.TickAsync(_config, rules, Token));

        var report = Assert.Single(_store.Reports);
        Assert.Equal(new DateOnly(2026, 12, 8), report.Day);
        Assert.Equal(startedAt, report.PeriodStart);
    }

    [Theory]
    [InlineData("2026-12-08", "23:55", "2026-12-08T22:55:00+00:00")]
    [InlineData("2026-07-08", "23:55", "2026-07-08T21:55:00+00:00")]
    [InlineData("2027-03-28", "02:30", "2027-03-28T01:30:00+00:00")] // nie ma 02:30 przy zmianie czasu – 03:30 CEST
    public void ReportInstantFollowsTimeZoneRules(string day, string time, string expected)
    {
        var warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        var invariant = System.Globalization.CultureInfo.InvariantCulture;

        var instant = ReportSchedule.ReportInstant(DateOnly.Parse(day, invariant), TimeOnly.Parse(time, invariant), warsaw);

        Assert.Equal(DateTimeOffset.Parse(expected, invariant), instant);
    }

    [Fact]
    public async Task MissedReportIsSentAfterStartAndNextOneContinuesThePeriod()
    {
        _store.Reports.Add(new SentReport(new DateOnly(2026, 12, 6), ReportTime.AddDays(-2), ReportTime.AddDays(-2), ReportTime.AddDays(-2)));
        var service = Service();
        var rules = RuleSet.Compile([]);

        // Agent wyłączony 7.12 o 23:55, start 8.12 rano: raport za 7.12 od razu.
        _time.Now = ReportTime.AddHours(-14);
        Assert.True(await service.TickAsync(_config, rules, Token));
        Assert.Equal(new DateOnly(2026, 12, 7), _store.Reports.Last().Day);

        _time.Now = ReportTime;
        Assert.True(await service.TickAsync(_config, rules, Token));
        var last = _store.Reports.Last();
        Assert.Equal(new DateOnly(2026, 12, 8), last.Day);
        Assert.Equal(ReportTime.AddHours(-14), last.PeriodStart);
    }

    [Fact]
    public async Task FailedSendIsRetriedLaterAndNotMarkedSent()
    {
        _sender.Failures.Enqueue(new IOException("smtp niedostępny"));
        var service = Service();
        var rules = RuleSet.Compile([]);
        _time.Now = ReportTime;

        Assert.False(await service.TickAsync(_config, rules, Token));
        Assert.Empty(_store.Reports);
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.False(await service.TickAsync(_config, rules, Token));
        _time.Advance(ReportService.RetryAfterFailure);
        Assert.True(await service.TickAsync(_config, rules, Token));
        Assert.Single(_store.Reports);
    }

    [Fact]
    public async Task RejectedGmailLoginIsRetriedRarelyButAtOnceAfterConfigChange()
    {
        _sender.Failures.Enqueue(new ReportSenderAuthenticationException("Gmail odrzucił logowanie"));
        var service = Service();
        var rules = RuleSet.Compile([]);
        _time.Now = ReportTime;

        Assert.False(await service.TickAsync(_config, rules, Token));
        _time.Advance(ReportService.RetryAfterFailure + TimeSpan.FromMinutes(1));
        Assert.False(await service.TickAsync(_config, rules, Token)); // to samo hasło – czeka 2 h

        Assert.Contains("Gmail odrzucił logowanie", _status.ReportProblem);   // panel, zakładka Stan

        var corrected = _config with { Gmail = new GmailConfig("nadawca@example.com", "nowe-haslo") };
        Assert.True(await service.TickAsync(corrected, rules, Token));
        Assert.Single(_store.Reports);
        Assert.Null(_status.ReportProblem);
    }

    [Fact]
    public async Task WithoutReportOrGmailSectionNothingIsSent()
    {
        _time.Now = ReportTime;
        var rules = RuleSet.Compile([]);

        Assert.False(await Service().TickAsync(_config with { Report = null }, rules, Token));
        Assert.Null(_status.ReportProblem);   // raport wyłączony to nie problem
        Assert.False(await Service().TickAsync(_config with { Gmail = null }, rules, Token));
        Assert.Contains("brak nadawcy", _status.ReportProblem);
        Assert.Empty(_sender.Sent);
        Assert.Empty(_store.Reports);
    }
}

public class DailyReportBuilderTests
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 22, 55, 0, TimeSpan.Zero);

    [Fact]
    public void SampleReportHasCountsAndAllAccounts()
    {
        var report = DailyReportBuilder.Build(ReportSamples.Create(Now, Warsaw));

        Assert.Equal("SimpleSpamKiller 08.12: wycięto 4, próbne 1 – problemy: 4", report.Subject);
        Assert.Contains("jan.kowalski@o2.example", report.Html);
        Assert.Contains("anna.nowak@o2.example", report.Html);
        Assert.Contains("NIE DZIAŁA", report.Html);
        Assert.Contains("2× (", report.Text); // dwa jednakowe błędy logowania zgrupowane (w HTML „×” jest encją)
        Assert.Contains("max-width:480px", report.Html);
        Assert.Contains("Play /o2", report.Text);
    }

    [Fact]
    public void DataIsHtmlEncoded()
    {
        var data = ReportSamples.Create(Now, Warsaw) with
        {
            Actions = [new ActionRecord(Now.AddHours(-1), "jan.kowalski@o2.example", ActionKind.Moved, "r", "<b>reguła</b>", "Zły <zly@example.com>", "<script>alert(1)</script>")],
        };

        var report = DailyReportBuilder.Build(data);

        Assert.DoesNotContain("<script>", report.Html);
        Assert.Contains("&lt;script&gt;", report.Html);
        Assert.Contains("&lt;b&gt;reguła&lt;/b&gt;", report.Html);
    }

    [Fact]
    public void LongListsAreCapped()
    {
        var actions = Enumerable.Range(0, DailyReportBuilder.MaxListedMessages + 7)
            .Select(i => new ActionRecord(Now.AddMinutes(-i), "jan.kowalski@o2.example", ActionKind.Moved, "r", "Reguła", "x@example.com", $"Temat {i}"))
            .ToList();
        var data = ReportSamples.Create(Now, Warsaw) with { Actions = actions, RuleProblems = [] };

        var report = DailyReportBuilder.Build(data);

        Assert.Contains("… i jeszcze 7", report.Html);
        Assert.StartsWith($"SimpleSpamKiller 08.12: wycięto {DailyReportBuilder.MaxListedMessages + 7}", report.Subject);
    }

    [Fact]
    public void DryRunAgentIsMarked()
    {
        var sample = ReportSamples.Create(Now, Warsaw);
        var data = sample with { Agent = sample.Agent with { DryRun = true } };

        var report = DailyReportBuilder.Build(data);

        Assert.StartsWith("[tryb próbny]", report.Subject);
        Assert.Contains("nic nie zostało przeniesione", report.Html);
    }
}
