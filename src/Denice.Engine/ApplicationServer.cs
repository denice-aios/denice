// Copyright (c) Denice.ai. All rights reserved.

using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Denice.Abstractions.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Denice.Engine;

/// <summary>
/// Serves DENICE's bundled interface from a loopback-only HTTP endpoint, the screen's page at / and its bundled files at
/// /screen/{name}; one supervised attempt. Every attempt also serves
/// the session's attached WebSocket endpoints at /platform/{name}, looked up at request time, and each one's token at
/// /platform/{name}/token for same-origin reads by the application page (no CORS headers, so no other origin can read it).
/// An endpoint that allows the application page accepts the attempt's own origin, the page it serves, beside its listed ones.
/// </summary>
internal sealed class ApplicationServer : IRunningApplication
{
    private readonly WebApplication _application;
    private readonly HttpClient _probe;
    private readonly TimeProvider _clock;

    private ApplicationServer(WebApplication application, TimeProvider clock)
    {
        _application = application;
        _clock = clock;
        Address = new Uri(application.Urls.Single(), UriKind.Absolute);
        _probe = new HttpClient { BaseAddress = Address, Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <inheritdoc />
    public Uri Address { get; }

    /// <inheritdoc />
    public CancellationToken Stopping => _application.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    /// <inheritdoc />
    public async Task<bool> ProbeAsync(TimeSpan timeout, CancellationToken cancellation)
    {
        using var deadline = new CancellationTokenSource(timeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellation);
        try
        {
            using HttpResponseMessage response = await _probe.GetAsync(new Uri("/health", UriKind.Relative), linked.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                && string.Equals(await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false), "ready", StringComparison.Ordinal);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            // A disposed attempt is not ready.
            return false;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _probe.Dispose();
        try
        {
            await _application.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await _application.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Starts the application server on an available loopback port.</summary>
    /// <param name="clock">The clock that bounds health probes and closing handshakes.</param>
    /// <param name="endpoints">The session's attached WebSocket endpoints.</param>
    /// <param name="cancellation">Cancels the start.</param>
    /// <returns>The running server, which the supervisor disposes.</returns>
    internal static async Task<IRunningApplication> StartServerAsync(TimeProvider clock, ApplicationEndpoints endpoints, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(ApplicationServer).Assembly.FullName,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        WebApplication application = builder.Build();
        application.MapGet("/", () => Results.Content(ApplicationPage.Html, "text/html; charset=utf-8"));
        application.MapGet(ApplicationPage.ScreenPath + "{**name}", (string name) => ScreenAssets.TryFind(name, out string text, out string contentType) ? Results.Content(text, contentType) : Results.NotFound());
        application.MapGet("/health", () => Results.Text("ready"));
        application.UseWebSockets();
        CancellationToken stopping = application.Lifetime.ApplicationStopping;

        // Map, not MapGet: an HTTP/2 WebSocket request uses CONNECT.
        application.Map("/platform/{name}", context => ServeEndpointAsync(context, endpoints, OwnOrigin(application), clock, stopping));
        application.MapGet("/platform/{name}/token", (string name) => endpoints.TryFind(name, out IApplicationEndpoint? endpoint, out _) ? Results.Text(endpoint.Token) : Results.NotFound());
        try
        {
            await application.StartAsync(cancellation).ConfigureAwait(false);
            return new ApplicationServer(application, clock);
        }
        catch
        {
            await application.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Hands one WebSocket request to the endpoint attached under its name. Nothing is upgraded unless the request is a
    /// WebSocket request whose Origin is one the endpoint allows and whose token query value is the endpoint's token. The
    /// accepted connection runs until the endpoint finishes with it, the endpoint is detached, the request is aborted or
    /// the attempt stops; the last three abort it at once.
    /// </summary>
    private static async Task ServeEndpointAsync(HttpContext context, ApplicationEndpoints endpoints, string ownOrigin, TimeProvider clock, CancellationToken stopping)
    {
        string name = context.Request.RouteValues["name"] as string ?? string.Empty;
        if (!endpoints.TryFind(name, out IApplicationEndpoint? endpoint, out CancellationToken detached))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!Allowed(context.Request.Headers.Origin, endpoint, ownOrigin) || !TokenMatches(context.Request.Query["token"], endpoint.Token))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(detached, context.RequestAborted, stopping);
        await WebSocketApplicationConnection.RunAsync(socket, endpoint, clock, linked.Token).ConfigureAwait(false);
    }

    private static bool Allowed(StringValues origin, IApplicationEndpoint endpoint, string ownOrigin) =>
        origin.Count == 1 && origin[0] is { } value
        && (endpoint.AllowedOrigins.Contains(value, StringComparer.Ordinal) || (endpoint.AllowsApplicationPage && string.Equals(value, ownOrigin, StringComparison.Ordinal)));

    /// <summary>The origin of the page this attempt serves, as a browser sends it: scheme, host and port, no path.</summary>
    private static string OwnOrigin(WebApplication application) => new Uri(application.Urls.Single(), UriKind.Absolute).GetLeftPart(UriPartial.Authority);

    private static bool TokenMatches(StringValues presented, string token) =>
        presented.Count == 1 && presented[0] is { } value
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(token));

    /// <summary>Starts real servers for the supervisor.</summary>
    /// <param name="clock">The clock that bounds health probes and closing handshakes.</param>
    internal sealed class Host(TimeProvider clock) : IApplicationHost
    {
        /// <inheritdoc />
        public Task<IRunningApplication> StartAsync(ApplicationEndpoints endpoints, CancellationToken cancellation) => StartServerAsync(clock, endpoints, cancellation);
    }
}
