using System.Text;
using System.Text.Json;
using QQBot.Core.Identity;
using QQBot.Host.Configuration;
using QQBot.Host.Logging;
using QQBot.Host.Supervision;

namespace QQBot.Host.Management;

/// <summary>Management projection. Unknown/unconfigured operations return errors instead of fabricated success.</summary>
public sealed class HostCommandHandler : IManagementCommandHandler
{
    private static readonly HashSet<string> Mutations = new(StringComparer.Ordinal)
    {
        "accounts.add", "accounts.remove", "accounts.login", "accounts.logout", "accounts.reconnect",
        "connections.save", "connections.start", "connections.stop", "api.invoke"
    };
    private readonly HostRuntime _runtime;
    public HostCommandHandler(HostRuntime runtime) => _runtime = runtime;
    public bool IsMutation(string method) => Mutations.Contains(method);

    public async Task<JsonElement> HandleAsync(string method, JsonElement p, CancellationToken ct)
    {
        switch (method)
        {
            case "host.snapshot": return JsonSerializer.SerializeToElement(_runtime.Snapshot());
            case "host.diagnostics": return JsonSerializer.SerializeToElement(_runtime.Diagnostics());
            case "accounts.list": return JsonSerializer.SerializeToElement(new { accounts = _runtime.AccountConfigurations().Select(a => new { id = a.Id, displayName = a.DisplayName, enabled = a.Enabled, autoReconnect = a.AutoReconnect }) });
            case "accounts.add": return await AddAccountAsync(p, ct);
            case "accounts.remove": return await RemoveAccountAsync(p, ct);
            case "accounts.login":
                var challenge = await _runtime.LoginAsync(RequiredString(p, "accountId"),
                    p.TryGetProperty("restoreSession", out var restore) && restore.ValueKind == JsonValueKind.True, ct);
                return JsonSerializer.SerializeToElement(new
                {
                    accountId = challenge.AccountId.Value,
                    stage = challenge.Stage.ToString(),
                    expiresAt = challenge.ExpiresAt,
                    message = challenge.Message,
                    qrCodePngBase64 = challenge.QrCodePng is null ? null : Convert.ToBase64String(challenge.QrCodePng)
                });
            case "accounts.logout":
                var logoutId = RequiredString(p, "accountId");
                await _runtime.LogoutAsync(logoutId, ct);
                return JsonSerializer.SerializeToElement(new { stopped = true, credentialsDeleted = true });
            case "accounts.reconnect":
                await _runtime.ReconnectAsync(RequiredString(p, "accountId"), ct);
                return JsonSerializer.SerializeToElement(new { accepted = true });
            case "connections.list": return JsonSerializer.SerializeToElement(new { connections = _runtime.ConnectionSnapshots() });
            case "connections.save": await _runtime.SaveConnectionAsync(p, ct); return JsonSerializer.SerializeToElement(new { saved = true });
            case "connections.start":
                await _runtime.StartConnectionAsync(RequiredString(p, "connectionId"), ct);
                return JsonSerializer.SerializeToElement(new { accepted = true });
            case "connections.stop":
                await _runtime.StopConnectionAsync(RequiredString(p, "connectionId"), ct);
                return JsonSerializer.SerializeToElement(new { stopped = true });
            case "logs.query":
                var logs = _runtime.Log.Query(GetString(p, "category") ?? GetString(p, "source"), GetString(p, "level"), GetDateTime(p, "since"),
                    p.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Number ? limit.GetInt32() : 200,
                    GetString(p, "accountId"), GetString(p, "search"));
                return JsonSerializer.SerializeToElement(new { entries = logs });
            case "config.validate":
                ConfigurationLoader.Validate(_runtime.Configuration);
                return JsonSerializer.SerializeToElement(new { valid = true, version = 1 });
            case "config.export": return _runtime.ExportConfiguration();
            case "api.invoke": return await InvokeApiAsync(p, ct);
            default: throw new InvalidOperationException($"Unknown management method '{method}'.");
        }
    }

    private async Task<JsonElement> AddAccountAsync(JsonElement p, CancellationToken ct)
    {
        var accountElement = p.TryGetProperty("account", out var nested) ? nested : p;
        var id = RequiredString(accountElement, "id");
        AccountId.Create(id);
        if (_runtime.AccountConfigurations().Any(x => x.Id == id)) throw new InvalidOperationException("Account already exists.");
        var account = new AccountConfiguration { Id = id, DisplayName = GetString(accountElement, "displayName") ?? id };
        if (accountElement.TryGetProperty("enabled", out var enabled))
        {
            if (enabled.ValueKind != JsonValueKind.True) throw new InvalidOperationException("account.enabled must be a boolean.");
            account.Enabled = enabled.GetBoolean();
        }
        try
        {
            if (accountElement.TryGetProperty("secret", out var secret) && secret.ValueKind == JsonValueKind.String)
                await _runtime.Credentials.SetAsync(id, "login-session", Encoding.UTF8.GetBytes(secret.GetString()!), ct);
            var credential = GetString(accountElement, "credential");
            if (!string.IsNullOrEmpty(credential)) await _runtime.Credentials.SetAsync(id, "login-session", Encoding.UTF8.GetBytes(credential), ct);
            await _runtime.AccountStore.UpsertAsync(new QQBot.Core.Models.AccountProfile(AccountId.Create(id), GetString(accountElement, "uin") ?? "", account.DisplayName), ct);
            _runtime.MutateConfiguration(() => _runtime.Configuration.Accounts.Add(account));
            _runtime.AddSupervisor(account);
        }
        catch
        {
            _runtime.MutateConfiguration(() => _runtime.Configuration.Accounts.RemoveAll(x => x.Id == id));
            await _runtime.AccountStore.DeleteAsync(AccountId.Create(id), CancellationToken.None);
            await _runtime.Credentials.DeleteAsync(id, "login-session", CancellationToken.None);
            throw;
        }
        return JsonSerializer.SerializeToElement(new { id, created = true });
    }

    private async Task<JsonElement> RemoveAccountAsync(JsonElement p, CancellationToken ct)
    {
        var id = RequiredString(p, "accountId");
        await _runtime.RemoveSupervisorAsync(id);
        _runtime.MutateConfiguration(() =>
        {
            _runtime.Configuration.Accounts.RemoveAll(x => x.Id == id);
            _runtime.Configuration.Connections.RemoveAll(x => x.AccountId == id);
        });
        await _runtime.AccountStore.DeleteAsync(AccountId.Create(id), ct);
        await _runtime.Credentials.DeleteAsync(id, "login-session", ct);
        await _runtime.Credentials.DeleteAsync(id, "qqbot.classic.tickets.v1", ct);
        return JsonSerializer.SerializeToElement(new { removed = true });
    }

    private async Task<JsonElement> InvokeApiAsync(JsonElement p, CancellationToken ct)
    {
        var action = RequiredString(p, "action");
        if ((DangerousActions.Contains(action) || action.StartsWith("send_", StringComparison.Ordinal) ||
            action.StartsWith("set_", StringComparison.Ordinal) || action.StartsWith("delete_", StringComparison.Ordinal)) && GetString(p, "confirm") != action)
            throw new InvalidOperationException("Dangerous action requires confirm exactly matching action.");
        if (_runtime.ApiInvoker is null) throw new InvalidOperationException("api.invoke is not configured; register a OneBot dispatcher with HostApplicationBuilder.UseApiInvoker.");
        return await _runtime.ApiInvoker(AccountId.Create(RequiredString(p, "accountId")), action, p.TryGetProperty("params", out var parameters) ? parameters : default, ct);
    }

    private static readonly HashSet<string> DangerousActions = new(StringComparer.Ordinal)
    {
        "send_group_msg", "send_private_msg", "delete_msg", "set_group_kick", "set_group_ban", "set_group_whole_ban", "leave_group"
    };
    private static string RequiredString(JsonElement p, string name) => p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
        ? value.GetString()! : throw new InvalidOperationException($"Missing string parameter '{name}'.");
    private static string? GetString(JsonElement p, string name) => p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static DateTimeOffset? GetDateTime(JsonElement p, string name) => p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), out var date) ? date : null;
}
