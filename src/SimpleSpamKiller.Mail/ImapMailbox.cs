using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using SimpleSpamKiller.Core.Config;
using SimpleSpamKiller.Core.Mailbox;

namespace SimpleSpamKiller.Mail;

/// <summary>Logowanie do skrzynki IMAP według profilu dostawcy (TLS od początku połączenia, port 993).</summary>
public sealed class ImapMailboxConnector : IMailboxConnector
{
    /// <summary>Limit czasu jednego polecenia IMAP.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);

    public async Task<IMailboxSession> ConnectAsync(AccountConfig account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        var provider = MailProviders.Find(account.ProviderId)
            ?? throw new InvalidOperationException($"Nieznany dostawca „{account.ProviderId}”.");

        var client = new ImapClient { Timeout = (int)CommandTimeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(provider.ImapHost, provider.ImapPort, SecureSocketOptions.SslOnConnect, cancellationToken).ConfigureAwait(false);
            await client.AuthenticateAsync(account.EffectiveLogin, account.Password, cancellationToken).ConfigureAwait(false);
            return new ImapMailboxSession(client, account, provider);
        }
        catch (AuthenticationException e)
        {
            client.Dispose();
            throw new MailboxAuthenticationException(e.Message, e);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Anulowanie to tu przekroczony czas polecenia – zatrzymanie agenta pętla konta rozpoznaje wcześniej.</summary>
    public bool IsConnectionLoss(Exception exception) => exception switch
    {
        IOException or SocketException or TimeoutException or OperationCanceledException => true,
        ImapProtocolException or ServiceNotConnectedException => true,
        // Serwer rozłączył się w trakcie uzgadniania TLS; błędny certyfikat ma inną przyczynę i zerwaniem nie jest.
        SslHandshakeException { InnerException: IOException or SocketException } => true,
        _ => false,
    };
}

/// <summary>Połączenie z jedną skrzynką: operacje na folderze Odebrane i przenoszenie do folderu spamu.</summary>
public sealed class ImapMailboxSession : IMailboxSession
{
    /// <summary>Części tekstowe większe niż to nie są pobierane (reguły treściowe ich nie widzą).</summary>
    public const long MaxBodyPartBytes = 2 * 1024 * 1024;

    private const MessageSummaryItems SummaryItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags |
        MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure;

    private readonly ImapClient _client;
    private readonly AccountConfig _account;
    private readonly MailProvider _provider;
    private IMailFolder? _spamFolder;
    private ImapIdleSession? _idle;

    internal ImapMailboxSession(ImapClient client, AccountConfig account, MailProvider provider)
    {
        _client = client;
        _account = account;
        _provider = provider;
    }

    /// <summary>Rozszerzenia serwera (nazwy z CAPABILITY) – do rozpoznania i dziennika.</summary>
    public IReadOnlyCollection<string> CapabilityNames => _client.Capabilities.Names.ToList();

    public bool SupportsIdle => _client.Capabilities.Contains(ImapCapability.Idle);

    public async Task<bool> WaitForNewMailAsync(TimeSpan maxWait, CancellationToken cancellationToken)
    {
        if (!Inbox.IsOpen)
            await Inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);

        // ImapIdleSession (MailKit 5) sam odnawia IDLE co 9 min i przechodzi na NOOP, gdy serwer IDLE nie ma.
        _idle ??= _client.CreateIdleSession();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(maxWait);
        try
        {
            while (true)
            {
                var changes = await _idle.WaitForChangesAsync(timeout.Token).ConfigureAwait(false);
                if (changes.MessagesArrived)
                    return true;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public ImapClient Client => _client;

    private IMailFolder Inbox => _client.Inbox;

    public async Task<InboxStatus> OpenInboxAsync(bool writable, CancellationToken cancellationToken)
    {
        // Ponowne SELECT po poprzednim sprawdzeniu: świeże UIDNEXT (przy otwartym folderze serwer go nie odświeża).
        if (Inbox.IsOpen)
            await Inbox.CloseAsync(expunge: false, cancellationToken).ConfigureAwait(false);
        await Inbox.OpenAsync(writable ? FolderAccess.ReadWrite : FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
        return new InboxStatus(Inbox.UidValidity, Inbox.UidNext?.Id ?? 0, Inbox.Count);
    }

    public async Task<IReadOnlyList<uint>> SearchDeliveredSinceAsync(DateOnly since, CancellationToken cancellationToken) =>
        Ids(await Inbox.SearchAsync(SearchQuery.DeliveredAfter(since.ToDateTime(TimeOnly.MinValue)), cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<uint>> SearchUidsAfterAsync(uint lastUid, CancellationToken cancellationToken)
    {
        var range = new UniqueIdRange(new UniqueId(lastUid + 1), UniqueId.MaxValue);
        // „n:*” zwraca zawsze co najmniej ostatnią wiadomość, nawet starszą – odsiewa to AccountChecker.
        return Ids(await Inbox.SearchAsync(SearchQuery.Uids(range), cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<uint>> SearchUnseenDeliveredBeforeAsync(DateOnly before, CancellationToken cancellationToken) =>
        Ids(await Inbox.SearchAsync(
            SearchQuery.NotSeen.And(SearchQuery.DeliveredBefore(before.ToDateTime(TimeOnly.MinValue))), cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<IMessageView>> FetchAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
            return [];
        var summaries = await Inbox.FetchAsync(ToUniqueIds(uids), SummaryItems, cancellationToken).ConfigureAwait(false);
        return summaries.Select(s => (IMessageView)new ImapMessageView(Inbox, s)).ToList();
    }

    public async Task MoveToSpamAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
            return;
        var spam = await GetSpamFolderAsync(cancellationToken).ConfigureAwait(false);
        await Inbox.MoveToAsync(ToUniqueIds(uids), spam, cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkSeenAsync(IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
            return;
        await Inbox.AddFlagsAsync(ToUniqueIds(uids), MessageFlags.Seen, silent: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Folder spamu: wskazany w koncie, inaczej oznaczony przez serwer jako \Junk (SPECIAL-USE albo XLIST), inaczej z
    /// profilu dostawcy.
    /// </summary>
    public async Task<IMailFolder> GetSpamFolderAsync(CancellationToken cancellationToken)
    {
        if (_spamFolder is not null)
            return _spamFolder;

        if (!string.IsNullOrWhiteSpace(_account.SpamFolder))
            return _spamFolder = await _client.GetFolderAsync(_account.SpamFolder, cancellationToken).ConfigureAwait(false);

        try
        {
            var junk = _client.GetFolder(SpecialFolder.Junk);
            if (junk is not null)
                return _spamFolder = junk;
        }
        catch (NotSupportedException)
        {
            // Serwer bez SPECIAL-USE i XLIST – nazwa z profilu.
        }

        return _spamFolder = await _client.GetFolderAsync(_provider.SpamFolder, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(quit: true).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ImapProtocolException or ImapCommandException or OperationCanceledException)
        {
            // Rozłączenie po błędzie – nie ma czego ratować.
        }
        finally
        {
            _client.Dispose();
        }
    }

    private static List<UniqueId> ToUniqueIds(IEnumerable<uint> uids) => uids.Select(u => new UniqueId(u)).ToList();

    private static List<uint> Ids(IEnumerable<UniqueId> uids) => uids.Select(u => u.Id).ToList();
}

/// <summary>Wiadomość z koperty IMAP; treść pobierana raz, przy pierwszym żądaniu.</summary>
internal sealed class ImapMessageView : IMessageView
{
    private readonly IMailFolder _folder;
    private readonly IMessageSummary _summary;
    private string? _body;

    public ImapMessageView(IMailFolder folder, IMessageSummary summary)
    {
        _folder = folder;
        _summary = summary;
        From = summary.Envelope?.From.Mailboxes.Select(m => new MessageSender(m.Name, m.Address ?? string.Empty)).ToList() ?? [];
        Subject = summary.Envelope?.Subject ?? string.Empty;
    }

    public uint Uid => _summary.UniqueId.Id;

    public IReadOnlyList<MessageSender> From { get; }

    public string Subject { get; }

    public DateTimeOffset? Delivered => _summary.InternalDate;

    public bool IsSeen => _summary.Flags?.HasFlag(MessageFlags.Seen) == true;

    public async ValueTask<string> GetBodyTextAsync(CancellationToken cancellationToken)
    {
        if (_body is not null)
            return _body;

        var parts = new List<string>();
        foreach (var part in new[] { _summary.TextBody, _summary.HtmlBody })
        {
            if (part is null || part.Octets > ImapMailboxSession.MaxBodyPartBytes)
                continue;
            var entity = await _folder.GetBodyPartAsync(_summary.UniqueId, part, cancellationToken).ConfigureAwait(false);
            if (entity is TextPart text)
                parts.Add(text.Text);
        }

        return _body = string.Join("\n", parts);
    }
}
