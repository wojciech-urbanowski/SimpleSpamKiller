namespace SimpleSpamKiller.Core.Mailbox;

/// <summary>
/// Serwer odrzucił logowanie (złe hasło albo – w o2 – wyłączony dostęp IMAP; serwer zgłasza oba tym samym komunikatem).
/// Agent ponawia takie logowanie rzadko, żeby nie zablokować konta.
/// </summary>
public sealed class MailboxAuthenticationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
