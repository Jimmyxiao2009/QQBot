using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using QQBot.Host.Configuration;
using QQBot.Host.Metrics;

namespace QQBot.Host.Management;

/// <summary>Loopback TCP or Unix domain socket newline-delimited JSON IPC with mandatory first-frame auth.</summary>
public sealed class LocalManagementServer : IAsyncDisposable
{
    private readonly ManagementConfiguration _configuration;
    private readonly IManagementCommandHandler _handler;
    private readonly ManagementTokenProvider _tokens;
    private readonly HostMetrics _metrics;
    private readonly SemaphoreSlim _mutations = new(1, 1);
    private readonly SemaphoreSlim _clients;
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private readonly ConcurrentDictionary<Socket, ClientSession> _clientsBySocket = new();
    private TcpListener? _tcp;
    private Socket? _unix;
    private string? _socketPath;
    private CancellationTokenSource? _stopping;
    private Task? _acceptLoop;

    public LocalManagementServer(ManagementConfiguration configuration, IManagementCommandHandler handler, ManagementTokenProvider tokens, HostMetrics metrics)
    {
        _configuration = configuration;
        _handler = handler;
        _tokens = tokens;
        _metrics = metrics;
        _clients = new SemaphoreSlim(configuration.MaxClients, configuration.MaxClients);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (!ManagementEndpoint.TryParseLocalManagement(_configuration.Listen, out var endpoint, out var error))
            throw new ConfigurationException(error);
        if (_stopping is not null) throw new InvalidOperationException("Management server is already started.");
        _stopping = new CancellationTokenSource();
        var token = _stopping.Token;
        if (endpoint!.Scheme is "pipe" or "unix")
        {
            if (!OperatingSystem.IsWindows() && !Path.IsPathRooted(Environment.GetEnvironmentVariable("TMPDIR") ?? "/tmp"))
                throw new InvalidOperationException("Invalid TMPDIR for management socket.");
            var path = endpoint.Scheme == "unix" ? Uri.UnescapeDataString(endpoint.AbsolutePath) : Path.Combine(Path.GetTempPath(), endpoint.Host + ".sock");
            _socketPath = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!OperatingSystem.IsWindows() && File.Exists(path))
            {
                var mode = File.GetUnixFileMode(path);
                if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                    throw new InvalidOperationException("Existing management socket has unsafe permissions; remove it manually.");
                File.Delete(path);
            }
            _unix = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _unix.Bind(new UnixDomainSocketEndPoint(path));
            _unix.Listen(Math.Min(_configuration.MaxClients, 64));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        else
        {
            _tcp = new TcpListener(IPAddress.Parse(endpoint.Host), endpoint.Port);
            _tcp.Start(Math.Min(_configuration.MaxClients, 64));
        }
        _acceptLoop = AcceptLoopAsync(token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var stopping = _stopping;
        if (stopping is null) return;
        _stopping = null;
        stopping.Cancel();
        _tcp?.Stop();
        _unix?.Dispose();
        if (_acceptLoop is not null) await _acceptLoop;
        await Task.WhenAll(_connections.Keys.ToArray());
        if (!OperatingSystem.IsWindows() && _socketPath is not null && File.Exists(_socketPath))
        {
            var mode = File.GetUnixFileMode(_socketPath);
            if ((mode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) == 0) File.Delete(_socketPath);
        }
        _socketPath = null;
        stopping.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Socket socket;
                if (_tcp is not null) socket = await _tcp.AcceptSocketAsync(ct);
                else socket = await _unix!.AcceptAsync(ct);
                if (!await _clients.WaitAsync(0, ct)) { socket.Dispose(); continue; }
                var task = HandleClientAsync(socket, ct);
                _connections.TryAdd(task, 0);
                _ = task.ContinueWith(t => { _connections.TryRemove(t, out _); _clients.Release(); },
                    TaskContinuationOptions.ExecuteSynchronously);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (SocketException ex) when (ct.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private async Task HandleClientAsync(Socket socket, CancellationToken serverToken)
    {
        using (socket)
        {
            if (socket.RemoteEndPoint is IPEndPoint remote && !IPAddress.IsLoopback(remote.Address))
            { socket.Dispose(); return; }
            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            idle.CancelAfter(TimeSpan.FromSeconds(_configuration.IdleTimeoutSeconds));
            var ct = idle.Token;
            var authenticated = false;
            var session = new ClientSession(socket, serverToken);
            _clientsBySocket[socket] = session;
            var buffer = new byte[4096];
            var pending = new MemoryStream();
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var read = await socket.ReceiveAsync(buffer, SocketFlags.None, ct);
                    if (read == 0) break;
                    idle.CancelAfter(TimeSpan.FromSeconds(_configuration.IdleTimeoutSeconds));
                    pending.Write(buffer, 0, read);
                    while (true)
                    {
                        var bytes = pending.GetBuffer();
                        var newline = Array.IndexOf(bytes, (byte)'\n', 0, (int)pending.Length);
                        if (newline < 0) break;
                        var frame = bytes.AsSpan(0, newline).ToArray();
                        var consumed = newline + 1;
                        var remaining = pending.Length - consumed;
                        Buffer.BlockCopy(bytes, consumed, bytes, 0, (int)remaining);
                        pending.SetLength(remaining); pending.Position = remaining;
                        if (frame.Length > _configuration.MaxFrameBytes) throw new InvalidDataException("Frame exceeds maximum size.");
                        var (response, nowAuthenticated) = await ProcessFrameAsync(frame, authenticated, ct);
                        var closeAfterResponse = !authenticated && response.TryGetValue("ok", out var ok) && ok is false;
                        authenticated = nowAuthenticated;
                        session.Authenticated = authenticated;
                        var serialized = JsonSerializer.SerializeToUtf8Bytes(response);
                        if (serialized.Length > _configuration.MaxFrameBytes) serialized = JsonSerializer.SerializeToUtf8Bytes(new { id = (string?)null, ok = false, error = new { code = "response_too_large", message = "Response exceeds frame limit." } });
                        await session.SendAsync(serialized, ct);
                        if (closeAfterResponse) return;
                    }
                    if (pending.Length > _configuration.MaxFrameBytes) throw new InvalidDataException("Incomplete frame exceeds maximum size.");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or SocketException or JsonException or InvalidDataException or InvalidOperationException)
            {
                try
                {
                    var error = JsonSerializer.SerializeToUtf8Bytes(new { id = (string?)null, ok = false, error = new { code = "invalid_frame", message = ex.Message } });
                    await session.SendAsync(error, CancellationToken.None);
                }
                catch (SocketException) { }
            }
            finally
            {
                _clientsBySocket.TryRemove(socket, out _);
                await session.StopAsync();
            }
        }
    }

    private async Task<(Dictionary<string, object?> Response, bool Authenticated)> ProcessFrameAsync(byte[] frame, bool authenticated, CancellationToken ct)
    {
        _metrics.ManagementRequest();
        JsonElement request;
        using var document = JsonDocument.Parse(frame);
        request = document.RootElement;
        if (request.ValueKind != JsonValueKind.Object) return (Error(null, "invalid_request", "Request must be a JSON object."), authenticated);
        var id = request.TryGetProperty("id", out var idElement) ? idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : idElement.ToString() : null;
        if (!request.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
            return (Error(id, "invalid_request", "Request method must be a string."), authenticated);
        var method = methodElement.GetString()!;
        if (!request.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object)
            return (Error(id, "invalid_params", "Request params must be an object."), authenticated);
        if (!authenticated)
        {
            if (method != "auth") return (Error(id, "authentication_required", "First frame must authenticate."), false);
            var token = parameters.TryGetProperty("token", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
            if (!_tokens.Matches(token)) { _metrics.ManagementAuthFailure(); return (Error(id, "authentication_failed", "Authentication failed."), false); }
            return (Result(id, new { authenticated = true, protocolVersion = 1 }), true);
        }
        if (method == "auth") return (Result(id, new { authenticated = true }), authenticated);
        if (_handler.IsMutation(method))
        {
            await _mutations.WaitAsync(ct);
            try { return (Result(id, await _handler.HandleAsync(method, parameters, ct)), authenticated); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return (Error(id, "command_failed", ex.Message), authenticated); }
            finally { _mutations.Release(); }
        }
        try { return (Result(id, await _handler.HandleAsync(method, parameters, ct)), authenticated); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return (Error(id, "command_failed", ex.Message), authenticated); }
    }

    private static Dictionary<string, object?> Result(string? id, object result) => new() { ["id"] = id, ["ok"] = true, ["result"] = result };
    private static Dictionary<string, object?> Error(string? id, string code, string message) => new() { ["id"] = id, ["ok"] = false, ["error"] = new { code, message } };

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _mutations.Dispose(); _clients.Dispose();
    }

    public Task PublishNotificationAsync(string method, object parameters)
    {
        var frame = JsonSerializer.SerializeToUtf8Bytes(new { method, @params = parameters });
        if (frame.Length > _configuration.MaxFrameBytes) return Task.CompletedTask;
        foreach (var session in _clientsBySocket.Values)
        {
            if (session.Authenticated && !session.TryPost(frame)) session.Disconnect();
        }
        return Task.CompletedTask;
    }

    private sealed class ClientSession
    {
        private readonly Socket _socket;
        private readonly CancellationToken _serverToken;
        private readonly Channel<byte[]> _outbound = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        private readonly Task _writer;
        public ClientSession(Socket socket, CancellationToken serverToken)
        {
            _socket = socket;
            _serverToken = serverToken;
            _writer = Task.Run(WriteLoopAsync);
        }
        public volatile bool Authenticated;
        public async Task SendAsync(byte[] frame, CancellationToken ct)
        {
            await _outbound.Writer.WriteAsync(frame, ct);
        }
        public bool TryPost(byte[] frame) => _outbound.Writer.TryWrite(frame);
        public void Disconnect() => _socket.Dispose();
        public async Task StopAsync()
        {
            _outbound.Writer.TryComplete();
            try { await _writer; } catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        }
        private async Task WriteLoopAsync()
        {
            try
            {
                await foreach (var frame in _outbound.Reader.ReadAllAsync())
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_serverToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var segment = Frame(frame);
                    while (segment.Count > 0)
                    {
                        var sent = await _socket.SendAsync(segment, SocketFlags.None, timeout.Token);
                        if (sent <= 0) throw new IOException("Management socket closed during send.");
                        segment = new ArraySegment<byte>(segment.Array!, segment.Offset + sent, segment.Count - sent);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                _socket.Dispose();
            }
        }
    }

    private static ArraySegment<byte> Frame(byte[] json)
    {
        var frame = new byte[json.Length + 1];
        json.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';
        return new ArraySegment<byte>(frame);
    }
}
