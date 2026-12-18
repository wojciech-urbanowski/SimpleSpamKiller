using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using SimpleSpamKiller.Core.Mailbox;
using SimpleSpamKiller.Mail;

namespace SimpleSpamKiller.Tests;

public class ImapConnectionLossTests
{
    private readonly ImapMailboxConnector _connector = new();

    [Fact]
    public void DroppedOrFailedConnectionIsRecognized()
    {
        Assert.All<Exception>(
            [
                new ImapProtocolException("The IMAP server has unexpectedly disconnected."),
                new ServiceNotConnectedException("The ImapClient is not connected."),
                new IOException("reset"),
                new SocketException((int)SocketError.HostNotFound),
                new TimeoutException(),
                new OperationCanceledException(),
                new SslHandshakeException("handshake", new IOException("EOF")),
            ],
            e => Assert.True(_connector.IsConnectionLoss(e), e.GetType().Name));
    }

    [Fact]
    public void OtherErrorsAreNotConnectionLoss()
    {
        Assert.All<Exception>(
            [
                new MailboxAuthenticationException("Logowanie nie powiodło się."),
                new SslHandshakeException("certyfikat", new System.Security.Authentication.AuthenticationException("RemoteCertificateNameMismatch")),
                new ImapCommandException(ImapCommandResponse.No, "Folder nie istnieje", "NO"),
                new InvalidOperationException("błąd programu"),
            ],
            e => Assert.False(_connector.IsConnectionLoss(e), e.GetType().Name));
    }
}
