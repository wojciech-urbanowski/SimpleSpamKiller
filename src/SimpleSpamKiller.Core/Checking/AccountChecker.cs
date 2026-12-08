using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Core.Rules;

namespace SimpleSpamKiller.Core.Checking;

/// <summary>Które wiadomości z Odebranych sprawdzić.</summary>
public abstract record ScanScope
{
    private ScanScope()
    {
    }

    /// <summary>Dostarczone w ciągu ostatnich <paramref name="Days"/> dni (przegląd wsteczny).</summary>
    public sealed record Window(int Days) : ScanScope;

    /// <summary>
    /// Nowsze niż ostatnio sprawdzona (stan konta). Gdy serwer zmienił UIDVALIDITY, stare numery nic nie znaczą –
    /// wtedy przegląd okna <paramref name="FallbackDays"/>.
    /// </summary>
    public sealed record AfterUid(uint UidValidity, uint LastUid, int FallbackDays) : ScanScope;
}

/// <summary>Opcje jednego sprawdzenia konta.</summary>
/// <param name="DryRun">Tylko odczyt: nic nie jest przenoszone ani oznaczane, wynik mówi, co by się stało.</param>
/// <param name="MarkOldRead">Czy wykonać reguły „oznacz stare jako przeczytane” (agent: raz na godzinę i przy przeglądzie okna).</param>
public sealed record CheckOptions(ScanScope Scope, bool DryRun = false, bool MarkOldRead = true);

/// <summary>
/// Sprawdzenie jednej skrzynki według reguł: wybór wiadomości, dopasowanie (najpierw reguły aktywne, potem próbne),
/// przeniesienie dopasowanych do spamu, reguły „oznacz stare jako przeczytane”. Nie zna IMAP – działa na
/// <see cref="IMailboxSession"/>, więc testuje się na atrapie.
/// </summary>
public sealed class AccountChecker(TimeProvider time)
{
    /// <summary>Ile wiadomości pobierać jednym poleceniem.</summary>
    public const int FetchBatchSize = 50;

    public async Task<AccountCheckResult> CheckAsync(
        IMailboxSession session,
        RuleSet rules,
        CheckOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(options);

        var result = new AccountCheckResult { DryRun = options.DryRun };
        var inbox = await session.OpenInboxAsync(writable: !options.DryRun, cancellationToken).ConfigureAwait(false);
        result.UidValidity = inbox.UidValidity;
        result.InboxCount = inbox.Count;

        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var (uids, lastUid) = await SelectAsync(session, options.Scope, inbox, today, result, cancellationToken).ConfigureAwait(false);
        result.LastUid = lastUid;

        var toMove = new List<uint>();
        foreach (var batch in uids.Order().Chunk(FetchBatchSize))
        {
            var messages = await session.FetchAsync(batch, cancellationToken).ConfigureAwait(false);
            foreach (var message in messages)
            {
                result.Scanned++;
                result.LastUid = Math.Max(result.LastUid, message.Uid);
                try
                {
                    var active = await FirstMatchAsync(rules.ActiveMessageRules, message, cancellationToken).ConfigureAwait(false);
                    if (active is not null)
                    {
                        result.Moved.Add(new RuleHit(MessageInfo.Of(message), active.Id, active.Name));
                        toMove.Add(message.Uid);
                        continue;
                    }

                    var test = await FirstMatchAsync(rules.TestMessageRules, message, cancellationToken).ConfigureAwait(false);
                    if (test is not null)
                        result.TestMatches.Add(new RuleHit(MessageInfo.Of(message), test.Id, test.Name));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    result.Errors.Add($"Wiadomość {MessageInfo.Of(message)}: {e.Message}");
                }
            }
        }

        if (toMove.Count > 0 && !options.DryRun)
            await session.MoveToSpamAsync(toMove, cancellationToken).ConfigureAwait(false);

        foreach (var rule in options.MarkOldRead ? rules.MarkOldReadRules : [])
        {
            var before = today.AddDays(-rule.Days);
            var unseen = await session.SearchUnseenDeliveredBeforeAsync(before, cancellationToken).ConfigureAwait(false);
            var applied = rule.Mode == Config.RuleMode.Active && !options.DryRun;
            if (applied && unseen.Count > 0)
                await session.MarkSeenAsync(unseen, cancellationToken).ConfigureAwait(false);
            result.MarkedRead.Add(new MarkReadResult(rule.Id, rule.Name, rule.Days, unseen.Count, applied));
        }

        return result;
    }

    private static async Task<(IReadOnlyList<uint> Uids, uint LastUid)> SelectAsync(
        IMailboxSession session,
        ScanScope scope,
        InboxStatus inbox,
        DateOnly today,
        AccountCheckResult result,
        CancellationToken cancellationToken)
    {
        switch (scope)
        {
            case ScanScope.AfterUid after when after.UidValidity == inbox.UidValidity:
                // Na Odebranych bez nowej poczty (UIDNEXT nie ruszył) nie ma czego szukać.
                if (inbox.UidNext != 0 && inbox.UidNext <= after.LastUid + 1)
                    return ([], after.LastUid);
                var newer = await session.SearchUidsAfterAsync(after.LastUid, cancellationToken).ConfigureAwait(false);
                return (newer.Where(u => u > after.LastUid).ToList(), after.LastUid);

            case ScanScope.AfterUid after:
                result.WindowScan = true;
                return (await session.SearchDeliveredSinceAsync(today.AddDays(-after.FallbackDays), cancellationToken).ConfigureAwait(false), 0);

            case ScanScope.Window window:
                result.WindowScan = true;
                return (await session.SearchDeliveredSinceAsync(today.AddDays(-window.Days), cancellationToken).ConfigureAwait(false), 0);

            default:
                throw new ArgumentOutOfRangeException(nameof(scope));
        }
    }

    private static async Task<MessageRule?> FirstMatchAsync(
        IReadOnlyList<MessageRule> rules,
        IMessageView message,
        CancellationToken cancellationToken)
    {
        foreach (var rule in rules)
        {
            if (await rule.MatchesAsync(message, cancellationToken).ConfigureAwait(false))
                return rule;
        }

        return null;
    }
}
