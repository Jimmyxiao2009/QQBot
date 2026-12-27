using System.Globalization;
using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.Protocol;
using QQBot.Core.Storage;
using QQBot.OneBot;
using QQBot.Host.Resources;
using OBMessage = QQBot.OneBot.Messages.MessageSegment;
using OBCq = QQBot.OneBot.Messages.CqCodec;

namespace QQBot.Host.OneBot;

/// <summary>Lossless ordered conversion between the Host DTOs and Core rich-message segments.</summary>
internal static class OneBotMessageConverter
{
    public static async Task<IReadOnlyList<MessageSegment>> ToCoreAsync(
        IReadOnlyList<OBMessage> source,
        AccountId accountId,
        IQQProtocol protocol,
        ChatId chatId,
        MessageIdStore messageIds,
        SafeResourceLoader resources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new List<MessageSegment>(source.Count);
        foreach (var segment in source)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (segment.Type)
            {
                case "text":
                    result.Add(MessageSegment.Text(segment.GetString("text") ?? throw Invalid("A text segment requires a string 'text' value.")));
                    break;
                case "face":
                    result.Add(MessageSegment.Face(RequiredString(segment, "id")));
                    break;
                case "at":
                    var target = RequiredString(segment, "qq");
                    if (target != "all") _ = ChatId.Private(target);
                    result.Add(MessageSegment.At(target, segment.GetString("name")));
                    break;
                case "reply":
                    var replyId = PositiveInt64(RequiredString(segment, "id"), "reply.id");
                    var reply = await messageIds.TryResolveAsync(replyId, accountId.Value, cancellationToken).ConfigureAwait(false)
                        ?? throw Invalid("The reply message_id is unknown or belongs to another account.");
                    result.Add(MessageSegment.Reply(replyId.ToString(CultureInfo.InvariantCulture), ToProtocolKey(reply)));
                    break;
                case "image":
                    if (segment.GetString("type") == "flash")
                        throw Unsupported("Flash images are not supported by the current QQ protocol adapter.");
                    var image = await LoadMediaAsync(segment, protocol, chatId, resources, cancellationToken).ConfigureAwait(false);
                    result.Add(MessageSegment.Image(image, string.Equals(segment.GetString("sub_type"), "1", StringComparison.Ordinal)));
                    break;
                case "record":
                    result.Add(MessageSegment.Record(await LoadMediaAsync(segment, protocol, chatId, resources, cancellationToken).ConfigureAwait(false)));
                    break;
                case "video":
                    result.Add(MessageSegment.Video(await LoadMediaAsync(segment, protocol, chatId, resources, cancellationToken).ConfigureAwait(false)));
                    break;
                case "forward":
                    result.Add(MessageSegment.Forward(RequiredString(segment, "id")));
                    break;
                case "json":
                    result.Add(ParseJsonSegment(RequiredString(segment, "data")));
                    break;
                case "xml":
                    result.Add(MessageSegment.Xml(RequiredString(segment, "data")));
                    break;
                case "node":
                    throw Unsupported("Sending node segments is unsupported: Core NodeSegment has no content payload.");
                case "poke":
                    throw Unsupported("The Core IQQProtocol boundary has no poke-send operation.");
                default:
                    throw Unsupported($"Message segment type '{segment.Type}' is unsupported.");
            }
        }
        return result;
    }

    public static IReadOnlyList<OBMessage> ToOneBot(ChatMessage message, long messageId)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (messageId <= 0)
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The protocol message cannot be represented by a OneBot Int32 message_id.");
        return message.Segments.Select(segment => segment switch
        {
            TextSegment text => OBMessage.Text(text.Text),
            FaceSegment face => Data("face", ("id", face.FaceId)),
            AtSegment at => Data("at", ("qq", at.TargetId), ("name", at.DisplayName)),
            ImageSegment image => Data("image", ("file", MediaFile(image.Media)), ("sub_type", image.IsSticker ? "1" : "0")),
            ReplySegment reply => Data("reply", ("id", reply.MessageId)),
            RecordSegment record => Data("record", ("file", MediaFile(record.Media))),
            VideoSegment video => Data("video", ("file", MediaFile(video.Media))),
            PokeSegment poke => Data("poke", ("qq", poke.TargetId.ToString(CultureInfo.InvariantCulture))),
            ForwardSegment forward => Data("forward", ("id", forward.ForwardId)),
            JsonSegment json => Data("json", ("data", json.Data.GetRawText())),
            XmlSegment xml => Data("xml", ("data", xml.Data)),
            NodeSegment => throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "A Core node segment has no OneBot projection."),
            _ => throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Unknown Core message segment.")
        }).ToArray();
    }

    public static string RawMessage(ChatMessage message, long messageId) => OBCq.Serialize(ToOneBot(message, messageId));

    public static ProtocolMessageKey ToProtocolKey(MessageIdRecord record)
    {
        var key = record.Key;
        var account = AccountId.Create(key.AccountId);
        var chat = key.ChatKind == "private" ? ChatId.Private(key.PeerId)
            : key.ChatKind == "group" ? ChatId.Group(key.PeerId)
            : throw new FormatException("Unknown persisted chat kind.");
        return new ProtocolMessageKey(account, chat.Kind, chat.PeerId, key.ProtocolSequence, key.ProtocolRandom, key.ProtocolTimestamp);
    }

    private static async Task<MediaReference> LoadMediaAsync(OBMessage segment, IQQProtocol protocol, ChatId chatId, SafeResourceLoader resources, CancellationToken cancellationToken)
    {
        var input = RequiredString(segment, "file");
        var loaded = await resources.LoadAsync(input, cancellationToken).ConfigureAwait(false);
        await using var content = new MemoryStream(loaded.Bytes, writable: false);
        // MediaUploadRequest takes ownership of the stream; the protocol must dispose it.
        return await protocol.UploadMediaAsync(chatId, new MediaUploadRequest(content, "upload", loaded.ContentType)
        {
            Size = loaded.Bytes.Length
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static JsonSegment ParseJsonSegment(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return MessageSegment.Json(document.RootElement.Clone());
        }
        catch (JsonException exception)
        {
            throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "The json segment contains invalid JSON.", exception);
        }
    }

    private static OBMessage Data(string type, params (string Name, string? Value)[] values) =>
        new(type, values.Where(value => value.Value is not null)
            .ToDictionary(value => value.Name, value => JsonSerializer.SerializeToElement(value.Value!), StringComparer.Ordinal));

    private static string MediaFile(MediaReference media)
    {
        var file = string.IsNullOrWhiteSpace(media.Url) ? media.MediaId : media.Url;
        if (string.IsNullOrWhiteSpace(file))
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "The protocol returned media without a URL or media ID.");
        return file;
    }

    private static string RequiredString(OBMessage segment, string name) => segment.GetString(name) is { Length: > 0 } value
        ? value
        : throw Invalid($"Message segment '{segment.Type}' requires a non-empty string '{name}'.");

    private static long PositiveInt64(string value, string name) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result > 0
        ? result
        : throw Invalid($"{name} must be a positive OneBot Int32 message ID.");

    internal static OneBotOperationException Invalid(string message) => new(OneBotRetCodes.InvalidRequest, message);
    internal static OneBotOperationException Unsupported(string message) => OneBotOperationException.Unsupported(message);
}
