using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Core.Checking;

/// <summary>Wiadomość w wyniku i raporcie: tylko to, co potrzebne, by ją rozpoznać.</summary>
public sealed record MessageInfo(uint Uid, string From, string Subject, DateTimeOffset? Delivered)
{
    public static MessageInfo Of(IMessageView message) =>
        new(message.Uid, string.Join(", ", message.From.Select(s => s.ToString())), message.Subject, message.Delivered);

    public override string ToString() => $"{From} – „{Subject}”";
}

/// <summary>Wiadomość dopasowana przez regułę.</summary>
public sealed record RuleHit(MessageInfo Message, string RuleId, string RuleName);

/// <summary>Wynik reguły „oznacz stare jako przeczytane”.</summary>
/// <param name="Count">Ile nieprzeczytanych starszych niż próg znalazł serwer.</param>
/// <param name="Applied">Czy zostały oznaczone (reguła aktywna i nie tryb próbny).</param>
public sealed record MarkReadResult(string RuleId, string RuleName, int Days, int Count, bool Applied);

/// <summary>Wynik sprawdzenia jednej skrzynki.</summary>
public sealed class AccountCheckResult
{
    public bool DryRun { get; init; }

    /// <summary>Czy przeglądano okno dni (pierwsze sprawdzenie, zmiana UIDVALIDITY, przegląd po zmianie reguł).</summary>
    public bool WindowScan { get; set; }

    public uint UidValidity { get; set; }

    /// <summary>Największy sprawdzony UID – stan konta do następnego sprawdzenia.</summary>
    public uint LastUid { get; set; }

    public int InboxCount { get; set; }

    public int Scanned { get; set; }

    /// <summary>Przeniesione do spamu (w trybie próbnym: te, które zostałyby przeniesione).</summary>
    public List<RuleHit> Moved { get; } = [];

    /// <summary>Dopasowania reguł próbnych.</summary>
    public List<RuleHit> TestMatches { get; } = [];

    public List<MarkReadResult> MarkedRead { get; } = [];

    /// <summary>Błędy pojedynczych wiadomości (sprawdzenie idzie dalej).</summary>
    public List<string> Errors { get; } = [];
}
