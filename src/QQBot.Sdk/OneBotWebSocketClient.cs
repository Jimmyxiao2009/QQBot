using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using QQBot.Sdk.Models;

namespace QQBot.Sdk;

/// <summary>
/// An OneBot 11 WebSocket client supporting forward and reverse connections, API correlation,
/// event delivery, exponential reconnection with jitter, and serialized concurrent sends.
/// </summary>
/// <remarks>
/// One instance represents one connection. For non-universal reverse communication, create one API client and
/// one Event client. Call <see cref="StartAsync"/> once; reconnection then runs until <see cref="StopAsync"/>.
/// </remarks>
public sealed class OneBotWebSocketClient : IAsyncDisposable
{
    private readonly OneBotWebSocketOptions _options;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<OneBotApiResponse>> _pending = new();
    private CancellationTokenSource? _stopCts;
    private Task? _runTask;
    private ClientWebSocket? _socket;
    private int _disposed;

    /// <summary>Creates a WebSocket client from validated options.</summary>
    public OneBotWebSocketClient(OneBotWebSocketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        _options = options;
    }

    /// <summary>Creates a forward Universal client with default timeouts and reconnection behavior.</summary>
    public OneBotWebSocketClient(Uri uri, string? accessToken = null)
        : this(new OneBotWebSocketOptions { Uri = uri, AccessToken = accessToken })
    {
    }

    /// <summary>Gets whether the current connection is open.</summary>
    public bool IsConnected => Volatile.Read(ref _socket)?.State == WebSocketState.Open;

    /// <summary>Raised after every successful connection, including reconnections.</summary>
    public event EventHandler<OneBotConnectedEventArgs>? Connected;

    /// <summary>Raised for each validated event received on an Event or Universal connection.</summary>
    public event EventHandler<OneBotEventEventArgs>? EventReceived;

    /// <summary>
    /// Establishes the initial connection. A failure is reported to the caller; later failures are retried
    /// in the background according to the configured backoff.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool notifyConnected = false;
        ClientWebSocket? startedSocket = null;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_runTask is { IsCompleted: false })
            {
                return;
            }

            _stopCts?.Dispose();
            CancellationTokenSource stopCts = new();
            _stopCts = stopCts;
            ClientWebSocket? socket = null;
            try
            {
                using CancellationTokenSource connectionCts =
                    CancellationTokenSource.CreateLinkedTokenSource(stopCts.Token, cancellationToken);
                socket = await ConnectAsync(connectionCts.Token).ConfigureAwait(false);
                startedSocket = socket;
                Volatile.Write(ref _socket, socket);
                _runTask = RunAsync(socket, stopCts.Token);
                notifyConnected = true;
            }
            catch
            {
                socket?.Dispose();
                Volatile.Write(ref _socket, null);
                stopCts.Cancel();
                stopCts.Dispose();
                _stopCts = null;
                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (notifyConnected
            && ReferenceEquals(Volatile.Read(ref _socket), startedSocket)
            && startedSocket?.State == WebSocketState.Open)
        {
            RaiseConnected(1);
        }
    }

    /// <summary>
    /// Sends an action and waits for the response with the same echo. The caller may supply any JSON echo;
    /// otherwise a unique string echo is generated. A concurrent duplicate echo is rejected.
    /// </summary>
    /// <exception cref="OneBotApiException">The peer reported a failed action.</exception>
    /// <exception cref="OneBotWebSocketException">The connection closed or the action could not be sent.</exception>
    /// <exception cref="OperationCanceledException">The call was canceled or its API timeout elapsed.</exception>
    public async Task<OneBotApiResponse> CallAsync(
        string action,
        object? parameters = null,
        JsonElement? echo = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_options.Role == OneBotWebSocketRole.Event)
        {
            throw new InvalidOperationException("API calls require an API or Universal WebSocket role.");
        }

        ValidateAction(action);
        JsonElement correlation = echo is { } supplied && supplied.ValueKind is not JsonValueKind.Undefined
            ? supplied.Clone()
            : JsonSerializer.SerializeToElement(Guid.NewGuid().ToString("N"), OneBotJson.Options);
        string correlationKey = GetEchoKey(correlation);

        var completion = new TaskCompletionSource<OneBotApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(correlationKey, completion))
        {
            throw new InvalidOperationException("Another API call is already using the supplied echo value.");
        }

        try
        {
            ClientWebSocket? socket = Volatile.Read(ref _socket);
            if (socket is null || socket.State != WebSocketState.Open)
            {
                throw new OneBotWebSocketException("The OneBot WebSocket is not connected.");
            }

            byte[] payload = SerializeAction(action, parameters, correlation);
            await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                socket = Volatile.Read(ref _socket);
                if (socket is null || socket.State != WebSocketState.Open)
                {
                    throw new OneBotWebSocketException("The OneBot WebSocket closed before the action was sent.");
                }

                await socket.SendAsync(
                        new ArraySegment<byte>(payload),
                        WebSocketMessageType.Text,
                        endOfMessage: true,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                throw new OneBotWebSocketException("The OneBot action could not be sent.", ex);
            }
            finally
            {
                _sendGate.Release();
            }

            OneBotApiResponse response;
            try
            {
                response = await completion.Task
                    .WaitAsync(_options.ApiTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    $"The OneBot API call '{action}' timed out after {_options.ApiTimeout}.", ex);
            }

            if (response.IsFailed)
            {
                throw new OneBotApiException(
                    action,
                    response,
                    response.RetCode,
                    response.Wording,
                    null);
            }

            return response;
        }
        finally
        {
            _pending.TryRemove(correlationKey, out _);
        }
    }

    /// <summary>Stops reconnection, fails pending calls, closes the socket, and waits for the receive loop.</summary>
    public async Task StopAsync()
    {
        // Cancel before waiting for the lifecycle gate so StopAsync can also interrupt an initial connection.
        try
        {
            Volatile.Read(ref _stopCts)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Another concurrent StopAsync already completed cleanup.
        }

        Task? runTask;
        CancellationTokenSource? stopCts;
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            stopCts = _stopCts;
            _stopCts = null;
            runTask = _runTask;
            _runTask = null;
            stopCts?.Cancel();
            Volatile.Read(ref _socket)?.Abort();
            if (runTask is not null)
            {
                await runTask.ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        stopCts?.Dispose();
    }

    /// <summary>Releases the connection and background receive loop.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    private async Task<ClientWebSocket> ConnectAsync(CancellationToken cancellationToken)
    {
        ClientWebSocket socket = new();
        socket.Options.KeepAliveInterval = _options.KeepAliveInterval;
        if (!string.IsNullOrEmpty(_options.AccessToken))
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + _options.AccessToken);
        }

        if (_options.Mode == OneBotWebSocketMode.Reverse)
        {
            socket.Options.SetRequestHeader("X-Self-ID", _options.SelfId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            socket.Options.SetRequestHeader("X-Client-Role", _options.Role switch
            {
                OneBotWebSocketRole.Api => "API",
                OneBotWebSocketRole.Event => "Event",
                _ => "Universal"
            });
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ConnectTimeout);
        try
        {
            await socket.ConnectAsync(_options.Uri, timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task RunAsync(ClientWebSocket initialSocket, CancellationToken cancellationToken)
    {
        ClientWebSocket socket = initialSocket;
        int consecutiveFailures = 0;
        int connectionAttempt = 1;
        while (!cancellationToken.IsCancellationRequested)
        {
            DateTimeOffset connectedAt = DateTimeOffset.UtcNow;
            try
            {
                await ReceiveLoopAsync(socket, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                ReportError(new OneBotWebSocketException("The OneBot WebSocket connection ended with an error.", ex));
            }
            finally
            {
                if (ReferenceEquals(Volatile.Read(ref _socket), socket))
                {
                    Volatile.Write(ref _socket, null);
                }

                FailAllPending(new OneBotWebSocketException("The OneBot WebSocket connection closed."));
                socket.Dispose();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (DateTimeOffset.UtcNow - connectedAt >= _options.StableConnectionResetDelay)
            {
                consecutiveFailures = 0;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                if (!_options.ReconnectEnabled)
                {
                    return;
                }

                TimeSpan delay = GetReconnectDelay(consecutiveFailures);
                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    socket = await ConnectAsync(cancellationToken).ConfigureAwait(false);
                    Volatile.Write(ref _socket, socket);
                    connectionAttempt++;
                    RaiseConnected(connectionAttempt);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    consecutiveFailures++;
                    ReportError(ex);
                }
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[4096];
        using MemoryStream message = new();
        while (!cancellationToken.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException ex)
            {
                throw new OneBotWebSocketException("Receiving an OneBot WebSocket message failed.", ex);
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new OneBotWebSocketException("OneBot WebSocket messages must be UTF-8 JSON text frames.");
            }

            if (message.Length + result.Count > _options.MaxReceiveMessageSize)
            {
                throw new OneBotWebSocketException(
                    $"An OneBot WebSocket message exceeded {_options.MaxReceiveMessageSize} bytes.");
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            byte[] payload = message.ToArray();
            message.SetLength(0);
            try
            {
                HandleMessage(payload);
            }
            catch (Exception ex) when (ex is JsonException or OneBotProtocolException)
            {
                ReportError(ex);
            }
        }
    }

    private void HandleMessage(byte[] payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new OneBotProtocolException("An OneBot WebSocket message must be a JSON object.");
        }

        if (root.TryGetProperty("status", out _) || root.TryGetProperty("retcode", out _))
        {
            OneBotApiResponse response = OneBotApiResponse.Parse(root);
            if (!response.Echo.HasValue || response.Echo.Value.ValueKind == JsonValueKind.Undefined)
            {
                throw new OneBotProtocolException("An OneBot API response is missing its request echo.");
            }

            string key = GetEchoKey(response.Echo.Value);
            if (!_pending.TryRemove(key, out TaskCompletionSource<OneBotApiResponse>? completion))
            {
                ReportError(new OneBotProtocolException("An OneBot API response had no matching pending request."));
                return;
            }

            completion.TrySetResult(response);
            return;
        }

        if (_options.Role == OneBotWebSocketRole.Api)
        {
            throw new OneBotProtocolException("An API-only connection unexpectedly received an event.");
        }

        OneBotEvent parsed = OneBotEventParser.Parse(root);
        try
        {
            EventReceived?.Invoke(this, new OneBotEventEventArgs(parsed));
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private static byte[] SerializeAction(string action, object? parameters, JsonElement echo)
    {
        using MemoryStream stream = new();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("action", action);
            if (parameters is not null)
            {
                JsonElement json = JsonSerializer.SerializeToElement(parameters, parameters.GetType(), OneBotJson.Options);
                if (json.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("OneBot API parameters must serialize to a JSON object.", nameof(parameters));
                }

                writer.WritePropertyName("params");
                json.WriteTo(writer);
            }

            writer.WritePropertyName("echo");
            echo.WriteTo(writer);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static string GetEchoKey(JsonElement echo)
    {
        using MemoryStream stream = new();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonicalEcho(writer, echo);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonicalEcho(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                JsonProperty[] properties = value.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .ToArray();
                foreach (JsonProperty property in properties)
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalEcho(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in value.EnumerateArray())
                {
                    WriteCanonicalEcho(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                WriteCanonicalNumber(writer, value);
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static void WriteCanonicalNumber(Utf8JsonWriter writer, JsonElement value)
    {
        string raw = value.GetRawText();
        int lowerExponent = raw.IndexOf('e');
        int upperExponent = raw.IndexOf('E');
        int exponentSeparator = lowerExponent < 0 ? upperExponent : lowerExponent;
        string mantissa = exponentSeparator < 0 ? raw : raw[..exponentSeparator];
        string exponentText = exponentSeparator < 0 ? "0" : raw[(exponentSeparator + 1)..];
        if (!BigInteger.TryParse(exponentText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger exponent))
        {
            // JsonElement only exposes validated JSON numbers, so this is defensive.
            writer.WriteRawValue(raw, skipInputValidation: true);
            return;
        }

        string sign = mantissa.StartsWith('-') ? "-" : string.Empty;
        if (sign.Length > 0)
        {
            mantissa = mantissa[1..];
        }

        int decimalPoint = mantissa.IndexOf('.');
        int fractionLength = decimalPoint < 0 ? 0 : mantissa.Length - decimalPoint - 1;
        string digits = decimalPoint < 0 ? mantissa : mantissa.Remove(decimalPoint, 1);
        int firstSignificant = 0;
        while (firstSignificant < digits.Length && digits[firstSignificant] == '0')
        {
            firstSignificant++;
        }

        if (firstSignificant == digits.Length)
        {
            writer.WriteRawValue("0", skipInputValidation: true);
            return;
        }

        digits = digits[firstSignificant..];
        BigInteger decimalExponent = exponent - fractionLength;
        int end = digits.Length;
        while (end > 0 && digits[end - 1] == '0')
        {
            end--;
            decimalExponent++;
        }

        string canonical = sign + digits[..end] + "e" + decimalExponent.ToString(CultureInfo.InvariantCulture);
        writer.WriteRawValue(canonical, skipInputValidation: true);
    }

    private TimeSpan GetReconnectDelay(int failures)
    {
        double exponentialMilliseconds = _options.InitialReconnectDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures, 16));
        double cappedMilliseconds = Math.Min(exponentialMilliseconds, _options.MaxReconnectDelay.TotalMilliseconds);
        double jitteredMilliseconds = cappedMilliseconds * (0.8 + Random.Shared.NextDouble() * 0.4);
        return TimeSpan.FromMilliseconds(Math.Min(jitteredMilliseconds, _options.MaxReconnectDelay.TotalMilliseconds));
    }

    private void RaiseConnected(int attempt)
    {
        try
        {
            Connected?.Invoke(this, new OneBotConnectedEventArgs(_options.Uri, _options.Mode, attempt));
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void FailAllPending(Exception exception)
    {
        foreach (TaskCompletionSource<OneBotApiResponse> completion in _pending.Values)
        {
            completion.TrySetException(exception);
        }
    }

    private void ReportError(Exception exception)
    {
        try
        {
            _options.ErrorObserver?.Invoke(exception);
        }
        catch (Exception)
        {
            // Error observers cannot be allowed to terminate the receive/reconnect loop.
        }
    }

    private static void ValidateAction(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (!action.All(character =>
                character is >= 'a' and <= 'z'
                    or >= 'A' and <= 'Z'
                    or >= '0' and <= '9'
                    or '_'))
        {
            throw new ArgumentException("An OneBot action cannot contain path, query, or fragment characters.", nameof(action));
        }
    }

    private static void Validate(OneBotWebSocketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.Uri);
        if (!options.Uri.IsAbsoluteUri || options.Uri.Scheme is not ("ws" or "wss"))
        {
            throw new ArgumentException("The WebSocket URI must be absolute and use ws or wss.", nameof(options));
        }

        if (!string.IsNullOrEmpty(options.Uri.Query) || !string.IsNullOrEmpty(options.Uri.Fragment))
        {
            throw new ArgumentException("The WebSocket URI cannot contain a query or fragment.", nameof(options));
        }

        if (!string.IsNullOrEmpty(options.AccessToken)
            && (options.AccessToken.Any(char.IsControl) || options.AccessToken.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("The access token cannot contain whitespace or control characters.", nameof(options));
        }

        if (options.Mode == OneBotWebSocketMode.Reverse && options.SelfId is not > 0)
        {
            throw new ArgumentException("Reverse WebSocket connections require a positive SelfId.", nameof(options));
        }

        if (!Enum.IsDefined(options.Mode) || !Enum.IsDefined(options.Role))
        {
            throw new ArgumentException("The WebSocket mode and role must be defined values.", nameof(options));
        }

        if (options.ConnectTimeout <= TimeSpan.Zero || options.ConnectTimeout == Timeout.InfiniteTimeSpan
            || options.ApiTimeout <= TimeSpan.Zero || options.ApiTimeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("Connection and API timeouts must be positive finite values.", nameof(options));
        }

        if (options.KeepAliveInterval < TimeSpan.Zero || options.KeepAliveInterval == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("KeepAliveInterval must be a non-negative finite value.", nameof(options));
        }

        if (options.MaxReceiveMessageSize <= 0)
        {
            throw new ArgumentException("MaxReceiveMessageSize must be positive.", nameof(options));
        }

        if (options.InitialReconnectDelay <= TimeSpan.Zero || options.MaxReconnectDelay < options.InitialReconnectDelay
            || options.StableConnectionResetDelay <= TimeSpan.Zero)
        {
            throw new ArgumentException("Reconnect delays must be positive and the maximum cannot be below the initial delay.", nameof(options));
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
