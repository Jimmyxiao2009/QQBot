using QQBot.Core.Identity;

namespace QQBot.Core.Tests;

public class IdentityTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("-abc")]
    [InlineData("qq 123")]
    [InlineData("qq\n123")]
    [InlineData("中文")]
    public void AccountIdRejectsInvalid(string value) => Assert.False(AccountId.TryParse(value, out _));

    [Theory]
    [InlineData("qq-123")]
    [InlineData("bot.one:primary_2")]
    public void AccountIdRoundTrips(string value) => Assert.Equal(value, AccountId.ParseAccount(value).Value);

    [Theory]
    [InlineData("private:12345")]
    [InlineData("group:987654321")]
    public void ChatIdParsesCanonical(string value) => Assert.Equal(value, ChatId.Parse(value).Value);

    [Theory]
    [InlineData("12345")]
    [InlineData("unknown:123")]
    [InlineData("private:0")]
    [InlineData("private:0123")]
    [InlineData("private:-1")]
    [InlineData("group:１２３")]
    [InlineData("group:18446744073709551616")]
    public void ChatIdRejectsNonCanonical(string value) => Assert.False(ChatId.TryParse(value, out _));

    [Fact]
    public void ProtocolKeyRoundTripsAndRemainsStable()
    {
        var key = new ProtocolMessageKey(AccountId.Create("bot:one"), PeerKind.Private, "123", 42, 99, 1_700_000_000);
        var parsed = ProtocolMessageKey.Parse(key.EventKey);
        Assert.Equal(key, parsed);
        Assert.Equal(key.EventKey, parsed.EventKey);
        Assert.Equal(ChatId.Private("123"), key.ChatId);
    }

    [Fact]
    public void ProtocolKeySeparatesAccountKindAndPeer()
    {
        var account = AccountId.Create("qq-1");
        var first = new ProtocolMessageKey(account, PeerKind.Private, "123", 1, 1, 1);
        var otherAccount = new ProtocolMessageKey(AccountId.Create("qq-2"), PeerKind.Private, "123", 1, 1, 1);
        var otherKind = new ProtocolMessageKey(account, PeerKind.Group, "123", 1, 1, 1);
        Assert.NotEqual(first.EventKey, otherAccount.EventKey);
        Assert.NotEqual(first.EventKey, otherKind.EventKey);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void ProtocolKeyRequiresPositiveComponents(long sequence, long random, long timestamp)
    {
        Assert.ThrowsAny<ArgumentException>(() => new ProtocolMessageKey(AccountId.Create("qq-1"), PeerKind.Private, "123", sequence, random, timestamp));
    }

    private static AccountId ParseAccount(string value) => AccountId.TryParse(value, out var id) ? id : throw new InvalidOperationException();
}
