using System.Text.Json;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Tests;

/// <summary>Zegar stały, w strefie UTC (daty IMAP liczone od lokalnej daty zegara).</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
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

    public Task<InboxStatus> OpenInboxAsync(bool writable, CancellationToken cancellationToken)
    {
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

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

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
