using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Core.Models;
using QQBot.Core.State;

namespace QQBot.Core.Events;

/// <summary>Account-scoped event with a stable identity across transport retries.</summary>
public abstract record BotEvent(AccountId AccountId, string EventKey, DateTimeOffset OccurredAt, DeliveryKind DeliveryKind)
{
    public AccountId AccountId { get; } = AccountId ?? throw new ArgumentNullException(nameof(AccountId));
    public string EventKey { get; } = string.IsNullOrWhiteSpace(EventKey)
        ? throw new ArgumentException("Event key must be stable and non-empty.", nameof(EventKey))
        : EventKey;
    public DeliveryKind DeliveryKind { get; } = Enum.IsDefined(DeliveryKind)
        ? DeliveryKind
        : throw new ArgumentOutOfRangeException(nameof(DeliveryKind));
}

public sealed record MessageBotEvent : BotEvent
{
    public ChatMessage Message { get; }

    public MessageBotEvent(AccountId accountId, string eventKey, ChatMessage message, DateTimeOffset occurredAt, DeliveryKind deliveryKind = DeliveryKind.Realtime)
        : base(accountId, eventKey, occurredAt, deliveryKind)
    {
        Message = message ?? throw new ArgumentNullException(nameof(message));
        ValidateProtocolKey(accountId, message);
        if (message.AccountId != accountId)
            throw new ArgumentException("Message account does not match event account.", nameof(message));
        if (message.DeliveryKind != deliveryKind)
            throw new ArgumentException("Message delivery kind does not match event delivery kind.", nameof(message));
    }

    public static MessageBotEvent FromMessage(ChatMessage message, DateTimeOffset occurredAt, string? stableEventKey = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var key = stableEventKey ?? message.ProtocolKey?.EventKey ?? throw new ArgumentException("Messages without a protocol key require an explicit stable event key.", nameof(stableEventKey));
        if (message.ProtocolKey is { } protocolKey && protocolKey.AccountId != message.AccountId)
            throw new ArgumentException("Message protocol key belongs to another account.", nameof(message));
        return new MessageBotEvent(message.AccountId, key, message, occurredAt, message.DeliveryKind);
    }

    private static void ValidateProtocolKey(AccountId accountId, ChatMessage message)
    {
        if (message.ProtocolKey is not { } key)
            return;
        if (key.AccountId != accountId)
            throw new ArgumentException("Message protocol key belongs to another account.", nameof(message));
        if (key.ChatId != message.ChatId)
            throw new ArgumentException("Message protocol key belongs to another chat.", nameof(message));
    }
}

public sealed record StateChangedBotEvent : BotEvent
{
    public AccountStateTransition Transition { get; }

    public StateChangedBotEvent(AccountId accountId, string eventKey, AccountStateTransition transition, DateTimeOffset occurredAt)
        : base(accountId, eventKey, occurredAt, DeliveryKind.Realtime)
    {
        Transition = transition ?? throw new ArgumentNullException(nameof(transition));
    }

    public static StateChangedBotEvent FromTransition(AccountId accountId, AccountStateTransition transition, DateTimeOffset occurredAt) =>
        new(accountId, $"account:{accountId}:state:{(transition ?? throw new ArgumentNullException(nameof(transition))).Version}", transition, occurredAt);
}

public sealed record LoginChallengeBotEvent : BotEvent
{
    public LoginChallenge Challenge { get; }

    public LoginChallengeBotEvent(AccountId accountId, string eventKey, LoginChallenge challenge, DateTimeOffset occurredAt)
        : base(accountId, eventKey, occurredAt, DeliveryKind.Realtime)
    {
        Challenge = challenge ?? throw new ArgumentNullException(nameof(challenge));
        if (challenge.AccountId != accountId)
            throw new ArgumentException("Login challenge belongs to another account.", nameof(challenge));
    }
}

public enum BotNoticeKind { FriendRequest, GroupMemberChanged, GroupNotice, KickOffline, General }

public sealed record NoticeBotEvent : BotEvent
{
    public BotNoticeKind NoticeKind { get; }
    public string? NoticeId { get; init; }
    public JsonElement Data { get; init; }

    public NoticeBotEvent(AccountId accountId, string eventKey, BotNoticeKind noticeKind, DateTimeOffset occurredAt)
        : base(accountId, eventKey, occurredAt, DeliveryKind.Realtime)
    {
        if (!Enum.IsDefined(noticeKind))
            throw new ArgumentOutOfRangeException(nameof(noticeKind));
        NoticeKind = noticeKind;
    }
}
