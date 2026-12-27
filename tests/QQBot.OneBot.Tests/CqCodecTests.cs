using System;
using System.Collections.Generic;
using System.Text.Json;
using QQBot.OneBot.Messages;
using Xunit;

namespace QQBot.OneBot.Tests;

public sealed class CqCodecTests
{
    [Fact]
    public void Parse_EmptyMessage_ReturnsEmptyList()
    {
        Assert.Empty(CqCodec.Parse(string.Empty));
    }

    [Fact]
    public void Parse_PlainText_ReturnsOneTextSegment()
    {
        var segments = CqCodec.Parse("hello 世界\nnext line");

        var segment = Assert.Single(segments);
        Assert.Equal("text", segment.Type);
        Assert.Equal("hello 世界\nnext line", segment.GetString("text"));
    }

    [Fact]
    public void Parse_CodesAndText_PreservesOrderAndAdjacentText()
    {
        var segments = CqCodec.Parse("before[CQ:face,id=178]middle[CQ:image,file=a.jpg]after");

        Assert.Collection(
            segments,
            item => AssertText(item, "before"),
            item => AssertParameter(item, "face", "id", "178"),
            item => AssertText(item, "middle"),
            item => AssertParameter(item, "image", "file", "a.jpg"),
            item => AssertText(item, "after"));
    }

    [Fact]
    public void Parse_AdjacentCodes_DoesNotInsertOrMergeSegments()
    {
        var segments = CqCodec.Parse("[CQ:shake][CQ:dice]");

        Assert.Collection(
            segments,
            item => Assert.Equal("shake", item.Type),
            item => Assert.Equal("dice", item.Type));
        Assert.All(segments, item => Assert.True(item.Data is null || item.Data.Count == 0));
    }

    [Fact]
    public void Parse_UnknownType_IsPreserved()
    {
        var segment = Assert.Single(CqCodec.Parse("[CQ:vendor_extension,key=value]"));

        Assert.Equal("vendor_extension", segment.Type);
        Assert.Equal("value", segment.GetString("key"));
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("hello, world!")]
    [InlineData("a=b")]
    public void Parse_PlainSpecialCharacters_RemainText(string message)
    {
        AssertText(Assert.Single(CqCodec.Parse(message)), message);
    }

    [Theory]
    [InlineData("[CQ:face")]
    [InlineData("prefix[CQ:face,id=1")]
    [InlineData("[CQ:")]
    [InlineData("[CQ:,id=1]")]
    [InlineData("[CQ:face,id]")]
    [InlineData("[CQ:face,id=1,nickname]")]
    [InlineData("[CQ:face,id=1,]")]
    [InlineData("[CQ:face,=value]")]
    [InlineData("[CQ:face,id=1")]
    public void Parse_MalformedCqCode_ThrowsFormatException(string message)
    {
        Assert.Throws<CqCodecException>(() => CqCodec.Parse(message));
    }

    [Fact]
    public void Parse_NonCqSquareBrackets_ArePlainText()
    {
        var segments = CqCodec.Parse("[label] and [CQish:face]");

        AssertText(Assert.Single(segments), "[label] and [CQish:face]");
    }

    [Fact]
    public void Parse_ParameterValueSplitsOnlyAtFirstEquals()
    {
        var segment = Assert.Single(CqCodec.Parse("[CQ:share,title=标题中有=等号,url=http://example.test/?a=1&b=2]"));

        Assert.Equal("share", segment.Type);
        Assert.Equal("标题中有=等号", segment.GetString("title"));
        Assert.Equal("http://example.test/?a=1&b=2", segment.GetString("url"));
    }

    [Fact]
    public void Parse_EmptyParameterValue_IsAllowed()
    {
        var segment = Assert.Single(CqCodec.Parse("[CQ:share,title=,url=http://example.test]"));

        Assert.Equal(string.Empty, segment.GetString("title"));
    }

    [Fact]
    public void Parse_ParameterNamesAndValues_PreserveWhitespace()
    {
        var segment = Assert.Single(CqCodec.Parse("[CQ:custom,key= value with spaces ,other=line1\nline2]"));

        Assert.Equal(" value with spaces ", segment.GetString("key"));
        Assert.Equal("line1\nline2", segment.GetString("other"));
    }

    [Fact]
    public void Parse_TextAndParameterEntities_DecodeExactlyOnce()
    {
        var segments = CqCodec.Parse("&#91;literal&#93;&#44;&amp;&amp;#91;&amp;#93;&amp;#44;&amp;amp;&unknown;[CQ:custom,a=&#91;x&#93;&#44;&amp;&amp;#91;]");

        Assert.Collection(
            segments,
            item => AssertText(item, "[literal]&#44;&&#91;&#93;&#44;&amp;&unknown;"),
            item => AssertParameter(item, "custom", "a", "[x],&&#91;"));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("&[],", "&amp;&#91;&#93;,")]
    [InlineData("&#91;", "&amp;#91;")]
    [InlineData("line1\nline2", "line1\nline2")]
    public void EscapeText_UsesOnlyTextEscapes(string input, string expected)
    {
        Assert.Equal(expected, CqCodec.EscapeText(input));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("&[],", "&amp;&#91;&#93;&#44;")]
    [InlineData("&#44;", "&amp;#44;")]
    [InlineData("a=b", "a=b")]
    public void EscapeParameter_EscapesCommaAsWellAsTextCharacters(string input, string expected)
    {
        Assert.Equal(expected, CqCodec.EscapeParameter(input));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("&amp;&#91;&#93;", "&[]")]
    [InlineData("&amp;#91;", "&#91;")]
    [InlineData("&#44;", "&#44;")]
    [InlineData("&unknown;", "&unknown;")]
    public void UnescapeText_DecodesKnownEntitiesOnce(string input, string expected)
    {
        Assert.Equal(expected, CqCodec.UnescapeText(input));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("&amp;&#91;&#93;&#44;", "&[],")]
    [InlineData("&amp;#44;", "&#44;")]
    [InlineData("&unknown;", "&unknown;")]
    public void UnescapeParameter_DecodesKnownEntitiesOnce(string input, string expected)
    {
        Assert.Equal(expected, CqCodec.UnescapeParameter(input));
    }

    [Fact]
    public void Serialize_MixedMessage_EscapesTextAndParameters()
    {
        var segments = new[]
        {
            MessageSegment.Text("a&[b],c"),
            new MessageSegment("custom", new Dictionary<string, JsonElement>
            {
                ["title"] = Value("x&[y],z"),
                ["url"] = Value("https://example.test/?a=1&b=2")
            }),
            MessageSegment.Text("tail")
        };

        Assert.Equal(
            "a&amp;&#91;b&#93;,c[CQ:custom,title=x&amp;&#91;y&#93;&#44;z,url=https://example.test/?a=1&amp;b=2]tail",
            CqCodec.Serialize(segments));
    }

    [Fact]
    public void Serialize_NullAndEmptyData_ProduceParameterlessCode()
    {
        var segments = new[]
        {
            new MessageSegment("shake", null),
            new MessageSegment("dice", new Dictionary<string, JsonElement>())
        };

        Assert.Equal("[CQ:shake][CQ:dice]", CqCodec.Serialize(segments));
    }

    [Fact]
    public void Serialize_UnknownType_IsAccepted()
    {
        var segment = new MessageSegment("future_type", new Dictionary<string, JsonElement> { ["x"] = Value("y") });

        Assert.Equal("[CQ:future_type,x=y]", CqCodec.Serialize(new[] { segment }));
    }

    [Fact]
    public void Serialize_Parameters_UsesDictionaryInsertionOrder()
    {
        var segment = new MessageSegment("share", new Dictionary<string, JsonElement>
        {
            ["title"] = Value("first"),
            ["url"] = Value("https://example.test"),
            ["content"] = Value("third"),
            ["image"] = Value("fourth.jpg")
        });

        Assert.Equal(
            "[CQ:share,title=first,url=https://example.test,content=third,image=fourth.jpg]",
            CqCodec.Serialize(new[] { segment }));
    }

    [Fact]
    public void Serialize_EmptyMessageSequence_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, CqCodec.Serialize(Array.Empty<MessageSegment>()));
    }

    [Fact]
    public void Serialize_TextWithoutTextData_Throws()
    {
        Assert.Throws<CqCodecException>(() => CqCodec.Serialize(new[] { new MessageSegment("text", null) }));
        Assert.Throws<CqCodecException>(() => CqCodec.Serialize(new[]
        {
            new MessageSegment("text", new Dictionary<string, JsonElement> { ["other"] = Value("value") })
        }));
    }

    [Fact]
    public void Serialize_NonStringData_ThrowsExceptForNodeContent()
    {
        var nonStringValues = new[]
        {
            Json("1"), Json("true"), Json("null"), Json("{\"nested\":\"value\"}"), Json("[1,2]")
        };

        foreach (var value in nonStringValues)
        {
            var segment = new MessageSegment("custom", new Dictionary<string, JsonElement> { ["value"] = value });
            Assert.Throws<CqCodecException>(() => CqCodec.Serialize(new[] { segment }));
        }

        var text = new MessageSegment("text", new Dictionary<string, JsonElement> { ["text"] = Json("42") });
        Assert.Throws<CqCodecException>(() => CqCodec.Serialize(new[] { text }));
    }

    [Fact]
    public void Serialize_NodeWithStringContent_EscapesItAsParameter()
    {
        var content = "[CQ:face,id=123]hello&[world],";
        var segment = new MessageSegment("node", new Dictionary<string, JsonElement>
        {
            ["user_id"] = Value("10001000"),
            ["nickname"] = Value("某人"),
            ["content"] = Value(content)
        });

        Assert.Equal(
            "[CQ:node,user_id=10001000,nickname=某人,content=&#91;CQ:face&#44;id=123&#93;hello&amp;&#91;world&#93;&#44;]",
            CqCodec.Serialize(new[] { segment }));
    }

    [Fact]
    public void Serialize_NodeWithArrayContent_PreservesNestedSegments()
    {
        var content = Json("[{\"type\":\"face\",\"data\":{\"id\":\"123\"}},{\"type\":\"text\",\"data\":{\"text\":\"哈喽～\"}}]");
        var segment = new MessageSegment("node", new Dictionary<string, JsonElement>
        {
            ["user_id"] = Value("10001000"),
            ["nickname"] = Value("某人"),
            ["content"] = content
        });

        var element = CqCodec.ToJsonElement(new[] { segment });
        var node = element[0];
        Assert.Equal("node", node.GetProperty("type").GetString());
        Assert.Equal("[{\"type\":\"face\",\"data\":{\"id\":\"123\"}},{\"type\":\"text\",\"data\":{\"text\":\"哈喽～\"}}]",
            node.GetProperty("data").GetProperty("content").GetRawText());
    }

    [Fact]
    public void Serialize_NodeWithArrayContent_ThrowsRatherThanFlatteningToCq()
    {
        var segment = new MessageSegment("node", new Dictionary<string, JsonElement>
        {
            ["content"] = Json("[{\"type\":\"text\",\"data\":{\"text\":\"nested\"}}]")
        });

        Assert.Throws<CqCodecException>(() => CqCodec.Serialize(new[] { segment }));
    }

    [Fact]
    public void Serialize_Parse_RoundTripsRepresentativeMessage()
    {
        const string message = "&#91;prefix&#93;[CQ:share,title=震惊&#44;小伙&amp;...,url=http://example.test/?a=1&amp;b=2][CQ:node,user_id=1,nickname=某人,content=&#91;CQ:face&#44;id=123&#93;哈喽～]tail";

        var serialized = CqCodec.Serialize(CqCodec.Parse(message));

        Assert.Equal(message, serialized);
    }

    [Fact]
    public void ParseArray_EmptyArray_ReturnsEmptyList()
    {
        Assert.Empty(CqCodec.ParseArray(Json("[]")));
    }

    [Fact]
    public void ParseArray_SingleSegmentObject_IsAccepted()
    {
        var segment = Assert.Single(CqCodec.ParseArray(Json("{\"type\":\"face\",\"data\":{\"id\":\"178\"}}")));

        Assert.Equal("face", segment.Type);
        Assert.Equal("178", segment.GetString("id"));
    }

    [Fact]
    public void ParseArray_TextSegment_DecodesNoEntities()
    {
        var segment = Assert.Single(CqCodec.ParseArray(Json("{\"type\":\"text\",\"data\":{\"text\":\"&#91;[x]&amp;\"}}")));

        Assert.Equal("&#91;[x]&amp;", segment.GetString("text"));
    }

    [Fact]
    public void ParseArray_NullData_IsPreserved()
    {
        var segment = Assert.Single(CqCodec.ParseArray(Json("{\"type\":\"shake\",\"data\":null}")));

        Assert.Equal("shake", segment.Type);
        Assert.Null(segment.Data);
    }

    [Fact]
    public void ParseArray_PreservesOrderAdjacentTextAndUnknownTypes()
    {
        var segments = CqCodec.ParseArray(Json("[{\"type\":\"text\",\"data\":{\"text\":\"a\"}},{\"type\":\"text\",\"data\":{\"text\":\"b\"}},{\"type\":\"unknown\",\"data\":{\"x\":\"1\"}}]"));

        Assert.Collection(
            segments,
            item => AssertText(item, "a"),
            item => AssertText(item, "b"),
            item => AssertParameter(item, "unknown", "x", "1"));
    }

    [Fact]
    public void ParseArray_NodeStringContent_RemainsRawCqString()
    {
        var segments = CqCodec.ParseArray(Json("{\"type\":\"node\",\"data\":{\"user_id\":\"1\",\"nickname\":\"n\",\"content\":\"[CQ:face,id=123]hi\"}}"));
        var segment = Assert.Single(segments);

        Assert.Equal("node", segment.Type);
        Assert.Equal("1", segment.GetString("user_id"));
        Assert.Equal("n", segment.GetString("nickname"));
        Assert.Equal("[CQ:face,id=123]hi", segment.GetString("content"));
    }

    [Fact]
    public void ParseArray_NodeArrayContent_PreservesNestedSegments()
    {
        var segments = CqCodec.ParseArray(Json("{\"type\":\"node\",\"data\":{\"content\":[{\"type\":\"text\",\"data\":{\"text\":\"first\"}},{\"type\":\"face\",\"data\":{\"id\":\"123\"}}]}}"));
        var segment = Assert.Single(segments);
        var content = segment.GetData("content");

        Assert.True(content.HasValue);
        Assert.Equal(JsonValueKind.Array, content.Value.ValueKind);
        Assert.Equal(2, content.Value.GetArrayLength());
        Assert.Equal("first", content.Value[0].GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("face", content.Value[1].GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"type\":42,\"data\":{}}")]
    [InlineData("{\"type\":\"face\",\"data\":\"not-an-object\"}")]
    [InlineData("{\"type\":\"text\",\"data\":null}")]
    [InlineData("{\"type\":\"text\",\"data\":{}}")]
    public void ParseArray_InvalidSegmentShape_Throws(string json)
    {
        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json(json)));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.5")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void ParseArray_NonStringDataValue_Throws(string valueJson)
    {
        var json = "{\"type\":\"custom\",\"data\":{\"value\":" + valueJson + "}}";

        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json(json)));
    }

    [Fact]
    public void ParseArray_NonStringTextValue_Throws()
    {
        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json("{\"type\":\"text\",\"data\":{\"text\":42}}")));
    }

    [Fact]
    public void ParseArray_NodeContentNonStringOrArray_Throws()
    {
        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json("{\"type\":\"node\",\"data\":{\"content\":42}}")));
        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json("{\"type\":\"node\",\"data\":{\"content\":null}}")));
        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json("{\"type\":\"node\",\"data\":{\"content\":{}}}")));
    }

    [Fact]
    public void ParseArray_InvalidNestedArraySegment_Throws()
    {
        var json = "{\"type\":\"node\",\"data\":{\"content\":[{\"type\":\"text\",\"data\":{}}]}}";

        Assert.Throws<CqCodecException>(() => CqCodec.ParseArray(Json(json)));
    }

    [Fact]
    public void ParseArray_ResultRemainsUsableAfterSourceDocumentDisposed()
    {
        JsonElement value;
        using (var document = JsonDocument.Parse("[{\"type\":\"text\",\"data\":{\"text\":\"persistent\"}}]"))
        {
            value = document.RootElement.Clone();
        }

        var segment = Assert.Single(CqCodec.ParseArray(value));

        Assert.Equal("persistent", segment.GetString("text"));
    }

    [Fact]
    public void ToJsonElement_EmptySequence_ProducesEmptyArray()
    {
        var element = CqCodec.ToJsonElement(Array.Empty<MessageSegment>());

        Assert.Equal(JsonValueKind.Array, element.ValueKind);
        Assert.Equal(0, element.GetArrayLength());
    }

    [Fact]
    public void ToJsonElement_MixedMessage_PreservesRawTextAndParameterTypes()
    {
        var segments = new[]
        {
            MessageSegment.Text("[raw]&text"),
            new MessageSegment("custom", new Dictionary<string, JsonElement>
            {
                ["empty"] = Value(string.Empty),
                ["equals"] = Value("a=b"),
                ["comma"] = Value("a,b")
            })
        };

        var element = CqCodec.ToJsonElement(segments);

        Assert.Equal(2, element.GetArrayLength());
        Assert.Equal("text", element[0].GetProperty("type").GetString());
        Assert.Equal("[raw]&text", element[0].GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("custom", element[1].GetProperty("type").GetString());
        Assert.Equal(string.Empty, element[1].GetProperty("data").GetProperty("empty").GetString());
        Assert.Equal("a=b", element[1].GetProperty("data").GetProperty("equals").GetString());
        Assert.Equal("a,b", element[1].GetProperty("data").GetProperty("comma").GetString());
    }

    [Fact]
    public void ToJsonElement_NullData_ProducesNullDataProperty()
    {
        var element = CqCodec.ToJsonElement(new[] { new MessageSegment("shake", null) });

        Assert.Equal(JsonValueKind.Null, element[0].GetProperty("data").ValueKind);
    }

    [Fact]
    public void ParseArray_ToJsonElement_RoundTripsNodeArrayContent()
    {
        const string json = "[{\"type\":\"node\",\"data\":{\"user_id\":\"1\",\"content\":[{\"type\":\"text\",\"data\":{\"text\":\"hello\"}},{\"type\":\"face\",\"data\":{\"id\":\"2\"}}]}}]";

        var element = CqCodec.ToJsonElement(CqCodec.ParseArray(Json(json)));

        Assert.Equal(1, element.GetArrayLength());
        var node = element[0];
        Assert.Equal("node", node.GetProperty("type").GetString());
        Assert.Equal("1", node.GetProperty("data").GetProperty("user_id").GetString());
        var content = node.GetProperty("data").GetProperty("content");
        Assert.Equal(JsonValueKind.Array, content.ValueKind);
        Assert.Equal(2, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("hello", content[0].GetProperty("data").GetProperty("text").GetString());
        Assert.Equal("face", content[1].GetProperty("type").GetString());
        Assert.Equal("2", content[1].GetProperty("data").GetProperty("id").GetString());
    }

    [Fact]
    public void ToJsonElement_ResultRemainsUsableAfterSourceElementDisposed()
    {
        MessageSegment segment;
        using (var document = JsonDocument.Parse("{\"type\":\"custom\",\"data\":{\"x\":\"y\"}}"))
        {
            segment = Assert.Single(CqCodec.ParseArray(document.RootElement));
        }

        var element = CqCodec.ToJsonElement(new[] { segment });

        Assert.Equal("y", element[0].GetProperty("data").GetProperty("x").GetString());
    }

    private static JsonElement Value(string value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void AssertText(MessageSegment segment, string expected)
    {
        Assert.Equal("text", segment.Type);
        Assert.Equal(expected, segment.GetString("text"));
    }

    private static void AssertParameter(MessageSegment segment, string type, string key, string expected)
    {
        Assert.Equal(type, segment.Type);
        Assert.NotNull(segment.Data);
        Assert.Equal(expected, segment.GetString(key));
    }
}

public sealed class CqCodecExceptionTests
{
    [Fact]
    public void MessageConstructor_PreservesMessageAndDerivesFromFormatException()
    {
        var exception = new CqCodecException("invalid CQ code");

        Assert.Equal("invalid CQ code", exception.Message);
        Assert.Null(exception.InnerException);
        Assert.IsAssignableFrom<FormatException>(exception);
    }

    [Fact]
    public void InnerExceptionConstructor_PreservesMessageAndInnerException()
    {
        var inner = new InvalidOperationException("cause");

        var exception = new CqCodecException("invalid CQ code", inner);

        Assert.Equal("invalid CQ code", exception.Message);
        Assert.Same(inner, exception.InnerException);
        Assert.IsAssignableFrom<FormatException>(exception);
    }

    [Fact]
    public void ErrorCodeConstructor_PreservesErrorCodeAndMessage()
    {
        var exception = new CqCodecException(1400, "bad request");

        Assert.Equal(1400, exception.ErrorCode);
        Assert.Equal("bad request", exception.Message);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void ErrorCode_AcceptsArbitraryIntegerValues()
    {
        Assert.Equal(-1, new CqCodecException(-1, "custom").ErrorCode);
        Assert.Equal(int.MaxValue, new CqCodecException(int.MaxValue, "custom").ErrorCode);
    }
}
