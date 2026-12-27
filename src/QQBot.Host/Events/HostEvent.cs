using QQBot.Core.Events;
using QQBot.Core.Identity;
using QQBot.Core.State;
using QQBot.Host.Logging;
using QQBot.Host.Metrics;

namespace QQBot.Host.Events;

public abstract record HostEvent(DateTimeOffset OccurredAtUtc);
public sealed record AccountStateHostEvent : HostEvent
{
    public AccountStateHostEvent(AccountId AccountId, AccountState State, string? Error = null, DateTimeOffset? OccurredAtUtc = null)
        : base(OccurredAtUtc ?? DateTimeOffset.UtcNow)
    {
        this.AccountId = AccountId;
        this.State = State;
        this.Error = Error;
    }

    public AccountId AccountId { get; init; }
    public AccountState State { get; init; }
    public string? Error { get; init; }

    public void Deconstruct(AccountId AccountId, AccountState State, string? Error, out DateTimeOffset? OccurredAtUtc)
    {
        AccountId = this.AccountId;
        State = this.State;
        Error = this.Error;
        OccurredAtUtc = this.OccurredAtUtc;
    }
}
public sealed record LoginChallengeHostEvent : HostEvent
{
    public LoginChallengeHostEvent(AccountId AccountId, LoginChallenge Challenge, DateTimeOffset? OccurredAtUtc = null)
        : base(OccurredAtUtc ?? DateTimeOffset.UtcNow)
    {
        this.AccountId = AccountId;
        this.Challenge = Challenge;
    }

    public AccountId AccountId { get; init; }
    public LoginChallenge Challenge { get; init; }

    public void Deconstruct(AccountId AccountId, LoginChallenge Challenge, out DateTimeOffset? OccurredAtUtc)
    {
        AccountId = this.AccountId;
        Challenge = this.Challenge;
        OccurredAtUtc = this.OccurredAtUtc;
    }
}
/// <summary>QrToken is intentionally omitted; only the PNG bytes are exposed.</summary>
public sealed record BotEventHostEvent : HostEvent
{
    public BotEventHostEvent(BotEvent Event, DateTimeOffset? OccurredAtUtc = null)
        : base(OccurredAtUtc ?? DateTimeOffset.UtcNow)
    {
        this.Event = Event;
    }

    public BotEvent Event { get; init; }

    public void Deconstruct(BotEvent Event, out DateTimeOffset? OccurredAtUtc)
    {
        Event = this.Event;
        OccurredAtUtc = this.OccurredAtUtc;
    }
}
public sealed record LogHostEvent : HostEvent
{
    public LogHostEvent(StructuredLogEntry Entry, DateTimeOffset? OccurredAtUtc = null)
        : base(OccurredAtUtc ?? DateTimeOffset.UtcNow)
    {
        this.Entry = Entry;
    }

    public StructuredLogEntry Entry { get; init; }

    public void Deconstruct(StructuredLogEntry Entry, out DateTimeOffset? OccurredAtUtc)
    {
        Entry = this.Entry;
        OccurredAtUtc = this.OccurredAtUtc;
    }
}
public sealed record MetricsHostEvent : HostEvent
{
    public MetricsHostEvent(HostMetricsSnapshot Metrics, DateTimeOffset? OccurredAtUtc = null)
        : base(OccurredAtUtc ?? DateTimeOffset.UtcNow)
    {
        this.Metrics = Metrics;
    }

    public HostMetricsSnapshot Metrics { get; init; }

    public void Deconstruct(HostMetricsSnapshot Metrics, out DateTimeOffset? OccurredAtUtc)
    {
        Metrics = this.Metrics;
        OccurredAtUtc = this.OccurredAtUtc;
    }
}
