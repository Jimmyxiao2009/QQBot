using QQBot.Core.Events;

namespace QQBot.Host.Events;

/// <summary>Per-account synchronous sink invoked by the supervisor before management fan-out.</summary>
public interface IAccountEventPublisher
{
    bool TryPublish(BotEvent botEvent);
}
