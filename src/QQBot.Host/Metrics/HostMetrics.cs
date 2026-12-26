using System.Collections.Concurrent;

namespace QQBot.Host.Metrics;

public sealed record HostMetricsSnapshot(long StartedAtUnixSeconds, long UptimeSeconds, long AccountStarts, long AccountStops,
    long Reconnects, long LoginFailures, long SessionExpirations, long ManagementRequests, long ManagementAuthFailures,
    long ResourceRequests, long ResourceRejections, long DroppedEvents);

public sealed class HostMetrics
{
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private long _accountStarts, _accountStops, _reconnects, _loginFailures, _sessionExpirations, _managementRequests, _managementAuthFailures, _resourceRequests, _resourceRejections, _droppedEvents;
    public void AccountStart() => Interlocked.Increment(ref _accountStarts);
    public void AccountStop() => Interlocked.Increment(ref _accountStops);
    public void Reconnect() => Interlocked.Increment(ref _reconnects);
    public void LoginFailure() => Interlocked.Increment(ref _loginFailures);
    public void SessionExpiration() => Interlocked.Increment(ref _sessionExpirations);
    public void ManagementRequest() => Interlocked.Increment(ref _managementRequests);
    public void ManagementAuthFailure() => Interlocked.Increment(ref _managementAuthFailures);
    public void ResourceRequest() => Interlocked.Increment(ref _resourceRequests);
    public void ResourceRejection() => Interlocked.Increment(ref _resourceRejections);
    public void DroppedEvent() => Interlocked.Increment(ref _droppedEvents);
    public HostMetricsSnapshot Snapshot() => new(_started.ToUnixTimeSeconds(), (long)(DateTimeOffset.UtcNow - _started).TotalSeconds,
        Interlocked.Read(ref _accountStarts), Interlocked.Read(ref _accountStops), Interlocked.Read(ref _reconnects),
        Interlocked.Read(ref _loginFailures), Interlocked.Read(ref _sessionExpirations), Interlocked.Read(ref _managementRequests),
        Interlocked.Read(ref _managementAuthFailures), Interlocked.Read(ref _resourceRequests), Interlocked.Read(ref _resourceRejections), Interlocked.Read(ref _droppedEvents));
}
