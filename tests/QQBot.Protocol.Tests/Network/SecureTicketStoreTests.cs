using QQBot.Core.Identity;
using QQBot.Core.Security;
using QQBot.Protocol.Login;

namespace QQBot.Protocol.Tests.Network;

public sealed class SecureTicketStoreTests
{
    [Fact]
    public async Task TicketRoundTripUsesCredentialStoreAndRedactsToString()
    {
        var store = new FakeCredentialStore();
        var tickets = new SecureTicketStore(store, AccountId.Create("test"));
        var bundle = new TicketBundle
        {
            Uin = 12345,
            WtKey = new byte[16],
            Tgt = [1],
            D2 = [2],
            D2Key = new byte[16],
            Ksid = [3],
            SessionId = new byte[4],
            Skey = [1, 2],
            Pskeys = new Dictionary<string, string> { ["qzone.qq.com"] = "secret-value" },
            EncryptedA1 = [3],
            A1Key = new byte[16],
            TgtKey = new byte[16],
            NoPicSig = [4]
        };

        await tickets.SaveAsync(bundle);
        TicketBundle? restored = await tickets.LoadAsync();
        Assert.NotNull(restored);
        Assert.Equal(bundle.Uin, restored!.Uin);
        Assert.Equal("secret-value", restored.Pskeys["qzone.qq.com"]);
        Assert.DoesNotContain("secret-value", bundle.ToString());
        Assert.Equal("qqbot.classic.tickets.v1", store.Keys.Single());
    }

    private sealed class FakeCredentialStore : ISecureCredentialStore
    {
        public Dictionary<string, string> Values { get; } = new();
        public IEnumerable<string> Keys => Values.Keys;
        public Task<string?> GetAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default)
            => Task.FromResult(Values.GetValueOrDefault(credentialName));
        public Task SetAsync(AccountId accountId, string credentialName, string value, CancellationToken cancellationToken = default)
        {
            Values[credentialName] = value;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(AccountId accountId, string credentialName, CancellationToken cancellationToken = default)
        {
            Values.Remove(credentialName);
            return Task.CompletedTask;
        }
    }
}
