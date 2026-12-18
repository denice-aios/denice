// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Denice.Abstractions.Contracts;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The core's end of the typed core↔screen channel, driven over an in-memory connection: the welcome and the retained
/// events first, requests and their answers both ways, events both ways, and every envelope that cannot be handled
/// refused with its code and noted.
/// </summary>
public sealed partial class ScreenChannelTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    /// <summary>A core event that is not retained.</summary>
    private static readonly EventMessage<Empty> Ping = MessageType.Event("test.ping", MessageSide.Core, ScreenJson.Default.Empty, retained: false);

    /// <summary>A request the screen asks.</summary>
    private static readonly RequestMessage<ShownCard, Empty> Ask = MessageType.Request("test.ask", MessageSide.Screen, ScreenJson.Default.ShownCard, ScreenJson.Default.Empty);

    /// <summary>An event the screen sends.</summary>
    private static readonly EventMessage<ShownCard> Tell = MessageType.Event("test.tell", MessageSide.Screen, ScreenJson.Default.ShownCard, retained: false);

    /// <summary>A core request whose reply carries a body, so replies are read through their contract.</summary>
    private static readonly RequestMessage<ShownCard, ShownCard> Echo = MessageType.Request("test.echo", MessageSide.Core, ScreenJson.Default.ShownCard, ScreenJson.Default.ShownCard);

    private static readonly MessageCatalogue Catalogue = MessageCatalogue.Create([.. DiagnosticsMessages.All, Ping, Ask, Tell, Echo]);

    private readonly List<string> _notes = [];

    [Fact]
    public async Task TheWelcomeComesFirstWithTheProtocolAndEverySchema()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);

        JsonObject welcome = await screen.NextAsync();
        ((int)welcome["v"]!).Should().Be(ScreenProtocol.Version);
        ((string?)welcome["kind"]).Should().Be("welcome");
        welcome.ContainsKey("id").Should().BeFalse();
        ((int)welcome["body"]!["protocol"]!).Should().Be(ScreenProtocol.Version);
        JsonArray messages = welcome["body"]!["messages"]!.AsArray();
        messages.Select(message => (string?)message!["name"]).Should().Equal(Catalogue.Messages.Select(message => message.Name));
        JsonObject show = messages.Single(message => string.Equals((string?)message!["name"], "diagnostics.show", StringComparison.Ordinal))!.AsObject();
        ((string?)show["from"]).Should().Be("core");
        ((string?)show["kind"]).Should().Be("request");
        ((bool)show["retained"]!).Should().BeFalse();
        show["body"]!["properties"]!["card"]!["enum"]!.AsArray().Select(value => (string?)value).Should().Equal("os", "cpu", "message");
        show["reply"].Should().NotBeNull();
        JsonObject facts = messages.Single(message => string.Equals((string?)message!["name"], "diagnostics.facts", StringComparison.Ordinal))!.AsObject();
        ((bool)facts["retained"]!).Should().BeTrue();
        facts.ContainsKey("reply").Should().BeFalse();

        await EndAsync(screen, run);
    }

    [Fact]
    public async Task RetainedEventsReachALaterScreenInFirstPublishedOrderWithTheirLastBody()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        channel.Publish(DiagnosticsMessages.Run, Run(StepState.Waiting));
        channel.Publish(Ping, Empty.Value);
        channel.Publish(DiagnosticsMessages.Facts, Facts());
        channel.Publish(DiagnosticsMessages.Run, Run(StepState.Running));

        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        ((string?)(await screen.NextAsync())["kind"]).Should().Be("welcome");
        JsonObject first = await screen.NextAsync();
        ((string?)first["name"]).Should().Be("diagnostics.run");
        ((string?)first["body"]!["run"]!["state"]).Should().Be("running");
        ((string?)(await screen.NextAsync())["name"]).Should().Be("diagnostics.facts");

        // The ping was not retained: the next envelope is the one published now.
        channel.Publish(DiagnosticsMessages.View, new DiagnosticsView(true, [new ShownCard("os", DiagnosticsCard.Os)]));
        JsonObject view = await screen.NextAsync();
        view.ToJsonString().Should().Be("""{"v":1,"kind":"event","name":"diagnostics.view","body":{"open":true,"cards":[{"key":"os","card":"os"}]}}""");
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task ARequestWaitsForAScreenAndCompletesWithItsReply()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        Task<ShownCard> asking = channel.RequestAsync(Echo, new ShownCard("cpu", DiagnosticsCard.Cpu), CancellationToken.None);
        asking.IsCompleted.Should().BeFalse();

        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();
        JsonObject request = await screen.NextAsync();
        ((string?)request["kind"]).Should().Be("request");
        ((string?)request["name"]).Should().Be("test.echo");
        ((string?)request["body"]!["card"]).Should().Be("cpu");
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = request["id"]!.DeepClone(), ["body"] = new JsonObject { ["key"] = "k", ["card"] = "os" } });

        (await asking).Should().Be(new ShownCard("k", DiagnosticsCard.Os));
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task AnErrorAnswerFailsTheRequestWithItsCodeAndABadReplyFailsItAsABadBody()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        Task<Empty> refused = channel.RequestAsync(DiagnosticsMessages.Open, Empty.Value, CancellationToken.None);
        JsonObject request = await screen.NextAsync();
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "error", ["id"] = request["id"]!.DeepClone(), ["error"] = new JsonObject { ["code"] = "refused", ["message"] = "not now" } });
        (await refused.Invoking(task => task).Should().ThrowAsync<MessageException>()).Which.Code.Should().Be(MessageFaults.Refused);

        Task<ShownCard> badReply = channel.RequestAsync(Echo, new ShownCard("os", DiagnosticsCard.Os), CancellationToken.None);
        request = await screen.NextAsync();
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = request["id"]!.DeepClone(), ["body"] = new JsonObject { ["card"] = "disk" } });
        (await badReply.Invoking(task => task).Should().ThrowAsync<MessageException>()).Which.Code.Should().Be(MessageFaults.BadBody);
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task ADisconnectFailsAWaitingRequestAndACancelledOneStopsWaiting()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        using var cancel = new CancellationTokenSource();
        Task<Empty> cancelled = channel.RequestAsync(DiagnosticsMessages.Open, Empty.Value, cancel.Token);
        JsonObject first = await screen.NextAsync();
        await cancel.CancelAsync();
        await cancelled.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = first["id"]!.DeepClone(), ["body"] = new JsonObject() });
        JsonObject late = await screen.NextAsync();
        ((string?)late["error"]!["code"]).Should().Be(MessageFaults.UnknownRequest);

        Task<Empty> waiting = channel.RequestAsync(DiagnosticsMessages.Open, Empty.Value, CancellationToken.None);
        _ = await screen.NextAsync();
        screen.Close();
        await run;
        (await waiting.Invoking(task => task).Should().ThrowAsync<MessageException>()).Which.Code.Should().Be(MessageFaults.Disconnected);
    }

    [Theory]
    [InlineData("not json", MessageFaults.BadEnvelope, null)]
    [InlineData("[]", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":2,"kind":"request","id":4,"name":"test.ask","body":{"key":"k","card":"os"}}""", MessageFaults.UnsupportedVersion, 4L)]
    [InlineData("""{"v":"1","kind":"event","name":"test.tell","body":{"key":"k","card":"os"}}""", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":1,"kind":1,"name":"test.tell","body":{"key":"k","card":"os"}}""", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":1,"kind":"event","name":"test.tell","body":{"key":"k","card":"os"},"extra":1}""", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":1,"kind":"event","body":{"key":"k","card":"os"}}""", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":1,"kind":"request","id":5,"name":"test.ask"}""", MessageFaults.BadEnvelope, 5L)]
    [InlineData("""{"v":1,"kind":"welcome","body":{}}""", MessageFaults.BadEnvelope, null)]
    [InlineData("""{"v":1,"kind":"event","name":"diagnostics.facts","body":{}}""", MessageFaults.UnknownMessage, null)]
    [InlineData("""{"v":1,"kind":"request","id":6,"name":"diagnostics.show","body":{"key":"k","card":"os"}}""", MessageFaults.UnknownMessage, 6L)]
    [InlineData("""{"v":1,"kind":"request","id":7,"name":"test.tell","body":{"key":"k","card":"os"}}""", MessageFaults.UnknownMessage, 7L)]
    [InlineData("""{"v":1,"kind":"request","id":8,"name":"test.ask","body":{"key":"k","card":"disk"}}""", MessageFaults.BadBody, 8L)]
    [InlineData("""{"v":1,"kind":"request","id":9,"name":"test.ask","body":{}}""", MessageFaults.BadBody, 9L)]
    [InlineData("""{"v":1,"kind":"request","id":10,"name":"test.ask","body":{"key":"k","card":"os","more":1}}""", MessageFaults.BadBody, 10L)]
    [InlineData("""{"v":1,"kind":"event","name":"test.tell","body":{"key":"k","card":2}}""", MessageFaults.BadBody, null)]
    [InlineData("""{"v":1,"kind":"response","id":11,"body":{}}""", MessageFaults.UnknownRequest, null)]
    public async Task AnEnvelopeThatCannotBeHandledIsRefusedWithItsCodeAndNoted(string text, string code, long? id)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        using IDisposable answering = channel.Handle(Ask, (_, _) => Task.FromResult(Empty.Value));
        using IDisposable hearing = channel.On(Tell, _ => { });
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        screen.Send(text);
        JsonObject refusal = await screen.NextAsync();
        ((string?)refusal["kind"]).Should().Be("error");
        ((string?)refusal["error"]!["code"]).Should().Be(code);
        ((long?)refusal["id"]).Should().Be(id);
        _notes.Should().ContainSingle().Which.Should().Contain(code);

        // The connection carries on.
        screen.Send("""{"v":1,"kind":"request","id":12,"name":"test.ask","body":{"key":"k","card":"cpu"}}""");
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"response","id":12,"body":{}}""");
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task TheScreensRequestsAreAnsweredOrRefusedByTheirHandlerAndItsEventsReachTheirListener()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        List<DiagnosticsCard> heard = [];
        using IDisposable hearing = channel.On(Tell, body => heard.Add(body.Card));
        using IDisposable answering = channel.Handle(Ask, (body, _) => body.Card == DiagnosticsCard.Os ? Task.FromResult(Empty.Value) : throw new MessageException("only the OS card"));
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        screen.Send("""{"v":1,"kind":"event","name":"test.tell","body":{"key":"k","card":"cpu"}}""");
        screen.Send("""{"v":1,"kind":"request","id":1,"name":"test.ask","body":{"key":"k","card":"os"}}""");
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"response","id":1,"body":{}}""");
        heard.Should().Equal(DiagnosticsCard.Cpu);
        screen.Send("""{"v":1,"kind":"request","id":2,"name":"test.ask","body":{"key":"k","card":"cpu"}}""");
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"error","id":2,"error":{"code":"refused","message":"only the OS card"}}""");

        answering.Dispose();
        screen.Send("""{"v":1,"kind":"request","id":3,"name":"test.ask","body":{"key":"k","card":"os"}}""");
        ((string?)(await screen.NextAsync())["error"]!["code"]).Should().Be(MessageFaults.UnknownMessage);
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task AScreenRequestsHandlerCanAskTheSameScreenWhileItsLaterEnvelopesAreHandled()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        List<DiagnosticsCard> heard = [];
        DiagnosticsCard? echoed = null;
        using IDisposable hearing = channel.On(Tell, body => heard.Add(body.Card));
        using IDisposable answering = channel.Handle(Ask, async (body, cancellation) =>
        {
            echoed = (await channel.RequestAsync(Echo, body, cancellation).ConfigureAwait(false)).Card;
            return Empty.Value;
        });
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        screen.Send("""{"v":1,"kind":"request","id":1,"name":"test.ask","body":{"key":"k","card":"os"}}""");
        JsonObject echo = await screen.NextAsync();
        ((string?)echo["name"]).Should().Be("test.echo");
        ((string?)echo["body"]!["card"]).Should().Be("os");

        // While the handler waits for the screen, the envelopes after its request are still read: the event is heard and
        // the screen's answer reaches the handler, which then answers the screen's request.
        screen.Send("""{"v":1,"kind":"event","name":"test.tell","body":{"key":"k","card":"cpu"}}""");
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = echo["id"]!.DeepClone(), ["body"] = new JsonObject { ["key"] = "k", ["card"] = "cpu" } });
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"response","id":1,"body":{}}""");
        heard.Should().Equal(DiagnosticsCard.Cpu);
        echoed.Should().Be(DiagnosticsCard.Cpu);
        await EndAsync(screen, run);
    }

    [Fact]
    public async Task AHandlerStillAnsweringWhenTheScreenDisconnectsIsCancelledAndAnswersNothing()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        using IDisposable answering = channel.Handle(Ask, async (_, cancellation) =>
        {
            started.SetResult();
            try
            {
                await new TaskCompletionSource().Task.WaitAsync(Timeout.InfiniteTimeSpan, new FakeTimeProvider(), cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                throw;
            }

            return Empty.Value;
        });
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        screen.Send("""{"v":1,"kind":"request","id":1,"name":"test.ask","body":{"key":"k","card":"os"}}""");
        await started.Task;
        await EndAsync(screen, run);
        cancelled.Should().BeTrue();
        _notes.Should().BeEmpty();
    }

    [Fact]
    public async Task AScreenErrorWithNoWaitingRequestIsNoted()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();
        screen.Send("""{"v":1,"kind":"error","error":{"code":"bad-body","message":"diagnostics.run.steps is missing"}}""");
        screen.Close();
        await run;
        _notes.Should().ContainSingle().Which.Should().Contain("bad-body").And.Contain("diagnostics.run.steps is missing");
    }

    [Fact]
    public async Task TheApiRefusesMessagesFromTheOtherSideOrOutsideTheCatalogueAndASecondHandler()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = Channel();
        channel.Invoking(c => c.Publish(Tell, new ShownCard("os", DiagnosticsCard.Os))).Should().Throw<ArgumentException>();
        channel.Invoking(c => c.On(Ping, _ => { })).Should().Throw<ArgumentException>();
        await channel.Awaiting(c => c.RequestAsync(Ask, new ShownCard("os", DiagnosticsCard.Os), CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        EventMessage<Empty> stranger = MessageType.Event("test.stranger", MessageSide.Core, ScreenJson.Default.Empty, retained: false);
        channel.Invoking(c => c.Publish(stranger, Empty.Value)).Should().Throw<ArgumentException>();
        using IDisposable first = channel.Handle(Ask, (_, _) => Task.FromResult(Empty.Value));
        channel.Invoking(c => c.Handle(Ask, (_, _) => Task.FromResult(Empty.Value))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheEndpointIsTheScreensOnlyForTheApplicationPageWithTheToken()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        channel.Endpoint().Name.Should().Be("screen");
        channel.Endpoint().Token.Should().Be(Token);
        channel.Endpoint().AllowedOrigins.Should().BeEmpty();
        channel.Endpoint().AllowsApplicationPage.Should().BeTrue();
        new Action(() => ScreenChannel.Create(string.Empty, null)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ACatalogueHasEachNameOnceAndAMessageIsNamedAndShapedByTheRules()
    {
        new Action(() => MessageCatalogue.Create([Ping, Ping])).Should().Throw<ArgumentException>();
        foreach (string name in new[] { "ping", "Test.ping", "test..ping", "test.ping2", "test.ping-pong", ".ping" })
        {
            new Action(() => MessageType.Event(name, MessageSide.Core, ScreenJson.Default.Empty, retained: false)).Should().Throw<ArgumentException>(name);
        }

        new Action(() => MessageType.Event("test.tell", MessageSide.Screen, ScreenJson.Default.Empty, retained: true)).Should().Throw<ArgumentException>();
        new Action(() => MessageType.Event("test.list", MessageSide.Core, ScreenJson.Default.MessageKind, retained: false)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EverySchemaUsesOnlyTheKeywordsAndTypesTheScreenChecks()
    {
        // channel.js refuses a welcome whose schemas use a keyword or type it does not check, so a rule the core declares
        // is never silently left unchecked on the screen; this holds the catalogue to the same list.
        string script = ScreenAssets.Text(ScreenAssets.ChannelJs);
        HashSet<string> keywords = [.. Quoted(KeywordsLine().Match(script).Groups["list"].Value)];
        HashSet<string> types = [.. TypesLine().Matches(TypesBlock().Match(script).Groups["list"].Value).Select(match => match.Groups["name"].Value)];
        keywords.Should().Contain(["type", "properties", "required", "additionalProperties", "items", "enum"]);
        types.Should().Contain(["object", "array", "string", "boolean", "integer", "null"]);
        foreach (JsonNode? message in ScreenProtocol.Catalogue.Describe()["messages"]!.AsArray())
        {
            Walk(message!["body"]!, keywords, types, (string)message["name"]!);
            if (message["reply"] is { } reply)
            {
                Walk(reply, keywords, types, (string)message["name"]! + " reply");
            }
        }
    }

    [Fact]
    public void TheProtocolVersionIsTheSameOnBothSides() =>
        ProtocolLine().Match(ScreenAssets.Text(ScreenAssets.ChannelJs)).Groups["version"].Value.Should().Be(ScreenProtocol.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void TheErrorCodesAreTheSameOnBothSides()
    {
        string script = ScreenAssets.Text(ScreenAssets.ChannelJs);
        string[] codes = [MessageFaults.BadEnvelope, MessageFaults.UnsupportedVersion, MessageFaults.UnknownMessage, MessageFaults.BadBody, MessageFaults.Refused, MessageFaults.UnknownRequest, MessageFaults.Disconnected];
        Quoted(Between(script, "const FAULTS = Object.freeze({", "});")).Should().BeEquivalentTo(codes);
    }

    private static DiagnosticsRun Run(StepState state) => new(new RunStatus(state, "Showing the OS"), [new RunStep(3, "diagnostics.show: os", state, "Showing the OS")]);

    private static DiagnosticsFacts Facts() => new(
        new OsFacts(CardFact.Known("macOS 26"), CardFact.Known("26.6.2 (25G83)"), CardFact.Known("Darwin 25.6.0"), LogoBrand.Apple, Release: CardFact.Known("Tahoe")),
        new CpuFacts(CardFact.Known("Intel"), CardFact.Known("Core i9-9980HK"), CardFact.Known("8"), CardFact.Known("16"), CardFact.Known("x64"), LogoBrand.Intel));

    // The values in single quotes in the list, in order: every second piece between quotes, an unclosed last quote ignored.
    // Plain string work, not a regular expression: a regex here needs a match timeout, which is wall-clock time, so on a
    // loaded runner a descheduled thread failed the test with RegexMatchTimeoutException on a 200-character input.
    private static IEnumerable<string> Quoted(string list)
    {
        string[] pieces = list.Split('\'');
        return pieces.Where((_, index) => index % 2 == 1 && index < pieces.Length - 1);
    }

    // The text after the first start and before the next end after it; empty when either is missing.
    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        if (from < 0)
        {
            return string.Empty;
        }

        from += start.Length;
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? string.Empty : text[from..to];
    }

    private static void Walk(JsonNode schema, HashSet<string> keywords, HashSet<string> types, string at)
    {
        if (schema is JsonValue)
        {
            return;
        }

        JsonObject node = schema.AsObject();
        foreach ((string keyword, JsonNode? value) in node)
        {
            keywords.Should().Contain(keyword, at);
            if (string.Equals(keyword, "type", StringComparison.Ordinal))
            {
                IEnumerable<string> named = value is JsonArray many ? many.Select(type => (string)type!) : [(string)value!];
                types.Should().Contain(named, at);
            }
        }

        foreach ((string property, JsonNode? value) in node["properties"]?.AsObject() ?? [])
        {
            Walk(value!, keywords, types, at + "." + property);
        }

        foreach (string key in new[] { "items", "additionalProperties" })
        {
            if (node[key] is { } sub)
            {
                Walk(sub, keywords, types, at + "." + key);
            }
        }
    }

    [GeneratedRegex(@"const KEYWORDS = \[(?<list>[^\]]*)\]", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex KeywordsLine();

    [GeneratedRegex(@"const TYPES = \{(?<list>.*?)\};", RegexOptions.Singleline | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex TypesBlock();

    [GeneratedRegex(@"(?:^|\s|,)(?<name>\w+):", RegexOptions.Multiline | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex TypesLine();

    [GeneratedRegex(@"const PROTOCOL = (?<version>\d+);", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ProtocolLine();

    private static async Task EndAsync(MemoryConnection screen, Task run)
    {
        screen.Close();
        await run.ConfigureAwait(false);
    }

    private ScreenChannel Channel() => ScreenChannel.Create(Catalogue, Token, _notes.Add);
}
