using System.Text.Json;

namespace QQBot.Host.Management;

/// <summary>All mutating methods are serialized by the IPC server before this handler is called.</summary>
public interface IManagementCommandHandler
{
    bool IsMutation(string method);
    Task<JsonElement> HandleAsync(string method, JsonElement parameters, CancellationToken cancellationToken);
}
