// Copyright (c) Denice.ai. All rights reserved.

using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A minimal DevTools protocol client for the proof driver: it attaches to the browser's one page target (or another
/// target, such as an extension's service worker) through the remote-debugging port, evaluates case functions with a user
/// gesture, returning their JSON results, and keeps every protocol event it reads (<see cref="Events"/>).
/// </summary>
internal sealed class DevToolsSession : IDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly TimeProvider _clock;
    private readonly List<JsonNode> _events = [];
    private int _next;

    private DevToolsSession(ClientWebSocket socket, TimeProvider clock)
    {
        _socket = socket;
        _clock = clock;
    }

    /// <summary>Gets a copy of the protocol events read so far, in order (an enabled domain's events, such as Network's).</summary>
    internal IReadOnlyList<JsonNode> Events => [.. _events];

    /// <inheritdoc />
    public void Dispose() => _socket.Dispose();

    /// <summary>Attaches to the page target, retrying until the port answers, at most 30 seconds.</summary>
    /// <param name="port">The remote-debugging port.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The session.</returns>
    internal static Task<DevToolsSession> AttachAsync(int port, TimeProvider clock) =>
        AttachAsync(port, clock, target => string.Equals((string?)target["type"], "page", StringComparison.Ordinal), TimeSpan.FromSeconds(30));

    /// <summary>Attaches to the first target the test accepts, retrying until it is listed, at most the limit.</summary>
    /// <param name="port">The remote-debugging port.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="accept">Accepts a target from /json/list (its type, url and so on).</param>
    /// <param name="limit">How long to wait for the target.</param>
    /// <returns>The session.</returns>
    internal static async Task<DevToolsSession> AttachAsync(int port, TimeProvider clock, Func<JsonNode, bool> accept, TimeSpan limit)
    {
        using var http = new HttpClient();
        long started = clock.GetTimestamp();
        while (true)
        {
            try
            {
                string list = await http.GetStringAsync(new Uri($"http://127.0.0.1:{port}/json/list")).ConfigureAwait(false);
                string? address = JsonNode.Parse(list)?.AsArray()
                    .FirstOrDefault(target => target is not null && accept(target))?["webSocketDebuggerUrl"]?.GetValue<string>();
                if (address is not null)
                {
                    return await ConnectAsync(new Uri(address), clock).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException) when (clock.GetElapsedTime(started) < limit)
            {
                // The port opens once CEF has started; retried below.
            }

            if (clock.GetElapsedTime(started) > limit)
            {
                throw new InvalidOperationException($"The DevTools target did not appear within {limit.TotalSeconds:F0} seconds.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), clock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Attaches to the service worker of an extension origin, such as the speech extension's, with its Network domain
    /// enabled, so its events show the worker's WebSocket handshakes with the Origin they send.
    /// </summary>
    /// <param name="port">The remote-debugging port.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="origin">The extension's origin.</param>
    /// <param name="limit">How long to wait for the target.</param>
    /// <param name="step">The bound of enabling its Network domain.</param>
    /// <returns>The session; disposed here if enabling Network fails.</returns>
    internal static async Task<DevToolsSession> AttachServiceWorkerAsync(int port, TimeProvider clock, string origin, TimeSpan limit, TimeSpan step)
    {
        string prefix = origin + "/";
        DevToolsSession? worker = null;
        try
        {
            worker = await AttachAsync(port, clock, target => string.Equals((string?)target["type"], "service_worker", StringComparison.Ordinal) && ((string?)target["url"] ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal), limit).ConfigureAwait(false);
            _ = await worker.SendAsync("Network.enable", [], step).ConfigureAwait(false);

            // Ownership passes to the caller, which disposes it.
            DevToolsSession attached = worker;
            worker = null;
            return attached;
        }
        finally
        {
            worker?.Dispose();
        }
    }

    /// <summary>Evaluates an expression with a user gesture and awaits its promise.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="timeout">The bound.</param>
    /// <returns>The returned value as JSON.</returns>
    internal async Task<string> EvaluateAsync(string expression, TimeSpan timeout)
    {
        var parameters = new JsonObject
        {
            ["expression"] = expression,
            ["awaitPromise"] = true,
            ["returnByValue"] = true,
            ["userGesture"] = true,
        };
        JsonNode reply = await SendAsync("Runtime.evaluate", parameters, timeout).ConfigureAwait(false);
        if (reply["result"]?["exceptionDetails"] is { } failure)
        {
            return new JsonObject { ["exception"] = failure["exception"]?["description"]?.GetValue<string>() ?? failure.ToJsonString() }.ToJsonString();
        }

        return reply["result"]?["result"]?["value"]?.ToJsonString() ?? "null";
    }

    /// <summary>Navigates the page and waits for its load event.</summary>
    /// <param name="url">The address.</param>
    /// <param name="timeout">The bound.</param>
    /// <returns>A task that completes when the new document has loaded.</returns>
    internal async Task NavigateAsync(Uri url, TimeSpan timeout)
    {
        _ = await SendAsync("Page.enable", [], timeout).ConfigureAwait(false);
        _ = await SendAsync("Page.navigate", new JsonObject { ["url"] = url.AbsoluteUri }, timeout).ConfigureAwait(false);
        await WaitForEventAsync("Page.loadEventFired", timeout).ConfigureAwait(false);
    }

    /// <summary>Reads messages until an event of the given method arrives; every event read is kept.</summary>
    /// <param name="method">The event's method, such as Tracing.tracingComplete.</param>
    /// <param name="timeout">The bound.</param>
    /// <param name="read">Told of each message as it is read, the awaited event included, or <see langword="null"/>.</param>
    /// <returns>A task that completes when the event has arrived.</returns>
    internal async Task WaitForEventAsync(string method, TimeSpan timeout, Action<JsonNode>? read = null)
    {
        using var limit = new CancellationTokenSource(timeout, _clock);
        while (true)
        {
            JsonNode message = await ReceiveAsync(limit.Token).ConfigureAwait(false);
            read?.Invoke(message);
            if (string.Equals((string?)message["method"], method, StringComparison.Ordinal))
            {
                return;
            }
        }
    }

    /// <summary>Sends one protocol command and returns its reply; events read meanwhile are kept.</summary>
    /// <param name="method">The method, such as Network.enable.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <param name="timeout">The bound.</param>
    /// <returns>The reply message.</returns>
    internal async Task<JsonNode> SendAsync(string method, JsonObject parameters, TimeSpan timeout)
    {
        int id = ++_next;
        string request = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString();
        using var limit = new CancellationTokenSource(timeout, _clock);
        await _socket.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);
        while (true)
        {
            JsonNode message = await ReceiveAsync(limit.Token).ConfigureAwait(false);
            if (message["id"] is { } reply && reply.GetValue<int>() == id)
            {
                return message;
            }
        }
    }

    /// <summary>Connects to a target's DevTools socket; the socket is disposed here if the connection fails.</summary>
    /// <param name="address">The target's WebSocket debugger URL.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The session, which owns the socket.</returns>
    private static async Task<DevToolsSession> ConnectAsync(Uri address, TimeProvider clock)
    {
        ClientWebSocket? socket = new();
        try
        {
            await socket.ConnectAsync(address, CancellationToken.None).ConfigureAwait(false);

            // Ownership passes to the session.
            var session = new DevToolsSession(socket, clock);
            socket = null;
            return session;
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private async Task<JsonNode> ReceiveAsync(CancellationToken cancel)
    {
        var buffer = new byte[65536];
        using var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult part = await _socket.ReceiveAsync(buffer, cancel).ConfigureAwait(false);
            await message.WriteAsync(buffer.AsMemory(0, part.Count), cancel).ConfigureAwait(false);
            if (part.EndOfMessage)
            {
                JsonNode received = JsonNode.Parse(message.ToArray()) ?? new JsonObject();
                if (received["method"] is not null)
                {
                    _events.Add(received);
                }

                return received;
            }
        }
    }
}
