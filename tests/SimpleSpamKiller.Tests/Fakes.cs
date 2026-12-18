using System.Text.Json;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Tests;

/// <summary>Zegar ustawiany ręcznie, w strefie UTC (daty IMAP liczone od lokalnej daty zegara).</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class FakeMessage : IMessageView
{
    public uint Uid { get; init; }

    public IReadOnlyList<MessageSender> From { get; init; } = [new MessageSender("Jan Kowalski", "jan@example.com")];

    public string Subject { get; init; } = "Zwykła wiadomość";

    public DateTimeOffset? Delivered { get; init; } = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    public bool IsSeen { get; set; }

    public string Body { get; init; } = string.Empty;

    public Exception? BodyError { get; init; }

    public int BodyFetches { get; private set; }

    public ValueTask<string> GetBodyTextAsync(CancellationToken cancellationToken)
    {
        BodyFetches++;
        return BodyError is null ? ValueTask.FromResult(Body) : ValueTask.FromException<string>(BodyError);
    }

    public static FakeMessage FromSender(uint uid, string? name, string address, string subject = "Temat") =>
        new() { Uid = uid, From = [new MessageSender(name, address)], Subject = subject };
}

/// <summary>Atrapa skrzynki: Odebrane jako lista wiadomości; zapisuje przeniesienia, oznaczenia i tryb otwarcia.</summary>
internal sealed class FakeMailboxSession : IMailboxSession
{
    public List<FakeMessage> Inbox { get; } = [];

    public uint UidValidity { get; set; } = 1000;

    public List<uint> Moved { get; } = [];

    public List<uint> MarkedSeen { get; } = [];

    public bool? OpenedWritable { get; private set; }

    public List<uint[]> FetchedBatches { get; } = [];

    public int UidSearches { get; private set; }

    public bool SupportsIdle { get; set; } = true;

    /// <summary>Wyniki kolejnych WaitForNewMailAsync (gdy pusto – false, „minął czas”).</summary>
    public Queue<bool> IdleResults { get; } = new();

    /// <summary>Liczba wywołań WaitForNewMailAsync (pole – czytane z innego wątku przez Volatile.Read).</summary>
    public int IdleWaitCount;

    public TimeSpan? LastIdleWait { get; private set; }

    public bool Disposed { get; private set; }

    public Task<bool> WaitForNewMailAsync(TimeSpan maxWait, CancellationToken cancellationToken)
    {
        LastIdleWait = maxWait;
        Interlocked.Increment(ref IdleWaitCount);
        bool result;
        lock (IdleResults)
            result = IdleResults.TryDequeue(out var next) && next;
        return Task.FromResult(result);
    }

    /// <summary>Błąd zgłaszany przy następnym otwarciu Odebranych (zerwane połączenie w trakcie sprawdzenia).</summary>
    public Exception? FailNextOpen { get; set; }

    public Task<InboxStatus> OpenInboxAsync(bool writable, CancellationToken cancellationToken)
    {
        if (FailNextOpen is { } failure)
        {
            FailNextOpen = null;
            return Task.FromException<InboxStatus>(failure);
        }

        OpenedWritable = writable;
        var uidNext = Inbox.Count == 0 ? 1 : Inbox.Max(m => m.Uid) + 1;
        return Task.FromResult(new InboxStatus(UidValidity, uidNext, Inbox.Count));
    }

    public Task<IReadOnlyList<uint>> SearchDeliveredSinceAsync(DateOnly since, CancellationToken cancellationToken) =>
        Uids(m => DateOnly.FromDateTime(m.Delivered!.Value.UtcDateTime) >= since);

    public Task<IReadOnlyList<uint>> SearchUidsAfterAsync(uint lastUid, CancellationToken cancellationToken)
    {
        UidSearches++;
        // Jak IMAP „n:*”: przy braku nowszych zwraca ostatnią wiadomość.
        var newer = Inbox.Where(m => m.Uid > lastUid).Select(m => m.Uid).ToList();
        if (newer.Count == 0 && Inbox.Count > 0)
            newer.Add(Inbox.Max(m => m.Uid));
        return Task.FromResult<IReadOnlyList<uint>>(newer);
    }

    public Task<IReadOnlyList<uint>> SearchUnseenDeliveredBeforeAsync(DateOnly before, CancellationToken cancellationToken) =>
        Uids(m => !m.IsSeen && DateOnly.FromDateTime(m.Delivered!.Value.UtcDateTime) < before);

    public Task<IReadOnlyList<IMessageView>> FetchAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        FetchedBatches.Add([.. uids]);
        return Task.FromResult<IReadOnlyList<IMessageView>>(Inbox.Where(m => uids.Contains(m.Uid)).ToList());
    }

    public Task MoveToSpamAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        Moved.AddRange(uids);
        Inbox.RemoveAll(m => uids.Contains(m.Uid));
        return Task.CompletedTask;
    }

    public Task MarkSeenAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        MarkedSeen.AddRange(uids);
        foreach (var message in Inbox.Where(m => uids.Contains(m.Uid)))
            message.IsSeen = true;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private Task<IReadOnlyList<uint>> Uids(Func<FakeMessage, bool> predicate) =>
        Task.FromResult<IReadOnlyList<uint>>(Inbox.Where(predicate).Select(m => m.Uid).ToList());
}

internal static class Rule
{
    /// <summary>Instancja reguły z parametrami podanymi jak w JSON, np. <c>new { text = " /o2" }</c>.</summary>
    public static RuleInstanceConfig Instance(string definition, object parameters, RuleMode mode = RuleMode.Active, string? id = null)
    {
        var json = JsonSerializer.SerializeToElement(parameters);
        var values = json.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        id ??= definition;
        return new RuleInstanceConfig(id, definition, $"Reguła {id}", mode, values);
    }
}

/// <summary>Atrapa logowania: zwraca wciąż tę samą skrzynkę albo zgłasza kolejne zaplanowane błędy.</summary>
internal sealed class FakeConnector(FakeMailboxSession session) : IMailboxConnector
{
    public Queue<Exception> Failures { get; } = new();

    public int Connects { get; private set; }

    public Task<IMailboxSession> ConnectAsync(AccountConfig account, CancellationToken cancellationToken)
    {
        Connects++;
        if (Failures.TryDequeue(out var failure))
            return Task.FromException<IMailboxSession>(failure);
        return Task.FromResult<IMailboxSession>(session);
    }

    public bool IsConnectionLoss(Exception exception) => exception is IOException;
}

internal sealed class InMemoryAgentStore : SimpleSpamKiller.Core.Agent.IAgentStore
{
    public Dictionary<string, SimpleSpamKiller.Core.Agent.AccountState> States { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<SimpleSpamKiller.Core.Agent.ActionRecord> Actions { get; } = [];

    public List<SimpleSpamKiller.Core.Agent.SentReport> Reports { get; } = [];

    public DateTimeOffset? PrunedBefore { get; private set; }

    public Task<SimpleSpamKiller.Core.Agent.AccountState?> GetAccountStateAsync(string address, CancellationToken cancellationToken) =>
        Task.FromResult(States.GetValueOrDefault(address));

    public Task SaveAccountStateAsync(SimpleSpamKiller.Core.Agent.AccountState state, CancellationToken cancellationToken)
    {
        States[state.Address] = state;
        return Task.CompletedTask;
    }

    public Task AddActionsAsync(IReadOnlyCollection<SimpleSpamKiller.Core.Agent.ActionRecord> actions, CancellationToken cancellationToken)
    {
        Actions.AddRange(actions);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SimpleSpamKiller.Core.Agent.ActionRecord>> GetActionsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SimpleSpamKiller.Core.Agent.ActionRecord>>(Actions.Where(a => a.At >= from && a.At < to).ToList());

    public Task<SimpleSpamKiller.Core.Agent.SentReport?> GetLastReportAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Reports.OrderByDescending(r => r.Day).FirstOrDefault());

    public Task SaveReportAsync(SimpleSpamKiller.Core.Agent.SentReport report, CancellationToken cancellationToken)
    {
        Reports.Add(report);
        return Task.CompletedTask;
    }

    public Task PruneActionsAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        PrunedBefore = before;
        Actions.RemoveAll(a => a.At < before);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingReportSender : SimpleSpamKiller.Core.Reports.IReportSender
{
    public List<(IReadOnlyList<string> Recipients, SimpleSpamKiller.Core.Reports.ReportMessage Message)> Sent { get; } = [];

    public Queue<Exception> Failures { get; } = new();

    public Task SendAsync(GmailConfig gmail, IReadOnlyList<string> recipients, SimpleSpamKiller.Core.Reports.ReportMessage message, CancellationToken cancellationToken)
    {
        if (Failures.TryDequeue(out var failure))
            return Task.FromException(failure);
        Sent.Add((recipients, message));
        return Task.CompletedTask;
    }
}
