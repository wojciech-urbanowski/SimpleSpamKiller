namespace SimpleSpamKiller.Core.Agent;

/// <summary>Stan konta między sprawdzeniami: do którego UID wszystko sprawdzono i przy jakich regułach.</summary>
/// <param name="RulesFingerprint">Skrót reguł z ostatniego sprawdzenia – inny = przegląd okna wstecznego.</param>
public sealed record AccountState(string Address, uint UidValidity, uint LastUid, string RulesFingerprint, DateTimeOffset UpdatedAt);

/// <summary>Rodzaj wpisu w dzienniku akcji.</summary>
public enum ActionKind
{
    /// <summary>Wiadomość przeniesiona do spamu (w trybie próbnym agenta: byłaby przeniesiona).</summary>
    Moved,

    /// <summary>Dopasowanie reguły próbnej.</summary>
    TestMatch,

    /// <summary>Stare nieprzeczytane oznaczone jako przeczytane (<see cref="ActionRecord.Count"/> wiadomości).</summary>
    MarkedRead,

    /// <summary>Błąd sprawdzenia konta albo pojedynczej wiadomości.</summary>
    Error,
}

/// <summary>Wpis w dzienniku akcji – źródło raportu dziennego.</summary>
public sealed record ActionRecord(
    DateTimeOffset At,
    string Account,
    ActionKind Kind,
    string? RuleId = null,
    string? RuleName = null,
    string? Sender = null,
    string? Subject = null,
    DateTimeOffset? Delivered = null,
    int Count = 1,
    string? Message = null,
    bool DryRun = false);

/// <summary>Wysłany raport: dzień, którego dotyczy, i okres, który objął.</summary>
public sealed record SentReport(DateOnly Day, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, DateTimeOffset SentAt);

/// <summary>Lokalna baza agenta (implementacja: SQLite w <c>SimpleSpamKiller.Data</c>).</summary>
public interface IAgentStore
{
    Task<AccountState?> GetAccountStateAsync(string address, CancellationToken cancellationToken);

    Task SaveAccountStateAsync(AccountState state, CancellationToken cancellationToken);

    Task AddActionsAsync(IReadOnlyCollection<ActionRecord> actions, CancellationToken cancellationToken);

    /// <summary>Wpisy z okresu [od, do).</summary>
    Task<IReadOnlyList<ActionRecord>> GetActionsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task<SentReport?> GetLastReportAsync(CancellationToken cancellationToken);

    Task SaveReportAsync(SentReport report, CancellationToken cancellationToken);

    /// <summary>Usuwa wpisy dziennika starsze niż podana chwila.</summary>
    Task PruneActionsAsync(DateTimeOffset before, CancellationToken cancellationToken);
}
