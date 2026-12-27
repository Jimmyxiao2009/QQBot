using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Core.Protocol;
using QQBot.Core.Storage;
using QQBot.Host.Resources;
using QQBot.OneBot;
using QQBot.OneBot.Messages;
using QQBot.OneBot.Operations;
using QQBot.Transport;

namespace QQBot.Host.OneBot;

/// <summary>
/// Executes quick operations only against persisted IDs or pending request flags
/// belonging to this adapter's account. Arbitrary quick-operation targets are rejected.
/// </summary>
public sealed class QQBotOneBotQuickOperationHandler : IOneBotQuickOperationHandler
{
    private readonly QQBotOneBotApiHandler _api;
    private readonly AccountId _accountId;
    private readonly MessageIdStore _messageIds;

    public QQBotOneBotQuickOperationHandler(IQQProtocol protocol, AccountId accountId, MessageIdStore messageIds, SafeResourceLoader resources)
    {
        _accountId = accountId ?? throw new ArgumentNullException(nameof(accountId));
        _messageIds = messageIds ?? throw new ArgumentNullException(nameof(messageIds));
        _api = new QQBotOneBotApiHandler(protocol, accountId, messageIds, resources);
    }

    public async Task<JsonElement?> HandleAsync(JsonElement eventPayload, JsonElement quickOperation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (quickOperation.ValueKind != JsonValueKind.Object)
            throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Quick operation must be an object.");
        if (quickOperation.TryGetProperty("quick_operation", out var nested))
        {
            if (nested.ValueKind != JsonValueKind.Object)
                throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "quick_operation must be an object.");
            quickOperation = nested;
        }
        if (eventPayload.ValueKind != JsonValueKind.Object ||
            !eventPayload.TryGetProperty("self_id", out var selfId) || selfId.ValueKind != JsonValueKind.Number ||
            !selfId.TryGetInt64(out var selfIdValue))
            throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Quick operation event has no valid self_id.");
        var profile = await _api.GetLoginInfoAsync(cancellationToken).ConfigureAwait(false);
        if (!profile.HasValue || profile.Value.GetProperty("user_id").GetInt64() != selfIdValue)
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Quick operation event belongs to another account.");

        var postType = RequiredString(eventPayload, "post_type");
        if (postType == "request")
            return await HandleRequestAsync(eventPayload, quickOperation, cancellationToken).ConfigureAwait(false);
        if (postType == "message")
            return await HandleMessageAsync(eventPayload, quickOperation, cancellationToken).ConfigureAwait(false);
        throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Quick operations are only valid for message and request events.");
    }

    private async Task<JsonElement?> HandleRequestAsync(JsonElement eventPayload, JsonElement quickOperation, CancellationToken cancellationToken)
    {
        if (RequiredString(eventPayload, "request_type") != "friend")
            throw OneBotOperationException.Unsupported("Only real friend-request flags are supported by quick operations.");
        var flag = RequiredString(eventPayload, "flag");
        if (!quickOperation.TryGetProperty("approve", out var approve) || approve.ValueKind != JsonValueKind.Boolean)
            throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Friend-request quick operation requires boolean approve.");
        var remark = OptionalString(quickOperation, "remark") ?? string.Empty;
        return await _api.SetFriendAddRequestAsync(new OneBotFriendAddRequestParameters(flag, approve.GetBoolean(), remark), cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonElement?> HandleMessageAsync(JsonElement eventPayload, JsonElement quickOperation, CancellationToken cancellationToken)
    {
        var messageType = RequiredString(eventPayload, "message_type");
        if (messageType is not ("private" or "group"))
            throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Invalid quick-operation message_type.");
        var messageId = RequiredPositiveInt64(eventPayload, "message_id");
        MessageIdRecord record;
        try
        {
            record = await _messageIds.TryResolveAsync(messageId, _accountId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Quick operation message_id is unknown or belongs to another account.");
        }
        catch (MessageIdStoreDatabaseException exception)
        {
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Persistent message storage failed.", exception);
        }
        var stored = await _api.GetMsgAsync(new OneBotMessageIdParameters(messageId), cancellationToken).ConfigureAwait(false);
        if (!stored.HasValue || stored.Value.GetProperty("message_type").GetString() != messageType)
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Quick operation does not match the persisted message.");

        long? groupId = messageType == "group" ? RequiredInt64(eventPayload, "group_id") : null;
        if (groupId.HasValue && (!record.Key.ChatKind.Equals("group", StringComparison.Ordinal) || record.Key.PeerId != groupId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Quick operation group does not match the persisted message.");
        if (!groupId.HasValue && (!record.Key.ChatKind.Equals("private", StringComparison.Ordinal) || record.Key.PeerId != RequiredInt64(eventPayload, "user_id").Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            throw new OneBotOperationException(OneBotRetCodes.OperationFailed, "Quick operation private peer does not match the persisted message.");

        JsonElement? lastResult = null;
        if (quickOperation.TryGetProperty("reply", out var reply))
        {
            IReadOnlyList<MessageSegment> segments;
            var autoEscape = quickOperation.TryGetProperty("auto_escape", out var escapeValue) &&
                escapeValue.ValueKind == JsonValueKind.Boolean && escapeValue.GetBoolean();
            try
            {
                segments = reply.ValueKind switch
                {
                    JsonValueKind.String when autoEscape => [MessageSegment.Text(reply.GetString()!)],
                    JsonValueKind.String => CqCodec.Parse(reply.GetString()!),
                    JsonValueKind.Array or JsonValueKind.Object => CqCodec.ParseArray(reply),
                    _ => throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Quick reply must be a string, segment array, or segment object.")
                };
            }
            catch (CqCodecException exception)
            {
                throw new OneBotOperationException(exception.ErrorCode, exception.Message, exception);
            }
            if (groupId.HasValue && quickOperation.TryGetProperty("at_sender", out var atSender) && atSender.ValueKind == JsonValueKind.Boolean && atSender.GetBoolean())
            {
                var senderId = eventPayload.GetProperty("user_id").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
                segments = [.. segments, new MessageSegment("at", new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["qq"] = JsonSerializer.SerializeToElement(senderId)
                })];
            }
            var send = new OneBotSendMessageParameters
            {
                MessageType = messageType,
                GroupId = groupId,
                UserId = groupId.HasValue ? null : RequiredInt64(eventPayload, "user_id"),
                Message = reply,
                AutoEscape = autoEscape,
                Segments = segments
            };
            lastResult = groupId.HasValue
                ? await _api.SendGroupMsgAsync(send, cancellationToken).ConfigureAwait(false)
                : await _api.SendPrivateMsgAsync(send, cancellationToken).ConfigureAwait(false);
        }
        if (quickOperation.TryGetProperty("delete", out var delete) && delete.ValueKind == JsonValueKind.Boolean && delete.GetBoolean())
            await _api.DeleteMsgAsync(new OneBotMessageIdParameters(messageId), cancellationToken).ConfigureAwait(false);

        if (groupId.HasValue && (quickOperation.TryGetProperty("kick", out _) || quickOperation.TryGetProperty("ban", out _)))
        {
            var userId = stored.Value.GetProperty("sender").GetProperty("user_id").GetInt64();
            var group = groupId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (quickOperation.TryGetProperty("kick", out var kick) && kick.ValueKind == JsonValueKind.Boolean && kick.GetBoolean())
                await _api.SetGroupKickAsync(new OneBotGroupKickParameters(groupId.Value, userId, false), cancellationToken).ConfigureAwait(false);
            if (quickOperation.TryGetProperty("ban", out var ban) && ban.ValueKind == JsonValueKind.Boolean && ban.GetBoolean())
            {
                var duration = 1800;
                if (quickOperation.TryGetProperty("ban_duration", out var durationElement))
                {
                    if (durationElement.ValueKind != JsonValueKind.Number || !durationElement.TryGetInt32(out duration) || duration is < 0 or > 2592000)
                        throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, "Invalid quick-operation ban_duration.");
                }
                await _api.SetGroupBanAsync(new OneBotGroupBanParameters(groupId.Value, userId, duration), cancellationToken).ConfigureAwait(false);
            }
        }
        return lastResult;
    }

    private static string RequiredString(JsonElement value, string name) => value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(property.GetString())
        ? property.GetString()!
        : throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, $"Quick-operation event requires '{name}'.");

    private static string? OptionalString(JsonElement value, string name) => value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static long RequiredInt64(JsonElement value, string name) => value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number) && number > 0
        ? number : throw new OneBotOperationException(OneBotRetCodes.InvalidRequest, $"Quick-operation event requires positive '{name}'.");

    private static long RequiredPositiveInt64(JsonElement value, string name) => RequiredInt64(value, name);
}
