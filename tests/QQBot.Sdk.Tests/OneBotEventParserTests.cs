using System.Text.Json;
using QQBot.Sdk.Models;
using Xunit;

namespace QQBot.Sdk.Tests;

public sealed class OneBotEventParserTests
{
    [Fact]
    public void Parse_ValidatesBaseFields_AndOwnsPayload()
    {
        const string json = """
            {"time":1700000000,"self_id":10001,"post_type":"message","message":"hello","extra":{"x":1}}
            """;
        OneBotEvent parsed = OneBotEventParser.Parse(json);

        Assert.Equal(1700000000, parsed.Time);
        Assert.Equal(10001, parsed.SelfId);
        Assert.Equal("message", parsed.PostType);
        Assert.Equal("hello", parsed.Raw.GetProperty("message").GetString());
        Assert.True(parsed.TryGetProperty("extra", out JsonElement extra));
        Assert.Equal(1, extra.GetProperty("x").GetInt32());
    }

    [Theory]
    [InlineData("""{"self_id":1,"post_type":"message"}""")]
    [InlineData("""{"time":"1700000000","self_id":1,"post_type":"message"}""")]
    [InlineData("""{"time":1700000000,"post_type":"message"}""")]
    [InlineData("""{"time":1700000000,"self_id":1}""")]
    [InlineData("""{"time":1700000000,"self_id":1,"post_type":"unknown"}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void Parse_InvalidEvents_ThrowProtocolException(string json)
    {
        Assert.Throws<OneBotProtocolException>(() => OneBotEventParser.Parse(json));
    }

    [Fact]
    public void TryParse_InvalidInput_ReturnsFalse()
    {
        Assert.False(OneBotEventParser.TryParse("{}", out OneBotEvent? parsed));
        Assert.Null(parsed);
    }
}
