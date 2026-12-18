using SimpleSpamKiller.Core.Checking;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Tests;

public class AccountCheckerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly AccountChecker _checker = new(new FixedTime(Now), e => e is IOException);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MovesMatchingMessagesAndReportsRule()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(FakeMessage.FromSender(1, "Oferta /o2", "o2@o2.pl", "Promocja"));
        session.Inbox.Add(FakeMessage.FromSender(2, "Jan", "jan@example.com", "Obiad"));
        var rules = RuleSet.Compile([Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([1u], session.Moved);
        Assert.True(session.OpenedWritable);
        var hit = Assert.Single(result.Moved);
        Assert.Equal("sender-name-ends-with", hit.RuleId);
        Assert.Equal("Oferta /o2 <o2@o2.pl>", hit.Message.From);
        Assert.Equal(2, result.Scanned);
        Assert.True(result.WindowScan);
        Assert.Equal(2u, result.LastUid);
    }

    [Fact]
    public async Task DryRunOpensReadOnlyAndChangesNothing()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(FakeMessage.FromSender(1, "Oferta /o2", "o2@o2.pl"));
        session.Inbox.Add(new FakeMessage { Uid = 2, Delivered = Now.AddDays(-30) });
        var rules = RuleSet.Compile(
        [
            Rule.Instance("sender-name-ends-with", new { address = "o2@o2.pl", text = " /o2" }),
            Rule.Instance("mark-old-read", new { days = 7 }),
        ]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7), DryRun: true), Token);

        Assert.False(session.OpenedWritable);
        Assert.Empty(session.Moved);
        Assert.Empty(session.MarkedSeen);
        Assert.Single(result.Moved);
        var marked = Assert.Single(result.MarkedRead);
        Assert.Equal(1, marked.Count);
        Assert.False(marked.Applied);
    }

    [Fact]
    public async Task ActiveRuleWinsOverEarlierTestRule()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 1, Subject = "Wielka promocja /o2" });
        session.Inbox.Add(new FakeMessage { Uid = 2, Subject = "Mała promocja" });
        var rules = RuleSet.Compile(
        [
            Rule.Instance("subject-contains", new { text = "promocja" }, RuleMode.Test, id: "test"),
            Rule.Instance("subject-ends-with", new { text = " /o2" }, id: "active"),
        ]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([1u], session.Moved);
        Assert.Equal("active", Assert.Single(result.Moved).RuleId);
        var test = Assert.Single(result.TestMatches);
        Assert.Equal(2u, test.Message.Uid);
        Assert.Equal("test", test.RuleId);
    }

    [Fact]
    public async Task WindowSkipsMessagesDeliveredBeforeIt()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 1, Subject = "x /o2", Delivered = Now.AddDays(-8) });
        session.Inbox.Add(new FakeMessage { Uid = 2, Subject = "y /o2", Delivered = Now.AddDays(-7) });
        var rules = RuleSet.Compile([Rule.Instance("subject-ends-with", new { text = " /o2" })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([2u], session.Moved);
        Assert.Equal(1, result.Scanned);
    }

    [Fact]
    public async Task AfterUidChecksOnlyNewerMessages()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 10, Subject = "stara /o2" });
        session.Inbox.Add(new FakeMessage { Uid = 11, Subject = "nowa /o2" });
        var rules = RuleSet.Compile([Rule.Instance("subject-ends-with", new { text = " /o2" })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.AfterUid(1000, 10, 7)), Token);

        Assert.Equal([11u], session.Moved);
        Assert.False(result.WindowScan);
        Assert.Equal(11u, result.LastUid);
    }

    [Fact]
    public async Task AfterUidWithoutNewMailDoesNotSearch()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 10, Subject = "stara /o2" });
        var rules = RuleSet.Compile([Rule.Instance("subject-ends-with", new { text = " /o2" })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.AfterUid(1000, 10, 7)), Token);

        Assert.Equal(0, session.UidSearches);
        Assert.Empty(session.FetchedBatches);
        Assert.Equal(10u, result.LastUid);
        Assert.Equal(0, result.Scanned);
    }

    [Fact]
    public async Task ChangedUidValidityFallsBackToWindow()
    {
        var session = new FakeMailboxSession { UidValidity = 2000 };
        session.Inbox.Add(new FakeMessage { Uid = 3, Subject = "a /o2" });
        session.Inbox.Add(new FakeMessage { Uid = 4, Subject = "b /o2", Delivered = Now.AddDays(-30) });
        var rules = RuleSet.Compile([Rule.Instance("subject-ends-with", new { text = " /o2" })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.AfterUid(1000, 50, 7)), Token);

        Assert.True(result.WindowScan);
        Assert.Equal([3u], session.Moved);
        Assert.Equal(2000u, result.UidValidity);
        Assert.Equal(3u, result.LastUid);
    }

    [Fact]
    public async Task FetchesInBatches()
    {
        var session = new FakeMailboxSession();
        for (uint uid = 1; uid <= 120; uid++)
            session.Inbox.Add(new FakeMessage { Uid = uid });

        var result = await _checker.CheckAsync(session, RuleSet.Compile([]), new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([50, 50, 20], session.FetchedBatches.Select(b => b.Length));
        Assert.Equal(120, result.Scanned);
    }

    [Fact]
    public async Task BodyErrorIsRecordedAndCheckGoesOn()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 1, From = [new MessageSender("OLX", "noreply@olx.pl")], BodyError = new FormatException("zepsuta treść") });
        session.Inbox.Add(new FakeMessage { Uid = 2, Subject = "x /o2" });
        var rules = RuleSet.Compile(
        [
            Rule.Instance("sender-and-body-contains-any", new { sender = "olx.pl", fragments = new[] { "://rb.gy/" } }),
            Rule.Instance("subject-ends-with", new { text = " /o2" }),
        ]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([2u], session.Moved);
        Assert.Contains("zepsuta treść", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task MarkOldReadMarksOnlyUnseenOlderThanDays()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 1, Delivered = Now.AddDays(-10) });
        session.Inbox.Add(new FakeMessage { Uid = 2, Delivered = Now.AddDays(-10), IsSeen = true });
        session.Inbox.Add(new FakeMessage { Uid = 3, Delivered = Now.AddDays(-7) });
        session.Inbox.Add(new FakeMessage { Uid = 4, Delivered = Now.AddDays(-1) });
        var rules = RuleSet.Compile([Rule.Instance("mark-old-read", new { days = 7 })]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Equal([1u], session.MarkedSeen);
        var marked = Assert.Single(result.MarkedRead);
        Assert.True(marked.Applied);
        Assert.Equal(1, marked.Count);
    }

    [Fact]
    public async Task MarkOldReadInTestModeOnlyCounts()
    {
        var session = new FakeMailboxSession();
        session.Inbox.Add(new FakeMessage { Uid = 1, Delivered = Now.AddDays(-10) });
        var rules = RuleSet.Compile([Rule.Instance("mark-old-read", new { days = 7 }, RuleMode.Test)]);

        var result = await _checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(7)), Token);

        Assert.Empty(session.MarkedSeen);
        Assert.Equal(1, Assert.Single(result.MarkedRead).Count);
    }
}
