using System.Security.Cryptography;
using System.Threading.Channels;
using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.Security;
using QQBot.Core.State;
using QQBot.Core.Storage;
using QQBot.Protocol.Login;
using QQBot.Protocol.Network;
using QQBot.Protocol;
using Xunit;

namespace QQBot.Protocol.Tests.Services;

public sealed class QqProtocolTests
{
    private static readonly AccountId Account = AccountId.Create("test-account");

    [Fact]
    public async Task StartWithoutSavedTicketProjectsAwaitingLoginAndNeverConnects()
    {
        var transport = new FakeTransport();
        await using var protocol = CreateProtocol(transport);

        await protocol.StartAsync(CancellationToken.None);

        Assert.Equal(AccountState.AwaitingLogin, protocol.State);
        Assert.Equal(0, transport.ConnectCalls);
        BotEvent[] events = Drain(protocol.Events);
        Assert.Collection(events,
            item => Assert.Equal(AccountState.Connecting, Assert.IsType<StateChangedBotEvent>(item).Transition.Next),
            item => Assert.Equal(AccountState.AwaitingLogin, Assert.IsType<StateChangedBotEvent>(item).Transition.Next));
    }

    [Fact]
    public async Task CancelledStartDoesNotCreateTransportOrPublishFalseSuccess()
    {
        int created = 0;
        await using var protocol = CreateProtocol(new FakeTransport(), () => { created++; return new FakeTransport(); });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => protocol.StartAsync(cancellation.Token));

        Assert.Equal(0, created);
        Assert.Equal(AccountState.Created, protocol.State);
    }

    [Fact]
    public async Task InvalidStoredTicketIsSessionExpiredAndCredentialIsDeleted()
    {
        var credentials = new FakeCredentials();
        credentials.Values[SecureTicketStore.CredentialName] = "not-base64!";
        await using var protocol = CreateProtocol(new FakeTransport(), credentials: credentials);

        var error = await Assert.ThrowsAsync<SessionExpiredException>(() => protocol.StartAsync(CancellationToken.None));

        Assert.Equal(Account, error.AccountId);
        Assert.Equal(AccountState.SessionExpired, protocol.State);
        Assert.False(credentials.Values.ContainsKey(SecureTicketStore.CredentialName));
    }

    [Fact]
    public async Task NewStartAttemptClearsTerminalFailureAfterSessionExpired()
    {
        var credentials = new FakeCredentials();
        credentials.Values[SecureTicketStore.CredentialName] = "not-base64!";
        await using var protocol = CreateProtocol(new FakeTransport(),
            () => new FakeTransport(), credentials);

        await Assert.ThrowsAsync<SessionExpiredException>(() => protocol.StartAsync(CancellationToken.None));
        await protocol.StartAsync(CancellationToken.None);

        Assert.Equal(AccountState.AwaitingLogin, protocol.State);
    }

    [Fact]
    public async Task ScanAfterSessionExpiredPassesStateMachineBeforeNetworkFailure()
    {
        var credentials = new FakeCredentials();
        credentials.Values[SecureTicketStore.CredentialName] = "not-base64!";
        var protocol = new QqProtocol(Account, new FakeCrypto(), () => new FakeTransport(),
            new FakeAccounts(), credentials, new HttpClient(new ThrowingHandler()));
        await using (protocol)
        {
            await Assert.ThrowsAsync<SessionExpiredException>(() => protocol.StartAsync(CancellationToken.None));

            await Assert.ThrowsAsync<HttpRequestException>(() => protocol.BeginLoginAsync(CancellationToken.None));

            Assert.Equal(AccountState.Faulted, protocol.State);
        }
    }

    [Fact]
    public async Task HistoricalProjectionIsSilentAndRealtimeProtocolKeyIsDeduplicated()
    {
        await using var protocol = CreateProtocol(new FakeTransport());
        var key = new ProtocolMessageKey(Account, PeerKind.Private, "12345", 7, 99, 1700000000);
        ChatMessage realtime = Message(key, DeliveryKind.Realtime);
        ChatMessage historical = realtime with { DeliveryKind = DeliveryKind.Historical };

        await protocol.PublishMessageAsync(historical, CancellationToken.None);
        await protocol.PublishMessageAsync(realtime, CancellationToken.None);
        await protocol.PublishMessageAsync(realtime, CancellationToken.None);

        BotEvent[] events = Drain(protocol.Events);
        var projected = Assert.IsType<MessageBotEvent>(Assert.Single(events));
        Assert.Equal(key.EventKey, projected.EventKey);
        Assert.Same(realtime, projected.Message);
    }

    [Fact]
    public async Task StableFallbackIdentityDeduplicatesEquivalentMessages()
    {
        await using var protocol = CreateProtocol(new FakeTransport());
        var key = new ProtocolMessageKey(Account, PeerKind.Group, "888", 1, 2, 1700000000);
        ChatMessage first = Message(key, DeliveryKind.Realtime) with { ProtocolKey = null };
        ChatMessage retry = Message(key, DeliveryKind.Realtime) with { ProtocolKey = null };

        await protocol.PublishMessageAsync(first, CancellationToken.None);
        await protocol.PublishMessageAsync(retry, CancellationToken.None);

        Assert.Single(Drain(protocol.Events));
    }

    [Fact]
    public async Task PublishHonorsCancellationEvenForHistoricalMessages()
    {
        await using var protocol = CreateProtocol(new FakeTransport());
        var key = new ProtocolMessageKey(Account, PeerKind.Private, "12345", 7, 99, 1700000000);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            protocol.PublishMessageAsync(Message(key, DeliveryKind.Historical), cancellation.Token));
    }

    [Fact]
    public async Task StopCompletesBothPublicChannels()
    {
        await using var protocol = CreateProtocol(new FakeTransport());

        await protocol.StopAsync(CancellationToken.None);

        Assert.Equal(AccountState.Stopped, protocol.State);
        Drain(protocol.Events);
        await protocol.Events.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        await using IAsyncEnumerator<LoginChallenge> challenges = protocol.ObserveLoginChallengesAsync().GetAsyncEnumerator();
        Assert.False(await challenges.MoveNextAsync());
    }

    private static ChatMessage Message(ProtocolMessageKey key, DeliveryKind kind) => new(
        Account, key.ChatId, "12345", DateTimeOffset.FromUnixTimeSeconds(key.UnixTimestampSeconds))
    {
        ProtocolKey = key,
        DeliveryKind = kind,
        Segments = [MessageSegment.Text("hello")]
    };

    private static QqProtocol CreateProtocol(FakeTransport transport, Func<ISsoTransport>? factory = null,
        FakeCredentials? credentials = null) => new(
            Account,
            new FakeCrypto(),
            factory ?? (() => transport),
            new FakeAccounts(),
            credentials ?? new FakeCredentials(),
            new HttpClient());

    private static BotEvent[] Drain(ChannelReader<BotEvent> reader)
    {
        var events = new List<BotEvent>();
        while (reader.TryRead(out BotEvent? item)) events.Add(item);
        return events.ToArray();
    }

    private sealed class FakeAccounts : IAccountStore
    {
        public Task<AccountProfile?> FindAsync(AccountId accountId, CancellationToken cancellationToken = default) => Task.FromResult<AccountProfile?>(null);
        public Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AccountProfile>>([]);
        public Task UpsertAsync(AccountProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(AccountId accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetLoginSessionAsync(AccountId accountId, LoginSessionMetadata session, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<LoginSessionMetadata?> GetLoginSessionAsync(AccountId accountId, CancellationToken cancellationToken = default) => Task.FromResult<LoginSessionMetadata?>(null);
    }

    private sealed class FakeCredentials : ISecureCredentialStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default)
            => Task.FromResult(Values.GetValueOrDefault(credentialName));
        public Task SetAsync(AccountId accountId, string credentialName, string value, CancellationToken cancellationToken = default)
        { Values[credentialName] = value; return Task.CompletedTask; }
        public Task DeleteAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default)
        { Values.Remove(credentialName); return Task.CompletedTask; }
    }

    private sealed class FakeCrypto : IQqCrypto
    {
        public byte[] Guid => new byte[16];
        public Task EnsureInitializedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public byte[] Md5(byte[] data) => throw new NotSupportedException();
        public byte[] Md5Ascii(string text) => throw new NotSupportedException();
        public byte[] TeaEncrypt(byte[] key, byte[] plain) => throw new NotSupportedException();
        public bool TryTeaDecrypt(byte[] key, byte[] cipher, out byte[]? plain) { plain = null; throw new NotSupportedException(); }
        public byte[] TeaDecrypt(byte[] key, byte[] cipher) => throw new NotSupportedException();
        public Task<QqEcdhResult> EcdhAsync(byte[] serverPublicKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> BuildReserveAsync(ulong uin, byte[] body, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> BuildEnergyAsync(uint uin, uint subcommand, CancellationToken cancellationToken) => throw new NotSupportedException();
        public byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);
    }

    private sealed class FakeTransport : ISsoTransport
    {
        public int ConnectCalls { get; private set; }
        public bool IsConnected { get; private set; }
        public DateTimeOffset LastActivityUtc { get; private set; }
        public uint Sequence { get; set; } = 100;
        public ulong Uin { get; set; }
        public byte[] Tgt { get; set; } = [];
        public byte[] D2 { get; set; } = [];
        public byte[] D2Key { get; set; } = new byte[16];
        public byte[] Ksid { get; set; } = [];
        public byte[] SessionId { get; set; } = new byte[4];
        public bool Authenticated { get; set; }
        public event Action<SsoReply>? PushReceived;
        public event Action<Exception>? Disconnected;
        public uint NextSequence() => ++Sequence;
        public Task ConnectAsync(CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); ConnectCalls++; IsConnected = true; return Task.CompletedTask; }
        public Task<SsoReply> SendRequestAsync(string command, byte[] body, uint loginType, bool sign, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SsoReply> SendRequestWithSeqAsync(uint sequence, string command, byte[] body, uint loginType, bool sign, CancellationToken cancellationToken = default, bool forceEmptyCrypt = false) => throw new NotSupportedException();
        public Task SendRawAsync(byte[] packet, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void StartHeartbeat() { }
        public void StopHeartbeat() { }
        public void ForceDisconnect(Exception exception) { IsConnected = false; Disconnected?.Invoke(exception); }
        public void RaisePushReceived(SsoReply reply) => PushReceived?.Invoke(reply);
        public ValueTask DisposeAsync() { IsConnected = false; return ValueTask.CompletedTask; }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Network disabled by test.");
    }
}
