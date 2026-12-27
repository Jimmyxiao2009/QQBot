using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.WebUtilities;
using QQBot.OneBot;

namespace QQBot.Transport;

/// <summary>One HTTP origin serving both HTTP API and forward WebSocket, with optional event source.</summary>
public sealed class OneBotHttpServer : IAsyncDisposable
{
    private readonly HttpListenerConfiguration _configuration;
    private readonly IOneBotApiHandler _handler;
    private readonly IOneBotEventSource? _events;
    private readonly WebSocketListenerConfiguration? _webSocketConfiguration;
    private readonly AccessTokenAuthentication _authentication;
    private readonly OneBotEventHub? _eventHub;
    private WebApplication? _app;
    private int _clientCount;

    public OneBotHttpServer(HttpListenerConfiguration configuration, IOneBotApiHandler handler,
        IOneBotEventSource? events = null, WebSocketListenerConfiguration? webSocketConfiguration = null)
    {
        configuration.Validate();
        _configuration = configuration;
        _handler = handler;
        _events = events;
        _webSocketConfiguration = webSocketConfiguration;
        _authentication = new AccessTokenAuthentication(configuration.AccessToken);
        _eventHub = events is null ? null : new OneBotEventHub(events);
    }

    public Uri BoundEndpoint => _configuration.Endpoint;
    public string BaseAddress => BoundEndpoint.GetLeftPart(UriPartial.Authority);

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            var uri = _configuration.Endpoint;
            if (!IPAddress.TryParse(uri.Host, out var address) && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Configure an IP address or localhost, not an arbitrary hostname.");
            options.Listen(address ?? IPAddress.Loopback, uri.Port);
            options.Limits.MaxRequestBodySize = _configuration.MaxRequestBytes;
        });
        var app = builder.Build();
        if (_events is not null) app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.Use(async (context, next) =>
        {
            if (!RequestOriginGuard.IsAllowed(context, _configuration.Endpoint))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var supplied = AccessTokenAuthentication.Extract(context);
            if (!_authentication.IsAuthorized(supplied))
            {
                context.Response.StatusCode = _authentication.HasToken && supplied is null
                    ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                var code = supplied is null ? 1401 : 1403;
                await context.Response.WriteAsync($"{{\"status\":\"failed\",\"retcode\":{code},\"data\":null}}", cancellationToken: context.RequestAborted);
                return;
            }
            await next(context);
        });
        app.MapGet("/{action}", HandleGetAsync);
        app.MapPost("/{action}", HandlePostAsync);
        app.MapMethods("/{**path}", new[] { "PUT", "DELETE", "PATCH" }, context =>
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return Task.CompletedTask;
        });
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        _app = app;
    }

    private async Task HandleGetAsync(HttpContext context)
    {
        if (_eventHub is not null && context.WebSockets.IsWebSocketRequest)
        {
            while (true)
            {
                var count = Volatile.Read(ref _clientCount);
                if (count >= (_webSocketConfiguration?.MaxClients ?? 128))
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }
                if (Interlocked.CompareExchange(ref _clientCount, count + 1, count) == count) break;
            }
            WebSocket? socket = null;
            ChannelEventSource? subscription = null;
            try
            {
                socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
                subscription = new ChannelEventSource(_eventHub.Subscribe());
                var path = context.Request.Path.Value?.TrimEnd('/');
                await new ForwardWebSocketSession(socket, _webSocketConfiguration ?? new WebSocketListenerConfiguration(), _handler, subscription,
                    allowEvents: !string.Equals(path, "/api", StringComparison.OrdinalIgnoreCase),
                    allowApi: !string.Equals(path, "/event", StringComparison.OrdinalIgnoreCase))
                    .RunAsync(context.RequestAborted).ConfigureAwait(false);
            }
            finally
            {
                socket?.Dispose();
                if (subscription is not null) _eventHub.Unsubscribe(subscription.Events);
                Interlocked.Decrement(ref _clientCount);
            }
            return;
        }

        var action = context.Request.RouteValues["action"]?.ToString();
        if (string.IsNullOrWhiteSpace(action))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var parameters = BuildParameters(context.Request.Query, null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        cts.CancelAfter(_configuration.RequestTimeout);
        var response = await _handler.HandleAsync(new OneBotRequest { Action = action, Params = parameters, CancellationToken = cts.Token }, cts.Token).ConfigureAwait(false);
        await WriteAsync(context, response, context.RequestAborted).ConfigureAwait(false);
    }

    private async Task HandlePostAsync(HttpContext context)
    {
        if (!MediaTypeIsJson(context.Request.ContentType) && !context.Request.HasFormContentType)
        {
            context.Response.StatusCode = StatusCodes.Status406NotAcceptable;
            await WriteAsync(context, OneBotResponse.Fail(1400, "Content-Type must be application/json or application/x-www-form-urlencoded."), context.RequestAborted).ConfigureAwait(false);
            return;
        }
        OneBotRequest request;
        JsonElement echo = default;
        try
        {
            var action = context.Request.RouteValues["action"]?.ToString();
            if (string.IsNullOrWhiteSpace(action)) throw new JsonException("API action is required in the path.");
            JsonElement parameters;
            if (MediaTypeIsJson(context.Request.ContentType))
            {
                using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Parameters must be a JSON object.");
                parameters = document.RootElement.Clone();
            }
            else parameters = BuildParameters(context.Request.Query, await ReadFormAsync(context));
            request = new OneBotRequest { Action = action, Params = parameters, Echo = echo, CancellationToken = context.RequestAborted };
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            context.Response.StatusCode = ex is InvalidDataException ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status400BadRequest;
            await WriteAsync(context, OneBotResponse.Fail(1400, ex.Message), context.RequestAborted).ConfigureAwait(false);
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        cts.CancelAfter(_configuration.RequestTimeout);
        var response = await _handler.HandleAsync(request, cts.Token).ConfigureAwait(false);
        await WriteAsync(context, response, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task<IFormCollection> ReadFormAsync(HttpContext context)
    {
        if (context.Request.HasFormContentType)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await context.Request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + count > 1024 * 1024) throw new InvalidDataException("Form body exceeds 1 MiB.");
                buffer.Write(chunk, 0, count);
            }
            var parsed = QueryHelpers.ParseQuery(Encoding.UTF8.GetString(buffer.ToArray()));
            foreach (var item in parsed)
                if (item.Value.Count != 1) throw new JsonException($"Form parameter '{item.Key}' must occur exactly once.");
            return new FormCollection(parsed);
        }
        return new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>());
    }

    private static JsonElement BuildParameters(IQueryCollection query, IFormCollection? form)
    {
        var dictionary = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in query.Where(x => x.Key != "access_token"))
            dictionary[item.Key] = JsonSerializer.SerializeToElement(ParseQueryValue(item.Value.ToString()));
        if (form is not null)
            foreach (var item in form.Where(x => x.Key != "access_token"))
                dictionary[item.Key] = JsonSerializer.SerializeToElement(ParseQueryValue(item.Value.ToString()));
        return JsonSerializer.SerializeToElement(dictionary);
    }

    private static object ParseQueryValue(string value)
    {
        if (bool.TryParse(value, out var boolean)) return boolean;
        if (long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var integer)) return integer;
        if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)) return number;
        if (value.StartsWith('[') || value.StartsWith('{'))
        {
            try { using var doc = JsonDocument.Parse(value); return doc.RootElement.Clone(); }
            catch (JsonException) { return value; }
        }
        return value;
    }

    private static bool MediaTypeIsJson(string? value) => value is not null &&
        (value.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) || value.Contains("+json", StringComparison.OrdinalIgnoreCase));

    private static async Task WriteAsync(HttpContext context, OneBotResponse response, CancellationToken cancellationToken)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.Body.WriteAsync(OneBotWire.Serialize(response), cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is not null)
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
        }
        if (_eventHub is not null) await _eventHub.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
