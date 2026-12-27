using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QQBot.Desktop.Infrastructure;
using QQBot.Desktop.Services;

namespace QQBot.Desktop.Ipc;

/// <summary>Loopback/Unix-socket framed JSON-lines management transport.</summary>
public sealed class ManagementIpcClient : IMangementClient
{
    public const int MaximumFrameBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 64,
    };
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        MaxDepth = 64,
    };

    private readonly string? _token;
    private readonly string? _tokenError;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _connectionCts;
    private Stream? _stream;
    private TcpClient? _tcpClient;
    private UnixDomainSocketEndPoint? _unixEndpoint;
    private Task _receiveLoop = Task.CompletedTask;
    private int _nextId;
    private int _disposed;

    public ManagementConnectionState ConnectionState { get; private set; }
    public Uri? Endpoint { get; }
    public event EventHandler<ManagementConnectionEventArgs>? ConnectionStateChanged;
    public event EventHandler<ManagementNotificationEventArgs>? NotificationReceived;

    public ManagementIpcClient(ConnectionOptions options)
    {
        Endpoint = options.Endpoint;
        try { _token = ReadToken(options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _token = null;
            _tokenError = ex.Message;
        }
        _unixEndpoint = options.UnixSocket is null ? null : new UnixDomainSocketEndPoint(options.UnixSocket);
        Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 300));
    }

    public TimeSpan Timeout { get; }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0 || _lifetime.IsCancellationRequested, this);
        if (ConnectionState is ManagementConnectionState.Connected or ManagementConnectionState.Connecting)
            return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        _connectionCts?.Cancel();
        if (_stream is not null) await ResetTransportAsync().ConfigureAwait(false);
        var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _connectionCts = connectionCts;
        timeout.CancelAfter(Timeout);
        SetState(ManagementConnectionState.Connecting);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(_token))
                throw new InvalidOperationException(_tokenError is null
                    ? Localization.Get("ErrorTokenRequired")
                    : Localization.Get("ErrorTokenRequired") + " " + _tokenError);

            Stream stream;
            if (_unixEndpoint is not null)
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(_unixEndpoint, timeout.Token).ConfigureAwait(false);
                stream = new NetworkStream(socket, ownsSocket: true);
            }
            else
            {
                if (Endpoint is null || !Endpoint.IsLoopback)
                    throw new InvalidOperationException(Localization.Get("ErrorLoopbackOnly"));
                var tcp = new TcpClient();
                _tcpClient = tcp;
                await tcp.ConnectAsync(Endpoint.Host, Endpoint.Port, timeout.Token).ConfigureAwait(false);
                stream = tcp.GetStream();
            }

            _stream = stream;
            await WriteFrameAsync(new ManagementRequest("auth", "auth", new { token = _token }), timeout.Token)
                .ConfigureAwait(false);
            var auth = await SendCoreAsync("auth", null, timeout.Token).ConfigureAwait(false);
            if (auth.ValueKind == JsonValueKind.False)
                throw new ManagementRpcException("auth", "auth_failed", Localization.Get("ErrorAuthentication"));

            SetState(ManagementConnectionState.Connected);
            _receiveLoop = ReceiveLoopAsync(connectionCts.Token);
        }
        catch (Exception ex)
        {
            connectionCts.Cancel();
            await ResetTransportAsync().ConfigureAwait(false);
            SetState(ManagementConnectionState.Faulted, ex.Message);
            throw;
        }
    }

    public async Task<JsonElement> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        if (ConnectionState != ManagementConnectionState.Connected)
            throw new InvalidOperationException(Localization.Get("ErrorNotConnected"));
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(Timeout);
        try
        {
            return await SendCoreAsync(method, parameters, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            FailPending(ex);
            SetState(ManagementConnectionState.Faulted, Localization.Get("ErrorDisconnected", ex.Message));
            throw;
        }
        finally
        {
            timeout.Dispose();
        }
    }

    private async Task<JsonElement> SendCoreAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        if (method == "auth" && ConnectionState == ManagementConnectionState.Connecting)
        {
            var authResponse = await ReadFrameAsync(_stream!, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(authResponse, DocumentOptions);
            var root = document.RootElement;
            if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                throw new ManagementRpcException("auth", GetErrorCode(root), GetErrorMessage(root));
            return root.TryGetProperty("result", out var authResult) ? authResult.Clone() : default;
        }

        var id = Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
        var pending = new PendingRequest { Method = method };
        if (!_pending.TryAdd(id, pending))
            throw new InvalidOperationException("Duplicate IPC request identifier.");
        try
        {
            await WriteFrameAsync(new ManagementRequest(id, method, parameters), cancellationToken).ConfigureAwait(false);
            return await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(Localization.Get("ErrorTimeout", method));
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var stream = _stream;
        try
        {
            if (stream is null) return;
            var reader = new FrameReader(stream);
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await reader.ReadFrameAsync(cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(frame, DocumentOptions);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new JsonException("IPC frame must be a JSON object.");
                if (root.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String)
                {
                    var method = methodElement.GetString() ?? string.Empty;
                    var payload = root.TryGetProperty("params", out var value) ? value.Clone() : default;
                    NotificationReceived?.Invoke(this, new ManagementNotificationEventArgs(method, payload));
                    continue;
                }
                if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
                    continue;
                var id = idElement.GetString();
                if (id is not null && _pending.TryGetValue(id, out var pending))
                {
                    if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                        pending.Completion.TrySetException(new ManagementRpcException(
                            pending.Method, GetErrorCode(root), GetErrorMessage(root)));
                    else
                    {
                        var result = root.TryGetProperty("result", out var resultElement) ? resultElement.Clone() : default;
                        pending.Completion.TrySetResult(result);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or SocketException or JsonException or ObjectDisposedException or DecoderFallbackException)
        {
            if (!_lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                FailPending(ex);
                SetState(ManagementConnectionState.Faulted, Localization.Get("ErrorDisconnected", ex.Message));
            }
        }
    }

    private async Task WriteFrameAsync(ManagementRequest request, CancellationToken cancellationToken)
    {
        if (_stream is null)
            throw new IOException(Localization.Get("ErrorNotConnected"));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
        if (bytes.Length + 1 > MaximumFrameBytes)
            throw new InvalidDataException(Localization.Get("ErrorFrameTooLarge"));
        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var count = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException(Localization.Get("ErrorDisconnected", "EOF"));
            if (one[0] == (byte)'\n')
            {
                if (buffer.Length == 0)
                    throw new JsonException("Empty IPC frame.");
                return buffer.ToArray();
            }
            if (buffer.Length >= MaximumFrameBytes)
                throw new InvalidDataException(Localization.Get("ErrorFrameTooLarge"));
            buffer.WriteByte(one[0]);
        }
    }

    private static string GetErrorCode(JsonElement root)
        => root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
           error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
            ? code.GetString() ?? "error" : "error";

    /// <summary>Buffered frame decoder: one network read can contain many log/event frames.</summary>
    private sealed class FrameReader(Stream stream)
    {
        private readonly byte[] _chunk = new byte[16 * 1024];
        private readonly MemoryStream _frame = new();
        private byte[]? _remaining;
        private int _offset;

        public async Task<byte[]> ReadFrameAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                if (_remaining is null || _offset >= _remaining.Length)
                {
                    var read = await stream.ReadAsync(_chunk, cancellationToken).ConfigureAwait(false);
                    if (read == 0) throw new EndOfStreamException(Localization.Get("ErrorDisconnected", "EOF"));
                    _remaining = _chunk;
                    _offset = 0;
                    // The next iteration must stop at the number of bytes actually read.
                    _available = read;
                }
                var available = _available;
                while (_offset < available)
                {
                    var value = _remaining[_offset++];
                    if (value == (byte)'\n')
                    {
                        if (_frame.Length == 0) throw new JsonException("Empty IPC frame.");
                        var result = _frame.ToArray();
                        _frame.SetLength(0);
                        return result;
                    }
                    if (_frame.Length >= MaximumFrameBytes)
                        throw new InvalidDataException(Localization.Get("ErrorFrameTooLarge"));
                    _frame.WriteByte(value);
                }
                _remaining = null;
                _offset = 0;
                _available = 0;
            }
        }

        private int _available;
    }

    private static string GetErrorMessage(JsonElement root)
        => root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
           error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString() ?? "Unknown error" : "Unknown error";

    private void SetState(ManagementConnectionState state, string? message = null)
    {
        ConnectionState = state;
        ConnectionStateChanged?.Invoke(this, new ManagementConnectionEventArgs(state, message));
    }

    private void FailPending(Exception ex)
    {
        foreach (var pending in _pending.Values)
            pending.Completion.TrySetException(ex);
        _pending.Clear();
    }

    private async Task ResetTransportAsync()
    {
        if (_stream is not null)
            await _stream.DisposeAsync().ConfigureAwait(false);
        _stream = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        _connectionCts?.Cancel();
        FailPending(new IOException(Localization.Get("ErrorNotConnected")));
        await ResetTransportAsync().ConfigureAwait(false);
        SetState(ManagementConnectionState.Disconnected);
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await DisconnectAsync().ConfigureAwait(false);
        try { await _receiveLoop.ConfigureAwait(false); }
        catch (IOException) { /* Expected when closing an authenticated socket. */ }
        _lifetime.Dispose();
        _connectionCts?.Dispose();
        _writeGate.Dispose();
    }

    private static string? ReadToken(ConnectionOptions options)
    {
        if (!string.IsNullOrEmpty(options.Token)) return options.Token;
        if (string.IsNullOrWhiteSpace(options.TokenFile)) return null;
        return File.ReadAllText(options.TokenFile).Trim();
    }

    public sealed class ConnectionOptions
    {
        public string Host { get; init; } = "127.0.0.1";
        public int Port { get; init; } = 19520;
        public string? UnixSocket { get; init; }
        public string? Token { get; init; }
        public string? TokenFile { get; init; }
        public int TimeoutSeconds { get; init; } = 30;

        public Uri? Endpoint => UnixSocket is null ? new UriBuilder("tcp", string.IsNullOrWhiteSpace(Host) ? "127.0.0.1" : Host, Port).Uri : null;

        public static ConnectionOptions FromArguments(string[] args, DesktopSettings settings)
        {
            var options = new ConnectionOptions
            {
                Host = settings.Host,
                Port = settings.Port,
                UnixSocket = settings.UnixSocket,
                TimeoutSeconds = settings.RequestTimeoutSeconds,
            };
            for (var i = 0; i < args.Length; i++)
            {
                string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing command-line value.");
                switch (args[i])
                {
                    case "--host": options = Copy(options, host: Value()); break;
                    case "--port": options = Copy(options, port: int.Parse(Value(), CultureInfo.InvariantCulture)); break;
                    case "--unix-socket": options = Copy(options, unixSocket: Value()); break;
                    case "--token-file": options = Copy(options, tokenFile: Value()); break;
                    case "--timeout": options = Copy(options, timeout: int.Parse(Value(), CultureInfo.InvariantCulture)); break;
                }
            }
            if (Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_TOKEN") is { Length: > 0 } token)
                options = Copy(options, token: token);
            if (Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_HOST") is { Length: > 0 } host)
                options = Copy(options, host: host);
            if (int.TryParse(Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_PORT"), out var port))
                options = Copy(options, port: port);
            if (Environment.GetEnvironmentVariable("QQBOT_MANAGEMENT_SOCKET") is { Length: > 0 } socket)
                options = Copy(options, unixSocket: socket);
            return options;
        }

        private static ConnectionOptions Copy(ConnectionOptions source, string? host = null, int? port = null,
            string? unixSocket = null, string? tokenFile = null, int? timeout = null, string? token = null)
            => new()
            {
                Host = host ?? source.Host,
                Port = port ?? source.Port,
                UnixSocket = unixSocket ?? source.UnixSocket,
                TokenFile = tokenFile ?? source.TokenFile,
                Token = token ?? source.Token,
                TimeoutSeconds = timeout ?? source.TimeoutSeconds,
            };
    }

    private sealed class PendingRequest
    {
        public string Method { get; init; } = string.Empty;
        public TaskCompletionSource<JsonElement> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
