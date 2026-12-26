using QQBot.Core.Protocol;

namespace QQBot.Core.Tests;

public class ProtocolContractTests
{
    [Fact]
    public void LoginExceptionsCarryAccountAndDoNotIncludeSecrets()
    {
        var account = QQBot.Core.Identity.AccountId.Create("qq-1");
        var expired = new SessionExpiredException(account, "expired");
        var failed = new LoginFailedException(account, "scan timed out");
        Assert.Equal(account, expired.AccountId);
        Assert.Equal(account, failed.AccountId);
        Assert.Equal("scan timed out", failed.Reason);
        Assert.Contains("qq-1", expired.Message);
    }

    [Fact]
    public void RawPacketToStringRedactsBinarySessionMaterial()
    {
        var packet = new QqRawPacket(QqRawPacketKind.Push, 7, "OnlinePush", new byte[] { 1, 2, 3 }, session: new byte[] { 9, 8, 7 });
        Assert.Contains("Session=[redacted]", packet.ToString());
        Assert.Contains("Body=3B", packet.ToString());
        Assert.Equal(new byte[] { 9, 8, 7 }, packet.Session.ToArray());
    }

    [Fact]
    public void UnsupportedCapabilityCarriesReasonAndIsNotSupported()
    {
        var exception = new ProtocolCapabilityException(QQBotProtocolCapability.GetForwardedMessages);
        Assert.IsAssignableFrom<NotSupportedException>(exception);
        Assert.Equal(QQBotProtocolCapability.GetForwardedMessages, exception.Capability);
        Assert.Contains("GetForwardedMessages", exception.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProtocolCapabilityException(QQBotProtocolCapability.None));
    }

    [Fact]
    public void UnknownSendOutcomeCarriesProvisionalReceiptAndForbidsBlindRetry()
    {
        var account = QQBot.Core.Identity.AccountId.Create("qq-1");
        var chat = QQBot.Core.Identity.ChatId.Private("123");
        var receipt = new QQBot.Core.Models.MessageReceipt(account, chat, "provisional-local-id", DateTimeOffset.UtcNow);
        var exception = new ProtocolMessageSendOutcomeUnknownException(receipt);
        Assert.Same(receipt, exception.ProvisionalReceipt);
        Assert.Equal(account, exception.AccountId);
        Assert.Equal(chat, exception.ChatId);
        Assert.Contains("do not automatically resend", exception.Message);
        Assert.Contains("not treat the provisional receipt as a confirmed message_id", exception.Message);
    }
}
