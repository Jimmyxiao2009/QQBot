using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.State;
using QQBot.Host.Logging;

namespace QQBot.Host.Events;

public abstract record HostEvent(DateTimeOffset OccurredAtUtc);
public sealed record AccountStateHostEvent(AccountId AccountId, AccountState State, string? Error = null, DateTimeOffset? OccurredAtUtc = null)
    : HostEvent(OccurredAtUtc ?? DateTimeOffset.UtcNow);
public sealed record LoginChallengeHostEvent(AccountId AccountId, LoginChallenge Challenge, DateTimeOffset? OccurredAtUtc = null)
    : HostEvent(OccurredAtUtc ?? DateTimeOffset.UtcNow);
/// <summary>QrToken is intentionally omitted; only the PNG bytes are exposed.</summary>
public sealed record BotEventHostEvent(BotEvent Event, DateTimeOffset? OccurredAtUtc = null) : HostEvent(OccurredAtUtc ?? DateTimeOffset.UtcNow);
public sealed record LogHostEvent(StructuredLogEntry Entry, DateTimeOffset? OccurredAtUtc = null) : HostEvent(OccurredAtUtc ?? DateTimeOffset.UtcNow);
public sealed record MetricsHostEvent(HostMetricsSnapshot Metrics, DateTimeOffset? OccurredAtUtc = null) : HostEvent(OccurredAtUtc ?? DateTimeOffset.UtcNow);
