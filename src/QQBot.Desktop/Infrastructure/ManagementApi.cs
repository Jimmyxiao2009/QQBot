using System.Text.Json;
using QQBot.Desktop.ViewModels;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.Infrastructure;

/// <summary>Single mapping point for management contract v1 request shapes.</summary>
public static class ManagementApi
{
    public static Task<JsonElement> SnapshotAsync(IMangementClient client, CancellationToken ct = default)
        => client.SendAsync("host.snapshot", cancellationToken: ct);

    public static async Task<JsonElement[]> AccountsAsync(IMangementClient client, CancellationToken ct = default)
    {
        var result = await client.SendAsync("accounts.list", cancellationToken: ct).ConfigureAwait(false);
        return JsonLayer.Items(result, "accounts");
    }

    public static Task<JsonElement> AddAccountAsync(IMangementClient client, string id, string displayName, string uin,
        string? credential, bool enabled, CancellationToken ct = default)
        => client.SendAsync("accounts.add", new
        {
            account = new { id, displayName, uin, enabled, credential },
        }, cancellationToken: ct);

    public static Task<JsonElement> AccountCommandAsync(IMangementClient client, string method, string accountId,
        bool restore = false, CancellationToken ct = default)
        => client.SendAsync(method, new { accountId, restoreSession = restore }, cancellationToken: ct);

    public static Task<JsonElement> RemoveAccountAsync(IMangementClient client, string accountId, CancellationToken ct = default)
        => client.SendAsync("accounts.remove", new { accountId }, cancellationToken: ct);

    public static async Task<JsonElement[]> ConnectionsAsync(IMangementClient client, string? accountId = null,
        CancellationToken ct = default)
    {
        var result = await client.SendAsync("connections.list", accountId is null ? null : new { accountId }, cancellationToken: ct).ConfigureAwait(false);
        return JsonLayer.Items(result, "connections");
    }

    public static Task<JsonElement> SaveConnectionAsync(IMangementClient client, ConnectionEdit edit, CancellationToken ct = default)
        => client.SendAsync("connections.save", new
        {
            connection = new
            {
                edit.Id,
                edit.Kind,
                edit.Target,
                edit.AccountId,
                edit.Enabled,
                accessToken = string.IsNullOrEmpty(edit.AccessToken) ? null : edit.AccessToken,
            },
        }, cancellationToken: ct);

    public static Task<JsonElement> ConnectionCommandAsync(IMangementClient client, string method, string id,
        CancellationToken ct = default)
        => client.SendAsync(method, new { connectionId = id }, cancellationToken: ct);

    public static Task<JsonElement> QueryLogsAsync(IMangementClient client, string? level, string? source, string? accountId,
        string? search, int limit, CancellationToken ct = default)
        => client.SendAsync("logs.query", new { level, source, accountId, search, limit }, cancellationToken: ct);

    public static Task<JsonElement> InvokeAsync(IMangementClient client, string accountId, string action, JsonElement parameters,
        string? confirm, CancellationToken ct = default)
        => client.SendAsync("api.invoke", new { accountId, action, @params = parameters, confirm }, cancellationToken: ct);

    public static Task<JsonElement> ValidateConfigAsync(IMangementClient client, CancellationToken ct = default)
        => client.SendAsync("config.validate", cancellationToken: ct);

    public static Task<JsonElement> ExportConfigAsync(IMangementClient client, CancellationToken ct = default)
        => client.SendAsync("config.export", cancellationToken: ct);
}

public sealed class ConnectionEdit : ObservableObject
{
    private string _id = string.Empty;
    private string _kind = "http";
    private string _target = string.Empty;
    private string _accountId = string.Empty;
    private string _accessToken = string.Empty;
    private bool _enabled = true;
    private string _status = string.Empty;
    private string _error = string.Empty;

    public string Id { get => _id; set => Set(ref _id, value); }
    public string Kind { get => _kind; set => Set(ref _kind, value); }
    public string Target { get => _target; set => Set(ref _target, value); }
    public string AccountId { get => _accountId; set => Set(ref _accountId, value); }
    public string AccessToken { get => _accessToken; set => Set(ref _accessToken, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Error { get => _error; set => Set(ref _error, value); }

    public static ConnectionEdit FromJson(JsonElement json)
    {
        var edit = new ConnectionEdit
        {
            Id = JsonLayer.String(json, "id", "connectionId"),
            Kind = JsonLayer.String(json, "kind", "type", "transport"),
            Target = JsonLayer.String(json, "target", "url", "address", "listen"),
            AccountId = JsonLayer.String(json, "accountId", "boundAccountId"),
            Enabled = JsonLayer.Bool(json, true, "enabled"),
            Status = JsonLayer.String(json, "status", "state"),
            Error = JsonLayer.String(json, "error", "lastError"),
        };
        if (string.IsNullOrEmpty(edit.Kind)) edit.Kind = "http";
        return edit;
    }
}
