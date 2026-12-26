using System.Security.Cryptography;
using System.Text;
using QQBot.Core.Events;
using QQBot.Core.Models;

namespace QQBot.Protocol.Services;

public sealed partial class QqProtocol
{
    /// <summary>Single realtime projection boundary. Historical pages never enter this channel.</summary>
    public Task PublishMessageAsync(ChatMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        if (message.DeliveryKind == DeliveryKind.Historical) return Task.CompletedTask;
        if (message.AccountId != _accountId)
            throw new ArgumentException("Message belongs to another account.", nameof(message));
        string key = message.ProtocolKey?.EventKey ?? StableMessageKey(message);
        BotEvent projected = MessageBotEvent.FromMessage(message, message.SentAt, key);
        return _events.WriteAsync(projected, cancellationToken).AsTask();
    }

    internal static string StableMessageKey(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var identity = new StringBuilder();
        identity.Append(message.AccountId.Value).Append('\u001f')
            .Append(message.ChatId.Value).Append('\u001f')
            .Append(message.SenderId).Append('\u001f')
            .Append(message.SentAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\u001f');
        foreach (MessageSegment segment in message.Segments)
        {
            identity.Append(segment.Kind).Append(':');
            switch (segment)
            {
                case TextSegment text: identity.Append(text.Text); break;
                case FaceSegment face: identity.Append(face.FaceId); break;
                case AtSegment at: identity.Append(at.TargetId); break;
                case ImageSegment image: identity.Append(image.Media.MediaId).Append('|').Append(image.Media.Url); break;
                case ReplySegment reply: identity.Append(reply.MessageId); break;
                case RecordSegment record: identity.Append(record.Media.MediaId).Append('|').Append(record.Media.Url); break;
                case VideoSegment video: identity.Append(video.Media.MediaId).Append('|').Append(video.Media.Url); break;
                case PokeSegment poke: identity.Append(poke.TargetId); break;
                case ForwardSegment forward: identity.Append(forward.ForwardId); break;
                case NodeSegment node: identity.Append(node.NodeId); break;
                case JsonSegment json: identity.Append(json.Data); break;
                case XmlSegment xml: identity.Append(xml.Data); break;
            }
            identity.Append('\u001e');
        }
        return "message:" + message.AccountId.Value + ':' + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
    }
}
