// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The diagnostics script's display port waiting for a step to be drawn: when the page goes away before it answers (its
/// browser is replaced after a crash of the web engine's graphics), the step asks the page that replaces it, up to the
/// page return limit; any other failure, and the caller's cancellation, end the wait at once.
/// </summary>
public sealed class DiagnosticsDisplayTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task APageThatGoesAwayBeforeItAnswers_IsAskedAgainOnceTheNextPageConnects_AndTheStepIsDrawn()
    {
        var time = new FakeTimeProvider();
        using TestLayer t = Layer(time);
        ScreenChannel channel = OpenedChannel();
        IDiagnosticsDisplay display = ServiceLookup.Get<IDiagnosticsDisplay>();
        var first = new MemoryConnection();
        Task firstRun = channel.Endpoint().Run(first.Connection, CancellationToken.None);
        _ = await first.NextAsync();

        Task drawn = display.DrawnAsync(CancellationToken.None);
        ((string?)(await first.NextAsync())["name"]).Should().Be("diagnostics.drawn");
        first.Close();
        await firstRun;

        var second = new MemoryConnection();
        Task secondRun = channel.Endpoint().Run(second.Connection, CancellationToken.None);
        _ = await second.NextAsync();

        // The step waits for the page that replaces the one that went away and asks it; it does not end on the disconnect.
        Task<JsonObject> asking = second.NextAsync();
        (await Task.WhenAny(drawn, asking)).Should().BeSameAs(asking, "the step asks the page that replaces the one that went away");
        JsonObject asked = await asking;
        ((string?)asked["name"]).Should().Be("diagnostics.drawn");
        Answer(second, asked);
        await drawn;

        second.Close();
        await secondRun;
    }

    [Fact]
    public async Task APageThatNeverComesBack_FailsTheStepWithATimeoutAfterFifteenSeconds()
    {
        var time = new FakeTimeProvider();
        using TestLayer t = Layer(time);
        ScreenChannel channel = OpenedChannel();
        IDiagnosticsDisplay display = ServiceLookup.Get<IDiagnosticsDisplay>();
        var page = new MemoryConnection();
        Task run = channel.Endpoint().Run(page.Connection, CancellationToken.None);
        _ = await page.NextAsync();

        Task drawn = display.DrawnAsync(CancellationToken.None);
        _ = await page.NextAsync();
        page.Close();
        await run;

        time.Advance(DiagnosticsDisplay.PageReturnLimit - TimeSpan.FromMilliseconds(1));
        drawn.IsCompleted.Should().BeFalse("the page has until the limit to come back");
        time.Advance(TimeSpan.FromMilliseconds(1));
        (await drawn.Invoking(task => task).Should().ThrowExactlyAsync<TimeoutException>())
            .WithMessage("The page did not come back within 15 s to show the step.");
    }

    [Fact]
    public async Task TheCallersCancellation_CancelsTheWait_AndIsNotATimeout()
    {
        var time = new FakeTimeProvider();
        using TestLayer t = Layer(time);
        ScreenChannel channel = OpenedChannel();
        IDiagnosticsDisplay display = ServiceLookup.Get<IDiagnosticsDisplay>();
        var page = new MemoryConnection();
        Task run = channel.Endpoint().Run(page.Connection, CancellationToken.None);
        _ = await page.NextAsync();

        using var cancel = new CancellationTokenSource();
        Task drawn = display.DrawnAsync(cancel.Token);
        _ = await page.NextAsync();
        page.Close();
        await run;
        await cancel.CancelAsync();

        await drawn.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task AnyOtherFailure_FailsTheStepAtOnce_WithoutWaitingForAnotherPage()
    {
        var time = new FakeTimeProvider();
        using TestLayer t = Layer(time);
        ScreenChannel channel = OpenedChannel();
        IDiagnosticsDisplay display = ServiceLookup.Get<IDiagnosticsDisplay>();
        var page = new MemoryConnection();
        Task run = channel.Endpoint().Run(page.Connection, CancellationToken.None);
        _ = await page.NextAsync();

        Task drawn = display.DrawnAsync(CancellationToken.None);
        JsonObject asked = await page.NextAsync();
        Reply(page, asked, "error", "error", new JsonObject { ["code"] = MessageFaults.Refused, ["message"] = "not now" });

        // No time passes and no other page connects: the refusal alone ends the wait.
        (await drawn.Invoking(task => task).Should().ThrowExactlyAsync<MessageException>()).Which.Code.Should().Be(MessageFaults.Refused);

        page.Close();
        await run;
    }

    // The display port is shared in production, so each test opens a fresh one of its own on its layer, on fake time.
    private static TestLayer Layer(FakeTimeProvider time) =>
        TestLookup.Begin(Unfaked.Production)
            .Use<TimeProvider>(time)
            .Shared(_ => new DiagnosticsDisplay())
            .Shared<IDiagnosticsDisplay>(l => l.Get<DiagnosticsDisplay>());

    // A screen channel whose Diagnostics screen the display port is open on.
    private static ScreenChannel OpenedChannel()
    {
        ScreenChannel channel = ScreenChannel.Create(Token, null);
        DiagnosticsScreen.Create(channel).AttachDisplay();
        return channel;
    }

    private static void Answer(MemoryConnection page, JsonObject request) => Reply(page, request, "response", "body", new JsonObject());

    // The page's reply to a request: a response carries its body, an error its error.
    private static void Reply(MemoryConnection page, JsonObject request, string kind, string field, JsonObject content) =>
        page.Send(new JsonObject { ["v"] = 1, ["kind"] = kind, ["id"] = request["id"]!.DeepClone(), [field] = content });
}
