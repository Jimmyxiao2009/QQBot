using System;
using System.Collections.Generic;
using System.Text.Json;
using QQBot.OneBot.Messages;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class MessageSegmentTests
{
    [Fact]
    public void Constructor_PreservesTypeAndDataReference()
    {
        var data = new Dictionary<string, JsonElement>();

        var segment = new MessageSegment("custom", data);

        Assert.Equal("custom", segment.Type);
        Assert.Same(data, segment.Data);
    }

    [Fact]
    public void Constructor_AcceptsNullData()
    {
        var segment = new MessageSegment("shake", null);

        Assert.Equal("shake", segment.Type);
        Assert.Null(segment.Data);
    }

    [Fact]
    public void DefaultValue_HasNullTypeAndData()
    {
        var segment = default(MessageSegment);

        Assert.Null(segment.Type);
        Assert.Null(segment.Data);
    }

    [Fact]
    public void Text_CreatesTextSegmentWithRawStringData()
    {
        const string text = "[CQ:face,id=1]&,[]\n世界";

        var segment = MessageSegment.Text(text);

        Assert.Equal("text", segment.Type);
        Assert.NotNull(segment.Data);
        var value = segment.GetData("text");
        Assert.True(value.HasValue);
        Assert.Equal(JsonValueKind.String, value.Value.ValueKind);
        Assert.Equal(text, value.Value.GetString());
        Assert.Equal(text, segment.GetString("text"));
    }

    [Fact]
    public void Text_EmptyString_IsPreserved()
    {
        var segment = MessageSegment.Text(string.Empty);

        Assert.Equal(string.Empty, segment.GetString("text"));
    }

    [Fact]
    public void GetString_NullData_ReturnsNull()
    {
        var segment = new MessageSegment("shake", null);

        Assert.Null(segment.GetString("missing"));
    }

    [Fact]
    public void GetString_MissingKey_ReturnsNull()
    {
        var segment = DataSegment("key", Json("\"value\""));

        Assert.Null(segment.GetString("missing"));
    }

    [Fact]
    public void GetString_NonStringValue_ReturnsNull()
    {
        var nonStrings = new[] { Json("42"), Json("true"), Json("null"), Json("{}"), Json("[]") };

        foreach (var value in nonStrings)
        {
            var segment = DataSegment("key", value);
            Assert.Null(segment.GetString("key"));
        }
    }

    [Fact]
    public void GetString_StringValue_ReturnsValueWithoutUnescaping()
    {
        var segment = DataSegment("key", Json("\"&#91;literal&#93;&amp;\""));

        Assert.Equal("&#91;literal&#93;&amp;", segment.GetString("key"));
    }

    [Fact]
    public void GetData_NullData_ReturnsNull()
    {
        var segment = new MessageSegment("shake", null);

        Assert.Null(segment.GetData("key"));
    }

    [Fact]
    public void GetData_MissingKey_ReturnsNull()
    {
        var segment = DataSegment("present", Json("\"value\""));

        Assert.Null(segment.GetData("missing"));
    }

    [Theory]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{\"nested\":1}")]
    [InlineData("[1,2]")]
    public void GetData_PresentKey_ReturnsOriginalValueIncludingNonStrings(string json)
    {
        var expected = Json(json);
        var segment = DataSegment("key", expected);

        var actual = segment.GetData("key");

        Assert.True(actual.HasValue);
        Assert.Equal(expected.ValueKind, actual.Value.ValueKind);
        Assert.Equal(expected.GetRawText(), actual.Value.GetRawText());
    }

    [Fact]
    public void Equality_TwoTextSegmentsWithSameText_AreEqual()
    {
        Assert.Equal(MessageSegment.Text("hello"), MessageSegment.Text("hello"));
        Assert.True(MessageSegment.Text("hello") == MessageSegment.Text("hello"));
    }

    [Fact]
    public void Equality_DifferentTextSegments_AreNotEqual()
    {
        Assert.NotEqual(MessageSegment.Text("hello"), MessageSegment.Text("world"));
        Assert.True(MessageSegment.Text("hello") != MessageSegment.Text("world"));
    }

    [Fact]
    public void Equality_DifferentTypesOrDataShape_AreNotEqual()
    {
        Assert.NotEqual(MessageSegment.Text("hello"), new MessageSegment("custom", MessageSegment.Text("hello").Data));
        Assert.NotEqual(new MessageSegment("custom", null), new MessageSegment("custom", new Dictionary<string, JsonElement>()));
    }

    private static MessageSegment DataSegment(string key, JsonElement value)
    {
        return new MessageSegment("custom", new Dictionary<string, JsonElement> { [key] = value });
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
