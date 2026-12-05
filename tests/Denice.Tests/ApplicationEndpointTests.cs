// Copyright (c) Denice.ai. All rights reserved.

using System.Net;
using System.Net.WebSockets;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// WebSocket endpoints attached to the application session, served by a real loopback <see cref="ApplicationServer"/>
/// attempt and reached with a real <see cref="ClientWebSocket"/>: the upgrade needs an allowed Origin and the token, a
/// message is text of at most 1 MiB, detaching closes the endpoint's connections, and the token route is same-origin only.
/// </summary>
public sealed class ApplicationEndpointTests
{
    internal const string Name = "speech";
    internal const string Token = "0123456789abcdef0123456789abcdef";
    internal const string Origin = "chrome-extension://makgjfheponbbjgfklalblldnihdfoco";
    private static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(30);
    private readonly ApplicationEndpoints _endpoints = new();
    private readonly EndpointLog _log = new();
    private readonly FakeTimeProvider _clock = new();

    [Fact]
    public async Task AnAllowedOriginWithTheTokenIsUpgradedAndHandedToTheEndpoint()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using IDisposable attached = _endpoints.Attach(Endpoint());
        using ClientWebSocket client = await ConnectAsync(server.Address, Name, Token, Origin);
        (await ExchangeAsync(client, "hello")).Should().Be("echo:hello");
        (await ExchangeAsync(client, "again")).Should().Be("echo:again");
        await client.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, Bounded());
        await _log.PeerClosed.Task.WaitAsync(StepLimit, RealClock());
        _log.Connections.Should().Be(1);
    }

    [Theory]
    [InlineData("chrome-extension://abcdefghijklmnopabcdefghijklmnop", Token, HttpStatusCode.Forbidden)]
    [InlineData("http://127.0.0.1", Token, HttpStatusCode.Forbidden)]
    [InlineData(null, Token, HttpStatusCode.Forbidden)]
    [InlineData(Origin, "0123456789abcdef0123456789abcdee", HttpStatusCode.Forbidden)]
    [InlineData(Origin, "", HttpStatusCode.Forbidden)]
    [InlineData(Origin, null, HttpStatusCode.Forbidden)]
    public async Task AnyOtherOriginOrTokenIsRefusedWithoutAnUpgrade(string? origin, string? token, HttpStatusCode expected)
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using IDisposable attached = _endpoints.Attach(Endpoint());
        (await RefusalAsync(server.Address, Name, token, origin)).Should().Be(expected);
        _log.Connections.Should().Be(0);
    }

    [Fact]
    public async Task AnEndpointThatAllowsTheApplicationPageAcceptsTheAttemptsOwnOriginOnly()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using IDisposable attached = _endpoints.Attach(RecordingEndpoint.ForApplicationPage(Name, Token, _log));
        string own = server.Address.GetLeftPart(UriPartial.Authority);
        foreach (string other in new[] { Origin, "http://127.0.0.1", own + "/", "http://localhost:" + server.Address.Port, "https://127.0.0.1:" + server.Address.Port })
        {
            (await RefusalAsync(server.Address, Name, Token, other)).Should().Be(HttpStatusCode.Forbidden, other);
        }

        (await RefusalAsync(server.Address, Name, "0123456789abcdef0123456789abcdee", own)).Should().Be(HttpStatusCode.Forbidden);
        using ClientWebSocket client = await ConnectAsync(server.Address, Name, Token, own);
        (await ExchangeAsync(client, "page")).Should().Be("echo:page");
        _log.Connections.Should().Be(1);
    }

    [Fact]
    public async Task AnUnattachedNameIsNotFoundAndAPlainRequestIsABadRequest()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        (await RefusalAsync(server.Address, Name, Token, Origin)).Should().Be(HttpStatusCode.NotFound);
        using IDisposable attached = _endpoints.Attach(Endpoint());
        (await RefusalAsync(server.Address, "other", Token, Origin)).Should().Be(HttpStatusCode.NotFound);
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server.Address, $"/platform/{Name}?token={Token}"));
        request.Headers.Add("Origin", Origin);
        using HttpResponseMessage response = await http.SendAsync(request, Bounded());
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _log.Connections.Should().Be(0);
    }

    [Fact]
    public async Task AMessageOfOneMebibyteIsReceivedAndALargerOneClosesTheConnection()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using IDisposable attached = _endpoints.Attach(Endpoint());
        using ClientWebSocket client = await ConnectAsync(server.Address, Name, Token, Origin);
        (await ExchangeAsync(client, new string('a', WebSocketApplicationConnection.MessageLimit))).Should().Be("length:1048576");

        await client.SendAsync(Encoding.UTF8.GetBytes(new string('a', WebSocketApplicationConnection.MessageLimit + 1)), WebSocketMessageType.Text, true, Bounded());
        WebSocketReceiveResult closing = await client.ReceiveAsync(new byte[256], Bounded());
        closing.MessageType.Should().Be(WebSocketMessageType.Close);
        client.CloseStatus.Should().Be(WebSocketCloseStatus.MessageTooBig);
    }

    [Fact]
    public async Task ABinaryMessageClosesTheConnection()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using IDisposable attached = _endpoints.Attach(Endpoint());
        using ClientWebSocket client = await ConnectAsync(server.Address, Name, Token, Origin);
        await client.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, Bounded());
        WebSocketReceiveResult closing = await client.ReceiveAsync(new byte[256], Bounded());
        closing.MessageType.Should().Be(WebSocketMessageType.Close);
        client.CloseStatus.Should().Be(WebSocketCloseStatus.InvalidMessageType);
    }

    [Fact]
    public async Task DetachingClosesTheEndpointsConnectionsAndRefusesNewOnes()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        IDisposable attached = _endpoints.Attach(Endpoint());
        using ClientWebSocket client = await ConnectAsync(server.Address, Name, Token, Origin);
        (await ExchangeAsync(client, "before")).Should().Be("echo:before");

        attached.Dispose();
        await _log.Cancelled.Task.WaitAsync(StepLimit, RealClock());
        (await EndsAsync(client)).Should().BeTrue();
        (await RefusalAsync(server.Address, Name, Token, Origin)).Should().Be(HttpStatusCode.NotFound);
        attached.Dispose();

        using IDisposable again = _endpoints.Attach(Endpoint());
        using ClientWebSocket second = await ConnectAsync(server.Address, Name, Token, Origin);
        (await ExchangeAsync(second, "after")).Should().Be("echo:after");
    }

    [Fact]
    public async Task TheTokenRouteAnswersTheAttachedTokenWithNoCorsHeader()
    {
        using TestLayer t = Served();
        await using IRunningApplication server = await StartAsync();
        using var http = new HttpClient();
        using (HttpResponseMessage missing = await http.GetAsync(new Uri(server.Address, $"/platform/{Name}/token"), Bounded()))
        {
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using IDisposable attached = _endpoints.Attach(Endpoint());
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server.Address, $"/platform/{Name}/token"));
        request.Headers.Add("Origin", "http://127.0.0.2:8080");
        using HttpResponseMessage response = await http.SendAsync(request, Bounded());
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Bounded())).Should().Be(Token);
        response.Headers.Should().NotContain(header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
        response.Content.Headers.Should().NotContain(header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AttachAllowsOneEndpointPerNameAndOnlyLowerCaseLetterNamesWithAToken()
    {
        using IDisposable attached = _endpoints.Attach(Endpoint());
        _endpoints.Invoking(endpoints => endpoints.Attach(Endpoint())).Should().Throw<InvalidOperationException>();
        foreach (string name in new[] { string.Empty, "Speech", "sp-eech", "speech1" })
        {
            _endpoints.Invoking(endpoints => endpoints.Attach(RecordingEndpoint.Create(name, Token, [Origin], _log))).Should().Throw<ArgumentException>();
        }

        _endpoints.Invoking(endpoints => endpoints.Attach(RecordingEndpoint.Create("other", string.Empty, [Origin], _log))).Should().Throw<ArgumentException>();
    }

    /// <summary>Connects as the extension would: ws://, the Origin header and the token query value.</summary>
    internal static async Task<ClientWebSocket> ConnectAsync(Uri server, string name, string? token, string? origin)
    {
        var client = new ClientWebSocket();
        client.Options.CollectHttpResponseDetails = true;
        if (origin is not null)
        {
            client.Options.SetRequestHeader("Origin", origin);
        }

        try
        {
            await client.ConnectAsync(Address(server, name, token), Bounded()).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Sends one text message and returns the endpoint's reply.</summary>
    internal static async Task<string> ExchangeAsync(ClientWebSocket client, string message)
    {
        await client.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, Bounded()).ConfigureAwait(false);
        byte[] buffer = new byte[64];
        WebSocketReceiveResult reply = await client.ReceiveAsync(buffer, Bounded()).ConfigureAwait(false);
        reply.MessageType.Should().Be(WebSocketMessageType.Text);
        return Encoding.UTF8.GetString(buffer, 0, reply.Count);
    }

    /// <summary>Waits for the server to end a connection: a closing frame or the connection dropping.</summary>
    internal static async Task<bool> EndsAsync(ClientWebSocket client)
    {
        try
        {
            WebSocketReceiveResult result = await client.ReceiveAsync(new byte[64], Bounded()).ConfigureAwait(false);
            return result.MessageType == WebSocketMessageType.Close;
        }
        catch (WebSocketException)
        {
            return true;
        }
    }

    /// <summary>A bound for one step, so a broken server fails the test instead of hanging it.</summary>
    internal static CancellationToken Bounded() => new CancellationTokenSource(StepLimit, RealClock()).Token;

    /// <summary>Waits for a task within the step bound.</summary>
    internal static Task Within(Task task) => task.WaitAsync(StepLimit, RealClock());

    private static TimeProvider RealClock() => ServiceLookup.Process.Production<TimeProvider>();

    private static Uri Address(Uri server, string name, string? token) =>
        new UriBuilder(server) { Scheme = "ws", Path = "/platform/" + name, Query = token is null ? string.Empty : "token=" + Uri.EscapeDataString(token) }.Uri;

    private static async Task<HttpStatusCode> RefusalAsync(Uri server, string name, string? token, string? origin)
    {
        using var client = new ClientWebSocket();
        client.Options.CollectHttpResponseDetails = true;
        if (origin is not null)
        {
            client.Options.SetRequestHeader("Origin", origin);
        }

        Func<Task> connect = () => client.ConnectAsync(Address(server, name, token), Bounded());
        await connect.Should().ThrowAsync<WebSocketException>().ConfigureAwait(false);
        return client.HttpStatusCode;
    }

    private ApplicationEndpoint Endpoint() => RecordingEndpoint.Create(Name, Token, [Origin], _log);

    /// <summary>The test's layer: the real services, with the fake clock the server once took as an argument.</summary>
    private TestLayer Served() => TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);

    /// <summary>Starts a real server attempt for the test, from the registered application host.</summary>
    private Task<IRunningApplication> StartAsync() => ServiceLookup.Get<IApplicationHost>().StartAsync(_endpoints, CancellationToken.None);
}
