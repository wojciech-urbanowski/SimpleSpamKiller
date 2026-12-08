namespace SimpleSpamKiller.Core.Config;

/// <summary>Profil dostawcy poczty: serwer IMAP (zawsze TLS od początku połączenia) i nazwa folderu spamu.</summary>
public sealed record MailProvider(string Id, string DisplayName, string ImapHost, int ImapPort, string SpamFolder);

/// <summary>Znani dostawcy. Ogólny IMAP (własny host i port) – później (ROADMAP).</summary>
public static class MailProviders
{
    /// <summary>o2.pl (także tlen.pl, go2.pl – ten sam serwer). IMAP ma IDLE, MOVE, UIDPLUS i XLIST (HISTORIA.md, 2026-12-08).</summary>
    public static readonly MailProvider O2 = new("o2", "o2.pl", "poczta.o2.pl", 993, "Spam");

    public static IReadOnlyList<MailProvider> All { get; } = [O2];

    public static MailProvider? Find(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
