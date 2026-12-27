using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using QQBot.Native;
using QQBot.Host;
using QQBot.Host.Configuration;

namespace QQBot.Cli;

public static class ManagementCommands
{
    public static async Task<int> ExecuteAsync(CliInvocation invocation, CliOutput output, CancellationToken cancellationToken)
    {
        var context = CliHostContext.Load(invocation);
        var endpoint = ManagementEndpoint.Parse(context.Configuration.Management.Listen);
        CliComposition? composition = null;
        HostRuntime? ownedRuntime = null;
        Stream stream;
        try
        {
            try { stream = await ManagementEndpoint.ConnectAsync(endpoint, cancellationToken); }
            catch (Exception ex) when (invocation.Command == CliCommand.AccountsLogin && ex is SocketException or FileNotFoundException or DirectoryNotFoundException)
            {
                // Login is the sole allowed self-start path. Connecting first guarantees
                // that an existing Host is reused and no second listener is created.
                composition = CliComposition.Create(context.Builder);
                ownedRuntime = context.Builder.Build();
                try { await ownedRuntime.StartAsync(cancellationToken); }
                catch (Exception startupException) when (startupException is InvalidOperationException or NativeUnavailableException or DllNotFoundException or BadImageFormatException)
                {
                    throw new UnavailableException($"The temporary Host could not initialize QQ protocol/native services: {startupException.Message}");
                }
                stream = await ManagementEndpoint.ConnectAsync(endpoint, cancellationToken);
            }
            catch (SocketException ex) { throw new UnavailableException($"No QQBot Host is listening at {endpoint.Listen}. Start it with 'qqbot run'. ({ex.Message})"); }
            catch (FileNotFoundException) { throw new UnavailableException($"No QQBot Host is listening at {endpoint.Listen}. Start it with 'qqbot run'."); }
            catch (DirectoryNotFoundException) { throw new UnavailableException($"No QQBot Host is listening at {endpoint.Listen}. Start it with 'qqbot run'."); }

            await using var client = new ManagementClient(stream, context.Configuration.Management.MaxFrameBytes, invocation.Timeout);
            var notifications = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(1024)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            client.Notification += item => notifications.Writer.TryWrite(item);
            await client.AuthenticateAsync(ManagementClient.ReadToken(context.Configuration), cancellationToken);

            return invocation.Command switch
            {
                CliCommand.Status => await QueryAsync(client, "host.snapshot", new { }, output, cancellationToken),
                CliCommand.AccountsList => await QueryAsync(client, "accounts.list", new { }, output, cancellationToken),
                CliCommand.AccountsLogout => await QueryAsync(client, "accounts.logout", new { accountId = invocation.AccountId }, output, cancellationToken),
                CliCommand.ConnectionsList => await QueryAsync(client, "connections.list", new { }, output, cancellationToken),
                CliCommand.ConnectionsStart => await QueryAsync(client, "connections.start", new { connectionId = invocation.ConnectionId }, output, cancellationToken),
                CliCommand.ConnectionsStop => await QueryAsync(client, "connections.stop", new { connectionId = invocation.ConnectionId }, output, cancellationToken),
                CliCommand.Logs => await LogsAsync(client, invocation, notifications.Reader, output, cancellationToken),
                CliCommand.AccountsLogin => await LoginAsync(client, context, invocation, notifications.Reader, output, cancellationToken),
                _ => throw new UsageException("This command does not use management IPC.")
            };
        }
        finally
        {
            if (ownedRuntime is not null)
            {
                if (composition is not null)
                {
                    try { await composition.StopAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
                    catch (TimeoutException) { output.Error("drain_timeout", "Background queue drain timed out; remaining work was cancelled."); }
                }
                await ownedRuntime.DisposeAsync();
            }
            composition?.Dispose();
        }
    }

    private static async Task<int> QueryAsync(ManagementClient client, string method, object parameters, CliOutput output, CancellationToken cancellationToken)
    {
        output.Result(await client.RequestAsync(method, parameters, cancellationToken));
        return ExitCodes.Success;
    }

    private static async Task<int> LogsAsync(ManagementClient client, CliInvocation invocation, ChannelReader<JsonElement> notifications, CliOutput output, CancellationToken cancellationToken)
    {
        var query = new { category = invocation.Category, source = invocation.Category, level = invocation.Level, since = invocation.Since, limit = invocation.Limit };
        var result = await client.RequestAsync("logs.query", query, cancellationToken);
        var entries = result.ValueKind == JsonValueKind.Array ? result
            : result.ValueKind == JsonValueKind.Object && result.TryGetProperty("entries", out var wrapped) ? wrapped : default;
        if (entries.ValueKind == JsonValueKind.Array)
            foreach (var entry in entries.EnumerateArray()) WriteLog(entry, output);
        if (!invocation.Follow) return ExitCodes.Success;
        output.Log(new HostRuntimeLog(DateTimeOffset.UtcNow, "info", "cli", "Following Host log notifications; press Ctrl+C to stop."));
        try
        {
            await foreach (var item in notifications.ReadAllAsync(cancellationToken))
            {
                if (GetString(item, "method") != "log") continue;
                if (item.TryGetProperty("params", out var parameters)) WriteLog(parameters, output);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        return ExitCodes.Success;
    }

    private static void WriteLog(JsonElement entry, CliOutput output)
    {
        output.Log(new HostRuntimeLog(
            GetDate(entry, "TimestampUtc", "timestampUtc") ?? DateTimeOffset.UtcNow,
            GetString(entry, "Level", "level") ?? "info",
            GetString(entry, "Category", "category") ?? "host",
            GetString(entry, "Message", "message") ?? string.Empty));
    }

    private static async Task<int> LoginAsync(ManagementClient client, CliHostContext context, CliInvocation invocation,
        ChannelReader<JsonElement> notifications, CliOutput output, CancellationToken cancellationToken)
    {
        var accountId = invocation.AccountId!;
        var result = await client.RequestAsync("accounts.login", new { accountId }, cancellationToken);
        var challenge = ReadChallenge(result, context.DataDirectory, accountId);
        output.Result(new
        {
            ok = true,
            accountId,
            stage = challenge.Stage,
            expiresAt = challenge.ExpiresAt,
            qrCodePath = challenge.Path,
            message = challenge.Message,
            waiting = invocation.WaitForLogin
        });
        if (!invocation.WaitForLogin) return ExitCodes.Success;
        if (challenge.Stage == "Online")
        {
            output.Result(new { ok = true, accountId, stage = "Online", status = "online" });
            return ExitCodes.Success;
        }
        if (challenge.Stage is "Expired" or "Failed")
        {
            output.Error("login_" + challenge.Stage.ToLowerInvariant(), challenge.Message ?? $"Login {challenge.Stage.ToLowerInvariant()}.");
            return ExitCodes.Failure;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(invocation.Timeout);
        try
        {
            await foreach (var item in notifications.ReadAllAsync(timeout.Token))
            {
                var method = GetString(item, "method");
                if (method is not ("account.state" or "account.login-challenge")) continue;
                if (!item.TryGetProperty("params", out var parameters)) continue;
                if (GetString(parameters, "accountId") != accountId) continue;
                if (method == "account.login-challenge")
                {
                    var stage = GetString(parameters, "stage") ?? "Unknown";
                    if (stage == "Online")
                    {
                        output.Result(new { ok = true, accountId, stage = "Online", status = "online" });
                        return ExitCodes.Success;
                    }
                    if (stage is "Expired" or "Failed")
                    {
                        output.Error("login_" + stage.ToLowerInvariant(), GetString(parameters, "message") ?? $"Login {stage.ToLowerInvariant()}.");
                        return ExitCodes.Failure;
                    }
                    var qr = GetString(parameters, "qrCodePngBase64");
                    if (qr is not null) WriteUpdatedQr(context.DataDirectory, accountId, qr, output);
                }
                else
                {
                    var state = GetString(parameters, "state") ?? "Unknown";
                    if (state == "Online")
                    {
                        output.Result(new { ok = true, accountId, stage = "Online", status = "online" });
                        return ExitCodes.Success;
                    }
                    if (state == "SessionExpired" || GetString(parameters, "error") is not null)
                    {
                        output.Error("login_error", GetString(parameters, "error") ?? "QQ session expired; login again.");
                        return ExitCodes.Failure;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            output.Error("login_timeout", "Timed out waiting for QQ login. Run 'qqbot accounts login --account " + accountId + "' to retry; the previous challenge may still be active.");
            return ExitCodes.Cancelled;
        }
        return ExitCodes.Cancelled;
    }

    private static ChallengeProjection ReadChallenge(JsonElement result, string dataDirectory, string accountId)
    {
        var stage = GetString(result, "stage") ?? "Unknown";
        var path = GetString(result, "qrCodePngBase64") is { } qr
            ? WriteQr(dataDirectory, accountId, qr) : null;
        return new ChallengeProjection(stage, GetDate(result, "expiresAt"), path, GetString(result, "message"));
    }

    private static void WriteUpdatedQr(string dataDirectory, string accountId, string qr, CliOutput output)
    {
        try { output.Result(new { ok = true, accountId, qrCodePath = WriteQr(dataDirectory, accountId, qr) }); }
        catch (UnavailableException ex) { output.Error("qr_unavailable", ex.Message); }
    }

    private static string WriteQr(string dataDirectory, string accountId, string base64)
    {
        byte[] png;
        try { png = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new UnavailableException("Host returned invalid base64 QR data."); }
        try { return SecureQrFileStore.Write(dataDirectory, accountId, png); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnavailableException($"Could not write the private QR file: {ex.Message}");
        }
    }

    private static string? GetString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
                return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return null;
    }

    private static DateTimeOffset? GetDate(JsonElement element, params string[] names)
    {
        var value = GetString(element, names);
        return DateTimeOffset.TryParse(value, out var date) ? date : null;
    }

    private sealed record ChallengeProjection(string Stage, DateTimeOffset? ExpiresAt, string? Path, string? Message);
}
