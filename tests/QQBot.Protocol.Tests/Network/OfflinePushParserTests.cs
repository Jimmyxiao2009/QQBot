using QQBot.Protocol.Network;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Tests.Network;

public sealed class OfflinePushParserTests
{
    [Fact]
    public void OfflineCommandExtractsProtobufReason()
    {
        var body = new PbWriter();
        body.String(2, "账号在其他设备登录");
        Assert.True(OfflinePushParser.IsOfflineCommand("MessageSvc.PushForceOffline"));
        Assert.Equal("账号在其他设备登录", OfflinePushParser.ExtractReason(body.ToArray()));
    }

    [Fact]
    public void MalformedOfflineBodyReturnsSafeFallback()
    {
        Assert.Contains("强制下线", OfflinePushParser.ExtractReason([0xFF]));
    }
}
