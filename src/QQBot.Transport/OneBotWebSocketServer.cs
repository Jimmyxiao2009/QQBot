using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace QQBot.Transport;

public sealed class OneBotWebSocketServer : IAsyncDisposable
{
    private readonly WebSocketListenerConfiguration _configuration;
    private readonly IOneBotApiHandler _handler;
    private readonly IOneBotEventSource _events;
    private readonly AccessTokenAuthentication _authentication;
    private readonly ITransportStateSink _stateSink;
    private readonly OneBotEventHub _eventHub;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _clientSync = new();
    private WebApplication? _app;
    private int _clientCount;

    public OneBotWebSocketServer(WebSocketListenerConfiguration configuration, IOneBotApiHandler handler,
        IOneBotEventSource events, ITransportStateSink? stateSink = null)
    {
        configuration.Validate();
        _configuration = configuration;
        _handler = handler;
        _events = events;
        _authentication = new AccessTokenAuthentication(configuration.AccessToken);
        _stateSink = stateSink ?? NullTransportStateSink.Instance;
        _eventHub = new OneBotEventHub(events);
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
                throw new InvalidOperationException("Configure an IP address or localhost.");
            options.Listen(address ?? IPAddress.Loopback, uri.Port);
        });
        var app = builder.Build();
        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            if (!RequestOriginGuard.IsAllowed(context, _configuration.Endpoint))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
        app.MapGet("/{**path}", AcceptAsync);
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        _app = app;
    }

    private async Task AcceptAsync(HttpContext context)
    {
        var supplied = AccessTokenAuthentication.Extract(context);
        if (!_authentication.IsAuthorized(supplied))
        {
            context.Response.StatusCode = _authentication.HasToken && supplied is null
                ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            return;
        }
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!TryAddClient())
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        var id = Guid.NewGuid().ToString("N");
        WebSocket socket;
        try { socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false); }
        catch { ReleaseClient(); throw; }
        _stateSink.Publish(new TransportStateChanged(id, "forward-ws", true, null, DateTimeOffset.UtcNow));
        try
        {
            var subscription = new ChannelEventSource(_eventHub.Subscribe());
            try { await new ForwardWebSocketSession(socket, _configuration, _handler, subscription).RunAsync(context.RequestAborted).ConfigureAwait(false); }
            finally { _eventHub.Unsubscribe(subscription.Events); }
        }
        finally
        {
            socket.Dispose();
            ReleaseClient();
            _stateSink.Publish(new TransportStateChanged(id, "forward-ws", false, null, DateTimeOffset.UtcNow));
        }
    }

    private bool TryAddClient()
    {
        lock (_clientSync)
        {
            if (_clientCount >= _configuration.MaxClients) return false;
            _clientCount++;
            return true;
        }
    }

    private void ReleaseClient()
    {
        lock (_clientSync) _clientCount = Math.Max(0, _clientCount - 1);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        var app = Interlocked.Exchange(ref _app, null);
        if (app is not null)
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
        }
        await _eventHub.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
