// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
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
/// The core's side of the Diagnostics display over the screen channel: what it asks the screen, what it keeps and sends
/// as the retained view, and the exact JSON the screen draws from.
/// </summary>
public sealed partial class DiagnosticsScreenTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task OpenAndShowAreAnsweredByTheScreenAndEachChangeIsSentAsTheView()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        var diagnostics = DiagnosticsScreen.Create(channel);
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        Task opening = diagnostics.OpenAsync(CancellationToken.None);
        JsonObject open = await screen.NextAsync();
        ((string?)open["name"]).Should().Be("diagnostics.open");
        open["body"]!.ToJsonString().Should().Be("{}");
        Answer(screen, open);
        await opening;
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"event","name":"diagnostics.view","body":{"open":true,"cards":[]}}""");

        diagnostics.ShowFacts(Facts());
        ((string?)(await screen.NextAsync())["name"]).Should().Be("diagnostics.facts");
        Task showing = diagnostics.ShowAsync(DiagnosticsCard.Os, message: null, CancellationToken.None);
        await OpensFirst(screen);
        JsonObject show = await screen.NextAsync();
        show["body"]!.ToJsonString().Should().Be("""{"key":"os","card":"os"}""");
        Answer(screen, show);
        await showing;
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"event","name":"diagnostics.view","body":{"open":true,"cards":[{"key":"os","card":"os"}]}}""");

        // A card shown stays and is not shown again: only the open goes out, which the screen answers at once.
        Task again = diagnostics.ShowAsync(DiagnosticsCard.Os, message: null, CancellationToken.None);
        await OpensFirst(screen);
        await again;
        diagnostics.ShowRun(new DiagnosticsRun(new RunStatus(StepState.Passed, "Run ended"), []));
        ((string?)(await screen.NextAsync())["name"]).Should().Be("diagnostics.run");

        screen.Close();
        await run;
    }

    [Fact]
    public async Task EachMessage_IsACardOfItsOwn_ShownExactlyAsWritten_InTheOrderTheScriptShowsThem_EvenBeforeTheFacts()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        var diagnostics = DiagnosticsScreen.Create(channel);
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        Task first = diagnostics.ShowAsync(DiagnosticsCard.Message, "Display Graphics System Crash", CancellationToken.None);
        await OpensFirst(screen);
        JsonObject show = await screen.NextAsync();
        ((string?)show["name"]).Should().Be("diagnostics.show");
        show["body"]!.ToJsonString().Should().Be("""{"key":"message-1","card":"message","message":"Display Graphics System Crash"}""");
        Answer(screen, show);
        await first;
        (await screen.NextTextAsync()).Should().Be("""{"v":1,"kind":"event","name":"diagnostics.view","body":{"open":true,"cards":[{"key":"message-1","card":"message","message":"Display Graphics System Crash"}]}}""");

        diagnostics.ShowFacts(Facts());
        _ = await screen.NextAsync();
        Task os = diagnostics.ShowAsync(DiagnosticsCard.Os, message: null, CancellationToken.None);
        await OpensFirst(screen);
        Answer(screen, await screen.NextAsync());
        await os;
        _ = await screen.NextAsync();

        // The same message again is a card of its own, below the ones before it.
        Task again = diagnostics.ShowAsync(DiagnosticsCard.Message, "Display Graphics System Crash", CancellationToken.None);
        await OpensFirst(screen);
        show = await screen.NextAsync();
        ((string?)show["body"]!["key"]).Should().Be("message-2");
        Answer(screen, show);
        await again;
        JsonObject view = await screen.NextAsync();
        view["body"]!["cards"]!.AsArray().Select(card => (string?)card!["key"]).Should().Equal("message-1", "os", "message-2");

        screen.Close();
        await run;
    }

    [Fact]
    public async Task CloseIsAnsweredByTheScreen_TheCardsStay_AndAShowAfterACloseAlwaysSendsTheOpen()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        var diagnostics = DiagnosticsScreen.Create(channel);
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        Task opening = diagnostics.OpenAsync(CancellationToken.None);
        (await Answered(screen, "diagnostics.open")).Should().Contain("\"open\":true");
        await opening;
        Task first = diagnostics.ShowAsync(DiagnosticsCard.Message, "One", CancellationToken.None);
        (await Answered(screen, "diagnostics.open")).Should().Contain("\"open\":true", "every show asks the screen to open Diagnostics, open or not");
        (await Answered(screen, "diagnostics.show")).Should().Contain("message-1");
        await first;
        Task closing = diagnostics.CloseAsync(CancellationToken.None);
        (await Answered(screen, "diagnostics.close")).Should().Be("""{"v":1,"kind":"event","name":"diagnostics.view","body":{"open":false,"cards":[{"key":"message-1","card":"message","message":"One"}]}}""", "the cards stay");
        await closing;
        Task second = diagnostics.ShowAsync(DiagnosticsCard.Message, "Two", CancellationToken.None);
        (await Answered(screen, "diagnostics.open")).Should().Contain("\"open\":true", "a show after a close always opens it again");
        (await Answered(screen, "diagnostics.show")).Should().Contain("message-2");
        await second;

        screen.Close();
        await run;
    }

    [Fact]
    public async Task TheScreenIsAskedWhetherItHasDrawnARunAfterTheRunIsSent_AndTheWaitEndsWhenItAnswers()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        var diagnostics = DiagnosticsScreen.Create(channel);
        var screen = new MemoryConnection();
        Task run = channel.Endpoint().Run(screen.Connection, CancellationToken.None);
        _ = await screen.NextAsync();

        diagnostics.ShowRun(new DiagnosticsRun(new RunStatus(StepState.Running, "Showing the OS"), [new RunStep(3, "diagnostics.show: os", StepState.Running, "Showing the OS")]));
        Task drawn = diagnostics.DrawnAsync(CancellationToken.None);
        ((string?)(await screen.NextAsync())["name"]).Should().Be("diagnostics.run");
        JsonObject asked = await screen.NextAsync();
        ((string?)asked["name"]).Should().Be("diagnostics.drawn");
        asked["body"]!.ToJsonString().Should().Be("{}");
        drawn.IsCompleted.Should().BeFalse();
        Answer(screen, asked);
        await drawn;

        screen.Close();
        await run;
    }

    [Theory]
    [InlineData(DiagnosticsCard.Message, null)]
    [InlineData(DiagnosticsCard.Message, "")]
    [InlineData(DiagnosticsCard.Os, "Display Graphics System Crash")]
    [InlineData(DiagnosticsCard.Cpu, "Display Graphics System Crash")]
    public async Task AMessageGoesOnlyWithAMessageCard_AndIsNeverEmpty(DiagnosticsCard card, string? message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        var diagnostics = DiagnosticsScreen.Create(ScreenChannel.Create(Token, null));
        diagnostics.ShowFacts(Facts());
        await diagnostics.Awaiting(d => d.ShowAsync(card, message, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ACardIsShownOnlyAfterItsFacts()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(new FakeTimeProvider());
        var diagnostics = DiagnosticsScreen.Create(ScreenChannel.Create(Token, null));
        await diagnostics.Awaiting(d => d.ShowAsync(DiagnosticsCard.Cpu, message: null, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void TheFactsAreSentAsTheScreenReadsThem()
    {
        var facts = new DiagnosticsFacts(
            new OsFacts(CardFact.Known("Windows Server 2022"), CardFact.Known("10.0.20348"), CardFact.Known("NT 10.0.20348"), LogoBrand.Windows, UpdateRevision: CardFact.Missing("not in the runner's record")),
            new CpuFacts(CardFact.Known("AMD"), CardFact.Known("EPYC 7V12"), CardFact.Missing("not in the runner's record"), CardFact.Known("4"), CardFact.Known("x64"), LogoBrand.Amd, CardFact.Known("AMD EPYC 7V12 64-Core Processor")));
        MessageJson.Write(facts, ScreenJson.Default.DiagnosticsFacts).ToJsonString().Should().Be(AsWritten(
            """{"os":{"name":{"value":"Windows Server 2022"},"version":{"value":"10.0.20348"},"kernel":{"value":"NT 10.0.20348"},"brand":"windows","updateRevision":{"unknown":"not in the runner's record"}},"cpu":"""
            + """{"maker":{"value":"AMD"},"chip":{"value":"EPYC 7V12"},"cores":{"unknown":"not in the runner's record"},"threads":{"value":"4"},"architecture":{"value":"x64"},"brand":"amd","model":{"value":"AMD EPYC 7V12 64-Core Processor"}}}"""));
        MessageJson.Write(new DiagnosticsRun(new RunStatus(StepState.Running, "Showing the OS"), [new RunStep(3, "diagnostics.show: os", StepState.Failed, "Showing the OS", "the card did not finish showing")]), ScreenJson.Default.DiagnosticsRun)
            .ToJsonString().Should().Be("""{"run":{"state":"running","stage":"Showing the OS"},"steps":[{"line":3,"command":"diagnostics.show: os","state":"failed","stage":"Showing the OS","reason":"the card did not finish showing"}]}""");
    }

    [Fact]
    public void ACardFactIsAValueOrAReasonNeverBothOrNeither()
    {
        CardFact.Known("8").Should().Be(new CardFact("8", null));
        CardFact.Missing("unread").Unknown.Should().Be("unread");
        new Action(() => _ = new CardFact("8", "unread")).Should().Throw<ArgumentException>();
        new Action(() => _ = new CardFact(null, null)).Should().Throw<ArgumentException>();
        new Action(() => CardFact.Known(" ")).Should().Throw<ArgumentException>();
        new Action(() => MessageJson.Read(JsonNode.Parse("""{"value":"8","unknown":"unread"}""")!.AsObject(), ScreenJson.Default.CardFact, "fact"))
            .Should().Throw<MessageException>().Which.Code.Should().Be(MessageFaults.BadBody);
    }

    [Fact]
    public void EveryLogoTheCoreCanNameHasItsCaptionedEntryAndAServedFile()
    {
        string components = ScreenAssets.Text(ScreenAssets.ComponentsJs);
        Dictionary<string, Match> brands = BrandLine().Matches(components).ToDictionary(match => match.Groups["key"].Value, StringComparer.Ordinal);
        foreach (LogoBrand brand in Enum.GetValues<LogoBrand>())
        {
            string key = JsonSerializer.Serialize(brand, ScreenJson.Default.LogoBrand).Trim('"');
            brands.Should().ContainKey(key);
            brands[key].Groups["caption"].Value.Should().NotBeNullOrWhiteSpace();
            ScreenAssets.Names.Should().Contain("icons/" + brands[key].Groups["src"].Value);
        }

        brands.Keys.Should().HaveCount(Enum.GetValues<LogoBrand>().Length, "the screen draws no logo the core cannot name");
    }

    // JSON as the core writes it: the writer escapes some characters (an apostrophe is '), which the screen's
    // JSON.parse reads back as the same text, so the expected JSON goes through the same writer.
    private static string AsWritten(string json) => JsonNode.Parse(json)!.ToJsonString();

    // Every show asks the screen to open Diagnostics first: the open request, answered, then the view it leaves, open.
    private static async Task OpensFirst(MemoryConnection screen)
    {
        JsonObject open = await screen.NextAsync().ConfigureAwait(true);
        ((string?)open["name"]).Should().Be("diagnostics.open", "a show opens what it needs");
        Answer(screen, open);
        (await screen.NextTextAsync().ConfigureAwait(true)).Should().Contain("\"name\":\"diagnostics.view\",\"body\":{\"open\":true");
    }

    // Takes the next request, which must be the named one, answers it, and gives the view the change leaves.
    private static async Task<string> Answered(MemoryConnection screen, string name)
    {
        JsonObject request = await screen.NextAsync().ConfigureAwait(true);
        ((string?)request["name"]).Should().Be(name);
        Answer(screen, request);
        return await screen.NextTextAsync().ConfigureAwait(true);
    }

    private static void Answer(MemoryConnection screen, JsonObject request) =>
        screen.Send(new JsonObject { ["v"] = 1, ["kind"] = "response", ["id"] = request["id"]!.DeepClone(), ["body"] = new JsonObject() });

    private static DiagnosticsFacts Facts() => new(
        new OsFacts(CardFact.Known("macOS 26"), CardFact.Known("26.6.2 (25G83)"), CardFact.Known("Darwin 25.6.0"), LogoBrand.Apple, Release: CardFact.Known("Tahoe")),
        new CpuFacts(CardFact.Known("Intel"), CardFact.Known("Core i9-9980HK"), CardFact.Known("8"), CardFact.Known("16"), CardFact.Known("x64"), LogoBrand.Intel));

    [GeneratedRegex(@"^    (?<key>\w+): \{ src: ICON_PATH \+ '(?<src>[^']+)', caption: '(?<caption>[^']*)'", RegexOptions.Multiline | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex BrandLine();
}
