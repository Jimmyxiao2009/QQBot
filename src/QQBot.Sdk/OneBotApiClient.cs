using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using QQBot.Sdk.Models;

namespace QQBot.Sdk;

/// <summary>A dependency-free OneBot 11 HTTP API client.</summary>
/// <remarks>
/// The injected <see cref="HttpClient"/> controls the default timeout. Caller cancellation is supported on every call.
/// The client does not dispose an injected HttpClient unless explicitly requested.
/// </remarks>
public sealed class OneBotApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseAddress;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly bool _disposeHttpClient;
    private bool _disposed;

    /// <summary>Creates a client using an existing HttpClient and the OneBot HTTP base address.</summary>
    /// <param name="httpClient">The HTTP transport. Its timeout is used for requests.</param>
    /// <param name="baseAddress">An absolute HTTP or HTTPS base address, for example <c>http://127.0.0.1:5700/</c>.</param>
    /// <param name="accessToken">The optional OneBot access token. An empty token disables authentication.</param>
    /// <param name="disposeHttpClient">Whether this client also disposes the injected HttpClient.</param>
    public OneBotApiClient(
        HttpClient httpClient,
        Uri baseAddress,
        string? accessToken = null,
        bool disposeHttpClient = false)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!baseAddress.IsAbsoluteUri || baseAddress.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("The base address must be an absolute HTTP or HTTPS URI.", nameof(baseAddress));
        }

        if (!string.IsNullOrEmpty(baseAddress.Query) || !string.IsNullOrEmpty(baseAddress.Fragment))
        {
            throw new ArgumentException("The base address cannot contain a query or fragment.", nameof(baseAddress));
        }

        if (!string.IsNullOrEmpty(accessToken))
        {
            ValidateToken(accessToken);
            _authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        _httpClient = httpClient;
        _baseAddress = new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + "/");
        _disposeHttpClient = disposeHttpClient;
    }

    /// <summary>Gets the normalized HTTP base address.</summary>
    public Uri BaseAddress => _baseAddress;

    /// <summary>
    /// Calls <c>GET /{action}</c> with top-level parameters encoded as URL query values.
    /// </summary>
    /// <param name="action">An OneBot action name containing ASCII letters, digits, or underscores.</param>
    /// <param name="parameters">An object or dictionary serializable to a JSON object, or null for no parameters.</param>
    /// <param name="echo">An optional echo value. HTTP echo support is implementation-defined, not required by OneBot 11.</param>
    /// <param name="cancellationToken">Cancels both request transmission and response reading.</param>
    /// <returns>The validated response, including an <c>async</c> response whose final result remains unknown.</returns>
    /// <exception cref="OneBotApiException">The action failed or the HTTP server rejected the request.</exception>
    /// <exception cref="OneBotProtocolException">A successful HTTP status contained an invalid OneBot response.</exception>
    public async Task<OneBotApiResponse> GetAsync(
        string action,
        object? parameters = null,
        JsonElement? echo = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        Uri uri = BuildUri(action, parameters, echo);
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        ApplyAuthorization(request);
        return await SendAsync(request, action, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls <c>POST /{action}</c> with parameters serialized directly as the JSON request body.
    /// </summary>
    /// <param name="action">An OneBot action name containing ASCII letters, digits, or underscores.</param>
    /// <param name="parameters">An object or dictionary serializable to a JSON object, or null for no parameters.</param>
    /// <param name="echo">An optional echo value. HTTP echo support is implementation-defined, not required by OneBot 11.</param>
    /// <param name="cancellationToken">Cancels both request transmission and response reading.</param>
    /// <returns>The validated response; <c>async</c> means accepted, not successful.</returns>
    /// <exception cref="OneBotApiException">The action failed or the HTTP server rejected the request.</exception>
    /// <exception cref="OneBotProtocolException">A successful HTTP status contained an invalid OneBot response.</exception>
    public async Task<OneBotApiResponse> PostAsync(
        string action,
        object? parameters = null,
        JsonElement? echo = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        Dictionary<string, JsonElement> body = SerializeParameters(parameters);
        JsonElement? normalizedEcho = NormalizeEcho(echo);
        if (normalizedEcho is { } echoValue)
        {
            body["echo"] = echoValue.Value.Clone();
        }

        string json = JsonSerializer.Serialize(body, OneBotJson.Options);
        using HttpRequestMessage request = new(HttpMethod.Post, BuildUri(action));
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        ApplyAuthorization(request);
        return await SendAsync(request, action, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Chooses GET or POST explicitly.</summary>
    /// <remarks>Use <see cref="GetAsync"/> or <see cref="PostAsync"/> when the method matters for parameter placement.</remarks>
    public Task<OneBotApiResponse> CallAsync(
        string action,
        HttpMethod method,
        object? parameters = null,
        JsonElement? echo = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (method == HttpMethod.Get)
        {
            return GetAsync(action, parameters, echo, cancellationToken);
        }

        if (method == HttpMethod.Post)
        {
            return PostAsync(action, parameters, echo, cancellationToken);
        }

        throw new ArgumentException("OneBot HTTP actions support only GET and POST.", nameof(method));
    }

    private async Task<OneBotApiResponse> SendAsync(
        HttpRequestMessage request,
        string action,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        OneBotApiResponse? oneBotResponse = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                oneBotResponse = OneBotApiResponse.Parse(document.RootElement);
            }
            catch (JsonException ex)
            {
                // A non-success HTTP status is allowed to have an empty or non-JSON body.
                if (response.IsSuccessStatusCode)
                {
                    throw new OneBotProtocolException("The HTTP 200 response is not valid JSON.", ex);
                }
            }
            catch (OneBotProtocolException)
            {
                // An inconsistent body is still reported as an HTTP rejection when the status is non-2xx.
                if (response.IsSuccessStatusCode)
                {
                    throw;
                }
            }
        }

        if (!response.IsSuccessStatusCode)
        {
            int? retCode = MapHttpStatus(response.StatusCode) ?? oneBotResponse?.RetCode;
            string? wording = oneBotResponse?.Wording ?? response.ReasonPhrase;
            throw new OneBotApiException(
                action,
                oneBotResponse,
                retCode,
                wording,
                response.StatusCode);
        }

        if (oneBotResponse is null)
        {
            throw new OneBotProtocolException("The HTTP 200 response did not contain an OneBot response.");
        }

        if (oneBotResponse.IsFailed)
        {
            throw new OneBotApiException(
                action,
                oneBotResponse,
                oneBotResponse.RetCode,
                oneBotResponse.Wording,
                response.StatusCode);
        }

        return oneBotResponse;
    }

    private Uri BuildUri(string action, object? parameters = null, JsonElement? echo = null)
    {
        ValidateAction(action);
        UriBuilder builder = new(_baseAddress)
        {
            Path = _baseAddress.AbsolutePath.TrimEnd('/') + "/" + action
        };

        List<KeyValuePair<string, string?>> query = [];
        foreach (KeyValuePair<string, JsonElement> parameter in SerializeParameters(parameters))
        {
            JsonElement value = parameter.Value;
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                throw new ArgumentException(
                    $"GET parameter '{parameter.Key}' cannot be null; omit it instead.",
                    nameof(parameters));
            }

            query.Add(new KeyValuePair<string, string?>(
                parameter.Key,
                value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()));
        }

        if (NormalizeEcho(echo) is { } echoValue)
        {
            query.Add(new KeyValuePair<string, string?>(
                "echo",
                echoValue.ValueKind == JsonValueKind.String ? echoValue.GetString() : echoValue.GetRawText()));
        }

        if (query.Count > 0)
        {
            builder.Query = string.Join("&", query.Select(pair =>
                Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value ?? string.Empty)));
        }

        return builder.Uri;
    }

    private static Dictionary<string, JsonElement> SerializeParameters(object? parameters)
    {
        if (parameters is null)
        {
            return [];
        }

        JsonElement json = JsonSerializer.SerializeToElement(parameters, parameters.GetType(), OneBotJson.Options);
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("OneBot API parameters must serialize to a JSON object.", nameof(parameters));
        }

        Dictionary<string, JsonElement> result = new(StringComparer.Ordinal);
        foreach (JsonProperty property in json.EnumerateObject())
        {
            result.Add(property.Name, property.Value.Clone());
        }

        return result;
    }

    private static JsonElement? NormalizeEcho(JsonElement? echo) =>
        echo is { } value && value.ValueKind is not (JsonValueKind.Undefined)
            ? value.Clone()
            : null;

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

    private static void ValidateToken(string token)
    {
        if (token.Any(char.IsControl) || token.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("The access token cannot contain whitespace or control characters.", nameof(token));
        }
    }

    private static int? MapHttpStatus(HttpStatusCode statusCode) => (int)statusCode switch
    {
        400 => 1400,
        401 => 1401,
        403 => 1403,
        404 => 1404,
        _ => null
    };

    private void ApplyAuthorization(HttpRequestMessage request)
    {
        if (_authorization is not null)
        {
            request.Headers.Authorization = _authorization;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary>Disposes the client and, only when requested, the injected HttpClient.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_disposeHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
