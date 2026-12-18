using MailKit;
using MailKit.Search;
using MimeKit;
using SimpleSpamKiller.Core.Checking;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Rules;
using SimpleSpamKiller.Mail;

namespace SimpleSpamKiller.Tests;

/// <summary>
/// Próby na żywo na koncie testowym o2 – tylko na żądanie: <c>SSK_IMAP_TESTS=1</c> i plik <c>local/test-account.json</c>.
/// Wiadomości nie są wysyłane: test wkłada je do Odebranych poleceniem IMAP APPEND, uruchamia silnik i na końcu usuwa
/// wszystko, co włożył (z Odebranych i ze Spamu). Reguły mają w parametrach znacznik przebiegu, więc nie ruszają innych
/// wiadomości konta – wyjątek: reguła „oznacz stare jako przeczytane” oznacza też stare nieprzeczytane wiadomości konta.
/// </summary>
public class ImapLiveTests
{
    private const string EnabledVariable = "SSK_IMAP_TESTS";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EngineMovesAppendedSpamAndLeavesTheRest()
    {
        var account = RequireTestAccount();
        var run = Guid.NewGuid().ToString("N")[..8];
        var connector = new ImapMailboxConnector();

        var ads = Message(run, "a", "Reklama /ssk" + run, $"ssk-{run}@example.com", "Oferta", "Treść");
        var polish = Message(run, "b", "Jan Testowy", "jan@example.com", $"Zażółć gęślą jaźń [SSK{run}]", "Treść");
        var scam = Message(run, "c", "OLX", $"olx-{run}@example.com", "Płatność", null, $"<p>Kliknij <a href=\"https://rb.gy/{run}\">tutaj</a></p>");
        var olxOk = Message(run, "d", "OLX", $"olx-{run}@example.com", "Twoje ogłoszenie", "Zwykła treść bez linków");
        var testOnly = Message(run, "e", "Ktoś", "ktos@example.com", $"tryb-proby {run}", "Treść");
        var old = Message(run, "f", "Ktoś", "ktos@example.com", $"stara {run}", "Treść");
        var all = new[] { ads, polish, scam, olxOk, testOnly, old };

        var rules = RuleSet.Compile(
        [
            Rule.Instance("sender-name-ends-with", new { address = $"ssk-{run}@example.com", text = " /ssk" + run }, id: "a"),
            Rule.Instance("subject-ends-with", new { text = $"[ssk{run}]" }, id: "b"),
            Rule.Instance("sender-and-body-contains-any", new { sender = $"olx-{run}@", fragments = new[] { "://rb.gy/" } }, id: "c"),
            Rule.Instance("subject-contains", new { text = $"tryb-proby {run}" }, RuleMode.Test, id: "e"),
            Rule.Instance("mark-old-read", new { days = 7 }, id: "f"),
        ]);
        Assert.Empty(rules.Problems);

        await using var session = (ImapMailboxSession)await connector.ConnectAsync(account, Token);
        try
        {
            var inbox = session.Client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadWrite, Token);
            foreach (var message in all)
            {
                var delivered = message == old ? DateTimeOffset.Now.AddDays(-30) : DateTimeOffset.Now;
                await inbox.AppendAsync(new AppendRequest(message, MessageFlags.None, delivered), Token);
            }

            var checker = new AccountChecker(TimeProvider.System, connector.IsConnectionLoss);

            // Najpierw tryb próbny: dopasowania są, zmian nie ma.
            var dry = await checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(1), DryRun: true), Token);
            Assert.Equal(["a", "b", "c"], dry.Moved.Where(h => h.Message.From.Contains(run) || h.Message.Subject.Contains(run, StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => h.RuleId).Select(h => h.RuleId));
            Assert.Contains(dry.TestMatches, h => h.RuleId == "e");
            Assert.Contains(dry.Moved, h => h.RuleId == "b" && h.Message.Subject == $"Zażółć gęślą jaźń [SSK{run}]");
            Assert.True(dry.MarkedRead.Single().Count >= 1);
            Assert.False(dry.MarkedRead.Single().Applied);
            Assert.Empty(dry.Errors);

            var result = await checker.CheckAsync(session, rules, new CheckOptions(new ScanScope.Window(1)), Token);
            Assert.Empty(result.Errors);
            Assert.Equal(3, result.Moved.Count(h => h.RuleId is "a" or "b" or "c"));

            await inbox.OpenAsync(FolderAccess.ReadWrite, Token);
            var spam = await session.GetSpamFolderAsync(Token);
            await spam.OpenAsync(FolderAccess.ReadOnly, Token);
            Assert.Single(await spam.SearchAsync(SearchQuery.HeaderContains("Message-Id", ads.MessageId!), Token));
            Assert.Single(await spam.SearchAsync(SearchQuery.HeaderContains("Message-Id", polish.MessageId!), Token));
            Assert.Single(await spam.SearchAsync(SearchQuery.HeaderContains("Message-Id", scam.MessageId!), Token));

            await inbox.OpenAsync(FolderAccess.ReadOnly, Token);
            Assert.Single(await inbox.SearchAsync(SearchQuery.HeaderContains("Message-Id", olxOk.MessageId!), Token));
            Assert.Single(await inbox.SearchAsync(SearchQuery.HeaderContains("Message-Id", testOnly.MessageId!), Token));
            var oldUid = Assert.Single(await inbox.SearchAsync(SearchQuery.HeaderContains("Message-Id", old.MessageId!), Token));
            var oldFlags = Assert.Single(await inbox.FetchAsync([oldUid], MessageSummaryItems.Flags, Token));
            Assert.True(oldFlags.Flags!.Value.HasFlag(MessageFlags.Seen));
        }
        finally
        {
            await CleanUpAsync(session, run);
        }
    }

    [Fact]
    public async Task ServerAdvertisesExpectedExtensions()
    {
        var account = RequireTestAccount();
        await using var session = (ImapMailboxSession)await new ImapMailboxConnector().ConnectAsync(account, Token);

        // Rozpoznanie z 2026-12-08 (HISTORIA.md): o2 ma IDLE, MOVE i UIDPLUS (UID EXPUNGE przy sprzątaniu).
        Assert.True(session.SupportsIdle);
        Assert.Contains("MOVE", session.CapabilityNames);
        Assert.Contains("UIDPLUS", session.CapabilityNames);
        var spam = await session.GetSpamFolderAsync(Token);
        Assert.False(string.IsNullOrEmpty(spam.FullName));
    }

    private static AccountConfig RequireTestAccount()
    {
        var path = TestAccount.FindLocal();
        Assert.SkipUnless(Environment.GetEnvironmentVariable(EnabledVariable) == "1" && path is not null,
            $"Próba na żywo – wymaga {EnabledVariable}=1 i pliku {TestAccount.LocalPath}.");
        return TestAccount.Load(path!);
    }

    private static MimeMessage Message(string run, string tag, string fromName, string fromAddress, string subject, string? text, string? html = null)
    {
        var body = new BodyBuilder { TextBody = text, HtmlBody = html };
        var message = new MimeMessage
        {
            Subject = subject,
            Body = body.ToMessageBody(),
            MessageId = $"ssk-test-{run}-{tag}@simplespamkiller.invalid",
            Date = DateTimeOffset.Now,
        };
        message.From.Add(new MailboxAddress(fromName, fromAddress));
        message.To.Add(new MailboxAddress("Test", "test@example.com"));
        return message;
    }

    /// <summary>
    /// Usuwa z Odebranych i Spamu wszystko, co włożył ten przebieg, i sprawdza, że nic nie zostało. Szuka po stronie klienta
    /// w kopertach ostatnich wiadomości: wyszukiwanie IMAP w o2 nie dopasowuje fragmentu Message-ID (tylko cały) – stara
    /// wersja sprzątania przez to nic nie znajdowała (HISTORIA.md, 2026-12-08).
    /// </summary>
    private static async Task CleanUpAsync(ImapMailboxSession session, string run)
    {
        var marker = $"ssk-test-{run}-";
        var spam = await session.GetSpamFolderAsync(CancellationToken.None);
        foreach (var folder in new[] { session.Client.Inbox, spam })
        {
            await folder.OpenAsync(FolderAccess.ReadWrite, CancellationToken.None);
            var uids = await FindAsync(folder, marker);
            if (uids.Count > 0)
            {
                await folder.AddFlagsAsync(uids, MessageFlags.Deleted, silent: true, CancellationToken.None);
                await folder.ExpungeAsync(uids, CancellationToken.None);
            }

            Assert.Empty(await FindAsync(folder, marker));
        }
    }

    private static async Task<List<UniqueId>> FindAsync(IMailFolder folder, string marker)
    {
        if (folder.Count == 0)
            return [];
        var recent = await folder.FetchAsync(Math.Max(0, folder.Count - 100), -1, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, CancellationToken.None);
        return recent.Where(m => m.Envelope?.MessageId?.Contains(marker, StringComparison.Ordinal) == true).Select(m => m.UniqueId).ToList();
    }
}
