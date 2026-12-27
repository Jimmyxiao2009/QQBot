using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.Host.Configuration;

namespace QQBot.Cli;

/// <summary>Authenticated newline-delimited JSON IPC. Every frame is bounded before parsing.</summary>
public sealed class ManagementClient : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly int _maxFrameBytes;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _reader;
    private volatile ManagementException? _receiveError;
    private long _sequence;
    private bool _authenticated;

    public ManagementClient(Stream stream, int maxFrameBytes, TimeSpan timeout)
    {
        if (maxFrameBytes is < 1024 or > 16 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maxFrameBytes));
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _maxFrameBytes = maxFrameBytes;
        Timeout = timeout;
        // A MemoryStream or already-buffered socket can complete ReadAsync
        // synchronously. Start on the worker pool so callers can subscribe to
        // notifications before the first frame is processed.
        _reader = Task.Run(() => ReadLoopAsync(_lifetime.Token));
    }

    public TimeSpan Timeout { get; }
    public event Action<JsonElement>? Notification;
    public event Action<Exception>? Disconnected;

    public async Task AuthenticateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 512) throw new AuthenticationException("Management token file is empty or invalid.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.CancelAfter(Timeout);
        try
        {
            var result = await SendAsync("auth", new { token }, linked.Token).ConfigureAwait(false);
            if (!result.TryGetProperty("authenticated", out var authenticated) || authenticated.ValueKind != JsonValueKind.True)
                throw new AuthenticationException("Host did not confirm management authentication.");
            _authenticated = true;
        }
        catch (ManagementException ex) when (ex.Code is "authentication_failed" or "authentication_required" or "invalid_frame")
        {
            throw new AuthenticationException("Management authentication failed.");
        }
    }

    public Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken = default)
    {
        if (!_authenticated) throw new InvalidOperationException("Authenticate before sending a management request.");
        return SendAsync(method, parameters, cancellationToken);
    }

    private async Task<JsonElement> SendAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        if (method != "auth" && !_authenticated) throw new InvalidOperationException("Client is not authenticated.");
        var id = Interlocked.Increment(ref _sequence).ToString("x");
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        if (_receiveError is { } receiveError)
        {
            _pending.TryRemove(id, out _);
            throw receiveError;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(Timeout);
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters });
            if (payload.Length > _maxFrameBytes) throw new ManagementException("Management request exceeds the configured frame limit.");
            await WriteFrameAsync(payload, timeout.Token).ConfigureAwait(false);
            using var registration = timeout.Token.Register(() => completion.TrySetCanceled(timeout.Token));
            return await completion.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new ManagementException($"Timed out waiting for management method '{method}'.");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task WriteFrameAsync(byte[] payload, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var frame = new byte[payload.Length + 1];
            payload.CopyTo(frame, 0);
            frame[^1] = (byte)'\n';
            await _stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex) { throw new ManagementException($"Management connection failed: {ex.Message}"); }
        catch (SocketException ex) { throw new ManagementException($"Management connection failed: {ex.Message}"); }
        finally { _writeGate.Release(); }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var pending = new MemoryStream();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new ManagementException("Host closed the management connection.");
                pending.Write(buffer, 0, read);
                if (pending.Length > _maxFrameBytes) throw new ManagementException("Host frame exceeds the configured size limit.");
                while (true)
                {
                    var bytes = pending.GetBuffer();
                    var newline = Array.IndexOf(bytes, (byte)'\n', 0, (int)pending.Length);
                    if (newline < 0) break;
                    var frame = bytes.AsSpan(0, newline).ToArray();
                    var remaining = pending.Length - newline - 1;
                    Buffer.BlockCopy(bytes, newline + 1, bytes, 0, (int)remaining);
                    pending.SetLength(remaining);
                    pending.Position = remaining;
                    ProcessFrame(frame);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ManagementException error = ex is ManagementException managementError
                ? managementError
                : new ManagementException($"Management receive failed: {ex.Message}");
            _receiveError = error;
            foreach (var pendingRequest in _pending.Values) pendingRequest.TrySetException(error);
            _pending.Clear();
            Disconnected?.Invoke(error);
        }
    }

    private void ProcessFrame(byte[] frame)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(frame, new JsonDocumentOptions { MaxDepth = 32 });
            root = document.RootElement.Clone();
        }
        catch (JsonException ex) { throw new ManagementException($"Host sent invalid JSON: {ex.Message}"); }
        if (root.ValueKind != JsonValueKind.Object) throw new ManagementException("Host sent a non-object frame.");
        if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
        {
            if (root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object)
            {
                // Management v1 documents host.event envelopes; the current Host also
                // sends direct method notifications. Normalize both without losing type.
                var notificationMethod = method.GetString();
                var normalized = notificationMethod == "host.event" && parameters.TryGetProperty("method", out _)
                    ? parameters
                    : JsonSerializer.SerializeToElement(new { method = notificationMethod, @params = parameters });
                Notification?.Invoke(normalized);
            }
            return;
        }
        var id = root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
        if (id is null || !_pending.TryGetValue(id, out var completion)) return;
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True && root.TryGetProperty("result", out var result))
            completion.TrySetResult(result.Clone());
        else if (root.TryGetProperty("error", out var error))
        {
            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : "Unknown management error.";
            completion.TrySetException(new ManagementException(message ?? "Unknown management error.", code));
        }
        else completion.TrySetException(new ManagementException("Host sent a malformed response."));
    }

    public static string ReadToken(HostConfiguration configuration)
    {
        var path = configuration.Management.TokenFile;
        string token;
        try { token = File.ReadAllText(path).Trim(); }
        catch (IOException ex) { throw new AuthenticationException($"Cannot read management token file: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { throw new AuthenticationException($"Cannot access management token file: {ex.Message}"); }
        if (token.Length is < 32 or > 512) throw new AuthenticationException("Management token file has invalid contents.");
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var mode = File.GetUnixFileMode(path);
                if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                    throw new AuthenticationException("Management token file permissions must be owner read/write only.");
            }
            catch (IOException ex) { throw new AuthenticationException($"Cannot inspect management token permissions: {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { throw new AuthenticationException($"Cannot access management token permissions: {ex.Message}"); }
        }
        return token;
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        try { await _reader; } catch (OperationCanceledException) { }
        foreach (var request in _pending.Values) request.TrySetCanceled();
        _pending.Clear();
        await _stream.DisposeAsync();
        _writeGate.Dispose();
        _lifetime.Dispose();
    }
}
