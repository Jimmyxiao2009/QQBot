using System.Net;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace QQBot.Transport;

public sealed class HttpPostEventEndpoint : IAsyncDisposable
{
    private readonly HttpPostConfiguration _configuration;
    private readonly IOneBotEventSource _events;
    private readonly IOneBotQuickOperationHandler? _quickOperations;
    private readonly ITransportStateSink _stateSink;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _run;

    public HttpPostEventEndpoint(HttpPostConfiguration configuration, IOneBotEventSource events,
        IOneBotQuickOperationHandler? quickOperations = null, ITransportStateSink? stateSink = null, HttpClient? httpClient = null)
    {
        configuration.Validate();
        _configuration = configuration;
        _events = events;
        _quickOperations = quickOperations;
        _stateSink = stateSink ?? NullTransportStateSink.Instance;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = configuration.Timeout };
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _run = RunAsync(_lifetime.Token);
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in _events.Events.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                for (var attempt = 0; attempt <= _configuration.MaxRetries; attempt++)
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Post, _configuration.Url);
                        var payload = JsonSerializer.SerializeToUtf8Bytes(item, OneBotWire.Json);
                        request.Content = new ByteArrayContent(payload);
                        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                        if (!string.IsNullOrEmpty(_configuration.Secret)) request.Headers.Add("X-Signature", Sign(payload));
                        request.Headers.Add("X-Self-ID", item.TryGetProperty("self_id", out var id) ? id.ToString() : string.Empty);
                        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode && _quickOperations is not null)
                        {
                            try
                            {
                                if (response.Content.Headers.ContentLength > 1024 * 1024) throw new InvalidDataException("Quick-operation response exceeds 1 MiB.");
                                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                                if (body.Length > 1024 * 1024) throw new InvalidDataException("Quick-operation response exceeds 1 MiB.");
                                if (!string.IsNullOrWhiteSpace(body))
                                {
                                    using var document = JsonDocument.Parse(body);
                                    await _quickOperations.HandleAsync(item, document.RootElement.Clone(), cancellationToken).ConfigureAwait(false);
                                }
                            }
                            catch (Exception ex) when (ex is JsonException or InvalidDataException or QQBot.OneBot.OneBotOperationException or InvalidOperationException)
                            {
                                _stateSink.Publish(new TransportStateChanged(_configuration.Id, "http-post-quick-operation", false, ex.Message, DateTimeOffset.UtcNow));
                            }
                        }
                        _stateSink.Publish(new TransportStateChanged(_configuration.Id, "http-post", response.IsSuccessStatusCode, response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}", DateTimeOffset.UtcNow));
                        if (!response.IsSuccessStatusCode && (int)response.StatusCode is 429 or >= 500 && attempt < _configuration.MaxRetries)
                        {
                            await Task.Delay(RetryDelay(attempt), cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        break;
                    }
                    catch (HttpRequestException ex) when ((int?)ex.StatusCode is 429 or >= 500)
                    {
                        if (attempt == _configuration.MaxRetries)
                        {
                            _stateSink.Publish(new TransportStateChanged(_configuration.Id, "http-post", false, ex.Message, DateTimeOffset.UtcNow));
                            break;
                        }
                        await Task.Delay(RetryDelay(attempt), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    {
                        if (attempt == _configuration.MaxRetries)
                        {
                            _stateSink.Publish(new TransportStateChanged(_configuration.Id, "http-post", false, ex.Message, DateTimeOffset.UtcNow));
                            break;
                        }
                        try { await Task.Delay(RetryDelay(attempt), cancellationToken).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private string Sign(byte[] payload)
    {
        if (string.IsNullOrEmpty(_configuration.Secret)) return string.Empty;
        return "sha1=" + Convert.ToHexString(HMACSHA1.HashData(Encoding.UTF8.GetBytes(_configuration.Secret), payload)).ToLowerInvariant();
    }

    private TimeSpan RetryDelay(int attempt)
    {
        var milliseconds = Math.Min(_configuration.MaxDelay.TotalMilliseconds,
            _configuration.InitialDelay.TotalMilliseconds * Math.Pow(_configuration.Multiplier, attempt));
        var jitter = milliseconds * _configuration.Jitter;
        return TimeSpan.FromMilliseconds(Math.Max(0, milliseconds + Random.Shared.NextDouble() * jitter * 2 - jitter));
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_run is not null) await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (_ownsHttp) _http.Dispose();
        _lifetime.Dispose();
    }
}
