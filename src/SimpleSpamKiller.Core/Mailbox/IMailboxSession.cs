using SimpleSpamKiller.Core.Config;

namespace SimpleSpamKiller.Core.Mailbox;

/// <summary>Nadawca z nagłówka From (nazwa zdekodowana z RFC 2047).</summary>
public sealed record MessageSender(string? Name, string Address)
{
    /// <summary>„Nazwa &lt;adres&gt;” albo „&lt;adres&gt;” – postać, na której działa reguła „nadawca zawiera”.</summary>
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Name) ? $"<{Address}>" : $"{Name} <{Address}>";
}

/// <summary>
/// Wiadomość widziana przez reguły: koperta i flagi pobrane od razu, treść – dopiero na żądanie
/// (<see cref="GetBodyTextAsync"/>), bo jej pobranie kosztuje.
/// </summary>
public interface IMessageView
{
    uint Uid { get; }

    IReadOnlyList<MessageSender> From { get; }

    /// <summary>Temat zdekodowany z RFC 2047; pusty, gdy go nie ma.</summary>
    string Subject { get; }

    /// <summary>Data dostarczenia do skrzynki (INTERNALDATE).</summary>
    DateTimeOffset? Delivered { get; }

    bool IsSeen { get; }

    /// <summary>Części tekstowe (zwykły tekst i HTML) połączone; pusty tekst, gdy treści tekstowej nie ma.</summary>
    ValueTask<string> GetBodyTextAsync(CancellationToken cancellationToken);
}

/// <summary>Stan folderu Odebrane po otwarciu.</summary>
public sealed record InboxStatus(uint UidValidity, uint UidNext, int Count);

/// <summary>Otwiera połączenie ze skrzynką (logowanie). Implementacja: <c>SimpleSpamKiller.Mail</c>.</summary>
public interface IMailboxConnector
{
    Task<IMailboxSession> ConnectAsync(AccountConfig account, CancellationToken cancellationToken);

    /// <summary>
    /// Czy błąd oznacza zerwane albo nieudane połączenie (sieć, serwer) – coś, co zwykle naprawia ponowne połączenie.
    /// </summary>
    bool IsConnectionLoss(Exception exception);
}

/// <summary>Połączenie z jedną skrzynką; wszystkie operacje dotyczą folderu Odebrane otwartego przez <see cref="OpenInboxAsync"/>.</summary>
public interface IMailboxSession : IAsyncDisposable
{
    /// <summary>Otwiera Odebrane – do zapisu albo tylko do odczytu (tryb próbny).</summary>
    Task<InboxStatus> OpenInboxAsync(bool writable, CancellationToken cancellationToken);

    /// <summary>UID wiadomości dostarczonych tego dnia albo później (IMAP SINCE).</summary>
    Task<IReadOnlyList<uint>> SearchDeliveredSinceAsync(DateOnly since, CancellationToken cancellationToken);

    /// <summary>UID większe niż <paramref name="lastUid"/>.</summary>
    Task<IReadOnlyList<uint>> SearchUidsAfterAsync(uint lastUid, CancellationToken cancellationToken);

    /// <summary>Nieprzeczytane dostarczone przed tym dniem (IMAP UNSEEN BEFORE).</summary>
    Task<IReadOnlyList<uint>> SearchUnseenDeliveredBeforeAsync(DateOnly before, CancellationToken cancellationToken);

    /// <summary>Koperty i flagi wskazanych wiadomości (brakujące UID – np. już usunięte – są pomijane).</summary>
    Task<IReadOnlyList<IMessageView>> FetchAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Przenosi wiadomości do folderu spamu.</summary>
    Task MoveToSpamAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Oznacza wiadomości jako przeczytane.</summary>
    Task MarkSeenAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>Czy serwer ma IMAP IDLE (bez niego <see cref="WaitForNewMailAsync"/> odpytuje serwer poleceniem NOOP).</summary>
    bool SupportsIdle { get; }

    /// <summary>
    /// Czeka (IDLE na otwartych Odebranych) na nową pocztę najwyżej <paramref name="maxWait"/>: true – przyszła nowa
    /// wiadomość, false – minął czas. Inne zmiany (flagi, usunięcia) nie kończą czekania.
    /// </summary>
    Task<bool> WaitForNewMailAsync(TimeSpan maxWait, CancellationToken cancellationToken);
}
