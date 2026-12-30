// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// When the web engine's graphics are Up (<see cref="GraphicsStatusWatch"/>; Tim, 2026-12-07: "report down until we are
/// ACTUALLY doing the job and up (as best as our tooling can support)"): not when its graphics process starts, only once
/// the page is loaded, has a picture from that process, and its animation frames have answered without a break for a
/// second; and after a Down, once the new browser's page draws again, the page is checked with the pointer.
/// </summary>
public sealed partial class CefPlatformBrowserTests
{
    private static readonly TimeSpan OneFrame = TimeSpan.FromSeconds(1.0 / 60);

    // How many frame questions the page was asked: they are numbered from 1, so the count is the latest one's number.
    private int FrameQuestions => _runtime.View.Scripts.Count(script => script.StartsWith("requestAnimationFrame(", StringComparison.Ordinal));

    [Fact]
    public async Task TheGraphics_AreNotUpWhenTheirProcessStarts_OnlyOnceThePageHasDrawnForASecond()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();

        // Not loaded yet: no question asked.
        Pump(browser, TimeSpan.FromSeconds(2), answer: false, paint: true);
        Assert.Equal(0, FrameQuestions);
        Load();

        Pump(browser, TimeSpan.FromSeconds(0.9), answer: true, paint: true);
        Assert.Empty(_status.Reports);
        Pump(browser, TimeSpan.FromSeconds(0.2), answer: true, paint: true);

        Assert.Equal(["webengine.graphics up gpu process 41 drawing the page for 1 s"], _status.Reports);
        Assert.DoesNotContain(_runtime.View.Scripts, script => script.Contains(PageQuestions.Listening, StringComparison.Ordinal));
        int asked = FrameQuestions;
        Pump(browser, TimeSpan.FromSeconds(1), answer: true, paint: true);
        Assert.Equal(asked, FrameQuestions);
        await Close(browser, watched);
    }

    [Fact]
    public async Task TheGraphicsSeenDrawing_AreTheirEvidence_AndAFreshDrawingIsSeenWhenWanted_NeverDown()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();
        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        Load();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);
        GraphicsDrawing first = reporter.Drawing!;
        first.Target.Should().Be(new GraphicsTarget(41, 0), "the Up's own process, before any loss");

        // Up and quiet, no frame is asked; a fresh drawing wanted asks them again, and the part is never reported down for it.
        int asked = FrameQuestions;
        long wanted = _clock.GetTimestamp();
        reporter.WantFresh(wanted);
        Pump(browser, TimeSpan.FromSeconds(0.5), answer: true, paint: true);
        FrameQuestions.Should().BeGreaterThan(asked, "the page's frames are asked again");
        reporter.Drawing.Should().Be(first, "half a second of frames is not yet a drawing");
        Pump(browser, TimeSpan.FromSeconds(0.6), answer: true, paint: true);

        reporter.Drawing!.Target.Should().Be(first.Target, "the same healthy process, seen drawing again");
        reporter.Drawing.At.Should().BeGreaterThan(wanted);
        reporter.FreshWantedAfter.Should().BeNull("the want was answered");
        _status.Reports.Should().Equal("webengine.graphics up gpu process 41 drawing the page for 1 s");
        int answered = FrameQuestions;
        Pump(browser, TimeSpan.FromSeconds(1), answer: true, paint: true);
        FrameQuestions.Should().Be(answered, "nothing more is asked once the want was answered");
        await Close(browser, watched);
    }

    [Fact]
    public async Task AFreshDrawingWanted_IsNotSeenFromFramesWithNoPictureSinceTheWant()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();
        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        Load();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);
        GraphicsDrawing first = reporter.Drawing!;

        long wanted = _clock.GetTimestamp();
        reporter.WantFresh(wanted);
        Pump(browser, TimeSpan.FromSeconds(1.5), answer: true, paint: false);

        reporter.Drawing.Should().Be(first, "frames that answer with no new picture from the process are not a drawing");
        reporter.FreshWantedAfter.Should().Be(wanted);
        await Close(browser, watched);
    }

    [Fact]
    public async Task ABreakInThePagesFrames_LongerThanTheGap_StartsTheSecondOver()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();
        Load();

        Pump(browser, TimeSpan.FromSeconds(0.8), answer: true, paint: true);
        Pump(browser, GraphicsStatusWatch.Gap + OneFrame + OneFrame, answer: false, paint: false);
        Pump(browser, TimeSpan.FromSeconds(0.8), answer: true, paint: true);
        Assert.Empty(_status.Reports);
        Pump(browser, TimeSpan.FromSeconds(0.3), answer: true, paint: true);

        Assert.Single(_status.Reports);
        await Close(browser, watched);
    }

    [Fact]
    public async Task FramesWithNoPictureFromTheProcess_AreNotUp()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();
        Load();

        Pump(browser, TimeSpan.FromSeconds(2), answer: true, paint: false);
        Assert.Empty(_status.Reports);
        _runtime.State!.OnPaint();
        Pump(browser, OneFrame, answer: true, paint: false);

        Assert.Single(_status.Reports);
        await Close(browser, watched);
    }

    [Fact]
    public async Task AfterADown_TheNewBrowsersPage_IsUpOnceItDrawsAgain_ThenAnswersThePointer()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task first) = StartWithProcess41();
        Load();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);

        // The process ends: Down, and the browser is replaced by one with a new page and a new process.
        _exits.Exit(41, 11);
        await first;
        Pump(browser, OneFrame, answer: true, paint: true);
        _runtime.State!.OnBeforeClose();
        Pump(browser, OneFrame, answer: false, paint: false);
        ServiceLookup.Get<GraphicsProcessReporter>().Drawing.Should().BeNull("the lost process's drawing is no evidence");
        Task second = ServiceLookup.Get<GraphicsProcessReporter>().Announced(42);
        Pump(browser, TimeSpan.FromSeconds(2), answer: false, paint: true);
        Assert.Equal(["webengine.graphics up gpu process 41 drawing the page for 1 s", "webengine.graphics down gpu process 41 exited 11"], _status.Reports);

        Load();
        Pump(browser, TimeSpan.FromSeconds(1.1), answer: true, paint: true);
        Assert.Equal("webengine.graphics up gpu process 42 drawing the page for 1 s", _status.Reports[^1]);
        ServiceLookup.Get<GraphicsProcessReporter>().Drawing!.Target.Should().Be(new GraphicsTarget(42, 1), "the new process, after one loss");
        Assert.Equal(PageQuestions.Pointer(1, 0), _runtime.View.Scripts[^1]);
        PageCheckLines().Should().Equal("page check state=asked");

        // Once the page listens, the pointer moves to where it is (the viewport's centre: no pointer yet); the page answers.
        int moves = _runtime.Events.Count(entry => string.Equals(entry, "move 5,5 False", StringComparison.Ordinal));
        Answer(PageQuestions.Listening + "1 0");
        Pump(browser, OneFrame, answer: false, paint: false);
        Assert.Equal(moves + 1, _runtime.Events.Count(entry => string.Equals(entry, "move 5,5 False", StringComparison.Ordinal)));
        Answer(PageQuestions.PointerAnswered + "1 0 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);

        PageCheckLines().Should().Equal("page check state=asked", "page check state=answered pointer=5,5");
        await Close(browser, second);
    }

    [Fact]
    public async Task APageLostBeforeItAnswersThePointer_EndsTheCheckCancelled()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task first) = StartWithProcess41();
        Load();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);
        _exits.Exit(41, 11);
        await first;
        Pump(browser, OneFrame, answer: false, paint: false);
        _runtime.State!.OnBeforeClose();
        Task second = ServiceLookup.Get<GraphicsProcessReporter>().Announced(42);
        Pump(browser, OneFrame, answer: false, paint: false);
        Load();
        Pump(browser, TimeSpan.FromSeconds(1.1), answer: true, paint: true);
        PageCheckLines().Should().Equal("page check state=asked");

        _exits.Exit(42, 11);
        await second;
        Pump(browser, OneFrame, answer: false, paint: false);

        PageCheckLines().Should().Equal("page check state=asked", "page check state=cancelled");
        await Close(browser, Task.CompletedTask);
    }

    // Starts the browser with its graphics in their own process, and process 41 announced.
    private static Started StartWithProcess41()
    {
        var browser = new CefPlatformBrowser();
        browser.Start(Page, 10, 10);
        return new Started(browser, ServiceLookup.Get<GraphicsProcessReporter>().Announced(41));
    }

    // The live browser's page loads.
    private void Load()
    {
        _runtime.State!.OnLoadStart(true);
        _runtime.State.OnLoadEnd(true, Page.AbsoluteUri, 200);
    }

    private void Answer(string answer) => Assert.True(_runtime.State!.OnConsoleMessage(PageQuestions.Answer + answer));

    // Pumps frame by frame for a while; each frame the page answers its latest frame question and paints, when asked to.
    private void Pump(CefPlatformBrowser browser, TimeSpan time, bool answer, bool paint)
    {
        for (TimeSpan pumped = TimeSpan.Zero; pumped < time; pumped += OneFrame)
        {
            if (answer && FrameQuestions > 0)
            {
                Answer(PageQuestions.FrameAnswered + FrameQuestions.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (paint)
            {
                _runtime.State!.OnPaint();
            }

            _clock.Time.Advance(OneFrame);
            browser.Pump();
        }
    }

    // The page check's lines, without their times.
    private string[] PageCheckLines() =>
        [.. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("page check ", StringComparison.Ordinal))
            .Select(line => line[..line.LastIndexOf(" ms=", StringComparison.Ordinal)])];

    // Closes the browser and shuts CEF down; the graphics process still running then ends with it.
    private async Task Close(CefPlatformBrowser browser, Task watched)
    {
        int running = ServiceLookup.Get<GraphicsProcessReporter>().Current;
        browser.RequestClose();
        _runtime.State!.OnBeforeClose();
        browser.Shutdown();
        if (running != 0)
        {
            _exits.Exit(running, 0);
        }

        await watched.ConfigureAwait(false);
    }

    // A started browser, and the watch on its first graphics process.
    private sealed record Started(CefPlatformBrowser Browser, Task Watched);
}
