using System.Net;
using QQBot.Protocol.Login;
using QQBot.Protocol.Network;

namespace QQBot.Protocol.Tests.Network;

public sealed class WtLoginClientTests
{
    [Fact]
    public async Task RestoreSessionReinstallsTransportAuthenticationMaterial()
    {
        var crypto = new TestCrypto();
        await using var transport = new SsoTransport(crypto);
        using var http = new HttpClient(new StubHandler());
        using var login = new WtLoginClient(crypto, transport, http);
        var bundle = new TicketBundle
        {
            Uin = 12345,
            WtKey = new byte[16],
            Tgt = [1, 2],
            D2 = [3, 4],
            D2Key = Enumerable.Range(0, 16).Select(static x => (byte)x).ToArray(),
            Ksid = [5, 6],
            SessionId = [7, 8, 9, 10],
            Skey = [11],
            Pskeys = new Dictionary<string, string>(),
            EncryptedA1 = [12],
            A1Key = new byte[16],
            TgtKey = new byte[16],
            NoPicSig = [13]
        };

        login.RestoreSession(bundle);

        Assert.Equal(12345ul, transport.Uin);
        Assert.True(transport.Authenticated);
        Assert.Equal(bundle.Tgt, transport.Tgt);
        Assert.Equal(bundle.D2, transport.D2);
        Assert.Equal(bundle.D2Key, transport.D2Key);
        Assert.Equal(bundle.Ksid, transport.Ksid);
        Assert.Equal(bundle.SessionId, transport.SessionId);
        Assert.True(login.CanRefreshTickets);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("This test must not perform HTTP.");
    }
}
